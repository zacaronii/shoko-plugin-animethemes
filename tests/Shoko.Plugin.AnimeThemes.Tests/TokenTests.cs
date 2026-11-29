// SPDX-License-Identifier: GPL-3.0-only
namespace Shoko.Plugin.AnimeThemes.Tests;

public class TokenTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void ATokenWorksOnceForItsUserAndFormat()
    {
        var tokens = new DownloadTokens(new Clock());
        var token = tokens.Issue(7, "tsv");

        var grant = tokens.Redeem(token);

        Assert.NotNull(grant);
        Assert.Equal(7, grant.UserID);
        Assert.Equal("tsv", grant.What);
        Assert.Null(tokens.Redeem(token));
    }

    [Fact]
    public void ATokenExpiresAfterAMinute()
    {
        var clock = new Clock();
        var tokens = new DownloadTokens(clock);
        var early = tokens.Issue(1, "txt");
        var late = tokens.Issue(1, "txt");

        clock.Now += TimeSpan.FromSeconds(59);
        Assert.NotNull(tokens.Redeem(early));
        clock.Now += TimeSpan.FromSeconds(1);
        Assert.Null(tokens.Redeem(late));
    }

    [Fact]
    public void UnknownOrMissingTokensAreRefusedAndTokensDiffer()
    {
        var tokens = new DownloadTokens(new Clock());
        var a = tokens.Issue(1, "txt");
        var b = tokens.Issue(1, "txt");

        Assert.NotEqual(a, b);
        Assert.True(a.Length >= 40);
        Assert.DoesNotContain('+', a + b);
        Assert.Null(tokens.Redeem(null));
        Assert.Null(tokens.Redeem(""));
        Assert.Null(tokens.Redeem(a + "x"));
        Assert.NotNull(tokens.Redeem(a));
    }
}
