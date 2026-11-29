// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>One file the last scan's plan still needs, named as in AnimeThemes' collection.</summary>
/// <param name="Name">The file name: the basename of the chosen video's (or audio's) link, e.g. ChainsawMan-OP1.webm.</param>
/// <param name="Size">The size AnimeThemes gives, in bytes (0 when unknown).</param>
/// <param name="AnidbAnimeID">The series' AniDB anime ID.</param>
/// <param name="Slug">The theme: OP1, ED2.</param>
/// <param name="Series">Shoko's title of the series.</param>
public sealed record NeededFile(string Name, long Size, int AnidbAnimeID, string Slug, string Series);

/// <summary>The needed-files list with its totals.</summary>
/// <param name="Scanned">Whether there is a scan to take the list from.</param>
/// <param name="Running">Whether a scan or undo is running (the list may change when it ends).</param>
/// <param name="ScannedAt">When the scan the list comes from ended.</param>
/// <param name="Count">How many files.</param>
/// <param name="TotalSize">Their total size in bytes.</param>
/// <param name="Files">The files, by name.</param>
public sealed record NeededFilesList(bool Scanned, bool Running, DateTimeOffset? ScannedAt, int Count, long TotalSize, IReadOnlyList<NeededFile> Files);

/// <summary>
/// The files a bulk first fill needs from AnimeThemes' backup torrent: every
/// theme the plan would fetch and has not written yet. The names are the ones
/// the "Local AnimeThemes collection" is matched by, so selecting exactly these
/// in a torrent client and pointing the setting at its folder lets the next
/// scan copy instead of download.
/// </summary>
public static class NeededFiles
{
    /// <summary>The list from a scan's report.</summary>
    public static IReadOnlyList<NeededFile> From(IEnumerable<SeriesPlan> report)
        => report
            .SelectMany(p => p.Themes
                .Where(t => t.Action is ThemeAction.Fetch && t.WrittenPath is null && !string.IsNullOrEmpty(t.FileName))
                .Select(t => new NeededFile(t.FileName!, t.ExpectedSize, p.AnidbAnimeID, t.Slug, p.Title)))
            .GroupBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>The list with its totals, from the service's status.</summary>
    public static NeededFilesList From(RunStatus status)
    {
        var files = From(status.Report);
        var scanned = status.Report.Count > 0 || (status.Kind is "Scan" && status.FinishedAt is not null) || status.LastScanAt is not null;
        return new NeededFilesList(scanned, status.State is not "Idle", scanned ? status.LastScanAt ?? status.FinishedAt : null, files.Count, files.Sum(f => f.Size), files);
    }

    /// <summary>Plain text: one file name per line.</summary>
    public static string Text(IReadOnlyList<NeededFile> files)
    {
        var text = new StringBuilder();
        foreach (var f in files)
            text.Append(f.Name).Append('\n');
        return text.ToString();
    }

    /// <summary>Tab-separated, with a header line: name, size, anidb, slug, series.</summary>
    public static string Tsv(IReadOnlyList<NeededFile> files)
    {
        var text = new StringBuilder("name\tsize\tanidb\tslug\tseries\n");
        foreach (var f in files)
            text.Append(f.Name).Append('\t').Append(f.Size).Append('\t').Append(f.AnidbAnimeID).Append('\t').Append(f.Slug).Append('\t').Append(Clean(f.Series)).Append('\n');
        return text.ToString();
    }

    private static string Clean(string value) => value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}
