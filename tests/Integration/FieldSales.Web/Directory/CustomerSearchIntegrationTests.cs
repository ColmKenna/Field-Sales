extern alias CatalogueApi;

using System.Data;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Security;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;
using DirectoryDbContext = CatalogueApi::FieldSales.Api.Directory.DirectoryDbContext;

namespace FieldSales.Web.Tests;

[Collection(DirectorySqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Directory")]
public sealed class CustomerSearchIntegrationTests(CustomerApplication app, ITestOutputHelper output) : IClassFixture<CustomerApplication>
{
    private const string Customers = "/directory/customers";
    private const string CustomerSearch = "/directory/customers/search";
    private const string PreviousMigration = "20261003162018_AddAssignmentHistory";

    [Fact]
    public async Task Should_PaginateFilterOrderAndCountLocationsAccurately_When_SearchingCustomers()
    {
        await app.ResetAsync();
        using var api = app.CreateApiClient();
        Guid townId = await SeedTownAsync(api);

        var seeded = new List<(string Name, int Locations)>
        {
            ("Alpha Pharmacy", 3),
            ("ALPHABET Stores", 2),
            ("beta clinic", 1),
            ("Duplicate Name", 4),
            ("Duplicate Name", 2)
        };
        for (int i = 1; i <= 60; i++)
            seeded.Add(($"Customer {i:D3}", (i % 3) + 1));

        await BulkSeedCustomersAsync(townId, seeded);

        CustomerSummary[] legacyAll = (await api.GetFromJsonAsync<CustomerSummary[]>(Customers))!;
        Assert.Equal(65, legacyAll.Length);

        CustomerSearchResponse page1 = (await api.GetFromJsonAsync<CustomerSearchResponse>(CustomerSearch))!;
        Assert.Equal(65, page1.TotalCount);
        Assert.Equal(1, page1.Page);
        Assert.Equal(50, page1.PageSize);
        Assert.Equal(50, page1.Items.Count);

        CustomerSearchResponse page2 = (await api.GetFromJsonAsync<CustomerSearchResponse>(CustomerSearch + "?page=2"))!;
        Assert.Equal(65, page2.TotalCount);
        Assert.Equal(2, page2.Page);
        Assert.Equal(50, page2.PageSize);
        Assert.Equal(15, page2.Items.Count);

        CustomerSummary[] combined = [.. page1.Items, .. page2.Items];
        Assert.Equal(legacyAll, combined);

        CustomerSearchResponse filtered = (await api.GetFromJsonAsync<CustomerSearchResponse>(CustomerSearch + "?q=%20%20alpha%20%20"))!;
        Assert.Equal(2, filtered.TotalCount);
        Assert.Equal(1, filtered.Page);
        Assert.Equal(50, filtered.PageSize);
        Assert.Equal(["Alpha Pharmacy", "ALPHABET Stores"], filtered.Items.Select(item => item.Name));
        Assert.Equal([3, 2], filtered.Items.Select(item => item.LocationCount));

        CustomerSearchResponse duplicates = (await api.GetFromJsonAsync<CustomerSearchResponse>(CustomerSearch + "?q=duplicate"))!;
        Assert.Equal(2, duplicates.TotalCount);
        Assert.Equal(duplicates.Items.OrderBy(item => item.Name).ThenBy(item => item.Id), duplicates.Items);
        Assert.Equal([2, 4], duplicates.Items.Select(item => item.LocationCount).OrderBy(count => count));

        CustomerSearchResponse tooLong = (await api.GetFromJsonAsync<CustomerSearchResponse>(CustomerSearch + "?q=" + new string('x', 201)))!;
        Assert.Equal(0, tooLong.TotalCount);
        Assert.Empty(tooLong.Items);

        CustomerSearchResponse pastEnd = (await api.GetFromJsonAsync<CustomerSearchResponse>(CustomerSearch + "?page=10&pageSize=50"))!;
        Assert.Equal(65, pastEnd.TotalCount);
        Assert.Equal(10, pastEnd.Page);
        Assert.Equal(50, pastEnd.PageSize);
        Assert.Empty(pastEnd.Items);
    }

    [Fact]
    public async Task Should_ClampPagingParametersAndEnforceAuthorization_When_CallingCustomerSearch()
    {
        await app.ResetAsync();
        using var api = app.CreateApiClient();
        Guid townId = await SeedTownAsync(api);
        await BulkSeedCustomersAsync(townId, Enumerable.Range(1, 210).Select(i => ($"Shop {i:D3}", 1)).ToList());

        CustomerSearchResponse low = (await api.GetFromJsonAsync<CustomerSearchResponse>(CustomerSearch + "?page=-5&pageSize=0"))!;
        Assert.Equal(210, low.TotalCount);
        Assert.Equal(1, low.Page);
        Assert.Equal(1, low.PageSize);
        Assert.Single(low.Items);

        CustomerSearchResponse high = (await api.GetFromJsonAsync<CustomerSearchResponse>(CustomerSearch + "?page=1&pageSize=500"))!;
        Assert.Equal(210, high.TotalCount);
        Assert.Equal(1, high.Page);
        Assert.Equal(200, high.PageSize);
        Assert.Equal(200, high.Items.Count);

        api.DefaultRequestHeaders.Authorization = null;
        Assert.Equal(HttpStatusCode.Unauthorized, (await api.GetAsync(CustomerSearch)).StatusCode);

        api.DefaultRequestHeaders.Authorization = new("Bearer", app.Token(scope: ""));
        Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync(CustomerSearch)).StatusCode);

        api.DefaultRequestHeaders.Authorization = new("Bearer", app.Token(StaffRoles.FieldSalesperson));
        app.Roles.SetRoles("niamh", StaffRoles.FieldSalesperson);
        try
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await api.GetAsync(CustomerSearch)).StatusCode);
        }
        finally
        {
            app.Roles.SetRoles("niamh", StaffRoles.HeadOfficeUser);
        }
    }

    [Fact]
    public async Task Should_PaginateFilterAndPreserveEmptyStates_When_BrowsingHeadOfficeCustomers()
    {
        await app.ResetAsync();
        using var api = app.CreateApiClient();
        Guid townId = await SeedTownAsync(api);

        await using var website = app.CreateWebsite();
        using var browser = website.CreateBrowser();
        await SignInAsync(browser);

        string emptyHtml = await HtmlAsync(browser, "/HeadOffice/Customers");
        Assert.Contains("0 customers", emptyHtml);
        Assert.Contains("No customers yet.", emptyHtml);
        Assert.DoesNotContain("No customers match this search.", emptyHtml);
        Assert.DoesNotContain("Clear search", emptyHtml);
        Assert.DoesNotContain(">Previous<", emptyHtml);
        Assert.DoesNotContain(">Next<", emptyHtml);

        var seeded = Enumerable.Range(1, 53).Select(i => ($"Northside {i:D3}", (i % 2) + 1))
            .Concat([("Southside One", 1), ("Southside Two", 2)])
            .ToList();
        await BulkSeedCustomersAsync(townId, seeded);

        string page1Html = await HtmlAsync(browser, "/HeadOffice/Customers");
        Assert.Contains("55 customers", page1Html);
        Assert.Equal(50, CountRenderedCustomers(page1Html));
        Assert.DoesNotContain(">Previous<", page1Html);
        Assert.Contains("p=2", page1Html);
        Assert.Contains(">Next<", page1Html);

        string page2Html = await HtmlAsync(browser, "/HeadOffice/Customers?p=2");
        Assert.Contains("55 customers", page2Html);
        Assert.Equal(5, CountRenderedCustomers(page2Html));
        Assert.Contains("p=1", page2Html);
        Assert.Contains(">Previous<", page2Html);
        Assert.DoesNotContain(">Next<", page2Html);

        string searchPage1 = await HtmlAsync(browser, "/HeadOffice/Customers?Query=northside");
        Assert.Contains("53 customers", searchPage1);
        Assert.Equal(50, CountRenderedCustomers(searchPage1));
        Assert.Contains("Clear search", searchPage1);
        string nextLink = Regex.Match(searchPage1, "<a[^>]*>Next</a>").Value;
        Assert.Contains("Query=northside", nextLink);
        Assert.Contains("p=2", nextLink);

        string searchPage2 = await HtmlAsync(browser, "/HeadOffice/Customers?Query=northside&p=2");
        Assert.Contains("53 customers", searchPage2);
        Assert.Equal(3, CountRenderedCustomers(searchPage2));
        string prevLink = Regex.Match(searchPage2, "<a[^>]*>Previous</a>").Value;
        Assert.Contains("Query=northside", prevLink);
        Assert.Contains("p=1", prevLink);
        Assert.DoesNotContain(">Next<", searchPage2);

        string noMatchHtml = await HtmlAsync(browser, "/HeadOffice/Customers?Query=nonexistent");
        Assert.Contains("0 customers", noMatchHtml);
        Assert.Contains("No customers match this search.", noMatchHtml);
        Assert.DoesNotContain("No customers yet.", noMatchHtml);
        Assert.Contains("Clear search", noMatchHtml);

        string pastEndHtml = await HtmlAsync(browser, "/HeadOffice/Customers?p=99");
        Assert.Contains("55 customers", pastEndHtml);
        Assert.Contains("No customers on this page.", pastEndHtml);

        using var invalidPage = await browser.GetAsync("/HeadOffice/Customers?p=notanumber");
        Assert.Equal(HttpStatusCode.BadRequest, invalidPage.StatusCode);
    }

    [Fact]
    public async Task Should_CreateAndDropCustomerNameIndexCleanly_When_MigratingFreshAndExistingDatabases()
    {
        await using var scope = app.Api.Services.CreateAsyncScope();
        var current = scope.ServiceProvider.GetRequiredService<DirectoryDbContext>();
        var connection = new SqlConnectionStringBuilder(current.Database.GetConnectionString())
        {
            InitialCatalog = "CustomerNameIndex_" + Guid.NewGuid().ToString("N")
        };
        await using var db = new DirectoryDbContext(
            new DbContextOptionsBuilder<DirectoryDbContext>().UseSqlServer(connection.ConnectionString).Options);
        try
        {
            IMigrator migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(PreviousMigration);

            Guid regionId = Guid.NewGuid(), countyId = Guid.NewGuid(), townId = Guid.NewGuid(), customerId = Guid.NewGuid(), locationId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Regions (Id,Name,NormalizedName,IsArchived) VALUES ({regionId},N'Leinster',N'LEINSTER',0)");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Counties (Id,Name,NormalizedName,RegionId,IsArchived) VALUES ({countyId},N'Wicklow',N'WICKLOW',{regionId},0)");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Towns (Id,Name,NormalizedName,CountyId,IsArchived) VALUES ({townId},N'Rathdrum',N'RATHDRUM',{countyId},0)");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Customers (Id,Name) VALUES ({customerId},N'Existing Customer')");
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO Locations (Id,CustomerId,Name,NormalizedName,TownId) VALUES ({locationId},{customerId},N'Main Shop',N'MAIN SHOP',{townId})");

            Assert.Empty(await IndexKeyColumnsAsync(db, "IX_Customers_Name_Id"));

            await migrator.MigrateAsync();
            Assert.Equal(["Name", "Id"], await IndexKeyColumnsAsync(db, "IX_Customers_Name_Id"));
            Assert.False(db.Database.HasPendingModelChanges());
            Assert.Equal("Existing Customer", (await db.Customers.SingleAsync()).Name);

            await migrator.MigrateAsync(PreviousMigration);
            Assert.Empty(await IndexKeyColumnsAsync(db, "IX_Customers_Name_Id"));

            await migrator.MigrateAsync();
            Assert.Equal(["Name", "Id"], await IndexKeyColumnsAsync(db, "IX_Customers_Name_Id"));
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Should_KeepLatencyPayloadAndQueryPlanBounded_When_DirectoryScalesFrom5000To20000Customers()
    {
        await app.ResetAsync();
        using var api = app.CreateApiClient();
        Guid townId = await SeedTownAsync(api);
        await using var website = app.CreateWebsite();
        using var browser = website.CreateBrowser();
        await SignInAsync(browser);

        await BulkSeedCustomersAsync(townId, GenerateScaleCustomers(1, 5_000));
        await UpdateStatisticsAsync();
        ScaleMeasurement at5k = await MeasureAsync(api, browser, 5_000);

        await BulkSeedCustomersAsync(townId, GenerateScaleCustomers(5_001, 15_000));
        await UpdateStatisticsAsync();
        ScaleMeasurement at20k = await MeasureAsync(api, browser, 20_000);

        output.WriteLine($"5,000 customers  | Baseline /directory/customers: p50={at5k.BaselineP50Ms:F1}ms p95={at5k.BaselineP95Ms:F1}ms bytes={at5k.BaselineBytes} | Search page 1: p50={at5k.SearchP50Ms:F1}ms p95={at5k.SearchP95Ms:F1}ms bytes={at5k.SearchBytes} | Web page 1: p50={at5k.WebP50Ms:F1}ms p95={at5k.WebP95Ms:F1}ms bytes={at5k.WebBytes}");
        output.WriteLine($"20,000 customers | Baseline /directory/customers: p50={at20k.BaselineP50Ms:F1}ms p95={at20k.BaselineP95Ms:F1}ms bytes={at20k.BaselineBytes} | Search page 1: p50={at20k.SearchP50Ms:F1}ms p95={at20k.SearchP95Ms:F1}ms bytes={at20k.SearchBytes} | Web page 1: p50={at20k.WebP50Ms:F1}ms p95={at20k.WebP95Ms:F1}ms bytes={at20k.WebBytes}");

        Assert.Equal(50, at5k.SearchItemCount);
        Assert.Equal(50, at20k.SearchItemCount);
        Assert.Equal(50, at5k.WebItemCount);
        Assert.Equal(50, at20k.WebItemCount);

        // Page 1 JSON and HTML payload sizes stay constant as total customers grow 4x from 5,000 to 20,000.
        Assert.True(Math.Abs(at20k.SearchBytes - at5k.SearchBytes) <= 64,
            $"Expected constant JSON page-1 payload size, got 5k={at5k.SearchBytes} vs 20k={at20k.SearchBytes}.");
        Assert.True(Math.Abs(at20k.WebBytes - at5k.WebBytes) <= 128,
            $"Expected constant HTML page-1 payload size, got 5k={at5k.WebBytes} vs 20k={at20k.WebBytes}.");
        Assert.True(at20k.BaselineBytes > at20k.SearchBytes * 100,
            $"Expected unbounded baseline ({at20k.BaselineBytes} B) to be orders of magnitude larger than paginated search ({at20k.SearchBytes} B).");

        // Verify SQL Server execution plans at 20,000 customers use IX_Customers_Name_Id without a full-table Sort,
        // and count locations using IX_Locations_CustomerId_NormalizedName for only the returned page.
        string pagePlanXml = await CaptureShowplanXmlAsync(
            "SELECT [c].[Id], [c].[Name] FROM [Customers] AS [c] ORDER BY [c].[Name], [c].[Id] OFFSET 0 ROWS FETCH NEXT 50 ROWS ONLY");
        Assert.Contains("IX_Customers_Name_Id", pagePlanXml);
        Assert.DoesNotContain("PhysicalOp=\"Sort\"", pagePlanXml);

        Guid[] sampleIds = await FirstPageCustomerIdsAsync(50);
        string idList = string.Join(", ", sampleIds.Select(id => $"'{id}'"));
        string locationCountPlanXml = await CaptureShowplanXmlAsync(
            $"SELECT [l].[CustomerId], COUNT(*) AS [Count] FROM [Locations] AS [l] WHERE [l].[CustomerId] IN ({idList}) GROUP BY [l].[CustomerId]");
        Assert.Contains("IX_Locations_CustomerId_NormalizedName", locationCountPlanXml);
        Assert.DoesNotContain("PhysicalOp=\"Clustered Index Scan\"", locationCountPlanXml);
    }

    private static List<(string Name, int Locations)> GenerateScaleCustomers(int start, int count)
    {
        var items = new List<(string Name, int Locations)>(count);
        for (int i = start; i < start + count; i++)
            items.Add(($"Scale Customer {i:D5}", (i % 5) + 1));
        return items;
    }

    private async Task<ScaleMeasurement> MeasureAsync(HttpClient api, HttpClient browser, int expectedTotal)
    {
        // Warm-up
        _ = await api.GetByteArrayAsync(CustomerSearch + "?page=1&pageSize=50");
        _ = await browser.GetByteArrayAsync("/HeadOffice/Customers");
        _ = await api.GetByteArrayAsync(Customers);

        const int runs = 7;
        double[] baselineMs = new double[runs];
        double[] searchMs = new double[runs];
        double[] webMs = new double[runs];
        int baselineBytes = 0, searchBytes = 0, webBytes = 0, searchCount = 0, webCount = 0;

        for (int i = 0; i < runs; i++)
        {
            var sw = Stopwatch.StartNew();
            byte[] baselinePayload = await api.GetByteArrayAsync(Customers);
            sw.Stop();
            baselineMs[i] = sw.Elapsed.TotalMilliseconds;
            baselineBytes = baselinePayload.Length;

            sw.Restart();
            using var searchResponse = await api.GetAsync(CustomerSearch + "?page=1&pageSize=50");
            byte[] searchPayload = await searchResponse.Content.ReadAsByteArrayAsync();
            sw.Stop();
            searchMs[i] = sw.Elapsed.TotalMilliseconds;
            searchBytes = searchPayload.Length;
            var parsed = System.Text.Json.JsonSerializer.Deserialize<CustomerSearchResponse>(searchPayload,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
            Assert.Equal(expectedTotal, parsed.TotalCount);
            searchCount = parsed.Items.Count;

            sw.Restart();
            string html = await HtmlAsync(browser, "/HeadOffice/Customers");
            sw.Stop();
            webMs[i] = sw.Elapsed.TotalMilliseconds;
            webBytes = System.Text.Encoding.UTF8.GetByteCount(html);
            webCount = CountRenderedCustomers(html);
        }

        return new(
            Percentile(baselineMs, 0.50), Percentile(baselineMs, 0.95), baselineBytes,
            Percentile(searchMs, 0.50), Percentile(searchMs, 0.95), searchBytes, searchCount,
            Percentile(webMs, 0.50), Percentile(webMs, 0.95), webBytes, webCount);
    }

    private static double Percentile(double[] samples, double p)
    {
        double[] sorted = [.. samples.OrderBy(value => value)];
        int index = (int)Math.Ceiling(p * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    private async Task UpdateStatisticsAsync()
    {
        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DirectoryDbContext>();
        await db.Database.ExecuteSqlRawAsync("UPDATE STATISTICS [Customers] WITH FULLSCAN; UPDATE STATISTICS [Locations] WITH FULLSCAN;");
    }

    private async Task<string> CaptureShowplanXmlAsync(string sql)
    {
        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DirectoryDbContext>();
        await using var connection = new SqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();

        await using (var on = new SqlCommand("SET SHOWPLAN_XML ON;", connection))
            await on.ExecuteNonQueryAsync();

        string xml;
        await using (var cmd = new SqlCommand(sql, connection))
            xml = (string)(await cmd.ExecuteScalarAsync())!;

        await using (var off = new SqlCommand("SET SHOWPLAN_XML OFF;", connection))
            await off.ExecuteNonQueryAsync();

        // Ensure valid XML was returned.
        _ = XDocument.Parse(xml);
        return xml;
    }

    private async Task<Guid[]> FirstPageCustomerIdsAsync(int count)
    {
        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DirectoryDbContext>();
        return await db.Customers.AsNoTracking()
            .OrderBy(customer => customer.Name).ThenBy(customer => customer.Id)
            .Take(count)
            .Select(customer => customer.Id)
            .ToArrayAsync();
    }

    private async Task BulkSeedCustomersAsync(Guid townId, List<(string Name, int Locations)> items)
    {
        var customersTable = new DataTable();
        customersTable.Columns.Add("Id", typeof(Guid));
        customersTable.Columns.Add("Name", typeof(string));

        var locationsTable = new DataTable();
        locationsTable.Columns.Add("Id", typeof(Guid));
        locationsTable.Columns.Add("CustomerId", typeof(Guid));
        locationsTable.Columns.Add("Name", typeof(string));
        locationsTable.Columns.Add("NormalizedName", typeof(string));
        locationsTable.Columns.Add("TownId", typeof(Guid));

        foreach ((string name, int locationCount) in items)
        {
            Guid customerId = Guid.NewGuid();
            customersTable.Rows.Add(customerId, name);
            for (int l = 1; l <= locationCount; l++)
            {
                string locName = $"Branch {l}";
                locationsTable.Rows.Add(Guid.NewGuid(), customerId, locName, locName.ToUpperInvariant(), townId);
            }
        }

        await using var scope = app.Api.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DirectoryDbContext>();
        await using var connection = new SqlConnection(db.Database.GetConnectionString());
        await connection.OpenAsync();

        using (var copy = new SqlBulkCopy(connection) { DestinationTableName = "Customers" })
        {
            copy.ColumnMappings.Add("Id", "Id");
            copy.ColumnMappings.Add("Name", "Name");
            await copy.WriteToServerAsync(customersTable);
        }

        using (var copy = new SqlBulkCopy(connection) { DestinationTableName = "Locations" })
        {
            copy.ColumnMappings.Add("Id", "Id");
            copy.ColumnMappings.Add("CustomerId", "CustomerId");
            copy.ColumnMappings.Add("Name", "Name");
            copy.ColumnMappings.Add("NormalizedName", "NormalizedName");
            copy.ColumnMappings.Add("TownId", "TownId");
            await copy.WriteToServerAsync(locationsTable);
        }
    }

    private static async Task<string[]> IndexKeyColumnsAsync(DirectoryDbContext db, string indexName) =>
        await db.Database.SqlQuery<string>($"""
            SELECT c.[name] AS [Value]
            FROM sys.indexes i
            INNER JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            INNER JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            WHERE i.[name] = {indexName} AND i.[type_desc] = 'NONCLUSTERED' AND ic.is_included_column = 0
            ORDER BY ic.key_ordinal
            """).ToArrayAsync();

    private static async Task<Guid> SeedTownAsync(HttpClient api)
    {
        var region = await PlaceAsync(api, "regions", "Leinster");
        var county = await PlaceAsync(api, "counties", "Wicklow", region.Id);
        var town = await PlaceAsync(api, "towns", "Rathdrum", county.Id);
        return town.Id;
    }

    private static async Task<GeographyItem> PlaceAsync(HttpClient api, string level, string name, Guid? parentId = null)
    {
        using var response = await api.PostAsJsonAsync("/directory/geography/" + level, new CreateGeographyRequest(name, parentId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GeographyItem>())!;
    }

    private static async Task SignInAsync(HttpClient browser) => Assert.Equal(HttpStatusCode.NoContent,
        (await browser.GetAsync("/__test/sign-in?subject=niamh&roles=" + Uri.EscapeDataString(StaffRoles.HeadOfficeUser))).StatusCode);

    private static async Task<string> HtmlAsync(HttpClient browser, string url)
    {
        using var response = await browser.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
    }

    private static int CountRenderedCustomers(string html)
    {
        string list = Regex.Match(html, "<ul class=\"geography-list\" aria-label=\"Customers\">.*?</ul>", RegexOptions.Singleline).Value;
        return Regex.Matches(list, "<li>").Count;
    }

    private sealed record ScaleMeasurement(
        double BaselineP50Ms, double BaselineP95Ms, int BaselineBytes,
        double SearchP50Ms, double SearchP95Ms, int SearchBytes, int SearchItemCount,
        double WebP50Ms, double WebP95Ms, int WebBytes, int WebItemCount);
}
