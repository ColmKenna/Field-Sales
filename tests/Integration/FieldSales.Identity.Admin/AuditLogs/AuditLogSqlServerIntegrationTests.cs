using System.Data.Common;
using System.Xml.Linq;
using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Data;
using FieldSales.Identity.Data.Adapters;
using FieldSales.Identity.Services.AuditLogs;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Identity.Admin.Tests.AuditLogs;

[Collection(Task02SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Identity")]
public sealed class AuditLogSqlServerIntegrationTests
{
    private readonly Task02SqlServerFactory _factory;

    public AuditLogSqlServerIntegrationTests(Task02SqlServerFactory factory)
    {
        _factory = factory;
    }

    private static AuditLogEntry MakeEntry(
        string actorSubjectId,
        string action,
        string? targetId,
        string category = "Client",
        AuditOutcome outcome = AuditOutcome.Succeeded,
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
        CorrelationId = $"corr-{Guid.NewGuid():N}",
        Timestamp = timestamp ?? DateTime.UtcNow
    };

    [Fact]
    public async Task GetEntriesAsync_OnSqlServer_MatchesPrefixesEscapesWildcardsAndRejectsMidStringFragments()
    {
        string tag = $"sql-audit-{Guid.NewGuid():N}";
        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
            db.AuditLogEntries.AddRange(
                MakeEntry($"{tag}-Alice-Admin", "Update", $"{tag}-target-123"),
                MakeEntry($"{tag}-other", "Update", null),
                MakeEntry($"{tag}_100%[a]\\x-end", "WildcardMatch", $"{tag}_50%[z]\\y-end"),
                MakeEntry($"{tag}X100999a\\x-end", "WildcardFalsePositive", $"{tag}X50999z\\y-end"));
            await db.SaveChangesAsync();
        });

        await _factory.RunInScopeAsync(async sp =>
        {
            IAuditLogListService service = sp.GetRequiredService<IAuditLogListService>();

            // Prefix match (case-insensitive)
            ListResult<AuditLogListItem> prefixResult = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = $"  {tag}-alice  ",
                TargetId = $"{tag}-target"
            }, Pagination.From(1, 10));
            Assert.Single(prefixResult.Items);
            Assert.Equal("Update", prefixResult.Items[0].Action.Value);

            // Exact match
            ListResult<AuditLogListItem> exactResult = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = $"{tag}-Alice-Admin",
                TargetId = $"{tag}-target-123"
            }, Pagination.From(1, 10));
            Assert.Single(exactResult.Items);

            // Mid-string / suffix fragments must NOT match
            ListResult<AuditLogListItem> midStringResult = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = "Alice-Admin",
                TargetId = "target-123"
            }, Pagination.From(1, 10));
            Assert.Empty(midStringResult.Items);

            // Wildcard characters (%, _, [, ], \) must be matched literally
            ListResult<AuditLogListItem> wildcardResult = await service.GetAuditLogEntriesAsync(new AuditLogFilter
            {
                ActorSubjectId = $"{tag}_100%[a]\\x",
                TargetId = $"{tag}_50%[z]\\y"
            }, Pagination.From(1, 10));
            Assert.Single(wildcardResult.Items);
            Assert.Equal("WildcardMatch", wildcardResult.Items[0].Action.Value);
        });
    }

    [Fact]
    public async Task GetEntriesAsync_OnSqlServer_UsesIndexSeekWithoutLeadingWildcardPatterns()
    {
        string tag = $"sql-plan-{Guid.NewGuid():N}";
        await _factory.RunInScopeAsync(async sp =>
        {
            ApplicationDbContext db = sp.GetRequiredService<ApplicationDbContext>();
            var entries = Enumerable.Range(0, 2000)
                .Select(i => MakeEntry(
                    $"{tag}-actor-{i % 400:D3}",
                    $"Action-{i}",
                    $"{tag}-target-{i % 400:D3}",
                    timestamp: DateTime.UtcNow.AddMinutes(-i)))
                .ToArray();
            db.AuditLogEntries.AddRange(entries);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlRawAsync("UPDATE STATISTICS dbo.AuditLogEntries WITH FULLSCAN;");
        });

        await AssertSqlServerIndexSeekAsync(
            new AuditLogFilter { ActorSubjectId = $"{tag}-actor-005" },
            "IX_AuditLogEntries_ActorSubjectId_Timestamp",
            $"{tag}-actor-005%");

        await AssertSqlServerIndexSeekAsync(
            new AuditLogFilter { TargetId = $"{tag}-target-005" },
            "IX_AuditLogEntries_TargetId_Timestamp",
            $"{tag}-target-005%");
    }

    private async Task AssertSqlServerIndexSeekAsync(
        AuditLogFilter filter,
        string expectedIndexName,
        string expectedLikePattern)
    {
        var captured = new List<(string Sql, (string Name, object? Value)[] Params)>();
        var interceptor = new SqlCommandCaptureInterceptor(captured);

        DbContextOptions<ApplicationDbContext> options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(_factory.IdentityConnectionString)
            .AddInterceptors(interceptor)
            .Options;

        await using (var db = new ApplicationDbContext(options))
        {
            var store = new EfAdminAuditStore(db);
            ListResult<AuditLogListItem> result = await store.GetEntriesAsync(filter, Pagination.From(1, 10));
            Assert.Equal(5, result.TotalCount);
            Assert.Equal(5, result.Items.Count);
        }

        // Expect CountAsync + paged SELECT
        Assert.Equal(2, captured.Count);

        var connBuilder = new SqlConnectionStringBuilder(_factory.IdentityConnectionString)
        {
            MultipleActiveResultSets = false
        };

        await using var conn = new SqlConnection(connBuilder.ConnectionString);
        await conn.OpenAsync();

        foreach ((string sql, (string Name, object? Value)[] parameters) in captured)
        {
            Assert.Contains("LIKE", sql, StringComparison.OrdinalIgnoreCase);

            string[] likePatterns = parameters
                .Where(p => p.Value is string s && s.Contains('%'))
                .Select(p => (string)p.Value!)
                .ToArray();
            Assert.Single(likePatterns);
            Assert.Equal(expectedLikePattern, likePatterns[0]);
            Assert.False(likePatterns[0].StartsWith('%'), $"Leading wildcard LIKE pattern detected: {likePatterns[0]}");

            using (var onCmd = new SqlCommand("SET STATISTICS XML ON;", conn))
                await onCmd.ExecuteNonQueryAsync();

            string? planXml = null;
            using (var planCmd = new SqlCommand(sql, conn))
            {
                foreach ((string name, object? value) in parameters)
                    planCmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

                await using SqlDataReader reader = await planCmd.ExecuteReaderAsync();
                do
                {
                    while (await reader.ReadAsync())
                    {
                        if (reader.FieldCount == 1
                            && reader.GetValue(0) is string xml
                            && xml.Contains("<ShowPlanXML", StringComparison.Ordinal))
                        {
                            planXml = xml;
                        }
                    }
                } while (await reader.NextResultAsync());
            }

            using (var offCmd = new SqlCommand("SET STATISTICS XML OFF;", conn))
                await offCmd.ExecuteNonQueryAsync();

            Assert.False(string.IsNullOrWhiteSpace(planXml));
            XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";
            XDocument doc = XDocument.Parse(planXml!);

            bool hasExpectedIndexSeek = doc.Descendants(ns + "RelOp").Any(op =>
                string.Equals(op.Attribute("PhysicalOp")?.Value, "Index Seek", StringComparison.Ordinal)
                && op.Descendants(ns + "Object").Any(obj =>
                    string.Equals(obj.Attribute("Index")?.Value?.Trim('[', ']'), expectedIndexName,
                        StringComparison.Ordinal)));

            Assert.True(hasExpectedIndexSeek,
                $"Expected Index Seek on {expectedIndexName} in execution plan for SQL:\n{sql}");

            bool hasDynamicLikeRangeSeek = doc.ToString().Contains("LikeRangeStart", StringComparison.Ordinal);
            Assert.True(hasDynamicLikeRangeSeek,
                $"Expected dynamic LIKE range seek (LikeRangeStart) on {expectedIndexName} for SQL:\n{sql}");
        }
    }

    private sealed class SqlCommandCaptureInterceptor(List<(string Sql, (string Name, object? Value)[] Params)> captured)
        : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            (string Name, object? Value)[] parameters = command.Parameters
                .Cast<DbParameter>()
                .Select(p => (p.ParameterName, p.Value))
                .ToArray();
            captured.Add((command.CommandText, parameters));
            return ValueTask.FromResult(result);
        }
    }
}
