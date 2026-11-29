// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>A theme slot: OP 1, ED 2, IN 1.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Number">The number; 1 when the name gives none.</param>
public readonly record struct CreditSlot(ThemeKind Kind, int Number)
{
    /// <inheritdoc/>
    public override string ToString() => $"{Kind}{Number}";
}

/// <summary>
/// Reads credit slots out of AniDB credits titles and out of file names.
/// </summary>
public static partial class Credits
{
    /// <summary>
    /// The slot of an AniDB credits title ("Opening", "Ending 2",
    /// "Opening 1a", "Insert Song 3") and its letter ('a' in "Opening 1a"), or
    /// <c>null</c> when the title names no opening, ending or insert.
    /// </summary>
    public static (CreditSlot Slot, char? Letter)? FromAnidbTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return null;
        var m = AnidbTitleRegex().Match(title);
        if (!m.Success)
            return null;
        var kind = Kind(m.Groups["kind"].Value);
        var number = m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 1;
        char? letter = m.Groups["l"].Success ? char.ToLowerInvariant(m.Groups["l"].Value[0]) : null;
        return (new CreditSlot(kind, number), letter);
    }

    /// <summary>
    /// The slot of a creditless file name: NCOP, NCED2, "Creditless Opening 1",
    /// "Clean ED", "Textless OP 3", "Non-Credit Ending". <c>null</c> for any
    /// other file, including credited "OP1" names, which are not creditless.
    /// </summary>
    public static CreditSlot? FromCreditlessFileName(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        var name = Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/')[^1]);
        // CRC32 tags ("[ED214EDB]") look like NCED/ED; drop them first.
        name = CrcRegex().Replace(name, " ");
        var m = CreditlessFileRegex().Match(name);
        if (!m.Success)
            return null;
        var number = m.Groups["n"].Success ? int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture) : 1;
        return new CreditSlot(Kind(m.Groups["kind"].Value), number is 0 ? 1 : number);
    }

    private static ThemeKind Kind(string text) => text.ToUpperInvariant() switch
    {
        "OP" or "OPENING" => ThemeKind.OP,
        "ED" or "ENDING" => ThemeKind.ED,
        _ => ThemeKind.IN,
    };

    /// <summary>
    /// The episode numbers an AnimeThemes entry names ("1-12", "1, 3-5",
    /// "13-", "25"). An open range ends at <paramref name="openEnd"/>. Empty
    /// when the text names none.
    /// </summary>
    public static IReadOnlySet<int> ParseEpisodes(string? text, int openEnd = 2000)
    {
        var result = new HashSet<int>();
        if (string.IsNullOrWhiteSpace(text))
            return result;
        foreach (var part in text.Split([',', ';', '&'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var m = RangeRegex().Match(part);
            if (!m.Success)
                continue;
            var start = int.Parse(m.Groups["a"].Value, CultureInfo.InvariantCulture);
            var end = m.Groups["dash"].Success
                ? (m.Groups["b"].Success ? int.Parse(m.Groups["b"].Value, CultureInfo.InvariantCulture) : openEnd)
                : start;
            if (end < start || end - start > 5000)
                continue;
            for (var i = start; i <= end; i++)
                result.Add(i);
        }

        return result;
    }

    [GeneratedRegex(@"^\s*(?<kind>Opening|Ending|Insert)(?:\s*Song)?\s*(?:(?<n>\d{1,2})(?<l>[a-z])?)?(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AnidbTitleRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:NC|Creditless|Clean|Textless|Non[ ._-]?Credit(?:ed)?)[ ._-]?(?<kind>Opening|Ending|OP|ED)[ ._-]?(?<n>\d{1,2})?(?![0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CreditlessFileRegex();

    [GeneratedRegex(@"\[[0-9A-Fa-f]{8}\]")]
    private static partial Regex CrcRegex();

    [GeneratedRegex(@"^\s*(?:Ep(?:isode)?s?\.?\s*)?(?<a>\d{1,4})\s*(?:(?<dash>[-–~])\s*(?<b>\d{1,4})?)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RangeRegex();
}
