// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>A snapshot of the current or last run, for the page.</summary>
public sealed class RunStatus
{
    /// <summary>Idle, Running or Stopping.</summary>
    public string State { get; init; } = "Idle";

    /// <summary>Scan or Undo, for the current or last run.</summary>
    public string? Kind { get; init; }

    /// <summary>Whether the run only listed (dry run).</summary>
    public bool DryRun { get; init; }

    /// <summary>When the run started.</summary>
    public DateTimeOffset? StartedAt { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; init; }

    /// <summary>Series looked at so far.</summary>
    public int Done { get; init; }

    /// <summary>Series to look at.</summary>
    public int Total { get; init; }

    /// <summary>What it is doing or how it ended.</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>Files written in this run.</summary>
    public int Fetched { get; init; }

    /// <summary>Files removed in this run (undo, superseded).</summary>
    public int Removed { get; init; }

    /// <summary>How many files the plugin has written and not removed.</summary>
    public int LedgerCount { get; init; }

    /// <summary>The per-series report of the last scan.</summary>
    public IReadOnlyList<SeriesPlan> Report { get; init; } = [];
}

/// <summary>
/// Runs scans and undo, one at a time, in the background. Never throws into
/// Shoko: a failure ends the run with a message.
/// </summary>
public sealed class ThemesService
{
    private readonly ILibrary _library;

    private readonly IAnimeThemesSource _source;

    private readonly IMappingSource _mappings;

    private readonly ThemeLedger _ledger;

    private readonly Func<AnimeThemesConfiguration> _config;

    private readonly TimeProvider _time;

    private readonly ILogger _logger;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private readonly object _lock = new();

    private CancellationTokenSource? _cts;

    private Task _running = Task.CompletedTask;

    private string _state = "Idle";

    private string? _kind;

    private bool _dryRun;

    private DateTimeOffset? _started;

    private DateTimeOffset? _finished;

    private int _done;

    private int _total;

    private string _message = "No scan yet. Press Scan library.";

    private int _fetched;

    private int _removed;

    private IReadOnlyList<SeriesPlan> _report = [];

    /// <summary>Creates the service.</summary>
    public ThemesService(ILibrary library, IAnimeThemesSource source, IMappingSource mappings, ThemeLedger ledger, Func<AnimeThemesConfiguration> config, TimeProvider time, ILogger logger, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _library = library;
        _source = source;
        _mappings = mappings;
        _ledger = ledger;
        _config = config;
        _time = time;
        _logger = logger;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The ledger.</summary>
    public ThemeLedger Ledger => _ledger;

    /// <summary>The current status.</summary>
    public RunStatus Status
    {
        get
        {
            lock (_lock)
            {
                return new RunStatus
                {
                    State = _state,
                    Kind = _kind,
                    DryRun = _dryRun,
                    StartedAt = _started,
                    FinishedAt = _finished,
                    Done = _done,
                    Total = _total,
                    Message = _message,
                    Fetched = _fetched,
                    Removed = _removed,
                    LedgerCount = _ledger.Entries.Count,
                    Report = _report,
                };
            }
        }
    }

    /// <summary>The running task (tests wait on it).</summary>
    internal Task Running
    {
        get
        {
            lock (_lock)
                return _running;
        }
    }

    /// <summary>Starts a scan; false when something is already running.</summary>
    /// <param name="forceDryRun">Only plan, whatever the settings say (for the needed-files list).</param>
    public bool StartScan(bool forceDryRun = false) => Start("Scan", token => RunScanAsync(token, forceDryRun), forceDryRun);

    /// <summary>Starts undo all; false when something is already running.</summary>
    public bool StartUndo() => Start("Undo", RunUndoAsync);

    /// <summary>Asks the running scan or undo to stop after the current step.</summary>
    public bool Stop()
    {
        lock (_lock)
        {
            if (_cts is null || _state is not "Running")
                return false;
            _state = "Stopping";
            _message = "Stopping after the current step…";
            _cts.Cancel();
            return true;
        }
    }

    private bool Start(string kind, Func<CancellationToken, Task> run, bool forceDryRun = false)
    {
        lock (_lock)
        {
            if (_state is not "Idle")
                return false;
            _cts = new CancellationTokenSource();
            _state = "Running";
            _kind = kind;
            _dryRun = kind is "Scan" && (forceDryRun || !_config().MayFetch);
            _started = _time.GetUtcNow();
            _finished = null;
            _done = 0;
            _total = 0;
            _fetched = 0;
            _removed = 0;
            _message = kind is "Scan" ? "Reading the library…" : "Removing the plugin's files…";
            var token = _cts.Token;
            _running = Task.Run(async () =>
            {
                try
                {
                    await run(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    SetMessage("Stopped.");
                }
                catch (AnimeThemesUnavailableException ex)
                {
                    _logger.LogWarning("AnimeThemes: {Message}", ex.Message);
                    SetMessage(ex.Message);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "AnimeThemes: the {Kind} failed.", kind);
                    SetMessage($"The {kind.ToLowerInvariant()} failed: {ex.Message}");
                }
                finally
                {
                    lock (_lock)
                    {
                        _state = "Idle";
                        _finished = _time.GetUtcNow();
                        _cts?.Dispose();
                        _cts = null;
                    }
                }
            });
            return true;
        }
    }

    private void SetMessage(string message)
    {
        lock (_lock)
            _message = message;
    }

    /// <summary>
    /// Scans the library: finds each series on AnimeThemes, decides per theme
    /// and, when enabled and not a dry run, fetches what is missing.
    /// </summary>
    internal async Task RunScanAsync(CancellationToken cancellationToken, bool forceDryRun = false)
    {
        var config = _config();
        var mayFetch = config.MayFetch && !forceDryRun;
        var series = _library.GetSeries()
            .Where(s => s.AnidbAnimeID > 0 && config.InScope(s.AnidbAnimeID))
            .OrderBy(s => s.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
        lock (_lock)
        {
            _total = series.Count;
            _message = $"Looking up {series.Count} series on AnimeThemes…";
        }

        var found = await Lookup(series, cancellationToken).ConfigureAwait(false);
        var plans = new List<SeriesPlan>();
        foreach (var s in series)
        {
            var plan = new SeriesPlan { ShokoSeriesID = s.ShokoSeriesID, AnidbAnimeID = s.AnidbAnimeID, Title = s.Title };
            if (found.TryGetValue(s.AnidbAnimeID, out var hit))
            {
                plan.FoundBy = hit.Site;
                if (hit.Others > 0)
                    plan.Note = $"AnimeThemes has {hit.Others + 1} entries for this anime; used {hit.Anime.Name}.";
                Planner.Decide(plan, s, hit.Anime, config, _ledger);
            }
            else
            {
                plan.Note = "Not found on AnimeThemes.";
            }

            plans.Add(plan);
        }

        lock (_lock)
            _report = plans;

        var wanted = plans.Sum(p => p.FetchCount);
        if (!mayFetch)
        {
            lock (_lock)
            {
                _done = _total;
                _message = $"Dry run: {wanted} theme(s) would be fetched across {plans.Count(p => p.FetchCount > 0)} series; "
                    + $"{plans.Sum(p => p.Themes.Count(t => t.Action is ThemeAction.Owned))} you already have. Nothing was written.";
            }

            return;
        }

        await Fetch(plans, config, cancellationToken).ConfigureAwait(false);
    }

    private sealed record Hit(AtAnime Anime, string Site, int Others);

    private async Task<Dictionary<int, Hit>> Lookup(IReadOnlyList<SeriesSnapshot> series, CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, Hit>();
        var byAnidb = await _source.FindAsync(AnimeThemesClient.SiteAnidb, series.Select(s => s.AnidbAnimeID).ToList(), cancellationToken).ConfigureAwait(false);
        foreach (var (id, list) in byAnidb)
            result[id] = new Hit(list.OrderBy(a => a.ID).First(), AnimeThemesClient.SiteAnidb, list.Count - 1);

        var missing = series.Where(s => !result.ContainsKey(s.AnidbAnimeID)).Select(s => s.AnidbAnimeID).Distinct().ToList();
        if (missing.Count is 0)
            return result;

        var anilistOf = new Dictionary<int, IReadOnlyList<int>>();
        var malOf = new Dictionary<int, IReadOnlyList<int>>();
        foreach (var id in missing)
        {
            var (anilist, mal) = await _mappings.GetAsync(id, cancellationToken).ConfigureAwait(false);
            anilistOf[id] = anilist;
            malOf[id] = mal;
        }

        await Through(AnimeThemesClient.SiteAnilist, anilistOf).ConfigureAwait(false);
        await Through(AnimeThemesClient.SiteMal, malOf).ConfigureAwait(false);
        return result;

        async Task Through(string site, Dictionary<int, IReadOnlyList<int>> idsOf)
        {
            var still = idsOf.Where(kv => !result.ContainsKey(kv.Key) && kv.Value.Count > 0).ToList();
            if (still.Count is 0)
                return;
            var hits = await _source.FindAsync(site, still.SelectMany(kv => kv.Value).Distinct().ToList(), cancellationToken).ConfigureAwait(false);
            foreach (var (anidb, ids) in still)
            {
                // The first mapped ID that AnimeThemes knows: the mapping lists the main entry first.
                foreach (var id in ids)
                {
                    if (hits.TryGetValue(id, out var list))
                    {
                        result[anidb] = new Hit(list.OrderBy(a => a.ID).First(), site, list.Count - 1);
                        break;
                    }
                }
            }
        }
    }

    private async Task Fetch(List<SeriesPlan> plans, AnimeThemesConfiguration config, CancellationToken cancellationToken)
    {
        var drop = PickDropFolder(config);
        var fetches = plans.SelectMany(p => p.Themes.Where(t => t.Action is ThemeAction.Fetch).Select(t => (plan: p, theme: t))).ToList();
        if (drop is null && fetches.Count > 0)
        {
            foreach (var (_, theme) in fetches)
                theme.Reason = "Not fetched: Shoko has no drop source folder to put it in.";
            SetMessage("Shoko has no drop source folder (a managed folder of type Source). Add one, or pick one on this page.");
            return;
        }

        var local = LocalIndex(config.LocalCollectionPath);
        var written = 0;
        var downloads = 0;
        var pause = false;
        foreach (var (plan, theme) in fetches)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // The per-scan limit is for downloads from AnimeThemes; copies from the local collection are not capped.
            var fromLocal = LocalCopy(theme, local) is not null;
            if (!fromLocal && downloads >= config.MaxFetchesPerScan)
            {
                theme.Reason = $"Not fetched yet: over this scan's limit of {config.MaxFetchesPerScan} downloads. The next scan continues.";
                continue;
            }

            // A polite pause after each download from AnimeThemes, before the next download.
            if (pause && !fromLocal)
            {
                await _delay(TimeSpan.FromSeconds(config.SecondsBetweenDownloads), cancellationToken).ConfigureAwait(false);
                pause = false;
            }

            lock (_lock)
                _message = fromLocal
                    ? $"Copying {plan.Title} {theme.Slug} from the local collection ({written + 1} written so far)…"
                    : $"Fetching {plan.Title} {theme.Slug} (download {downloads + 1} of at most {config.MaxFetchesPerScan})…";
            var downloaded = await FetchOne(plan, theme, drop!, local, cancellationToken).ConfigureAwait(false);
            if (theme.WrittenPath is not null)
            {
                written++;
                lock (_lock)
                    _fetched = written;
            }

            if (downloaded)
            {
                downloads++;
                pause = true;
            }
        }

        // The owner's own file arrived for a slot the plugin filled: the plugin's copy goes.
        var removed = 0;
        foreach (var (plan, theme) in plans.SelectMany(p => p.Themes.Where(t => t.Action is ThemeAction.Superseded).Select(t => (p, t))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_ledger.FindBySlot(plan.AnidbAnimeID, theme.Slot) is not { } entry)
                continue;
            var outcome = await RemoveIfUnchanged(entry, cancellationToken).ConfigureAwait(false);
            theme.Reason = outcome switch
            {
                RemoveOutcome.Removed => $"You now have your own {theme.Slot}; the plugin's copy was removed.",
                RemoveOutcome.Gone => $"You now have your own {theme.Slot}; the plugin's copy was already gone.",
                _ => $"You now have your own {theme.Slot}; the plugin's copy was changed since, so it was kept. Remove it by hand if you like.",
            };
            if (outcome is RemoveOutcome.Removed)
                removed++;
        }

        lock (_lock)
        {
            _removed = removed;
            _done = _total;
            var left = fetches.Count - written;
            _message = $"Fetched {written} theme(s)" + (removed > 0 ? $", removed {removed} superseded" : string.Empty)
                + (left > 0 ? $"; {left} left for the next scan." : ".")
                + " Shoko links each file to its AniDB credits entry once it has hashed it.";
        }
    }

    private DropFolder? PickDropFolder(AnimeThemesConfiguration config)
    {
        var folders = _library.GetDropFolders();
        if (config.DropFolderID > 0)
            return folders.FirstOrDefault(f => f.ID == config.DropFolderID);
        return folders.Where(f => f.Watched).OrderBy(f => f.ID).FirstOrDefault() ?? folders.OrderBy(f => f.ID).FirstOrDefault();
    }

    private Dictionary<string, string> LocalIndex(string? path)
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            return index;
        try
        {
            foreach (var file in Directory.EnumerateFiles(path, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                index.TryAdd(Path.GetFileName(file), file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "AnimeThemes: unable to read the local collection at {Path}.", path);
        }

        return index;
    }

    /// <summary>The local collection's file for a theme, matched by name and size; null when there is none.</summary>
    private static string? LocalCopy(ThemeDecision theme, Dictionary<string, string> local)
    {
        if (theme.FileName is not { Length: > 0 } name || !local.TryGetValue(name, out var file))
            return null;
        try
        {
            return theme.ExpectedSize <= 0 || new FileInfo(file).Length == theme.ExpectedSize ? file : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Fetches one theme. Returns whether it went over the network.</summary>
    private async Task<bool> FetchOne(SeriesPlan plan, ThemeDecision theme, DropFolder drop, Dictionary<string, string> local, CancellationToken cancellationToken)
    {
        var name = theme.FileName;
        if (string.IsNullOrEmpty(name) || theme.Url is null || theme.AnidbEpisodeID is null || theme.Video is null)
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = "Not fetched: incomplete decision.";
            return false;
        }

        if (!_library.IsAllowedExtension(name))
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = $"Not fetched: Shoko does not import {Path.GetExtension(name)} files. Add it to Shoko's video extensions first.";
            return false;
        }

        var dir = Path.Combine(drop.Path, "AnimeThemes");
        var target = Path.Combine(dir, name);
        if (File.Exists(target) || Directory.Exists(target))
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = $"Not fetched: something is already at {target}; it is never overwritten.";
            return false;
        }

        var temp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".part";
        var overNetwork = false;
        try
        {
            Directory.CreateDirectory(dir);
            long size;
            string sha;
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                if (LocalCopy(theme, local) is { } localFile)
                {
                    await using var input = new FileStream(localFile, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                    size = output.Length;
                    sha = string.Empty;
                }
                else
                {
                    overNetwork = true;
                    (size, sha) = await _source.DownloadAsync(theme.Url, output, cancellationToken).ConfigureAwait(false);
                }
            }

            if (sha.Length is 0)
                sha = await ThemeLedger.HashFile(temp, cancellationToken).ConfigureAwait(false);
            if (theme.ExpectedSize > 0 && size != theme.ExpectedSize)
            {
                theme.Action = ThemeAction.Skip;
                theme.Reason = $"Not fetched: got {size} bytes, AnimeThemes said {theme.ExpectedSize}.";
                return overNetwork;
            }

            try
            {
                File.Move(temp, target, overwrite: false);
            }
            catch (IOException)
            {
                theme.Action = ThemeAction.Skip;
                theme.Reason = $"Not fetched: something appeared at {target}; it is never overwritten.";
                return overNetwork;
            }

            _ledger.Add(new LedgerEntry
            {
                Path = target,
                Size = size,
                Sha256 = sha,
                AnidbAnimeID = plan.AnidbAnimeID,
                AnidbEpisodeID = theme.AnidbEpisodeID.Value,
                Kind = theme.Slot.Kind,
                Number = theme.Slot.Number,
                Slug = theme.Slug,
                VideoID = theme.Video.ID,
                Basename = theme.Video.Basename,
                Creditless = theme.Video.Nc,
                Source = theme.Video.Source,
                Resolution = theme.Video.Resolution,
                AudioOnly = theme.AudioOnly,
                WrittenAt = _time.GetUtcNow(),
            });
            theme.WrittenPath = target;
            theme.Reason = $"Fetched as \"{theme.CreditTitle}\"" + (overNetwork ? "." : " (copied from the local collection).");
            _logger.LogInformation("AnimeThemes: wrote {Path} for {Series} {Slug} (AniDB episode {Episode}).", target, plan.Title, theme.Slug, theme.AnidbEpisodeID);

            try
            {
                await _library.NotifyNewFile(target).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AnimeThemes: Shoko was not told about {Path}; its folder watcher or the next scan will find it.", target);
            }

            return overNetwork;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AnimeThemesUnavailableException ex)
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = "Not fetched: " + ex.Message;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = "Not fetched: " + ex.Message;
            _logger.LogWarning(ex, "AnimeThemes: writing {Path} failed.", target);
            return overNetwork;
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>How removing one of the plugin's files went.</summary>
    internal enum RemoveOutcome
    {
        /// <summary>Removed.</summary>
        Removed,

        /// <summary>It was gone already; the record is dropped.</summary>
        Gone,

        /// <summary>It changed since the plugin wrote it; kept.</summary>
        Changed,
    }

    /// <summary>
    /// Removes undo all: every file the plugin wrote that is unchanged. A
    /// changed file is kept and keeps its record.
    /// </summary>
    internal async Task RunUndoAsync(CancellationToken cancellationToken)
    {
        var entries = _ledger.Entries;
        lock (_lock)
            _total = entries.Count;
        int removed = 0, gone = 0, kept = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (await RemoveIfUnchanged(entry, cancellationToken).ConfigureAwait(false))
            {
                case RemoveOutcome.Removed: removed++; break;
                case RemoveOutcome.Gone: gone++; break;
                default: kept++; break;
            }

            lock (_lock)
            {
                _done++;
                _removed = removed;
            }
        }

        SetMessage($"Undo: removed {removed} file(s)" + (gone > 0 ? $", {gone} were already gone" : string.Empty)
            + (kept > 0 ? $", kept {kept} that changed since the plugin wrote them" : string.Empty) + ".");
    }

    internal async Task<RemoveOutcome> RemoveIfUnchanged(LedgerEntry entry, CancellationToken cancellationToken)
    {
        var located = _library.Locate(entry);
        if (located is null || !File.Exists(located.Path))
        {
            _ledger.Remove(entry);
            return RemoveOutcome.Gone;
        }

        var info = new FileInfo(located.Path);
        if (info.Length != entry.Size || await ThemeLedger.HashFile(located.Path, cancellationToken).ConfigureAwait(false) != entry.Sha256)
        {
            _logger.LogInformation("AnimeThemes: {Path} changed since it was written; kept.", located.Path);
            return RemoveOutcome.Changed;
        }

        await _library.Remove(located).ConfigureAwait(false);
        if (File.Exists(located.Path))
            return RemoveOutcome.Changed;
        _ledger.Remove(entry);
        _logger.LogInformation("AnimeThemes: removed {Path}.", located.Path);
        return RemoveOutcome.Removed;
    }
}
