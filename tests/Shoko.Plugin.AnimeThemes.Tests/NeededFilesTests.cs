// SPDX-License-Identifier: GPL-3.0-only
using static Shoko.Plugin.AnimeThemes.Tests.FakeAnimeThemes;

namespace Shoko.Plugin.AnimeThemes.Tests;

public class NeededFilesTests
{
    private static void TwoThemes(Harness h, int anidb = 100, string slug = "show")
    {
        h.Api.AddAnime(anidb, slug, "ANIDB", anidb,
            Theme(anidb * 10 + 1, "OP", 1, Entry(anidb * 10 + 1, 1, "1-12", h.Api.Video(anidb * 10 + 1, $"{slug}-OP1.webm", size: 64))),
            Theme(anidb * 10 + 2, "ED", 1, Entry(anidb * 10 + 2, 1, "1-12", h.Api.Video(anidb * 10 + 2, $"{slug}-ED1.webm", size: 100))));
    }

    [Fact]
    public void NoScanMeansNoList()
    {
        using var h = new Harness();

        var list = NeededFiles.From(h.Service.Status);

        Assert.False(list.Scanned);
        Assert.Empty(list.Files);
    }

    [Fact]
    public async Task DryRunListsTheAnimeThemesNamesWithSizes()
    {
        using var h = new Harness();
        TwoThemes(h, 100, "Show");
        TwoThemes(h, 200, "Other");
        h.Library.AddSeries(100, "Show");
        h.Library.AddSeries(200, "Other");

        var list = NeededFiles.From(await h.Scan());

        Assert.True(list.Scanned);
        Assert.Equal(["Other-ED1.webm", "Other-OP1.webm", "Show-ED1.webm", "Show-OP1.webm"], list.Files.Select(f => f.Name));
        Assert.Equal(4, list.Count);
        Assert.Equal(2 * (64 + 100), list.TotalSize);
        Assert.Equal("Other-ED1.webm\nOther-OP1.webm\nShow-ED1.webm\nShow-OP1.webm\n", NeededFiles.Text(list.Files));
        var tsv = NeededFiles.Tsv(list.Files).Split('\n');
        Assert.Equal("name\tsize\tanidb\tslug\tseries", tsv[0]);
        Assert.Equal("Other-ED1.webm\t100\t200\tED1\tOther", tsv[1]);
    }

    [Fact]
    public async Task OwnedThemesAreNotListed()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show", files: ["[Group] Show - NCOP1 [BD 1080p].mkv"]);

        var list = NeededFiles.From(await h.Scan());

        Assert.Equal(["show-ED1.webm"], list.Files.Select(f => f.Name));
    }

    [Fact]
    public async Task ForcedDryRunWritesNothingEvenWhenFetchingIsOn()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();

        Assert.True(h.Service.StartScan(forceDryRun: true));
        await h.Service.Running;
        var status = h.Service.Status;

        Assert.True(status.DryRun);
        Assert.Empty(h.DropFiles);
        Assert.Empty(h.Api.Downloads);
        Assert.Equal(2, NeededFiles.From(status).Count);
    }

    [Fact]
    public async Task FilesWrittenByTheScanAreNotListed()
    {
        using var h = new Harness();
        TwoThemes(h);
        h.Library.AddSeries(100, "Show");
        h.Fetching();
        h.Config.MaxFetchesPerScan = 1;

        var list = NeededFiles.From(await h.Scan());

        Assert.Single(list.Files);
        Assert.Single(h.DropFiles);
        Assert.DoesNotContain(Path.GetFileName(h.DropFiles.Single()), list.Files.Select(f => f.Name));
    }
}
