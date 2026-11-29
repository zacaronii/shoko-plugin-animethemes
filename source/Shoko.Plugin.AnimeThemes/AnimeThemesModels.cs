// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>The kinds of theme AnimeThemes knows.</summary>
public enum ThemeKind
{
    /// <summary>An opening.</summary>
    OP,

    /// <summary>An ending.</summary>
    ED,

    /// <summary>An insert song.</summary>
    IN,
}

/// <summary>An anime on AnimeThemes, with its themes and the external IDs it lists.</summary>
/// <param name="ID">AnimeThemes' ID.</param>
/// <param name="Name">Its name.</param>
/// <param name="Slug">Its URL slug (animethemes.moe/anime/{slug}).</param>
/// <param name="Resources">External sites and IDs, e.g. ("aniDB", 7729).</param>
/// <param name="Themes">Its themes.</param>
public sealed record AtAnime(int ID, string Name, string Slug, IReadOnlyList<AtResource> Resources, IReadOnlyList<AtTheme> Themes)
{
    /// <summary>The IDs this anime lists for a site, compared without case.</summary>
    public IEnumerable<int> IDsOn(string site)
        => Resources.Where(r => string.Equals(r.Site, site, StringComparison.OrdinalIgnoreCase) && r.ExternalID is > 0).Select(r => r.ExternalID!.Value);
}

/// <summary>One external resource of an anime.</summary>
public sealed record AtResource(string Site, int? ExternalID);

/// <summary>One theme: OP1, ED2, IN.</summary>
/// <param name="ID">AnimeThemes' ID.</param>
/// <param name="Kind">OP, ED or IN.</param>
/// <param name="Sequence">The number (OP2 is 2); <c>null</c> when the anime has only one of the kind.</param>
/// <param name="Slug">e.g. OP1, ED, OP2-Uncensored.</param>
/// <param name="SongTitle">The song's title, when known.</param>
/// <param name="Entries">Its versions.</param>
public sealed record AtTheme(int ID, ThemeKind Kind, int? Sequence, string Slug, string? SongTitle, IReadOnlyList<AtEntry> Entries)
{
    /// <summary>The number used to match credits: the sequence, or 1.</summary>
    public int Number => Sequence is > 0 ? Sequence.Value : 1;
}

/// <summary>One version of a theme (v1, v2), used for some episodes.</summary>
public sealed record AtEntry(int ID, int? Version, string? Episodes, bool Nsfw, bool Spoiler, IReadOnlyList<AtVideo> Videos)
{
    /// <summary>The version number, 1 when not given.</summary>
    public int VersionNumber => Version is > 0 ? Version.Value : 1;
}

/// <summary>One video file of an entry.</summary>
public sealed record AtVideo(
    int ID,
    string Basename,
    string Filename,
    int? Resolution,
    bool Nc,
    bool Subbed,
    bool Lyrics,
    bool Uncen,
    string? Source,
    string? Overlap,
    long Size,
    string Link,
    AtAudio? Audio);

/// <summary>The audio-only file of a video.</summary>
public sealed record AtAudio(int ID, string Basename, long Size, string Link);

/// <summary>Reads AnimeThemes' GraphQL answers (graphql.animethemes.moe).</summary>
public static class AtJson
{
    /// <summary>
    /// Reads a <c>findAnimeByExternalSite</c> answer. Leaves out what does not
    /// parse; throws <see cref="JsonException"/> when the body is not JSON and
    /// <see cref="AnimeThemesUnavailableException"/> when the answer carries
    /// GraphQL errors.
    /// </summary>
    public static IReadOnlyList<AtAnime> ParseFindAnime(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind is not JsonValueKind.Object)
            throw new JsonException("Not a GraphQL answer.");
        if (root.TryGetProperty("errors", out var errors) && errors.ValueKind is JsonValueKind.Array && errors.GetArrayLength() > 0)
        {
            var first = errors[0].ValueKind is JsonValueKind.Object ? Str(errors[0], "message") : null;
            throw new AnimeThemesUnavailableException("AnimeThemes refused the query: " + (first ?? "unknown error"));
        }

        var list = new List<AtAnime>();
        if (root.TryGetProperty("data", out var data) && data.ValueKind is JsonValueKind.Object
            && data.TryGetProperty("findAnimeByExternalSite", out var anime) && anime.ValueKind is JsonValueKind.Array)
        {
            foreach (var a in anime.EnumerateArray())
            {
                if (ParseAnime(a) is { } parsed)
                    list.Add(parsed);
            }
        }

        return list;
    }

    internal static AtAnime? ParseAnime(JsonElement a)
    {
        if (a.ValueKind is not JsonValueKind.Object || Int(a, "id") is not { } id)
            return null;
        var resources = new List<AtResource>();
        foreach (var r in Nodes(a, "resources"))
        {
            if (Str(r, "site") is { } site)
                resources.Add(new(site, Int(r, "externalId")));
        }

        var themes = new List<AtTheme>();
        foreach (var t in Items(a, "animethemes"))
        {
            if (ParseTheme(t) is { } theme)
                themes.Add(theme);
        }

        string? name = null;
        if (a.TryGetProperty("title", out var title) && title.ValueKind is JsonValueKind.Object)
            name = Str(title, "romaji");
        return new AtAnime(id, name ?? Str(a, "slug") ?? string.Empty, Str(a, "slug") ?? string.Empty, resources, themes);
    }

    private static AtTheme? ParseTheme(JsonElement t)
    {
        if (t.ValueKind is not JsonValueKind.Object || Int(t, "id") is not { } id)
            return null;
        ThemeKind kind;
        switch (Str(t, "type")?.ToUpperInvariant())
        {
            case "OP": kind = ThemeKind.OP; break;
            case "ED": kind = ThemeKind.ED; break;
            case "IN": kind = ThemeKind.IN; break;
            default: return null;
        }

        string? song = null;
        if (t.TryGetProperty("song", out var s) && s.ValueKind is JsonValueKind.Object && s.TryGetProperty("title", out var st))
            song = st.ValueKind is JsonValueKind.Object ? Str(st, "romaji") : st.ValueKind is JsonValueKind.String ? st.GetString() : null;

        var entries = new List<AtEntry>();
        foreach (var e in Items(t, "animethemeentries"))
        {
            if (e.ValueKind is not JsonValueKind.Object || Int(e, "id") is not { } eid)
                continue;
            var videos = new List<AtVideo>();
            foreach (var v in Nodes(e, "videos"))
            {
                if (ParseVideo(v) is { } video)
                    videos.Add(video);
            }

            entries.Add(new AtEntry(eid, Int(e, "version"), Str(e, "episodes"), Bool(e, "nsfw"), Bool(e, "spoiler"), videos));
        }

        return new AtTheme(id, kind, Int(t, "sequence"), Str(t, "slug") ?? $"{kind}", song, entries);
    }

    private static AtVideo? ParseVideo(JsonElement v)
    {
        if (v.ValueKind is not JsonValueKind.Object || Int(v, "id") is not { } id)
            return null;
        var basename = Str(v, "basename");
        var link = Str(v, "link");
        if (string.IsNullOrEmpty(basename) || string.IsNullOrEmpty(link))
            return null;
        AtAudio? audio = null;
        if (v.TryGetProperty("audio", out var au) && au.ValueKind is JsonValueKind.Object && Int(au, "id") is { } aid
            && Str(au, "basename") is { Length: > 0 } ab && Str(au, "link") is { Length: > 0 } al)
            audio = new AtAudio(aid, ab, Long(au, "size") ?? 0, al);
        return new AtVideo(
            id,
            basename,
            Str(v, "filename") ?? basename,
            Int(v, "resolution"),
            Bool(v, "nc"),
            Bool(v, "subbed"),
            Bool(v, "lyrics"),
            Bool(v, "uncen"),
            Str(v, "source"),
            Str(v, "overlap"),
            Long(v, "size") ?? 0,
            link,
            audio);
    }

    /// <summary>A list field, or a connection's <c>nodes</c>.</summary>
    private static IEnumerable<JsonElement> Nodes(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p))
            return [];
        if (p.ValueKind is JsonValueKind.Object && p.TryGetProperty("nodes", out var nodes))
            p = nodes;
        return p.ValueKind is JsonValueKind.Array ? p.EnumerateArray().Where(x => x.ValueKind is JsonValueKind.Object).ToList() : [];
    }

    private static IEnumerable<JsonElement> Items(JsonElement e, string name) => Nodes(e, name);

    private static string? Str(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.String ? p.GetString() : null;

    private static int? Int(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var p))
            return null;
        if (p.ValueKind is JsonValueKind.Number && p.TryGetInt32(out var i))
            return i;
        if (p.ValueKind is JsonValueKind.String && int.TryParse(p.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s))
            return s;
        return null;
    }

    private static long? Long(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.Number && p.TryGetInt64(out var l) ? l : null;

    private static bool Bool(JsonElement e, string name)
        => e.TryGetProperty(name, out var p) && p.ValueKind is JsonValueKind.True;
}
