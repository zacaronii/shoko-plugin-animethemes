// SPDX-License-Identifier: GPL-3.0-only
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shoko.Abstractions.Metadata.Services;
using Shoko.Abstractions.Metadata.Shoko;
using Shoko.Abstractions.Video;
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
