// SPDX-License-Identifier: GPL-3.0-only
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;

namespace Shoko.Plugin.AnimeThemes.Tests;

public sealed class MappingStoreTests : IDisposable
{
    private const string Sample = """{"anidb:10:R":{"anilist:100":{"1-12":"1-12"},"mal:200":{"1-12":"1-12"}}}""";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("animethemes-mappings");

    private readonly ManualClock _clock = new();

    private int _downloads;

    private string CacheFile => Path.Combine(_folder.FullName, "mappings.json");

    /// <summary>A store over a cached file of that content and age.</summary>
    private MappingStore Store(string cached, TimeSpan age, Func<HttpResponseMessage> answer)
    {
        File.WriteAllText(CacheFile, cached);
        File.SetLastWriteTimeUtc(CacheFile, (_clock.Now - age).UtcDateTime);
        return new MappingStore(() => new HttpClient(new Answers(() =>
        {
            _downloads++;
            return answer();
        })), () => new AnimeThemesConfiguration(), CacheFile, _clock, NullLogger.Instance) { StallLimit = TimeSpan.FromMilliseconds(50) };
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    [Fact]
    public async Task AnOldFileIsDownloadedAgain()
    {
        var store = Store("""{"anidb:11:R":{"anilist:1":{"1":"1"}}}""", TimeSpan.FromDays(3), () => Ok(Sample));

        var (anilist, mal) = await store.GetAsync(10, TestContext.Current.CancellationToken);

        Assert.Equal([100], anilist);
        Assert.Equal([200], mal);
        Assert.Equal(Sample, File.ReadAllText(CacheFile));
    }

    [Fact(Timeout = 20_000)]
    public async Task AStalledDownloadEndsByItselfAndKeepsTheOldFile()
    {
        var store = Store(Sample, TimeSpan.FromDays(3), () => StalledBody.Response([(byte)'{']));

        Assert.Equal([100], (await store.GetAsync(10, TestContext.Current.CancellationToken)).Anilist);
        Assert.Equal(["mappings.json"], _folder.GetFiles().Select(f => f.Name));
    }

    [Fact]
    public async Task ADamagedRecentFileIsDownloadedAgain()
    {
        var up = false;
        var store = Store(Sample[..20], TimeSpan.FromHours(1), () => up ? Ok(Sample) : new HttpResponseMessage(HttpStatusCode.BadGateway));

        // The site is down: nothing known, and it is not asked again for every series.
        Assert.Empty((await store.GetAsync(10, TestContext.Current.CancellationToken)).Anilist);
        Assert.Empty((await store.GetAsync(10, TestContext.Current.CancellationToken)).Anilist);
        Assert.Equal(1, _downloads);

        up = true;
        _clock.Now += TimeSpan.FromMinutes(31);
        Assert.Equal([100], (await store.GetAsync(10, TestContext.Current.CancellationToken)).Anilist);
    }

    [Fact]
    public async Task AnAnswerWithoutMappingsDoesNotReplaceTheOldFile()
    {
        var store = Store(Sample, TimeSpan.FromDays(3), () => Ok("""{"message":"down for maintenance"}"""));

        Assert.Equal([100], (await store.GetAsync(10, TestContext.Current.CancellationToken)).Anilist);
        Assert.Equal(Sample, File.ReadAllText(CacheFile));
    }

    public void Dispose() => _folder.Delete(recursive: true);

    private sealed class Answers(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer());
    }
}
