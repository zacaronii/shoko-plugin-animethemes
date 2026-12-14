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

    /// <summary>Scan, Undo or Rebuild, for the current or last run.</summary>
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

    /// <summary>The per-series report of the last scan (or of the running one, as it goes).</summary>
    public IReadOnlyList<SeriesPlan> Report { get; init; } = [];

    /// <summary>The report's summary in words: future tense for a dry run, past tense for a live scan.</summary>
    public string Summary { get; init; } = string.Empty;

    /// <summary>When the scan the report comes from ended; null while it runs or when there is none.</summary>
    public DateTimeOffset? LastScanAt { get; init; }

    /// <summary>Whether the scan the report comes from was a dry run.</summary>
    public bool LastScanDryRun { get; init; }

    /// <summary>How that scan ended (<see cref="ScanEnd"/>); null when there is no scan.</summary>
    public string? LastScanEnd { get; init; }

    /// <summary>The import pace of the scan, in words.</summary>
    public string? Pace { get; init; }

    /// <summary>The batch being written, or the last one written while waiting (0 before the first).</summary>
    public int Batch { get; init; }

    /// <summary>How many batches the scan writes in.</summary>
    public int Batches { get; init; }

    /// <summary>When the next batch starts, while the scan waits for it.</summary>
    public DateTimeOffset? NextBatchAt { get; init; }

    /// <summary>Removals the last scan held back: more than <see cref="RemovalLimit"/> at once. Confirm on the page to let them go.</summary>
    public int HeldRemovals { get; init; }

    /// <summary>How many of the plugin's records one scan may remove without asking.</summary>
    public int RemovalLimit { get; init; }

    /// <summary>The last ledger rebuild, if any since Shoko started.</summary>
    public RebuildReport? Rebuild { get; init; }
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

    private readonly ScanStore? _store;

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

    // The scan the report comes from; _scanEnd is null when there has been none.
    private string? _scanEnd;

    private DateTimeOffset? _scanStarted;

    private DateTimeOffset? _scanFinished;

    private bool _scanDryRun;

    private string? _paceLine;

    private string? _pace;

    private int _batch;

    private int _batches;

    private DateTimeOffset? _nextBatchAt;

    private DateTimeOffset? _lastBatchAt;

    private RebuildReport? _rebuild;

    /// <summary>Creates the service.</summary>
    /// <param name="library">Shoko.</param>
    /// <param name="source">AnimeThemes.</param>
    /// <param name="mappings">The AniDB to AniList/MAL mappings.</param>
    /// <param name="ledger">The plugin's files.</param>
    /// <param name="config">The settings.</param>
    /// <param name="time">The clock.</param>
    /// <param name="logger">The log.</param>
    /// <param name="delay">Waits (tests pass one that returns at once).</param>
    /// <param name="store">Where the last scan is kept across restarts; null keeps it in memory.</param>
    public ThemesService(ILibrary library, IAnimeThemesSource source, IMappingSource mappings, ThemeLedger ledger, Func<AnimeThemesConfiguration> config, TimeProvider time, ILogger logger, Func<TimeSpan, CancellationToken, Task>? delay = null, ScanStore? store = null)
    {
        _library = library;
        _source = source;
        _mappings = mappings;
        _ledger = ledger;
        _config = config;
        _time = time;
        _logger = logger;
        _delay = delay ?? ((span, token) => Task.Delay(span, time, token));
        _store = store;
        if (store?.Load() is { } saved)
        {
            _report = saved.Report;
            _scanStarted = saved.StartedAt;
            _scanDryRun = saved.DryRun;
            _lastBatchAt = saved.LastBatchAt;
            var interrupted = saved.End is ScanEnd.Running;
            _scanEnd = interrupted ? ScanEnd.Interrupted : saved.End;
            _scanFinished = saved.FinishedAt ?? saved.SavedAt;
            _kind = "Scan";
            _dryRun = saved.DryRun;
            _started = saved.StartedAt;
            _finished = _scanFinished;
            _message = interrupted
                ? "Shoko stopped during the last scan. Press Scan library to go on: the next scan plans again from what is on disk, and the import pace still counts from the last batch written."
                : saved.Message;
        }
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
                    Summary = _scanEnd is null || (_scanEnd is ScanEnd.Running && _report.Count is 0) ? string.Empty : ScanSummary.Describe(_report, _scanDryRun, _scanEnd, _paceLine),
                    LastScanAt = _scanEnd is ScanEnd.Running ? null : _scanFinished,
                    LastScanDryRun = _scanDryRun,
                    LastScanEnd = _scanEnd,
                    Pace = _pace,
                    Batch = _batch,
                    Batches = _batches,
                    NextBatchAt = _nextBatchAt,
                    HeldRemovals = _report.Sum(p => p.Themes.Count(t => t.Action is ThemeAction.Superseded && t.HeldBack)),
                    RemovalLimit = RemovalLimit(_ledger.Entries.Count),
                    Rebuild = _rebuild,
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
    /// <param name="confirmRemovals">How many removals the admin confirmed on the page; the scan may remove up to this many even over <see cref="RemovalLimit"/>.</param>
    public bool StartScan(bool forceDryRun = false, int confirmRemovals = 0) => Start("Scan", token => RunScanAsync(token, forceDryRun, confirmRemovals), forceDryRun);

    /// <summary>Starts undo all; false when something is already running.</summary>
    public bool StartUndo() => Start("Undo", RunUndoAsync);

    /// <summary>Starts a ledger rebuild from Shoko; false when something is already running.</summary>
    /// <param name="dryRun">Only list what it would restore.</param>
    public bool StartRebuild(bool dryRun) => Start("Rebuild", token => RunRebuildAsync(dryRun, token), dryRun);

    /// <summary>Most of the plugin's records one scan removes without asking.</summary>
    public const int MaxRemovalsPerScan = 10;

    /// <summary>
    /// How many of the plugin's records one scan may remove without asking:
    /// 10, or a fifth of the ledger when that is fewer (at least 1).
    /// </summary>
    public static int RemovalLimit(int ledgerCount) => Math.Min(MaxRemovalsPerScan, Math.Max(1, ledgerCount / 5));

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
            _dryRun = kind switch
            {
                "Scan" => forceDryRun || !_config().MayFetch,
                "Rebuild" => forceDryRun,
                _ => false,
            };
            _started = _time.GetUtcNow();
            _finished = null;
            _done = 0;
            _total = 0;
            _fetched = 0;
            _removed = 0;
            _message = kind switch
            {
                "Scan" => "Reading the library…",
                "Rebuild" => "Looking for the plugin's files in Shoko…",
                _ => "Removing the plugin's files…",
            };
            if (kind is "Scan")
            {
                _report = [];
                _scanEnd = ScanEnd.Running;
                _scanStarted = _started;
                _scanFinished = null;
                _scanDryRun = _dryRun;
                _paceLine = null;
                _pace = null;
                _batch = 0;
                _batches = 0;
                _nextBatchAt = null;
            }

            var token = _cts.Token;
            _running = Task.Run(async () =>
            {
                var end = ScanEnd.Done;
                try
                {
                    await run(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    end = ScanEnd.Stopped;
                    SetMessage("Stopped.");
                }
                catch (AnimeThemesUnavailableException ex)
                {
                    end = ScanEnd.Failed;
                    _logger.LogWarning("AnimeThemes: {Message}", ex.Message);
                    SetMessage(ex.Message);
                }
                catch (Exception ex)
                {
                    end = ScanEnd.Failed;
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
                        if (kind is "Scan")
                        {
                            _scanEnd = end;
                            _scanFinished = _finished;
                            _nextBatchAt = null;
                        }
                    }

                    if (kind is "Scan")
                        Persist();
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

    /// <summary>Saves the scan the report comes from, so the page shows it after a restart. Never throws.</summary>
    private void Persist()
    {
        if (_store is null)
            return;
        ScanRecord record;
        lock (_lock)
        {
            if (_scanEnd is null)
                return;
            record = new ScanRecord
            {
                StartedAt = _scanStarted,
                FinishedAt = _scanEnd is ScanEnd.Running ? null : _scanFinished,
                SavedAt = _time.GetUtcNow(),
                DryRun = _scanDryRun,
                End = _scanEnd,
                Message = _message,
                LastBatchAt = _lastBatchAt,
                Report = [.. _report],
            };
        }

        try
        {
            _store.Save(record);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AnimeThemes: unable to save the last scan's report.");
        }
    }

    /// <summary>
    /// Scans the library: finds each series on AnimeThemes, decides per theme
    /// and, when enabled and not a dry run, fetches what is missing.
    /// </summary>
    internal async Task RunScanAsync(CancellationToken cancellationToken, bool forceDryRun = false, int confirmRemovals = 0)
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

        HoldMassRemovals(plans, confirmRemovals);

        // What a live scan writes: every theme to fetch, except downloads over the per-scan limit
        // (copies from the local collection are not limited). A dry run works it out the same way.
        var fetches = plans.SelectMany(p => p.Themes.Where(t => t.Action is ThemeAction.Fetch).Select(t => (plan: p, theme: t))).ToList();
        var local = fetches.Count > 0 ? LocalIndex(config.LocalCollectionPath) : new Dictionary<string, string>();
        var writes = new List<(SeriesPlan plan, ThemeDecision theme)>();
        var downloads = 0;
        foreach (var (plan, theme) in fetches)
        {
            theme.FromLocal = LocalCopy(theme, local) is not null;
            if (!theme.FromLocal && downloads >= config.MaxFetchesPerScan)
            {
                theme.Outcome = FetchOutcome.Deferred;
                theme.Reason = mayFetch
                    ? $"Not fetched yet: over this scan's limit of {config.MaxFetchesPerScan} downloads. The next scan continues."
                    : theme.Reason + $" Not in this scan: over its limit of {config.MaxFetchesPerScan} downloads; a later scan.";
                continue;
            }

            if (!theme.FromLocal)
                downloads++;
            else if (!mayFetch)
                theme.Reason += " From the local collection.";
            writes.Add((plan, theme));
        }

        var pace = Pace.From(config);
        var batches = pace.Batches(writes, w => w.plan.AnidbAnimeID);
        lock (_lock)
        {
            _report = plans;
            _pace = pace.Describe();
            _batches = batches.Count;
            _paceLine = !mayFetch && !pace.IsFast && writes.Count > 0
                ? $"Import pace ({pace.Describe()}): " + (batches.Count > 1 ? $"{batches.Count} batches over about {Pace.Minutes(pace.Wait * (batches.Count - 1))}." : "all in one batch.")
                : null;
        }

        if (!mayFetch)
        {
            lock (_lock)
            {
                _done = _total;
                _message = ScanSummary.Describe(plans, true, ScanEnd.Done, _paceLine);
            }

            return;
        }

        await Fetch(plans, writes, batches, pace, config, local, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The guard against a mass removal: when one scan would remove more of
    /// the plugin's records than <see cref="RemovalLimit"/> (and more than the
    /// admin confirmed), it removes none and says so.
    /// </summary>
    private void HoldMassRemovals(List<SeriesPlan> plans, int confirmRemovals)
    {
        var drops = plans.SelectMany(p => p.Themes).Where(t => t.Action is ThemeAction.Superseded).ToList();
        var ledger = _ledger.Entries.Count;
        var limit = RemovalLimit(ledger);
        if (drops.Count <= limit || drops.Count <= confirmRemovals)
            return;
        foreach (var t in drops)
        {
            t.HeldBack = true;
            t.Reason = $"You have your own {t.Slot}. Held back: this scan would remove {drops.Count} of the plugin's copies at once, more than {limit}, so it removes none. Check the report, then confirm on the page if it is meant.";
        }

        _logger.LogWarning("AnimeThemes: the scan would remove {Count} of the plugin's {Ledger} recorded files at once (the limit is {Limit}); none removed. Check the report and confirm on the page if it is meant.", drops.Count, ledger, limit);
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

    private async Task Fetch(List<SeriesPlan> plans, List<(SeriesPlan plan, ThemeDecision theme)> writes, IReadOnlyList<IReadOnlyList<(SeriesPlan plan, ThemeDecision theme)>> batches, Pace pace, AnimeThemesConfiguration config, Dictionary<string, string> local, CancellationToken cancellationToken)
    {
        var drop = PickDropFolder(config);
        if (drop is null && writes.Count > 0)
        {
            foreach (var (_, theme) in writes)
            {
                theme.Outcome = FetchOutcome.Failed;
                theme.ShortReason = "no drop folder";
                theme.Reason = "Not fetched: Shoko has no drop source folder to put it in.";
            }

            SetMessage("Shoko has no drop source folder (a managed folder of type Source). Add one, or pick one on this page.");
            return;
        }

        // The owner's own file arrived for a slot the plugin filled: the plugin's copy goes. First, so a paced import does not hold it up.
        var removed = 0;
        foreach (var (plan, theme) in plans.SelectMany(p => p.Themes.Where(t => t.Action is ThemeAction.Superseded && !t.HeldBack).Select(t => (p, t))))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_ledger.FindBySlot(plan.AnidbAnimeID, theme.Slot) is not { } entry)
                continue;
            var outcome = await RemoveIfUnchanged(entry, cancellationToken).ConfigureAwait(false);
            theme.Reason = outcome switch
            {
                RemoveOutcome.Removed => $"You now have your own {theme.Slot}; the plugin's copy was removed.",
                RemoveOutcome.Gone => $"You now have your own {theme.Slot}; the plugin's copy was already gone.",
                RemoveOutcome.Unknown => $"You have {theme.Slot}. The plugin could not find its copy, so its record is kept. If its drive is not away, rebuild the ledger to match it.",
                _ => $"You now have your own {theme.Slot}; the plugin's copy was changed since, so it was kept. Remove it by hand if you like.",
            };
            if (outcome is RemoveOutcome.Removed)
                removed++;
            else if (outcome is RemoveOutcome.Unknown)
                theme.Action = ThemeAction.Unknown;
        }

        foreach (var (_, theme) in writes)
            theme.Outcome = FetchOutcome.Pending;
        lock (_lock)
        {
            _removed = removed;
            _total = writes.Count;
            _done = 0;
        }

        Persist();
        var written = 0;
        var attempted = 0;
        var pause = false;
        for (var i = 0; i < batches.Count; i++)
        {
            // The pace: a wait after each batch, and before the first when the last batch (of any scan) was recent.
            var now = _time.GetUtcNow();
            DateTimeOffset? until = pace.IsFast ? null
                : i > 0 ? now + pace.Wait
                : _lastBatchAt is { } last && last + pace.Wait > now ? last + pace.Wait : null;
            if (until is { } next)
            {
                lock (_lock)
                {
                    _nextBatchAt = next;
                    _batch = i;
                    _message = i > 0
                        ? $"Batch {i} of {batches.Count} written. Waiting before the next batch, to spare AniDB (import pace {pace.Describe()})."
                        : $"Waiting before the first batch: the import pace ({pace.Describe()}) counts from the last batch written.";
                }

                Persist();
                var span = next - _time.GetUtcNow();
                if (span > TimeSpan.Zero)
                    await _delay(span, cancellationToken).ConfigureAwait(false);
                lock (_lock)
                    _nextBatchAt = null;
                pause = false;
            }

            lock (_lock)
                _batch = i + 1;
            var writtenBefore = written;
            foreach (var (plan, theme) in batches[i])
            {
                cancellationToken.ThrowIfCancellationRequested();

                // A polite pause after each download from AnimeThemes, before the next download.
                if (pause && !theme.FromLocal)
                {
                    await _delay(TimeSpan.FromSeconds(config.SecondsBetweenDownloads), cancellationToken).ConfigureAwait(false);
                    pause = false;
                }

                var where = batches.Count > 1 ? $"Batch {i + 1} of {batches.Count}: " : string.Empty;
                lock (_lock)
                    _message = where + (theme.FromLocal
                        ? $"copying {plan.Title} {theme.Slug} from the local collection ({written} of {writes.Count} written so far)…"
                        : $"fetching {plan.Title} {theme.Slug} ({written} of {writes.Count} written so far)…");
                var downloaded = await FetchOne(plan, theme, drop!, local, cancellationToken).ConfigureAwait(false);
                attempted++;
                if (theme.WrittenPath is not null)
                {
                    written++;
                    theme.Outcome = downloaded ? FetchOutcome.Downloaded : FetchOutcome.Copied;

                    // The pace counts from here already, should the batch be cut short by Stop or a restart.
                    lock (_lock)
                        _lastBatchAt = _time.GetUtcNow();
                    if (written == writtenBefore + 1)
                        Persist();
                }
                else
                {
                    theme.Outcome = FetchOutcome.Failed;
                }

                lock (_lock)
                {
                    _fetched = written;
                    _done = attempted;
                }

                if (downloaded)
                    pause = true;
            }

            lock (_lock)
                _lastBatchAt = _time.GetUtcNow();
            Persist();
        }

        lock (_lock)
        {
            _done = _total;
            _message = ScanSummary.Describe(plans, false, ScanEnd.Done)
                + (written > 0 ? " Shoko links each file to its AniDB credits entry once it has hashed it." : string.Empty);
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

    /// <summary>Free space kept on the drop folder's drive: 1 GB beyond the file being written.</summary>
    public const long FreeSpaceMargin = 1L << 30;

    /// <summary>The free bytes on the drive holding a folder, or null when it cannot be told; tests swap it.</summary>
    internal Func<string, long?> FreeSpace { get; set; } = DriveFreeSpace;

    private static long? DriveFreeSpace(string folder)
    {
        try
        {
            return new DriveInfo(folder).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string Megabytes(long bytes) => $"{bytes / (1024 * 1024)} MB";

    /// <summary>Fetches one theme. Returns whether it went over the network.</summary>
    private async Task<bool> FetchOne(SeriesPlan plan, ThemeDecision theme, DropFolder drop, Dictionary<string, string> local, CancellationToken cancellationToken)
    {
        var name = theme.FileName;
        if (string.IsNullOrEmpty(name) || theme.Url is null || theme.AnidbEpisodeID is null || theme.Video is null)
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = "Not fetched: incomplete decision.";
            theme.ShortReason = "incomplete decision";
            return false;
        }

        if (!_library.IsAllowedExtension(name))
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = $"Not fetched: Shoko does not import {Path.GetExtension(name)} files. Add it to Shoko's video extensions first.";
            theme.ShortReason = $"Shoko does not import {Path.GetExtension(name)}";
            return false;
        }

        var dir = Path.Combine(drop.Path, "AnimeThemes");
        var target = Path.Combine(dir, name);
        if (File.Exists(target) || Directory.Exists(target))
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = $"Not fetched: something is already at {target}; it is never overwritten.";
            theme.ShortReason = "a file of that name is in the drop folder";
            return false;
        }

        var needed = (theme.ExpectedSize > 0 ? theme.ExpectedSize : AnimeThemesClient.MaxUnknownSize) + FreeSpaceMargin;
        if (FreeSpace(drop.Path) is { } free && free < needed)
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = $"Not fetched: the drop folder's drive has {Megabytes(free)} free; this file needs {Megabytes(needed - FreeSpaceMargin)} and {Megabytes(FreeSpaceMargin)} is kept spare.";
            theme.ShortReason = "drop folder's drive is nearly full";
            return false;
        }

        RemoveLeftovers(dir, name);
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
                    (size, sha) = await _source.DownloadAsync(theme.Url, theme.ExpectedSize, output, cancellationToken).ConfigureAwait(false);
                }
            }

            if (sha.Length is 0)
                sha = await ThemeLedger.HashFile(temp, cancellationToken).ConfigureAwait(false);
            if (theme.ExpectedSize > 0 && size != theme.ExpectedSize)
            {
                theme.Action = ThemeAction.Skip;
                theme.Reason = $"Not fetched: got {size} bytes, AnimeThemes said {theme.ExpectedSize}.";
                theme.ShortReason = "wrong size";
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
                theme.ShortReason = "a file of that name is in the drop folder";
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
            theme.ShortReason = "AnimeThemes refused or failed";
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            theme.Action = ThemeAction.Skip;
            theme.Reason = "Not fetched: " + ex.Message;
            theme.ShortReason = "could not write the file";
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

    /// <summary>
    /// Removes the partial files of this very theme that a killed Shoko left:
    /// the theme's file name, then the eight characters and <c>.part</c> that
    /// <see cref="FetchOne"/> adds, in the plugin's own folder.
    /// </summary>
    private void RemoveLeftovers(string dir, string name)
    {
        try
        {
            if (!Directory.Exists(dir))
                return;
            foreach (var file in Directory.EnumerateFiles(dir, "*.part").ToList())
            {
                var rest = Path.GetFileName(file);
                if (rest.Length == name.Length + 14 && rest.StartsWith(name + ".", StringComparison.Ordinal) && rest[^5] is '.'
                    && rest.AsSpan(name.Length + 1, 8).IndexOfAnyExcept("0123456789abcdef") < 0)
                    File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogDebug(ex, "AnimeThemes: unable to remove partial files in {Folder}.", dir);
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

        /// <summary>Not found, and the entry cannot be checked (<see cref="LedgerEntry.CanBeChecked"/>) or it may still exist (<see cref="ILibrary.MayStillExist"/>); the record is kept.</summary>
        Unknown,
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
        int removed = 0, gone = 0, kept = 0, unknown = 0;
        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (await RemoveIfUnchanged(entry, cancellationToken).ConfigureAwait(false))
            {
                case RemoveOutcome.Removed: removed++; break;
                case RemoveOutcome.Gone: gone++; break;
                case RemoveOutcome.Unknown: unknown++; break;
                default: kept++; break;
            }

            lock (_lock)
            {
                _done++;
                _removed = removed;
            }
        }

        SetMessage($"Undo: removed {removed} file(s)" + (gone > 0 ? $", {gone} were already gone" : string.Empty)
            + (kept > 0 ? $", kept {kept} that changed since the plugin wrote them" : string.Empty)
            + (unknown > 0 ? $", kept the records of {unknown} it could not find (if a drive is away, undo again once it is back; else rebuild the ledger to match them)" : string.Empty) + ".");
    }

    internal async Task<RemoveOutcome> RemoveIfUnchanged(LedgerEntry entry, CancellationToken cancellationToken)
    {
        var located = _library.Locate(entry);
        if (located is null || !File.Exists(located.Path))
        {
            // Without Shoko's file ID the file may only have moved, and a drive that is away looks like a deleted file: never drop the record on a guess.
            if (!entry.CanBeChecked(File.Exists) || _library.MayStillExist(entry))
                return RemoveOutcome.Unknown;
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

    /// <summary>
    /// Rebuilds the ledger from Shoko: the plugin's files Shoko still knows
    /// (their release came from the plugin) that the ledger lacks get their
    /// record back, so undo covers them again. A record that cannot be
    /// checked gets its Shoko IDs. A theme the ledger already has is left out.
    /// </summary>
    internal async Task RunRebuildAsync(bool dryRun, CancellationToken cancellationToken)
    {
        var report = new RebuildReport { DryRun = dryRun };
        var files = _library.FindPluginFiles()
            .OrderBy(f => f.AnidbAnimeID).ThenBy(f => f.AnidbEpisodeID).ThenBy(f => f.ShokoVideoID)
            .ToList();
        report.Found = files.Count;
        lock (_lock)
        {
            _total = files.Count;
            _rebuild = null;
        }

        var themes = new HashSet<(int, int)>();
        foreach (var f in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = await RebuildOne(f, themes, dryRun, report, cancellationToken).ConfigureAwait(false);
            if (item is not null)
                report.Items.Add(item);
            lock (_lock)
            {
                _done++;
                _message = (dryRun ? "Checking" : "Restoring") + $" the plugin's files in Shoko ({_done} of {_total})…";
            }
        }

        report.FinishedAt = _time.GetUtcNow();
        if (!dryRun && report.Restore + report.Match > 0)
            _logger.LogInformation("AnimeThemes: ledger rebuild restored {Restored} record(s) and matched {Matched}.", report.Restore, report.Match);
        lock (_lock)
        {
            _rebuild = report;
            _message = report.Summary;
        }
    }

    private async Task<RebuildItem?> RebuildOne(PluginFile f, HashSet<(int, int)> themes, bool dryRun, RebuildReport report, CancellationToken cancellationToken)
    {
        var slot = RebuildReport.SlotOfSlug(f.Slug);
        RebuildItem Item(RebuildAction action, string reason) => new()
        {
            Action = action,
            Path = f.Path,
            AnidbAnimeID = f.AnidbAnimeID,
            AnidbEpisodeID = f.AnidbEpisodeID,
            Slug = f.Slug,
            Reason = reason,
        };

        if (f.Problem is not null || f.ShokoFileID is not { } fileID || string.IsNullOrEmpty(f.Path))
            return Item(RebuildAction.LeftOut, f.Problem ?? "Shoko has no file of it on disk.");
        if (_ledger.FindByFileID(fileID) is not null || _ledger.IsPluginFile(f.Path))
        {
            report.AlreadyInLedger++;
            return null;
        }

        var key = (f.AnidbAnimeID, f.AnidbEpisodeID);
        var first = themes.Add(key);
        if (_ledger.FindByCredit(f.AnidbAnimeID, f.AnidbEpisodeID) is { } kept)
        {
            // A record that cannot be checked, for this very AnimeThemes video: this is its file.
            if (first && !kept.CanBeChecked(File.Exists) && kept.VideoID == f.VideoID && kept.Size == f.Size)
            {
                if (!dryRun)
                {
                    _ledger.Update(kept, e =>
                    {
                        e.ShokoFileID = fileID;
                        e.ShokoVideoID = f.ShokoVideoID;
                        e.CurrentPath = ThemeLedger.SamePath(f.Path, e.Path) ? null : f.Path;
                        if (!string.IsNullOrEmpty(f.Ed2k))
                            e.Ed2k = f.Ed2k;
                    });
                }

                return Item(RebuildAction.Match, dryRun ? "Would fill in the kept record's Shoko IDs." : "Filled in the kept record's Shoko IDs.");
            }

            return Item(RebuildAction.Duplicate, "The ledger already has a file for this theme; this one is left out.");
        }

        if (!first)
            return Item(RebuildAction.Duplicate, "Shoko has another of the plugin's files for this theme; only one is restored.");
        if (slot is null)
            return Item(RebuildAction.LeftOut, "Its release has no theme slug.");
        if (dryRun)
            return Item(RebuildAction.Restore, "Would restore its record.");

        string sha;
        try
        {
            var size = new FileInfo(f.Path).Length;
            if (size != f.Size)
                return Item(RebuildAction.LeftOut, "Its size on disk differs from Shoko's.");
            sha = await ThemeLedger.HashFile(f.Path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "AnimeThemes: unable to read {Path} for the ledger rebuild.", f.Path);
            return Item(RebuildAction.LeftOut, "It could not be read.");
        }

        var added = _ledger.TryAdd(new LedgerEntry
        {
            Path = f.Path,
            Size = f.Size,
            Sha256 = sha,
            Ed2k = f.Ed2k,
            ShokoVideoID = f.ShokoVideoID,
            ShokoFileID = fileID,
            AnidbAnimeID = f.AnidbAnimeID,
            AnidbEpisodeID = f.AnidbEpisodeID,
            Kind = slot.Value.Kind,
            Number = slot.Value.Number,
            Slug = f.Slug,
            VideoID = f.VideoID,
            Basename = f.Basename,
            Creditless = f.Creditless,
            Source = f.Source,
            Resolution = f.Resolution,
            AudioOnly = f.AudioOnly,
            WrittenAt = _time.GetUtcNow(),
        });
        return added
            ? Item(RebuildAction.Restore, "Restored its record.")
            : Item(RebuildAction.Duplicate, "The ledger already has a file for this theme; this one is left out.");
    }
}
