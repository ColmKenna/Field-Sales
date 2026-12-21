using FieldSales.Api.Catalogue;
using FieldSales.Api.Ordering;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace FieldSales.Api.Tests;

/// <summary>A model change without a migration fails here, before any SQL Server test applies the migrations.
/// The Directory model has the same check in <see cref="DirectoryModelTests"/>.</summary>
[Trait("Category", "Unit")]
public sealed class ModelSnapshotTests
{
    [Fact]
    public void Should_MatchTheMigrationSnapshot_When_TheCatalogueModelIsBuilt()
    {
        using var db = new CatalogueDbContext(Options<CatalogueDbContext>());

        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Should_MatchTheMigrationSnapshot_When_TheOrderingModelIsBuilt()
    {
        using var db = new OrderingDbContext(Options<OrderingDbContext>());

        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Should_DefineSnapshotCoveringIndexesAndPreserveRecentOrdersIndex_When_TheOrderingModelIsBuilt()
    {
        using var db = new OrderingDbContext(Options<OrderingDbContext>());
        var model = db.GetService<IDesignTimeModel>().Model;

        var calls = model.FindEntityType(typeof(ReceivedCall))!;
        var followUpIndex = Assert.Single(calls.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual(["FollowUpOf"]));
        Assert.Equal("IX_ReceivedCalls_FollowUpOf", followUpIndex.GetDatabaseName());
        Assert.Equal("[FollowUpOf] IS NOT NULL", followUpIndex.GetFilter());
        Assert.Equal(["LocationId"], followUpIndex.GetIncludeProperties());

        var orders = model.FindEntityType(typeof(ReceivedOrder))!;
        var sentOrdersIndex = Assert.Single(orders.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual(["CapturingRep", "ReceivedUtc"]));
        Assert.Equal("IX_Orders_CapturingRep_ReceivedUtc", sentOrdersIndex.GetDatabaseName());
        Assert.Equal(["LocationId", "Status", "RejectionReason", "TakenOn"], sentOrdersIndex.GetIncludeProperties());

        var lastCallGapsIndex = Assert.Single(orders.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual(["LocationId", "TakenOn"]));
        Assert.Equal("IX_Orders_LocationId_TakenOn", lastCallGapsIndex.GetDatabaseName());

        var recentOrdersIndex = Assert.Single(orders.GetIndexes(), index =>
            index.Properties.Select(property => property.Name).SequenceEqual(["LocationId", "Status", "TakenOn", "ReceivedUtc"]));
        Assert.Equal("IX_Orders_LocationId_Status_TakenOn_ReceivedUtc", recentOrdersIndex.GetDatabaseName());
    }

    private static DbContextOptions<TContext> Options<TContext>() where TContext : DbContext =>
        new DbContextOptionsBuilder<TContext>().UseSqlServer("Server=unused;Database=unused").Options;
}
