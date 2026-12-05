// SPDX-License-Identifier: GPL-3.0-only
using static Shoko.Plugin.AnimeThemes.Tests.FakeAnimeThemes;

namespace Shoko.Plugin.AnimeThemes.Tests;

/// <summary>
/// The ledger is never emptied by a guess: an entry the plugin cannot check
/// is kept, one scan removes only a few records without asking, and a
/// rebuild restores the records of the plugin's files Shoko still knows.
/// </summary>
public class LedgerGuardTests
{
    private static ThemeDecision Decision(RunStatus status, int anidb, string slug)
        => status.Report.Single(p => p.AnidbAnimeID == anidb).Themes.Single(t => t.Slug == slug);

    /// <summary>
    /// <paramref name="count"/> series (AniDB 101, 102, ...), each with an OP1
    /// on AnimeThemes that the plugin fetched before: a file in the drop
    /// folder, a ledger entry and the credits link. Endings are left out.
    /// </summary>
    private static async Task<List<LedgerEntry>> Fetched(Harness h, int count, bool withFileIDs = true)
    {
        h.Config.IncludeEndings = false;
        var dir = Path.Combine(h.Library.Drop, "AnimeThemes");
        Directory.CreateDirectory(dir);
        var entries = new List<LedgerEntry>();
        for (var i = 1; i <= count; i++)
        {
            var anidb = 100 + i;
            h.Api.AddAnime(anidb, $"show{i}", "ANIDB", anidb,
                Theme(anidb * 10 + 1, "OP", 1, Entry(anidb * 10 + 1, 1, "1-12", h.Api.Video(anidb * 10 + 1, $"show{i}-OP1.webm"))));
            h.Library.AddSeries(anidb, $"Show {i}", episodes: 2);
            var path = Path.Combine(dir, $"show{i}-OP1.webm");
            await File.WriteAllTextAsync(path, $"theme {i}", TestContext.Current.CancellationToken);
            var entry = new LedgerEntry
            {
                Path = path,
                Size = new FileInfo(path).Length,
                Sha256 = await ThemeLedger.HashFile(path, TestContext.Current.CancellationToken),
                ShokoFileID = withFileIDs ? 1000 + i : null,
                AnidbAnimeID = anidb,
                AnidbEpisodeID = anidb * 10 + 1,
                Kind = ThemeKind.OP,
                Number = 1,
                Slug = "OP1",
                VideoID = anidb * 10 + 1,
                Basename = $"show{i}-OP1.webm",
            };
            h.Ledger.Add(entry);
            if (withFileIDs)
                h.Library.AddLocation(1000 + i, 5000 + i, path);
            h.Library.Link(anidb, anidb * 10 + 1, path);
            entries.Add(entry);
        }

        return entries;
    }

    /// <summary>The owner adds their own NCOP1 to the first <paramref name="count"/> series.</summary>
    private static void OwnersAddNcop(Harness h, int count)
    {
        for (var i = 1; i <= count; i++)
        {
            var index = h.Library.Series.FindIndex(s => s.AnidbAnimeID == 100 + i);
            var s = h.Library.Series[index];
            var own = Path.Combine(h.Library.Root, "anime", s.Title, $"{s.Title} - NCOP1.mkv");
            File.WriteAllText(own, "owner");
            h.Library.Series[index] = s with { FilePaths = [.. s.FilePaths, own] };
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(4, 1)]
    [InlineData(9, 1)]
    [InlineData(10, 2)]
    [InlineData(20, 4)]
    [InlineData(49, 9)]
    [InlineData(50, 10)]
    [InlineData(972, 10)]
    public void TheRemovalLimitIsTenOrAFifthOfTheLedger(int ledger, int limit)
        => Assert.Equal(limit, ThemesService.RemovalLimit(ledger));

    [Fact]
    public async Task AScanRemovesUpToTheLimit()
    {
        using var h = new Harness();
        var entries = await Fetched(h, 50);
        OwnersAddNcop(h, 10);
        h.Fetching();

        var status = await h.Scan();

        Assert.Equal(10, status.Report.Count(p => p.Themes.Any(t => t.Action is ThemeAction.Superseded && !t.HeldBack)));
        Assert.Equal(0, status.HeldRemovals);
        Assert.Equal(40, h.Ledger.Entries.Count);
        Assert.All(entries.Take(10), e => Assert.False(File.Exists(e.Path)));
        Assert.Contains("removed 10 of the plugin's copies", status.Summary);
    }

    [Fact]
    public async Task AScanOverTheLimitRemovesNone()
    {
        using var h = new Harness();
        var entries = await Fetched(h, 50);
        OwnersAddNcop(h, 11);
        h.Fetching();

        var status = await h.Scan();

        Assert.Equal(11, status.HeldRemovals);
        Assert.Equal(10, status.RemovalLimit);
        Assert.True(Decision(status, 101, "OP1").HeldBack);
        Assert.Contains("Held back", Decision(status, 101, "OP1").Reason);
        Assert.Equal(50, h.Ledger.Entries.Count);
        Assert.All(entries, e => Assert.True(File.Exists(e.Path)));
        Assert.Empty(h.Library.Removed);
        Assert.Contains("held back 11 removals", status.Summary);
        Assert.DoesNotContain("removed 11", status.Summary);
    }

    [Fact]
    public async Task ASmallLedgerHasASmallerLimit()
    {
        using var h = new Harness();
        await Fetched(h, 20);
        OwnersAddNcop(h, 4);
        h.Fetching();
        var status = await h.Scan();
        Assert.Equal(0, status.HeldRemovals);
        Assert.Equal(16, h.Ledger.Entries.Count);

        // 16 left: the limit is now 3, and the owner adds 4 more.
        for (var i = 5; i <= 8; i++)
        {
            var index = h.Library.Series.FindIndex(s => s.AnidbAnimeID == 100 + i);
            var s = h.Library.Series[index];
            h.Library.Series[index] = s with { FilePaths = [.. s.FilePaths, Path.Combine(h.Library.Root, $"{s.Title} - NCOP1.mkv")] };
        }

        status = await h.Scan();
        Assert.Equal(4, status.HeldRemovals);
        Assert.Equal(3, status.RemovalLimit);
        Assert.Equal(16, h.Ledger.Entries.Count);
    }

    [Fact]
    public async Task ConfirmingOnThePageLetsTheHeldRemovalsGo()
    {
        using var h = new Harness();
        await Fetched(h, 50);
        OwnersAddNcop(h, 11);
        h.Fetching();
        var held = (await h.Scan()).HeldRemovals;

        Assert.True(h.Service.StartScan(confirmRemovals: held));
        await h.Service.Running;
        var status = h.Service.Status;

        Assert.Equal(0, status.HeldRemovals);
        Assert.Equal(39, h.Ledger.Entries.Count);
        Assert.Contains("removed 11 of the plugin's copies", status.Summary);
    }

    [Fact]
    public async Task AConfirmationCoversNoMoreThanItsCount()
    {
        using var h = new Harness();
        await Fetched(h, 50);
        OwnersAddNcop(h, 12);
        h.Fetching();

        Assert.True(h.Service.StartScan(confirmRemovals: 11));
        await h.Service.Running;

        Assert.Equal(12, h.Service.Status.HeldRemovals);
        Assert.Equal(50, h.Ledger.Entries.Count);
    }

    [Fact]
    public async Task ADryRunSaysItWouldHoldBack()
    {
        using var h = new Harness();
        await Fetched(h, 50);
        OwnersAddNcop(h, 11);

        var status = await h.Scan();

        Assert.True(status.DryRun);
        Assert.Equal(11, status.HeldRemovals);
        Assert.Contains("it would hold back 11 removals", status.Summary);
    }

    [Fact]
    public async Task AnEntryWithoutAShokoFileIDThatMovedIsUnknownNotReplaced()
    {
        // The 0.3.1 bug: entries from before Shoko file IDs, moved by Shoko's renamer, looked like the owner's files.
        using var h = new Harness();
        var entries = await Fetched(h, 3, withFileIDs: false);
        var moved = new List<string>();
        foreach (var e in entries)
        {
            var index = h.Library.Series.FindIndex(s => s.AnidbAnimeID == e.AnidbAnimeID);
            var s = h.Library.Series[index];
            var to = Path.Combine(h.Library.Root, "anime", s.Title, $"{s.Title} - Opening 1.webm");
            File.Move(e.Path, to);
            moved.Add(to);
            var credits = s.Credits.Select(c => c.AnidbEpisodeID == e.AnidbEpisodeID ? c with { FilePaths = [to] } : c).ToList();
            h.Library.Series[index] = s with { Credits = credits, FilePaths = [.. s.FilePaths.Where(p => p != e.Path), to] };
        }

        h.Fetching();
        var status = await h.Scan();

        Assert.Equal(ThemeAction.Unknown, Decision(status, 101, "OP1").Action);
        Assert.Contains("record is kept", Decision(status, 101, "OP1").Reason);
        Assert.Equal(3, h.Ledger.Entries.Count);
        Assert.All(moved, p => Assert.True(File.Exists(p)));
        Assert.Contains("kept 3 of the plugin's records", status.Summary);
        Assert.DoesNotContain("removed", status.Summary);
        Assert.Empty(h.Api.Downloads);
    }

    [Fact]
    public async Task AnEntryWithoutAShokoFileIDStillAtItsPathCanBeReplaced()
    {
        using var h = new Harness();
        var entries = await Fetched(h, 1, withFileIDs: false);
        OwnersAddNcop(h, 1);
        h.Fetching();

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Superseded, Decision(status, 101, "OP1").Action);
        Assert.False(File.Exists(entries[0].Path));
        Assert.Empty(h.Ledger.Entries);
    }

    [Fact]
    public async Task AnEntryMissingItsHashIsUnknown()
    {
        using var h = new Harness();
        var entries = await Fetched(h, 1);
        h.Ledger.Update(entries[0], e => e.Sha256 = string.Empty);
        OwnersAddNcop(h, 1);
        h.Fetching();

        var status = await h.Scan();

        Assert.Equal(ThemeAction.Unknown, Decision(status, 101, "OP1").Action);
        Assert.True(File.Exists(entries[0].Path));
        Assert.Single(h.Ledger.Entries);
    }

    /// <summary>A file Shoko knows as the plugin's, on disk under the library.</summary>
    private static PluginFile ShokoFile(Harness h, int anidb, int fileID, string slug = "OP1", string? problem = null, string? name = null)
    {
        var path = Path.Combine(h.Library.Root, "anime", $"Show {anidb}", name ?? $"Show {anidb} - {slug}.webm");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, $"theme {anidb} {slug}");
        var episode = anidb * 10 + (slug.StartsWith("ED", StringComparison.Ordinal) ? 2 : 1);
        return new PluginFile(fileID + 10000, problem is null ? fileID : null, problem is null ? path : null, new FileInfo(path).Length, "ED2K" + fileID,
            anidb * 10 + 1, anidb, episode, slug, $"show{anidb}-{slug}.webm", true, "BD", 1080, false, problem);
    }

    [Fact]
    public async Task ARebuildDryRunListsAndChangesNothing()
    {
        using var h = new Harness();
        h.Library.PluginFiles.Add(ShokoFile(h, 101, 1));
        h.Library.PluginFiles.Add(ShokoFile(h, 102, 2));

        Assert.True(h.Service.StartRebuild(dryRun: true));
        await h.Service.Running;
        var report = h.Service.Status.Rebuild!;

        Assert.True(report.DryRun);
        Assert.Equal(2, report.Restore);
        Assert.Empty(h.Ledger.Entries);
        Assert.Contains("it would restore 2 record(s)", report.Summary);
        Assert.Contains("Nothing was changed", h.Service.Status.Message);
    }

    [Fact]
    public async Task ARebuildRestoresRecordsSoUndoCoversThemAgain()
    {
        using var h = new Harness();
        var file = ShokoFile(h, 101, 1, "ED2");
        h.Library.PluginFiles.Add(file);
        h.Library.AddLocation(1, file.ShokoVideoID, file.Path!);

        Assert.True(h.Service.StartRebuild(dryRun: false));
        await h.Service.Running;

        var entry = Assert.Single(h.Ledger.Entries);
        Assert.Equal(file.Path, entry.Path);
        Assert.Equal(1, entry.ShokoFileID);
        Assert.Equal(file.ShokoVideoID, entry.ShokoVideoID);
        Assert.Equal(ThemeKind.ED, entry.Kind);
        Assert.Equal(2, entry.Number);
        Assert.Equal(await ThemeLedger.HashFile(file.Path!, TestContext.Current.CancellationToken), entry.Sha256);
        Assert.Contains("restored 1 record(s)", h.Service.Status.Rebuild!.Summary);

        var undo = await h.Undo();
        Assert.Equal(1, undo.Removed);
        Assert.False(File.Exists(file.Path));
    }

    [Fact]
    public async Task ARebuildSkipsFilesAndThemesAlreadyInTheLedger()
    {
        using var h = new Harness();
        var entries = await Fetched(h, 1);
        // The same file as the ledger has (by Shoko file ID), and a second file for the same theme.
        h.Library.PluginFiles.Add(ShokoFile(h, 101, 1001) with { Path = entries[0].Path });
        h.Library.PluginFiles.Add(ShokoFile(h, 101, 7, name: "copy.webm"));
        // Two files for one theme the ledger lacks: one is restored.
        h.Library.PluginFiles.Add(ShokoFile(h, 102, 8));
        h.Library.PluginFiles.Add(ShokoFile(h, 102, 9, name: "again.webm"));
        // One Shoko cannot tell.
        h.Library.PluginFiles.Add(ShokoFile(h, 103, 10, problem: "Shoko has 2 copies of it and none is clearly the plugin's; left out, so undo never takes yours."));

        Assert.True(h.Service.StartRebuild(dryRun: false));
        await h.Service.Running;
        var report = h.Service.Status.Rebuild!;

        Assert.Equal(5, report.Found);
        Assert.Equal(1, report.AlreadyInLedger);
        Assert.Equal(1, report.Restore);
        Assert.Equal(2, report.Items.Count(i => i.Action is RebuildAction.Duplicate));
        Assert.Single(report.Items, i => i.Action is RebuildAction.LeftOut);
        Assert.Equal(2, h.Ledger.Entries.Count);
        Assert.Single(h.Ledger.Entries, e => e.AnidbAnimeID == 102);
    }

    [Fact]
    public async Task ARebuildMatchesAKeptRecordToItsFile()
    {
        using var h = new Harness();
        var entries = await Fetched(h, 1, withFileIDs: false);
        // The renamer moved it; the record has no Shoko file ID.
        var moved = Path.Combine(h.Library.Root, "anime", "Show 1", "Show 1 - Opening 1.webm");
        File.Move(entries[0].Path, moved);
        h.Library.PluginFiles.Add(ShokoFile(h, 101, 42) with { Path = moved, Size = entries[0].Size, VideoID = entries[0].VideoID });

        Assert.True(h.Service.StartRebuild(dryRun: false));
        await h.Service.Running;

        var entry = Assert.Single(h.Ledger.Entries);
        Assert.Equal(42, entry.ShokoFileID);
        Assert.Equal(moved, entry.CurrentPath);
        Assert.Equal(1, h.Service.Status.Rebuild!.Match);
        Assert.True(entry.CanBeChecked(File.Exists));
    }

    [Fact]
    public void TryAddRefusesASecondRecordForAFileOrTheme()
    {
        var ledger = new ThemeLedger(null);
        Assert.True(ledger.TryAdd(new LedgerEntry { Path = "/a/x.webm", ShokoFileID = 1, AnidbAnimeID = 1, AnidbEpisodeID = 11 }));
        Assert.False(ledger.TryAdd(new LedgerEntry { Path = "/a/y.webm", ShokoFileID = 1, AnidbAnimeID = 2, AnidbEpisodeID = 21 }));
        Assert.False(ledger.TryAdd(new LedgerEntry { Path = "/a/x.webm", ShokoFileID = 2, AnidbAnimeID = 2, AnidbEpisodeID = 21 }));
        Assert.False(ledger.TryAdd(new LedgerEntry { Path = "/a/z.webm", ShokoFileID = 3, AnidbAnimeID = 1, AnidbEpisodeID = 11 }));
        Assert.Single(ledger.Entries);
    }

    [Theory]
    [InlineData("OP1", ThemeKind.OP, 1)]
    [InlineData("ED", ThemeKind.ED, 1)]
    [InlineData("OP2-Uncensored", ThemeKind.OP, 2)]
    [InlineData("IN3", ThemeKind.IN, 3)]
    [InlineData("ED12", ThemeKind.ED, 12)]
    public void SlugsGiveTheirSlot(string slug, ThemeKind kind, int number)
        => Assert.Equal(new CreditSlot(kind, number), RebuildReport.SlotOfSlug(slug));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("OPENING")]
    [InlineData("XX1")]
    public void OtherSlugsGiveNone(string? slug) => Assert.Null(RebuildReport.SlotOfSlug(slug));
}
