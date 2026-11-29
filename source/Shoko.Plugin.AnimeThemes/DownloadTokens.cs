// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>
/// Short-lived, single-use tokens for the page's download links, so a link
/// never carries the API key. A token is bound to the user who asked for it
/// and to what it downloads, lasts <see cref="Lifetime"/> and is gone once
/// redeemed. Held in memory only; never logged.
/// </summary>
public sealed class DownloadTokens(TimeProvider time)
{
    /// <summary>How long a token stays valid.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private const int MaxOutstanding = 256;

    private readonly ConcurrentDictionary<string, Grant> _grants = new(StringComparer.Ordinal);

    /// <summary>What a token was issued for.</summary>
    /// <param name="UserID">The Shoko user who asked.</param>
    /// <param name="What">What it downloads (e.g. "txt" or "tsv").</param>
    /// <param name="Expires">When it stops being valid.</param>
    public sealed record Grant(int UserID, string What, DateTimeOffset Expires);

    /// <summary>Issues a token for <paramref name="userID"/> to download <paramref name="what"/>.</summary>
    public string Issue(int userID, string what)
    {
        Prune();
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        _grants[token] = new Grant(userID, what, time.GetUtcNow() + Lifetime);
        return token;
    }

    /// <summary>Redeems a token: its grant when valid, null when unknown, used or expired. A token works once.</summary>
    public Grant? Redeem(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128 || !_grants.TryRemove(token, out var grant))
            return null;
        return grant.Expires > time.GetUtcNow() ? grant : null;
    }

    private void Prune()
    {
        var now = time.GetUtcNow();
        foreach (var (key, grant) in _grants)
        {
            if (grant.Expires <= now)
                _grants.TryRemove(key, out _);
        }

        // A runaway page cannot grow this without bound: at the cap every outstanding token is dropped.
        if (_grants.Count >= MaxOutstanding)
            _grants.Clear();
    }
}
