using System.Net;
using System.Net.Http.Json;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Coverage;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]

public sealed class RepTerritoryClientTests
{
    [Theory]
    [InlineData("valid")] [InlineData("wrong-rep")] [InlineData("negative")]
    [InlineData("duplicate-town")] [InlineData("duplicate-assignment")] [InlineData("null-town")]
    [InlineData("invalid-target")] [InlineData("inflated-primary")] [InlineData("inflated-carveout")]
    [InlineData("incorrect-town-total")]
    [InlineData("missing-carveouts")] [InlineData("duplicate-carveout")] [InlineData("self-carveout")]
    [InlineData("null-assignment")] [InlineData("no-target")] [InlineData("missing-context")]
    [InlineData("no-towns")] [InlineData("town-with-children")]
    [InlineData("town-assignment")]
    [InlineData("region-with-counties")] [InlineData("region-blank-county")] [InlineData("county-with-counties")]
    [InlineData("town-self-assigned")] [InlineData("town-bad-carveout")] [InlineData("foreign-assignment-rep")]
    [InlineData("blank-version")] [InlineData("invalid-manager")]
    public async Task Should_RejectMalformedTerritoryWithoutRendering_When_ApiContractIsInvalid(string kind)
    {
        var town = new TerritoryTown(Guid.NewGuid(), "Rathdrum", false, 23, new("aoife", "Aoife"), [new(new("aoife", "Aoife"), 23)]);
        var row = new RepTerritoryAssignment(new(new(Guid.NewGuid(), "colm", new(TerritoryLevel.County, Guid.NewGuid()), "AAAA"), "Wicklow"),
            "Leinster", false, 23, [new(new("aoife", "Aoife"), 23)], [town]);
        var page = new RepTerritoryPage(new("colm", "Colm"), new("niamh", "Niamh"), 0, [row]);
        page = kind switch
        {
            "wrong-rep" => page with { Rep = new("brian", "Brian"), Assignments = [] },
            "negative" => page with { PrimaryLocations = -1 },
            "duplicate-town" => page with { Assignments = [row with { Towns = [town, town] }] },
            "duplicate-assignment" => page with { Assignments = [row, row] },
            "null-town" => page with { Assignments = [row with { Towns = [null!] }] },
            "invalid-target" => page with { Assignments = [row with { Assignment = row.Assignment with
                { Assignment = row.Assignment.Assignment with { Target = new((TerritoryLevel)999, Guid.NewGuid()) } } }] },
            "inflated-primary" => page with { PrimaryLocations = 24 },
            "inflated-carveout" => page with { Assignments = [row with { CarveOuts = [new(new("aoife", "Aoife"), 24)] }] },
            "missing-carveouts" => page with { Assignments = [row with { CarveOuts = null! }] },
            "duplicate-carveout" => page with { Assignments = [row with
                { CarveOuts = [new(new("aoife", "Aoife"), 1), new(new("aoife", "Aoife"), 2)] }] },
            "self-carveout" => page with { Assignments = [row with { CarveOuts = [new(page.Rep, 1)] }] },
            "null-assignment" => page with { Assignments = [null!] },
            "no-target" => page with { Assignments = [row with { Assignment = row.Assignment with
                { Assignment = row.Assignment.Assignment with { Target = null! } } }] },
            "missing-context" => page with { Assignments = [row with { Context = null! }] },
            "no-towns" => page with { Assignments = [row with { Towns = null! }] },
            "town-with-children" => page with { Assignments = [row with { Assignment = row.Assignment with
                { Assignment = row.Assignment.Assignment with { Target = new(TerritoryLevel.Town, town.Id) } } }] },
            "town-assignment" => page with { Assignments = [row with { Towns = [], Assignment = row.Assignment with
                { Assignment = row.Assignment.Assignment with { Target = new(TerritoryLevel.Town, town.Id) } } }] },
            "incorrect-town-total" => page with { Assignments = [row with { Towns = [town with { Locations = 24 }] }] },
            "region-with-counties" => page with { Assignments = [row with { Towns = [], Counties = ["Wexford", "Wicklow"], Assignment = row.Assignment with
                { Assignment = row.Assignment.Assignment with { Target = new(TerritoryLevel.Region, Guid.NewGuid()) } } }] },
            "region-blank-county" => page with { Assignments = [row with { Towns = [], Counties = ["Wicklow", " "], Assignment = row.Assignment with
                { Assignment = row.Assignment.Assignment with { Target = new(TerritoryLevel.Region, Guid.NewGuid()) } } }] },
            "county-with-counties" => page with { Assignments = [row with { Counties = ["Wicklow"] }] },
            "town-self-assigned" => page with { Assignments = [row with { Towns = [town with { AssignedTo = page.Rep }] }] },
            "town-bad-carveout" => page with { Assignments = [row with { Towns = [town with { CarveOuts = [new(page.Rep, 1)] }] }] },
            "foreign-assignment-rep" => page with { Assignments = [row with { Assignment = row.Assignment with
                { Assignment = row.Assignment.Assignment with { RepSubject = "other" } } }] },
            "blank-version" => page with { Assignments = [row with { Assignment = row.Assignment with
                { Assignment = row.Assignment.Assignment with { Version = " " } } }] },
            "invalid-manager" => page with { Manager = new("niamh", " ") },
            _ => page
        };
        using var handler = new ReplyHandler(page); using var host = new StaffApiTestHost(handler);
        var client = host.CreateCoverageClient();
        var result = await client.TerritoryAsync("colm", default);
        bool valid = kind is "valid" or "town-assignment" or "region-with-counties";
        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(valid, result.Success);
        if (!valid) Assert.Null(result.Value);
    }

    [Theory]
    [InlineData("valid")] [InlineData("empty")] [InlineData("blank-name")] [InlineData("blank-subject")] [InlineData("null-item")]
    public async Task Should_ValidateStaffChoices_When_ReadingCoverageReps(string kind)
    {
        StaffChoice[] payload = kind switch
        {
            "empty" => [],
            "blank-name" => [new("colm", " ")],
            "blank-subject" => [new(" ", "Colm")],
            "null-item" => [null!],
            _ => [new("colm", "Colm"), new("aoife", "Aoife")]
        };
        using var handler = new RepsReplyHandler(payload); using var host = new StaffApiTestHost(handler);
        var client = host.CreateCoverageClient();
        var result = await client.RepsAsync(default);
        bool valid = kind is "valid" or "empty";
        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status);
        Assert.Equal(valid, result.Success);
    }

    private sealed class RepsReplyHandler(StaffChoice[] reps) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/coverage/reps", request.RequestUri!.AbsolutePath);
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal("server-held-access-token", request.Headers.Authorization!.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(reps) });
        }
    }

    private sealed class ReplyHandler(RepTerritoryPage page) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/coverage/reps/colm/territory", request.RequestUri!.AbsolutePath);
            Assert.Equal(HttpMethod.Get, request.Method); Assert.Equal("server-held-access-token", request.Headers.Authorization!.Parameter);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(page) });
        }
    }
}
