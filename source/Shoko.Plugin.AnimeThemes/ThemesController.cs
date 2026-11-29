// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Shoko.Abstractions.Config;
using Shoko.Abstractions.User;
using Shoko.Abstractions.User.Services;

namespace Shoko.Plugin.AnimeThemes;

/// <summary>
/// The page's API, for Shoko admins (Shoko's API key, as a header or query
/// parameter).
/// </summary>
[ApiController]
[Authorize]
[Route("api/plugin/animethemes")]
public class ThemesController(ThemesService service, ILibrary library, IUserService users, ConfigurationProvider<AnimeThemesConfiguration> configuration, ILogger<ThemesController> logger) : ControllerBase
{
    /// <summary>The settings, the drop folders and the current or last run with its report.</summary>
    [HttpGet("status")]
    public ActionResult<PageState> GetStatus()
    {
        if (Refuse() is { } refused)
            return refused;
        IReadOnlyList<DropFolder> folders;
        try
        {
            folders = library.GetDropFolders();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "AnimeThemes: unable to list the drop folders.");
            folders = [];
        }

        var config = configuration.Load();
        return new PageState(config, folders, service.Status, library.IsAllowedExtension("x.webm"), library.IsAllowedExtension("x.ogg"));
    }

    /// <summary>Saves the settings.</summary>
    [HttpPut("settings")]
    public ActionResult SaveSettings([FromBody] AnimeThemesConfiguration body)
    {
        if (Refuse() is { } refused)
            return refused;
        var config = configuration.Load(copy: true);
        config.Enabled = body.Enabled;
        config.DryRun = body.DryRun;
        config.IncludeOpenings = body.IncludeOpenings;
        config.IncludeEndings = body.IncludeEndings;
        config.IncludeInserts = body.IncludeInserts;
        config.MaxResolution = body.MaxResolution;
        config.CreditlessOnly = body.CreditlessOnly;
        config.SkipNsfw = body.SkipNsfw;
        config.SkipSpoilers = body.SkipSpoilers;
        config.AudioOnly = body.AudioOnly;
        config.IncludeAnidbIDs = body.IncludeAnidbIDs ?? [];
        config.ExcludeAnidbIDs = body.ExcludeAnidbIDs ?? [];
        config.DropFolderID = Math.Max(0, body.DropFolderID);
        config.LocalCollectionPath = body.LocalCollectionPath;
        config.MaxFetchesPerScan = body.MaxFetchesPerScan;
        config.SecondsBetweenDownloads = body.SecondsBetweenDownloads;
        config.Normalize();
        if (!configuration.Save(config))
            return BadRequest(new PageError("Shoko refused to save the settings."));
        return NoContent();
    }

    /// <summary>Starts a scan (a dry run unless enabled and dry run is off, or <paramref name="dryRun"/> is set).</summary>
    [HttpPost("scan")]
    public ActionResult Scan([FromQuery] bool dryRun = false)
    {
        if (Refuse() is { } refused)
            return refused;
        return service.StartScan(dryRun) ? Accepted() : Conflict(new PageError("A scan or undo is already running."));
    }

    /// <summary>The files the last scan's plan still needs, with sizes and totals.</summary>
    [HttpGet("needed-files")]
    public ActionResult<NeededFilesList> NeededFilesJson()
    {
        if (Refuse() is { } refused)
            return refused;
        Response.Headers.CacheControl = "no-store";
        return NeededFiles.From(service.Status);
    }

    /// <summary>The files the last scan's plan still needs: one AnimeThemes file name per line, as a download.</summary>
    [HttpGet("needed-files.txt")]
    public ActionResult NeededFilesText() => NeededFilesDownload("needed-files.txt", NeededFiles.Text);

    /// <summary>The same as tab-separated values with sizes: name, size, anidb, slug, series.</summary>
    [HttpGet("needed-files.tsv")]
    public ActionResult NeededFilesTsv() => NeededFilesDownload("needed-files.tsv", NeededFiles.Tsv);

    private ActionResult NeededFilesDownload(string name, Func<IReadOnlyList<NeededFile>, string> format)
    {
        if (Refuse() is { } refused)
            return refused;
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        var list = NeededFiles.From(service.Status);
        if (!list.Scanned)
            return Conflict(new PageError("No scan yet: run a scan (a dry run is enough), then ask again."));
        Response.Headers.ContentDisposition = $"attachment; filename=\"animethemes-{name}\"";
        var type = name.EndsWith(".tsv", StringComparison.Ordinal) ? "text/tab-separated-values; charset=utf-8" : "text/plain; charset=utf-8";
        return Content(format(list.Files), type);
    }

    /// <summary>Stops the running scan or undo after its current step.</summary>
    [HttpPost("stop")]
    public ActionResult Stop()
    {
        if (Refuse() is { } refused)
            return refused;
        service.Stop();
        return NoContent();
    }

    /// <summary>Removes every file the plugin wrote that is unchanged.</summary>
    [HttpPost("undo")]
    public ActionResult Undo()
    {
        if (Refuse() is { } refused)
            return refused;
        return service.StartUndo() ? Accepted() : Conflict(new PageError("A scan or undo is already running."));
    }

    /// <summary>The files the plugin wrote.</summary>
    [HttpGet("files")]
    public ActionResult<IReadOnlyList<LedgerEntry>> Files()
    {
        if (Refuse() is { } refused)
            return refused;
        return service.Ledger.Entries.OrderByDescending(e => e.WrittenAt).ToList();
    }

    private ActionResult? Refuse()
    {
        if (!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) || id <= 0 || users.GetUserByID(id) is not IUser user)
            return Unauthorized();
        return user.IsAdmin ? null : Forbid();
    }
}

/// <summary>What the page shows.</summary>
/// <param name="Settings">The settings.</param>
/// <param name="DropFolders">Shoko's drop source folders.</param>
/// <param name="Run">The current or last run.</param>
/// <param name="WebmAllowed">Whether Shoko imports .webm files.</param>
/// <param name="OggAllowed">Whether Shoko imports .ogg files.</param>
public sealed record PageState(AnimeThemesConfiguration Settings, IReadOnlyList<DropFolder> DropFolders, RunStatus Run, bool WebmAllowed, bool OggAllowed);

/// <summary>Why a request was refused.</summary>
public sealed record PageError(string Message);

/// <summary>The page itself; it signs in with the Web UI's stored API key.</summary>
[ApiController]
[AllowAnonymous]
[Route("plugin/animethemes")]
public class ThemesPageController : ControllerBase
{
    /// <summary>The page.</summary>
    [HttpGet("page")]
    public ContentResult Page()
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Content-Security-Policy"] = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; connect-src 'self'; frame-ancestors 'self'; base-uri 'none'; form-action 'none'";
        return Content(ThemesPage.Html, "text/html; charset=utf-8");
    }
}
