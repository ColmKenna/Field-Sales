extern alias CatalogueApi;

using System.Data.Common;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using FieldSales.Directory.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit.Abstractions;
using DirectoryDbContext = CatalogueApi::FieldSales.Api.Directory.DirectoryDbContext;

namespace FieldSales.Web.Tests;

public sealed class SqlQueryCounterInterceptor : DbCommandInterceptor
{
    private int _enabled;
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public IDisposable Measure()
    {
        Interlocked.Exchange(ref _count, 0);
        Interlocked.Exchange(ref _enabled, 1);
        return new Scope(this);
    }

    private void Stop() => Interlocked.Exchange(ref _enabled, 0);

    private void Record()
    {
        if (Volatile.Read(ref _enabled) != 0)
            Interlocked.Increment(ref _count);
    }

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
    {
        Record();
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Record();
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        Record();
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Record();
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<object> result)
    {
        Record();
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Record();
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }

    private sealed class Scope(SqlQueryCounterInterceptor owner) : IDisposable
    {
        public void Dispose() => owner.Stop();
    }
}

public sealed class ContactBatchQueryApplication(DirectorySqlServerFixture sql) : GeographyApplication(sql)
{
    public SqlQueryCounterInterceptor QueryCounter { get; } = new();
    protected override bool UseTestLocationUsage => false;

    protected override void ConfigureAdditionalServices(IServiceCollection services, string connectionString)
    {
        services.RemoveAll<DirectoryDbContext>();
        services.AddScoped(_ => new DirectoryDbContext(
            new DbContextOptionsBuilder<DirectoryDbContext>()
                .UseSqlServer(connectionString)
                .AddInterceptors(QueryCounter)
                .Options));
    }

    public async Task ResetContactsAsync()
    {
        await using (var scope = Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DirectoryDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("""
                DISABLE TRIGGER [TR_Locations_MainGuard] ON [Locations];
                UPDATE [Locations] SET RetiredMainContactId=NULL;
                ALTER TABLE [Locations] NOCHECK CONSTRAINT [FK_Locations_MainContactLink];
                DELETE FROM [LocationContacts];
                UPDATE [Locations] SET MainContactId=NULL;
                ALTER TABLE [Locations] WITH CHECK CHECK CONSTRAINT [FK_Locations_MainContactLink];
                DELETE FROM [Contacts];
                ENABLE TRIGGER [TR_Locations_MainGuard] ON [Locations];
                """);
            await transaction.CommitAsync();
        }
        await ResetAsync();
    }
}

[Collection(DirectorySqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Directory")]
public sealed class ContactBatchQueryIntegrationTests(ContactBatchQueryApplication app, ITestOutputHelper output)
    : IClassFixture<ContactBatchQueryApplication>
{
    private const string Contacts = "/directory/contacts";
    private const string Types = "/directory/reference-data/contact-types";
    private sealed record Seed(Guid TypeId, Guid[] Locations);

    [Fact]
    public async Task Should_RunTwoSqlQueries_When_FindingContactWithOneOrTwentyLocations()
    {
        await app.ResetContactsAsync();
        using var api = app.CreateApiClient();
        var seed = await SeedAsync(api, 20);

        var single = await CreateContactAsync(api, seed.TypeId, "Single Location Contact", [seed.Locations[0]]);
        var multi = await CreateContactAsync(api, seed.TypeId, "Twenty Location Contact", seed.Locations);

        ContactDetails singleDetails;
        int singleQueries;
        using (app.QueryCounter.Measure())
        {
            singleDetails = (await api.GetFromJsonAsync<ContactDetails>($"{Contacts}/{single.Id}"))!;
            singleQueries = app.QueryCounter.Count;
        }

        ContactDetails multiDetails;
        int multiQueries;
        using (app.QueryCounter.Measure())
        {
            multiDetails = (await api.GetFromJsonAsync<ContactDetails>($"{Contacts}/{multi.Id}"))!;
            multiQueries = app.QueryCounter.Count;
        }

        Assert.Equal(2, singleQueries);
        Assert.Equal(2, multiQueries);
        Assert.Single(singleDetails.Locations);
        Assert.Equal(20, multiDetails.Locations.Count);
        Assert.Equal(
            multiDetails.Locations.OrderBy(l => l.Name, StringComparer.Ordinal).ThenBy(l => l.LocationId).Select(l => l.LocationId).ToArray(),
            multiDetails.Locations.Select(l => l.LocationId).ToArray());
        Assert.All(multiDetails.Locations, loc =>
        {
            Assert.Equal(loc.LocationId != seed.Locations[0], loc.IsMain);
            Assert.False(string.IsNullOrWhiteSpace(loc.LocationVersion));
            Assert.Contains("—", loc.Town.Label);
        });
    }

    [Fact]
    public async Task Should_RunConstantSqlQueries_When_CreatingEditingRetiringAndRemovingContactsAcrossOneOrTwentyLocations()
    {
        await app.ResetContactsAsync();
        using var api = app.CreateApiClient();
        var seed = await SeedAsync(api, 20);

        // Pre-seed a Main contact on every location so RemoveAsync can unlink a non-Main contact cleanly.
        _ = await CreateContactAsync(api, seed.TypeId, "Existing Main", seed.Locations);

        var one = await MeasureWriteOperationsAsync(api, seed.TypeId, [seed.Locations[0]], "One");
        var twenty = await MeasureWriteOperationsAsync(api, seed.TypeId, seed.Locations, "Twenty");

        // Also measure RetireAsync when the contact IS Main at all L locations (writes all L rows).
        await app.ResetContactsAsync();
        var retireSeed = await SeedAsync(api, 20);
        int retireMainOne = await MeasureMainRetireAsync(api, retireSeed.TypeId, [retireSeed.Locations[0]], "Main One");
        await app.ResetContactsAsync();
        var retireSeed20 = await SeedAsync(api, 20);
        int retireMainTwenty = await MeasureMainRetireAsync(api, retireSeed20.TypeId, retireSeed20.Locations, "Main Twenty");

        output.WriteLine($"L=1  -> Create={one.Create}, Edit={one.Edit}, Remove={one.Remove}, Retire(non-main)={one.Retire}, Retire(main)={retireMainOne}");
        output.WriteLine($"L=20 -> Create={twenty.Create}, Edit={twenty.Edit}, Remove={twenty.Remove}, Retire(non-main)={twenty.Retire}, Retire(main)={retireMainTwenty}");

        Assert.Equal(one.Create, twenty.Create);
        Assert.Equal(one.Edit, twenty.Edit);
        Assert.Equal(one.Remove, twenty.Remove);
        Assert.Equal(one.Retire, twenty.Retire);
        Assert.Equal(retireMainOne, retireMainTwenty);
        Assert.True(twenty.Create <= 10, $"Expected constant Create query count, got {twenty.Create}");
        Assert.True(twenty.Edit <= 10, $"Expected constant Edit query count, got {twenty.Edit}");
        Assert.True(twenty.Remove <= 10, $"Expected constant Remove query count, got {twenty.Remove}");
        Assert.True(retireMainTwenty <= 10, $"Expected constant Retire(main) query count, got {retireMainTwenty}");
    }

    [Fact]
    public async Task Should_RejectCreateWithExistingValidationMessage_When_AnyLocationIdIsMissing()
    {
        await app.ResetContactsAsync();
        using var api = app.CreateApiClient();
        var seed = await SeedAsync(api, 3);

        using var response = await api.PostAsJsonAsync(Contacts,
            new CreateContactRequest("Missing Location", seed.TypeId, [seed.Locations[0], Guid.NewGuid(), seed.Locations[2]]));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<ContactDirectoryError>())!;
        Assert.Equal("LocationIds", error.Field);
        Assert.Equal("Choose existing locations.", error.Error);
    }

    [Fact]
    public async Task Should_AvoidDeadlocksAndRejectStaleVersions_When_OverlappingMultiLocationWritesRunConcurrently()
    {
        await app.ResetContactsAsync();
        using var api = app.CreateApiClient();
        var seed = await SeedAsync(api, 10);

        // Concurrent creates with overlapping location sets in opposite/shuffled orders must not deadlock.
        Guid[] forward = seed.Locations;
        Guid[] reversed = seed.Locations.Reverse().ToArray();
        Guid[] interleaved = seed.Locations.Where((_, i) => i % 2 == 0).Concat(seed.Locations.Where((_, i) => i % 2 == 1)).ToArray();
        Guid[] shifted = seed.Locations.Skip(5).Concat(seed.Locations.Take(5)).ToArray();

        HttpResponseMessage[] createResponses = await Task.WhenAll(
            api.PostAsJsonAsync(Contacts, new CreateContactRequest("Concurrent A", seed.TypeId, forward)),
            api.PostAsJsonAsync(Contacts, new CreateContactRequest("Concurrent B", seed.TypeId, reversed)),
            api.PostAsJsonAsync(Contacts, new CreateContactRequest("Concurrent C", seed.TypeId, interleaved)),
            api.PostAsJsonAsync(Contacts, new CreateContactRequest("Concurrent D", seed.TypeId, shifted)));
        ContactDetails[] created;
        try
        {
            Assert.All(createResponses, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
            created = (await Task.WhenAll(createResponses.Select(r => r.Content.ReadFromJsonAsync<ContactDetails>())))
                .Select(c => c!).ToArray();
        }
        finally
        {
            foreach (var r in createResponses) r.Dispose();
        }

        // Concurrent edits on distinct non-Main contacts sharing all 10 locations must not deadlock.
        ContactDetails[] nonMain = created.Where(c => c.Locations.All(l => !l.IsMain)).ToArray();
        Assert.True(nonMain.Length >= 2);
        HttpResponseMessage[] editResponses = await Task.WhenAll(
            nonMain.Select((contact, index) => api.PutAsJsonAsync(
                $"{Contacts}/{contact.Id}",
                new EditContactRequest($"{contact.Name} Edited {index}", seed.TypeId, null, null, ContactStatus.Active, contact.Version))));
        try
        {
            Assert.All(editResponses, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        }
        finally
        {
            foreach (var r in editResponses) r.Dispose();
        }

        // Stale LocationVersion on RetireAsync must still return 409 Conflict.
        var fresh = (await api.GetFromJsonAsync<ContactDetails>($"{Contacts}/{created[0].Id}"))!;
        var staleAffected = fresh.Locations.Select(l => new ContactLocationVersion(l.LocationId, l.LocationVersion)).ToArray();

        // Advance versions on all locations by editing another contact linked to the same locations.
        var secondFresh = (await api.GetFromJsonAsync<ContactDetails>($"{Contacts}/{created[1].Id}"))!;
        using var bump = await api.PutAsJsonAsync($"{Contacts}/{secondFresh.Id}",
            new EditContactRequest("Concurrent B Bumped", seed.TypeId, null, null, ContactStatus.Active, secondFresh.Version));
        Assert.Equal(HttpStatusCode.OK, bump.StatusCode);

        using var staleRetire = await api.PostAsJsonAsync($"{Contacts}/{fresh.Id}/retire",
            new RetireMainContactRequest(fresh.Version, staleAffected));
        Assert.Equal(HttpStatusCode.Conflict, staleRetire.StatusCode);

        // Stale LocationVersion on RemoveAsync must still return 409 Conflict.
        using var staleRemove = await api.PostAsJsonAsync(
            $"/directory/locations/{fresh.Locations[0].LocationId}/contacts/{fresh.Id}/remove",
            new RemoveLocationContactRequest(fresh.Version, staleAffected[0].Version, NoReplacementYet: true, AffectedLocations: staleAffected));
        Assert.Equal(HttpStatusCode.Conflict, staleRemove.StatusCode);
    }

    [Fact]
    [Trait("Benchmark", "ContactBatch")]
    public async Task Benchmark_TwentyLocationContactOperations()
    {
        await app.ResetContactsAsync();
        using var api = app.CreateApiClient();
        var seed = await SeedAsync(api, 20);

        const int findIterations = 20;
        const int writeIterations = 10;

        List<double> findMs = [];
        List<double> createMs = [];
        List<double> editMs = [];
        List<double> retireMs = [];
        int findQueries = 0, createQueries = 0, editQueries = 0, retireQueries = 0;

        // Warm-up
        var warm = await CreateContactAsync(api, seed.TypeId, "Warmup", seed.Locations);
        _ = await api.GetFromJsonAsync<ContactDetails>($"{Contacts}/{warm.Id}");

        for (int i = 0; i < findIterations; i++)
        {
            var sw = Stopwatch.StartNew();
            using (app.QueryCounter.Measure())
            {
                _ = await api.GetFromJsonAsync<ContactDetails>($"{Contacts}/{warm.Id}");
                findQueries = app.QueryCounter.Count;
            }
            sw.Stop();
            findMs.Add(sw.Elapsed.TotalMilliseconds);
        }

        for (int i = 0; i < writeIterations; i++)
        {
            ContactDetails created;
            var sw = Stopwatch.StartNew();
            using (app.QueryCounter.Measure())
            {
                created = await CreateContactAsync(api, seed.TypeId, $"Bench {i}", seed.Locations);
                createQueries = app.QueryCounter.Count;
            }
            sw.Stop();
            createMs.Add(sw.Elapsed.TotalMilliseconds);

            ContactDetails edited;
            sw.Restart();
            using (app.QueryCounter.Measure())
            {
                using var editResp = await api.PutAsJsonAsync($"{Contacts}/{created.Id}",
                    new EditContactRequest($"Bench {i} Edited", seed.TypeId, null, null, ContactStatus.Active, created.Version));
                Assert.Equal(HttpStatusCode.OK, editResp.StatusCode);
                edited = (await editResp.Content.ReadFromJsonAsync<ContactDetails>())!;
                editQueries = app.QueryCounter.Count;
            }
            sw.Stop();
            editMs.Add(sw.Elapsed.TotalMilliseconds);

            var affected = edited.Locations.Select(l => new ContactLocationVersion(l.LocationId, l.LocationVersion)).ToArray();
            sw.Restart();
            using (app.QueryCounter.Measure())
            {
                using var retireResp = await api.PostAsJsonAsync($"{Contacts}/{edited.Id}/retire",
                    new RetireMainContactRequest(edited.Version, affected));
                Assert.Equal(HttpStatusCode.OK, retireResp.StatusCode);
                retireQueries = app.QueryCounter.Count;
            }
            sw.Stop();
            retireMs.Add(sw.Elapsed.TotalMilliseconds);
        }

        output.WriteLine($"[BENCHMARK L=20] FindAsync:   queries={findQueries}, p50={Percentile(findMs, 50):F2}ms, p95={Percentile(findMs, 95):F2}ms");
        output.WriteLine($"[BENCHMARK L=20] CreateAsync: queries={createQueries}, p50={Percentile(createMs, 50):F2}ms, p95={Percentile(createMs, 95):F2}ms");
        output.WriteLine($"[BENCHMARK L=20] EditAsync:   queries={editQueries}, p50={Percentile(editMs, 50):F2}ms, p95={Percentile(editMs, 95):F2}ms");
        output.WriteLine($"[BENCHMARK L=20] RetireAsync: queries={retireQueries}, p50={Percentile(retireMs, 50):F2}ms, p95={Percentile(retireMs, 95):F2}ms");
    }

    private sealed record WriteCounts(int Create, int Edit, int Remove, int Retire);

    private async Task<WriteCounts> MeasureWriteOperationsAsync(HttpClient api, Guid typeId, Guid[] locations, string prefix)
    {
        ContactDetails created;
        int createQueries;
        using (app.QueryCounter.Measure())
        {
            created = await CreateContactAsync(api, typeId, $"{prefix} Contact", locations);
            createQueries = app.QueryCounter.Count;
        }

        ContactDetails edited;
        int editQueries;
        using (app.QueryCounter.Measure())
        {
            using var editResponse = await api.PutAsJsonAsync($"{Contacts}/{created.Id}",
                new EditContactRequest($"{prefix} Contact Edited", typeId, null, null, ContactStatus.Active, created.Version));
            Assert.Equal(HttpStatusCode.OK, editResponse.StatusCode);
            edited = (await editResponse.Content.ReadFromJsonAsync<ContactDetails>())!;
            editQueries = app.QueryCounter.Count;
        }

        // Measure RemoveAsync on a non-Main contact (unlinking 1 location while linked to L locations).
        int removeQueries;
        using (app.QueryCounter.Measure())
        {
            using var removeResponse = await api.PostAsJsonAsync(
                $"/directory/locations/{edited.Locations[0].LocationId}/contacts/{edited.Id}/remove",
                new RemoveLocationContactRequest(edited.Version, edited.Locations[0].LocationVersion));
            Assert.Equal(HttpStatusCode.OK, removeResponse.StatusCode);
            removeQueries = app.QueryCounter.Count;
        }

        // Create a separate contact to measure RetireAsync across all L locations.
        var toRetire = await CreateContactAsync(api, typeId, $"{prefix} Retire Target", locations);
        var affected = toRetire.Locations.Select(l => new ContactLocationVersion(l.LocationId, l.LocationVersion)).ToArray();
        int retireQueries;
        using (app.QueryCounter.Measure())
        {
            using var retireResponse = await api.PostAsJsonAsync($"{Contacts}/{toRetire.Id}/retire",
                new RetireMainContactRequest(toRetire.Version, affected));
            Assert.Equal(HttpStatusCode.OK, retireResponse.StatusCode);
            retireQueries = app.QueryCounter.Count;
        }

        return new(createQueries, editQueries, removeQueries, retireQueries);
    }

    private async Task<int> MeasureMainRetireAsync(HttpClient api, Guid typeId, Guid[] locations, string name)
    {
        var main = await CreateContactAsync(api, typeId, name, locations);
        Assert.All(main.Locations, loc => Assert.True(loc.IsMain));
        var affected = main.Locations.Select(l => new ContactLocationVersion(l.LocationId, l.LocationVersion)).ToArray();
        using (app.QueryCounter.Measure())
        {
            using var retireResponse = await api.PostAsJsonAsync($"{Contacts}/{main.Id}/retire",
                new RetireMainContactRequest(main.Version, affected));
            Assert.Equal(HttpStatusCode.OK, retireResponse.StatusCode);
            var retired = (await retireResponse.Content.ReadFromJsonAsync<MainContactRetirementResult>())!;
            Assert.Equal(locations.Length, retired.FlaggedLocations.Count);
            return app.QueryCounter.Count;
        }
    }

    private static double Percentile(List<double> values, int percentile)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        int index = (int)Math.Ceiling(percentile / 100.0 * sorted.Length) - 1;
        return sorted[Math.Clamp(index, 0, sorted.Length - 1)];
    }

    private static async Task<Seed> SeedAsync(HttpClient api, int locationCount)
    {
        using var regionResp = await api.PostAsJsonAsync("/directory/geography/regions", new CreateGeographyRequest("Leinster"));
        var region = (await regionResp.Content.ReadFromJsonAsync<GeographyItem>())!;
        using var countyResp = await api.PostAsJsonAsync("/directory/geography/counties", new CreateGeographyRequest("Wicklow", region.Id));
        var county = (await countyResp.Content.ReadFromJsonAsync<GeographyItem>())!;
        using var townResp = await api.PostAsJsonAsync("/directory/geography/towns", new CreateGeographyRequest("Rathdrum", county.Id));
        var town = (await townResp.Content.ReadFromJsonAsync<GeographyItem>())!;
        using var typeResp = await api.PostAsJsonAsync(Types, new SaveDirectoryTypeRequest("Pharmacist"));
        var type = (await typeResp.Content.ReadFromJsonAsync<DirectoryTypeChoice>())!;

        using var customerResp = await api.PostAsJsonAsync("/directory/customers",
            new CreateCustomerRequest("Batch Test Group", new("Shop 01", town.Id)));
        Assert.Equal(HttpStatusCode.Created, customerResp.StatusCode);
        var customer = (await customerResp.Content.ReadFromJsonAsync<CustomerDetails>())!;

        List<Guid> locations = [customer.Locations[0].Id];
        for (int i = 2; i <= locationCount; i++)
        {
            using var locResp = await api.PostAsJsonAsync($"/directory/customers/{customer.Id}/locations",
                new CreateLocationRequest($"Shop {i:D2}", town.Id));
            Assert.Equal(HttpStatusCode.Created, locResp.StatusCode);
            locations.Add((await locResp.Content.ReadFromJsonAsync<LocationDetails>())!.Id);
        }

        return new(type.Id, locations.ToArray());
    }

    private static async Task<ContactDetails> CreateContactAsync(HttpClient api, Guid typeId, string name, Guid[] locations)
    {
        using var response = await api.PostAsJsonAsync(Contacts, new CreateContactRequest(name, typeId, locations));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ContactDetails>())!;
    }
}
