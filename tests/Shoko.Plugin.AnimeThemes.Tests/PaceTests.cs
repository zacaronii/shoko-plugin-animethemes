// SPDX-License-Identifier: GPL-3.0-only
using static Shoko.Plugin.AnimeThemes.Tests.FakeAnimeThemes;

namespace Shoko.Plugin.AnimeThemes.Tests;

public class PaceTests
{
    private static readonly TimeSpan HalfHour = TimeSpan.FromMinutes(30);

    private static List<List<int>> Split(Pace pace, params int[] animeOfEachFile)
        => pace.Batches(animeOfEachFile, a => a).Select(b => b.ToList()).ToList();

    /// <summary><paramref name="count"/> series, each with an OP1 and an ED1 to fetch: anidb 100, 101, ...</summary>
    private static void Shows(Harness h, int count)
    {
        for (var i = 0; i < count; i++)
        {
            var anidb = 100 + i;
            var slug = "s" + anidb;
            h.Api.AddAnime(anidb, slug, "ANIDB", anidb,
                Theme(anidb * 10 + 1, "OP", 1, Entry(anidb * 10 + 1, 1, "1-12", h.Api.Video(anidb * 10 + 1, $"{slug}-OP1.webm"))),
                Theme(anidb * 10 + 2, "ED", 1, Entry(anidb * 10 + 2, 1, "1-12", h.Api.Video(anidb * 10 + 2, $"{slug}-ED1.webm"))));
            h.Library.AddSeries(anidb, $"Show {i:000}");
        }
    }

    /// <summary>Which batch each anime's files were written in, counting from the scan's start (batches are shorter than the wait).</summary>
    private static Dictionary<int, int[]> BatchOf(Harness h, DateTimeOffset start, int minutes)
        => h.Ledger.Entries.GroupBy(e => e.AnidbAnimeID).ToDictionary(g => g.Key, g => g.Select(e => (int)((e.WrittenAt - start).TotalMinutes / minutes)).Distinct().ToArray());

    private static void Custom(Harness h, int size, int minutes, bool byAnime = false)
    {
        h.Config.ImportPace = AnimeThemesConfiguration.PaceCustom;
        h.Config.BatchSize = size;
        h.Config.BatchMinutes = minutes;
        h.Config.BatchUnit = byAnime ? AnimeThemesConfiguration.UnitAnime : AnimeThemesConfiguration.UnitFiles;
        h.Config.MaxFetchesPerScan = 500;
    }

    [Fact]
    public void ByFilesKeepsAShowsFilesTogether()
    {
        var pace = new Pace("Custom", false, 4, HalfHour);
        Assert.Equal([[1, 1, 1], [2, 2], [3, 3, 3, 3]], Split(pace, 1, 1, 1, 2, 2, 3, 3, 3, 3));
        Assert.Equal([[1, 1, 2, 2], [3]], Split(pace, 1, 1, 2, 2, 3));
    }

    [Fact]
    public void ByFilesSplitsAShowBiggerThanABatch()
    {
        var pace = new Pace("Custom", false, 2, HalfHour);
        Assert.Equal([[1, 1], [1, 1], [1, 2]], Split(pace, 1, 1, 1, 1, 1, 2));
        Assert.All(Split(new Pace("Custom", false, 3, HalfHour), Enumerable.Repeat(7, 10).ToArray()), b => Assert.True(b.Count <= 3));
    }

    [Fact]
    public void ByAnimeCountsShows()
    {
        var pace = new Pace("Custom", true, 2, HalfHour);
        Assert.Equal([[1, 1, 2], [3, 3, 3, 4], [5]], Split(pace, 1, 1, 2, 3, 3, 3, 4, 5));
    }

    [Fact]
    public void FastIsOneBatch()
    {
        Assert.Equal([[1, 2, 3, 4, 5, 6]], Split(Pace.Fast, 1, 2, 3, 4, 5, 6));
        Assert.Empty(Split(Pace.Gentle));
    }

    [Fact]
    public void SettingsPickThePace()
    {
        var config = new AnimeThemesConfiguration();
        Assert.Equal(Pace.Gentle, Pace.From(config));
        Assert.Equal(25, Pace.Gentle.Size);
        Assert.Equal(HalfHour, Pace.Gentle.Wait);
        Assert.False(Pace.Gentle.ByAnime);
        Assert.Equal("gentle: up to 25 files per batch, 30 minutes apart", Pace.Gentle.Describe());

        // Custom numbers are ignored while the pace is Gentle.
        config.BatchSize = 3;
        config.BatchMinutes = 90;
        config.BatchUnit = "anime";
        config.Normalize();
        Assert.Equal(Pace.Gentle, Pace.From(config));

        config.ImportPace = "custom";
        config.Normalize();
        Assert.Equal(new Pace("Custom", true, 3, TimeSpan.FromMinutes(90)), Pace.From(config));
        Assert.Equal("custom: up to 3 anime per batch, 1 h 30 min apart", Pace.From(config).Describe());

        config.ImportPace = "Fast";
        config.Normalize();
        Assert.True(Pace.From(config).IsFast);

        config.ImportPace = "nonsense";
        config.Normalize();
        Assert.Equal(AnimeThemesConfiguration.PaceGentle, config.ImportPace);
    }

    [Fact]
    public async Task TheDefaultPaceWritesBatchesOf25FilesHalfAnHourApart()
    {
        using var h = new Harness();
        Shows(h, 13);
        h.Config.MaxFetchesPerScan = 500;
        h.Fetching();
        var start = h.Clock.Now;

        var status = await h.Scan();

        // 12 whole shows (24 files) fit in the first batch; the 13th show's two files would make 26, so they wait.
        Assert.Equal(26, status.Fetched);
        Assert.Equal(2, status.Batches);
        Assert.Equal([HalfHour], h.BatchWaits);
        var times = h.Ledger.Entries.GroupBy(e => e.WrittenAt >= start + HalfHour).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(24, times[false]);
        Assert.Equal(2, times[true]);
        Assert.Null(status.NextBatchAt);
    }

    [Fact]
    public async Task CustomBatchesByFilesWaitBetweenBatchesOnly()
    {
        using var h = new Harness();
        Shows(h, 3);
        Custom(h, size: 2, minutes: 10);
        h.Fetching();
        var start = h.Clock.Now;

        var status = await h.Scan();

        Assert.Equal(6, status.Fetched);
        Assert.Equal(3, status.Batches);
        Assert.Equal(3, status.Batch);
        Assert.Equal([TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10)], h.BatchWaits);
        // The download pause still applies inside a batch, not right after a batch wait.
        Assert.Equal(3, h.Delays.Count(d => d == TimeSpan.FromSeconds(h.Config.SecondsBetweenDownloads)));
        // Two files per batch: each show's pair went in together, one show per batch.
        Assert.Equal([[0], [1], [2]], BatchOf(h, start, 10).OrderBy(kv => kv.Key).Select(kv => kv.Value).ToList());
    }

    [Fact]
    public async Task CustomBatchesByAnime()
    {
        using var h = new Harness();
        Shows(h, 5);
        Custom(h, size: 2, minutes: 45, byAnime: true);
        h.Fetching();
        var start = h.Clock.Now;

        var status = await h.Scan();

        Assert.Equal(10, status.Fetched);
        Assert.Equal(3, status.Batches);
        Assert.Equal([TimeSpan.FromMinutes(45), TimeSpan.FromMinutes(45)], h.BatchWaits);
        var batchOf = BatchOf(h, start, 45);
        Assert.All(batchOf.Values, b => Assert.Single(b));
        Assert.Equal([2, 2, 1], batchOf.GroupBy(kv => kv.Value[0]).OrderBy(g => g.Key).Select(g => g.Count()).ToList());
    }

    [Fact]
    public async Task FastWritesEverythingAtOnce()
    {
        using var h = new Harness();
        Shows(h, 13);
        h.Config.MaxFetchesPerScan = 500;
        h.Config.ImportPace = AnimeThemesConfiguration.PaceFast;
        h.Fetching();

        var status = await h.Scan();

        Assert.Equal(26, status.Fetched);
        Assert.Equal(1, status.Batches);
        Assert.Empty(h.BatchWaits);
        Assert.Equal(25, h.Delays.Count);
    }

    [Fact]
    public async Task WhileWaitingThePageSeesTheBatchAndTheNextTime()
    {
        using var h = new Harness();
        Shows(h, 3);
        Custom(h, size: 2, minutes: 30);
        h.Fetching();
        var seen = new List<RunStatus>();
        var at = new List<DateTimeOffset>();
        h.NewService((span, ct) =>
        {
            if (span >= TimeSpan.FromMinutes(1))
            {
                seen.Add(h.Service.Status);
                at.Add(h.Clock.Now);
            }

            return h.Wait(span, ct);
        });
        await h.Scan();

        Assert.Equal(2, seen.Count);
        Assert.Equal(1, seen[0].Batch);
        Assert.Equal(3, seen[0].Batches);
        Assert.Equal(2, seen[0].Fetched);
        Assert.Equal(at[0] + HalfHour, seen[0].NextBatchAt);
        Assert.Equal("Running", seen[0].State);
        Assert.Contains("Batch 1 of 3 written", seen[0].Message);
        Assert.Contains("Live scan so far: fetched 2 theme(s) from AnimeThemes", seen[0].Summary);
        Assert.Contains("4 wait for later batches", seen[0].Summary);
        Assert.Equal(2, seen[1].Batch);
    }

    [Fact]
    public async Task StopCancelsTheRemainingBatchesAndTheNextScanKeepsThePace()
    {
        using var h = new Harness();
        Shows(h, 3);
        Custom(h, size: 2, minutes: 30);
        h.Fetching();
        var waiting = new TaskCompletionSource();
        var block = true;
        h.NewService(async (span, ct) =>
        {
            if (block && span >= TimeSpan.FromMinutes(1))
            {
                waiting.TrySetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }

            await h.Wait(span, ct);
        });

        Assert.True(h.Service.StartScan());
        await waiting.Task;
        Assert.True(h.Service.Stop());
        await h.Service.Running;

        var stopped = h.Service.Status;
        Assert.Equal(2, h.Ledger.Entries.Count);
        Assert.Equal(ScanEnd.Stopped, stopped.LastScanEnd);
        Assert.Contains("4 not written: the scan was stopped, the next scan picks them up", stopped.Summary);
        Assert.Null(stopped.NextBatchAt);

        // Scanning again 5 minutes later re-plans from what is on disk, and its first batch waits out the pace.
        block = false;
        h.Delays.Clear();
        h.Clock.Now += TimeSpan.FromMinutes(5);
        var status = await h.Scan();

        Assert.Equal(6, h.Ledger.Entries.Count);
        Assert.Equal(4, status.Fetched);
        Assert.Equal([TimeSpan.FromMinutes(25), HalfHour], h.BatchWaits);
        Assert.Equal(ScanEnd.Done, status.LastScanEnd);
        Assert.Equal(2, status.Report.SelectMany(p => p.Themes).Count(t => t.Action is ThemeAction.AlreadyFetched));
    }

    /// <summary>How a download can break: no connection, no answer in time, a connection that dies without a word, one that is cut.</summary>
    public static TheoryData<string> Breaks => ["refused", "timeout", "stalled", "cut"];

    [Theory(Timeout = 20_000)]
    [MemberData(nameof(Breaks))]
    public async Task ABrokenDownloadFailsThatThemeOnly_AndTheLaterBatchesGoOn(string how)
    {
        using var h = new Harness();
        Shows(h, 3);
        Custom(h, size: 2, minutes: 30);
        h.Fetching();
        h.Api.Broken["https://v.animethemes.moe/s100-OP1.webm"] = () => how switch
        {
            "refused" => throw new HttpRequestException("Name or service not known"),
            "timeout" => throw new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"),
            "stalled" => StalledBody.Response(new byte[8]),
            _ => new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StreamContent(new CountingStream(new MemoryStream(new byte[32]), n => { if (n is 0) throw new HttpIOException(HttpRequestError.ResponseEnded); })) },
        };

        var status = await h.Scan();

        Assert.Equal(ScanEnd.Done, status.LastScanEnd);
        Assert.Equal(5, status.Fetched);
        Assert.Equal(3, status.Batch);
        var failed = Assert.Single(status.Report.SelectMany(p => p.Themes), t => t.Outcome is FetchOutcome.Failed);
        Assert.Equal("AnimeThemes refused or failed", failed.ShortReason);
        Assert.Equal(5, h.DropFiles.Count()); // no partial file

        // The next scan gets it.
        h.Api.Broken.Clear();
        Assert.Equal(1, (await h.Scan()).Fetched);
    }

    [Fact]
    public async Task StopInTheMiddleOfABatchKeepsThePace()
    {
        using var h = new Harness();
        Shows(h, 2);
        Custom(h, size: 4, minutes: 30);
        h.Fetching();
        var stop = true;
        h.NewService(async (span, ct) =>
        {
            // The pause after the first download: Stop is pressed here.
            if (stop)
            {
                h.Service.Stop();
                ct.ThrowIfCancellationRequested();
            }

            await h.Wait(span, ct);
        });

        Assert.Equal(ScanEnd.Stopped, (await h.Scan()).LastScanEnd);
        Assert.Single(h.Ledger.Entries);

        stop = false;
        h.Clock.Now += TimeSpan.FromMinutes(10);
        await h.Scan();

        Assert.Equal(4, h.Ledger.Entries.Count);
        Assert.Equal([TimeSpan.FromMinutes(20)], h.BatchWaits);
    }

    [Fact]
    public async Task ARestartInTheMiddleOfABatchKeepsThePace()
    {
        using var h = new Harness(keepScans: true);
        Shows(h, 2);
        Custom(h, size: 4, minutes: 30);
        h.Fetching();
        var waiting = new TaskCompletionSource();
        h.NewService(async (_, ct) =>
        {
            waiting.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        var dying = h.Service;
        Assert.True(dying.StartScan());
        await waiting.Task;

        h.Clock.Now += TimeSpan.FromMinutes(10);
        h.NewService();
        await h.Scan();

        Assert.Equal([TimeSpan.FromMinutes(20)], h.BatchWaits);
        dying.Stop();
        await dying.Running;
    }
}
