// SPDX-License-Identifier: GPL-3.0-only
using static Shoko.Plugin.AnimeThemes.Tests.FakeAnimeThemes;

namespace Shoko.Plugin.AnimeThemes.Tests;

public class ReportTests
{
    /// <summary>
    /// Series 100 has OP1 (the owner has an NCOP1), ED1 (to download) and OP2
    /// (no AniDB credits entry). Series 200 has OP1 and ED1, both in the local
    /// collection.
    /// </summary>
    private static void Mixed(Harness h)
    {
        h.Api.AddAnime(100, "a", "ANIDB", 100,
            Theme(1001, "OP", 1, Entry(1001, 1, "1-12", h.Api.Video(1001, "a-OP1.webm"))),
            Theme(1002, "ED", 1, Entry(1002, 1, "1-12", h.Api.Video(1002, "a-ED1.webm"))),
            Theme(1003, "OP", 2, Entry(1003, 1, "13-24", h.Api.Video(1003, "a-OP2.webm"))));
        h.Api.AddAnime(200, "b", "ANIDB", 200,
            Theme(2001, "OP", 1, Entry(2001, 1, "1-12", h.Api.Video(2001, "b-OP1.webm"))),
            Theme(2002, "ED", 1, Entry(2002, 1, "1-12", h.Api.Video(2002, "b-ED1.webm"))));
        h.Library.AddSeries(100, "A", files: ["[Group] A - NCOP1 [BD 1080p].mkv"]);
        h.Library.AddSeries(200, "B");
        var local = Path.Combine(h.Library.Root, "torrent");
        Directory.CreateDirectory(local);
        foreach (var name in new[] { "b-OP1.webm", "b-ED1.webm" })
            File.WriteAllBytes(Path.Combine(local, name), h.Api.Files["https://v.animethemes.moe/" + name]);
        h.Config.LocalCollectionPath = local;
    }

    [Fact]
    public async Task DryRunSummaryIsInTheFutureTense()
    {
        using var h = new Harness();
        Mixed(h);

        var status = await h.Scan();

        Assert.Equal(
            "Dry run: a live scan would fetch 1 theme(s) from AnimeThemes and copy 2 from the local collection, across 2 series; "
            + "you already have 1; it would skip 1 (1 no AniDB credits entry). "
            + "Import pace (gentle: up to 25 files per batch, 30 minutes apart): all in one batch. Nothing was written.",
            status.Summary);
        Assert.Equal(status.Summary, status.Message);
        Assert.True(status.LastScanDryRun);
        Assert.Equal(ScanEnd.Done, status.LastScanEnd);
        Assert.Equal(h.Clock.Now, status.LastScanAt);
        Assert.Contains("From the local collection.", status.Report.Single(p => p.AnidbAnimeID == 200).Themes[0].Reason);
    }

    [Fact]
    public async Task DryRunSummaryCountsBatchesAndDownloadsOverTheLimit()
    {
        using var h = new Harness();
        for (var i = 0; i < 30; i++)
        {
            h.Api.AddAnime(300 + i, "s" + i, "ANIDB", 300 + i, Theme(i, "OP", 1, Entry(i, 1, "1-12", h.Api.Video(5000 + i, $"s{i}-OP1.webm"))));
            h.Library.AddSeries(300 + i, $"S{i:00}");
        }

        h.Config.MaxFetchesPerScan = 28;

        var status = await h.Scan();

        Assert.Equal(
            "Dry run: a live scan would fetch 28 theme(s) from AnimeThemes, across 28 series; 2 more would wait for later scans (over the per-scan download limit). "
            + "Import pace (gentle: up to 25 files per batch, 30 minutes apart): 2 batches over about 30 minutes. Nothing was written.",
            status.Summary);
    }

    [Fact]
    public async Task LiveSummaryIsInThePastTense()
    {
        using var h = new Harness();
        Mixed(h);
        h.Fetching();
        // Something is already where b-ED1 would go: that one fails.
        var dir = Path.Combine(h.Library.Drop, "AnimeThemes");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "b-ED1.webm"), "in the way");

        var status = await h.Scan();

        Assert.Equal(
            "Live scan: fetched 1 theme(s) from AnimeThemes, copied 1 from the local collection; already had 1; "
            + "skipped 1 (1 no AniDB credits entry); failed 1 (1 a file of that name is in the drop folder).",
            status.Summary);
        Assert.StartsWith(status.Summary, status.Message);
        Assert.False(status.LastScanDryRun);
        var b = status.Report.Single(p => p.AnidbAnimeID == 200).Themes;
        Assert.Equal(FetchOutcome.Copied, b.Single(t => t.Slug == "OP1").Outcome);
        Assert.Equal(FetchOutcome.Failed, b.Single(t => t.Slug == "ED1").Outcome);
        Assert.Equal(FetchOutcome.Downloaded, status.Report.Single(p => p.AnidbAnimeID == 100).Themes.Single(t => t.Slug == "ED1").Outcome);
    }

    [Fact]
    public async Task ASecondLiveScanSaysWhatItAlreadyHad()
    {
        using var h = new Harness();
        Mixed(h);
        h.Fetching();
        await h.Scan();
        h.Clock.Now += TimeSpan.FromHours(1);

        var status = await h.Scan();

        Assert.Equal(
            "Live scan: fetched 0 theme(s) from AnimeThemes; already had 4 (1 yours, 3 fetched by the plugin before); skipped 1 (1 no AniDB credits entry).",
            status.Summary);
    }

    [Fact]
    public void SummaryNamesHowAnUnfinishedScanEnded()
    {
        var plan = new SeriesPlan { ShokoSeriesID = 1, AnidbAnimeID = 1, Title = "X" };
        plan.Themes.Add(Theme("OP1", FetchOutcome.Downloaded));
        plan.Themes.Add(Theme("ED1", FetchOutcome.Pending));
        plan.Themes.Add(Theme("ED2", FetchOutcome.Deferred));
        List<SeriesPlan> report = [plan];

        Assert.Equal("Live scan so far: fetched 1 theme(s) from AnimeThemes; 1 wait for later batches; 1 left for the next scan (over the per-scan download limit).",
            ScanSummary.Describe(report, false, ScanEnd.Running));
        Assert.Contains("1 not written: the scan was stopped", ScanSummary.Describe(report, false, ScanEnd.Stopped));
        Assert.Contains("1 not written: Shoko stopped during the scan", ScanSummary.Describe(report, false, ScanEnd.Interrupted));
        Assert.Contains("1 not written: the scan ended early", ScanSummary.Describe(report, false, ScanEnd.Failed));

        static ThemeDecision Theme(string slug, FetchOutcome outcome) => new()
        {
            Slug = slug,
            Kind = ThemeKind.OP,
            Slot = new(ThemeKind.OP, slug[^1] - '0'),
            Action = ThemeAction.Fetch,
            Reason = "r",
            Outcome = outcome,
        };
    }

    [Fact]
    public async Task TheReportSurvivesARestart()
    {
        using var h = new Harness(keepScans: true);
        Mixed(h);
        h.Fetching();
        var before = await h.Scan();
        var finished = before.LastScanAt;

        h.Clock.Now += TimeSpan.FromHours(3);
        var after = h.NewService().Status;

        Assert.Equal("Idle", after.State);
        Assert.Equal(finished, after.LastScanAt);
        Assert.False(after.LastScanDryRun);
        Assert.Equal(ScanEnd.Done, after.LastScanEnd);
        Assert.Equal(before.Summary, after.Summary);
        Assert.Equal(before.Message, after.Message);
        Assert.Equal(before.Report.Count, after.Report.Count);
        var ed = after.Report.Single(p => p.AnidbAnimeID == 100).Themes.Single(t => t.Slug == "ED1");
        Assert.Equal(FetchOutcome.Downloaded, ed.Outcome);
        Assert.Equal("a-ED1.webm", ed.FileName);
        Assert.NotNull(ed.WrittenPath);
        // The export works from the saved report too.
        Assert.True(NeededFiles.From(after).Scanned);
        Assert.Equal(finished, NeededFiles.From(after).ScannedAt);
    }

    [Fact]
    public async Task ADryRunReportSurvivesARestartForTheExport()
    {
        using var h = new Harness(keepScans: true);
        Mixed(h);
        await h.Scan();

        var list = NeededFiles.From(h.NewService().Status);

        Assert.True(list.Scanned);
        Assert.Equal(["a-ED1.webm", "b-ED1.webm", "b-OP1.webm"], list.Files.Select(f => f.Name));
    }

    [Fact]
    public async Task ARestartDuringAPacedScanIsReportedAndThePaceHolds()
    {
        using var h = new Harness(keepScans: true);
        for (var i = 0; i < 3; i++)
        {
            h.Api.AddAnime(300 + i, "s" + i, "ANIDB", 300 + i, Theme(i, "OP", 1, Entry(i, 1, "1-12", h.Api.Video(5000 + i, $"s{i}-OP1.webm"))));
            h.Library.AddSeries(300 + i, $"S{i}");
        }

        h.Config.ImportPace = AnimeThemesConfiguration.PaceCustom;
        h.Config.BatchSize = 1;
        h.Config.BatchMinutes = 30;
        h.Fetching();

        // Shoko "stops" while the scan waits for its second batch: the wait never returns, and the service is dropped.
        var waiting = new TaskCompletionSource();
        h.NewService(async (span, ct) =>
        {
            if (span < TimeSpan.FromMinutes(1))
                return;
            waiting.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        var dying = h.Service;
        Assert.True(dying.StartScan());
        await waiting.Task;
        var batchAt = h.Clock.Now;

        h.Clock.Now += TimeSpan.FromMinutes(10);
        var restarted = h.NewService().Status;

        Assert.Equal(ScanEnd.Interrupted, restarted.LastScanEnd);
        Assert.Contains("Shoko stopped during the last scan", restarted.Message);
        Assert.Equal("Live scan: fetched 1 theme(s) from AnimeThemes; 2 not written: Shoko stopped during the scan, the next scan picks them up.", restarted.Summary);

        // The next scan re-plans; its first batch waits the 20 minutes left of the pace.
        var status = await h.Scan();
        Assert.Equal([TimeSpan.FromMinutes(20), TimeSpan.FromMinutes(30)], h.BatchWaits);
        Assert.Equal(3, h.Ledger.Entries.Count);
        Assert.Equal(batchAt + TimeSpan.FromMinutes(30), h.Ledger.Entries.OrderBy(e => e.WrittenAt).ElementAt(1).WrittenAt);
        Assert.Equal(ScanEnd.Done, status.LastScanEnd);

        dying.Stop();
        await dying.Running;
    }

    [Fact]
    public void AnUnreadableStoreIsIgnored()
    {
        var file = Path.Combine(Path.GetTempPath(), "animethemes-store-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(file, "{ not json");
            Assert.Null(new ScanStore(file).Load());
            Assert.Null(new ScanStore(null).Load());
        }
        finally
        {
            File.Delete(file);
        }
    }
}
