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

    /// <summary>
    /// Learns where Shoko keeps the plugin's files now (after relocation).
    /// Only the plugin's own location is followed: the one recorded, or the
    /// one at the entry's path. Another location of the same video can be the
    /// user's identical copy and is never taken for the plugin's.
    /// </summary>
    private void SyncLedger()
    {
        foreach (var entry in ledger.Entries)
        {
            try
            {
                var file = entry.ShokoFileID is { } fileID ? videos.GetVideoFileByID(fileID) : null;
                if (file is not null && entry.ShokoVideoID is { } known && file.Video is { } owner && owner.LocalID != known)
                    file = null;
                file ??= KnownAt(entry.CurrentPath) ?? KnownAt(entry.Path);
                var video = file?.Video;
                video ??= entry.ShokoVideoID is { } id ? videos.GetVideoByID(id) : null;
                video ??= string.IsNullOrEmpty(entry.Ed2k) ? null : videos.GetVideoByHashAndSize(entry.Ed2k, entry.Size);
                if (video is null)
                    continue;
                file ??= video.Files.FirstOrDefault(f => IsEntryPath(entry, f.Path));
                var path = file?.Path;
                var changed = entry.ShokoVideoID != video.LocalID
                    || (file is not null && entry.ShokoFileID != file.ID)
                    || (!string.IsNullOrEmpty(path) && path != (entry.CurrentPath ?? entry.Path));
                if (!changed)
                    continue;
                ledger.Update(entry, e =>
                {
                    e.ShokoVideoID = video.LocalID;
                    if (file is not null)
                        e.ShokoFileID = file.ID;
                    if (!string.IsNullOrEmpty(path))
                        e.CurrentPath = ThemeLedger.SamePath(path, e.Path) ? null : path;
                    if (!string.IsNullOrEmpty(video.ED2K))
                        e.Ed2k = video.ED2K;
                });
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "AnimeThemes: unable to follow {Path}.", entry.Path);
            }
        }
    }

    private IVideoFile? KnownAt(string? path)
        => string.IsNullOrEmpty(path) ? null : videos.GetVideoFileByAbsolutePath(path);

    private static bool IsEntryPath(LedgerEntry entry, string? path)
        => !string.IsNullOrEmpty(path) && (ThemeLedger.SamePath(path, entry.Path) || (entry.CurrentPath is not null && ThemeLedger.SamePath(path, entry.CurrentPath)));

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
        => FileLocator.Locate(
            entry,
            id => videos.GetVideoFileByID(id) is { } file
                && (entry.ShokoVideoID is not { } known || file.Video is not { } owner || owner.LocalID == known)
                ? new LocatedFile(file.Path, file.ID)
                : null,
            path => videos.GetVideoFileByAbsolutePath(path) is { } file ? new LocatedFile(file.Path, file.ID) : null,
            File.Exists);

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
