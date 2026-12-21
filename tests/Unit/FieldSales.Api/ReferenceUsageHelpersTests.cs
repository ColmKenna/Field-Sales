using FieldSales.Api;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Directory;
using FieldSales.ReferenceData;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class ReferenceUsageHelpersTests
{
    [Fact]
    public async Task Should_AggregateMultipleSourcesAndDeduplicateIds_When_ReadingMany()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        StubUsageSource products = new("products", "brands", ids => ids.ToDictionary(id => id, id => new ReferenceCount("products", "product", "products", id == first ? 2 : 0)));
        StubUsageSource permissions = new("permissions", "brands", ids => ids.ToDictionary(id => id, id => new ReferenceCount("permissions", "permission", "permissions", id == second ? 1 : 0)));

        IReadOnlyDictionary<Guid, ReferenceUsage> usages = await ReferenceUsageAggregator.ReadManyAsync(
            "brands", [first, second, first], [products, permissions], CancellationToken.None);

        Assert.Equal(2, usages.Count);
        Assert.Equal([first, second], products.LastIds);
        Assert.Equal("Used by 2 products", usages[first].Description);
        Assert.Equal("Used by 1 permission", usages[second].Description);
    }

    [Fact]
    public async Task Should_ReturnEmptyDictionaryWithoutCallingSources_When_IdsAreEmpty()
    {
        int calls = 0;
        StubUsageSource source = new("products", "brands", _ => { calls++; return new Dictionary<Guid, ReferenceCount>(); });

        IReadOnlyDictionary<Guid, ReferenceUsage> usages = await ReferenceUsageAggregator.ReadManyAsync(
            "brands", [], [source], CancellationToken.None);

        Assert.Empty(usages);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Should_ThrowInvalidOperationException_When_BatchCountIsIncomplete()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        StubUsageSource incomplete = new("products", "brands", _ => new Dictionary<Guid, ReferenceCount>
        {
            [first] = new("products", "product", "products", 1)
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ReferenceUsageAggregator.ReadManyAsync("brands", [first, second], [incomplete], CancellationToken.None));
    }

    [Fact]
    public async Task Should_ThrowInvalidOperationException_When_ReturnedSourceKeyDoesNotMatch()
    {
        Guid id = Guid.NewGuid();
        StubUsageSource mismatched = new("products", "brands", _ => new Dictionary<Guid, ReferenceCount>
        {
            [id] = new("other", "product", "products", 1)
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ReferenceUsageAggregator.ReadManyAsync("brands", [id], [mismatched], CancellationToken.None));
    }

    [Fact]
    public async Task Should_SuppressZeroTerritoryAssignmentCounts_When_ReadingGeographyUsage()
    {
        Guid unusedTown = Guid.NewGuid();
        Guid assignedTown = Guid.NewGuid();
        StubUsageSource locations = new("locations", "towns", ids => ids.ToDictionary(id => id, _ => new ReferenceCount("locations", "location", "locations", 0)));
        StubUsageSource assignments = new(TerritoryGeographyUsageSource.Key, "towns", ids => ids.ToDictionary(id => id,
            id => new ReferenceCount(TerritoryGeographyUsageSource.Key, "territory assignment", "territory assignments", id == assignedTown ? 2 : 0)));
        GeographyUsageReader reader = new([locations, assignments]);

        IReadOnlyDictionary<Guid, ReferenceUsage> usages = await reader.ReadManyAsync("towns", [unusedTown, assignedTown], CancellationToken.None);

        Assert.Single(usages[unusedTown].Counts);
        Assert.Equal("locations", usages[unusedTown].Counts[0].SourceKey);
        Assert.Equal(2, usages[assignedTown].Counts.Count);
        Assert.Equal("Used by 2 territory assignments", usages[assignedTown].Description);
    }

    [Fact]
    public async Task Should_ExposeConfiguredMetadataAndShortCircuitEmptyBatch_When_UsingForeignKeyUsageSource()
    {
        ForeignKeyUsageSource<County> nonNullable = new(() => Array.Empty<County>().AsQueryable(),
            county => county.RegionId, "counties", "regions", "county", "counties");
        ForeignKeyUsageSource<Location> nullable = new(() => Array.Empty<Location>().AsQueryable(),
            location => location.LocationTypeId, "locations", ReferenceListKeys.LocationTypes, "location", "locations");

        Assert.Equal("counties", nonNullable.SourceKey);
        Assert.True(nonNullable.Supports("regions"));
        Assert.False(nonNullable.Supports("counties"));
        Assert.Empty(await nonNullable.CountManyAsync("regions", [], CancellationToken.None));

        Assert.Equal("locations", nullable.SourceKey);
        Assert.True(nullable.Supports(ReferenceListKeys.LocationTypes));
        Assert.False(nullable.Supports(ReferenceListKeys.ContactTypes));
        Assert.Empty(await nullable.CountManyAsync(ReferenceListKeys.LocationTypes, [], CancellationToken.None));
    }

    private sealed class StubUsageSource(
        string sourceKey,
        string supportedListKey,
        Func<IReadOnlyList<Guid>, IReadOnlyDictionary<Guid, ReferenceCount>> countMany) : IReferenceUsageSource
    {
        public IReadOnlyList<Guid> LastIds { get; private set; } = [];
        public string SourceKey => sourceKey;
        public bool Supports(string listKey) => listKey == supportedListKey;
        public Task<ReferenceCount> CountAsync(ReferenceItemKey item, CancellationToken cancellationToken) =>
            Task.FromResult(countMany([item.ItemId])[item.ItemId]);
        public Task<IReadOnlyDictionary<Guid, ReferenceCount>> CountManyAsync(string listKey, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
        {
            LastIds = ids;
            return Task.FromResult(countMany(ids));
        }
    }
}
