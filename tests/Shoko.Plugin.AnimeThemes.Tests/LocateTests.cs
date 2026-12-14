// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
using Shoko.Abstractions.Video.Release;
using Shoko.Abstractions.Video.Services;

namespace Shoko.Plugin.AnimeThemes.Tests;

/// <summary>
/// Undo deletes what <see cref="ShokoLibrary.Locate"/> returns, so it must
/// only ever return the plugin's own copy, never another location of the
/// same Shoko video (the user's byte-identical copy elsewhere).
/// </summary>
public sealed class LocateTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "animethemes-locate-" + Guid.NewGuid().ToString("N"));

    private readonly Mock<IVideoService> _videos = new();

    private readonly Dictionary<int, Mock<IVideoFile>> _files = [];

    private readonly Dictionary<int, string> _paths = [];

    private readonly Mock<IVideo> _video = new();

    public LocateTests()
    {
        Directory.CreateDirectory(_root);
        _video.SetupGet(v => v.LocalID).Returns(7);
        _video.SetupGet(v => v.ED2K).Returns("E");
        _video.SetupGet(v => v.Size).Returns(10);
        _video.SetupGet(v => v.Episodes).Returns([]);
        _video.SetupGet(v => v.Files).Returns(() => _files.Values.Select(f => f.Object).ToList());
        _videos.Setup(s => s.GetVideoByID(7)).Returns(_video.Object);
        _videos.Setup(s => s.GetVideoByHashAndSize("E", It.IsAny<long>())).Returns(_video.Object);
        _videos.Setup(s => s.GetVideoFileByID(It.IsAny<int>())).Returns((int id) => _files.TryGetValue(id, out var f) ? f.Object : null);
        _videos.Setup(s => s.GetVideoFileByAbsolutePath(It.IsAny<string>()))
            .Returns((string p) => _files.Values.Select(f => f.Object).FirstOrDefault(f => f.Path == p));
        _videos.Setup(s => s.GetUnrecognizedVideos()).Returns([]);
    }

    /// <summary>A file on disk and a Shoko location of video 7 for it.</summary>
    private string Location(int id, string relative)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "same bytes");
        var f = new Mock<IVideoFile>();
        f.SetupGet(x => x.ID).Returns(id);
        _paths[id] = path;
        f.SetupGet(x => x.Path).Returns(() => _paths[id]);
        f.SetupGet(x => x.IsAvailable).Returns(true);
        f.SetupGet(x => x.Video).Returns(_video.Object);
        _files[id] = f;
        return path;
    }

    private (ShokoLibrary Library, ThemeLedger Ledger) Library(LedgerEntry entry)
    {
        var ledger = new ThemeLedger(null);
        ledger.Add(entry);
        var metadata = new Mock<IMetadataService>();
        metadata.Setup(m => m.GetAllShokoSeries()).Returns(Array.Empty<IShokoSeries>());
        return (new ShokoLibrary(metadata.Object, _videos.Object, ledger, NullLogger<ShokoLibrary>.Instance), ledger);
    }

    private static LedgerEntry Entry(string path) => new() { Path = path, Size = 10, Sha256 = "x", Ed2k = "E", ShokoVideoID = 7 };

    [Fact]
    public void FindsThePluginsCopyNotTheUsersIdenticalCopyOfTheSameVideo()
    {
        // The user's copy is the video's first location.
        var users = Location(1, "anime/Show/Show - NCOP1.webm");
        var mine = Location(2, "drop/AnimeThemes/show-OP1.webm");
        var (library, _) = Library(Entry(mine));

        var located = library.Locate(Entry(mine));

        Assert.NotNull(located);
        Assert.Equal(mine, located.Path);
        Assert.NotEqual(users, located.Path);
    }

    [Fact]
    public void FindsNothingWhenOnlyTheUsersCopyIsLeft()
    {
        Location(1, "anime/Show/Show - NCOP1.webm");
        var gone = Path.Combine(_root, "drop/AnimeThemes/show-OP1.webm");
        var (library, _) = Library(Entry(gone));

        Assert.Null(library.Locate(Entry(gone)));
    }

    [Fact]
    public void FollowsTheRecordedShokoFileAfterTheRenamerMovesIt()
    {
        Location(1, "anime/Show/Show - NCOP1.webm");
        var written = Path.Combine(_root, "drop/AnimeThemes/show-OP1.webm");
        var moved = Location(2, "anime/Show/Show - Opening 1.webm");
        var entry = Entry(written);
        entry.ShokoFileID = 2;
        var (library, _) = Library(entry);

        Assert.Equal(new LocatedFile(moved, 2), library.Locate(entry));
    }

    [Fact]
    public void SyncNeverAdoptsTheUsersCopyAsThePluginsPath()
    {
        Location(1, "anime/Show/Show - NCOP1.webm");
        var mine = Location(2, "drop/AnimeThemes/show-OP1.webm");
        var (library, ledger) = Library(Entry(mine));

        library.GetSeries();

        var entry = Assert.Single(ledger.Entries);
        Assert.Null(entry.CurrentPath);
        Assert.Equal(2, entry.ShokoFileID);

        // The renamer moves the plugin's copy: the ledger follows that location, by its ID.
        var moved = Path.Combine(_root, "anime/Show/Show - Opening 1.webm");
        File.Move(mine, moved);
        _paths[2] = moved;
        library.GetSeries();
        Assert.Equal(moved, ledger.Entries[0].CurrentPath);
        Assert.Equal(new LocatedFile(moved, 2), library.Locate(ledger.Entries[0]));
    }

    [Fact]
    public void NumbersShokoGaveToAnotherVideoAreNotFollowed()
    {
        // Shoko's database was recreated: location 2 of video 7 is the user's own file now, and the plugin's copy is location 9 of video 8.
        var users = Location(2, "anime/Other/Other - NCOP1.webm");
        _video.SetupGet(v => v.ED2K).Returns("OTHER");
        _video.SetupGet(v => v.Size).Returns(99);
        var moved = Location(9, "anime/Show/Show - Opening 1.webm");
        var plugins = new Mock<IVideo>();
        plugins.SetupGet(v => v.LocalID).Returns(8);
        plugins.SetupGet(v => v.ED2K).Returns("E");
        plugins.SetupGet(v => v.Size).Returns(10);
        plugins.SetupGet(v => v.Files).Returns(() => [_files[9].Object]);
        _files[9].SetupGet(x => x.Video).Returns(plugins.Object);
        var entry = Entry(Path.Combine(_root, "drop/AnimeThemes/show-OP1.webm"));
        (entry.ShokoFileID, entry.CurrentPath) = (2, moved);
        var (library, ledger) = Library(entry);

        Assert.Equal(new LocatedFile(moved, 9), library.Locate(entry));
        library.GetSeries();

        Assert.Equal((8, 9, moved, "E"), (entry.ShokoVideoID, entry.ShokoFileID, entry.CurrentPath, entry.Ed2k));
        Assert.False(ledger.IsPluginFile(users));
    }

    [Fact]
    public void ARecordWhoseVideoIsNotKnownYetIsLeftAsItIs()
    {
        // As above, but the plugin's copy is not imported again yet, and its place is not known.
        var users = Location(2, "anime/Other/Other - NCOP1.webm");
        _video.SetupGet(v => v.ED2K).Returns("OTHER");
        _video.SetupGet(v => v.Size).Returns(99);
        _videos.Setup(s => s.GetVideoByHashAndSize("E", It.IsAny<long>())).Returns((IVideo?)null);
        var entry = Entry(Path.Combine(_root, "drop/AnimeThemes/show-OP1.webm"));
        entry.ShokoFileID = 2;
        var (library, ledger) = Library(entry);

        library.GetSeries();

        Assert.Null(library.Locate(entry));
        Assert.True(library.MayStillExist(entry)); // so undo keeps its record
        Assert.Equal((7, 2, (string?)null, "E"), (entry.ShokoVideoID, entry.ShokoFileID, entry.CurrentPath, entry.Ed2k));
        Assert.False(ledger.IsPluginFile(users));
    }

    /// <summary>Video 7's release came from the plugin, for AnimeThemes video 42 on AniDB 100 episode 1001.</summary>
    private void PluginRelease()
    {
        var release = new Mock<IReleaseInfo>();
        release.SetupGet(r => r.ID).Returns("animethemes://42/100-1001");
        release.SetupGet(r => r.ProviderName).Returns("AnimeThemes");
        release.SetupGet(r => r.Metadata).Returns("""{"slug":"OP1","video_id":42,"basename":"show-OP1.webm","resolution":1080,"source":"BD","creditless":true,"audio_only":false}""");
        _video.SetupGet(v => v.ReleaseInfo).Returns(release.Object);
        _video.SetupGet(v => v.Size).Returns(10);
        _videos.Setup(s => s.GetAllVideos()).Returns(() => [_video.Object]);
    }

    private static LedgerEntry OldEntry(string path) => new()
    {
        Path = path, Size = 10, Sha256 = "x", ShokoVideoID = 7,
        AnidbAnimeID = 100, AnidbEpisodeID = 1001, Kind = ThemeKind.OP, Number = 1, Slug = "OP1", VideoID = 42, Basename = "show-OP1.webm",
    };

    [Fact]
    public void FindsThePluginsFilesByTheirRelease()
    {
        PluginRelease();
        var moved = Location(2, "anime/Show/Show - Opening 1.webm");
        var (library, _) = Library(new LedgerEntry { Path = "/elsewhere/other.webm", Size = 1 });

        var file = Assert.Single(library.FindPluginFiles());

        Assert.Null(file.Problem);
        Assert.Equal(2, file.ShokoFileID);
        Assert.Equal(moved, file.Path);
        Assert.Equal((42, 100, 1001, "OP1", "show-OP1.webm"), (file.VideoID, file.AnidbAnimeID, file.AnidbEpisodeID, file.Slug, file.Basename));
        Assert.True(file.Creditless);
        Assert.Equal("BD", file.Source);
    }

    [Fact]
    public void NeverPicksOneOfSeveralCopiesOnAGuess()
    {
        PluginRelease();
        Location(1, "anime/Show/Show - NCOP1.webm");
        Location(2, "anime/Show/Show - Opening 1.webm");
        var (library, _) = Library(new LedgerEntry { Path = "/elsewhere/other.webm", Size = 1 });

        var file = Assert.Single(library.FindPluginFiles());

        Assert.Null(file.ShokoFileID);
        Assert.Contains("none is clearly the plugin's", file.Problem);
    }

    [Fact]
    public void OfSeveralCopiesTakesTheOneWithTheAnimeThemesName()
    {
        PluginRelease();
        Location(1, "anime/Show/Show - NCOP1.webm");
        var mine = Location(2, "anime/Show/show-OP1.webm");
        var (library, _) = Library(new LedgerEntry { Path = "/elsewhere/other.webm", Size = 1 });

        Assert.Equal(mine, Assert.Single(library.FindPluginFiles()).Path);
    }

    [Fact]
    public void LeavesOutVideosWhoseReleaseIsNotThePlugins()
    {
        Location(1, "anime/Show/Show - 01.mkv");
        var release = new Mock<IReleaseInfo>();
        release.SetupGet(r => r.ID).Returns("anidb://12345");
        _video.SetupGet(v => v.ReleaseInfo).Returns(release.Object);
        _videos.Setup(s => s.GetAllVideos()).Returns(() => [_video.Object]);
        var (library, _) = Library(new LedgerEntry { Path = "/elsewhere/other.webm", Size = 1 });

        Assert.Empty(library.FindPluginFiles());
    }

    /// <summary>A release as Shoko keeps an older one: no metadata, only the comment and the original name.</summary>
    private void OlderRelease(string comment, string original, string? creditTitle = null)
    {
        var release = new Mock<IReleaseInfo>();
        release.SetupGet(r => r.ID).Returns("animethemes://42/100-1001");
        release.SetupGet(r => r.Comment).Returns(comment);
        release.SetupGet(r => r.OriginalFilename).Returns(original);
        release.SetupGet(r => r.Source).Returns(Shoko.Abstractions.Video.Enums.ReleaseSource.BluRay);
        _video.SetupGet(v => v.ReleaseInfo).Returns(release.Object);
        _video.SetupGet(v => v.Size).Returns(10);
        var episodes = new List<IShokoEpisode>();
        if (creditTitle is not null)
        {
            var episode = new Mock<IShokoEpisode>();
            episode.SetupGet(e => e.AnidbEpisodeID).Returns(1001);
            var title = new Mock<Shoko.Abstractions.Metadata.ITitle>();
            title.SetupGet(t => t.Value).Returns(creditTitle);
            episode.SetupGet(e => e.DefaultTitle).Returns(title.Object);
            episodes.Add(episode.Object);
        }

        _video.SetupGet(v => v.Episodes).Returns(episodes);
        _videos.Setup(s => s.GetAllVideos()).Returns(() => [_video.Object]);
    }

    [Fact]
    public void AnOlderReleaseGivesItsSlotByItsComment()
    {
        OlderRelease("AnimeThemes ED2 (audio)", "Show-ED2.ogg", "Ending 2");
        Location(2, "anime/Show/Show - C04 - Ending 2 [ED2] [0123ABCD].webm");
        var (library, _) = Library(new LedgerEntry { Path = "/elsewhere/other.webm", Size = 1 });

        var file = Assert.Single(library.FindPluginFiles());

        Assert.Null(file.Problem);
        Assert.Equal("ED2", file.Slug);
        Assert.True(file.AudioOnly);
        Assert.Equal("BD", file.Source);
    }

    [Fact]
    public void AnOlderReleaseWhoseSourcesDisagreeIsLeftOut()
    {
        OlderRelease("AnimeThemes OP6", "Show-OP6.webm", "Opening 4a");
        Location(2, "anime/Show/Show - C05 - Opening 4a [OP6] [0123ABCD].webm");
        var (library, _) = Library(new LedgerEntry { Path = "/elsewhere/other.webm", Size = 1 });

        var file = Assert.Single(library.FindPluginFiles());

        Assert.Contains("not certain", file.Problem);
        Assert.Equal(string.Empty, file.Slug);
    }

    [Fact]
    public void SyncFillsTheFileIDOfAnOldEntryTheRenamerMoved()
    {
        PluginRelease();
        var written = Path.Combine(_root, "drop/AnimeThemes/show-OP1.webm");
        var moved = Location(2, "anime/Show/Show - Opening 1.webm");
        var (library, ledger) = Library(OldEntry(written));

        library.GetSeries();

        var entry = Assert.Single(ledger.Entries);
        Assert.Equal(2, entry.ShokoFileID);
        Assert.Equal(moved, entry.CurrentPath);
    }

    [Fact]
    public void SyncLeavesAnOldEntryUnknownWhenTheCopyIsNotClear()
    {
        PluginRelease();
        Location(1, "anime/Show/Show - NCOP1.webm");
        Location(2, "anime/Show/Show - Opening 1.webm");
        var (library, ledger) = Library(OldEntry(Path.Combine(_root, "drop/AnimeThemes/show-OP1.webm")));

        library.GetSeries();

        var entry = Assert.Single(ledger.Entries);
        Assert.Null(entry.ShokoFileID);
        Assert.Null(entry.CurrentPath);
        Assert.False(entry.CanBeChecked(File.Exists));
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
