// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>The AniList and MyAnimeList IDs of AniDB anime.</summary>
public interface IMappingSource
{
    /// <summary>The AniList and MyAnimeList IDs of an AniDB anime's regular episodes; empty lists when unmapped.</summary>
    Task<(IReadOnlyList<int> Anilist, IReadOnlyList<int> Mal)> GetAsync(int anidbAnimeID, CancellationToken cancellationToken);
}

/// <summary>
/// The AniDB to AniList/MyAnimeList part of an anibridge-mappings v3 file:
/// <c>"anidb:{id}:R"</c> keys and their <c>"anilist:{id}"</c> /
/// <c>"mal:{id}"</c> targets. Only which IDs, not the episode ranges.
/// </summary>
public sealed class AnimeMappings
{
    private readonly Dictionary<int, (List<int> Anilist, List<int> Mal)> _byAnidb;

    /// <summary>Mappings with no entries.</summary>
    public static AnimeMappings Empty { get; } = new([]);

    private AnimeMappings(Dictionary<int, (List<int>, List<int>)> byAnidb) => _byAnidb = byAnidb;

    /// <summary>How many AniDB anime have a target.</summary>
    public int Count => _byAnidb.Count;

    /// <summary>The targets of an AniDB anime.</summary>
    public (IReadOnlyList<int> Anilist, IReadOnlyList<int> Mal) Get(int anidbAnimeID)
        => _byAnidb.TryGetValue(anidbAnimeID, out var t) ? (t.Anilist, t.Mal) : ([], []);

    /// <summary>Reads a mapping file.</summary>
    /// <exception cref="JsonException">The file is not a JSON object.</exception>
    public static AnimeMappings Parse(Stream json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        return Parse(doc.RootElement);
    }

    /// <summary>Reads a mapping file held in a string.</summary>
    public static AnimeMappings Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
        return Parse(doc.RootElement);
    }

    private static AnimeMappings Parse(JsonElement root)
    {
        if (root.ValueKind is not JsonValueKind.Object)
            throw new JsonException("A mapping file is a JSON object.");
        var result = new Dictionary<int, (List<int>, List<int>)>();
        foreach (var entry in root.EnumerateObject())
        {
            var key = entry.Name.Split(':');
            if (key.Length is not 3 || key[0] is not "anidb" || key[2] is not "R" || !TryID(key[1], out var anidb) || entry.Value.ValueKind is not JsonValueKind.Object)
                continue;
            var anilist = new List<int>();
            var mal = new List<int>();
            foreach (var target in entry.Value.EnumerateObject())
            {
                var t = target.Name.Split(':');
                if (t.Length is not 2 || !TryID(t[1], out var id))
                    continue;
                if (t[0] is "anilist" && !anilist.Contains(id))
                    anilist.Add(id);
                else if (t[0] is "mal" && !mal.Contains(id))
                    mal.Add(id);
            }

            if (anilist.Count + mal.Count > 0)
                result[anidb] = (anilist, mal);
        }

        return new(result);
    }

    private static bool TryID(string text, out int id)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;
}

/// <summary>
/// Keeps the mapping file in the plugin's cache folder, downloads it again
/// once it is older than the configured age (daily by default), and keeps the
/// old copy when a download fails. Never throws for a lookup.
/// </summary>
public sealed class MappingStore : IMappingSource
{
    /// <summary>The name of the download <see cref="HttpClient"/>.</summary>
    public const string HttpClientName = "animethemes-mappings";

    /// <summary>
    /// The largest mapping file accepted: 64 MB (the file is a few MB). A
    /// larger download is stopped and the cached copy kept.
    /// </summary>
    public const long MaxDownloadBytes = 64L * 1024 * 1024;

    private static readonly TimeSpan FailedDownloadBackoff = TimeSpan.FromMinutes(30);

    private readonly Func<HttpClient> _http;

    private readonly Func<AnimeThemesConfiguration> _config;

    private readonly string _cacheFile;

    private readonly TimeProvider _time;

    private readonly ILogger _logger;

    /// <summary>How long the download may send nothing before it is given up; tests lower it.</summary>
    internal TimeSpan StallLimit { get; init; } = StallGuard.Limit;

    private readonly SemaphoreSlim _lock = new(1, 1);

    private AnimeMappings? _mappings;

    private DateTimeOffset _nextCheck = DateTimeOffset.MinValue;

    /// <summary>Creates the store.</summary>
    public MappingStore(Func<HttpClient> http, Func<AnimeThemesConfiguration> config, string cacheFile, TimeProvider time, ILogger logger)
    {
        _http = http;
        _config = config;
        _cacheFile = cacheFile;
        _time = time;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<(IReadOnlyList<int> Anilist, IReadOnlyList<int> Mal)> GetAsync(int anidbAnimeID, CancellationToken cancellationToken)
    {
        try
        {
            return (await EnsureLoaded(cancellationToken).ConfigureAwait(false)).Get(anidbAnimeID);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "AnimeThemes: unable to read the mappings.");
            return ([], []);
        }
    }

    private async Task<AnimeMappings> EnsureLoaded(CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow();
        if (_mappings is { } current && now < _nextCheck)
            return current;

        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            now = _time.GetUtcNow();
            if (_mappings is { } loaded && now < _nextCheck)
                return loaded;

            var config = _config();
            var maxAge = TimeSpan.FromHours(Math.Max(1, config.MappingsRefreshHours));
            var file = new FileInfo(_cacheFile);
            if (file.Exists && now - new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero) < maxAge && (Known() ?? TryReadFile()) is { } cached)
            {
                _mappings = cached;
                _nextCheck = new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero) + maxAge;
                return _mappings;
            }

            if (await Download(config.MappingsUrl, cancellationToken).ConfigureAwait(false))
            {
                _mappings = ReadFile();
                _nextCheck = now + maxAge;
                _logger.LogInformation("AnimeThemes: downloaded the mappings ({Count} AniDB anime mapped).", _mappings.Count);
                return _mappings;
            }

            _mappings = Known() ?? (file.Exists ? TryReadFile() : null) ?? AnimeMappings.Empty;
            _nextCheck = now + FailedDownloadBackoff;
            return _mappings;
        }
        finally
        {
            _lock.Release();
        }
    }

    private AnimeMappings? Known() => _mappings is { Count: > 0 } ? _mappings : null;

    // The cached copy, or null when it is damaged: it is downloaded again then, however recent it is.
    private AnimeMappings? TryReadFile()
    {
        try
        {
            return ReadFile() is { Count: > 0 } mappings ? mappings : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _logger.LogWarning("AnimeThemes: the cached mappings are unreadable: {Message}", ex.Message);
            return null;
        }
    }

    private AnimeMappings ReadFile()
    {
        using var stream = File.OpenRead(_cacheFile);
        return AnimeMappings.Parse(stream);
    }

    private async Task<bool> Download(string url, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            _logger.LogWarning("AnimeThemes: the mappings URL {Url} is not an http(s) address.", url);
            return false;
        }

        var temp = _cacheFile + ".download";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_cacheFile)!);
            var client = _http();
            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.LogWarning("AnimeThemes: downloading the mappings failed: HTTP {Status}.", (int)response.StatusCode);
                return false;
            }

            await using (var target = File.Create(temp))
            {
                await using var source = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                var chunk = new byte[81920];
                int read;
                while ((read = await StallGuard.ReadAsync(source, chunk, StallLimit, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    if (target.Length + read > MaxDownloadBytes)
                    {
                        _logger.LogWarning("AnimeThemes: the mappings are more than the {Max} bytes allowed; the cached copy is kept.", MaxDownloadBytes);
                        return false;
                    }

                    await target.WriteAsync(chunk.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                }
            }

            await using (var check = File.OpenRead(temp))
            {
                if (AnimeMappings.Parse(check).Count is 0)
                    throw new JsonException("It holds no mappings.");
            }

            File.Move(temp, _cacheFile, overwrite: true);
            return true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "AnimeThemes: downloading the mappings failed.");
            return false;
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                    File.Delete(temp);
            }
            catch (IOException)
            {
            }
        }
    }
}
