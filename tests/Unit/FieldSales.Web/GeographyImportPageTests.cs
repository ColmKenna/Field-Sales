using System.Net;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Pages.HeadOffice.Geography;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]
public sealed class GeographyImportPageTests
{
    private static IndexModel Page(StaffApiTestHost host, Stream? upload) => new(host.CreateDirectoryClient())
    {
        PageContext = new PageContext { HttpContext = host.HttpContextAccessor.HttpContext! },
        Upload = upload is null ? null : new FormFile(upload, 0, upload.Length, "Upload", "geography.csv"),
        ShowArchived = true
    };

    private static HttpResponseMessage Regions() =>
        PageApiHandler.Json(new GeographyPage("regions", null, [], [], ShowArchived: true));

    [Theory]
    [InlineData(null, "Choose a CSV file.")]
    [InlineData(0, "Choose a CSV file.")]
    [InlineData(GeographyImportLimits.MaximumBytes + 1, "The CSV file must be 1 MiB or smaller.")]
    public async Task InvalidUpload_ShowsTheFieldErrorWithoutImporting(int? length, string message)
    {
        using var handler = new PageApiHandler(_ => Regions());
        using var host = new StaffApiTestHost(handler);
        using var stream = length is int bytes ? new MemoryStream(new byte[bytes]) : null;
        var page = Page(host, stream);

        Assert.IsType<PageResult>(await page.OnPostImportAsync());

        Assert.Equal(message, Assert.Single(page.ModelState["Upload"]!.Errors).ErrorMessage);
        Assert.Equal([HttpMethod.Get], handler.Methods);
    }

    [Fact]
    public async Task BindingError_KeepsTheExistingMessageWithoutAddingAnUploadError()
    {
        using var handler = new PageApiHandler(_ => Regions());
        using var host = new StaffApiTestHost(handler);
        var page = Page(host, null);
        page.ModelState.AddModelError("Upload", "Cannot read file.");

        Assert.IsType<PageResult>(await page.OnPostImportAsync());

        Assert.Equal("Cannot read file.", Assert.Single(page.ModelState["Upload"]!.Errors).ErrorMessage);
        Assert.Equal([HttpMethod.Get], handler.Methods);
    }

    [Fact]
    public async Task InvalidRegion_StopsBeforeLoadingThePage()
    {
        using var handler = new PageApiHandler(_ => Regions());
        using var host = new StaffApiTestHost(handler);
        var page = Page(host, null);
        page.ModelState.AddModelError("RegionId", "Invalid region.");

        Assert.IsType<BadRequestResult>(await page.OnPostImportAsync());
        Assert.Empty(handler.Methods);
    }

    [Theory]
    [InlineData(1, 0, "1 town was already present.")]
    [InlineData(2, 1, "2 towns were already present. Updated coordinates for 1 town.")]
    public async Task MaximumSizeUpload_RedirectsWithTheImportSummary(int existing, int updated, string ending)
    {
        using var handler = new PageApiHandler(request =>
        {
            if (request.Method == HttpMethod.Get) return Regions();
            Assert.Equal("text/csv", request.Content!.Headers.ContentType!.MediaType);
            Assert.Equal(GeographyImportLimits.MaximumBytes, request.Content.Headers.ContentLength);
            return PageApiHandler.Json(new GeographyImportResult(1, 2, 3, existing, updated));
        });
        using var host = new StaffApiTestHost(handler);
        using var stream = new MemoryStream(new byte[GeographyImportLimits.MaximumBytes]);
        var page = Page(host, stream);

        var redirect = Assert.IsType<RedirectToPageResult>(await page.OnPostImportAsync());

        Assert.Equal(true, redirect.RouteValues!["ShowArchived"]);
        Assert.Equal($"Added 1 region, 2 counties and 3 towns. {ending}", page.Notice);
        Assert.Equal([HttpMethod.Get, HttpMethod.Post], handler.Methods);
    }

    [Fact]
    public async Task InvalidCsv_ShowsTheApiMessageAndReloadsTheRegionList()
    {
        using var handler = new PageApiHandler(request => request.Method == HttpMethod.Get
            ? Regions()
            : PageApiHandler.Json(new GeographyError("Invalid column on line 2."), HttpStatusCode.BadRequest));
        using var host = new StaffApiTestHost(handler);
        using var stream = new MemoryStream("invalid"u8.ToArray());
        var page = Page(host, stream);

        Assert.IsType<PageResult>(await page.OnPostImportAsync());

        Assert.Equal("Invalid column on line 2.", Assert.Single(page.ModelState["Upload"]!.Errors).ErrorMessage);
        Assert.Equal([HttpMethod.Get, HttpMethod.Post, HttpMethod.Get], handler.Methods);
        Assert.Null(page.Notice);
    }
}
