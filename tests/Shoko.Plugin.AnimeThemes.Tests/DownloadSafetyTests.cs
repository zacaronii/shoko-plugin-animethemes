// SPDX-License-Identifier: GPL-3.0-only
using System.Text.Json.Nodes;
using static Shoko.Plugin.AnimeThemes.Tests.FakeAnimeThemes;

namespace Shoko.Plugin.AnimeThemes.Tests;

public class DownloadSafetyTests
{
    private static ThemeDecision OP1(RunStatus status) => status.Report.Single().Themes.Single(t => t.Slug == "OP1");

    /// <summary>A series with one OP whose video the test can change.</summary>
    private static JsonObject OneTheme(Harness h)
    {
        var video = h.Api.Video(1001, "show-OP1.webm");
        h.Api.AddAnime(100, "show", "ANIDB", 100, Theme(1001, "OP", 1, Entry(1001, 1, "1-12", video)));
        h.Library.AddSeries(100, "Show", credits: [new CreditEpisode(1001, "Opening", [])]);
        h.Fetching();
        return video;
    }

    private static void Serve(Harness h, JsonObject video, string link, byte[] bytes)
    {
        video["link"] = link;
        h.Api.Files[link] = bytes;
    }

    [Theory]
    [InlineData("http://v.animethemes.moe/show-OP1.webm")]
    [InlineData("https://elsewhere.example/show-OP1.webm")]
    [InlineData("https://animethemes.moe.elsewhere.example/show-OP1.webm")]
    [InlineData("https://v.animethemes.moe:8443/show-OP1.webm")]
    public async Task OnlyHttpsLinksOnAnimeThemesHostsAreFetched(string link)
    {
        using var h = new Harness();
        var video = OneTheme(h);
        Serve(h, video, link, new byte[64]);

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Skip, OP1(status).Action);
        Assert.Contains("Not an AnimeThemes download address", OP1(status).Reason);
        Assert.DoesNotContain(h.Api.Requests, r => r.AbsoluteUri == new Uri(link).AbsoluteUri);
        Assert.Empty(h.DropFiles);
    }

    [Fact]
    public async Task ADownloadStopsAsSoonAsItPassesTheExpectedSize()
    {
        using var h = new Harness();
        var video = OneTheme(h);
        var link = video["link"]!.GetValue<string>();
        h.Api.Files[link] = new byte[1 << 20]; // AnimeThemes said 64 bytes; the host sends a megabyte.

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Skip, OP1(status).Action);
        Assert.InRange(h.Api.BytesRead[link], 64, 64 + 16);
        Assert.Empty(h.DropFiles); // the partial file is gone
    }

    [Fact]
    public async Task ADownloadOfUnknownSizeStopsAtTheCap()
    {
        using var h = new Harness();
        var video = OneTheme(h);
        video["size"] = 0;
        var link = video["link"]!.GetValue<string>();
        h.Api.Files[link] = new byte[1 << 20];
        h.Api.UnknownSizeCap = 1000;
        h.NewService();

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Skip, OP1(status).Action);
        Assert.InRange(h.Api.BytesRead[link], 1000, 1000 + 16);
        Assert.Empty(h.DropFiles);
    }

    [Fact]
    public async Task NothingIsWrittenWhenTheDropFoldersDriveIsNearlyFull()
    {
        using var h = new Harness();
        OneTheme(h);
        string? asked = null;
        h.Service.FreeSpace = folder =>
        {
            asked = folder;
            return ThemesService.FreeSpaceMargin + 63; // one byte short of the 64-byte file plus the margin
        };

        var status = await h.Scan();

        Assert.Equal(h.Library.Drop, asked);
        Assert.Equal(ThemeAction.Skip, OP1(status).Action);
        Assert.Contains("drive", OP1(status).Reason);
        Assert.Empty(h.Api.Downloads);
        Assert.Empty(h.DropFiles);

        h.Service.FreeSpace = _ => ThemesService.FreeSpaceMargin + 64;
        status = await h.Scan();
        Assert.Equal(ThemeAction.Fetch, OP1(status).Action);
        Assert.Single(h.DropFiles);
    }

    [Fact]
    public void TheRealFreeSpaceCheckReadsTheDrive()
    {
        using var h = new Harness();
        Assert.True(h.Service.FreeSpace(h.Library.Drop) > 0);
    }

    [Fact]
    public async Task APartialFileOfAKilledDownloadIsRemovedWhenItsThemeIsFetched()
    {
        using var h = new Harness();
        OneTheme(h);
        var folder = Directory.CreateDirectory(Path.Combine(h.Library.Drop, "AnimeThemes")).FullName;
        File.WriteAllText(Path.Combine(folder, "show-OP1.webm.0a1b2c3d.part"), "half");
        string[] others = ["show-OP1.webm.part", "show-OP1.webm.notours1.part", "other-OP1.webm.0a1b2c3d.part"];
        foreach (var name in others)
            File.WriteAllText(Path.Combine(folder, name), "someone's");

        await h.Scan();

        Assert.Equal(others.Append("show-OP1.webm").Order(StringComparer.Ordinal), h.DropFiles.Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AnAbsurdRetryAfterHoldsRequestsBackForAWhileOnly()
    {
        using var h = new Harness();
        var waits = new List<TimeSpan>();
        var gate = new RequestGate(() => 90, h.Clock, (span, _) =>
        {
            waits.Add(span);
            h.Clock.Now += span;
            return Task.CompletedTask;
        });
        h.Api.Interjections.Enqueue(() =>
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new(TimeSpan.FromDays(100));
            return response;
        });

        await h.Api.Client(gate).FindAsync(AnimeThemesClient.SiteAnidb, [1], TestContext.Current.CancellationToken);

        Assert.Equal(AnimeThemesClient.MaxRetryAfter, Assert.Single(waits));
    }
}
