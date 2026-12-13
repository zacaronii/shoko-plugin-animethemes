// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;

namespace Shoko.Plugin.AnimeThemes.Tests;

/// <summary>
/// A stand-in for api.animethemes.moe and its file hosts: answers the
/// <c>/anime</c> resource filter from a list of anime, serves file bytes, and
/// records every request. Never touches the network.
/// </summary>
internal sealed class FakeAnimeThemes : HttpMessageHandler
{
    public const string Api = "https://api.test";

    public List<JsonObject> Anime { get; } = [];

    public Dictionary<string, byte[]> Files { get; } = [];

    public List<Uri> Requests { get; } = [];

    public List<JsonObject> Queries { get; } = [];

    public Queue<Func<HttpResponseMessage>> Interjections { get; } = new();

    /// <summary>Answers for a file's address, ahead of its bytes.</summary>
    public Dictionary<string, Func<HttpResponseMessage>> Broken { get; } = [];

    /// <summary>Bytes the client read of each served file.</summary>
    public Dictionary<string, long> BytesRead { get; } = [];

    /// <summary>The client's cap for downloads of unknown size.</summary>
    public long UnknownSizeCap { get; set; } = AnimeThemesClient.MaxUnknownSize;

    public IEnumerable<Uri> Downloads => Requests.Where(r => !r.AbsoluteUri.StartsWith(Api, StringComparison.Ordinal));

    /// <summary>Adds an anime with one resource and its themes.</summary>
    public JsonObject AddAnime(int id, string slug, string site, int externalID, params JsonObject[] themes)
    {
        var anime = new JsonObject
        {
            ["id"] = id,
            ["slug"] = slug,
            ["title"] = new JsonObject { ["romaji"] = slug },
            ["resources"] = new JsonObject { ["nodes"] = new JsonArray(new JsonObject { ["site"] = site, ["externalId"] = externalID }) },
            ["animethemes"] = new JsonArray(themes),
        };
        Anime.Add(anime);
        return anime;
    }

    public static JsonObject Theme(int id, string type, int? sequence, params JsonObject[] entries) => new()
    {
        ["id"] = id,
        ["type"] = type,
        ["sequence"] = sequence,
        ["slug"] = type + (sequence?.ToString() ?? string.Empty),
        ["song"] = new JsonObject { ["title"] = new JsonObject { ["romaji"] = $"Song {id}" } },
        ["animethemeentries"] = new JsonArray(entries),
    };

    public static JsonObject Entry(int id, int? version, string? episodes, params JsonObject[] videos) => new()
    {
        ["id"] = id,
        ["version"] = version,
        ["episodes"] = episodes,
        ["nsfw"] = false,
        ["spoiler"] = false,
        ["videos"] = new JsonObject { ["nodes"] = new JsonArray(videos) },
    };

    /// <summary>A video whose bytes the fake serves.</summary>
    public JsonObject Video(int id, string basename, int resolution = 1080, bool nc = true, string source = "BD", bool lyrics = false, bool subbed = false, string overlap = "None", int size = 64)
    {
        var bytes = Encoding.ASCII.GetBytes(new string((char)('a' + (id % 26)), size));
        var link = "https://v.animethemes.moe/" + basename;
        Files[link] = bytes;
        var audioLink = "https://a.animethemes.moe/" + Path.ChangeExtension(basename, ".ogg");
        Files[audioLink] = Encoding.ASCII.GetBytes(new string('o', 16));
        return new JsonObject
        {
            ["id"] = id,
            ["basename"] = basename,
            ["filename"] = Path.GetFileNameWithoutExtension(basename),
            ["path"] = "x/" + basename,
            ["size"] = bytes.Length,
            ["resolution"] = resolution,
            ["nc"] = nc,
            ["subbed"] = subbed,
            ["lyrics"] = lyrics,
            ["uncen"] = false,
            ["source"] = source,
            ["overlap"] = overlap,
            ["tags"] = "",
            ["link"] = link,
            ["audio"] = new JsonObject { ["id"] = id + 10000, ["basename"] = Path.ChangeExtension(basename, ".ogg"), ["size"] = 16, ["link"] = audioLink },
        };
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        Requests.Add(uri);
        if (Interjections.TryDequeue(out var interjection))
            return Task.FromResult(interjection());

        if (uri.AbsoluteUri.StartsWith(Api, StringComparison.Ordinal) && request.Method == HttpMethod.Post)
        {
            var body = JsonNode.Parse(request.Content!.ReadAsStringAsync(cancellationToken).Result)!.AsObject();
            Queries.Add(body);
            var site = System.Text.RegularExpressions.Regex.Match(body["query"]!.GetValue<string>(), @"site: (\w+)").Groups[1].Value;
            var ids = body["variables"]!["ids"]!.AsArray().Select(n => n!.GetValue<int>()).ToHashSet();
            var hits = new JsonArray();
            foreach (var a in Anime)
            {
                var match = a["resources"]!["nodes"]!.AsArray().Any(r => string.Equals(r!["site"]!.GetValue<string>(), site, StringComparison.OrdinalIgnoreCase) && ids.Contains(r["externalId"]!.GetValue<int>()));
                if (match)
                    hits.Add(a.DeepClone());
            }

            var answer = new JsonObject { ["data"] = new JsonObject { ["findAnimeByExternalSite"] = hits } };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json") });
        }

        if (Broken.TryGetValue(uri.AbsoluteUri, out var broken))
            return Task.FromResult(broken());

        if (Files.TryGetValue(uri.AbsoluteUri, out var bytes))
        {
            // A stream without a length, as a chunked response; counts what the client reads.
            var key = uri.AbsoluteUri;
            BytesRead[key] = 0;
            var counting = new CountingStream(new MemoryStream(bytes), n => BytesRead[key] += n);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(counting) });
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    public AnimeThemesClient Client(RequestGate? gate = null)
        => new(() => new HttpClient(this, disposeHandler: false), () => new HttpClient(this, disposeHandler: false), () => Api, gate ?? FreeGate()) { UnknownSizeCap = UnknownSizeCap, StallLimit = TimeSpan.FromMilliseconds(50) };

    public static RequestGate FreeGate() => new(() => 90, TimeProvider.System, (_, _) => Task.CompletedTask);
}

/// <summary>A read-only stream that reports each read and hides its length.</summary>
internal sealed class CountingStream(Stream inner, Action<int> onRead) : Stream
{
    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        var n = inner.Read(buffer, offset, Math.Min(count, 16));
        onRead(n);
        return n;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            inner.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>A body whose connection dies after the first bytes: the next read never ends, unless cancelled.</summary>
internal sealed class StalledBody(byte[] first) : Stream
{
    private bool _sent;

    public static HttpResponseMessage Response(byte[] first) => new(HttpStatusCode.OK) { Content = new StreamContent(new StalledBody(first)) };

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (_sent)
            await Task.Delay(Timeout.Infinite, cancellationToken);
        _sent = true;
        first.CopyTo(buffer);
        return first.Length;
    }

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>An in-memory Shoko over a temporary folder.</summary>
internal sealed class FakeLibrary : ILibrary, IDisposable
{
    public FakeLibrary()
    {
        Root = Path.Combine(Path.GetTempPath(), "animethemes-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        Drop = Path.Combine(Root, "incoming");
        Directory.CreateDirectory(Drop);
        Folders.Add(new DropFolder(3, "Incoming", Drop, true));
    }

    public string Root { get; }

    public string Drop { get; }

    public List<SeriesSnapshot> Series { get; } = [];

    public List<DropFolder> Folders { get; } = [];

    public HashSet<string> Extensions { get; } = new(StringComparer.OrdinalIgnoreCase) { ".mkv", ".webm" };

    public List<string> Notified { get; } = [];

    public List<string> Removed { get; } = [];

    public IReadOnlyList<SeriesSnapshot> GetSeries() => Series;

    public IReadOnlyList<DropFolder> GetDropFolders() => Folders;

    public bool IsAllowedExtension(string fileName) => Extensions.Contains(Path.GetExtension(fileName));

    public Task NotifyNewFile(string absolutePath)
    {
        Notified.Add(absolutePath);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Shoko's file locations by location ID: a video can have several (the
    /// plugin's copy and the user's byte-identical copy elsewhere).
    /// </summary>
    public Dictionary<int, (int VideoID, string Path)> Locations { get; } = [];

    /// <summary>Records a Shoko location of a video at a path.</summary>
    public void AddLocation(int fileID, int videoID, string path) => Locations[fileID] = (videoID, path);

    public LocatedFile? Locate(LedgerEntry entry)
        => FileLocator.Locate(
            entry,
            id => Locations.TryGetValue(id, out var l) && (entry.ShokoVideoID is null || entry.ShokoVideoID == l.VideoID) ? new LocatedFile(l.Path, id) : null,
            path => Locations.Where(l => l.Value.Path == path).Select(l => new LocatedFile(l.Value.Path, l.Key)).FirstOrDefault(),
            File.Exists);

    public bool MayStillExist(LedgerEntry entry)
        => FileLocator.IsAway(
            entry.ShokoFileID is { } id && Locations.TryGetValue(id, out var l) ? l.Path : entry.CurrentPath ?? entry.Path,
            [Drop, Path.Combine(Root, "anime")]);

    public Task Remove(LocatedFile file)
    {
        if (file.ShokoFileID is { } id)
            Locations.Remove(id);
        Removed.Add(file.Path);
        File.Delete(file.Path);
        return Task.CompletedTask;
    }

    /// <summary>The plugin's files as Shoko knows them, for a ledger rebuild.</summary>
    public List<PluginFile> PluginFiles { get; } = [];

    public IReadOnlyList<PluginFile> FindPluginFiles() => PluginFiles;

        /// <summary>A series with credits "Opening", "Ending" (or the given titles) and episodes 1..episodes owned.</summary>
    public SeriesSnapshot AddSeries(int anidb, string title, int episodes = 12, IEnumerable<string>? files = null, params CreditEpisode[] credits)
    {
        var dir = Path.Combine(Root, "anime", title);
        Directory.CreateDirectory(dir);
        var paths = new List<string>();
        for (var i = 1; i <= episodes; i++)
        {
            var p = Path.Combine(dir, $"{title} - {i:00} [BD 1080p] [ED4EB99A].mkv");
            File.WriteAllText(p, "episode");
            paths.Add(p);
        }

        foreach (var f in files ?? [])
        {
            var p = Path.Combine(dir, f);
            File.WriteAllText(p, "extra");
            paths.Add(p);
        }

        if (credits.Length is 0)
            credits = [new(anidb * 10 + 1, "Opening", []), new(anidb * 10 + 2, "Ending", [])];
        var s = new SeriesSnapshot(anidb, anidb, title, credits, Enumerable.Range(1, episodes).ToHashSet(), paths, []);
        Series.Add(s);
        return s;
    }

    /// <summary>Links a file to a series' credits episode, as Shoko would after identifying it.</summary>
    public void Link(int anidb, int anidbEpisodeID, string path)
    {
        var i = Series.FindIndex(s => s.AnidbAnimeID == anidb);
        var s = Series[i];
        var credits = s.Credits.Select(c => c.AnidbEpisodeID == anidbEpisodeID ? c with { FilePaths = [.. c.FilePaths, path] } : c).ToList();
        Series[i] = s with { Credits = credits, FilePaths = [.. s.FilePaths, path] };
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

internal sealed class FakeMappings : IMappingSource
{
    public Dictionary<int, (IReadOnlyList<int> Anilist, IReadOnlyList<int> Mal)> Map { get; } = [];

    public Task<(IReadOnlyList<int> Anilist, IReadOnlyList<int> Mal)> GetAsync(int anidbAnimeID, CancellationToken cancellationToken)
        => Task.FromResult(Map.TryGetValue(anidbAnimeID, out var m) ? m : ((IReadOnlyList<int>)[], (IReadOnlyList<int>)[]));
}

/// <summary>A clock the test moves; waits through the harness move it too.</summary>
internal sealed class ManualClock : TimeProvider
{
    public DateTimeOffset Now { get; set; } = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Builds a service over the fakes.</summary>
internal sealed class Harness : IDisposable
{
    public FakeAnimeThemes Api { get; } = new();

    public FakeLibrary Library { get; } = new();

    public FakeMappings Mappings { get; } = new();

    public ThemeLedger Ledger { get; } = new(null);

    public AnimeThemesConfiguration Config { get; } = new() { ApiUrl = FakeAnimeThemes.Api };

    public ManualClock Clock { get; } = new();

    /// <summary>Every wait the service asked for; each moves the clock on.</summary>
    public List<TimeSpan> Delays { get; } = [];

    public ThemesService Service { get; private set; }

    /// <summary>The last-scan file, when the harness keeps one.</summary>
    public string? StoreFile { get; }

    public Harness(bool keepScans = false)
    {
        StoreFile = keepScans ? Path.Combine(Library.Root, "data", "last-scan.json") : null;
        Service = NewService();
    }

    /// <summary>A service over the same fakes and store, as after a Shoko restart.</summary>
    public ThemesService NewService(Func<TimeSpan, CancellationToken, Task>? delay = null)
        => Service = new ThemesService(Library, Api.Client(), Mappings, Ledger, () => Config, Clock, NullLogger.Instance, delay ?? Wait, StoreFile is null ? null : new ScanStore(StoreFile));

    public Task Wait(TimeSpan span, CancellationToken cancellationToken)
    {
        Delays.Add(span);
        Clock.Now += span;
        return Task.CompletedTask;
    }

    public IEnumerable<TimeSpan> BatchWaits => Delays.Where(d => d >= TimeSpan.FromMinutes(1));

    public void Fetching()
    {
        Config.Enabled = true;
        Config.DryRun = false;
    }

    public async Task<RunStatus> Scan()
    {
        Assert.True(Service.StartScan());
        await Service.Running;
        return Service.Status;
    }

    public async Task<RunStatus> Undo()
    {
        Assert.True(Service.StartUndo());
        await Service.Running;
        return Service.Status;
    }

    public IEnumerable<string> DropFiles => Directory.Exists(Library.Drop) ? Directory.EnumerateFiles(Library.Drop, "*", SearchOption.AllDirectories) : [];

    public void Dispose() => Library.Dispose();
}
