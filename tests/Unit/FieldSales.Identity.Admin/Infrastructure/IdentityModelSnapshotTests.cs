using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using FieldSales.Identity.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.Infrastructure;

/// <summary>A model change without a migration fails here, before the SQL Server migration and adoption tests.
/// The migrations live in the Identity host's assembly, as configured in its Program.cs.</summary>
[Trait("Category", "Unit")]
public sealed class IdentityModelSnapshotTests
{
    private const string Unused = "Server=unused;Database=unused";
    private static readonly string MigrationsAssembly = typeof(ApplicationDbContext).Assembly.FullName!;

    [Fact]
    public void Should_MatchTheMigrationSnapshot_When_TheIdentityModelIsBuilt()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(Unused, sql => sql.MigrationsAssembly(MigrationsAssembly)).Options);

        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Should_MatchTheMigrationSnapshot_When_TheConfigurationStoreModelIsBuilt()
    {
        using ServiceProvider stores = StoreOptions(new ConfigurationStoreOptions());
        using var db = new ConfigurationDbContext(new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseApplicationServiceProvider(stores)
            .UseSqlServer(Unused, sql => sql.MigrationsAssembly(MigrationsAssembly)).Options);

        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Should_MatchTheMigrationSnapshot_When_TheOperationalStoreModelIsBuilt()
    {
        using ServiceProvider stores = StoreOptions(new OperationalStoreOptions());
        using var db = new FieldSalesPersistedGrantDbContext(
            new DbContextOptionsBuilder<FieldSalesPersistedGrantDbContext>()
                .UseApplicationServiceProvider(stores)
                .UseSqlServer(Unused, sql => sql.MigrationsAssembly(MigrationsAssembly)).Options);

        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void Should_DefineCoveringCreationTimeIndexWithoutData_When_OperationalSqlServerModelIsBuilt()
    {
        using ServiceProvider stores = StoreOptions(new OperationalStoreOptions());
        using var db = new FieldSalesPersistedGrantDbContext(
            new DbContextOptionsBuilder<FieldSalesPersistedGrantDbContext>()
                .UseApplicationServiceProvider(stores)
                .UseSqlServer(Unused, sql => sql.MigrationsAssembly(MigrationsAssembly)).Options);

        IModel designTimeModel = db.GetService<IDesignTimeModel>().Model;
        IEntityType? entityType = designTimeModel.FindEntityType(typeof(PersistedGrant));
        Assert.NotNull(entityType);

        IIndex? index = entityType.GetIndexes()
            .SingleOrDefault(i => i.GetDatabaseName() == FieldSalesPersistedGrantDbContext.PersistedGrantsCreationTimeIndexName);
        Assert.NotNull(index);
        Assert.Equal(new[] { nameof(PersistedGrant.CreationTime), nameof(PersistedGrant.Id) },
            index.Properties.Select(p => p.Name).ToArray());
        // EF Core represents "all key columns descending" with a non-null empty IsDescending list.
        Assert.NotNull(index.IsDescending);
        Assert.Empty(index.IsDescending);

        IReadOnlyList<string>? includedProperties = index.GetIncludeProperties();
        Assert.NotNull(includedProperties);
        Assert.Equal(
            new[]
            {
                nameof(PersistedGrant.Key),
                nameof(PersistedGrant.Type),
                nameof(PersistedGrant.SubjectId),
                nameof(PersistedGrant.SessionId),
                nameof(PersistedGrant.ClientId),
                nameof(PersistedGrant.Description),
                nameof(PersistedGrant.Expiration)
            },
            includedProperties);
        Assert.DoesNotContain(nameof(PersistedGrant.Data), includedProperties);
    }

    private static ServiceProvider StoreOptions<TOptions>(TOptions options) where TOptions : class =>
        new ServiceCollection().AddSingleton(options).BuildServiceProvider();
}
