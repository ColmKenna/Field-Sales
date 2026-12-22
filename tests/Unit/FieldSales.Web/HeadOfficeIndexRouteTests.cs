using System.Globalization;
using FieldSales.Ordering.Contracts;
using FieldSales.Web.Catalogue;
using Microsoft.AspNetCore.Mvc.RazorPages;
using OrdersIndexModel = FieldSales.Web.Pages.HeadOffice.Orders.IndexModel;
using ProductsIndexModel = FieldSales.Web.Pages.HeadOffice.Products.IndexModel;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]
public sealed class HeadOfficeIndexRouteTests
{
    [Fact]
    public async Task OrdersIndexRouteFor_FormatsDateAndPageWithInvariantCulture()
    {
        var pageData = new OrderListPage(
            Date: new DateOnly(2026, 10, 15),
            Today: new DateOnly(2026, 10, 15),
            Status: OrderViewContract.Pending,
            Page: 1,
            Matching: 120,
            Orders: [],
            DayOrders: 120,
            DayPending: 120,
            CutOff: null,
            Locations: [],
            Reps: []);

        using var handler = new PageApiHandler(_ => PageApiHandler.Json(pageData));
        using var host = new StaffApiTestHost(handler);
        var model = new OrdersIndexModel(new CatalogueApiClient(host.Http, host.HttpContextAccessor))
        {
            PageContext = new PageContext { HttpContext = host.HttpContextAccessor.HttpContext! }
        };

        Assert.IsType<PageResult>(await model.OnGetAsync());

        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            // th-TH uses the Thai Buddhist calendar (2026 CE -> 2569 BE) unless CultureInfo.InvariantCulture is supplied.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");

            Dictionary<string, string> route = model.RouteFor(2);
            Assert.Equal("2026-10-15", route["date"]);
            Assert.Equal("2", route["p"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void ProductsIndexRouteFor_FormatsPageWithInvariantCulture()
    {
        using var handler = new PageApiHandler(_ => PageApiHandler.Json(new ProductSearchResponse([], [], [])));
        using var host = new StaffApiTestHost(handler);
        var model = new ProductsIndexModel(new CatalogueApiClient(host.Http, host.HttpContextAccessor))
        {
            Query = "milk"
        };

        CultureInfo previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH");

            Dictionary<string, string> route = model.RouteFor(3);
            Assert.Equal("3", route["p"]);
            Assert.Equal("milk", route["Query"]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }
}
