// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>What the plan says for one theme.</summary>
public enum ThemeAction
{
    /// <summary>The plugin would fetch (or fetched) this theme.</summary>
    Fetch,

    /// <summary>The owner already has it; never touched.</summary>
    Owned,

    /// <summary>The plugin fetched it before.</summary>
    AlreadyFetched,

    /// <summary>Left out for another reason, given in the decision.</summary>
    Skip,

    /// <summary>The owner now has their own; the plugin's earlier copy goes (unless changed).</summary>
    Superseded,

    /// <summary>
    /// The owner has the slot, and the plugin has a record of a copy it
    /// cannot find (no Shoko file ID, not at its path). The record is kept.
    /// </summary>
    Unknown,
}

/// <summary>What happened to a theme the plan fetches, in a live scan (or, for <see cref="Deferred"/>, would happen).</summary>
public enum FetchOutcome
{
    /// <summary>Nothing yet (or not a theme to fetch).</summary>
    None,

    /// <summary>Downloaded from AnimeThemes and handed to Shoko.</summary>
    Downloaded,

    /// <summary>Copied from the local collection and handed to Shoko.</summary>
    Copied,

    /// <summary>Tried and not written; the reason says why.</summary>
    Failed,

    /// <summary>Over the per-scan download limit: a later scan fetches it.</summary>
    Deferred,

    /// <summary>Waiting for a later batch of a paced import.</summary>
    Pending,
}

/// <summary>One theme's decision.</summary>
public sealed class ThemeDecision
{
    /// <summary>The theme's slug: OP1, ED.</summary>
    public required string Slug { get; init; }

    /// <summary>The theme's kind.</summary>
    public required ThemeKind Kind { get; init; }

    /// <summary>The slot matched against credits.</summary>
    public required CreditSlot Slot { get; init; }

    /// <summary>The song, when known.</summary>
    public string? Song { get; init; }

    /// <summary>What the plan does.</summary>
    public required ThemeAction Action { get; set; }

    /// <summary>Why, in words.</summary>
    public required string Reason { get; set; }

    /// <summary>The AniDB credits episode the file is linked to.</summary>
    public int? AnidbEpisodeID { get; init; }

    /// <summary>That episode's title.</summary>
    public string? CreditTitle { get; init; }

    /// <summary>The chosen entry's version.</summary>
    public int? Version { get; init; }

    /// <summary>The chosen video.</summary>
    public AtVideo? Video { get; init; }

    /// <summary>Whether the audio file is fetched instead of the video.</summary>
    public bool AudioOnly { get; init; }

    /// <summary>The file name to write.</summary>
    public string? FileName => Video is null ? null : AudioOnly && Video.Audio is { } a ? SafeName(a.Basename) : SafeName(Video.Basename);

    /// <summary>The URL to fetch.</summary>
    public string? Url => Video is null ? null : AudioOnly && Video.Audio is { } a ? a.Link : Video.Link;

    /// <summary>The expected size, when AnimeThemes gives it.</summary>
    public long ExpectedSize => Video is null ? 0 : AudioOnly && Video.Audio is { } a ? a.Size : Video.Size;

    /// <summary>The path the file was written to, after a fetch.</summary>
    public string? WrittenPath { get; set; }

    /// <summary>What happened to it in the scan (live), or Deferred when over the download limit.</summary>
    public FetchOutcome Outcome { get; set; }

    /// <summary>Whether the local collection has it, so it is copied instead of downloaded.</summary>
    public bool FromLocal { get; set; }

    /// <summary>
    /// A removal (<see cref="ThemeAction.Superseded"/>) held back because the
    /// scan would remove more of the plugin's records than it may at once.
    /// </summary>
    public bool HeldBack { get; set; }

    /// <summary>A short reason for a skip or a failure, for the report's counts ("no AniDB credits entry").</summary>
    public string? ShortReason { get; set; }

    internal static string SafeName(string name)
    {
        var file = Path.GetFileName(name.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars())
            file = file.Replace(c, '_');
        return file.Trim().TrimStart('.');
    }
}

/// <summary>One series' plan.</summary>
public sealed class SeriesPlan
{
    /// <summary>Shoko's series ID.</summary>
    public required int ShokoSeriesID { get; init; }

    /// <summary>AniDB's anime ID.</summary>
    public required int AnidbAnimeID { get; init; }

    /// <summary>Shoko's title.</summary>
    public required string Title { get; init; }

    /// <summary>The AnimeThemes anime, when found.</summary>
    public string? AnimeThemesSlug { get; set; }

    /// <summary>How it was found: aniDB, AniList, MyAnimeList.</summary>
    public string? FoundBy { get; set; }

    /// <summary>A note for the whole series (not found, out of scope).</summary>
    public string? Note { get; set; }

    /// <summary>The theme decisions.</summary>
    [System.Text.Json.Serialization.JsonObjectCreationHandling(System.Text.Json.Serialization.JsonObjectCreationHandling.Populate)]
    public List<ThemeDecision> Themes { get; } = [];

    /// <summary>How many themes the plan fetches.</summary>
    public int FetchCount => Themes.Count(t => t.Action is ThemeAction.Fetch);
}

/// <summary>
/// Decides, for one series and its AnimeThemes anime, which themes to fetch.
/// Fill only: a theme the owner has in any form is never fetched.
/// </summary>
public static class Planner
{
    /// <summary>
    /// The owner's slots: credits episodes with a file that is not the
    /// plugin's own, creditless file names (NCOP1, Creditless ED) among the
    /// series' files and the unrecognized files beside them, and files whose
    /// release says creditless.
    /// </summary>
    public static IReadOnlySet<CreditSlot> OwnedSlots(SeriesSnapshot series, Func<string, bool> isPluginFile)
    {
        var owned = new HashSet<CreditSlot>();
        foreach (var credit in series.Credits)
        {
            if (credit.FilePaths.Count is 0 || credit.FilePaths.All(isPluginFile))
                continue;
            if (Credits.FromAnidbTitle(credit.Title) is { } c)
                owned.Add(c.Slot);
        }

        foreach (var path in series.FilePaths.Concat(series.CreditlessFlags))
        {
            if (isPluginFile(path))
                continue;
            if (Credits.FromCreditlessFileName(path) is { } slot)
                owned.Add(slot);
        }

        return owned;
    }

    /// <summary>
    /// The plan for one series.
    /// </summary>
    /// <param name="plan">The plan to fill.</param>
    /// <param name="series">The series.</param>
    /// <param name="anime">Its AnimeThemes anime.</param>
    /// <param name="config">The settings.</param>
    /// <param name="ledger">The plugin's own files.</param>
    /// <param name="exists">Whether a file is on disk (default: the real disk).</param>
    public static void Decide(SeriesPlan plan, SeriesSnapshot series, AtAnime anime, AnimeThemesConfiguration config, ThemeLedger ledger, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        plan.AnimeThemesSlug = anime.Slug;
        var owned = OwnedSlots(series, ledger.IsPluginFile);
        foreach (var theme in anime.Themes.OrderBy(t => t.Kind).ThenBy(t => t.Number).ThenBy(t => t.Slug, StringComparer.Ordinal))
        {
            var slot = new CreditSlot(theme.Kind, theme.Number);
            if (!config.Wants(theme.Kind))
                continue;
            // Two AnimeThemes themes on one slot (OP1 and OP1-Uncensored): the first wins.
            if (plan.Themes.Any(t => t.Slot == slot))
                continue;

            var decision = DecideTheme(series, theme, slot, owned, config, ledger, exists);
            plan.Themes.Add(decision);
        }
    }

    private static ThemeDecision DecideTheme(SeriesSnapshot series, AtTheme theme, CreditSlot slot, IReadOnlySet<CreditSlot> owned, AnimeThemesConfiguration config, ThemeLedger ledger, Func<string, bool> exists)
    {
        ThemeDecision Make(ThemeAction action, string reason, int? episodeID = null, string? creditTitle = null, AtEntry? entry = null, AtVideo? video = null, string? why = null) => new()
        {
            Slug = theme.Slug,
            Kind = theme.Kind,
            Slot = slot,
            Song = theme.SongTitle,
            Action = action,
            Reason = reason,
            AnidbEpisodeID = episodeID,
            CreditTitle = creditTitle,
            Version = entry?.VersionNumber,
            Video = video,
            AudioOnly = config.AudioOnly,
            ShortReason = why,
        };

        if (owned.Contains(slot))
        {
            var mine = ledger.FindBySlot(series.AnidbAnimeID, slot);
            if (mine is null)
                return Make(ThemeAction.Owned, $"You have {slot} already; yours wins.");
            // Never "replaced" on a guess: the file that looks like yours may be the plugin's own copy, moved.
            return mine.CanBeChecked(exists)
                ? Make(ThemeAction.Superseded, $"You now have your own {slot}; the plugin's copy is removed so nothing is doubled.", mine.AnidbEpisodeID)
                : Make(ThemeAction.Unknown, $"You have {slot}. The plugin's record of its copy has no Shoko file ID and the file is not at its path, so it cannot tell its copy from yours. The record is kept. Rebuild the ledger to match it.", mine.AnidbEpisodeID, why: "plugin's copy not matched in Shoko");
        }

        var entry = PickEntry(theme, series.OwnedEpisodes, config);
        if (entry is null)
            return Make(ThemeAction.Skip, theme.Entries.Count is 0 ? "AnimeThemes has no version of this theme." : "Every version is marked NSFW or spoiler, and those are skipped.",
                why: theme.Entries.Count is 0 ? "no version on AnimeThemes" : "only NSFW or spoiler versions");

        var credit = PickCredit(series.Credits, slot, entry.VersionNumber);
        if (credit is null)
            return Make(ThemeAction.Skip, $"AniDB lists no credits entry for {slot}, so Shoko has nowhere to put it.", entry: entry, why: "no AniDB credits entry");

        if (credit.FilePaths.Count > 0)
        {
            return credit.FilePaths.All(ledger.IsPluginFile)
                ? Make(ThemeAction.AlreadyFetched, "Fetched by this plugin before.", credit.AnidbEpisodeID, credit.Title, entry)
                : Make(ThemeAction.Owned, $"\"{credit.Title}\" already has a file; yours wins.", credit.AnidbEpisodeID, credit.Title, entry);
        }

        if (ledger.FindByCredit(series.AnidbAnimeID, credit.AnidbEpisodeID) is not null)
            return Make(ThemeAction.AlreadyFetched, "Fetched by this plugin; Shoko has not linked it yet.", credit.AnidbEpisodeID, credit.Title, entry);

        var video = PickVideo(entry.Videos, config);
        if (video is null)
        {
            var what = config.CreditlessOnly ? "no creditless video" : "no video";
            return Make(ThemeAction.Skip, $"Version {entry.VersionNumber} has {what} at {config.MaxResolution}p or lower.", credit.AnidbEpisodeID, credit.Title, entry, why: config.CreditlessOnly ? "no creditless video" : "no video at the resolution limit");
        }

        if (config.AudioOnly && video.Audio is null)
            return Make(ThemeAction.Skip, "AnimeThemes has no audio file for this video.", credit.AnidbEpisodeID, credit.Title, entry, why: "no audio file");

        var label = $"{(video.Nc ? "creditless" : "with credits")}, {video.Source ?? "unknown source"}, {video.Resolution?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}p";
        return Make(ThemeAction.Fetch, $"Missing; would fetch {label} as \"{credit.Title}\".", credit.AnidbEpisodeID, credit.Title, entry, video);
    }

    /// <summary>
    /// The version used for the most of the owner's episodes; on a tie the
    /// lowest version. NSFW and spoiler versions are left out when the settings say so.
    /// </summary>
    public static AtEntry? PickEntry(AtTheme theme, IReadOnlySet<int> ownedEpisodes, AnimeThemesConfiguration config)
    {
        return theme.Entries
            .Where(e => !(config.SkipNsfw && e.Nsfw))
            .Where(e => !(config.SkipSpoilers && e.Spoiler))
            .Where(e => e.Videos.Count > 0)
            .OrderByDescending(e => Credits.ParseEpisodes(e.Episodes).Count(ownedEpisodes.Contains))
            .ThenBy(e => e.VersionNumber)
            .ThenBy(e => e.ID)
            .FirstOrDefault();
    }

    /// <summary>
    /// The AniDB credits episode for a slot: the only one, or for lettered
    /// entries (1a, 1b) the letter of the version (v2 is b), else the first.
    /// </summary>
    public static CreditEpisode? PickCredit(IReadOnlyList<CreditEpisode> credits, CreditSlot slot, int version)
    {
        var matches = credits
            .Select(c => (credit: c, parsed: Credits.FromAnidbTitle(c.Title)))
            .Where(t => t.parsed is { } p && p.Slot == slot)
            .OrderBy(t => t.parsed!.Value.Letter ?? ' ')
            .ThenBy(t => t.credit.AnidbEpisodeID)
            .ToList();
        if (matches.Count is 0)
            return null;
        if (matches.Count is 1)
            return matches[0].credit;
        var letter = (char)('a' + Math.Clamp(version, 1, 26) - 1);
        return matches.FirstOrDefault(t => t.parsed!.Value.Letter == letter).credit ?? matches[0].credit;
    }

    /// <summary>
    /// The best video: creditless first, then Blu-ray, then the highest
    /// resolution up to the limit, then no lyrics, no dialogue subtitles and no
    /// overlap with the episode.
    /// </summary>
    public static AtVideo? PickVideo(IReadOnlyList<AtVideo> videos, AnimeThemesConfiguration config)
    {
        return videos
            .Where(v => (v.Resolution ?? 0) <= config.MaxResolution)
            .Where(v => !config.CreditlessOnly || v.Nc)
            .OrderByDescending(v => v.Nc)
            .ThenByDescending(v => string.Equals(v.Source, "BD", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(v => v.Resolution ?? 0)
            .ThenBy(v => v.Lyrics)
            .ThenBy(v => v.Subbed)
            .ThenBy(v => OverlapRank(v.Overlap))
            .ThenBy(v => v.ID)
            .FirstOrDefault();
    }

    private static int OverlapRank(string? overlap) => overlap?.ToUpperInvariant() switch
    {
        null or "NONE" => 0,
        "TRANS" or "TRANSITION" => 1,
        _ => 2,
    };
}
