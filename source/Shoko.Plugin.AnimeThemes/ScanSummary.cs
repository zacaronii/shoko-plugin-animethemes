// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>Where a scan is: running, or how it ended.</summary>
public static class ScanEnd
{
    /// <summary>Still running.</summary>
    public const string Running = "Running";

    /// <summary>Finished.</summary>
    public const string Done = "Done";

    /// <summary>Stopped from the page.</summary>
    public const string Stopped = "Stopped";

    /// <summary>Ended by an error.</summary>
    public const string Failed = "Failed";

    /// <summary>Shoko stopped while it ran.</summary>
    public const string Interrupted = "Interrupted";
}

/// <summary>
/// The report's one-paragraph summary. A dry run speaks in the future tense
/// (what a live scan would do); a live scan in the past tense (what it did).
/// </summary>
public static class ScanSummary
{
    /// <summary>The summary of a scan's report.</summary>
    /// <param name="report">The per-series plans.</param>
    /// <param name="dryRun">Whether the scan only listed.</param>
    /// <param name="end">A <see cref="ScanEnd"/> value.</param>
    /// <param name="pace">For a dry run, how the writes would be paced ("in 39 batches ..."); null leaves it out.</param>
    public static string Describe(IReadOnlyList<SeriesPlan> report, bool dryRun, string end, string? pace = null)
    {
        var themes = report.SelectMany(p => p.Themes).ToList();
        int Count(Func<ThemeDecision, bool> f) => themes.Count(f);
        var yours = Count(t => t.Action is ThemeAction.Owned);
        var before = Count(t => t.Action is ThemeAction.AlreadyFetched);
        var skipped = themes.Where(t => t.Action is ThemeAction.Skip && t.Outcome is not FetchOutcome.Failed).ToList();
        var failed = themes.Where(t => t.Outcome is FetchOutcome.Failed).ToList();
        var superseded = Count(t => t.Action is ThemeAction.Superseded && !t.HeldBack);
        var held = Count(t => t.Action is ThemeAction.Superseded && t.HeldBack);
        var unknown = Count(t => t.Action is ThemeAction.Unknown);
        var deferred = Count(t => t.Action is ThemeAction.Fetch && t.Outcome is FetchOutcome.Deferred);
        var had = yours + before;
        var hadDetail = yours > 0 && before > 0 ? $" ({yours} yours, {before} fetched by the plugin before)" : before > 0 ? " (fetched by the plugin before)" : string.Empty;
        var parts = new List<string>();

        if (dryRun)
        {
            var download = Count(t => t.Action is ThemeAction.Fetch && !t.FromLocal && t.Outcome is not FetchOutcome.Deferred);
            var copy = Count(t => t.Action is ThemeAction.Fetch && t.FromLocal);
            var series = report.Count(p => p.Themes.Any(t => t.Action is ThemeAction.Fetch && t.Outcome is not FetchOutcome.Deferred));
            var writes = new List<string>();
            if (download > 0)
                writes.Add($"fetch {download} theme(s) from AnimeThemes");
            if (copy > 0)
                writes.Add($"copy {copy} from the local collection");
            parts.Add(writes.Count > 0 ? $"a live scan would {string.Join(" and ", writes)}, across {series} series" : "a live scan would fetch nothing");
            if (deferred > 0)
                parts.Add($"{deferred} more would wait for later scans (over the per-scan download limit)");
            if (had > 0)
                parts.Add($"you already have {had}{hadDetail}");
            if (skipped.Count > 0)
                parts.Add($"it would skip {skipped.Count} ({Reasons(skipped)})");
            if (superseded > 0)
                parts.Add($"it would remove {superseded} of the plugin's copies that your own files replace");
            if (held > 0)
                parts.Add($"it would hold back {held} removals of the plugin's copies: more than one scan may remove at once, so it would remove none until you confirm");
            if (unknown > 0)
                parts.Add($"it would keep {unknown} of the plugin's records it cannot match to a file (rebuild the ledger to match them)");
            var text = "Dry run: " + string.Join("; ", parts) + ".";
            if (pace is not null && download + copy > 0)
                text += " " + pace;
            return text + " Nothing was written.";
        }

        var downloaded = Count(t => t.Outcome is FetchOutcome.Downloaded);
        var copied = Count(t => t.Outcome is FetchOutcome.Copied);
        var pending = Count(t => t.Outcome is FetchOutcome.Pending);
        var running = end is ScanEnd.Running;
        parts.Add($"fetched {downloaded} theme(s) from AnimeThemes" + (copied > 0 ? $", copied {copied} from the local collection" : string.Empty));
        if (had > 0)
            parts.Add($"already had {had}{hadDetail}");
        if (skipped.Count > 0)
            parts.Add($"skipped {skipped.Count} ({Reasons(skipped)})");
        if (failed.Count > 0)
            parts.Add($"failed {failed.Count} ({Reasons(failed)})");
        if (superseded > 0)
            parts.Add($"removed {superseded} of the plugin's copies that your own files replace");
        if (held > 0)
            parts.Add($"held back {held} removals of the plugin's copies: more than one scan may remove at once, so none were removed (confirm on the page if it is meant)");
        if (unknown > 0)
            parts.Add($"kept {unknown} of the plugin's records it cannot match to a file (rebuild the ledger to match them)");
        if (pending > 0)
        {
            parts.Add(end switch
            {
                ScanEnd.Running => $"{pending} wait for later batches",
                ScanEnd.Stopped => $"{pending} not written: the scan was stopped, the next scan picks them up",
                ScanEnd.Interrupted => $"{pending} not written: Shoko stopped during the scan, the next scan picks them up",
                _ => $"{pending} not written: the scan ended early, the next scan picks them up",
            });
        }

        if (deferred > 0)
            parts.Add($"{deferred} left for the next scan (over the per-scan download limit)");
        return (running ? "Live scan so far: " : "Live scan: ") + string.Join("; ", parts) + ".";
    }

    /// <summary>"31 no AniDB credits entry, 9 no audio file", most common first.</summary>
    private static string Reasons(IEnumerable<ThemeDecision> themes)
        => string.Join(", ", themes
            .GroupBy(t => t.ShortReason ?? "other")
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Count()} {g.Key}"));
}
