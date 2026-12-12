using FieldSales.Directory.Contracts;
using FieldSales.Web.Coverage;
using FieldSales.Web.Pages.Coverage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]
public sealed class GroupPermissionsPageTests
{
    private readonly Guid group = Guid.NewGuid();
    private readonly Guid changeId = Guid.NewGuid();

    private GroupPermissionsModel Page(StaffApiTestHost host) =>
        new(host.CreateCoverageClient(), new PermissionRemovalReviews(new EphemeralDataProtectionProvider(), TimeProvider.System))
        {
            PageContext = new PageContext { HttpContext = host.HttpContextAccessor.HttpContext! },
            GroupId = group,
            Reps = [new() { Selected = true, RepSubject = "rep", ExpectedLastChangeId = changeId }]
        };

    private HttpResponseMessage Permissions()
    {
        var change = new RestrictionPermissionChangeDetails(changeId, 1, new("rep", "Pat"), group, "Pharmacy",
            RestrictionPermissionChangeKind.Granted, DateTimeOffset.UnixEpoch, new("admin", "Manager"), null, "Granted");
        return PageApiHandler.Json(new GroupPermissionsPage(new(group, "Pharmacy", false),
            [new(new("rep", "Pat"), true, true, change, false, true)]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Remove_MissingGroup_StopsBeforeReadingPermissions(bool empty)
    {
        using var handler = new PageApiHandler(_ => Permissions());
        using var host = new StaffApiTestHost(handler);
        var page = Page(host);
        page.GroupId = empty ? Guid.Empty : null;

        Assert.IsType<BadRequestResult>(await page.OnPostRemoveAsync());
        Assert.Empty(handler.Methods);
    }

    [Fact]
    public async Task Remove_InvalidModel_ReloadsPermissionsWithoutCreatingAReview()
    {
        using var handler = new PageApiHandler(_ => Permissions());
        using var host = new StaffApiTestHost(handler);
        var page = Page(host);
        page.ModelState.AddModelError("Reason", "Invalid reason.");

        Assert.IsType<PageResult>(await page.OnPostRemoveAsync());

        Assert.Equal(group, page.Permissions!.Group.RestrictionGroupId);
        Assert.True(page.Remove);
        Assert.Null(page.RemovalReview);
        Assert.Equal([HttpMethod.Get], handler.Methods);
    }

    [Fact]
    public async Task Remove_NoStaffSubject_RefusesTheReviewEvenForACurrentSelection()
    {
        using var handler = new PageApiHandler(_ => Permissions());
        using var host = new StaffApiTestHost(handler);
        var page = Page(host);

        var result = Assert.IsType<StatusCodeResult>(await page.OnPostRemoveAsync());

        Assert.Equal(403, result.StatusCode);
        Assert.Null(page.RemovalReview);
        Assert.Equal([HttpMethod.Get], handler.Methods);
    }
}
