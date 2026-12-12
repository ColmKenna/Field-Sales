using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FieldSales.Directory.Contracts;
using FieldSales.Web.Coverage;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;

namespace FieldSales.Web.Tests;

[Trait("Category", "Unit")]

public sealed class LocationCoverageClientTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("missing-reps")]
    [InlineData("missing-managers")]
    [InlineData("missing-lines")]
    [InlineData("invalid-rep")]
    [InlineData("invalid-manager")]
    [InlineData("null-row")]
    [InlineData("missing-version")]
    [InlineData("blank-rep-name")]
    [InlineData("blank-manager-name")]
    public async Task ReportingLinesAsync_RejectsMalformedChoicesAndRows(string kind)
    {
        var rep = new StaffChoice("aoife", "Aoife");
        var manager = new StaffChoice("colm", "Colm");
        var line = new RepReportingLineDetails(rep.Subject, manager.Subject, "v1");
        var row = new NamedRepReportingLine(line, rep.Name, manager.Name);
        var page = new ReportingLinesPage([rep], [manager], [row]);
        page = kind switch
        {
            "missing-reps" => page with { Reps = null! },
            "missing-managers" => page with { Managers = null! },
            "missing-lines" => page with { Lines = null! },
            "invalid-rep" => page with { Reps = [rep with { Subject = " " }] },
            "invalid-manager" => page with { Managers = [manager with { Name = " " }] },
            "null-row" => page with { Lines = [null!] },
            "missing-version" => page with { Lines = [row with { Line = line with { Version = "" } }] },
            "blank-rep-name" => page with { Lines = [row with { RepName = " " }] },
            "blank-manager-name" => page with { Lines = [row with { ManagerName = " " }] },
            _ => page
        };
        using var handler = new ReplyHandler(page, kind);
        using var host = new StaffApiTestHost(handler);

        var result = await host.CreateCoverageClient().ReportingLinesAsync(default);

        Assert.Equal("/coverage/reporting-lines", handler.Path);
        if (kind == "valid")
        {
            Assert.Equal(HttpStatusCode.OK, result.Status);
            Assert.Equal(row, Assert.Single(result.Value!.Lines));
        }
        else
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, result.Status);
            Assert.Null(result.Value);
        }
    }

    [Theory]
    [InlineData("valid")] [InlineData("unassigned")] [InlineData("wrong-id")] [InlineData("blank-name")]
    [InlineData("blank-town")] [InlineData("empty-town-id")] [InlineData("negative-count")]
    [InlineData("blank-rep")] [InlineData("invalid-level")] [InlineData("missing-source")]
    [InlineData("empty-source-id")] [InlineData("wrong-direct-id")] [InlineData("wrong-town-id")]
    [InlineData("malformed-json")] [InlineData("null-json")] [InlineData("outage")]
    public async Task Should_RejectInvalidOwnerWithoutFalseUnassigned_When_CoverageContractIsMalformed(string kind)
    {
        Guid id = Guid.NewGuid(), town = Guid.NewGuid();
        var owner = new ImpactOwnerDetails(new("aoife", "Aoife"), new(TerritoryLevel.Town, town), "Rathdrum");
        var page = new LocationCoveragePage(id, "Murphy's Pharmacy", town, "Rathdrum", owner, 0);
        page = kind switch
        {
            "unassigned" => page with { Owner = null },
            "wrong-id" => page with { LocationId = Guid.NewGuid() },
            "blank-name" => page with { Name = " " },
            "blank-town" => page with { TownName = null! },
            "empty-town-id" => page with { TownId = Guid.Empty },
            "negative-count" => page with { OtherUnassignedLocations = -1 },
            "blank-rep" => page with { Owner = owner with { Rep = new("aoife", " ") } },
            "invalid-level" => page with { Owner = owner with { Source = new((TerritoryLevel)999, town) } },
            "missing-source" => page with { Owner = owner with { Source = null! } },
            "empty-source-id" => page with { Owner = owner with { Source = new(TerritoryLevel.Town, Guid.Empty) } },
            "wrong-direct-id" => page with { Owner = owner with { Source = new(TerritoryLevel.Location, Guid.NewGuid()) } },
            "wrong-town-id" => page with { Owner = owner with { Source = new(TerritoryLevel.Town, Guid.NewGuid()) } },
            _ => page
        };
        using var handler = new ReplyHandler(page, kind); using var host = new StaffApiTestHost(handler);
        var client = host.CreateCoverageClient();
        var result = await client.LocationAsync(id, default); bool valid = kind is "valid" or "unassigned";
        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status); Assert.Equal(valid, result.Success);
        if (!valid) Assert.Null(result.Value);
        Assert.Equal($"/coverage/locations/{id}/page", handler.Path); Assert.Equal("server-held-access-token", handler.Token);
    }

    [Theory]
    [InlineData("valid")] [InlineData("empty")] [InlineData("wrong-id")] [InlineData("null-entries")]
    [InlineData("null-entry")] [InlineData("foreign-entry")] [InlineData("duplicate-sequence")]
    [InlineData("duplicate-id")] [InlineData("ascending")] [InlineData("invalid-sequence")]
    [InlineData("missing-actor")] [InlineData("blank-actor")] [InlineData("no-owners")]
    [InlineData("same-owner")] [InlineData("invalid-source")] [InlineData("foreign-direct-source")]
    [InlineData("invalid-cause")] [InlineData("invalid-date")] [InlineData("empty-operation")]
    public async Task Should_RejectMalformedHistory_When_EntriesAreNotTrustedConsistentNewestFirstData(string kind)
    {
        Guid id = Guid.NewGuid(); var row = Entry(id, 2); var older = Entry(id, 1);
        var page = new LocationCoverageHistoryPage(id, "Murphy's Pharmacy", "Rathdrum", [row, older]);
        page = kind switch
        {
            "empty" => page with { Entries = [] },
            "wrong-id" => page with { LocationId = Guid.NewGuid(), Entries = [] },
            "null-entries" => page with { Entries = null! },
            "null-entry" => page with { Entries = [null!] },
            "foreign-entry" => page with { Entries = [row with { LocationId = Guid.NewGuid() }] },
            "duplicate-sequence" => page with { Entries = [row, older with { Sequence = row.Sequence }] },
            "duplicate-id" => page with { Entries = [row, older with { Id = row.Id }] },
            "ascending" => page with { Entries = [older, row] },
            "invalid-sequence" => page with { Entries = [row with { Sequence = 0 }] },
            "missing-actor" => page with { Entries = [row with { Actor = null! }] },
            "blank-actor" => page with { Entries = [row with { Actor = new("niamh", " ") }] },
            "no-owners" => page with { Entries = [row with { PreviousOwner = null, NewOwner = null }] },
            "same-owner" => page with { Entries = [row with { PreviousOwner = row.NewOwner }] },
            "invalid-source" => page with { Entries = [row with { NewOwner = row.NewOwner! with { Source = null! } }] },
            "foreign-direct-source" => page with { Entries = [row with { NewOwner = row.NewOwner! with { Source = row.NewOwner.Source with { Target = new(TerritoryLevel.Location, Guid.NewGuid()) } } }] },
            "invalid-cause" => page with { Entries = [row with { Cause = (OwnershipChangeCause)999 }] },
            "invalid-date" => page with { Entries = [row with { ChangedAt = default }] },
            "empty-operation" => page with { Entries = [row with { OperationId = Guid.Empty }] },
            _ => page
        };
        using var handler = new ReplyHandler(page, kind); using var host = new StaffApiTestHost(handler);
        var client = host.CreateCoverageClient();
        var result = await client.LocationHistoryAsync(id, default); bool valid = kind is "valid" or "empty";
        Assert.Equal(valid ? HttpStatusCode.OK : HttpStatusCode.ServiceUnavailable, result.Status); Assert.Equal(valid, result.Success);
        if (!valid) Assert.Null(result.Value);
        Assert.Equal($"/coverage/locations/{id}/page/history", handler.Path);
    }

    [Theory]
    [InlineData(OwnershipChangeCause.TerritoryAssignment, "via Rathdrum assignment")]
    [InlineData(OwnershipChangeCause.DirectLocationAssignment, "direct Location assignment")]
    [InlineData(OwnershipChangeCause.GeographyChange, "geography change — via Rathdrum")]
    public void Should_PresentCapturedCauseAndReason_When_HistoryIsFormatted(OwnershipChangeCause cause, string text)
    {
        var row = Entry(Guid.NewGuid(), 1) with { Cause = cause, Reason = "Agreed cover", PreviousOwner = null };
        Assert.Equal($"Unassigned → Aoife — {text} — by M. Byrne — Agreed cover", LocationHistoryPresentation.Change(row));
        Assert.Equal("17 Sep 2026 14:02", LocationHistoryPresentation.Timestamp(row.ChangedAt));
        row = row with { PreviousOwner = row.NewOwner, NewOwner = null, Reason = null };
        Assert.StartsWith("Aoife → Unassigned", LocationHistoryPresentation.Change(row));
    }

    [Fact]
    public void Should_ShowExampleAndConvertOffsetToUtc_When_HistoryHasCapturedNames()
    {
        var row = Entry(Guid.NewGuid(), 1);
        Assert.Equal("Colm → Aoife — via Rathdrum assignment — by M. Byrne", LocationHistoryPresentation.Change(row));
        Assert.Equal("17 Sep 2026 14:02", LocationHistoryPresentation.Timestamp(new(2026, 9, 17, 15, 2, 0, TimeSpan.FromHours(1))));
    }

    [Fact]
    public async Task Should_PropagateCallerCancellation_When_RequestIsCancelled()
    {
        using var handler = new CancelHandler(); using var host = new StaffApiTestHost(handler);
        var client = host.CreateCoverageClient();
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.LocationAsync(Guid.NewGuid(), cancellation.Token));
    }

    [Fact]
    public async Task Should_ReturnUnauthorizedWithoutCallingTheApi_When_NoAccessTokenIsHeld()
    {
        using var handler = new CountingHandler(); using var http = new HttpClient(handler) { BaseAddress = new("https://staff-api.test") };
        var client = new CoverageApiClient(http, new HttpContextAccessor());

        var read = await client.LocationAsync(Guid.NewGuid(), default);
        var save = await client.SaveAddAsync(new("aoife", new(TerritoryLevel.Town, Guid.NewGuid()), null, "proof", true), default);

        Assert.Equal(HttpStatusCode.Unauthorized, read.Status);
        Assert.Equal(HttpStatusCode.Unauthorized, save.Status);
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData("valid-town", true)]
    [InlineData("valid-shop", true)]
    [InlineData("valid-source", true)]
    [InlineData("valid-unassigned-town", true)]
    [InlineData("valid-unassigned-shop", true)]
    [InlineData("blank-proof", false)]
    [InlineData("oversized-proof", false)]
    [InlineData("tampered-proof", false)]
    [InlineData("malformed-json", false)]
    [InlineData("null-json", false)]
    [InlineData("empty-location", false)]
    [InlineData("empty-town", false)]
    [InlineData("unknown-intent", false)]
    [InlineData("blank-actor", false)]
    [InlineData("other-actor", false)]
    [InlineData("unassigned-source-intent", false)]
    [InlineData("unassigned-with-source", false)]
    [InlineData("unassigned-with-assignment-id", false)]
    [InlineData("unassigned-with-owner", false)]
    public void Should_ValidateProtectedNavigationIntent_When_ReadingLocationChangeContext(string kind, bool expected)
    {
        var keys = new EphemeralDataProtectionProvider();
        var protector = keys.CreateProtector("FieldSales.Coverage.LocationEntry.v1");
        var actor = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "niamh")], "Test"));
        Guid locationId = Guid.NewGuid(), townId = Guid.NewGuid(), assignmentId = Guid.NewGuid();
        var source = new TerritoryTarget(TerritoryLevel.Town, townId);
        var entry = new LocationChangeContext(locationId, townId, assignmentId, source, "colm", "Town", "niamh");

        string? proof = kind switch
        {
            "valid-town" => protector.Protect(JsonSerializer.Serialize(entry)),
            "valid-shop" => protector.Protect(JsonSerializer.Serialize(entry with { Intent = "Shop" })),
            "valid-source" => protector.Protect(JsonSerializer.Serialize(entry with { Intent = "Source" })),
            "valid-unassigned-town" => protector.Protect(JsonSerializer.Serialize(new LocationChangeContext(locationId, townId, null, null, null, "Town", "niamh", true))),
            "valid-unassigned-shop" => protector.Protect(JsonSerializer.Serialize(new LocationChangeContext(locationId, townId, null, null, null, "Shop", "niamh", true))),
            "blank-proof" => " ",
            "oversized-proof" => new string('a', 16001),
            "tampered-proof" => "not-a-valid-protected-payload",
            "malformed-json" => protector.Protect("{invalid"),
            "null-json" => protector.Protect("null"),
            "empty-location" => protector.Protect(JsonSerializer.Serialize(entry with { LocationId = Guid.Empty })),
            "empty-town" => protector.Protect(JsonSerializer.Serialize(entry with { TownId = Guid.Empty })),
            "unknown-intent" => protector.Protect(JsonSerializer.Serialize(entry with { Intent = "Other" })),
            "blank-actor" => protector.Protect(JsonSerializer.Serialize(entry with { ActorSubject = " " })),
            "other-actor" => protector.Protect(JsonSerializer.Serialize(entry with { ActorSubject = "orla" })),
            "unassigned-source-intent" => protector.Protect(JsonSerializer.Serialize(new LocationChangeContext(locationId, townId, null, null, null, "Source", "niamh", true))),
            "unassigned-with-source" => protector.Protect(JsonSerializer.Serialize(new LocationChangeContext(locationId, townId, null, source, null, "Town", "niamh", true))),
            "unassigned-with-assignment-id" => protector.Protect(JsonSerializer.Serialize(new LocationChangeContext(locationId, townId, assignmentId, null, null, "Town", "niamh", true))),
            "unassigned-with-owner" => protector.Protect(JsonSerializer.Serialize(new LocationChangeContext(locationId, townId, null, null, "colm", "Town", "niamh", true))),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        var read = LocationChangeContext.Read(keys, actor, proof);
        Assert.Equal(expected, read is not null);
    }

    internal static AssignmentHistoryDetails Entry(Guid location, long sequence)
    {
        var source = new CoverageSourceDetails(Guid.NewGuid(), new(TerritoryLevel.Town, Guid.NewGuid()), "Rathdrum");
        return new(Guid.NewGuid(), sequence, Guid.NewGuid(), location, "Murphy's Pharmacy",
            new(2026, 9, 17, 14, 2, 0, TimeSpan.Zero), new("niamh", "M. Byrne"),
            new(new("colm", "Colm"), source), new(new("aoife", "Aoife"), source), OwnershipChangeCause.TerritoryAssignment, null, "Captured original display");
    }
    private sealed class ReplyHandler(object value, string kind) : HttpMessageHandler
    {
        public string? Path { get; private set; }
        public string? Token { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method); Path = request.RequestUri!.AbsolutePath; Token = request.Headers.Authorization?.Parameter;
            if (kind == "outage") throw new HttpRequestException("Unavailable");
            HttpContent content = kind switch { "malformed-json" => new StringContent("{invalid", System.Text.Encoding.UTF8, "application/json"), "null-json" => JsonContent.Create<object?>(null), _ => JsonContent.Create(value) };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        { Calls++; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)); }
    }
    private sealed class CancelHandler : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromCanceled<HttpResponseMessage>(ct); }
}
