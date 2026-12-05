// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>
/// The slot (OP1, ED2) of one of the plugin's files in Shoko, for a ledger
/// rebuild. Shoko keeps the release's comment ("AnimeThemes OP1") and
/// original name ("Show-OP1-NCBD1080.webm") but not its metadata, and older
/// releases may lack those too. So every source is read: the release's slug,
/// comment and original name, the file name's tag ("[ED1]") and title
/// ("Ending 1", "Opening 1a"), and the AniDB credits title. The slot is
/// taken only when at least one names it and none disagrees.
/// </summary>
public static partial class RebuildSlot
{
    /// <summary>A slot and its slug, or why there is none.</summary>
    /// <param name="Slot">The slot; null when it is not certain.</param>
    /// <param name="Slug">The theme slug: the release's when it has one, else made from the slot (OP1); empty without a slot.</param>
    /// <param name="Problem">Why there is no slot; null when there is one.</param>
    public sealed record Result(CreditSlot? Slot, string Slug, string? Problem);

    /// <summary>Works out the slot.</summary>
    /// <param name="slug">The release metadata's slug, when Shoko kept it.</param>
    /// <param name="comment">The release's comment ("AnimeThemes OP1", "AnimeThemes ED2 (audio)").</param>
    /// <param name="basename">The release's original name, the AnimeThemes basename.</param>
    /// <param name="path">The file's path or name in Shoko.</param>
    /// <param name="creditTitle">The title of the AniDB credits episode it is linked to.</param>
    public static Result Resolve(string? slug, string? comment, string? basename, string? path, string? creditTitle)
    {
        var commentSlug = CommentSlug(comment);
        var basenameSlug = BasenameSlug(basename);
        var found = new List<(string Source, CreditSlot Slot)>();
        void Add(string source, CreditSlot? slot)
        {
            if (slot is { } s)
                found.Add((source, s));
        }

        Add("release slug", RebuildReport.SlotOfSlug(slug));
        Add("release comment", RebuildReport.SlotOfSlug(commentSlug));
        Add("release name", RebuildReport.SlotOfSlug(basenameSlug));
        var name = string.IsNullOrEmpty(path) ? string.Empty : Path.GetFileName(path.Replace('\\', '/'));
        foreach (var tag in Tags(name))
            Add("file name tag", tag);
        foreach (var title in Titles(name))
            Add("file name", title);
        Add("credits title", Credits.FromAnidbTitle(creditTitle)?.Slot);

        var slots = found.Select(f => f.Slot).Distinct().ToList();
        if (slots.Count is 0)
            return new Result(null, string.Empty, "Nothing names its slot: no theme slug in its release, no [OP1] tag or \"Opening 1\" in its file name, no credits title.");
        if (slots.Count > 1)
        {
            var what = string.Join(", ", found.GroupBy(f => f.Slot).Select(g => $"{Format(g.Key)} by the {string.Join(" and ", g.Select(f => f.Source).Distinct())}"));
            return new Result(null, string.Empty, $"Its slot is not certain ({what}).");
        }

        var given = new[] { slug, commentSlug, basenameSlug }.FirstOrDefault(s => RebuildReport.SlotOfSlug(s) is not null);
        return new Result(slots[0], given ?? Format(slots[0]), null);
    }

    /// <summary>The slug in a release comment the plugin wrote ("AnimeThemes OP1 (audio)" is OP1); null when there is none.</summary>
    public static string? CommentSlug(string? comment)
    {
        var m = CommentRegex().Match(comment ?? string.Empty);
        return m.Success ? m.Groups["slug"].Value : null;
    }

    /// <summary>Whether a release comment the plugin wrote marks the audio-only file.</summary>
    public static bool CommentSaysAudio(string? comment)
        => CommentRegex().Match(comment ?? string.Empty) is { Success: true } m && m.Groups["audio"].Success;

    /// <summary>The slug in an AnimeThemes basename ("Show-OP2v2-NCBD1080.webm" is OP2); null when none or more than one part looks like one.</summary>
    public static string? BasenameSlug(string? basename)
    {
        if (string.IsNullOrEmpty(basename))
            return null;
        var parts = Path.GetFileNameWithoutExtension(basename).Split('-')
            .Select(p => BasenamePartRegex().Match(p))
            .Where(m => m.Success)
            .Select(m => m.Groups["slug"].Value)
            .Distinct()
            .ToList();
        return parts.Count is 1 ? parts[0] : null;
    }

    private static IEnumerable<CreditSlot> Tags(string name)
    {
        foreach (Match m in TagRegex().Matches(name))
        {
            var number = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
            if (number > 0)
                yield return new CreditSlot(KindOf(m.Groups["kind"].Value), number);
        }
    }

    private static IEnumerable<CreditSlot> Titles(string name)
    {
        foreach (Match m in TitleRegex().Matches(name))
        {
            var number = m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 1;
            if (number > 0)
                yield return new CreditSlot(KindOf(m.Groups["kind"].Value), number);
        }
    }

    private static ThemeKind KindOf(string text) => text switch
    {
        "OP" or "Opening" => ThemeKind.OP,
        "ED" or "Ending" => ThemeKind.ED,
        _ => ThemeKind.IN,
    };

    private static string Format(CreditSlot slot) => slot.Kind.ToString() + slot.Number.ToString(CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^AnimeThemes (?<slug>(?:OP|ED|IN)\d*(?:-[A-Za-z0-9]+)?)(?<audio> \(audio\))?$", RegexOptions.CultureInvariant)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"^(?<slug>(?:OP|ED|IN)\d*)(?:v\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex BasenamePartRegex();

    // "[ED1]", "[OP2v2]"; not "[NCBD1080]" or a CRC.
    [GeneratedRegex(@"\[(?<kind>OP|ED|IN)(?<n>\d{1,3})(?:v\d+)?\]", RegexOptions.CultureInvariant)]
    private static partial Regex TagRegex();

    // "Show - C02 - Ending 1 [ED1] [0A1B2C3D].webm", "Show - C01 - Opening 1a [DVD 480p] [...].webm", "Show - C03 - Ending.webm".
    [GeneratedRegex(@" - (?<kind>Opening|Ending)(?: (?<n>\d{1,3})(?<l>[a-z])?)?(?= \[|\.[A-Za-z0-9]{2,4}$)", RegexOptions.CultureInvariant)]
    private static partial Regex TitleRegex();
}
