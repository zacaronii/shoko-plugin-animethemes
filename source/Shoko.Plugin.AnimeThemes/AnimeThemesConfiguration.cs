// SPDX-License-Identifier: GPL-3.0-only
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using Shoko.Abstractions.Config;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>
/// The plugin's settings. Shoko 6's Web UI shows no settings page for a
/// plugin, so the plugin's own page (Plugins → AnimeThemes) edits these.
/// </summary>
[Display(Name = "AnimeThemes", Description = "Fills in missing openings and endings from AnimeThemes.moe. Edit the settings on the plugin's page.")]
public class AnimeThemesConfiguration : IPluginConfiguration
{
    /// <summary>Whether a scan may download at all.</summary>
    [DefaultValue(false)]
    public bool Enabled { get; set; }

    /// <summary>When on, a scan only lists what it would fetch. On by default.</summary>
    [DefaultValue(true)]
    public bool DryRun { get; set; } = true;

    /// <summary>Fetch openings.</summary>
    [DefaultValue(true)]
    public bool IncludeOpenings { get; set; } = true;

    /// <summary>Fetch endings.</summary>
    [DefaultValue(true)]
    public bool IncludeEndings { get; set; } = true;

    /// <summary>Fetch insert songs. Off by default: AniDB rarely has a credits entry for them.</summary>
    [DefaultValue(false)]
    public bool IncludeInserts { get; set; }

    /// <summary>The highest video height to take (e.g. 1080).</summary>
    [Range(360, 2160)]
    [DefaultValue(1080)]
    public int MaxResolution { get; set; } = 1080;

    /// <summary>Take only creditless (NC) videos; a theme with none is skipped.</summary>
    [DefaultValue(false)]
    public bool CreditlessOnly { get; set; }

    /// <summary>Skip versions marked NSFW. Off by default: AnimeThemes marks many ordinary endings NSFW.</summary>
    [DefaultValue(false)]
    public bool SkipNsfw { get; set; }

    /// <summary>
    /// Skip versions marked as spoilers. On by default: Jellyfin plays theme
    /// videos in the background of the series page, before you have watched it.
    /// </summary>
    [DefaultValue(true)]
    public bool SkipSpoilers { get; set; } = true;

    /// <summary>Fetch the audio-only (.ogg) file instead of the video.</summary>
    [DefaultValue(false)]
    public bool AudioOnly { get; set; }

    /// <summary>AniDB anime IDs to limit scans to; empty means every series.</summary>
    public List<int> IncludeAnidbIDs { get; set; } = [];

    /// <summary>AniDB anime IDs never to fetch for.</summary>
    public List<int> ExcludeAnidbIDs { get; set; } = [];

    /// <summary>
    /// The Shoko managed folder (a drop source) downloads are put in, so
    /// Shoko's own relocation moves them. 0 picks the first watched drop
    /// source.
    /// </summary>
    [DefaultValue(0)]
    public int DropFolderID { get; set; }

    /// <summary>
    /// A local copy of AnimeThemes files (e.g. the AnimeThemes backup torrent):
    /// a file found there by name and size is copied instead of downloaded.
    /// </summary>
    public string? LocalCollectionPath { get; set; }

    /// <summary>The most files fetched in one scan.</summary>
    [Range(1, 500)]
    [DefaultValue(DefaultMaxFetchesPerScan)]
    public int MaxFetchesPerScan { get; set; } = DefaultMaxFetchesPerScan;

    /// <summary>The pause between two downloads.</summary>
    [Range(1, 600)]
    [DefaultValue(DefaultSecondsBetweenDownloads)]
    public int SecondsBetweenDownloads { get; set; } = DefaultSecondsBetweenDownloads;

    /// <summary>The most AnimeThemes API requests per minute (their limit is 90).</summary>
    [Range(1, 60)]
    [DefaultValue(DefaultRequestsPerMinute)]
    public int RequestsPerMinute { get; set; } = DefaultRequestsPerMinute;

    /// <summary>Where the AniDB to AniList/MAL mapping file is downloaded from.</summary>
    [DefaultValue(DefaultMappingsUrl)]
    public string MappingsUrl { get; set; } = DefaultMappingsUrl;

    /// <summary>How old the cached mapping file may get, in hours.</summary>
    [Range(1, 24 * 30)]
    [DefaultValue(24)]
    public int MappingsRefreshHours { get; set; } = 24;

    /// <summary>The GraphQL API address. Only tests change it.</summary>
    [DefaultValue(DefaultApiUrl)]
    public string ApiUrl { get; set; } = DefaultApiUrl;

    internal const string DefaultApiUrl = "https://graphql.animethemes.moe";

    internal const string DefaultMappingsUrl = "https://github.com/anibridge/anibridge-mappings/releases/download/v3/mappings.min.json";

    internal const int DefaultMaxFetchesPerScan = 20;

    internal const int DefaultSecondsBetweenDownloads = 15;

    internal const int DefaultRequestsPerMinute = 20;

    /// <summary>Whether a scan may write files.</summary>
    internal bool MayFetch => Enabled && !DryRun;

    /// <summary>Whether the kind is switched on.</summary>
    internal bool Wants(ThemeKind kind) => kind switch
    {
        ThemeKind.OP => IncludeOpenings,
        ThemeKind.ED => IncludeEndings,
        _ => IncludeInserts,
    };

    /// <summary>Whether the series is in scope of the include/exclude lists.</summary>
    internal bool InScope(int anidbAnimeID)
        => !ExcludeAnidbIDs.Contains(anidbAnimeID) && (IncludeAnidbIDs.Count is 0 || IncludeAnidbIDs.Contains(anidbAnimeID));

    /// <summary>A copy with the lists cleaned up.</summary>
    internal void Normalize()
    {
        IncludeAnidbIDs = [.. (IncludeAnidbIDs ?? []).Where(id => id > 0).Distinct().Order()];
        ExcludeAnidbIDs = [.. (ExcludeAnidbIDs ?? []).Where(id => id > 0).Distinct().Order()];
        MaxResolution = System.Math.Clamp(MaxResolution, 360, 2160);
        MaxFetchesPerScan = System.Math.Clamp(MaxFetchesPerScan, 1, 500);
        SecondsBetweenDownloads = System.Math.Clamp(SecondsBetweenDownloads, 1, 600);
        RequestsPerMinute = System.Math.Clamp(RequestsPerMinute, 1, 60);
        LocalCollectionPath = string.IsNullOrWhiteSpace(LocalCollectionPath) ? null : LocalCollectionPath.Trim();
    }
}
