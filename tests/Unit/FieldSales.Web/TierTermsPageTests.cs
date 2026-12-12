using System.Net;
using FieldSales.Web.Pages.HeadOffice.Tiers;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]
public sealed class TierTermsPageTests
{
    private readonly Guid id = Guid.NewGuid();

    private static DetailModel Page(StaffApiTestHost host) => new(new(host.Http, host.HttpContextAccessor))
    {
        PageContext = new PageContext { HttpContext = host.HttpContextAccessor.HttpContext! },
        Terms = new() { Name = "Wholesale", PercentOff = 12 }
    };

    private HttpResponseMessage ExistingTier() =>
        PageApiHandler.Json(new PriceTierDetails(id, "Original", 5, [], PriceTierShapes.Percentage));

    [Fact]
    public async Task ValidTerms_IgnoreUnrelatedOverrideErrorsAndRedirectToTheEditedTier()
    {
        using var handler = new PageApiHandler(request =>
        {
            Assert.EndsWith($"/{id}", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.NoContent);
        });
        using var host = new StaffApiTestHost(handler);
        var page = Page(host);
        page.ModelState.AddModelError("Override.Value", "Not a number.");

        var result = Assert.IsType<RedirectToPageResult>(await page.OnPostTermsAsync(id));

        Assert.Equal("Detail", result.PageName);
        Assert.Equal(id, result.RouteValues!["id"]);
        Assert.Equal([HttpMethod.Put], handler.Methods);
    }

    [Fact]
    public async Task BindingError_ReloadsStoredTierWithoutSavingOrReplacingTheInput()
    {
        using var handler = new PageApiHandler(_ => ExistingTier());
        using var host = new StaffApiTestHost(handler);
        var page = Page(host);
        page.ModelState.AddModelError("Terms.PercentOff", "Not a number.");

        Assert.IsType<PageResult>(await page.OnPostTermsAsync(id));

        Assert.Equal([HttpMethod.Get], handler.Methods);
        Assert.Equal("Wholesale", page.Terms!.Name);
        Assert.Equal("Original", page.Tier.Name);
        Assert.False(page.ModelState.IsValid);
    }

    [Fact]
    public async Task MissingTerms_AttachesApiErrorsToTheTermsFormAndReloadsTheTier()
    {
        using var handler = new PageApiHandler(request => request.Method == HttpMethod.Get
            ? ExistingTier()
            : PageApiHandler.Json(new { Errors = new Dictionary<string, string[]> { ["Name"] = ["Enter a name."] } },
                HttpStatusCode.BadRequest));
        using var host = new StaffApiTestHost(handler);
        var page = Page(host);
        page.Terms = null;

        Assert.IsType<PageResult>(await page.OnPostTermsAsync(id));

        Assert.Equal([HttpMethod.Put, HttpMethod.Get], handler.Methods);
        Assert.Null(page.Terms!.Name);
        Assert.Equal("Enter a name.", Assert.Single(page.ModelState["Terms.Name"]!.Errors).ErrorMessage);
        Assert.Equal("Original", page.Tier.Name);
    }

    [Theory]
    [InlineData(HttpStatusCode.NoContent)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task RemoveOverride_RedirectsWhenRemovedOrAlreadyMissing(HttpStatusCode status)
    {
        Guid productId = Guid.NewGuid();
        using var handler = new PageApiHandler(request =>
        {
            Assert.EndsWith($"/{id}/overrides/{productId}", request.RequestUri!.AbsolutePath);
            return new(status);
        });
        using var host = new StaffApiTestHost(handler);

        var result = Assert.IsType<RedirectToPageResult>(await Page(host).OnPostRemoveAsync(id, productId));

        Assert.Equal("Detail", result.PageName);
        Assert.Equal(id, result.RouteValues!["id"]);
        Assert.Equal([HttpMethod.Delete], handler.Methods);
    }

    [Fact]
    public async Task RemoveOverride_ApiFailureReturnsServiceUnavailable()
    {
        using var handler = new PageApiHandler(_ => new(HttpStatusCode.InternalServerError));
        using var host = new StaffApiTestHost(handler);

        var result = await Page(host).OnPostRemoveAsync(id, Guid.NewGuid());

        Assert.Equal(503, Assert.IsType<StatusCodeResult>(result).StatusCode);
        Assert.Equal([HttpMethod.Delete], handler.Methods);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, 404)]
    [InlineData(HttpStatusCode.InternalServerError, 503)]
    public async Task FailedSave_ReturnsThePageStatusWithoutReloading(HttpStatusCode status, int expected)
    {
        using var handler = new PageApiHandler(_ => new(status));
        using var host = new StaffApiTestHost(handler);

        var result = await Page(host).OnPostTermsAsync(id);

        Assert.Equal(expected, Assert.IsAssignableFrom<StatusCodeResult>(result).StatusCode);
        Assert.Equal([HttpMethod.Put], handler.Methods);
    }
}
