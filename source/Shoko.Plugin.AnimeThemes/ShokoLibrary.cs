// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Metadata.Enums;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Enums;
using Shoko.Abstractions.Video.Release;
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
                var file = RecordedFile(entry);
                file ??= KnownAt(entry.CurrentPath) ?? KnownAt(entry.Path);
                if (file?.Video is { } there && !HoldsEntry(there, entry))
                    file = null; // Another file took its place.
                var video = file?.Video;
                video ??= entry.ShokoVideoID is { } id && videos.GetVideoByID(id) is { } numbered && HoldsEntry(numbered, entry) ? numbered : null;
                video ??= string.IsNullOrEmpty(entry.Ed2k) ? null : videos.GetVideoByHashAndSize(entry.Ed2k, entry.Size);
                if (video is null)
                    continue;
                file ??= video.Files.FirstOrDefault(f => IsEntryPath(entry, f.Path));

                // An entry from before 0.3.1 that Shoko's renamer moved: its video's release is the plugin's
                // for this very theme, and one location is clearly the plugin's copy.
                if (file is null && entry.ShokoFileID is null && ReleaseOf(video) is { } release
                    && release.VideoID == entry.VideoID && release.AnidbAnimeID == entry.AnidbAnimeID && release.AnidbEpisodeID == entry.AnidbEpisodeID)
                    file = PluginLocation(video, entry.Basename, out _);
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

    /// <inheritdoc/>
    public IReadOnlyList<PluginFile> FindPluginFiles()
    {
        var result = new List<PluginFile>();
        foreach (var video in videos.GetAllVideos())
        {
            try
            {
                if (ReleaseOf(video) is not { } release)
                    continue;
                var file = PluginLocation(video, release.Basename, out var problem);
                var credit = video.Episodes.FirstOrDefault(e => e.AnidbEpisodeID == release.AnidbEpisodeID);
                var slot = RebuildSlot.Resolve(release.Slug, release.Comment, release.Basename, file?.Path, credit is null ? null : CreditTitle(credit));
                if (file is not null)
                    problem ??= slot.Problem;
                result.Add(new PluginFile(
                    video.LocalID,
                    file?.ID,
                    file?.Path,
                    video.Size,
                    string.IsNullOrEmpty(video.ED2K) ? null : video.ED2K,
                    release.VideoID,
                    release.AnidbAnimeID,
                    release.AnidbEpisodeID,
                    slot.Slug,
                    release.Basename,
                    release.Creditless,
                    release.Source,
                    release.Resolution,
                    release.AudioOnly,
                    problem));
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "AnimeThemes: unable to read video {VideoID}.", video.LocalID);
            }
        }

        return result;
    }

    /// <summary>What the plugin's release provider said about a video; null when its release is not the plugin's.</summary>
    internal sealed record PluginRelease(int VideoID, int AnidbAnimeID, int AnidbEpisodeID, string Slug, string Basename, bool Creditless, string? Source, int? Resolution, bool AudioOnly, string? Comment = null);

    internal static PluginRelease? ReleaseOf(IVideo video)
    {
        var release = video.ReleaseInfo;
        if (release is null || !ThemesReleaseProvider.TryParseId(release.ID, out var videoID, out var anime, out var episode))
            return null;
        string? slug = null, basename = null, source = null;
        int? resolution = null;
        bool? creditless = null, audio = null;
        if (!string.IsNullOrEmpty(release.Metadata))
        {
            try
            {
                using var doc = JsonDocument.Parse(release.Metadata);
                var root = doc.RootElement;
                if (root.ValueKind is JsonValueKind.Object)
                {
                    slug = Text(root, "slug");
                    basename = Text(root, "basename");
                    source = Text(root, "source");
                    if (root.TryGetProperty("resolution", out var r) && r.ValueKind is JsonValueKind.Number && r.TryGetInt32(out var height))
                        resolution = height;
                    if (root.TryGetProperty("creditless", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        creditless = c.GetBoolean();
                    if (root.TryGetProperty("audio_only", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        audio = a.GetBoolean();
                }
            }
            catch (JsonException)
            {
            }
        }

        return new PluginRelease(
            videoID,
            anime,
            episode,
            slug ?? string.Empty,
            basename ?? release.OriginalFilename ?? string.Empty,
            creditless ?? release.IsCreditless ?? false,
            source ?? release.Source switch
            {
                ReleaseSource.BluRay => "BD",
                ReleaseSource.Web => "WEB",
                ReleaseSource.DVD => "DVD",
                ReleaseSource.VHS => "VHS",
                ReleaseSource.LaserDisc => "LD",
                ReleaseSource.TV => "RAW",
                _ => null,
            },
            resolution,
            audio ?? RebuildSlot.CommentSaysAudio(release.Comment),
            release.Comment);

        static string? Text(JsonElement e, string name)
            => e.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.String ? p.GetString() : null;
    }

    /// <summary>
    /// The plugin's own location of one of its videos: the only one on disk;
    /// else the one the ledger has, or the one in a drop folder's AnimeThemes
    /// folder, or the one with the AnimeThemes name, when exactly one fits.
    /// Otherwise none, so a byte-identical copy of yours is never taken for the plugin's.
    /// </summary>
    internal IVideoFile? PluginLocation(IVideo video, string basename, out string? problem)
    {
        var onDisk = video.Files.Where(f => !string.IsNullOrEmpty(f.Path) && File.Exists(f.Path)).ToList();
        problem = null;
        if (onDisk.Count is 1)
            return onDisk[0];
        if (onDisk.Count is 0)
        {
            problem = "Shoko has no file of it on disk.";
            return null;
        }

        var drops = GetDropFolders().Select(d => Path.Combine(d.Path, "AnimeThemes")).ToList();
        foreach (var test in new Func<IVideoFile, bool>[]
        {
            f => ledger.IsPluginFile(f.Path),
            f => drops.Any(d => ThemeLedger.SamePath(Path.GetDirectoryName(f.Path) ?? string.Empty, d)),
            f => basename.Length > 0 && string.Equals(Path.GetFileName(f.Path), basename, StringComparison.Ordinal),
        })
        {
            var fits = onDisk.Where(test).ToList();
            if (fits.Count is 1)
                return fits[0];
        }

        problem = $"Shoko has {onDisk.Count} copies of it and none is clearly the plugin's; left out, so undo never takes yours.";
        return null;
    }

    /// <summary>
    /// Whether a video has the content the plugin wrote, by its size and
    /// hash. Shoko's IDs alone do not tell: Shoko gives them out anew when its
    /// database is recreated.
    /// </summary>
    private static bool HoldsEntry(IVideo video, LedgerEntry entry)
        => (entry.Size <= 0 || video.Size == entry.Size)
            && (string.IsNullOrEmpty(entry.Ed2k) || string.IsNullOrEmpty(video.ED2K) || string.Equals(entry.Ed2k, video.ED2K, StringComparison.OrdinalIgnoreCase));

    /// <summary>The location the entry recorded, when it is still the entry's video's.</summary>
    private IVideoFile? RecordedFile(LedgerEntry entry)
        => entry.ShokoFileID is { } id && videos.GetVideoFileByID(id) is { } file
            && (file.Video is not { } owner || ((entry.ShokoVideoID is not { } known || owner.LocalID == known) && HoldsEntry(owner, entry)))
            ? file
            : null;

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
            _ => RecordedFile(entry) is { } file ? new LocatedFile(file.Path, file.ID) : null,
            path => videos.GetVideoFileByAbsolutePath(path) is { } file ? new LocatedFile(file.Path, file.ID) : null,
            File.Exists);

    /// <inheritdoc/>
    public bool MayStillExist(LedgerEntry entry)
    {
        var file = RecordedFile(entry);
        if (file is null && entry.ShokoFileID is { } id && videos.GetVideoFileByID(id) is not null)
            return true;
        return FileLocator.IsAway(file?.Path is { Length: > 0 } path ? path : entry.CurrentPath ?? entry.Path, videos.GetAllManagedFolders().Select(f => f.Path));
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
