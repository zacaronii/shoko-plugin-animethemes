// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>One AniDB credits episode of a series and the files linked to it.</summary>
/// <param name="AnidbEpisodeID">AniDB's episode ID.</param>
/// <param name="Title">AniDB's title ("Opening 1a").</param>
/// <param name="FilePaths">The absolute paths of the files linked to it.</param>
public sealed record CreditEpisode(int AnidbEpisodeID, string Title, IReadOnlyList<string> FilePaths);

/// <summary>What the plugin needs to know of one Shoko series.</summary>
/// <param name="ShokoSeriesID">Shoko's ID.</param>
/// <param name="AnidbAnimeID">AniDB's anime ID.</param>
/// <param name="Title">Shoko's title.</param>
/// <param name="Credits">AniDB's credits episodes.</param>
/// <param name="OwnedEpisodes">The regular episode numbers that have a file.</param>
/// <param name="FilePaths">Every file of the series, plus unrecognized files in the same folders.</param>
/// <param name="CreditlessFlags">Paths of the series' files whose release says creditless, with the episode titles they are linked to.</param>
public sealed record SeriesSnapshot(
    int ShokoSeriesID,
    int AnidbAnimeID,
    string Title,
    IReadOnlyList<CreditEpisode> Credits,
    IReadOnlySet<int> OwnedEpisodes,
    IReadOnlyList<string> FilePaths,
    IReadOnlyList<string> CreditlessFlags);

/// <summary>A Shoko managed folder files may be dropped in.</summary>
public sealed record DropFolder(int ID, string Name, string Path, bool Watched);

/// <summary>Where one of the plugin's files is now, as Shoko knows it.</summary>
/// <param name="Path">The absolute path.</param>
/// <param name="ShokoFileID">Shoko's file location ID, when Shoko knows the file.</param>
public sealed record LocatedFile(string Path, int? ShokoFileID);

/// <summary>
/// A file Shoko knows as one of the plugin's: its video's release came from
/// the plugin's release provider. For rebuilding the ledger.
/// </summary>
/// <param name="ShokoVideoID">Shoko's video ID.</param>
/// <param name="ShokoFileID">Shoko's file location ID of the plugin's copy; null when it cannot be told (see <paramref name="Problem"/>).</param>
/// <param name="Path">The absolute path of that location.</param>
/// <param name="Size">The size in bytes.</param>
/// <param name="Ed2k">The ED2K hash.</param>
/// <param name="VideoID">The AnimeThemes video ID.</param>
/// <param name="AnidbAnimeID">The AniDB anime.</param>
/// <param name="AnidbEpisodeID">The AniDB credits episode.</param>
/// <param name="Slug">The AnimeThemes theme slug (OP1, ED).</param>
/// <param name="Basename">The AnimeThemes basename.</param>
/// <param name="Creditless">Whether the video is creditless.</param>
/// <param name="Source">The video's source (BD, WEB).</param>
/// <param name="Resolution">The video's height.</param>
/// <param name="AudioOnly">Whether it is the audio-only file.</param>
/// <param name="Problem">Why it cannot be restored (no file on disk, or more than one location and none clearly the plugin's); null when it can.</param>
public sealed record PluginFile(
    int ShokoVideoID,
    int? ShokoFileID,
    string? Path,
    long Size,
    string? Ed2k,
    int VideoID,
    int AnidbAnimeID,
    int AnidbEpisodeID,
    string Slug,
    string Basename,
    bool Creditless,
    string? Source,
    int? Resolution,
    bool AudioOnly,
    string? Problem);

/// <summary>Shoko, as the plugin uses it. The real one reads Shoko's services; tests use a fake.</summary>
public interface ILibrary
{
    /// <summary>Every series, with its credits and files.</summary>
    IReadOnlyList<SeriesSnapshot> GetSeries();

    /// <summary>The managed folders that are drop sources.</summary>
    IReadOnlyList<DropFolder> GetDropFolders();

    /// <summary>Whether Shoko imports files with this name's extension.</summary>
    bool IsAllowedExtension(string fileName);

    /// <summary>Tells Shoko a new file is there, without touching AniDB's MyList.</summary>
    Task NotifyNewFile(string absolutePath);

    /// <summary>Where a file the plugin wrote is now; see <see cref="FileLocator"/>.</summary>
    LocatedFile? Locate(LedgerEntry entry);

    /// <summary>
    /// Whether a file the plugin wrote that <see cref="Locate"/> did not find
    /// may still exist: its place cannot be reached now
    /// (<see cref="FileLocator.IsAway"/>), or Shoko's ID for it is another file's.
    /// </summary>
    bool MayStillExist(LedgerEntry entry);

    /// <summary>Removes a file: through Shoko when Shoko knows it, else from disk.</summary>
    Task Remove(LocatedFile file);

    /// <summary>Every file Shoko knows as one of the plugin's (its release came from the plugin).</summary>
    IReadOnlyList<PluginFile> FindPluginFiles();
}

/// <summary>
/// Finds the plugin's own copy of a file it wrote, and nothing else: the
/// Shoko file location the ledger recorded (it follows Shoko's renamer), or
/// whatever is at the entry's current or original path. Never another
/// location of the same Shoko video or the same hash: that can be the user's
/// own identical copy, and undo deletes what this returns.
/// </summary>
public static class FileLocator
{
    /// <summary>Locates <paramref name="entry"/>'s file.</summary>
    /// <param name="entry">The ledger entry.</param>
    /// <param name="byFileID">Shoko's file location by ID, or null when Shoko does not know it (or it is no longer the entry's video).</param>
    /// <param name="byPath">Shoko's file location at an absolute path, or null.</param>
    /// <param name="exists">Whether a file is on disk.</param>
    public static LocatedFile? Locate(LedgerEntry entry, Func<int, LocatedFile?> byFileID, Func<string, LocatedFile?> byPath, Func<string, bool> exists)
    {
        if (entry.ShokoFileID is { } id && byFileID(id) is { } recorded && exists(recorded.Path))
            return recorded;

        foreach (var path in new[] { entry.CurrentPath, entry.Path })
        {
            if (string.IsNullOrEmpty(path))
                continue;
            if (byPath(path) is { } known && ThemeLedger.SamePath(known.Path, path) && exists(known.Path))
                return known;
            if (exists(path))
                return new LocatedFile(path, null);
        }

        return null;
    }

    /// <summary>
    /// Whether a path cannot be reached, so a file missing there may still
    /// exist: its folder is gone, and so is (or empty, as a drive that is not
    /// mounted leaves it) the managed folder that holds it.
    /// </summary>
    /// <param name="path">The file's last known path.</param>
    /// <param name="managedFolders">The paths of Shoko's managed folders.</param>
    public static bool IsAway(string path, IEnumerable<string> managedFolders)
    {
        if (Directory.Exists(Path.GetDirectoryName(path)))
            return false;
        var root = managedFolders
            .Where(f => f.TrimEnd('/', '\\') is { Length: > 0 } folder && path.Length > folder.Length && path.StartsWith(folder, StringComparison.Ordinal) && path[folder.Length] is '/' or '\\')
            .MaxBy(f => f.Length);
        try
        {
            return root is null || !Directory.Exists(root) || !Directory.EnumerateFileSystemEntries(root).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }
}
