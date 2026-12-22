using System.Data.Common;
using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Data;
using FieldSales.Identity.Data.Adapters;
using FieldSales.Identity.Services.AuditLogs;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.AuditLogs;

[Trait("Category", "Integration")]
public class AuditLogListServiceTests : IClassFixture<AdminWebFactory>
{
    private readonly AdminWebFactory _factory;

    public AuditLogListServiceTests(AdminWebFactory factory)
    {
        _factory = factory;
    }

    private static AuditLogEntry MakeEntry(
        string actorSubjectId,
        string action,
        string targetId = "target-1",
        string category = "Client",
        AuditOutcome outcome = AuditOutcome.Succeeded,
        string? correlationId = null,
        DateTime? timestamp = null) => new()
    {
        ActorSubjectId = actorSubjectId,
        ActorName = $"{actorSubjectId}@sales.local",
        TargetId = targetId,
        TargetName = targetId,
        Category = category,
        Action = action,
        Outcome = outcome,
        IsSuccess = outcome == AuditOutcome.Succeeded,
        CorrelationId = correlationId ?? $"corr-{Guid.NewGuid():N}",
        Timestamp = timestamp ?? DateTime.UtcNow
    };

    private async Task SeedAsync(IEnumerable<AuditLogEntry> entries)
    {
        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext dbContext = sp.GetRequiredService<ApplicationDbContext>();
            dbContext.AuditLogEntries.AddRange(entries);
            await dbContext.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task GetAuditLogEntriesAsync_ReturnsEntriesOrderedByTimestampDescending()
    {
        string tag = $"audit-order-{Guid.NewGuid():N}";
        await SeedAsync(new[]
        {
            MakeEntry(tag, $"{tag}-older", timestamp: DateTime.UtcNow.AddHours(-2)),
            MakeEntry(tag, $"{tag}-newer", timestamp: DateTime.UtcNow.AddHours(-1))
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();
            ListResult<AuditLogListItem> result =
                await service.GetAuditLogEntriesAsync(new AuditLogFilter { ActorSubjectId = tag },
                    Pagination.From(1, 10));

            Assert.Equal(new[] { $"{tag}-newer", $"{tag}-older" }, result.Items.Select(item => item.Action.Value));
        });
    }

    [Fact]
    public async Task GetAuditLogEntriesAsync_AppliesStructuredFiltersTogether()
    {
        string tag = $"audit-filter-{Guid.NewGuid():N}";
        AuditLogEntry matching = MakeEntry(tag, "Update", $"{tag}-target", "Client", AuditOutcome.Denied,
            $"{tag}-correlation");
        AuditLogEntry wrongOutcome = MakeEntry(tag, "Update", $"{tag}-target", "Client", AuditOutcome.Succeeded,
            $"{tag}-correlation");
        AuditLogEntry unrelated = MakeEntry($"{tag}-other", "Delete", $"{tag}-other-target", "User",
            AuditOutcome.Failed, $"{tag}-other-correlation");
        await SeedAsync(new[] { matching, wrongOutcome, unrelated });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();
            ListResult<AuditLogListItem> result = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = tag[..^2],
                TargetId = $"{tag}-tar",
                Category = AuditCategory.Client,
                Action = AuditAction.Update,
                Outcome = AuditOutcome.Denied,
                CorrelationId = $"{tag}-correlation"
            }, Pagination.From(1, 10));

            Assert.Single(result.Items);
            Assert.Equal(matching.CorrelationId, result.Items[0].CorrelationId);
        });
    }

    [Fact]
    public async Task GetAuditLogEntriesAsync_UsesPrefixAndExactMatchingForActorAndTarget()
    {
        string tag = $"audit-prefix-{Guid.NewGuid():N}";
        await SeedAsync(new[]
        {
            MakeEntry($"{tag}-Alice-Admin", "Update", $"{tag}-target-123"),
            MakeEntry($"{tag}-other", "Update", $"{tag}-other"),
            MakeEntry($"{tag}-null-target", "Update", targetId: null!)
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();

            // Case-insensitive trimmed prefix match
            ListResult<AuditLogListItem> prefixResult = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = $"  {tag}-alice  ",
                TargetId = $"  {tag}-target  "
            }, Pagination.From(1, 10));

            Assert.Single(prefixResult.Items);
            Assert.Equal($"{tag}-Alice-Admin", prefixResult.Items[0].ActorSubjectId?.Value);
            Assert.Equal($"{tag}-target-123", prefixResult.Items[0].TargetId);

            // Exact match
            ListResult<AuditLogListItem> exactResult = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = $"{tag}-Alice-Admin",
                TargetId = $"{tag}-target-123"
            }, Pagination.From(1, 10));

            Assert.Single(exactResult.Items);
            Assert.Equal($"{tag}-Alice-Admin", exactResult.Items[0].ActorSubjectId?.Value);
        });
    }

    [Fact]
    public async Task GetAuditLogEntriesAsync_DoesNotMatchMidStringFragmentsForActorOrTarget()
    {
        string tag = $"audit-midstring-{Guid.NewGuid():N}";
        await SeedAsync(new[]
        {
            MakeEntry($"{tag}-Alice-Admin", "Update", $"{tag}-target-123"),
            MakeEntry($"{tag}-other", "Update", $"{tag}-other")
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();

            ListResult<AuditLogListItem> actorMidResult = await service.GetAuditLogEntriesAsync(
                new AuditLogFilter { ActorSubjectId = "alice-admin" }, Pagination.From(1, 10));
            Assert.Empty(actorMidResult.Items);
            Assert.Equal(0, actorMidResult.TotalCount);

            ListResult<AuditLogListItem> targetMidResult = await service.GetAuditLogEntriesAsync(
                new AuditLogFilter { TargetId = "target-123" }, Pagination.From(1, 10));
            Assert.Empty(targetMidResult.Items);
            Assert.Equal(0, targetMidResult.TotalCount);
        });
    }

    [Fact]
    public async Task GetAuditLogEntriesAsync_EscapesWildcardCharactersInActorAndTargetPrefixes()
    {
        string tag = $"audit-wild-{Guid.NewGuid():N}";
        await SeedAsync(new[]
        {
            MakeEntry($"{tag}_100%[a]\\x-end", "WildcardMatch", $"{tag}_50%[z]\\y-end"),
            MakeEntry($"{tag}X100999a\\x-end", "WildcardFalsePositive", $"{tag}X50999z\\y-end")
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();

            ListResult<AuditLogListItem> result = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = $"{tag}_100%[a]\\x",
                TargetId = $"{tag}_50%[z]\\y"
            }, Pagination.From(1, 10));

            Assert.Single(result.Items);
            Assert.Equal("WildcardMatch", result.Items[0].Action.Value);
        });
    }

    [Fact]
    public async Task GetAuditLogEntriesAsync_PreservesExactMatchingForCategoryActionOutcomeAndCorrelationId()
    {
        string tag = $"audit-exact-{Guid.NewGuid():N}";
        await SeedAsync(new[]
        {
            MakeEntry(tag, "ClientUpdated", $"{tag}-target", "ClientAdmin", AuditOutcome.Denied, $"{tag}-corr-123")
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();

            // Prefixes of Category, Action, and CorrelationId must not match
            Assert.Empty((await service.GetAuditLogEntriesAsync(
                new AuditLogFilter { ActorSubjectId = tag, Category = AuditCategory.Create("Client") },
                Pagination.From(1, 10))).Items);
            Assert.Empty((await service.GetAuditLogEntriesAsync(
                new AuditLogFilter { ActorSubjectId = tag, Action = AuditAction.From("ClientUpd") },
                Pagination.From(1, 10))).Items);
            Assert.Empty((await service.GetAuditLogEntriesAsync(
                new AuditLogFilter { ActorSubjectId = tag, CorrelationId = $"{tag}-corr" },
                Pagination.From(1, 10))).Items);

            // Exact values match
            ListResult<AuditLogListItem> exact = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = tag,
                Category = AuditCategory.Create("ClientAdmin"),
                Action = AuditAction.From("ClientUpdated"),
                Outcome = AuditOutcome.Denied,
                CorrelationId = $"{tag}-corr-123"
            }, Pagination.From(1, 10));
            Assert.Single(exact.Items);
        });
    }

    [Fact]
    public async Task GetAuditLogEntriesAsync_GeneratesTrailingWildcardPrefixLikePatternsWithoutLeadingWildcards()
    {
        var captured = new List<(string Sql, string[] LikePatterns)>();
        var interceptor = new LikePatternCaptureInterceptor(captured);

        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .AddInterceptors(interceptor)
            .Options;

        await using (var setupDb = new ApplicationDbContext(options))
        {
            await setupDb.Database.EnsureCreatedAsync();
            setupDb.AuditLogEntries.Add(MakeEntry("actor_1%id", "Update", "target_2%id"));
            await setupDb.SaveChangesAsync();
        }

        captured.Clear();

        await using (var queryDb = new ApplicationDbContext(options))
        {
            var store = new EfAdminAuditStore(queryDb);
            ListResult<AuditLogListItem> result = await store.GetEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = "actor_1%",
                TargetId = "target_2%"
            }, Pagination.From(1, 10));

            Assert.Single(result.Items);
            Assert.Equal(1, result.TotalCount);
        }

        // Expect both CountAsync and paged SELECT to be captured
        Assert.Equal(2, captured.Count);
        foreach ((string sql, string[] likePatterns) in captured)
        {
            Assert.Contains("LIKE", sql, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(2, likePatterns.Length);
            Assert.All(likePatterns, pattern =>
            {
                Assert.False(pattern.StartsWith('%'), $"Leading-wildcard LIKE pattern is forbidden: '{pattern}'");
                Assert.True(pattern.EndsWith('%'), $"Expected trailing-wildcard LIKE pattern: '{pattern}'");
            });
            Assert.Contains(@"actor\_1\%%", likePatterns);
            Assert.Contains(@"target\_2\%%", likePatterns);
        }
    }

    private sealed class LikePatternCaptureInterceptor(List<(string Sql, string[] LikePatterns)> captured)
        : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("LIKE", StringComparison.OrdinalIgnoreCase))
            {
                string[] likePatterns = command.Parameters
                    .Cast<DbParameter>()
                    .Select(p => p.Value as string)
                    .Where(v => v != null && v.Contains('%'))
                    .Cast<string>()
                    .ToArray();
                captured.Add((command.CommandText, likePatterns));
            }

            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task GetAuditLogEntriesAsync_ReturnsEmptyResultWhenNoFilterMatches()
    {
        string tag = $"audit-nomatch-{Guid.NewGuid():N}";
        await SeedAsync(new[] { MakeEntry(tag, "Update", category: "Client") });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();
            ListResult<AuditLogListItem> result = await service.GetAuditLogEntriesAsync(
                new AuditLogFilter { Category = AuditCategory.Create($"{tag}-no-match") }, Pagination.From(1, 10));

            Assert.Empty(result.Items);
            Assert.Equal(0, result.TotalCount);
        });
    }

    [Fact]
    public async Task GetAuditLogEntriesAsync_PaginatesFilteredEntries()
    {
        string tag = $"audit-page-{Guid.NewGuid():N}";
        await SeedAsync(Enumerable.Range(1, 5)
            .Select(i => MakeEntry(tag, $"{tag}-action-{i}", timestamp: DateTime.UtcNow.AddMinutes(-i))));

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();
            var filter = new AuditLogFilter { ActorSubjectId = tag };
            ListResult<AuditLogListItem> page1 = await service.GetAuditLogEntriesAsync(filter, Pagination.From(1, 2));
            ListResult<AuditLogListItem> page3 = await service.GetAuditLogEntriesAsync(filter, Pagination.From(3, 2));

            Assert.Equal(2, page1.Items.Count);
            Assert.Equal(5, page1.TotalCount);
            Assert.Single(page3.Items);
            Assert.True(page3.HasPreviousPage);
            Assert.False(page3.HasNextPage);
        });
    }
}