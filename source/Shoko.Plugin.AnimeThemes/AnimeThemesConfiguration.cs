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

    /// <summary>
    /// How fast files are written into Shoko's drop folder: Gentle (the
    /// default: batches of <see cref="GentleBatchSize"/> files,
    /// <see cref="GentleBatchMinutes"/> minutes apart), Custom
    /// (<see cref="BatchUnit"/>, <see cref="BatchSize"/>, <see cref="BatchMinutes"/>)
    /// or Fast (everything at once). Each new credits file makes Shoko refresh
    /// its anime from AniDB, and hundreds of refreshes in a few minutes can get
    /// the AniDB account banned for a while.
    /// </summary>
    [DefaultValue(PaceGentle)]
    public string ImportPace { get; set; } = PaceGentle;

    /// <summary>What a Custom batch counts: Files (a show's files are kept together when they fit) or Anime.</summary>
    [DefaultValue(UnitFiles)]
    public string BatchUnit { get; set; } = UnitFiles;

    /// <summary>The most files (or anime) in one Custom batch.</summary>
    [Range(1, 500)]
    [DefaultValue(GentleBatchSize)]
    public int BatchSize { get; set; } = GentleBatchSize;

    /// <summary>The wait between two Custom batches, in minutes.</summary>
    [Range(1, 1440)]
    [DefaultValue(GentleBatchMinutes)]
    public int BatchMinutes { get; set; } = GentleBatchMinutes;

    /// <summary>The most downloads from AnimeThemes in one scan (copies from the local collection are not counted).</summary>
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

    internal const string PaceGentle = "Gentle";

    internal const string PaceCustom = "Custom";

    internal const string PaceFast = "Fast";

    internal const string UnitFiles = "Files";

    internal const string UnitAnime = "Anime";

    internal const int GentleBatchSize = 25;

    internal const int GentleBatchMinutes = 30;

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
        ImportPace = ImportPace?.Trim() switch
        {
            { } p when p.Equals(PaceFast, System.StringComparison.OrdinalIgnoreCase) => PaceFast,
            { } p when p.Equals(PaceCustom, System.StringComparison.OrdinalIgnoreCase) => PaceCustom,
            _ => PaceGentle,
        };
        BatchUnit = string.Equals(BatchUnit?.Trim(), UnitAnime, System.StringComparison.OrdinalIgnoreCase) ? UnitAnime : UnitFiles;
        BatchSize = System.Math.Clamp(BatchSize, 1, 500);
        BatchMinutes = System.Math.Clamp(BatchMinutes, 1, 1440);
        LocalCollectionPath = string.IsNullOrWhiteSpace(LocalCollectionPath) ? null : LocalCollectionPath.Trim();
    }
}
