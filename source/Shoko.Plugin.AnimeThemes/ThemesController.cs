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

    /// <summary>Starts a scan (a dry run unless enabled and dry run is off).</summary>
    [HttpPost("scan")]
    public ActionResult Scan()
    {
        if (Refuse() is { } refused)
            return refused;
        return service.StartScan() ? Accepted() : Conflict(new PageError("A scan or undo is already running."));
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
