using System.Net;
using AngleSharp;
using AngleSharp.Dom;
using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Services.Users;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace FieldSales.Identity.Admin.Tests.Users;

[Trait("Category", "Integration")]
public sealed class UsersDetailsAccessibilityTests : IDisposable
{
    private readonly List<IDisposable> _disposables = new();

    public void Dispose()
    {
        foreach (IDisposable disposable in _disposables) disposable.Dispose();
    }

    private HttpClient CreateClient(IUserDetailsService userDetailsService)
    {
        var baseFactory = new AdminWebFactory();
        _disposables.Add(baseFactory);

        WebApplicationFactory<Program> factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureTestServices(services => { services.AddSingleton(userDetailsService); });
        });
        _disposables.Add(factory);

        return factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = true
        });
    }

    private static UserDetailsModel SampleUser() => new()
    {
        Id = "test-user",
        UserName = "jane.doe",
        Email = "jane.doe@example.com",
        FullName = "Jane Doe",
        IsLockedOut = false,
        AssignedRoles = new List<string> { "SysAdmin", "Auditor" },
        AllRoles = new List<string> { "SysAdmin", "Auditor", "Support" },
        Claims = new List<UserClaimSummary>
        {
            new() { Type = "dept", Value = "Engineering" },
            new() { Type = "region", Value = "West" }
        },
        PersistedGrantCount = 2,
        IsCurrentUser = false
    };

    private static IUserDetailsService MockService(
        RoleChangeResult? roleResult = null,
        ClaimChangeResult? claimResult = null)
    {
        var mock = new Mock<IUserDetailsService>();
        mock.Setup(s => s.GetUserDetailsAsync(It.IsAny<UserActionContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SampleUser());
        mock.Setup(s => s.AddRoleAsync(It.IsAny<UserId>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(roleResult ?? RoleChangeResult.Succeeded());
        mock.Setup(s => s.AddClaimAsync(It.IsAny<UserId>(), It.IsAny<UserClaim>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(claimResult ?? ClaimChangeResult.Succeeded());
        return mock.Object;
    }

    private static async Task<IDocument> GetDocumentAsync(HttpResponseMessage response)
    {
        string content = await response.Content.ReadAsStringAsync();
        IBrowsingContext context = BrowsingContext.New(AngleSharp.Configuration.Default);
        return await context.OpenAsync(req => req.Content(content));
    }

    private static async Task<(string Token, string Cookie)> ExtractAntiForgeryTokenAndCookieAsync(
        HttpClient httpClient, string pageUrl)
    {
        HttpResponseMessage response = await httpClient.GetAsync(pageUrl);
        IDocument document = await GetDocumentAsync(response);

        string token = document.QuerySelector("input[name='__RequestVerificationToken']")!
            .GetAttribute("value")!;
        string cookie = response.Headers.GetValues("Set-Cookie")
            .First(value => value.StartsWith(".AspNetCore.Antiforgery"))
            .Split(';')[0];

        return (token, cookie);
    }

    [Fact]
    public async Task Get_RendersPersistentLabelsPerItemRemoveNamesAndClaimHelpAssociation()
    {
        HttpClient httpClient = CreateClient(MockService());

        HttpResponseMessage response = await httpClient.GetAsync("/Admin/Users/Details?id=test-user&tab=claims");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        IDocument document = await GetDocumentAsync(response);

        IElement? claimTypeLabel = document.QuerySelector("label[for='ClaimType']");
        Assert.NotNull(claimTypeLabel);
        Assert.DoesNotContain("visually-hidden", claimTypeLabel!.ClassName ?? string.Empty);

        IElement? claimValueLabel = document.QuerySelector("label[for='ClaimValue']");
        Assert.NotNull(claimValueLabel);
        Assert.DoesNotContain("visually-hidden", claimValueLabel!.ClassName ?? string.Empty);

        IElement? claimTypeInput = document.QuerySelector("input[name='ClaimType']");
        Assert.NotNull(claimTypeInput);
        Assert.Equal("claim-type-help", claimTypeInput!.GetAttribute("aria-describedby"));
        Assert.NotNull(document.GetElementById("claim-type-help"));

        IElement? deleteLabel = document.QuerySelector("label[for='deleteConfirmInput']");
        Assert.NotNull(deleteLabel);
        Assert.DoesNotContain("visually-hidden", deleteLabel!.ClassName ?? string.Empty);

        IElement? deleteDesc = document.GetElementById("delete-user-desc");
        Assert.NotNull(deleteDesc);
        Assert.Contains("DELETE", deleteDesc!.TextContent);

        IElement[] roleRemoveButtons = document.QuerySelectorAll("button[data-action='remove-role']").ToArray();
        Assert.Equal(2, roleRemoveButtons.Length);
        Assert.Equal("Remove role SysAdmin", roleRemoveButtons[0].GetAttribute("aria-label"));
        Assert.Equal("Remove role Auditor", roleRemoveButtons[1].GetAttribute("aria-label"));

        IElement[] claimRemoveButtons = document.QuerySelectorAll("button[data-action='remove-claim']").ToArray();
        Assert.Equal(2, claimRemoveButtons.Length);
        Assert.Equal("Remove claim dept", claimRemoveButtons[0].GetAttribute("aria-label"));
        Assert.Equal("Remove claim region", claimRemoveButtons[1].GetAttribute("aria-label"));
    }

    [Fact]
    public async Task InvalidSubmissions_RenderAriaInvalidAndMatchingErrorLinks_ViaAccessibleForms()
    {
        HttpClient httpClient = CreateClient(MockService(
            roleResult: RoleChangeResult.Failed("Select a valid role."),
            claimResult: ClaimChangeResult.Failed("'role' is a reserved claim type and cannot be assigned here.")));

        // 1. Invalid AddRole
        (string roleToken, string antiforgeryCookie) =
            await ExtractAntiForgeryTokenAndCookieAsync(httpClient, "/Admin/Users/Details?id=test-user&tab=roles");
        var roleRequest = new HttpRequestMessage(HttpMethod.Post, "/Admin/Users/Details?id=test-user&handler=AddRole");
        roleRequest.Headers.Add("Cookie", antiforgeryCookie);
        roleRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["Role"] = string.Empty,
            ["__RequestVerificationToken"] = roleToken
        });
        HttpResponseMessage roleResponse = await httpClient.SendAsync(roleRequest);
        Assert.Equal(HttpStatusCode.OK, roleResponse.StatusCode);
        IDocument roleDoc = await GetDocumentAsync(roleResponse);

        IElement roleSelect = roleDoc.QuerySelector("select[name='Role']")!;
        Assert.Equal("true", roleSelect.GetAttribute("aria-invalid"));
        Assert.Equal("Role-error", roleSelect.GetAttribute("aria-describedby"));
        IElement? roleError = roleDoc.GetElementById("Role-error");
        Assert.NotNull(roleError);
        Assert.Contains("Select a valid role.", roleError!.TextContent);

        // 2. Invalid AddClaim
        string claimToken = roleDoc.QuerySelector("input[name='__RequestVerificationToken']")!.GetAttribute("value")!;
        var claimRequest = new HttpRequestMessage(HttpMethod.Post, "/Admin/Users/Details?id=test-user&handler=AddClaim");
        claimRequest.Headers.Add("Cookie", antiforgeryCookie);
        claimRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["ClaimType"] = "role",
            ["ClaimValue"] = "SysAdmin",
            ["__RequestVerificationToken"] = claimToken
        });
        HttpResponseMessage claimResponse = await httpClient.SendAsync(claimRequest);
        Assert.Equal(HttpStatusCode.OK, claimResponse.StatusCode);
        IDocument claimDoc = await GetDocumentAsync(claimResponse);

        IElement claimInput = claimDoc.QuerySelector("input[name='ClaimType']")!;
        Assert.Equal("true", claimInput.GetAttribute("aria-invalid"));
        Assert.Equal("claim-type-help ClaimType-error", claimInput.GetAttribute("aria-describedby"));
        IElement? claimError = claimDoc.GetElementById("ClaimType-error");
        Assert.NotNull(claimError);
        Assert.Contains("reserved claim type", claimError!.TextContent);

        // 3. Invalid DeleteConfirmation
        string deleteToken = claimDoc.QuerySelector("input[name='__RequestVerificationToken']")!.GetAttribute("value")!;
        var deleteRequest = new HttpRequestMessage(HttpMethod.Post, "/Admin/Users/Details?id=test-user&handler=Delete");
        deleteRequest.Headers.Add("Cookie", antiforgeryCookie);
        deleteRequest.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["DeleteConfirmation"] = "nope",
            ["__RequestVerificationToken"] = deleteToken
        });
        HttpResponseMessage deleteResponse = await httpClient.SendAsync(deleteRequest);
        Assert.Equal(HttpStatusCode.OK, deleteResponse.StatusCode);
        IDocument deleteDoc = await GetDocumentAsync(deleteResponse);

        IElement deleteInput = deleteDoc.GetElementById("deleteConfirmInput")!;
        Assert.Equal("true", deleteInput.GetAttribute("aria-invalid"));
        Assert.Equal("delete-user-desc DeleteConfirmation-error", deleteInput.GetAttribute("aria-describedby"));
        IElement? deleteError = deleteDoc.GetElementById("DeleteConfirmation-error");
        Assert.NotNull(deleteError);
        Assert.Contains("DELETE", deleteError!.TextContent);
    }
}
