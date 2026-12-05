// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Enums;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Release;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>
/// Identifies the plugin's own downloads, and nothing else: a file is
/// matched only when the plugin's ledger has its path and size (or its ED2K
/// and size), and then it is linked to the AniDB credits episode the plugin
/// fetched it for.
/// </summary>
/// <remarks>
/// Do not rename or move this class: Shoko keys the provider's enabled flag
/// and priority on its full name.
/// </remarks>
public sealed class ThemesReleaseProvider : IReleaseInfoProvider
{
    internal const string IdPrefix = "animethemes://";

    private readonly ThemeLedger _ledger;

    private readonly ILogger _logger;

    /// <summary>Constructed by Shoko.</summary>
    public ThemesReleaseProvider(ThemeLedger ledger, ILogger<ThemesReleaseProvider> logger)
    {
        _ledger = ledger;
        _logger = logger;
    }

    /// <inheritdoc/>
    public string Name => "AnimeThemes";

    /// <inheritdoc/>
    public string Description => """
        Links the openings and endings the AnimeThemes plugin downloaded to
        their AniDB credits entries. It only ever answers for the plugin's own
        files (known by path and size, or by hash), so it is safe to put first:
        then AniDB is never asked about files it cannot know.
        """;

    /// <inheritdoc/>
    public Task<ReleaseInfo?> GetReleaseInfoForVideo(ReleaseInfoContext context, CancellationToken cancellationToken)
    {
        var (video, _) = context;
        try
        {
            var (entry, file) = Find(video);
            if (entry is null)
                return Task.FromResult<ReleaseInfo?>(null);

            _ledger.Update(entry, e =>
            {
                e.ShokoVideoID = video.LocalID;
                // Only the location at the plugin's own path is the plugin's; a match by hash may be the user's copy.
                if (file is { ID: > 0 })
                    e.ShokoFileID = file.ID;
                if (!string.IsNullOrEmpty(video.ED2K))
                    e.Ed2k = video.ED2K;
            });
            _logger.LogInformation("AnimeThemes: video {VideoID} is the plugin's {Slug} for AniDB anime {Anime}; linking it to credits episode {Episode}.",
                video.LocalID, entry.Slug, entry.AnidbAnimeID, entry.AnidbEpisodeID);
            return Task.FromResult<ReleaseInfo?>(Build(entry, video));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AnimeThemes: lookup failed for video {VideoID}; leaving it to the next provider.", video.LocalID);
            return Task.FromResult<ReleaseInfo?>(null);
        }
    }

    private (LedgerEntry? Entry, IVideoFile? File) Find(IVideo video)
    {
        foreach (var file in video.Files)
        {
            if (!string.IsNullOrEmpty(file.Path) && _ledger.FindByPath(file.Path, video.Size) is { } byPath)
                return (byPath, file);
        }

        return (_ledger.FindByEd2k(video.ED2K, video.Size), null);
    }

    internal static ReleaseInfo Build(LedgerEntry entry, IVideo? video)
    {
        return new ReleaseInfo
        {
            ID = $"{IdPrefix}{entry.VideoID}/{entry.AnidbAnimeID}-{entry.AnidbEpisodeID}",
            ReleaseURI = $"https://animethemes.moe/video/{Uri.EscapeDataString(entry.Basename)}",
            Version = 1,
            FileSize = entry.Size,
            OriginalFilename = entry.Basename,
            IsCreditless = entry.Creditless,
            Source = entry.Source?.ToUpperInvariant() switch
            {
                "BD" => ReleaseSource.BluRay,
                "WEB" => ReleaseSource.Web,
                "DVD" => ReleaseSource.DVD,
                "VHS" => ReleaseSource.VHS,
                "LD" => ReleaseSource.LaserDisc,
                "RAW" => ReleaseSource.TV,
                _ => ReleaseSource.Unknown,
            },
            Group = new ReleaseGroup { ID = "animethemes", Name = "AnimeThemes", ShortName = "AnimeThemes", Source = "AnimeThemes" },
            Hashes = video?.Hashes.Select(x => new HashDigest { Type = x.Type, Value = x.Value, Metadata = x.Metadata }).ToList(),
            Comment = $"AnimeThemes {entry.Slug}" + (entry.AudioOnly ? " (audio)" : string.Empty),
            Metadata = JsonSerializer.Serialize(new
            {
                slug = entry.Slug,
                video_id = entry.VideoID,
                basename = entry.Basename,
                resolution = entry.Resolution,
                source = entry.Source,
                creditless = entry.Creditless,
                audio_only = entry.AudioOnly,
            }),
            CrossReferences = [ReleaseVideoCrossReference.ForAniDB(entry.AnidbEpisodeID, entry.AnidbAnimeID)],
        };
    }

    /// <summary>Rebuilds a release from an ID this provider gave: animethemes://video/anime-episode.</summary>
    public Task<ReleaseInfo?> GetReleaseInfoById(string releaseId, CancellationToken cancellationToken)
    {
        if (!TryParseId(releaseId, out _, out var anime, out var episode))
            return Task.FromResult<ReleaseInfo?>(null);
        var entry = _ledger.FindByCredit(anime, episode);
        return Task.FromResult<ReleaseInfo?>(entry is not null
            ? Build(entry, null)
            : new ReleaseInfo { ID = releaseId, CrossReferences = [ReleaseVideoCrossReference.ForAniDB(episode, anime)] });
    }

    /// <summary>Reads an ID this provider gave: animethemes://video/anime-episode. The video part may be 0 (unknown).</summary>
    internal static bool TryParseId(string? releaseId, out int videoID, out int anime, out int episode)
    {
        videoID = anime = episode = 0;
        if (string.IsNullOrEmpty(releaseId) || !releaseId.StartsWith(IdPrefix, StringComparison.Ordinal))
            return false;
        var parts = releaseId[IdPrefix.Length..].Split('/');
        if (parts.Length is not 2)
            return false;
        var ids = parts[1].Split('-');
        if (ids.Length is not 2
            || !int.TryParse(ids[0], NumberStyles.None, CultureInfo.InvariantCulture, out anime) || anime <= 0
            || !int.TryParse(ids[1], NumberStyles.None, CultureInfo.InvariantCulture, out episode) || episode <= 0)
            return false;
        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out videoID))
            videoID = 0;
        return true;
    }
}
