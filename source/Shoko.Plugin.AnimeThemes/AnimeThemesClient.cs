// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>AnimeThemes could not be used just now (down, refusing, or answering nonsense).</summary>
public sealed class AnimeThemesUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What the plugin asks of AnimeThemes.</summary>
public interface IAnimeThemesSource
{
    /// <summary>
    /// The anime listing any of the IDs on a site ("aniDB", "AniList",
    /// "MyAnimeList"), keyed by each of those IDs.
    /// </summary>
    Task<IReadOnlyDictionary<int, IReadOnlyList<AtAnime>>> FindAsync(string site, IReadOnlyCollection<int> ids, CancellationToken cancellationToken);

    /// <summary>
    /// Downloads a file into a stream; returns its size and SHA-256. Only
    /// https addresses on AnimeThemes' own hosts are fetched, and the
    /// download stops (with an <see cref="AnimeThemesUnavailableException"/>)
    /// as soon as it would go past <paramref name="expectedSize"/>, or past
    /// <see cref="AnimeThemesClient.MaxUnknownSize"/> when the size is not known.
    /// </summary>
    Task<(long Size, string Sha256)> DownloadAsync(string url, long expectedSize, Stream target, CancellationToken cancellationToken);
}

/// <summary>
/// The AnimeThemes GraphQL client (graphql.animethemes.moe; its JSON:API is being retired). Every request waits for the request gate;
/// a 429 pauses the gate for its Retry-After and is tried again.
/// </summary>
public sealed class AnimeThemesClient : IAnimeThemesSource
{
    /// <summary>The name of the API <see cref="HttpClient"/>.</summary>
    public const string HttpClientName = "animethemes-api";

    /// <summary>The name of the download <see cref="HttpClient"/>.</summary>
    public const string DownloadClientName = "animethemes-download";

    /// <summary>AniDB, as AnimeThemes' GraphQL ResourceSite enum spells it.</summary>
    public const string SiteAnidb = "ANIDB";

    /// <summary>AniList on AnimeThemes.</summary>
    public const string SiteAnilist = "ANILIST";

    /// <summary>MyAnimeList on AnimeThemes.</summary>
    public const string SiteMal = "MAL";

    /// <summary>
    /// The most a download may be when AnimeThemes gave no size: 300 MB, well
    /// above any theme video (a 1080p WebM is rarely past 100 MB).
    /// </summary>
    public const long MaxUnknownSize = 300L * 1024 * 1024;

    /// <summary>The host AnimeThemes serves files from, and its subdomains (v., a.).</summary>
    public const string FileHost = "animethemes.moe";

    /// <summary>The longest a 429 holds requests back, whatever its Retry-After says.</summary>
    internal static readonly TimeSpan MaxRetryAfter = TimeSpan.FromMinutes(10);

    private const int BatchSize = 25;

    private readonly Func<HttpClient> _api;

    private readonly Func<HttpClient> _download;

    private readonly Func<string> _baseUrl;

    private readonly RequestGate _gate;

    /// <summary>Creates the client.</summary>
    public AnimeThemesClient(Func<HttpClient> api, Func<HttpClient> download, Func<string> baseUrl, RequestGate gate)
    {
        _api = api;
        _download = download;
        _baseUrl = baseUrl;
        _gate = gate;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<int, IReadOnlyList<AtAnime>>> FindAsync(string site, IReadOnlyCollection<int> ids, CancellationToken cancellationToken)
    {
        var wanted = ids.Where(id => id > 0).Distinct().ToList();
        var found = new Dictionary<int, List<AtAnime>>();
        foreach (var batch in wanted.Chunk(BatchSize))
        {
            var body = JsonSerializer.Serialize(new { query = string.Format(CultureInfo.InvariantCulture, FindQuery, site), variables = new { ids = batch } });
            var answer = await PostString(body, cancellationToken).ConfigureAwait(false);
            IReadOnlyList<AtAnime> anime;
            try
            {
                anime = AtJson.ParseFindAnime(answer);
            }
            catch (JsonException ex)
            {
                throw new AnimeThemesUnavailableException("AnimeThemes answered with something that is not JSON.", ex);
            }

            foreach (var a in anime)
            {
                foreach (var id in a.IDsOn(site).Where(batch.Contains))
                {
                    if (!found.TryGetValue(id, out var list))
                        found[id] = list = [];
                    if (list.All(x => x.ID != a.ID))
                        list.Add(a);
                }
            }
        }

        return found.ToDictionary(kv => kv.Key, kv => (IReadOnlyList<AtAnime>)kv.Value);
    }

    /// <summary>
    /// The lookup, by AnimeThemes' GraphQL <c>findAnimeByExternalSite</c>;
    /// <c>{0}</c> is the site enum (ANIDB, ANILIST, MAL).
    /// </summary>
    internal const string FindQuery = "query($ids: [Int!]) {{ findAnimeByExternalSite(site: {0}, id: $ids) {{ "
        + "id slug title {{ romaji }} resources {{ nodes {{ externalId site }} }} "
        + "animethemes {{ id type sequence slug song {{ title {{ romaji }} }} "
        + "animethemeentries {{ id version episodes nsfw spoiler "
        + "videos {{ nodes {{ id basename filename resolution nc subbed lyrics uncen source overlap size link audio {{ id basename size link }} }} }} }} }} }} }}";

    /// <summary>The cap when no size is known; tests lower it.</summary>
    internal long UnknownSizeCap { get; init; } = MaxUnknownSize;

    /// <summary>How long a download may send nothing before it is given up; tests lower it.</summary>
    internal TimeSpan StallLimit { get; init; } = StallGuard.Limit;

    /// <summary>Whether an address is https on AnimeThemes' own hosts (animethemes.moe and its subdomains).</summary>
    public static bool IsAnimeThemesFile(Uri uri)
        => uri.IsAbsoluteUri
            && uri.Scheme == Uri.UriSchemeHttps
            && uri.IsDefaultPort
            && string.IsNullOrEmpty(uri.UserInfo)
            && (string.Equals(uri.IdnHost, FileHost, StringComparison.OrdinalIgnoreCase)
                || uri.IdnHost.EndsWith("." + FileHost, StringComparison.OrdinalIgnoreCase));

    /// <inheritdoc/>
    public async Task<(long Size, string Sha256)> DownloadAsync(string url, long expectedSize, Stream target, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsAnimeThemesFile(uri))
            throw new AnimeThemesUnavailableException($"Not an AnimeThemes download address (https on {FileHost}): {url}");
        var limit = expectedSize > 0 ? expectedSize : UnknownSizeCap;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        using var client = _download();
        using var response = await Reach(() => client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.TooManyRequests)
        {
            _gate.PauseFor(RetryAfter(response));
            throw new AnimeThemesUnavailableException("AnimeThemes asked to slow down (HTTP 429).");
        }

        if (!response.IsSuccessStatusCode)
            throw new AnimeThemesUnavailableException($"Downloading {uri.AbsolutePath} failed: HTTP {(int)response.StatusCode}.");

        if (response.Content.Headers.ContentLength is { } announced && announced > limit)
            throw new AnimeThemesUnavailableException($"Downloading {uri.AbsolutePath} stopped: the server announced {announced} bytes, more than the {limit} expected.");

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[1 << 16];
        long size = 0;
        int read;
        while ((read = await Read().ConfigureAwait(false)) > 0)
        {
            if (size + read > limit)
                throw new AnimeThemesUnavailableException($"Downloading {uri.AbsolutePath} stopped: more than the {limit} bytes expected.");
            sha.AppendData(buffer, 0, read);
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
            size += read;
        }

        return (size, Convert.ToHexStringLower(sha.GetHashAndReset()));

        // Only the reading: an error of the target is not AnimeThemes' fault.
        async Task<int> Read()
        {
            try
            {
                return await StallGuard.ReadAsync(source, buffer, StallLimit, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                throw new AnimeThemesUnavailableException($"Downloading {uri.AbsolutePath} broke off: {ex.Message}", ex);
            }
        }
    }

    /// <summary>Sends a request; no connection or no answer in time is AnimeThemes being unavailable.</summary>
    private static async Task<HttpResponseMessage> Reach(Func<Task<HttpResponseMessage>> send, CancellationToken cancellationToken)
    {
        try
        {
            return await send().ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new AnimeThemesUnavailableException("AnimeThemes could not be reached: " + ex.Message, ex);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AnimeThemesUnavailableException("AnimeThemes did not answer in time.", ex);
        }
    }

    private async Task<string> PostString(string body, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Post, _baseUrl().TrimEnd('/') + "/");
            request.Headers.Accept.ParseAdd("application/json");
            request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
            using (var response = await Reach(() => _api().SendAsync(request, cancellationToken), cancellationToken).ConfigureAwait(false))
            {
                if (response.StatusCode is HttpStatusCode.TooManyRequests && attempt < 3)
                {
                    _gate.PauseFor(RetryAfter(response));
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                    throw new AnimeThemesUnavailableException($"AnimeThemes answered HTTP {(int)response.StatusCode}; try again later.");
                return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static TimeSpan RetryAfter(HttpResponseMessage response)
    {
        var wait = TimeSpan.FromSeconds(60);
        if (response.Headers.RetryAfter?.Delta is { } delta)
            wait = delta;
        else if (response.Headers.RetryAfter?.Date is { } date && date > DateTimeOffset.UtcNow)
            wait = date - DateTimeOffset.UtcNow;
        return wait < MaxRetryAfter ? wait : MaxRetryAfter;
    }
}

/// <summary>
/// Spaces requests out to a number per minute, for all callers together.
/// </summary>
public sealed class RequestGate
{
    private readonly Func<int> _requestsPerMinute;

    private readonly TimeProvider _time;

    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private readonly SemaphoreSlim _lock = new(1, 1);

    private DateTimeOffset _next = DateTimeOffset.MinValue;

    /// <summary>Creates the gate.</summary>
    /// <param name="requestsPerMinute">Reads the current limit.</param>
    /// <param name="time">The clock.</param>
    /// <param name="delay">Waits; <see cref="Task.Delay(TimeSpan, CancellationToken)"/> unless a test swaps it.</param>
    public RequestGate(Func<int> requestsPerMinute, TimeProvider time, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _requestsPerMinute = requestsPerMinute;
        _time = time;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Waits for the next free slot.</summary>
    public async Task WaitAsync(CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _time.GetUtcNow();
            if (_next > now)
                await _delay(_next - now, cancellationToken).ConfigureAwait(false);
            var rpm = Math.Clamp(_requestsPerMinute(), 1, 90);
            _next = Max(_next, _time.GetUtcNow()) + TimeSpan.FromSeconds(60.0 / rpm);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Holds every request back for a while.</summary>
    public void PauseFor(TimeSpan wait)
    {
        var until = _time.GetUtcNow() + wait;
        if (until > _next)
            _next = until;
    }

    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
}
