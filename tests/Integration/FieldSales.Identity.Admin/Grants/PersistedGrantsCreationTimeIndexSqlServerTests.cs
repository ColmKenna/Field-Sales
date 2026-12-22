using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Duende.IdentityServer.EntityFramework.Options;
using FieldSales.Identity.Admin.Tests.Infrastructure;
using FieldSales.Identity.Data;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Clients;
using FieldSales.Identity.Services.Grants;
using FieldSales.Identity.Services.Users;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Moq;
using Xunit.Abstractions;

namespace FieldSales.Identity.Admin.Tests.Grants;

[Collection(Task02SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
public sealed class PersistedGrantsCreationTimeIndexSqlServerTests(ITestOutputHelper output)
{
    private const string BaselineMigrationId = "20260812232913_InitialDuendeOperational";
    private static readonly Regex LogicalReadsRegex = new(@"logical reads\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LobLogicalReadsRegex = new(@"lob logical reads\s+(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ElapsedTimeRegex = new(@"elapsed time\s*=\s*(\d+)\s*ms", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [Fact]
    public async Task Should_CreateAndRollbackCoveringCreationTimeIndex_When_MigratingUpAndDown()
    {
        string dbName = $"PersistedGrantsIdx_Mig_{Guid.NewGuid():N}";
        string connStr = Task02SqlServerFactory.BuildConnectionString(dbName);
        await using ServiceProvider provider = StoreOptionsProvider(new OperationalStoreOptions());
        await using FieldSalesPersistedGrantDbContext db = CreateOperationalContext(connStr, provider);

        try
        {
            await db.Database.MigrateAsync();

            IndexMetadata? metadata = await ReadIndexMetadataAsync(connStr, FieldSalesPersistedGrantDbContext.PersistedGrantsCreationTimeIndexName);
            Assert.NotNull(metadata);
            Assert.Equal("NONCLUSTERED", metadata.TypeDesc);
            Assert.Equal(
                new[] { ("CreationTime", true), ("Id", true) },
                metadata.KeyColumns);
            Assert.Equal(
                new[] { "ClientId", "Description", "Expiration", "Key", "SessionId", "SubjectId", "Type" },
                metadata.IncludedColumns.OrderBy(c => c, StringComparer.Ordinal).ToArray());
            Assert.DoesNotContain("Data", metadata.IncludedColumns);

            await db.GetService<IMigrator>().MigrateAsync(BaselineMigrationId);
            Assert.Null(await ReadIndexMetadataAsync(connStr, FieldSalesPersistedGrantDbContext.PersistedGrantsCreationTimeIndexName));

            await db.Database.MigrateAsync();
            Assert.NotNull(await ReadIndexMetadataAsync(connStr, FieldSalesPersistedGrantDbContext.PersistedGrantsCreationTimeIndexName));
        }
        finally
        {
            await DeleteDatabaseAsync(connStr);
        }
    }

    [Fact]
    public async Task Should_EliminateSortAndClusteredReads_And_ReduceLogicalReadsWithExactParity_When_CoveringIndexApplied()
    {
        string suffix = Guid.NewGuid().ToString("N");
        string opConnStr = Task02SqlServerFactory.BuildConnectionString($"PersistedGrantsIdx_Op_{suffix}");
        string cfgConnStr = Task02SqlServerFactory.BuildConnectionString($"PersistedGrantsIdx_Cfg_{suffix}");

        await using ServiceProvider opProvider = StoreOptionsProvider(new OperationalStoreOptions());
        await using ServiceProvider cfgProvider = StoreOptionsProvider(new ConfigurationStoreOptions());

        var fixedNow = new DateTimeOffset(2026, 7, 21, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(fixedNow);

        var unfilteredFilter = (GrantFilter?)null;
        var filteredFilter = new GrantFilter(
            SubjectId: UserId.Create("subject-01"),
            ClientId: ClientId.Create("beta"),
            TypeFilter: "refresh");
        Pagination pagination = Pagination.From(1, 20);

        try
        {
            await using (ConfigurationDbContext cfgDb = CreateConfigurationContext(cfgConnStr, cfgProvider))
            {
                await cfgDb.Database.MigrateAsync();
                cfgDb.Clients.AddRange(
                    new Client { ClientId = "client-alpha", ClientName = "Alpha Client" },
                    new Client { ClientId = "client-beta", ClientName = "Beta Client" },
                    new Client { ClientId = "client-gamma", ClientName = "Gamma Client" },
                    new Client { ClientId = "client-delta", ClientName = "Delta Client" });
                await cfgDb.SaveChangesAsync();
            }

            await using (FieldSalesPersistedGrantDbContext opDb = CreateOperationalContext(opConnStr, opProvider))
            {
                await opDb.GetService<IMigrator>().MigrateAsync(BaselineMigrationId);
                await SeedLargeGrantsAsync(opConnStr, rowCount: 1000, fixedNow.UtcDateTime);
                await opDb.Database.ExecuteSqlRawAsync("UPDATE STATISTICS dbo.PersistedGrants WITH FULLSCAN;");
            }

            // Capture baseline results and statistics (without covering index)
            (ListResult<GrantListItem> baselineUnfiltered, BenchmarkStats baselineUnfilteredStats) =
                await RunScenarioAsync(opConnStr, cfgConnStr, opProvider, cfgProvider, timeProvider, unfilteredFilter, pagination, capturePlan: false);
            (ListResult<GrantListItem> baselineFiltered, BenchmarkStats baselineFilteredStats) =
                await RunScenarioAsync(opConnStr, cfgConnStr, opProvider, cfgProvider, timeProvider, filteredFilter, pagination, capturePlan: false);

            // Apply covering index migration
            await using (FieldSalesPersistedGrantDbContext opDb = CreateOperationalContext(opConnStr, opProvider))
            {
                await opDb.Database.MigrateAsync();
                await opDb.Database.ExecuteSqlRawAsync("UPDATE STATISTICS dbo.PersistedGrants WITH FULLSCAN;");
            }

            // Capture post-fix results, execution plans, and statistics (with covering index)
            (ListResult<GrantListItem> indexedUnfiltered, BenchmarkStats indexedUnfilteredStats) =
                await RunScenarioAsync(opConnStr, cfgConnStr, opProvider, cfgProvider, timeProvider, unfilteredFilter, pagination, capturePlan: true);
            (ListResult<GrantListItem> indexedFiltered, BenchmarkStats indexedFilteredStats) =
                await RunScenarioAsync(opConnStr, cfgConnStr, opProvider, cfgProvider, timeProvider, filteredFilter, pagination, capturePlan: true);

            output.WriteLine("=== PersistedGrants Covering Index Benchmark (1000 rows x 64 KB Data) ===");
            output.WriteLine($"Unfiltered Baseline : logical_reads={baselineUnfilteredStats.LogicalReads}, lob_logical_reads={baselineUnfilteredStats.LobLogicalReads}, sql_elapsed_ms={baselineUnfilteredStats.SqlElapsedMs}, p95_ms={baselineUnfilteredStats.P95Ms:F2}");
            output.WriteLine($"Unfiltered Indexed  : logical_reads={indexedUnfilteredStats.LogicalReads}, lob_logical_reads={indexedUnfilteredStats.LobLogicalReads}, sql_elapsed_ms={indexedUnfilteredStats.SqlElapsedMs}, p95_ms={indexedUnfilteredStats.P95Ms:F2}");
            output.WriteLine($"Filtered   Baseline : logical_reads={baselineFilteredStats.LogicalReads}, lob_logical_reads={baselineFilteredStats.LobLogicalReads}, sql_elapsed_ms={baselineFilteredStats.SqlElapsedMs}, p95_ms={baselineFilteredStats.P95Ms:F2}");
            output.WriteLine($"Filtered   Indexed  : logical_reads={indexedFilteredStats.LogicalReads}, lob_logical_reads={indexedFilteredStats.LobLogicalReads}, sql_elapsed_ms={indexedFilteredStats.SqlElapsedMs}, p95_ms={indexedFilteredStats.P95Ms:F2}");

            // Exact projection and count parity
            AssertListResultParity(baselineUnfiltered, indexedUnfiltered);
            AssertListResultParity(baselineFiltered, indexedFiltered);
            Assert.Equal(1000, indexedUnfiltered.TotalCount);
            Assert.Equal(20, indexedUnfiltered.Items.Count);
            Assert.True(indexedFiltered.TotalCount > 0);
            Assert.NotEmpty(indexedFiltered.Items);

            // Logical reads and LOB reads reduction
            Assert.True(indexedUnfilteredStats.LogicalReads < baselineUnfilteredStats.LogicalReads,
                $"Expected unfiltered logical reads ({indexedUnfilteredStats.LogicalReads}) to be less than baseline ({baselineUnfilteredStats.LogicalReads}).");
            Assert.True(indexedFilteredStats.LogicalReads < baselineFilteredStats.LogicalReads,
                $"Expected filtered logical reads ({indexedFilteredStats.LogicalReads}) to be less than baseline ({baselineFilteredStats.LogicalReads}).");
            Assert.Equal(0, indexedUnfilteredStats.LobLogicalReads);
            Assert.Equal(0, indexedFilteredStats.LobLogicalReads);

            // Execution plan assertions (zero Sort operators, zero PK_PersistedGrants reads, covering index used)
            AssertCoveringIndexPlan(indexedUnfilteredStats.PlanXmls, "Unfiltered");
            AssertCoveringIndexPlan(indexedFilteredStats.PlanXmls, "Filtered");
        }
        finally
        {
            await DeleteDatabaseAsync(opConnStr);
            await DeleteDatabaseAsync(cfgConnStr);
        }
    }

    private static async Task<(ListResult<GrantListItem> Result, BenchmarkStats Stats)> RunScenarioAsync(
        string opConnStr,
        string cfgConnStr,
        ServiceProvider opProvider,
        ServiceProvider cfgProvider,
        TimeProvider timeProvider,
        GrantFilter? filter,
        Pagination pagination,
        bool capturePlan)
    {
        var captureInterceptor = new CommandCaptureInterceptor();

        await using FieldSalesPersistedGrantDbContext opDb = CreateOperationalContext(opConnStr, opProvider, captureInterceptor);
        await using ConfigurationDbContext cfgDb = CreateConfigurationContext(cfgConnStr, cfgProvider);
        var auditWriter = new Mock<IAuditWriter>().Object;
        var service = new GrantListService(opDb, cfgDb, auditWriter, timeProvider);

        // Warmup + capture exact EF-generated commands
        ListResult<GrantListItem> result = await service.GetGrantsAsync(filter, pagination);
        List<CapturedCommand> capturedCommands = captureInterceptor.Commands.ToList();
        Assert.Equal(2, capturedCommands.Count); // COUNT(*) and paged SELECT

        // Measure wall-clock latency over 5 iterations
        var latenciesMs = new List<double>();
        for (int i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            await service.GetGrantsAsync(filter, pagination);
            sw.Stop();
            latenciesMs.Add(sw.Elapsed.TotalMilliseconds);
        }

        latenciesMs.Sort();
        double p95Ms = latenciesMs[(int)Math.Ceiling(latenciesMs.Count * 0.95) - 1];

        // Run the exact EF-generated PersistedGrants commands with SET STATISTICS IO, TIME ON (and XML plan if requested)
        long totalLogicalReads = 0;
        long totalLobLogicalReads = 0;
        long totalSqlElapsedMs = 0;
        var planXmls = new List<string>();

        await using var sqlConnection = new SqlConnection(opConnStr);
        await sqlConnection.OpenAsync();

        var infoMessages = new List<string>();
        sqlConnection.InfoMessage += (_, args) => infoMessages.Add(args.Message);

        await using (var setOn = new SqlCommand("SET STATISTICS IO ON; SET STATISTICS TIME ON;", sqlConnection))
            await setOn.ExecuteNonQueryAsync();

        foreach (CapturedCommand captured in capturedCommands)
        {
            infoMessages.Clear();

            if (capturePlan)
            {
                await using var planOn = new SqlCommand("SET STATISTICS XML ON;", sqlConnection);
                await planOn.ExecuteNonQueryAsync();
            }

            await using (var cmd = new SqlCommand(captured.CommandText, sqlConnection))
            {
                foreach ((string name, object? value, System.Data.DbType dbType, int size) p in captured.Parameters)
                {
                    var sqlParam = cmd.Parameters.Add(p.name, MapDbType(p.dbType), p.size);
                    sqlParam.Value = p.value ?? DBNull.Value;
                }

                await using SqlDataReader reader = await cmd.ExecuteReaderAsync();
                do
                {
                    while (await reader.ReadAsync())
                    {
                        if (capturePlan && reader.FieldCount == 1 && reader.GetName(0).Contains("Showplan", StringComparison.OrdinalIgnoreCase))
                            planXmls.Add(reader.GetString(0));
                    }
                }
                while (await reader.NextResultAsync());
            }

            if (capturePlan)
            {
                await using var planOff = new SqlCommand("SET STATISTICS XML OFF;", sqlConnection);
                await planOff.ExecuteNonQueryAsync();
            }

            foreach (string message in infoMessages)
            {
                foreach (System.Text.RegularExpressions.Match match in LogicalReadsRegex.Matches(message))
                {
                    // Skip "lob logical reads" which is matched separately
                    int idx = match.Index;
                    if (idx >= 4 && message.AsSpan(idx - 4, 4).Equals("lob ", StringComparison.OrdinalIgnoreCase))
                        continue;
                    totalLogicalReads += long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
                }

                foreach (System.Text.RegularExpressions.Match match in LobLogicalReadsRegex.Matches(message))
                    totalLobLogicalReads += long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);

                foreach (System.Text.RegularExpressions.Match match in ElapsedTimeRegex.Matches(message))
                    totalSqlElapsedMs += long.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            }
        }

        return (result, new BenchmarkStats(totalLogicalReads, totalLobLogicalReads, totalSqlElapsedMs, p95Ms, planXmls));
    }

    private static void AssertCoveringIndexPlan(IReadOnlyList<string> planXmls, string scenarioName)
    {
        Assert.Equal(2, planXmls.Count); // COUNT(*) plan and paged SELECT plan

        for (int i = 0; i < planXmls.Count; i++)
        {
            XDocument doc = XDocument.Parse(planXmls[i]);
            XNamespace ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

            var sortOps = doc.Descendants(ns + "RelOp")
                .Where(e => string.Equals((string?)e.Attribute("PhysicalOp"), "Sort", StringComparison.OrdinalIgnoreCase))
                .ToList();
            Assert.True(sortOps.Count == 0, $"{scenarioName} query #{i + 1} unexpectedly contained a Sort operator.");

            var accessedIndexes = doc.Descendants(ns + "Object")
                .Where(e => string.Equals((string?)e.Attribute("Table"), "[PersistedGrants]", StringComparison.OrdinalIgnoreCase))
                .Select(e => (string?)e.Attribute("Index"))
                .Where(idx => !string.IsNullOrEmpty(idx))
                .ToList();

            Assert.DoesNotContain("[PK_PersistedGrants]", accessedIndexes, StringComparer.OrdinalIgnoreCase);

            // The second query is always the paged SELECT — it must scan the covering CreationTime index.
            if (i == 1)
            {
                Assert.Contains($"[{FieldSalesPersistedGrantDbContext.PersistedGrantsCreationTimeIndexName}]",
                    accessedIndexes, StringComparer.OrdinalIgnoreCase);
            }
        }
    }

    private static void AssertListResultParity(ListResult<GrantListItem> expected, ListResult<GrantListItem> actual)
    {
        Assert.Equal(expected.TotalCount, actual.TotalCount);
        Assert.Equal(expected.PageNumber, actual.PageNumber);
        Assert.Equal(expected.PageSize, actual.PageSize);
        Assert.Equal(expected.Items.Count, actual.Items.Count);

        for (int i = 0; i < expected.Items.Count; i++)
        {
            GrantListItem e = expected.Items[i];
            GrantListItem a = actual.Items[i];
            Assert.Equal(e.Key.Value, a.Key.Value);
            Assert.Equal(e.Type, a.Type);
            Assert.Equal(e.SubjectId?.Value, a.SubjectId?.Value);
            Assert.Equal(e.SessionId, a.SessionId);
            Assert.Equal(e.ClientId.Value, a.ClientId.Value);
            Assert.Equal(e.ClientName, a.ClientName);
            Assert.Equal(e.Description, a.Description);
            Assert.Equal(e.CreationTime, a.CreationTime);
            Assert.Equal(e.Expiration, a.Expiration);
            Assert.Equal(e.IsExpired, a.IsExpired);
            Assert.Equal(e.ExpirationFormatted, a.ExpirationFormatted);
        }
    }

    private static async Task SeedLargeGrantsAsync(string connectionString, int rowCount, DateTime baseUtc)
    {
        string[] clients = ["client-alpha", "client-beta", "client-gamma", "client-delta"];
        string[] types = ["refresh_token", "authorization_code", "user_consent"];
        string payload = new('P', 65_536);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await using var tx = (SqlTransaction)await connection.BeginTransactionAsync();

        await using var cmd = new SqlCommand(
            """
            INSERT INTO dbo.PersistedGrants
                ([Key], [Type], [SubjectId], [SessionId], [ClientId], [Description], [CreationTime], [Expiration], [ConsumedTime], [Data])
            VALUES
                (@Key, @Type, @SubjectId, @SessionId, @ClientId, @Description, @CreationTime, @Expiration, NULL, @Data);
            """,
            connection,
            tx);

        SqlParameter pKey = cmd.Parameters.Add("@Key", System.Data.SqlDbType.NVarChar, 200);
        SqlParameter pType = cmd.Parameters.Add("@Type", System.Data.SqlDbType.NVarChar, 50);
        SqlParameter pSubject = cmd.Parameters.Add("@SubjectId", System.Data.SqlDbType.NVarChar, 200);
        SqlParameter pSession = cmd.Parameters.Add("@SessionId", System.Data.SqlDbType.NVarChar, 100);
        SqlParameter pClient = cmd.Parameters.Add("@ClientId", System.Data.SqlDbType.NVarChar, 200);
        SqlParameter pDesc = cmd.Parameters.Add("@Description", System.Data.SqlDbType.NVarChar, 200);
        SqlParameter pCreated = cmd.Parameters.Add("@CreationTime", System.Data.SqlDbType.DateTime2);
        SqlParameter pExp = cmd.Parameters.Add("@Expiration", System.Data.SqlDbType.DateTime2);
        SqlParameter pData = cmd.Parameters.Add("@Data", System.Data.SqlDbType.NVarChar, -1);
        pData.Value = payload;

        for (int i = 0; i < rowCount; i++)
        {
            // Group every 4 rows on the same CreationTime to exercise deterministic Id DESC tie-breaking.
            DateTime created = baseUtc.AddMinutes(-(i / 4));
            pKey.Value = $"bench-grant-key-{i:D5}";
            pType.Value = types[i % types.Length];
            pSubject.Value = $"user-subject-{i % 20:D2}";
            pSession.Value = $"session-{i % 50:D2}";
            pClient.Value = clients[i % clients.Length];
            pDesc.Value = $"Grant description #{i}";
            pCreated.Value = created;
            pExp.Value = baseUtc.AddDays(7);
            await cmd.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
    }

    private static async Task<IndexMetadata?> ReadIndexMetadataAsync(string connectionString, string indexName)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();

        await using var cmd = new SqlCommand(
            """
            SELECT i.type_desc, c.name, ic.key_ordinal, ic.is_descending_key, ic.is_included_column
            FROM sys.indexes i
            INNER JOIN sys.index_columns ic ON i.object_id = ic.object_id AND i.index_id = ic.index_id
            INNER JOIN sys.columns c ON ic.object_id = c.object_id AND ic.column_id = c.column_id
            WHERE i.object_id = OBJECT_ID(N'dbo.PersistedGrants')
              AND i.name = @IndexName
            ORDER BY ic.is_included_column, ic.key_ordinal, c.name;
            """,
            connection);
        cmd.Parameters.AddWithValue("@IndexName", indexName);

        string? typeDesc = null;
        var keyColumns = new List<(string Name, bool IsDescending)>();
        var includedColumns = new List<string>();

        await using SqlDataReader reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            typeDesc = reader.GetString(0);
            string colName = reader.GetString(1);
            bool isDescending = reader.GetBoolean(3);
            bool isIncluded = reader.GetBoolean(4);

            if (isIncluded)
                includedColumns.Add(colName);
            else
                keyColumns.Add((colName, isDescending));
        }

        return typeDesc is null ? null : new IndexMetadata(typeDesc, keyColumns, includedColumns);
    }

    private static FieldSalesPersistedGrantDbContext CreateOperationalContext(
        string connectionString,
        ServiceProvider provider,
        params IInterceptor[] interceptors)
    {
        var builder = new DbContextOptionsBuilder<FieldSalesPersistedGrantDbContext>()
            .UseApplicationServiceProvider(provider)
            .UseSqlServer(connectionString, sql =>
                sql.MigrationsAssembly(typeof(Program).Assembly.FullName).EnableRetryOnFailure());
        if (interceptors.Length > 0)
            builder.AddInterceptors(interceptors);
        return new FieldSalesPersistedGrantDbContext(builder.Options);
    }

    private static ConfigurationDbContext CreateConfigurationContext(string connectionString, ServiceProvider provider) =>
        new(new DbContextOptionsBuilder<ConfigurationDbContext>()
            .UseApplicationServiceProvider(provider)
            .UseSqlServer(connectionString, sql =>
                sql.MigrationsAssembly(typeof(Program).Assembly.FullName).EnableRetryOnFailure())
            .Options);

    private static ServiceProvider StoreOptionsProvider<TOptions>(TOptions options) where TOptions : class =>
        new ServiceCollection().AddSingleton(options).BuildServiceProvider();

    private static System.Data.SqlDbType MapDbType(System.Data.DbType dbType) => dbType switch
    {
        System.Data.DbType.Int32 => System.Data.SqlDbType.Int,
        System.Data.DbType.Int64 => System.Data.SqlDbType.BigInt,
        System.Data.DbType.DateTime2 => System.Data.SqlDbType.DateTime2,
        System.Data.DbType.DateTime => System.Data.SqlDbType.DateTime,
        _ => System.Data.SqlDbType.NVarChar
    };

    private static async Task DeleteDatabaseAsync(string connectionString)
    {
        try
        {
            var builder = new SqlConnectionStringBuilder(connectionString);
            string database = builder.InitialCatalog;
            builder.InitialCatalog = "master";

            await using var connection = new SqlConnection(builder.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                $"IF DB_ID('{database}') IS NOT NULL BEGIN " +
                $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; " +
                $"DROP DATABASE [{database}]; END";
            await command.ExecuteNonQueryAsync();
        }
        catch
        {
            // Best-effort cleanup of GUID-suffixed test databases.
        }
    }

    private sealed record IndexMetadata(
        string TypeDesc,
        IReadOnlyList<(string Name, bool IsDescending)> KeyColumns,
        IReadOnlyList<string> IncludedColumns);

    private sealed record BenchmarkStats(
        long LogicalReads,
        long LobLogicalReads,
        long SqlElapsedMs,
        double P95Ms,
        IReadOnlyList<string> PlanXmls);

    private sealed record CapturedCommand(
        string CommandText,
        IReadOnlyList<(string Name, object? Value, System.Data.DbType DbType, int Size)> Parameters);

    private sealed class CommandCaptureInterceptor : DbCommandInterceptor
    {
        private readonly List<CapturedCommand> _commands = [];
        public IReadOnlyList<CapturedCommand> Commands => _commands;

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            var parameters = new List<(string, object?, System.Data.DbType, int)>();
            foreach (DbParameter p in command.Parameters)
                parameters.Add((p.ParameterName, p.Value, p.DbType, p.Size));
            _commands.Add(new CapturedCommand(command.CommandText, parameters));
            return ValueTask.FromResult(result);
        }
    }
}
