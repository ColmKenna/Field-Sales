using System.Net;
using System.Net.Http.Json;
using FieldSales.Directory.Contracts;
using FieldSales.StaffAccess;
using Microsoft.Data.SqlClient;

namespace FieldSales.Web.Tests;

// A page read must come from one state of the data, even when someone saves while it loads.
[Collection(CoverageSqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Coverage")]
public sealed class CoverageConsistencyTests(CoverageReadApplication app) : IClassFixture<CoverageReadApplication>
{
    private const string Root = "/coverage";

    [Fact]
    public async Task Should_NameEveryLine_When_ALineIsSavedWhileTheReportingLinesPageLoads()
    {
        await app.ResetCoverageAsync(); using var api = app.CreateApiClient();
        // Zoe is a current rep the directory finds by subject, but doesn't include in its full list.
        app.Staff.Entries["zoe"] = new("zoe", "Zoe", [BusinessRoles.FieldSalesperson], true);
        app.Staff.HiddenFromList.Add("zoe");
        app.Reads.BeforeFirst(command => command.Transaction is not null && command.CommandText.Contains("[RepReportingLines]"),
            () => ExecuteAsync("INSERT INTO [RepReportingLines] ([RepSubject], [ManagerSubject]) VALUES (N'zoe', N'niamh')"));

        using var response = await api.GetAsync(Root + "/reporting-lines");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var page = (await response.Content.ReadFromJsonAsync<ReportingLinesPage>())!;
        Assert.Equal("Zoe", Assert.Single(page.Lines, line => line.Line.RepSubject == "zoe").RepName);
    }

    [Fact]
    public async Task Should_ShowTheRepsAssignmentsAndTheHeldTargetsFromOneSnapshot_When_AnAssignmentIsSavedWhileOptionsLoad()
    {
        await app.ResetCoverageAsync(); using var api = app.CreateApiClient();
        var town = await SeedTownAsync(api);
        // The insert waits at most a second for locks. Inside one serializable snapshot it can't land mid-read and gives up;
        // between separate transactions it lands, and the two lists would disagree.
        app.Reads.BeforeFirst(command => command.CommandText.Contains("FROM [Regions]"), async () =>
        {
            try
            {
                await ExecuteAsync($"SET LOCK_TIMEOUT 1000; INSERT INTO [TerritoryAssignments] ([Id], [RepSubject], [TownId]) " +
                    $"VALUES ('{Guid.NewGuid()}', N'colm', '{town}')");
            }
            catch (SqlException exception) when (exception.Number == 1222) { }
        });

        var options = (await api.GetFromJsonAsync<AssignmentReviewOptions>(Root + "/assignment-options?repSubject=colm"))!;

        var heldByColm = options.Targets.Where(row => row.Holder?.Rep.Subject == "colm").Select(row => row.Holder!.AssignmentId);
        Assert.Equal(options.Assignments.Select(row => row.Assignment.Id).Order(), heldByColm.Order());
    }

    [Fact]
    public async Task Should_ListStaffOnce_When_AssignmentOptionsAreReadForARep()
    {
        await app.ResetCoverageAsync(); using var api = app.CreateApiClient();
        app.Staff.Calls = 0;

        using var response = await api.GetAsync(Root + "/assignment-options?repSubject=colm");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(1, app.Staff.Calls);
    }

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new SqlConnection(app.ConnectionString);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<Guid> SeedTownAsync(HttpClient api)
    {
        var region = await PlaceAsync(api, "regions", "Leinster");
        var county = await PlaceAsync(api, "counties", "Wicklow", region.Id);
        var town = await PlaceAsync(api, "towns", "Rathdrum", county.Id);
        using var created = await api.PostAsJsonAsync("/directory/customers", new CreateCustomerRequest("Customer", new("Shop", town.Id)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return town.Id;
    }

    private static async Task<GeographyItem> PlaceAsync(HttpClient api, string level, string name, Guid? parent = null)
    {
        using var response = await api.PostAsJsonAsync("/directory/geography/" + level, new CreateGeographyRequest(name, parent));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<GeographyItem>())!;
    }
}
