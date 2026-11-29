// SPDX-License-Identifier: GPL-3.0-only
namespace Shoko.Plugin.AnimeThemes.Tests;

public class RulesTests
{
    private static AtVideo V(int id, int res = 1080, bool nc = true, string source = "BD", bool lyrics = false, bool subbed = false, string overlap = "None")
        => new(id, $"V{id}.webm", $"V{id}", res, nc, subbed, lyrics, false, source, overlap, 100, $"https://v.animethemes.moe/V{id}.webm", null);

    [Theory]
    [InlineData("Opening", "OP", 1, null)]
    [InlineData("Opening 2", "OP", 2, null)]
    [InlineData("Opening 1a", "OP", 1, 'a')]
    [InlineData("Ending 3b", "ED", 3, 'b')]
    [InlineData("ending", "ED", 1, null)]
    [InlineData("Insert Song 2", "IN", 2, null)]
    public void AnidbCreditTitlesParse(string title, string kind, int number, char? letter)
    {
        var parsed = Credits.FromAnidbTitle(title);
        Assert.NotNull(parsed);
        Assert.Equal(new CreditSlot(Enum.Parse<ThemeKind>(kind), number), parsed!.Value.Slot);
        Assert.Equal(letter, parsed.Value.Letter);
    }

    [Theory]
    [InlineData("Recap")]
    [InlineData("Episode 1")]
    [InlineData("")]
    public void OtherTitlesAreNotCredits(string title) => Assert.Null(Credits.FromAnidbTitle(title));

    [Theory]
    [InlineData("[Group] Show - NCOP1 [BD 1080p].mkv", "OP", 1)]
    [InlineData("[Group] Show - NCED [BD 1080p].mkv", "ED", 1)]
    [InlineData("Show - NCED02.mkv", "ED", 2)]
    [InlineData("Show - NC OP 3.mkv", "OP", 3)]
    [InlineData("Show - Creditless Opening 2.mkv", "OP", 2)]
    [InlineData("Show - Clean ED.mkv", "ED", 1)]
    [InlineData("Show - Textless OP1.mkv", "OP", 1)]
    [InlineData("Show - Non-Credit Ending 2.mkv", "ED", 2)]
    [InlineData("/a/b/Show Extras/NCOP2v2.mkv", "OP", 2)]
    public void CreditlessFileNamesParse(string name, string kind, int number)
        => Assert.Equal(new CreditSlot(Enum.Parse<ThemeKind>(kind), number), Credits.FromCreditlessFileName(name));

    [Theory]
    [InlineData("Bleach - 180 - The Princess' Decision [BD 1080p] [ED4EB99A].mkv")]
    [InlineData("Pocket Monsters Advanced Generation - 001 - Get the Show on the Road!.mkv")]
    [InlineData("Show - OP1.mkv")]
    [InlineData("Show - Opening.mkv")]
    [InlineData("Happy Ending - 03.mkv")]
    public void OtherFileNamesAreNotCreditless(string name) => Assert.Null(Credits.FromCreditlessFileName(name));

    [Fact]
    public void EpisodeRangesParse()
    {
        Assert.Equal([1, 2, 3], Credits.ParseEpisodes("1-3").Order());
        Assert.Equal([1, 3, 4, 5], Credits.ParseEpisodes("1, 3-5").Order());
        Assert.Equal([25], Credits.ParseEpisodes("25").Order());
        Assert.Equal(5, Credits.ParseEpisodes("13-", openEnd: 17).Count);
        Assert.Empty(Credits.ParseEpisodes(null));
        Assert.Empty(Credits.ParseEpisodes("BD"));
    }

    [Fact]
    public void CreditlessBeatsCredited()
        => Assert.Equal(2, Planner.PickVideo([V(1, 1080, nc: false), V(2, 720, nc: true)], new())!.ID);

    [Fact]
    public void BlurayBeatsWebAtTheSameCreditlessness()
        => Assert.Equal(2, Planner.PickVideo([V(1, 1080, source: "WEB"), V(2, 720, source: "BD")], new())!.ID);

    [Fact]
    public void HighestResolutionUpToTheLimit()
    {
        var videos = new[] { V(1, 720), V(2, 1080), V(3, 2160) };
        Assert.Equal(2, Planner.PickVideo(videos, new())!.ID);
        Assert.Equal(1, Planner.PickVideo(videos, new() { MaxResolution = 720 })!.ID);
        Assert.Equal(3, Planner.PickVideo(videos, new() { MaxResolution = 2160 })!.ID);
    }

    [Fact]
    public void NoLyricsNoSubsNoOverlapPreferred()
    {
        Assert.Equal(2, Planner.PickVideo([V(1, lyrics: true), V(2)], new())!.ID);
        Assert.Equal(2, Planner.PickVideo([V(1, subbed: true), V(2)], new())!.ID);
        Assert.Equal(2, Planner.PickVideo([V(1, overlap: "Over"), V(2, overlap: "Transition")], new())!.ID);
    }

    [Fact]
    public void CreditlessOnlyRefusesCreditedVideos()
    {
        Assert.Null(Planner.PickVideo([V(1, nc: false)], new() { CreditlessOnly = true }));
        Assert.NotNull(Planner.PickVideo([V(1, nc: false)], new()));
    }

    [Fact]
    public void TheVersionCoveringTheOwnersEpisodesIsPicked()
    {
        var theme = new AtTheme(1, ThemeKind.OP, 1, "OP1", null,
        [
            new AtEntry(10, 1, "1-12", false, false, [V(1)]),
            new AtEntry(11, 2, "13-24", false, false, [V(2)]),
        ]);
        Assert.Equal(11, Planner.PickEntry(theme, Enumerable.Range(13, 12).ToHashSet(), new())!.ID);
        Assert.Equal(10, Planner.PickEntry(theme, Enumerable.Range(1, 3).ToHashSet(), new())!.ID);
        Assert.Equal(10, Planner.PickEntry(theme, new HashSet<int>(), new())!.ID);
    }

    [Fact]
    public void NsfwVersionsAreSkippedWhenAsked()
    {
        var theme = new AtTheme(1, ThemeKind.OP, 1, "OP1", null,
        [
            new AtEntry(10, 1, "1-12", true, false, [V(1)]),
            new AtEntry(11, 2, "1-12", false, false, [V(2)]),
        ]);
        Assert.Equal(11, Planner.PickEntry(theme, Enumerable.Range(1, 12).ToHashSet(), new() { SkipNsfw = true })!.ID);
        Assert.Equal(10, Planner.PickEntry(theme, Enumerable.Range(1, 12).ToHashSet(), new())!.ID);
    }

    [Fact]
    public void LetteredCreditsFollowTheVersion()
    {
        var credits = new List<CreditEpisode> { new(1, "Opening 1a", []), new(2, "Opening 1b", []), new(3, "Opening 2", []), new(4, "Ending", []) };
        Assert.Equal(1, Planner.PickCredit(credits, new(ThemeKind.OP, 1), 1)!.AnidbEpisodeID);
        Assert.Equal(2, Planner.PickCredit(credits, new(ThemeKind.OP, 1), 2)!.AnidbEpisodeID);
        Assert.Equal(1, Planner.PickCredit(credits, new(ThemeKind.OP, 1), 5)!.AnidbEpisodeID);
        Assert.Equal(3, Planner.PickCredit(credits, new(ThemeKind.OP, 2), 1)!.AnidbEpisodeID);
        Assert.Equal(4, Planner.PickCredit(credits, new(ThemeKind.ED, 1), 1)!.AnidbEpisodeID);
        Assert.Null(Planner.PickCredit(credits, new(ThemeKind.ED, 2), 1));
    }

    [Fact]
    public void ParsesAFindAnimeAnswer()
    {
        // The shape graphql.animethemes.moe answered for Steins;Gate (trimmed).
        const string json = """
            {"data":{"findAnimeByExternalSite":[{"id":2761,"slug":"steinsgate","title":{"romaji":"Steins;Gate"},
              "resources":{"nodes":[{"externalId":9253,"site":"MAL"},{"externalId":7729,"site":"ANIDB"},{"externalId":null,"site":"X"}]},
              "animethemes":[{"id":5,"type":"OP","sequence":null,"slug":"OP1","song":{"title":{"romaji":"Hacking to the Gate"}},
                "animethemeentries":[{"id":7,"version":1,"episodes":"1-22","nsfw":false,"spoiler":false,
                  "videos":{"nodes":[{"id":3647,"basename":"SteinsGate-OP1.webm","filename":"SteinsGate-OP1","resolution":1080,"nc":true,"subbed":false,"lyrics":false,"uncen":false,"source":"BD","overlap":"NONE","size":54646646,"link":"https://v.animethemes.moe/SteinsGate-OP1.webm",
                    "audio":{"id":3340,"basename":"SteinsGate-OP1.ogg","size":3690119,"link":"https://a.animethemes.moe/SteinsGate-OP1.ogg"}}]}}]},
                {"id":6,"type":"WHAT","slug":"X","animethemeentries":[]}]}]}}
            """;
        var a = Assert.Single(AtJson.ParseFindAnime(json));
        Assert.Equal("Steins;Gate", a.Name);
        Assert.Equal([7729], a.IDsOn("anidb"));
        var theme = Assert.Single(a.Themes);
        Assert.Equal(ThemeKind.OP, theme.Kind);
        Assert.Equal(1, theme.Number);
        Assert.Equal("Hacking to the Gate", theme.SongTitle);
        var video = Assert.Single(Assert.Single(theme.Entries).Videos);
        Assert.True(video.Nc);
        Assert.Equal("BD", video.Source);
        Assert.Equal(54646646, video.Size);
        Assert.Equal("https://a.animethemes.moe/SteinsGate-OP1.ogg", video.Audio!.Link);
    }

    [Fact]
    public void GraphQlErrorsStopTheScan()
        => Assert.Throws<AnimeThemesUnavailableException>(() => AtJson.ParseFindAnime("""{"errors":[{"message":"Query is nested too deep."}]}"""));

    [Fact]
    public void SpoilerVersionsAreSkippedByDefault()
    {
        var theme = new AtTheme(1, ThemeKind.ED, 4, "ED4", null, [new AtEntry(10, 1, "24", false, true, [V(1)])]);
        Assert.Null(Planner.PickEntry(theme, new HashSet<int> { 24 }, new()));
        Assert.NotNull(Planner.PickEntry(theme, new HashSet<int> { 24 }, new() { SkipSpoilers = false }));
    }

    [Fact]
    public void MappingsGiveAnilistAndMalIDs()
    {
        var m = AnimeMappings.Parse("""{"anidb:100:R":{"anilist:5":{"1-12":"1-12"},"mal:6":{"1-12":"1-12"}},"anidb:101:S":{"anilist:7":{}},"tvdb:1:R":{}}""");
        Assert.Equal(1, m.Count);
        var (anilist, mal) = m.Get(100);
        Assert.Equal([5], anilist);
        Assert.Equal([6], mal);
        Assert.Empty(m.Get(101).Anilist);
    }

    [Fact]
    public void ScopeListsWork()
    {
        var c = new AnimeThemesConfiguration { ExcludeAnidbIDs = [5] };
        Assert.False(c.InScope(5));
        Assert.True(c.InScope(6));
        c.IncludeAnidbIDs = [6];
        Assert.True(c.InScope(6));
        Assert.False(c.InScope(7));
    }

    [Fact]
    public void DryRunIsTheDefault()
    {
        var c = new AnimeThemesConfiguration();
        Assert.True(c.DryRun);
        Assert.False(c.Enabled);
        Assert.False(c.MayFetch);
        Assert.False(c.IncludeInserts);
        Assert.True(c.IncludeOpenings && c.IncludeEndings);
        Assert.False(c.SkipNsfw);
        Assert.True(c.SkipSpoilers);
    }
}
