// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>
/// How fast files are written into Shoko's drop folder. Each new credits
/// file makes Shoko refresh its anime from AniDB; a few hundred refreshes in
/// minutes can get the AniDB account banned for a while, so the default
/// writes in small batches with a wait between them. The pace is about
/// Shoko's drop folder only: downloads from AnimeThemes keep their own limits
/// (most downloads per scan, seconds between downloads).
/// </summary>
/// <param name="Name">Gentle, Custom or Fast.</param>
/// <param name="ByAnime">Whether a batch counts anime instead of files.</param>
/// <param name="Size">The most files (or anime) in a batch; 0 means no limit (Fast).</param>
/// <param name="Wait">The wait between two batches.</param>
public sealed record Pace(string Name, bool ByAnime, int Size, TimeSpan Wait)
{
    /// <summary>The default: 25 files per batch, 30 minutes apart.</summary>
    public static readonly Pace Gentle = new(AnimeThemesConfiguration.PaceGentle, false, AnimeThemesConfiguration.GentleBatchSize, TimeSpan.FromMinutes(AnimeThemesConfiguration.GentleBatchMinutes));

    /// <summary>Everything at once (the behaviour before 0.3.0).</summary>
    public static readonly Pace Fast = new(AnimeThemesConfiguration.PaceFast, false, 0, TimeSpan.Zero);

    /// <summary>Whether everything goes at once.</summary>
    public bool IsFast => Size <= 0;

    /// <summary>The pace the settings ask for.</summary>
    public static Pace From(AnimeThemesConfiguration config) => config.ImportPace switch
    {
        AnimeThemesConfiguration.PaceFast => Fast,
        AnimeThemesConfiguration.PaceCustom => new(
            AnimeThemesConfiguration.PaceCustom,
            config.BatchUnit is AnimeThemesConfiguration.UnitAnime,
            Math.Clamp(config.BatchSize, 1, 500),
            TimeSpan.FromMinutes(Math.Clamp(config.BatchMinutes, 1, 1440))),
        _ => Gentle,
    };

    /// <summary>In words, for the page: "gentle: up to 25 files per batch, 30 minutes apart".</summary>
    public string Describe() => IsFast
        ? "fast: everything at once"
        : $"{Name.ToLowerInvariant()}: up to {Size} {(ByAnime ? "anime" : "files")} per batch, {Minutes(Wait)} apart";

    /// <summary>
    /// Splits the files to write into batches, in order. All of a show's
    /// files go in the same batch: by anime, a batch holds at most
    /// <see cref="Size"/> shows; by files, a batch takes whole shows while
    /// they fit in <see cref="Size"/> files, and a show with more files than
    /// that is split across batches of its own. Fast is one batch.
    /// </summary>
    /// <param name="items">The files to write, in order.</param>
    /// <param name="animeOf">The AniDB anime of a file.</param>
    public IReadOnlyList<IReadOnlyList<T>> Batches<T>(IReadOnlyList<T> items, Func<T, int> animeOf)
    {
        if (items.Count is 0)
            return [];
        if (IsFast)
            return [items];

        // A show's files together, in the order its first file comes.
        var shows = items.GroupBy(animeOf).Select(g => g.ToList()).ToList();
        var batches = new List<IReadOnlyList<T>>();
        var current = new List<T>();
        var showsInCurrent = 0;
        foreach (var show in shows)
        {
            if (ByAnime)
            {
                if (showsInCurrent == Size)
                {
                    batches.Add(current);
                    current = [];
                    showsInCurrent = 0;
                }

                current.AddRange(show);
                showsInCurrent++;
                continue;
            }

            if (current.Count > 0 && current.Count + show.Count > Size)
            {
                batches.Add(current);
                current = [];
            }

            // A show bigger than a batch: full batches of its own, the rest starts the next batch.
            var rest = show;
            while (rest.Count > Size)
            {
                batches.Add(rest.Take(Size).ToList());
                rest = rest.Skip(Size).ToList();
            }

            current.AddRange(rest);
        }

        if (current.Count > 0)
            batches.Add(current);
        return batches;
    }

    /// <summary>"30 minutes", "1 hour", "1 h 30 min".</summary>
    internal static string Minutes(TimeSpan span)
    {
        var total = (int)Math.Round(span.TotalMinutes);
        if (total < 60)
            return total == 1 ? "1 minute" : total.ToString(CultureInfo.InvariantCulture) + " minutes";
        var (h, m) = (total / 60, total % 60);
        if (m is 0)
            return h == 1 ? "1 hour" : h.ToString(CultureInfo.InvariantCulture) + " hours";
        return $"{h} h {m} min";
    }
}
