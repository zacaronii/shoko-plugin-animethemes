// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Enums;
using Shoko.Abstractions.Video.Services;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>
/// Reads Shoko's series, credits and files, and hands new files to Shoko.
/// Only reads, except for telling Shoko about a new file and removing the
/// plugin's own files on undo.
/// </summary>
public sealed class ShokoLibrary(IMetadataService metadata, IVideoService videos, ThemeLedger ledger, ILogger<ShokoLibrary> logger) : ILibrary
{
    /// <inheritdoc/>
    public IReadOnlyList<SeriesSnapshot> GetSeries()
    {
        SyncLedger();

        // Unrecognized files by folder: creditless extras from a Blu-ray rip often sit unlinked beside the episodes.
        var unrecognizedByDir = videos.GetUnrecognizedVideos()
            .SelectMany(v => v.Files)
            .Where(f => !string.IsNullOrEmpty(f.Path))
            .GroupBy(f => Path.GetDirectoryName(f.Path) ?? string.Empty)
            .ToDictionary(g => g.Key, g => g.Select(f => f.Path).ToList());

        var result = new List<SeriesSnapshot>();
        foreach (var series in metadata.GetAllShokoSeries())
        {
            try
            {
                result.Add(Snapshot(series, unrecognizedByDir));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "AnimeThemes: unable to read series {SeriesID}; left out.", series.LocalID);
            }
        }

        return result;
    }

    private static SeriesSnapshot Snapshot(IShokoSeries series, Dictionary<string, List<string>> unrecognizedByDir)
    {
        var credits = new List<CreditEpisode>();
        var owned = new HashSet<int>();
        var paths = new List<string>();
        var flags = new List<string>();
        foreach (var episode in series.Episodes)
        {
            var files = episode.Videos.SelectMany(v => v.Files).Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
            paths.AddRange(files);
            foreach (var video in episode.Videos)
            {
                if (video.ReleaseInfo is { IsCreditless: true } release)
                {
                    if (!string.IsNullOrEmpty(release.OriginalFilename))
                        flags.Add(release.OriginalFilename);
                }
            }

            switch (episode.Type)
            {
                case EpisodeType.Episode when episode.Videos.Count > 0:
                    owned.Add(episode.EpisodeNumber);
                    break;
                case EpisodeType.Credits:
                    credits.Add(new CreditEpisode(episode.AnidbEpisodeID, CreditTitle(episode), files));
                    break;
            }
        }

        // Unrecognized files in the series' folders and their subfolders (a rip's "Extras" or "NC" folder).
        var dirs = paths.Select(p => Path.GetDirectoryName(p) ?? string.Empty).Where(d => d.Length > 0).Distinct().ToList();
        foreach (var (dir, extra) in unrecognizedByDir)
        {
            if (dirs.Any(d => dir == d || dir.StartsWith(d.TrimEnd('/') + "/", StringComparison.Ordinal)))
                paths.AddRange(extra);
        }

        return new SeriesSnapshot(series.LocalID, series.AnidbAnimeID, series.Title, credits, owned, paths.Distinct().ToList(), flags);
    }

    private static string CreditTitle(IShokoEpisode episode)
    {
        var anidb = episode.AnidbEpisode;
        var english = anidb?.Titles.FirstOrDefault(t => t.Language is TitleLanguage.English)?.Value;
        return english ?? anidb?.DefaultTitle?.Value ?? episode.DefaultTitle?.Value ?? string.Empty;
    }

    /// <summary>Learns where Shoko keeps the plugin's files now (after relocation).</summary>
    private void SyncLedger()
    {
        foreach (var entry in ledger.Entries)
        {
            try
            {
                var video = entry.ShokoVideoID is { } id ? videos.GetVideoByID(id) : null;
                video ??= videos.GetVideoFileByAbsolutePath(entry.CurrentPath ?? entry.Path)?.Video;
                video ??= string.IsNullOrEmpty(entry.Ed2k) ? null : videos.GetVideoByHashAndSize(entry.Ed2k, entry.Size);
                if (video is null)
                    continue;
                var path = video.Files.FirstOrDefault(f => f.IsAvailable)?.Path ?? video.Files.FirstOrDefault()?.Path;
                if (entry.ShokoVideoID != video.LocalID || (path is not null && path != (entry.CurrentPath ?? entry.Path)))
                {
                    ledger.Update(entry, e =>
                    {
                        e.ShokoVideoID = video.LocalID;
                        if (path is not null && !ThemeLedger.SamePath(path, e.Path))
                            e.CurrentPath = path;
                        if (!string.IsNullOrEmpty(video.ED2K))
                            e.Ed2k = video.ED2K;
                    });
                }
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "AnimeThemes: unable to follow {Path}.", entry.Path);
            }
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<DropFolder> GetDropFolders()
        => [.. videos.GetAllManagedFolders()
            .Where(f => f.DropFolderType.HasFlag(DropFolderType.Source))
            .Select(f => new DropFolder(f.ID, f.Name, f.Path, f.WatchForNewFiles))];

    /// <inheritdoc/>
    public bool IsAllowedExtension(string fileName) => videos.IsAllowedVideoExtension(fileName);

    /// <inheritdoc/>
    public Task NotifyNewFile(string absolutePath) => videos.NotifyVideoFileChangeDetected(absolutePath, updateMylist: false);

    /// <inheritdoc/>
    public LocatedFile? Locate(LedgerEntry entry)
    {
        IVideo? video = entry.ShokoVideoID is { } id ? videos.GetVideoByID(id) : null;
        if (video is null && !string.IsNullOrEmpty(entry.Ed2k))
            video = videos.GetVideoByHashAndSize(entry.Ed2k, entry.Size);
        if (video?.Files.FirstOrDefault(f => File.Exists(f.Path)) is { } file)
            return new LocatedFile(file.Path, file.ID);

        foreach (var path in new[] { entry.CurrentPath, entry.Path })
        {
            if (string.IsNullOrEmpty(path))
                continue;
            if (videos.GetVideoFileByAbsolutePath(path) is { } known && File.Exists(known.Path))
                return new LocatedFile(known.Path, known.ID);
            if (File.Exists(path))
                return new LocatedFile(path, null);
        }

        return null;
    }

    /// <inheritdoc/>
    public async Task Remove(LocatedFile file)
    {
        if (file.ShokoFileID is { } id && videos.GetVideoFileByID(id) is { } known)
        {
            await videos.DeleteVideoFile(known, removeFile: true, removeFolders: false).ConfigureAwait(false);
            return;
        }

        File.Delete(file.Path);
    }
}
