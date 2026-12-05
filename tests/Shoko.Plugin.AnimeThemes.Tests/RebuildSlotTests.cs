// SPDX-License-Identifier: GPL-3.0-only
namespace Shoko.Plugin.AnimeThemes.Tests;

/// <summary>
/// The slot of one of the plugin's files in Shoko, when its release has no
/// slug: Shoko's renamer names credits files after the AniDB title, often
/// with a slot tag ("Show - C02 - Ending 1 [ED1] [CRC].webm") and sometimes
/// without ("Show - C01 - Opening 1a [DVD 480p V_VP9] [NCDVD480] [CRC].webm").
/// </summary>
public class RebuildSlotTests
{
    private static RebuildSlot.Result FromName(string name, string? creditTitle = null)
        => RebuildSlot.Resolve(null, null, null, "/library/Show (2001) [anidb-1]/Credits/" + name, creditTitle);

    [Theory]
    [InlineData("Show - C02 - Ending 1 [ED1] [0A1B2C3D].webm", ThemeKind.ED, 1)]
    [InlineData("Show - C01 - Opening [OP1] [0A1B2C3D].webm", ThemeKind.OP, 1)]
    [InlineData("Show - C14 - Ending 12 [ED12] [0A1B2C3D].webm", ThemeKind.ED, 12)]
    [InlineData("Show - C03 - Opening 1a [OP1] [0A1B2C3D].webm", ThemeKind.OP, 1)]
    [InlineData("Show - C05 - Opening 2b [OP2v2] [0A1B2C3D].webm", ThemeKind.OP, 2)]
    [InlineData("Show - C02 - Opening [BD 720p V_VP9] [OP1] [0A1B2C3D].webm", ThemeKind.OP, 1)]
    public void TheBracketTagAndTheTitleAgree(string name, ThemeKind kind, int number)
    {
        var result = FromName(name);

        Assert.Null(result.Problem);
        Assert.Equal(new CreditSlot(kind, number), result.Slot);
        Assert.Equal($"{kind}{number}", result.Slug);
    }

    [Theory]
    [InlineData("Show - C01 - Opening 1a [DVD 480p V_VP9] [NCDVD480] [1B2C3D4E].webm", ThemeKind.OP, 1)]
    [InlineData("Show - C51 - Ending 1 [DVD 480p V_VP9] [NCDVD480] [0A1B2C3D].webm", ThemeKind.ED, 1)]
    [InlineData("Show - C02 - Ending [NCBD1080] [0A1B2C3D].webm", ThemeKind.ED, 1)]
    [InlineData("Show - C07 - Ending 3 [NCBD1080Lyrics] [0A1B2C3D].webm", ThemeKind.ED, 3)]
    [InlineData("Show - C09 - Opening 10 [NCBD] [0A1B2C3D].webm", ThemeKind.OP, 10)]
    [InlineData("Show - C04 - Opening 1d [NCBD1080] [ED214EDB].webm", ThemeKind.OP, 1)]
    [InlineData("Show - C02 - Ending.webm", ThemeKind.ED, 1)]
    public void WithoutATagTheTitleGivesIt(string name, ThemeKind kind, int number)
        => Assert.Equal(new CreditSlot(kind, number), FromName(name).Slot);

    [Fact]
    public void ACrcThatLooksLikeATagIsNotOne()
    {
        // "[ED214EDB]" is a CRC32, not ED214.
        var result = FromName("Show - C02 - Ending 2 [NCBD1080] [ED214EDB].webm");
        Assert.Equal(new CreditSlot(ThemeKind.ED, 2), result.Slot);
    }

    [Fact]
    public void TheCreditsTitleGivesItWhenTheNameDoesNot()
    {
        var result = RebuildSlot.Resolve(null, null, null, "/library/Show/Show 0003.webm", "Ending 2");
        Assert.Equal(new CreditSlot(ThemeKind.ED, 2), result.Slot);
    }

    [Fact]
    public void TheReleaseCommentAndNameGiveTheSlug()
    {
        var result = RebuildSlot.Resolve(null, "AnimeThemes OP2", "Show-OP2v2-NCBD1080.webm", "/library/Show - C05 - Opening 2b [OP2v2] [0A1B2C3D].webm", "Opening 2b");
        Assert.Equal(new CreditSlot(ThemeKind.OP, 2), result.Slot);
        Assert.Equal("OP2", result.Slug);
    }

    [Theory]
    [InlineData("Show - C05 - Opening 4a [OP6] [0A1B2C3D].webm", null)]
    [InlineData("Show - C02 - Ending 1 [ED1] [0A1B2C3D].webm", "Ending 2")]
    [InlineData("Show - C02 - Opening 1 [ED1] [0A1B2C3D].webm", null)]
    [InlineData("Show - C02 - Ending 1 [ED1] [ED2] [0A1B2C3D].webm", null)]
    public void DisagreementLeavesItOut(string name, string? creditTitle)
    {
        var result = FromName(name, creditTitle);

        Assert.Null(result.Slot);
        Assert.Equal(string.Empty, result.Slug);
        Assert.Contains("not certain", result.Problem);
    }

    [Fact]
    public void ACommentThatDisagreesWithTheNameLeavesItOut()
    {
        var result = RebuildSlot.Resolve(null, "AnimeThemes ED3", null, "/library/Show - C02 - Ending 1 [0A1B2C3D].webm", null);
        Assert.Null(result.Slot);
        Assert.Contains("ED3 by the release comment", result.Problem);
        Assert.Contains("ED1 by the file name", result.Problem);
    }

    [Theory]
    [InlineData("Show - C02 - Theme Song [0A1B2C3D].webm")]
    [InlineData("Happy Ending - 01 [0A1B2C3D].webm")]
    [InlineData("Show - C02 - Opening Movie [0A1B2C3D].webm")]
    public void NothingThatNamesNoSlot(string name)
    {
        var result = FromName(name);
        Assert.Null(result.Slot);
        Assert.Contains("Nothing names its slot", result.Problem);
    }

    [Theory]
    [InlineData("AnimeThemes OP1", "OP1", false)]
    [InlineData("AnimeThemes ED2 (audio)", "ED2", true)]
    [InlineData("AnimeThemes OP1-Uncensored", "OP1-Uncensored", false)]
    [InlineData("Some other comment", null, false)]
    [InlineData(null, null, false)]
    public void ReadsTheCommentThePluginWrote(string? comment, string? slug, bool audio)
    {
        Assert.Equal(slug, RebuildSlot.CommentSlug(comment));
        Assert.Equal(audio, RebuildSlot.CommentSaysAudio(comment));
    }

    [Theory]
    [InlineData("ShowOne-ED1.webm", "ED1")]
    [InlineData("ShowTwo-OP8-NCDVD480.webm", "OP8")]
    [InlineData("ShowThree-OP2v2.webm", "OP2")]
    [InlineData("Show-OP1-ED1.webm", null)]
    [InlineData("Show.webm", null)]
    public void ReadsTheAnimeThemesBasename(string basename, string? slug)
        => Assert.Equal(slug, RebuildSlot.BasenameSlug(basename));
}
