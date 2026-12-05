// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>What a ledger rebuild does with one of the plugin's files in Shoko.</summary>
public enum RebuildAction
{
    /// <summary>Not in the ledger: a record is restored (a dry run only lists it).</summary>
    Restore,

    /// <summary>A ledger record that could not be checked is matched to this file: its Shoko IDs are filled in.</summary>
    Match,

    /// <summary>The ledger already has a record for this theme; left out.</summary>
    Duplicate,

    /// <summary>Cannot be restored; the reason says why.</summary>
    LeftOut,
}

/// <summary>One file in a rebuild's report. Files already in the ledger are only counted.</summary>
public sealed class RebuildItem
{
    /// <summary>What the rebuild does with it.</summary>
    public RebuildAction Action { get; init; }

    /// <summary>The file's path in Shoko, when known.</summary>
    public string? Path { get; init; }

    /// <summary>The AniDB anime.</summary>
    public int AnidbAnimeID { get; init; }

    /// <summary>The AniDB credits episode.</summary>
    public int AnidbEpisodeID { get; init; }

    /// <summary>The theme slug (OP1, ED).</summary>
    public string Slug { get; init; } = string.Empty;

    /// <summary>Why, in words.</summary>
    public string Reason { get; set; } = string.Empty;
}

/// <summary>The last ledger rebuild, for the page.</summary>
public sealed class RebuildReport
{
    /// <summary>Whether it only listed.</summary>
    public bool DryRun { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>The plugin's files Shoko knows.</summary>
    public int Found { get; set; }

    /// <summary>Already in the ledger.</summary>
    public int AlreadyInLedger { get; set; }

    /// <summary>Every file that is not already in the ledger.</summary>
    public List<RebuildItem> Items { get; } = [];

    /// <summary>How many records it restores (or would).</summary>
    public int Restore => Items.Count(i => i.Action is RebuildAction.Restore);

    /// <summary>How many records it matches to their files (or would).</summary>
    public int Match => Items.Count(i => i.Action is RebuildAction.Match);

    /// <summary>The report in words.</summary>
    public string Summary
    {
        get
        {
            var duplicates = Items.Count(i => i.Action is RebuildAction.Duplicate);
            var leftOut = Items.Where(i => i.Action is RebuildAction.LeftOut).ToList();
            var parts = new List<string>
            {
                $"Shoko has {Found} of the plugin's files",
                DryRun ? $"it would restore {Restore} record(s)" : $"restored {Restore} record(s)",
            };
            if (Match > 0)
                parts.Add(DryRun ? $"it would match {Match} kept record(s) to their files" : $"matched {Match} kept record(s) to their files");
            if (AlreadyInLedger > 0)
                parts.Add($"{AlreadyInLedger} already in the ledger");
            if (duplicates > 0)
                parts.Add($"{duplicates} left out: the ledger already has that theme");
            if (leftOut.Count > 0)
                parts.Add($"{leftOut.Count} left out ({string.Join(", ", leftOut.GroupBy(i => i.Reason).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()}: {g.Key.TrimEnd('.')}"))})");
            var text = (DryRun ? "Rebuild, dry run: " : "Rebuild: ") + string.Join("; ", parts) + ".";
            if (DryRun)
                return text + (Restore + Match > 0 ? " Nothing was changed. Press Restore to write these records." : " Nothing was changed.");
            return text + (Restore + Match > 0 ? " Undo all covers them again." : string.Empty);
        }
    }

    /// <summary>The slot of an AnimeThemes slug: OP1, ED, OP2-Uncensored, IN3; null when it is none.</summary>
    public static CreditSlot? SlotOfSlug(string? slug)
    {
        if (string.IsNullOrEmpty(slug))
            return null;
        var m = Regex.Match(slug, @"^(OP|ED|IN)(\d*)(?![A-Za-z])", RegexOptions.CultureInvariant);
        if (!m.Success)
            return null;
        var kind = m.Groups[1].Value switch { "OP" => ThemeKind.OP, "ED" => ThemeKind.ED, _ => ThemeKind.IN };
        var number = m.Groups[2].Value.Length > 0 && int.TryParse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : 1;
        return new CreditSlot(kind, number);
    }
}
