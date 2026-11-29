// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>The last scan, as kept on disk so the page still shows it after Shoko restarts.</summary>
public sealed class ScanRecord
{
    /// <summary>When the scan started.</summary>
    public DateTimeOffset? StartedAt { get; set; }

    /// <summary>When it ended; null while it runs (or when Shoko stopped during it).</summary>
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>When this record was saved.</summary>
    public DateTimeOffset SavedAt { get; set; }

    /// <summary>Whether it only listed.</summary>
    public bool DryRun { get; set; }

    /// <summary>A <see cref="ScanEnd"/> value; Running when Shoko stopped during it.</summary>
    public string End { get; set; } = ScanEnd.Done;

    /// <summary>How it ended, in words.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>
    /// When the last batch of files went into the drop folder, from any scan:
    /// the pace counts from it, so stopping and scanning again (or a restart)
    /// does not skip the wait.
    /// </summary>
    public DateTimeOffset? LastBatchAt { get; set; }

    /// <summary>The per-series report.</summary>
    public List<SeriesPlan> Report { get; set; } = [];
}

/// <summary>Keeps the last scan as JSON in the plugin's data folder, written through a temporary file.</summary>
public sealed class ScanStore(string? file)
{
    private readonly object _lock = new();

    /// <summary>The saved scan, or null when there is none (or it cannot be read).</summary>
    public ScanRecord? Load()
    {
        if (file is null || !File.Exists(file))
            return null;
        try
        {
            lock (_lock)
                return JsonSerializer.Deserialize<ScanRecord>(File.ReadAllText(file));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Saves the scan, replacing the last one.</summary>
    public void Save(ScanRecord record)
    {
        if (file is null)
            return;
        lock (_lock)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(record));
            File.Move(temp, file, overwrite: true);
        }
    }
}
