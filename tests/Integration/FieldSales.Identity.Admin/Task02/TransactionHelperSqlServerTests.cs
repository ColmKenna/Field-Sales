using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.Apis;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Moq;
using System.Data;
using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Data;
using FieldSales.Identity.Services.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.Task02;

[Collection(Task02SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Identity")]
public class TransactionHelperSqlServerTests(Task02SqlServerFactory factory)
{
    [Theory]
    [InlineData(2601, "INSERT INTO #Names (Id, Name) VALUES (2, 'one')")]
    [InlineData(2627, "INSERT INTO #Names (Id, Name) VALUES (1, 'two')")]
    [InlineData(515, "INSERT INTO #Names (Id, Name) VALUES (2, NULL)")]
    public async Task DetectsOnlySqlServerDuplicateKeyErrors(int number, string insert)
    {
        await using var connection = new SqlConnection(factory.ConfigurationConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE #Names (Id int PRIMARY KEY, Name nvarchar(10) NOT NULL);
            CREATE UNIQUE INDEX IX_Name ON #Names(Name);
            INSERT INTO #Names (Id, Name) VALUES (1, 'one');
            """;
        await command.ExecuteNonQueryAsync();
        command.CommandText = insert;

        var error = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync());

        Assert.Equal(number, error.Number);
        Assert.Equal(number is 2601 or 2627,
            UniqueConstraintViolationDetector.IsUniqueConstraintViolation(new DbUpdateException("Save failed", error)));
    }

    [Fact]
    public async Task ScopeNameTakenAtSave_RollsBackTheLinkAndAuditsOneConflict()
    {
        string resource = $"resource-{Guid.NewGuid():N}";
        string scope = $"scope-{Guid.NewGuid():N}";
        await factory.RunInScopeAsync(async services =>
        {
            await using var db = new ConfigurationDbContext(new DbContextOptionsBuilder<ConfigurationDbContext>()
                .UseApplicationServiceProvider(services)
                .UseSqlServer(factory.ConfigurationConnectionString).Options);
            db.ApiResources.Add(new ApiResource { Name = resource });
            await db.SaveChangesAsync();

            // Commit a competing scope after the availability check, using a separate connection.
            db.SavingChanges += (_, _) =>
            {
                using var competing = new ConfigurationDbContext(new DbContextOptionsBuilder<ConfigurationDbContext>()
                    .UseApplicationServiceProvider(services)
                    .UseSqlServer(factory.ConfigurationConnectionString).Options);
                competing.ApiScopes.Add(new ApiScope { Name = scope });
                competing.SaveChanges();
            };
            var writer = new Mock<IAuditWriter>();
            var service = new ApiResourceEditorService(db, writer.Object);

            var result = await service.CreateScopeAsync(new(ScopeName.Create(resource), scope, "Scope"));

            Assert.Equal(AdminMutationStatus.Conflict, result.Status);
            Assert.Contains(scope, Assert.Single(result.Errors["CreateScope.ScopeName"]));
            writer.Verify(w => w.WriteAsync(It.Is<AdminAuditEvent>(e => e.Action == AuditAction.CreateScope
                && e.ReasonCode == AuditReasonCode.NameCollision), It.IsAny<CancellationToken>()), Times.Once);
        });
        await factory.RunInScopeAsync(async services =>
        {
            var db = services.GetRequiredService<ConfigurationDbContext>();
            Assert.Equal(1, await db.ApiScopes.CountAsync(s => s.Name == scope));
            Assert.False(await db.ApiResources.AnyAsync(r => r.Name == resource && r.Scopes.Any(s => s.Scope == scope)));
        });
    }

    [Fact]
    public async Task ScopeCreationRetryDoesNotDuplicateScopesLinksOrAuditEvents()
    {
        string name = $"resource-{Guid.NewGuid():N}";
        string scopeName = $"scope-{Guid.NewGuid():N}";
        await factory.RunInScopeAsync(async services =>
        {
            var failure = new FailFirstScopeSave(scopeName);
            await using var db = new ConfigurationDbContext(new DbContextOptionsBuilder<ConfigurationDbContext>()
                .UseApplicationServiceProvider(services)
                .UseSqlServer(factory.ConfigurationConnectionString, sql => sql.EnableRetryOnFailure(2, TimeSpan.Zero, null))
                .AddInterceptors(failure).Options);
            db.ApiResources.Add(new ApiResource { Name = name });
            await db.SaveChangesAsync();
            var events = new List<AdminAuditEvent>();
            var writer = new Mock<IAuditWriter>();
            writer.Setup(w => w.WriteAsync(It.IsAny<AdminAuditEvent>(), It.IsAny<CancellationToken>()))
                .Callback<AdminAuditEvent, CancellationToken>((entry, _) => events.Add(entry)).Returns(Task.CompletedTask);
            var service = new ApiResourceEditorService(db, writer.Object);
            var result = await service.CreateScopeAsync(new(ScopeName.Create(name), scopeName, "Scope"));
            Assert.True(result.Succeeded);
            Assert.True(failure.Fired);
            Assert.Equal(1, await db.ApiScopes.CountAsync(scope => scope.Name == scopeName));
            var resource = await db.ApiResources.AsNoTracking().Include(resource => resource.Scopes)
                .SingleAsync(resource => resource.Name == name);
            Assert.Equal(scopeName, Assert.Single(resource.Scopes).Scope);
            Assert.Equal(AuditOutcome.Succeeded, Assert.Single(events).Outcome);
        });
    }

    private sealed class FailFirstScopeSave(string scopeName) : SaveChangesInterceptor
    {
        public bool Fired { get; private set; }
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (!Fired && eventData.Context!.ChangeTracker.Entries<ApiScope>().Any(entry => entry.Entity.Name == scopeName))
            {
                Fired = true;
                throw new TimeoutException("transient timeout after creating the scope and attachment");
            }
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task TransientFailureRollsBackAndRetriesWithFreshState()
    {
        string name = $"retry-{Guid.NewGuid():N}";
        await factory.RunInScopeAsync(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            int attempts = 0;
            string id = await IdentityTransactions.RunAsync(db, IsolationLevel.Serializable, async transaction =>
            {
                Assert.Empty(db.ChangeTracker.Entries());
                var role = new IdentityRole(name);
                db.Roles.Add(role);
                await db.SaveChangesAsync();
                if (++attempts == 1) throw new TimeoutException("simulated transient timeout after save");
                await transaction.CommitAsync();
                return role.Id;
            }, default);
            Assert.Equal(2, attempts);
            Assert.Equal(id, (await db.Roles.AsNoTracking().SingleAsync(role => role.Name == name)).Id);
        });
    }

    [Fact]
    public async Task UnhandledFailureRollsBackAndPreservesException()
    {
        string name = $"rollback-{Guid.NewGuid():N}";
        var failure = new InvalidOperationException("injected failure after save");
        await factory.RunInScopeAsync(async services =>
        {
            var db = services.GetRequiredService<ApplicationDbContext>();
            var actual = await Assert.ThrowsAsync<InvalidOperationException>(() => IdentityTransactions.RunAsync<int>(
                db, IsolationLevel.Serializable, async transaction =>
                {
                    db.Roles.Add(new IdentityRole(name));
                    await db.SaveChangesAsync();
                    throw failure;
                }, default));
            Assert.Same(failure, actual);
            Assert.False(await db.Roles.AsNoTracking().AnyAsync(role => role.Name == name));
        });
    }
}
