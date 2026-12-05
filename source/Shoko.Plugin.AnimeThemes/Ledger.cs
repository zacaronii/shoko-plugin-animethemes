// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>One file the plugin wrote.</summary>
public sealed class LedgerEntry
{
    /// <summary>Where the plugin wrote it.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Its path now, when Shoko moved it.</summary>
    public string? CurrentPath { get; set; }

    /// <summary>Its size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>The SHA-256 of what was written, lower-case hex.</summary>
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>The ED2K hash Shoko gave it, once Shoko has seen it.</summary>
    public string? Ed2k { get; set; }

    /// <summary>Shoko's video ID, once Shoko has seen it.</summary>
    public int? ShokoVideoID { get; set; }

    /// <summary>
    /// Shoko's file location ID of the plugin's own copy, once Shoko has seen
    /// it at the plugin's path. It follows the file when Shoko's renamer moves
    /// it; another location of the same video (a byte-identical copy of the
    /// user's) never has it.
    /// </summary>
    public int? ShokoFileID { get; set; }

    /// <summary>The AniDB anime.</summary>
    public int AnidbAnimeID { get; set; }

    /// <summary>The AniDB credits episode it is linked to.</summary>
    public int AnidbEpisodeID { get; set; }

    /// <summary>The slot's kind.</summary>
    public ThemeKind Kind { get; set; }

    /// <summary>The slot's number.</summary>
    public int Number { get; set; }

    /// <summary>The AnimeThemes theme slug.</summary>
    public string Slug { get; set; } = string.Empty;

    /// <summary>The AnimeThemes video ID.</summary>
    public int VideoID { get; set; }

    /// <summary>The AnimeThemes basename.</summary>
    public string Basename { get; set; } = string.Empty;

    /// <summary>Whether the video is creditless.</summary>
    public bool Creditless { get; set; }

    /// <summary>The video's source (BD, WEB).</summary>
    public string? Source { get; set; }

    /// <summary>The video's height.</summary>
    public int? Resolution { get; set; }

    /// <summary>Whether it is the audio-only file.</summary>
    public bool AudioOnly { get; set; }

    /// <summary>When it was written.</summary>
    public DateTimeOffset WrittenAt { get; set; }

    /// <summary>
    /// Whether the plugin can tell its own copy apart from yours: it knows
    /// Shoko's file location ID, or the file is still at the path the entry
    /// has. Without either (an entry from before 0.3.1 that Shoko's renamer
    /// moved) the entry is unknown: it is never taken as replaced or gone.
    /// </summary>
    /// <param name="exists">Whether a file is on disk.</param>
    public bool CanBeChecked(Func<string, bool> exists)
    {
        if (Size <= 0 || string.IsNullOrEmpty(Sha256) || string.IsNullOrEmpty(Path))
            return false;
        if (ShokoFileID is > 0)
            return true;
        return (CurrentPath is { Length: > 0 } now && exists(now)) || exists(Path);
    }
}

/// <summary>
/// The plugin's record of every file it wrote, kept as JSON in the plugin's
/// database folder. Saved after each change, through a temporary file.
/// </summary>
public sealed class ThemeLedger
{
    private readonly string? _file;

    private readonly object _lock = new();

    private List<LedgerEntry> _entries = [];

    /// <summary>A ledger kept in a file; <c>null</c> keeps it in memory (tests).</summary>
    public ThemeLedger(string? file)
    {
        _file = file;
        if (file is not null && File.Exists(file))
        {
            try
            {
                _entries = JsonSerializer.Deserialize<List<LedgerEntry>>(File.ReadAllText(file)) ?? [];
            }
            catch (JsonException)
            {
                // Keep the unreadable file aside rather than lose it.
                File.Copy(file, file + ".unreadable-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture), overwrite: false);
                _entries = [];
            }
        }
    }

    /// <summary>A copy of every entry.</summary>
    public IReadOnlyList<LedgerEntry> Entries
    {
        get
        {
            lock (_lock)
                return [.. _entries];
        }
    }

    /// <summary>Whether a path is one of the plugin's files, where it was written or where it is now.</summary>
    public bool IsPluginFile(string path)
    {
        lock (_lock)
            return _entries.Any(e => SamePath(e.Path, path) || (e.CurrentPath is not null && SamePath(e.CurrentPath, path)));
    }

    /// <summary>The entry for a path and size.</summary>
    public LedgerEntry? FindByPath(string path, long size)
    {
        lock (_lock)
            return _entries.FirstOrDefault(e => e.Size == size && (SamePath(e.Path, path) || (e.CurrentPath is not null && SamePath(e.CurrentPath, path))));
    }

    /// <summary>The entry with an ED2K hash and size.</summary>
    public LedgerEntry? FindByEd2k(string? ed2k, long size)
    {
        if (string.IsNullOrEmpty(ed2k))
            return null;
        lock (_lock)
            return _entries.FirstOrDefault(e => e.Size == size && string.Equals(e.Ed2k, ed2k, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The entry for an AniDB credits episode.</summary>
    public LedgerEntry? FindByCredit(int anidbAnimeID, int anidbEpisodeID)
    {
        lock (_lock)
            return _entries.FirstOrDefault(e => e.AnidbAnimeID == anidbAnimeID && e.AnidbEpisodeID == anidbEpisodeID);
    }

    /// <summary>The entry for a slot of an anime.</summary>
    public LedgerEntry? FindBySlot(int anidbAnimeID, CreditSlot slot)
    {
        lock (_lock)
            return _entries.FirstOrDefault(e => e.AnidbAnimeID == anidbAnimeID && e.Kind == slot.Kind && e.Number == slot.Number);
    }

    /// <summary>The entry with a Shoko file location ID.</summary>
    public LedgerEntry? FindByFileID(int shokoFileID)
    {
        lock (_lock)
            return _entries.FirstOrDefault(e => e.ShokoFileID == shokoFileID);
    }

    /// <summary>
    /// Adds an entry and saves, unless one already has its Shoko file
    /// location, its path, or its AniDB credits episode. Returns whether it was added.
    /// </summary>
    public bool TryAdd(LedgerEntry entry)
    {
        lock (_lock)
        {
            var taken = _entries.Any(e => (entry.ShokoFileID is > 0 && e.ShokoFileID == entry.ShokoFileID)
                || SamePath(e.Path, entry.Path) || (e.CurrentPath is not null && SamePath(e.CurrentPath, entry.Path))
                || (e.AnidbAnimeID == entry.AnidbAnimeID && e.AnidbEpisodeID == entry.AnidbEpisodeID));
            if (taken)
                return false;
            _entries.Add(entry);
            Save();
            return true;
        }
    }

    /// <summary>Adds an entry and saves.</summary>
    public void Add(LedgerEntry entry)
    {
        lock (_lock)
        {
            _entries.Add(entry);
            Save();
        }
    }

    /// <summary>Changes an entry and saves.</summary>
    public void Update(LedgerEntry entry, Action<LedgerEntry> change)
    {
        lock (_lock)
        {
            change(entry);
            Save();
        }
    }

    /// <summary>Removes an entry and saves.</summary>
    public void Remove(LedgerEntry entry)
    {
        lock (_lock)
        {
            _entries.Remove(entry);
            Save();
        }
    }

    private void Save()
    {
        if (_file is null)
            return;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_file)!);
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_entries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, _file, overwrite: true);
    }

    /// <summary>Whether two paths name the same file (case-sensitive, normalised separators).</summary>
    public static bool SamePath(string a, string b)
        => string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    private static string Normalize(string path)
    {
        try
        {
            return System.IO.Path.GetFullPath(path.Replace('\\', '/'));
        }
        catch (Exception)
        {
            return path;
        }
    }

    /// <summary>The SHA-256 of a file, lower-case hex.</summary>
    public static async Task<string> HashFile(string path, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexStringLower(hash);
    }
}
