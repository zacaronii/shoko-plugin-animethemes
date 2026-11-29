// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shoko.Abstractions.Extensions;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Enums;
using Shoko.Abstractions.Video.Hashing;
using Shoko.Abstractions.Video.Release;

namespace Shoko.Plugin.AnimeThemes.Tests;

public class ProviderTests
{
    private static LedgerEntry Entry(string path = "/drop/AnimeThemes/show-OP1.webm") => new()
    {
        Path = path,
        Size = 1234,
        Sha256 = "x",
        AnidbAnimeID = 100,
        AnidbEpisodeID = 1001,
        Kind = ThemeKind.OP,
        Number = 1,
        Slug = "OP1",
        VideoID = 42,
        Basename = "show-OP1.webm",
        Creditless = true,
        Source = "BD",
        Resolution = 1080,
    };

    private static IVideo Video(int id, long size, string ed2k, params string[] paths)
    {
        var files = paths.Select((p, i) =>
        {
            var f = new Mock<IVideoFile>();
            f.SetupGet(x => x.ID).Returns(id * 100 + i + 1);
            f.SetupGet(x => x.Path).Returns(p);
            return f.Object;
        }).ToList();
        var v = new Mock<IVideo>();
        v.SetupGet(x => x.LocalID).Returns(id);
        v.SetupGet(x => x.Size).Returns(size);
        v.SetupGet(x => x.ED2K).Returns(ed2k);
        v.SetupGet(x => x.Files).Returns(files);
        v.SetupGet(x => x.Hashes).Returns(new List<IHashDigest>());
        return v.Object;
    }

    private static ThemesReleaseProvider Provider(ThemeLedger ledger) => new(ledger, NullLogger<ThemesReleaseProvider>.Instance);

    [Fact]
    public async Task IdentifiesItsOwnFileByPathAndSize()
    {
        var ledger = new ThemeLedger(null);
        ledger.Add(Entry());
        var release = await Provider(ledger).GetReleaseInfoForVideo(new ReleaseInfoContext { Video = Video(7, 1234, "ABC", "/drop/AnimeThemes/show-OP1.webm"), IsAutomatic = true }, TestContext.Current.CancellationToken);

        Assert.NotNull(release);
        var xref = Assert.Single(release!.CrossReferences);
        Assert.Equal(release.CrossReferences, [ReleaseVideoCrossReference.ForAniDB(1001, 100)], new XrefComparer());
        Assert.True(release.IsCreditless);
        Assert.Equal(ReleaseSource.BluRay, release.Source);
        Assert.Equal("animethemes://42/100-1001", release.ID);
        // It learns Shoko's video ID and hash, to follow the file after relocation.
        Assert.Equal(7, ledger.Entries[0].ShokoVideoID);
        Assert.Equal("ABC", ledger.Entries[0].Ed2k);
    }

    [Fact]
    public async Task RecordsOnlyTheLocationAtItsOwnPath()
    {
        var ledger = new ThemeLedger(null);
        var e = Entry();
        e.Ed2k = "ABC";
        ledger.Add(e);
        var provider = Provider(ledger);

        // The owner's identical copy (location 701) and the plugin's (702): the plugin's own is recorded.
        await provider.GetReleaseInfoForVideo(new ReleaseInfoContext { Video = Video(7, 1234, "ABC", "/anime/Show/NCOP1.webm", "/drop/AnimeThemes/show-OP1.webm"), IsAutomatic = true }, TestContext.Current.CancellationToken);
        Assert.Equal(702, ledger.Entries[0].ShokoFileID);

        // Matched by hash only, no location is the plugin's: none is recorded.
        ledger.Update(e, x => x.ShokoFileID = null);
        await provider.GetReleaseInfoForVideo(new ReleaseInfoContext { Video = Video(7, 1234, "ABC", "/anime/Show/NCOP1.webm"), IsAutomatic = true }, TestContext.Current.CancellationToken);
        Assert.Null(ledger.Entries[0].ShokoFileID);
    }

    [Fact]
    public async Task IdentifiesItsOwnFileByHashAfterAMove()
    {
        var ledger = new ThemeLedger(null);
        var e = Entry();
        e.Ed2k = "ABC";
        ledger.Add(e);
        var release = await Provider(ledger).GetReleaseInfoForVideo(new ReleaseInfoContext { Video = Video(7, 1234, "abc", "/anime/Show/Show - Opening.webm"), IsAutomatic = true }, TestContext.Current.CancellationToken);
        Assert.NotNull(release);
    }

    [Fact]
    public async Task AnswersNothingForAnyOtherFile()
    {
        var ledger = new ThemeLedger(null);
        ledger.Add(Entry());
        var provider = Provider(ledger);

        Assert.Null(await provider.GetReleaseInfoForVideo(new ReleaseInfoContext { Video = Video(8, 1234, "DEF", "/anime/Show/[Group] Show - NCOP1.mkv"), IsAutomatic = true }, TestContext.Current.CancellationToken));
        // Same path, other size: not the plugin's file.
        Assert.Null(await provider.GetReleaseInfoForVideo(new ReleaseInfoContext { Video = Video(9, 999, "DEF", "/drop/AnimeThemes/show-OP1.webm"), IsAutomatic = true }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ReadsBackItsReleaseID()
    {
        var ledger = new ThemeLedger(null);
        ledger.Add(Entry());
        var provider = Provider(ledger);

        var release = await provider.GetReleaseInfoById("animethemes://42/100-1001", TestContext.Current.CancellationToken);
        Assert.Equal(1001, release!.CrossReferences.Single().AnidbEpisodeID);
        Assert.Null(await provider.GetReleaseInfoById("other://100-1001", TestContext.Current.CancellationToken));
        Assert.Null(await provider.GetReleaseInfoById("animethemes://garbage", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void LedgerSurvivesARestart()
    {
        var dir = Path.Combine(Path.GetTempPath(), "animethemes-ledger-" + Guid.NewGuid().ToString("N"));
        try
        {
            var file = Path.Combine(dir, "ledger.json");
            new ThemeLedger(file).Add(Entry());
            var again = new ThemeLedger(file);
            Assert.Equal(1001, again.Entries.Single().AnidbEpisodeID);
            Assert.True(again.IsPluginFile("/drop/AnimeThemes/show-OP1.webm"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private sealed class XrefComparer : IEqualityComparer<ReleaseVideoCrossReference>
    {
        public bool Equals(ReleaseVideoCrossReference? x, ReleaseVideoCrossReference? y)
            => x?.AnidbEpisodeID == y?.AnidbEpisodeID && x?.AnidbAnimeID == y?.AnidbAnimeID;

        public int GetHashCode(ReleaseVideoCrossReference obj) => obj.AnidbEpisodeID.GetHashCode();
    }
}
