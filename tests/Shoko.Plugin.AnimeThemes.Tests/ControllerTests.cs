// SPDX-License-Identifier: GPL-3.0-only
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Shoko.Abstractions.User;
using Shoko.Abstractions.User.Services;

namespace Shoko.Plugin.AnimeThemes.Tests;

/// <summary>The page's API is for Shoko admins only.</summary>
public class ControllerTests
{
    private static ThemesController Controller(Harness h, DownloadTokens tokens, bool admin)
    {
        var user = new Mock<IUser>();
        user.SetupGet(u => u.IsAdmin).Returns(admin);
        var users = new Mock<IUserService>();
        users.Setup(u => u.GetUserByID(5)).Returns(user.Object);
        // The settings store is never reached for a refused request.
        return new ThemesController(h.Service, h.Library, users.Object, null!, tokens, NullLogger<ThemesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "5")], "test")),
                },
            },
        };
    }

    [Fact]
    public void ANonAdminIsRefusedScanUndoSettingsAndTheDownloadToken()
    {
        using var h = new Harness();
        var tokens = new DownloadTokens(TimeProvider.System);
        var controller = Controller(h, tokens, admin: false);

        Assert.IsType<ForbidResult>(controller.Scan());
        Assert.IsType<ForbidResult>(controller.Scan(dryRun: true));
        Assert.IsType<ForbidResult>(controller.Scan(confirmRemovals: 50));
        Assert.IsType<ForbidResult>(controller.Undo());
        Assert.IsType<ForbidResult>(controller.Rebuild());
        Assert.IsType<ForbidResult>(controller.Rebuild(dryRun: false));
        Assert.IsType<ForbidResult>(controller.SaveSettings(new AnimeThemesConfiguration { Enabled = true, DryRun = false }));
        Assert.IsType<ForbidResult>(controller.NeededFilesToken("txt").Result);

        Assert.Equal("Idle", h.Service.Status.State);
        Assert.Null(h.Service.Status.Kind);
        Assert.Empty(h.Api.Requests);
    }

    [Fact]
    public void ATokenIssuedToANonAdminDownloadsNothing()
    {
        using var h = new Harness();
        var tokens = new DownloadTokens(TimeProvider.System);
        var controller = Controller(h, tokens, admin: false);

        var result = controller.NeededFilesByToken(tokens.Issue(5, "txt"));

        Assert.Equal(StatusCodes.Status410Gone, Assert.IsType<ContentResult>(result).StatusCode);
    }

    [Fact]
    public async Task AnAdminsRebuildIsADryRunUnlessAskedOtherwise()
    {
        using var h = new Harness();
        var controller = Controller(h, new DownloadTokens(TimeProvider.System), admin: true);

        Assert.IsType<AcceptedResult>(controller.Rebuild());
        await h.Service.Running;

        Assert.Equal("Rebuild", h.Service.Status.Kind);
        Assert.True(h.Service.Status.Rebuild!.DryRun);
    }

    [Fact]
    public void ThePageHasTheRebuildAndConfirmButtons()
    {
        Assert.Contains("/rebuild?dryRun=true", ThemesPage.Html);
        Assert.Contains("/rebuild?dryRun=false", ThemesPage.Html);
        Assert.Contains("/scan?confirmRemovals=", ThemesPage.Html);
    }
}
