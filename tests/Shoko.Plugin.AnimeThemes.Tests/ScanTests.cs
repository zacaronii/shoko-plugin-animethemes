// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using static Shoko.Plugin.AnimeThemes.Tests.FakeAnimeThemes;

namespace Shoko.Plugin.AnimeThemes.Tests;

public class ScanTests
{
    /// <summary>A series with an OP1 and an ED1 on AnimeThemes, both creditless BD.</summary>
    private static void TwoThemes(Harness h, int anidb = 100, string slug = "show")
    {
        h.Api.AddAnime(anidb, slug, "ANIDB", anidb,
            Theme(anidb * 10 + 1, "OP", 1, Entry(anidb * 10 + 1, 1, "1-12", h.Api.Video(anidb * 10 + 1, $"{slug}-OP1.webm"))),
            Theme(anidb * 10 + 2, "ED", 1, Entry(anidb * 10 + 2, 1, "1-12", h.Api.Video(anidb * 10 + 2, $"{slug}-ED1.webm"))));
    }

    private static ThemeDecision Decision(RunStatus status, int anidb, string slug)
        => status.Report.Single(p => p.AnidbAnimeID == anidb).Themes.Single(t => t.Slug == slug);

    [Fact]
    public async Task DryRunListsAndWritesNothing()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");

        var status = await h.Scan();

        Assert.True(status.DryRun);
        Assert.Equal(ThemeAction.Fetch, Decision(status, 100, "OP1").Action);
        Assert.Equal(ThemeAction.Fetch, Decision(status, 100, "ED1").Action);
        Assert.Empty(h.DropFiles);
        Assert.Empty(h.Api.Downloads);
        Assert.Empty(h.Ledger.Entries);
        Assert.Empty(h.Library.Notified);
        Assert.Contains("Nothing was written", status.Message);
    }

    [Fact]
    public async Task EnabledButDryRunStillWritesNothing()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Config.Enabled = true;

        await h.Scan();

        Assert.Empty(h.DropFiles);
        Assert.Empty(h.Api.Downloads);
    }

    [Fact]
    public async Task FetchesMissingThemesIntoTheDropFolderAndTellsShoko()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();

        var status = await h.Scan();

        Assert.Equal(2, status.Fetched);
        var op = Path.Combine(h.Library.Drop, "AnimeThemes", "show-OP1.webm");
        Assert.True(File.Exists(op));
        Assert.Contains(op, h.Library.Notified);
        var entry = h.Ledger.FindBySlot(100, new(ThemeKind.OP, 1))!;
        Assert.Equal(1001, entry.AnidbEpisodeID);
        Assert.Equal(new FileInfo(op).Length, entry.Size);
        Assert.Equal(await ThemeLedger.HashFile(op, TestContext.Current.CancellationToken), entry.Sha256);
        Assert.True(entry.Creditless);
        Assert.Empty(Directory.EnumerateFiles(h.Library.Drop, "*.part", SearchOption.AllDirectories));
        // One pause between the two downloads, none after the last.
        Assert.Single(h.Delays);
    }

    [Fact]
    public async Task OwnerHasNcop1SoOp1IsSkipped()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show", files: ["[Group] Show - NCOP1 [BD 1080p].mkv"]);
        h.Fetching();

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Owned, Decision(status, 100, "OP1").Action);
        Assert.Equal(ThemeAction.Fetch, Decision(status, 100, "ED1").Action);
        Assert.False(File.Exists(Path.Combine(h.Library.Drop, "AnimeThemes", "show-OP1.webm")));
        Assert.True(File.Exists(Path.Combine(h.Library.Drop, "AnimeThemes", "show-ED1.webm")));
        Assert.DoesNotContain(h.Api.Downloads, u => u.AbsoluteUri.Contains("OP1"));
    }

    [Fact]
    public async Task OwnersFileOnTheCreditsEpisodeWins()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Library.Link(100, 1002, "/media/anime/Show/Show - Ending (Creditless).mkv");

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Owned, Decision(status, 100, "ED1").Action);
        Assert.Equal(ThemeAction.Fetch, Decision(status, 100, "OP1").Action);
    }

    [Fact]
    public async Task CreditlessReleaseFlagCounts()
    {
        using var h = new Harness();
        TwoThemes(h);
        var s = h.Library.AddSeries(100, "Show");
        h.Library.Series[0] = s with { CreditlessFlags = ["[Group] Show - NCED.mkv"] };

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Owned, Decision(status, 100, "ED1").Action);
    }

    [Fact]
    public async Task NeverOverwritesAFileAlreadyThere()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        var dir = Path.Combine(h.Library.Drop, "AnimeThemes");
        Directory.CreateDirectory(dir);
        var existing = Path.Combine(dir, "show-OP1.webm");
        File.WriteAllText(existing, "the owner's own file");

        var status = await h.Scan();

        Assert.Equal("the owner's own file", File.ReadAllText(existing));
        Assert.Equal(ThemeAction.Skip, Decision(status, 100, "OP1").Action);
        Assert.Contains("never overwritten", Decision(status, 100, "OP1").Reason);
        Assert.Null(h.Ledger.FindBySlot(100, new(ThemeKind.OP, 1)));
        Assert.NotNull(h.Ledger.FindBySlot(100, new(ThemeKind.ED, 1)));
    }

    [Fact]
    public async Task ASecondScanDoesNotFetchAgain()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        await h.Scan();
        var downloads = h.Api.Downloads.Count();

        // Shoko has linked the OP but not yet the ED.
        h.Library.Link(100, 1001, h.Ledger.FindBySlot(100, new(ThemeKind.OP, 1))!.Path);
        var status = await h.Scan();

        Assert.Equal(downloads, h.Api.Downloads.Count());
        Assert.Equal(ThemeAction.AlreadyFetched, Decision(status, 100, "OP1").Action);
        Assert.Equal(ThemeAction.AlreadyFetched, Decision(status, 100, "ED1").Action);
        Assert.Equal(0, status.Fetched);
    }

    [Fact]
    public async Task UndoRemovesOnlyUnchangedPluginFiles()
    {
        using var h = new Harness();
        TwoThemes(h);
        var series = h.Library.AddSeries(100, "Show");
        h.Fetching();
        await h.Scan();
        var op = h.Ledger.FindBySlot(100, new(ThemeKind.OP, 1))!.Path;
        var ed = h.Ledger.FindBySlot(100, new(ThemeKind.ED, 1))!.Path;
        File.AppendAllText(ed, "edited by the owner");

        var status = await h.Undo();

        Assert.False(File.Exists(op));
        Assert.True(File.Exists(ed));
        Assert.Single(h.Ledger.Entries);
        Assert.Equal(1, status.Removed);
        Assert.Contains("kept 1", status.Message);
        // The owner's episodes are untouched.
        Assert.All(series.FilePaths, p => Assert.True(File.Exists(p)));
        Assert.Equal([op], h.Library.Removed);
    }

    [Fact]
    public async Task UndoForgetsFilesThatAreAlreadyGone()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        await h.Scan();
        // Shoko saw them (the release provider recorded their file IDs), then they went.
        var id = 500;
        foreach (var e in h.Ledger.Entries)
        {
            h.Ledger.Update(e, x => x.ShokoFileID = ++id);
            File.Delete(e.Path);
        }

        var status = await h.Undo();

        Assert.Empty(h.Ledger.Entries);
        Assert.Contains("already gone", status.Message);
    }

    [Theory]
    [InlineData(false)] // the managed folder itself is gone
    [InlineData(true)] // an empty mount point is left
    public async Task UndoKeepsTheRecordsOfFilesWhoseDriveIsAway(bool mountPoint)
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        await h.Scan();
        var id = 500;
        foreach (var e in h.Ledger.Entries)
            h.Ledger.Update(e, x => x.ShokoFileID = ++id);
        var away = h.Library.Drop + ".away";
        Directory.Move(h.Library.Drop, away);
        if (mountPoint)
            Directory.CreateDirectory(h.Library.Drop);

        var status = await h.Undo();

        Assert.Equal(2, h.Ledger.Entries.Count);
        Assert.Contains("kept the records of 2 it could not find", status.Message);

        // Back: undo removes them.
        if (mountPoint)
            Directory.Delete(h.Library.Drop);
        Directory.Move(away, h.Library.Drop);
        Assert.Equal(2, (await h.Undo()).Removed);
        Assert.Empty(h.Ledger.Entries);
    }

    [Fact]
    public async Task UndoForgetsFilesWhoseShowsFolderWasDeleted()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Library.AddSeries(101, "Another Show");
        h.Fetching();
        await h.Scan();
        // Shoko moved them into the show's folder, which the owner deleted later.
        var id = 500;
        foreach (var e in h.Ledger.Entries)
        {
            File.Delete(e.Path);
            h.Ledger.Update(e, x => (x.ShokoFileID, x.CurrentPath) = (++id, Path.Combine(h.Library.Root, "anime", "Show", "Credits", Path.GetFileName(e.Path))));
        }

        await h.Undo();

        Assert.Empty(h.Ledger.Entries);
    }

    [Fact]
    public async Task UndoKeepsRecordsItCannotCheck()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        await h.Scan();
        // No Shoko file ID and not at its path: it may only have moved.
        foreach (var e in h.Ledger.Entries)
            File.Delete(e.Path);

        var status = await h.Undo();

        Assert.Equal(2, h.Ledger.Entries.Count);
        Assert.Contains("kept the records of 2 it could not find", status.Message);
    }

    [Fact]
    public async Task UndoNeverRemovesTheOwnersIdenticalCopyOfTheSameVideo()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        await h.Scan();
        var entry = h.Ledger.FindBySlot(100, new(ThemeKind.OP, 1))!;
        var written = entry.Path;

        // The owner has a byte-identical copy: Shoko sees one video with two locations, the owner's first.
        var owners = Path.Combine(h.Library.Root, "anime", "Show", "Show - NCOP1.webm");
        File.Copy(written, owners);
        h.Library.AddLocation(1, 7, owners);
        h.Library.AddLocation(2, 7, written);
        h.Ledger.Update(entry, e =>
        {
            e.ShokoVideoID = 7;
            e.ShokoFileID = 2;
        });

        // Shoko's renamer moves the plugin's copy before the ledger hears of it.
        var moved = Path.Combine(h.Library.Root, "anime", "Show", "Show - Opening 1.webm");
        File.Move(written, moved);
        h.Library.AddLocation(2, 7, moved);

        await h.Undo();

        Assert.True(File.Exists(owners));
        Assert.False(File.Exists(moved));
        Assert.DoesNotContain(owners, h.Library.Removed);

        // With the plugin's copy gone, a second undo finds nothing to remove.
        h.Ledger.Add(new LedgerEntry { Path = written, Size = new FileInfo(owners).Length, Sha256 = entry.Sha256, ShokoVideoID = 7, ShokoFileID = 2, AnidbAnimeID = 100 });
        var status = await h.Undo();
        Assert.True(File.Exists(owners));
        Assert.Equal(0, status.Removed);
    }

    [Fact]
    public async Task OwnersOwnFileSupersedesThePluginsCopy()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        await h.Scan();
        var op = h.Ledger.FindBySlot(100, new(ThemeKind.OP, 1))!.Path;

        // The owner adds a Blu-ray NCOP1.
        var ownNcop = Path.Combine(h.Library.Root, "anime", "Show", "Show - NCOP1.mkv");
        File.WriteAllText(ownNcop, "owner");
        var s = h.Library.Series[0];
        h.Library.Series[0] = s with { FilePaths = [.. s.FilePaths, ownNcop] };
        var status = await h.Scan();

        Assert.Equal(ThemeAction.Superseded, Decision(status, 100, "OP1").Action);
        Assert.False(File.Exists(op));
        Assert.True(File.Exists(ownNcop));
        Assert.Null(h.Ledger.FindBySlot(100, new(ThemeKind.OP, 1)));
    }

    [Fact]
    public async Task DryRunNeverRemovesSupersededCopies()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        await h.Scan();
        var op = h.Ledger.FindBySlot(100, new(ThemeKind.OP, 1))!.Path;
        var s = h.Library.Series[0];
        h.Library.Series[0] = s with { FilePaths = [.. s.FilePaths, "/x/Show - NCOP1.mkv"] };
        h.Config.DryRun = true;

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Superseded, Decision(status, 100, "OP1").Action);
        Assert.True(File.Exists(op));
    }

    [Fact]
    public async Task NoCreditsEntryOnAnidbMeansNoFetch()
    {
        using var h = new Harness();
        h.Api.AddAnime(100, "show", "ANIDB", 100,
            Theme(1, "OP", 2, Entry(1, 1, "1-12", h.Api.Video(1, "show-OP2.webm"))));
        h.Library.AddSeries(100, "Show");
        h.Fetching();

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Skip, Decision(status, 100, "OP2").Action);
        Assert.Contains("no credits entry", Decision(status, 100, "OP2").Reason);
        Assert.Empty(h.DropFiles);
    }

    [Fact]
    public async Task InsertsAreOffByDefault()
    {
        using var h = new Harness();
        h.Api.AddAnime(100, "show", "ANIDB", 100, Theme(1, "IN", 1, Entry(1, 1, "3", h.Api.Video(1, "show-IN1.webm"))));
        h.Library.AddSeries(100, "Show", 12, null, new CreditEpisode(5, "Insert Song", []));

        var status = await h.Scan();
        Assert.Empty(status.Report.Single().Themes);

        h.Config.IncludeInserts = true;
        status = await h.Scan();
        Assert.Equal(ThemeAction.Fetch, Decision(status, 100, "IN1").Action);
    }

    [Fact]
    public async Task KindsCanBeSwitchedOff()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Config.IncludeEndings = false;

        var status = await h.Scan();

        Assert.Equal(["OP1"], status.Report.Single().Themes.Select(t => t.Slug));
    }

    [Fact]
    public async Task ExcludedSeriesAreLeftOut()
    {
        using var h = new Harness();
        TwoThemes(h, 100, "a");
        TwoThemes(h, 200, "b");
        h.Library.AddSeries(100, "A");
        h.Library.AddSeries(200, "B");
        h.Config.ExcludeAnidbIDs = [200];

        var status = await h.Scan();

        Assert.Equal([100], status.Report.Select(p => p.AnidbAnimeID));
    }

    [Fact]
    public async Task FoundThroughTheAnilistMappingWhenAnidbIsUnknown()
    {
        using var h = new Harness();
        h.Api.AddAnime(1, "show", "ANILIST", 555,
            Theme(1, "OP", 1, Entry(1, 1, "1-12", h.Api.Video(1, "show-OP1.webm"))));
        h.Library.AddSeries(100, "Show");
        h.Mappings.Map[100] = ([555], []);

        var status = await h.Scan();

        var plan = status.Report.Single();
        Assert.Equal("ANILIST", plan.FoundBy);
        Assert.Equal(ThemeAction.Fetch, plan.Themes.Single().Action);
    }

    [Fact]
    public async Task FoundThroughMalWhenAnilistIsUnknown()
    {
        using var h = new Harness();
        h.Api.AddAnime(1, "show", "MAL", 777,
            Theme(1, "OP", 1, Entry(1, 1, "1-12", h.Api.Video(1, "show-OP1.webm"))));
        h.Library.AddSeries(100, "Show");
        h.Mappings.Map[100] = ([555], [777]);

        var status = await h.Scan();

        Assert.Equal("MAL", status.Report.Single().FoundBy);
    }

    [Fact]
    public async Task NotOnAnimeThemesIsNoted()
    {
        using var h = new Harness();
        h.Library.AddSeries(100, "Show");

        var status = await h.Scan();

        Assert.Equal("Not found on AnimeThemes.", status.Report.Single().Note);
    }

    [Fact]
    public async Task TheScanLimitHoldsTheRestForLater()
    {
        using var h = new Harness();
        TwoThemes(h, 100, "a");
        TwoThemes(h, 200, "b");
        h.Library.AddSeries(100, "A");
        h.Library.AddSeries(200, "B");
        h.Fetching();
        h.Config.MaxFetchesPerScan = 3;

        var status = await h.Scan();

        Assert.Equal(3, status.Fetched);
        Assert.Equal(3, h.Ledger.Entries.Count);
        Assert.Contains("1 left", status.Message);
    }

    [Fact]
    public async Task WebmNotAllowedByShokoMeansNoDownload()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Library.Extensions.Remove(".webm");
        h.Fetching();

        var status = await h.Scan();

        Assert.Empty(h.Api.Downloads);
        Assert.Contains("video extensions", Decision(status, 100, "OP1").Reason);
    }

    [Fact]
    public async Task AudioOnlyFetchesTheOgg()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Library.Extensions.Add(".ogg");
        h.Config.AudioOnly = true;
        h.Fetching();

        await h.Scan();

        Assert.True(File.Exists(Path.Combine(h.Library.Drop, "AnimeThemes", "show-OP1.ogg")));
        Assert.True(h.Ledger.Entries.All(e => e.AudioOnly));
    }

    [Fact]
    public async Task LocalCollectionIsCopiedInsteadOfDownloaded()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        var local = Path.Combine(h.Library.Root, "torrent", "2009");
        Directory.CreateDirectory(local);
        File.WriteAllBytes(Path.Combine(local, "show-OP1.webm"), h.Api.Files["https://v.animethemes.moe/show-OP1.webm"]);
        h.Config.LocalCollectionPath = Path.Combine(h.Library.Root, "torrent");
        h.Fetching();

        await h.Scan();

        Assert.DoesNotContain(h.Api.Downloads, u => u.AbsoluteUri.EndsWith("show-OP1.webm"));
        Assert.Contains(h.Api.Downloads, u => u.AbsoluteUri.EndsWith("show-ED1.webm"));
        Assert.Equal(2, h.Ledger.Entries.Count);
    }

    [Fact]
    public async Task LocalCopiesAreNotCappedByTheDownloadLimit()
    {
        using var h = new Harness();
        var local = Path.Combine(h.Library.Root, "torrent");
        Directory.CreateDirectory(local);
        foreach (var (anidb, slug) in new[] { (100, "a"), (200, "b"), (300, "c") })
        {
            TwoThemes(h, anidb, slug);
            h.Library.AddSeries(anidb, slug.ToUpperInvariant());
        }

        // Five of the six themes are in the local collection; only c-ED1 must come from the site.
        foreach (var name in new[] { "a-OP1.webm", "a-ED1.webm", "b-OP1.webm", "b-ED1.webm", "c-OP1.webm" })
            File.WriteAllBytes(Path.Combine(local, name), h.Api.Files["https://v.animethemes.moe/" + name]);
        h.Config.LocalCollectionPath = local;
        h.Config.MaxFetchesPerScan = 1;
        h.Fetching();

        var status = await h.Scan();

        Assert.Equal(6, status.Fetched);
        Assert.Equal(6, h.Ledger.Entries.Count);
        Assert.Equal(["https://v.animethemes.moe/c-ED1.webm"], h.Api.Downloads.Select(u => u.AbsoluteUri));
        // No pause around copies; there was only one download, so no pause at all.
        Assert.Empty(h.Delays);
    }

    [Fact]
    public async Task TheDownloadLimitStillHoldsBesideLocalCopies()
    {
        using var h = new Harness();
        var local = Path.Combine(h.Library.Root, "torrent");
        Directory.CreateDirectory(local);
        TwoThemes(h, 100, "a");
        TwoThemes(h, 200, "b");
        h.Library.AddSeries(100, "A");
        h.Library.AddSeries(200, "B");
        File.WriteAllBytes(Path.Combine(local, "b-ED1.webm"), h.Api.Files["https://v.animethemes.moe/b-ED1.webm"]);
        h.Config.LocalCollectionPath = local;
        h.Config.MaxFetchesPerScan = 2;
        h.Fetching();

        var status = await h.Scan();

        // a-ED1, a-OP1 downloaded (the limit), b-ED1 copied, b-OP1 left for the next scan.
        Assert.Equal(3, status.Fetched);
        Assert.Equal(2, h.Api.Downloads.Count());
        Assert.Contains("over this scan's limit of 2 downloads", Decision(status, 200, "OP1").Reason);
        Assert.Single(h.Delays);
    }

    [Fact]
    public async Task AnimeThemesDownEndsTheScanWithAMessage()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        h.Api.Interjections.Enqueue(() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));

        var status = await h.Scan();

        Assert.Equal("Idle", status.State);
        Assert.Contains("503", status.Message);
        Assert.Empty(h.DropFiles);
    }

    [Fact]
    public async Task TooManyRequestsIsRetriedAfterAPause()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Api.Interjections.Enqueue(() =>
        {
            var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return r;
        });

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Fetch, Decision(status, 100, "OP1").Action);
        Assert.Equal(2, h.Api.Requests.Count(r => r.AbsoluteUri.StartsWith(Api)));
    }

    [Fact]
    public async Task NoDropFolderMeansNoDownload()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Library.Folders.Clear();
        h.Fetching();

        var status = await h.Scan();

        Assert.Empty(h.Api.Downloads);
        Assert.Contains("drop source", status.Message);
    }

    [Fact]
    public async Task StopEndsTheRun()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        var gate = new TaskCompletionSource();
        var service = new ThemesService(h.Library, h.Api.Client(), h.Mappings, h.Ledger, () => h.Config, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            async (_, ct) => { gate.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); });

        Assert.True(service.StartScan());
        await gate.Task;
        Assert.True(service.Stop());
        await service.Running;

        Assert.Equal("Idle", service.Status.State);
        Assert.Equal("Stopped.", service.Status.Message);
        Assert.Single(h.Ledger.Entries);
    }

    [Fact]
    public async Task OnlyOneRunAtATime()
    {
        using var h = new Harness();
        var gate = new TaskCompletionSource();
        var lib = new BlockingLibrary(h.Library, gate.Task);
        var service = new ThemesService(lib, h.Api.Client(), h.Mappings, h.Ledger, () => h.Config, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);

        Assert.True(service.StartScan());
        Assert.False(service.StartScan());
        Assert.False(service.StartUndo());
        Assert.False(service.StartRebuild(dryRun: true));
        gate.SetResult();
        await service.Running;
        Assert.True(service.StartUndo());
        await service.Running;
    }

    private sealed class BlockingLibrary(FakeLibrary inner, Task gate) : ILibrary
    {
        public IReadOnlyList<SeriesSnapshot> GetSeries()
        {
            gate.Wait();
            return inner.GetSeries();
        }

        public IReadOnlyList<DropFolder> GetDropFolders() => inner.GetDropFolders();

        public bool IsAllowedExtension(string fileName) => inner.IsAllowedExtension(fileName);

        public Task NotifyNewFile(string absolutePath) => inner.NotifyNewFile(absolutePath);

        public LocatedFile? Locate(LedgerEntry entry) => inner.Locate(entry);

        public bool MayStillExist(LedgerEntry entry) => inner.MayStillExist(entry);

        public Task Remove(LocatedFile file) => inner.Remove(file);

        public IReadOnlyList<PluginFile> FindPluginFiles() => inner.FindPluginFiles();
    }
}
