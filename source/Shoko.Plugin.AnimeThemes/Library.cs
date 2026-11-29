// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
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

    /// <summary>Where a file the plugin wrote is now: by Shoko video ID, then by its first path.</summary>
    LocatedFile? Locate(LedgerEntry entry);

    /// <summary>Removes a file: through Shoko when Shoko knows it, else from disk.</summary>
    Task Remove(LocatedFile file);
}
