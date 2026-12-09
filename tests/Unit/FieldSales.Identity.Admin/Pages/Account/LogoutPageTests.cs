using System.Security.Claims;
using Duende.IdentityServer.Events;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using FieldSales.Identity.Data;
using FieldSales.Identity.Pages.Account;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Pages.Account;

[Trait("Category", "Unit")]

public class LogoutPageTests
{
    [Fact]
    public async Task OnPostAsync_WhenStaffFrontChannelCompletes_ReturnsToStaffEntry()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);
        var interaction = new Mock<IIdentityServerInteractionService>();
        string logoutId = "staff-logout";
        interaction.Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest("https://localhost:7203/signout-oidc",
                new LogoutMessage
                {
                    ClientId = "fieldsales-staff-web",
                    PostLogoutRedirectUri = "https://localhost:7203/signout-callback-oidc"
                }));
        LogoutModel page = new(mockSignInManager.Object, interaction.Object, new Mock<IEventService>().Object)
        {
            LogoutId = logoutId,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        Assert.IsType<PageResult>(await page.OnPostAsync());
        Assert.True(page.ReturnToStaff);
        Assert.Equal("https://localhost:7203/signout-callback-oidc", page.PostLogoutRedirectUri);
    }

    [Fact]
    public async Task OnPostAsync_WhenSignOutIFrameUrlExists_ReturnsPageResultWithIFrameUrl()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        string logoutId = "logout-123";
        string expectedIFrameUrl = "https://client.local/signout-oidc";

        mockInteraction
            .Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest(expectedIFrameUrl, (LogoutMessage?)null));

        var pageModel = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            LogoutId = logoutId,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        IActionResult result = await pageModel.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.Equal(expectedIFrameUrl, pageModel.SignOutIFrameUrl);
        Assert.False(pageModel.ShowLogoutPrompt);
    }

    [Fact]
    public async Task OnPostAsync_WhenNoSignOutIFrameUrlAndPostLogoutRedirectUriExists_RedirectsToUri()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        string logoutId = "logout-456";
        string redirectUri = "https://client.local/post-logout";

        mockInteraction
            .Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest((string?)null!, new LogoutMessage { PostLogoutRedirectUri = redirectUri }));

        var pageModel = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            LogoutId = logoutId,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        IActionResult result = await pageModel.OnPostAsync();

        RedirectResult redirect = Assert.IsType<RedirectResult>(result);
        Assert.Equal(redirectUri, redirect.Url);
    }

    [Fact]
    public async Task OnPostAsync_WhenNoIFrameAndNoRedirectUri_ReturnsPageResult()
    {
        var mockSignInManager = new Mock<SignInManager<ApplicationUser>>(
            new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
            new Mock<IHttpContextAccessor>().Object,
            new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
            null!, null!, null!, null!);

        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();

        string logoutId = "logout-789";

        mockInteraction
            .Setup(i => i.GetLogoutContextAsync(logoutId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest((string?)null!, (LogoutMessage?)null));

        var pageModel = new LogoutModel(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            LogoutId = logoutId,
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        IActionResult result = await pageModel.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.Null(pageModel.SignOutIFrameUrl);
        Assert.False(pageModel.ShowLogoutPrompt);
    }

    [Fact]
    public async Task Should_AutoSignOutAndSkipPrompt_When_OnGetReceivesShowSignoutPromptFalse()
    {
        var mockSignInManager = CreateSignInManager();
        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();
        mockInteraction
            .Setup(i => i.GetLogoutContextAsync("logout-auto", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest("https://client.local/iframe", new LogoutMessage
            {
                ClientId = "fieldsales-staff-web"
            }));
        LogoutModel pageModel = new(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            PageContext = new PageContext { HttpContext = AuthenticatedContext() }
        };

        IActionResult result = await pageModel.OnGetAsync("logout-auto");

        Assert.IsType<PageResult>(result);
        Assert.False(pageModel.ShowLogoutPrompt);
        mockEvents.Verify(e => e.RaiseAsync(It.IsAny<UserLogoutSuccessEvent>(), It.IsAny<CancellationToken>()), Times.Once);
        mockSignInManager.Verify(s => s.SignOutAsync(), Times.Once);
    }

    [Fact]
    public async Task Should_ShowLogoutPrompt_When_OnGetIsCalledByAuthenticatedUser()
    {
        var mockSignInManager = CreateSignInManager();
        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        mockInteraction
            .Setup(i => i.GetLogoutContextAsync("logout-prompt", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest("https://client.local/iframe", new LogoutMessage()));
        LogoutModel pageModel = new(mockSignInManager.Object, mockInteraction.Object, new Mock<IEventService>().Object)
        {
            PageContext = new PageContext { HttpContext = AuthenticatedContext() }
        };

        IActionResult result = await pageModel.OnGetAsync("logout-prompt");

        Assert.IsType<PageResult>(result);
        Assert.True(pageModel.ShowLogoutPrompt);
        mockSignInManager.Verify(s => s.SignOutAsync(), Times.Never);
    }

    [Fact]
    public async Task Should_HideLogoutPrompt_When_OnGetIsCalledByUnauthenticatedUser()
    {
        var mockSignInManager = CreateSignInManager();
        LogoutModel pageModel = new(
            mockSignInManager.Object,
            new Mock<IIdentityServerInteractionService>().Object,
            new Mock<IEventService>().Object)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() }
        };

        IActionResult result = await pageModel.OnGetAsync(null);

        Assert.IsType<PageResult>(result);
        Assert.False(pageModel.ShowLogoutPrompt);
    }

    [Fact]
    public async Task Should_RaiseLogoutEventAndSignOut_When_OnPostIsCalledByAuthenticatedUser()
    {
        var mockSignInManager = CreateSignInManager();
        var mockInteraction = new Mock<IIdentityServerInteractionService>();
        var mockEvents = new Mock<IEventService>();
        mockInteraction
            .Setup(i => i.GetLogoutContextAsync("logout-other", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LogoutRequest("https://client.local/iframe", new LogoutMessage { ClientId = "other-client" }));
        LogoutModel pageModel = new(mockSignInManager.Object, mockInteraction.Object, mockEvents.Object)
        {
            LogoutId = "logout-other",
            PageContext = new PageContext { HttpContext = AuthenticatedContext() }
        };

        IActionResult result = await pageModel.OnPostAsync();

        Assert.IsType<PageResult>(result);
        Assert.False(pageModel.ReturnToStaff);
        mockEvents.Verify(e => e.RaiseAsync(
            It.Is<UserLogoutSuccessEvent>(evt => evt.SubjectId == "user-1"),
            It.IsAny<CancellationToken>()), Times.Once);
        mockSignInManager.Verify(s => s.SignOutAsync(), Times.Once);
    }

    private static Mock<SignInManager<ApplicationUser>> CreateSignInManager() => new(
        new Mock<UserManager<ApplicationUser>>(
            new Mock<IUserStore<ApplicationUser>>().Object, null!, null!, null!, null!, null!, null!, null!, null!).Object,
        new Mock<IHttpContextAccessor>().Object,
        new Mock<IUserClaimsPrincipalFactory<ApplicationUser>>().Object,
        null!, null!, null!, null!);

    private static DefaultHttpContext AuthenticatedContext() => new()
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim("sub", "user-1"),
            new Claim("name", "Alice")
        ], "Cookies"))
    };
}
