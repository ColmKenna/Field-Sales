using System.Collections;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Directory;
using FieldSales.Api.Ordering;
using FieldSales.Api.Pricing;
using FieldSales.Ordering.Contracts;
using FieldSales.StaffAccess;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using PriceKinds = FieldSales.Pricing.PriceKinds;
using ResolvedPrice = FieldSales.Pricing.ResolvedPrice;

namespace FieldSales.Api.Tests;

/// <summary>Verifies that tier override queries in <see cref="CustomerTierPricing"/> and <see cref="CustomerTierEndpoints"/>
/// are scoped to the requested products, and that blank searches or empty product sets avoid unnecessary SQL queries.</summary>
[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Pricing")]
public sealed class CustomerTierOverrideScopingTests(TabletSnapshotFixture fixture)
    : IClassFixture<TabletSnapshotFixture>, IAsyncLifetime
{
    private const int LargeTierOverrideCount = 1_000;
    private static readonly DateOnly Today = new(2026, 10, 1);
    private static readonly OrderSnapshotRef Morning = new("1.3", new DateTimeOffset(2026, 10, 1, 6, 30, 0, TimeSpan.Zero));
    private readonly TabletSnapshotApplication _app = fixture.Application;
    private bool _initialized;

    public async Task InitializeAsync()
    {
        await _app.ResetAsync();
        _initialized = true;
    }

    public async Task DisposeAsync()
    {
        if (_initialized) await _app.ResetAsync();
    }

    private sealed record SeededCatalogue(
        Guid CustomerId,
        Guid LocationId,
        Guid PriceListTierId,
        Guid PercentageTierId,
        Guid[] ProductIds);

    private async Task<SeededCatalogue> SeedLargeCatalogueAsync(bool withOrders = true)
    {
        Geography places = await _app.SeedGeographyAsync();
        Guid locationId = await _app.CustomerAsync("Hickey's Arklow", places.Arklow.Id, customerName: "Hickey's Pharmacies");
        Guid customerId;
        await using (AsyncServiceScope dirScope = _app.Api.Services.CreateAsyncScope())
        {
            customerId = await dirScope.ServiceProvider.GetRequiredService<DirectoryDbContext>().Locations
                .Where(location => location.Id == locationId).Select(location => location.CustomerId).SingleAsync();
        }

        Category category = await _app.CategoryAsync("Large Catalogue");
        Guid[] productIds = new Guid[LargeTierOverrideCount];

        await using (AsyncServiceScope catScope = _app.Api.Services.CreateAsyncScope())
        {
            CatalogueDbContext db = catScope.ServiceProvider.GetRequiredService<CatalogueDbContext>();
            PriceTier priceList = PriceTier.CreatePriceList("Large Price List 2027");
            PriceTier percentage = PriceTier.CreatePercentage("Large Percent Tier", 8m);
            List<Product> products = new(LargeTierOverrideCount);

            for (int i = 0; i < LargeTierOverrideCount; i++)
            {
                string code = i >= 990 ? $"FIND-{i:D4}" : $"SKU-{i:D4}";
                string name = i >= 990 ? $"Searchable Item {i:D4}" : $"Catalogue Item {i:D4}";
                Product product = Product.Create(code, name, category.Id, 12.50m, Today);
                products.Add(product);
                productIds[i] = product.Id;
                priceList.SetOverride(product.Id, TierTerm.Fixed(10.00m), Today);
                if (i < LargeTierOverrideCount - 1)
                    percentage.SetOverride(product.Id, TierTerm.Percent(10m), Today);
            }

            db.Products.AddRange(products);
            db.PriceTiers.AddRange(priceList, percentage);
            db.CustomerPriceTiers.AddRange(
                new CustomerPriceTier(customerId, priceList.Id),
                new CustomerPriceTier(customerId, percentage.Id));
            await db.SaveChangesAsync();

            if (withOrders)
            {
                // Seed accepted orders for 6 products so mostOrdered picks top 5 (indices 0..4).
                await OrderAsync(locationId, productIds[0], productIds[1], productIds[2], productIds[3], productIds[4], productIds[5]);
                await OrderAsync(locationId, productIds[0], productIds[1], productIds[2], productIds[3], productIds[4]);
            }

            return new(customerId, locationId, priceList.Id, percentage.Id, productIds);
        }
    }

    private async Task OrderAsync(Guid locationId, params Guid[] productIds)
    {
        Guid id = Guid.NewGuid();
        OrderLine[] lines = [.. productIds.Select(productId => new OrderLine(Guid.NewGuid(), productId, "SKU", "Item", 1m, "Each",
            new OrderLinePrice(10.00m, PriceKinds.Tier, "Large Price List 2027",
                [new OrderPriceCandidate(PriceKinds.Tier, "Large Price List 2027", 10.00m, true)]),
            Morning))];
        TabletOrder order = new(OrderContract.Schema, OrderContract.CurrentVersion, id, OrderState.ReadyToSend, locationId, locationId,
            "colm", Today, null, Morning, lines);
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        ReceiveResult received = await scope.ServiceProvider.GetRequiredService<TabletWorkReceiver>().ReceiveOrderAsync(id, "colm",
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(order, OrderJsonContext.Default.TabletOrder)), CancellationToken.None);
        Assert.Equal(ReceiveOutcome.Received, received.Outcome);
        Assert.Equal(1, await scope.ServiceProvider.GetRequiredService<OrderingDbContext>().Orders.Where(row => row.Id == id)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, OrderLifecycleStatus.Accepted)
                .SetProperty(row => row.AcceptedUtc, row => row.ReceivedUtc)));
    }

    private async Task<(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Factory, HttpClient Client)> CreateInterceptedApiAsync(
        SqlQueryRecorder recorder)
    {
        await using AsyncServiceScope scope = _app.Api.Services.CreateAsyncScope();
        string? connectionString = scope.ServiceProvider.GetRequiredService<CatalogueDbContext>().Database.GetConnectionString();
        var factory = _app.Api.WithWebHostBuilder(host => host.ConfigureTestServices(services =>
            services.AddScoped(_ => new CatalogueDbContext(new DbContextOptionsBuilder<CatalogueDbContext>()
                .UseSqlServer(connectionString).AddInterceptors(recorder).Options))));
        HttpClient client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        client.DefaultRequestHeaders.Authorization = new("Bearer", _app.TokenFor("orla", [BusinessRoles.HeadOfficeUser]));
        return (factory, client);
    }

    [Fact]
    public async Task Should_ScopeOverrideRowsToSampledProducts_When_SamplingLargeTier()
    {
        SeededCatalogue seeded = await SeedLargeCatalogueAsync(withOrders: true);
        SqlQueryRecorder recorder = new();
        (var factory, HttpClient client) = await CreateInterceptedApiAsync(recorder);
        await using (factory)
        using (client)
        {
            // Sample with 5 most-ordered + 5 searched = 10 products across 2 large tiers (1,000 overrides each).
            recorder.Clear();
            CustomerPriceSample sample = (await client.GetFromJsonAsync<CustomerPriceSample>(
                $"/pricing/customers/{seeded.CustomerId}/sample?tierId={seeded.PriceListTierId}&tierId={seeded.PercentageTierId}&find=Searchable"))!;

            Assert.Equal(5, sample.MostOrdered.Count);
            Assert.Equal(5, sample.Found.Count);
            Assert.Equal(10, sample.FoundCount);
            Assert.All(sample.MostOrdered, row => Assert.Equal((10.00m, "Large Price List 2027"), (row.CustomerPrice, row.From)));
            Assert.All(sample.Found, row => Assert.Equal((10.00m, "Large Price List 2027"), (row.CustomerPrice, row.From)));

            RecordedCommand tierQuery = Assert.Single(recorder.Commands, cmd => cmd.Sql.Contains("[PriceTierOverrides]", StringComparison.Ordinal));
            Assert.True(tierQuery.RowsRead <= 10 * 2,
                $"Expected at most 10 override rows per tier (20 total), but SQL query read {tierQuery.RowsRead} rows.");
            Assert.Contains("[ProductId]", tierQuery.Sql, StringComparison.Ordinal);

            // Blank find: zero Products search queries, and at most 5 override rows per tier (10 total).
            recorder.Clear();
            CustomerPriceSample blankFind = (await client.GetFromJsonAsync<CustomerPriceSample>(
                $"/pricing/customers/{seeded.CustomerId}/sample?tierId={seeded.PriceListTierId}&tierId={seeded.PercentageTierId}&find="))!;

            Assert.Equal(5, blankFind.MostOrdered.Count);
            Assert.Empty(blankFind.Found);
            Assert.Equal(0, blankFind.FoundCount);
            Assert.DoesNotContain(recorder.Commands, cmd => IsProductSearchQuery(cmd.Sql));

            RecordedCommand blankTierQuery = Assert.Single(recorder.Commands, cmd => cmd.Sql.Contains("[PriceTierOverrides]", StringComparison.Ordinal));
            Assert.True(blankTierQuery.RowsRead <= 5 * 2,
                $"Expected at most 5 override rows per tier (10 total) for blank find, but SQL query read {blankTierQuery.RowsRead} rows.");
        }
    }

    [Fact]
    public async Task Should_SkipTierAndProductQueries_When_SampleWantedSetIsEmpty()
    {
        SeededCatalogue seeded = await SeedLargeCatalogueAsync(withOrders: false);
        SqlQueryRecorder recorder = new();
        (var factory, HttpClient client) = await CreateInterceptedApiAsync(recorder);
        await using (factory)
        using (client)
        {
            recorder.Clear();
            CustomerPriceSample sample = (await client.GetFromJsonAsync<CustomerPriceSample>(
                $"/pricing/customers/{seeded.CustomerId}/sample?tierId={seeded.PriceListTierId}&find=%20%20"))!;

            Assert.Empty(sample.MostOrdered);
            Assert.Empty(sample.Found);
            Assert.Equal(0, sample.FoundCount);
            Assert.Empty(recorder.Commands);

            // Unknown customer still returns 404 NotFound even when wanted would be empty.
            using HttpResponseMessage missing = await client.GetAsync($"/pricing/customers/{Guid.NewGuid()}/sample");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
    }

    [Fact]
    public async Task Should_LoadAtMostOneOverridePerHeldTier_When_ResolvingForLocation()
    {
        SeededCatalogue seeded = await SeedLargeCatalogueAsync(withOrders: false);
        SqlQueryRecorder recorder = new();
        (var factory, _) = await CreateInterceptedApiAsync(recorder);
        await using (factory)
        {
            await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
            CustomerTierPricing pricing = scope.ServiceProvider.GetRequiredService<CustomerTierPricing>();

            // Product 0 has an override in both tiers: PriceList (€10.00) beats Percentage 10% off (€11.25).
            recorder.Clear();
            ResolvedPrice? resolved = await pricing.ResolveForLocationAsync(seeded.LocationId, seeded.ProductIds[0], 1m, Today, CancellationToken.None);
            Assert.NotNull(resolved);
            Assert.Equal((PriceKinds.Tier, "Large Price List 2027", 10.00m), (resolved.Winner.Kind, resolved.Winner.Label, resolved.Winner.Amount));
            Assert.Contains(resolved.Candidates, c => (c.Label, c.Amount) == ("Large Percent Tier", 11.25m));

            RecordedCommand tierQuery = Assert.Single(recorder.Commands, cmd => cmd.Sql.Contains("[PriceTierOverrides]", StringComparison.Ordinal));
            Assert.True(tierQuery.RowsRead <= 2,
                $"Expected at most 1 override row per held tier (2 total), but SQL query read {tierQuery.RowsRead} rows.");
            Assert.Contains("[ProductId]", tierQuery.Sql, StringComparison.Ordinal);

            // Last product has NO override on PercentageTier (falls back to default 8% off = €11.50) and €10.00 on PriceList.
            recorder.Clear();
            ResolvedPrice? fallback = await pricing.ResolveForLocationAsync(seeded.LocationId, seeded.ProductIds[^1], 1m, Today, CancellationToken.None);
            Assert.NotNull(fallback);
            Assert.Equal((PriceKinds.Tier, "Large Price List 2027", 10.00m), (fallback.Winner.Kind, fallback.Winner.Label, fallback.Winner.Amount));
            Assert.Contains(fallback.Candidates, c => (c.Label, c.Amount) == ("Large Percent Tier", 11.50m));

            // Null behavior preserved for unknown location and unknown product.
            Assert.Null(await pricing.ResolveForLocationAsync(Guid.NewGuid(), seeded.ProductIds[0], 1m, Today, CancellationToken.None));
            Assert.Null(await pricing.ResolveForLocationAsync(seeded.LocationId, Guid.NewGuid(), 1m, Today, CancellationToken.None));

            // Unscoped EngineTiersAsync overload still returns all 1,000 overrides.
            recorder.Clear();
            FieldSales.Pricing.PriceTier[] unscoped = await pricing.EngineTiersAsync([seeded.PriceListTierId], CancellationToken.None);
            var priceList = Assert.IsType<FieldSales.Pricing.PriceListTier>(Assert.Single(unscoped));
            Assert.Equal(LargeTierOverrideCount, priceList.Prices.Count);
        }
    }

    private static bool IsProductSearchQuery(string sql) =>
        sql.Contains("[Products]", StringComparison.Ordinal)
        && (sql.Contains("CHARINDEX", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("LIKE", StringComparison.OrdinalIgnoreCase)
            || sql.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase));

    private sealed class RecordedCommand(string sql)
    {
        private int _rowsRead;
        public string Sql { get; } = sql;
        public int RowsRead => Volatile.Read(ref _rowsRead);
        public void IncrementRow() => Interlocked.Increment(ref _rowsRead);
    }

    private sealed class SqlQueryRecorder : DbCommandInterceptor
    {
        private readonly ConcurrentQueue<RecordedCommand> _commands = new();

        public IReadOnlyList<RecordedCommand> Commands => [.. _commands];

        public void Clear()
        {
            while (_commands.TryDequeue(out _)) { }
        }

        public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
        {
            RecordedCommand entry = new(command.CommandText);
            _commands.Enqueue(entry);
            return new CountingDbDataReader(result, entry);
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default)
        {
            RecordedCommand entry = new(command.CommandText);
            _commands.Enqueue(entry);
            return ValueTask.FromResult<DbDataReader>(new CountingDbDataReader(result, entry));
        }

        public override object? ScalarExecuted(DbCommand command, CommandExecutedEventData eventData, object? result)
        {
            RecordedCommand entry = new(command.CommandText);
            entry.IncrementRow();
            _commands.Enqueue(entry);
            return result;
        }

        public override ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            object? result, CancellationToken cancellationToken = default)
        {
            RecordedCommand entry = new(command.CommandText);
            entry.IncrementRow();
            _commands.Enqueue(entry);
            return ValueTask.FromResult(result);
        }
    }

    private sealed class CountingDbDataReader(DbDataReader inner, RecordedCommand entry) : DbDataReader
    {
        public override bool Read()
        {
            bool read = inner.Read();
            if (read) entry.IncrementRow();
            return read;
        }

        public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            bool read = await inner.ReadAsync(cancellationToken);
            if (read) entry.IncrementRow();
            return read;
        }

        public override int Depth => inner.Depth;
        public override int FieldCount => inner.FieldCount;
        public override bool HasRows => inner.HasRows;
        public override bool IsClosed => inner.IsClosed;
        public override int RecordsAffected => inner.RecordsAffected;
        public override object this[int ordinal] => inner[ordinal];
        public override object this[string name] => inner[name];
        public override bool GetBoolean(int ordinal) => inner.GetBoolean(ordinal);
        public override byte GetByte(int ordinal) => inner.GetByte(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) => inner.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        public override char GetChar(int ordinal) => inner.GetChar(ordinal);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) => inner.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);
        public override string GetDataTypeName(int ordinal) => inner.GetDataTypeName(ordinal);
        public override DateTime GetDateTime(int ordinal) => inner.GetDateTime(ordinal);
        public override decimal GetDecimal(int ordinal) => inner.GetDecimal(ordinal);
        public override double GetDouble(int ordinal) => inner.GetDouble(ordinal);
        public override IEnumerator GetEnumerator() => inner.GetEnumerator();
        public override Type GetFieldType(int ordinal) => inner.GetFieldType(ordinal);
        public override float GetFloat(int ordinal) => inner.GetFloat(ordinal);
        public override Guid GetGuid(int ordinal) => inner.GetGuid(ordinal);
        public override short GetInt16(int ordinal) => inner.GetInt16(ordinal);
        public override int GetInt32(int ordinal) => inner.GetInt32(ordinal);
        public override long GetInt64(int ordinal) => inner.GetInt64(ordinal);
        public override string GetName(int ordinal) => inner.GetName(ordinal);
        public override int GetOrdinal(string name) => inner.GetOrdinal(name);
        public override string GetString(int ordinal) => inner.GetString(ordinal);
        public override object GetValue(int ordinal) => inner.GetValue(ordinal);
        public override int GetValues(object[] values) => inner.GetValues(values);
        public override bool IsDBNull(int ordinal) => inner.IsDBNull(ordinal);
        public override Task<bool> IsDBNullAsync(int ordinal, CancellationToken cancellationToken) => inner.IsDBNullAsync(ordinal, cancellationToken);
        public override T GetFieldValue<T>(int ordinal) => inner.GetFieldValue<T>(ordinal);
        public override Task<T> GetFieldValueAsync<T>(int ordinal, CancellationToken cancellationToken) => inner.GetFieldValueAsync<T>(ordinal, cancellationToken);
        public override bool NextResult() => inner.NextResult();
        public override Task<bool> NextResultAsync(CancellationToken cancellationToken) => inner.NextResultAsync(cancellationToken);
        public override DataTable? GetSchemaTable() => inner.GetSchemaTable();
        public override void Close() => inner.Close();
        public override Task CloseAsync() => inner.CloseAsync();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
