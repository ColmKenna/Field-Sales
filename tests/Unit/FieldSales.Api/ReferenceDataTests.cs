using FieldSales.ReferenceData;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class ReferenceDataTests
{
    [Theory]
    [InlineData(ReferenceListKeys.LocationTypes, true)]
    [InlineData(ReferenceListKeys.ContactTypes, true)]
    [InlineData(ReferenceListKeys.Brands, false)]
    [InlineData(ReferenceListKeys.Profiles, false)]
    [InlineData(ReferenceListKeys.AttributeNames, false)]
    [InlineData(ReferenceListKeys.Suppliers, false)]
    [InlineData(ReferenceListKeys.RestrictionGroups, false)]
    [InlineData("unknown", false)]
    public void Should_IdentifyDirectoryTypeKeys_When_CheckingReferenceListKeys(string key, bool expected) =>
        Assert.Equal(expected, ReferenceListKeys.IsDirectoryType(key));

    [Fact]
    public void Should_IncludeAllListsInSwitcherLists_When_ReadingReferenceListKeys()
    {
        Assert.Equal([ReferenceListKeys.LocationTypes, ReferenceListKeys.ContactTypes],
            ReferenceListKeys.DirectoryTypes.Select(d => d.Key));
        Assert.Equal(7, ReferenceListKeys.SwitcherLists.Count);
        Assert.Contains(ReferenceListKeys.SwitcherLists, d => d.Key == ReferenceListKeys.Brands);
        Assert.Contains(ReferenceListKeys.SwitcherLists, d => d.Key == ReferenceListKeys.RestrictionGroups);
        Assert.Contains(ReferenceListKeys.SwitcherLists, d => d.Key == ReferenceListKeys.ContactTypes);
    }

    [Theory]
    [InlineData(ReferenceAction.Delete, "Delete")]
    [InlineData(ReferenceAction.Archive, "Archive")]
    [InlineData(ReferenceAction.Unarchive, "Un-archive")]
    public void Should_FormatReferenceActionLabels_When_ActionIsValid(ReferenceAction action, string expected) =>
        Assert.Equal(expected, action.ToLabel());

    [Fact]
    public void Should_ThrowArgumentOutOfRangeException_When_ReferenceActionIsInvalid() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ((ReferenceAction)99).ToLabel());

    [Theory]
    [InlineData(true, 0, ReferenceAction.Unarchive)]
    [InlineData(true, 3, ReferenceAction.Unarchive)]
    [InlineData(false, 0, ReferenceAction.Delete)]
    [InlineData(false, 2, ReferenceAction.Archive)]
    public void Should_DecideRetirementAction_When_EvaluatingArchivedAndUsage(bool isArchived, long count, ReferenceAction expected)
    {
        ReferenceUsage usage = new([new("products", "product", "products", count)]);

        ReferenceAction decision = ReferenceRetirementPolicy.Decide(isArchived, usage);

        Assert.Equal(expected, decision);
    }

    [Fact]
    public void Should_FormatUsageDescription_When_ZeroOneTwoOrThreeSourcesHaveCounts()
    {
        ReferenceUsage none = new([]);
        ReferenceUsage oneSingular = new([new("products", "product", "products", 1), new("orders", "order", "orders", 0)]);
        ReferenceUsage onePlural = new([new("products", "product", "products", 2)]);
        ReferenceUsage two = new([new("products", "product", "products", 1), new("orders", "order", "orders", 3)]);
        ReferenceUsage three = new([
            new("products", "product", "products", 1),
            new("orders", "order", "orders", 2),
            new("quotes", "quote", "quotes", 1)
        ]);

        Assert.False(none.IsUsed);
        Assert.Equal("Not used yet", none.Description);
        Assert.Equal("Used by 1 product", oneSingular.Description);
        Assert.Equal("Used by 2 products", onePlural.Description);
        Assert.Equal("Used by 1 product and 3 orders", two.Description);
        Assert.Equal("Used by 1 product, 2 orders and 1 quote", three.Description);
    }

    [Fact]
    public void Should_RejectInvalidReferenceUsageCounts_When_ConstructingReferenceUsage()
    {
        Assert.Throws<ArgumentNullException>(() => new ReferenceUsage(null!));
        Assert.Throws<ArgumentException>(() => new ReferenceUsage([null!]));
        Assert.Throws<ArgumentException>(() => new ReferenceUsage([new("products", "product", "products", -1)]));
        Assert.Throws<ArgumentException>(() => new ReferenceUsage([new(" ", "product", "products", 1)]));
        Assert.Throws<ArgumentException>(() => new ReferenceUsage([new("products", " ", "products", 1)]));
        Assert.Throws<ArgumentException>(() => new ReferenceUsage([new("products", "product", " ", 1)]));
        Assert.Throws<ArgumentException>(() => new ReferenceUsage([
            new("products", "product", "products", 1),
            new("products", "product", "products", 2)
        ]));
    }

    [Fact]
    public void Should_DescribeActionNotesOnlyWhenMatchingSourceHasCount_When_CallingNotesFor()
    {
        ReferenceActionNote archiveZero = new(ReferenceAction.Archive, "permissions", "permission kept", "permissions kept");
        ReferenceActionNote archiveOne = new(ReferenceAction.Archive, "products", "product hidden", "products hidden");
        ReferenceActionNote deleteOther = new(ReferenceAction.Delete, "products", "product deleted", "products deleted");
        ReferenceListDefinition definition = new(
            ReferenceListKeys.RestrictionGroups,
            "Restriction Group",
            "Restriction Groups",
            ["products"],
            [archiveZero, archiveOne, deleteOther]);
        ReferenceUsage usage = new([
            new("products", "product", "products", 3),
            new("permissions", "permission", "permissions", 0)
        ]);

        Assert.Null(archiveZero.Describe(usage));
        Assert.Equal("3 products hidden", archiveOne.Describe(usage));
        Assert.Equal(["3 products hidden"], definition.NotesFor(ReferenceAction.Archive, usage));
    }

    [Fact]
    public async Task Should_DeduplicateIds_When_UsingDefaultCountManyAsync()
    {
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        CountingUsageSource source = new();

        IReadOnlyDictionary<Guid, ReferenceCount> counts =
            await ((IReferenceUsageSource)source).CountManyAsync(ReferenceListKeys.Brands, [first, second, first], CancellationToken.None);

        Assert.Equal(2, source.Calls);
        Assert.Equal(1, counts[first].Count);
        Assert.Equal(1, counts[second].Count);
    }

    private sealed class CountingUsageSource : IReferenceUsageSource
    {
        public int Calls { get; private set; }
        public string SourceKey => "products";
        public bool Supports(string listKey) => listKey == ReferenceListKeys.Brands;

        public Task<ReferenceCount> CountAsync(ReferenceItemKey item, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new ReferenceCount(SourceKey, "product", "products", 1));
        }
    }
}
