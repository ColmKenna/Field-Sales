using System.Security.Claims;
using Duende.IdentityServer.Events;
using Duende.IdentityServer.Models;
using Duende.IdentityServer.Services;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Pages.Consent;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Pages.Consent;

[Trait("Category", "Unit")]
public sealed class ConsentPageTests
{
    private const string ReturnUrl = "/connect/authorize/callback?client_id=sales";
    private readonly Mock<IIdentityServerInteractionService> interaction = new(MockBehavior.Strict);
    private readonly Mock<IEventService> events = new(MockBehavior.Strict);
    private readonly IndexModel page;

    public ConsentPageTests()
    {
        page = new IndexModel(interaction.Object, events.Object);
        TestPageContextFactory.ApplyTo(page, new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "rep")], "test")));
    }

    private AuthorizationRequest SetUpRequest(string? clientName)
    {
        var request = new AuthorizationRequest
        {
            Client = new Client { ClientId = "sales", ClientName = clientName },
            ValidatedResources = new ResourceValidationResult
            {
                Resources = new Resources
                {
                    ApiScopes = [new ApiScope { Name = "orders", DisplayName = "Orders" }],
                    IdentityResources = [new IdentityResource { Name = "profile", DisplayName = "Profile" }]
                },
                ParsedScopes = [new ParsedScopeValue("orders:read"), new ParsedScopeValue("profile")]
            }
        };
        interaction.Setup(i => i.GetAuthorizationContextAsync(ReturnUrl, page.HttpContext.RequestAborted)).ReturnsAsync(request);
        return request;
    }

    [Theory]
    [InlineData(false, "https://invalid.example/")]
    [InlineData(true, "https://invalid.example/")]
    [InlineData(false, ReturnUrl)]
    [InlineData(true, ReturnUrl)]
    public async Task MissingAuthorizationContext_RedirectsToErrorWithoutRecordingConsent(bool post, string url)
    {
        interaction.Setup(i => i.GetAuthorizationContextAsync(url, page.HttpContext.RequestAborted))
            .ReturnsAsync((AuthorizationRequest?)null);

        var result = post ? await page.OnPostAsync(url, true) : await page.OnGetAsync(url);

        Assert.Equal("/Error", Assert.IsType<RedirectToPageResult>(result).PageName);
        events.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData("Field Sales", "Field Sales")]
    [InlineData(null, "sales")]
    public async Task Get_ListsApiAndIdentityScopesWithClientNameOrId(string? name, string expected)
    {
        SetUpRequest(name);

        Assert.IsType<PageResult>(await page.OnGetAsync(ReturnUrl));

        Assert.Equal(ReturnUrl, page.ReturnUrl);
        Assert.Equal(expected, page.ClientName);
        Assert.Equal([new IndexModel.ScopeViewModel("orders", "Orders"), new IndexModel.ScopeViewModel("profile", "Profile")],
            page.ScopesRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Post_RecordsTheDecisionAndRaisesTheCorrespondingEvent(bool allow)
    {
        var request = SetUpRequest("Sales");
        ConsentResponse? decision = null;
        Event? raised = null;
        var ct = page.HttpContext.RequestAborted;
        interaction.Setup(i => i.GrantConsentAsync(request, It.IsAny<ConsentResponse>(), ct, null))
            .Callback<AuthorizationRequest, ConsentResponse, CancellationToken, string?>((_, response, _, _) => decision = response)
            .Returns(Task.CompletedTask);
        events.Setup(e => e.RaiseAsync(It.IsAny<Event>(), ct))
            .Callback<Event, CancellationToken>((entry, _) => raised = entry).Returns(Task.CompletedTask);

        var result = await page.OnPostAsync(ReturnUrl, allow);

        Assert.Equal(ReturnUrl, Assert.IsType<RedirectResult>(result).Url);
        Assert.NotNull(decision);
        Assert.Equal(allow, decision.Granted);
        string[] scopes = ["orders:read", "profile"];
        if (allow)
        {
            Assert.True(decision.RememberConsent);
            Assert.Equal(scopes, decision.ScopesValuesConsented);
            var granted = Assert.IsType<ConsentGrantedEvent>(raised);
            Assert.Equal(("rep", "sales", true), (granted.SubjectId, granted.ClientId, granted.ConsentRemembered));
            Assert.Equal(scopes, granted.RequestedScopes);
            Assert.Equal(scopes, granted.GrantedScopes);
        }
        else
        {
            Assert.Equal(InteractionError.AccessDenied, decision.Error);
            var denied = Assert.IsType<ConsentDeniedEvent>(raised);
            Assert.Equal(("rep", "sales"), (denied.SubjectId, denied.ClientId));
            Assert.Equal(scopes, denied.RequestedScopes);
        }
        interaction.Verify(i => i.GrantConsentAsync(request, decision, ct, null), Times.Once);
        events.Verify(e => e.RaiseAsync(It.IsAny<Event>(), ct), Times.Once);
    }
}
