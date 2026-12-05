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
public class ThemesController(ThemesService service, ILibrary library, IUserService users, ConfigurationProvider<AnimeThemesConfiguration> configuration, DownloadTokens tokens, ILogger<ThemesController> logger) : ControllerBase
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
        config.ImportPace = body.ImportPace;
        config.BatchUnit = body.BatchUnit;
        config.BatchSize = body.BatchSize;
        config.BatchMinutes = body.BatchMinutes;
        config.SecondsBetweenDownloads = body.SecondsBetweenDownloads;
        config.Normalize();
        if (!configuration.Save(config))
            return BadRequest(new PageError("Shoko refused to save the settings."));
        return NoContent();
    }

    /// <summary>Starts a scan (a dry run unless enabled and dry run is off, or <paramref name="dryRun"/> is set).</summary>
    /// <param name="dryRun">Only plan, whatever the settings say.</param>
    /// <param name="confirmRemovals">
    /// The number of removals the last scan held back, confirmed by the
    /// admin: this scan may remove up to that many of the plugin's copies at
    /// once. 0 keeps the guard.
    /// </param>
    [HttpPost("scan")]
    public ActionResult Scan([FromQuery] bool dryRun = false, [FromQuery] int confirmRemovals = 0)
    {
        if (Refuse() is { } refused)
            return refused;
        return service.StartScan(dryRun, Math.Max(0, confirmRemovals)) ? Accepted() : Conflict(new PageError("A scan or undo is already running."));
    }

    /// <summary>
    /// Rebuilds the ledger from Shoko: restores the records of the plugin's
    /// files Shoko still knows, so undo covers them again. A dry run unless
    /// <paramref name="dryRun"/> is false; the result is in status (Run.Rebuild).
    /// </summary>
    /// <param name="dryRun">Only list what it would restore (the default).</param>
    [HttpPost("rebuild")]
    public ActionResult Rebuild([FromQuery] bool dryRun = true)
    {
        if (Refuse() is { } refused)
            return refused;
        return service.StartRebuild(dryRun) ? Accepted() : Conflict(new PageError("A scan, undo or rebuild is already running."));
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
    public ActionResult NeededFilesText() => Refuse() ?? NeededFilesDownload("txt");

    /// <summary>The same as tab-separated values with sizes: name, size, anidb, slug, series.</summary>
    [HttpGet("needed-files.tsv")]
    public ActionResult NeededFilesTsv() => Refuse() ?? NeededFilesDownload("tsv");

    /// <summary>
    /// A single-use token, valid for a minute, for the page's download link
    /// (a plain link cannot send the API key header, and the key never goes
    /// in a URL).
    /// </summary>
    /// <param name="format">txt or tsv.</param>
    [HttpPost("needed-files/token")]
    public ActionResult<DownloadToken> NeededFilesToken([FromQuery] string format = "txt")
    {
        if (Refuse() is { } refused)
            return refused;
        if (format is not ("txt" or "tsv"))
            return BadRequest(new PageError("The format is txt or tsv."));
        Response.Headers.CacheControl = "no-store";
        return new DownloadToken(tokens.Issue(UserID()!.Value, format), (int)DownloadTokens.Lifetime.TotalSeconds);
    }

    /// <summary>Downloads the needed-files list with a token from <see cref="NeededFilesToken"/>; the token works once.</summary>
    /// <param name="token">The token.</param>
    [AllowAnonymous]
    [HttpGet("needed-files/download")]
    public ActionResult NeededFilesByToken([FromQuery] string? token)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["Referrer-Policy"] = "no-referrer";
        if (tokens.Redeem(token) is not { } grant || users.GetUserByID(grant.UserID) is not { IsAdmin: true })
        {
            return new ContentResult
            {
                StatusCode = StatusCodes.Status410Gone,
                ContentType = "text/plain; charset=utf-8",
                Content = "This download link has expired or was already used. Press Export the files I need again.",
            };
        }

        return NeededFilesDownload(grant.What);
    }

    private ActionResult NeededFilesDownload(string format)
    {
        Response.Headers.CacheControl = "no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        var list = NeededFiles.From(service.Status);
        if (!list.Scanned)
            return Conflict(new PageError("No scan yet: run a scan (a dry run is enough), then ask again."));
        Response.Headers.ContentDisposition = $"attachment; filename=\"animethemes-needed-files.{format}\"";
        var tsv = format is "tsv";
        return Content(tsv ? NeededFiles.Tsv(list.Files) : NeededFiles.Text(list.Files), tsv ? "text/tab-separated-values; charset=utf-8" : "text/plain; charset=utf-8");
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

    private int? UserID() => int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id > 0 ? id : null;

    private ActionResult? Refuse()
    {
        if (UserID() is not { } id || users.GetUserByID(id) is not IUser user)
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

/// <summary>A download token for the page's link.</summary>
/// <param name="Token">The token, for needed-files/download?token=.</param>
/// <param name="ExpiresIn">Seconds it stays valid.</param>
public sealed record DownloadToken(string Token, int ExpiresIn);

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
