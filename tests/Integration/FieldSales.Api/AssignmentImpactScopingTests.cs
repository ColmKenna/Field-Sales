using System.Collections;
using System.Data;
using System.Data.Common;
using FieldSales.Api.Coverage;
using FieldSales.Api.Directory;
using FieldSales.Directory.Contracts;
using FieldSales.StaffAccess;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace FieldSales.Api.Tests;

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Coverage")]
public sealed class AssignmentImpactScopingTests(SqlServerFixture sql)
{
    [Fact]
    public async Task Should_NotLockOrBlockUnrelatedRegionWrites_When_SingleUnitOrTransferPreviewRunsInSerializableTransaction()
    {
        string connectionString = sql.CreateConnectionString("ImpactLocks");
        var options = new DbContextOptionsBuilder<DirectoryDbContext>().UseSqlServer(connectionString).Options;

        await using var setup = new DirectoryDbContext(options);
        await setup.Database.MigrateAsync();

        try
        {
            var regionA = await SeedRegionAsync(setup, "Region-A", 2, 5, 10, "rep-a", "mgr-a");
            // Seed additional unrelated regions so tables span multiple pages and SQL Server uses index seeks.
            for (int r = 0; r < 8; r++)
                _ = await SeedRegionAsync(setup, $"Region-Mid-{r}", 2, 5, 10, $"rep-mid-{r}", $"mgr-mid-{r}");
            var regionC = await SeedRegionAsync(setup, "Region-C", 2, 5, 10, "rep-c", "mgr-c");

            // 1. Single-town preview under IsolationLevel.Serializable on Region A.
            await AssertNoBlockingOnUnrelatedRegionAsync(
                options,
                regionC,
                "SingleTownPreview",
                async db =>
                {
                    var ownership = new CoverageOwnershipReader(db);
                    var inputs = await AssignmentImpactInputs.ReadForTargetAsync(
                        db, ownership, new(TerritoryLevel.Town, regionA.TownIds[0]), "rep-a", CancellationToken.None);
                    Assert.Equal(10, inputs.Locations.Length);
                    Assert.Single(inputs.Geography.Regions);
                    Assert.Equal(regionA.RegionId, inputs.Geography.Regions[0].Id);
                });

            // 2. Single-town transfer preview under IsolationLevel.Serializable on Region A's town assignment.
            await AssertNoBlockingOnUnrelatedRegionAsync(
                options,
                regionC,
                "TransferPreview",
                async db =>
                {
                    var ownership = new CoverageOwnershipReader(db);
                    var selected = await db.TerritoryAssignments.AsNoTracking()
                        .Where(row => row.Id == regionA.TownAssignmentId).ToArrayAsync();
                    var inputs = await AssignmentImpactInputs.ReadForTargetsAsync(
                        db, ownership, selected, "rep-a", ["rep-a", "rep-mid-0"], CancellationToken.None);
                    Assert.Equal(10, inputs.Locations.Length);
                    Assert.Single(inputs.Geography.Regions);
                    Assert.Equal(regionA.RegionId, inputs.Geography.Regions[0].Id);
                });
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync();
        }
    }

    [Fact]
    public async Task Should_KeepRowsReadAndFingerprintSizeConstant_When_UnrelatedRegionsGrow()
    {
        string connectionString = sql.CreateConnectionString("ImpactConstantRows");
        var counter = new SqlRowCountInterceptor();
        var options = new DbContextOptionsBuilder<DirectoryDbContext>()
            .UseSqlServer(connectionString)
            .AddInterceptors(counter)
            .Options;

        await using var setup = new DirectoryDbContext(options);
        await setup.Database.MigrateAsync();

        try
        {
            var targetRegion = await SeedRegionAsync(setup, "TargetRegion", 1, 2, 5, "rep-target", "mgr-target");
            var staff = new Dictionary<string, StaffDirectoryEntry>(StringComparer.Ordinal)
            {
                ["actor"] = new("actor", "Actor", [BusinessRoles.HeadOfficeUser], true),
                ["rep-target"] = new("rep-target", "Target Rep", [BusinessRoles.FieldSalesperson], true),
                ["rep-recv"] = new("rep-recv", "Receiving Rep", [BusinessRoles.FieldSalesperson], true)
            };
            setup.RepReportingLines.Add(RepReportingLine.Create("rep-recv", "mgr-target"));
            await setup.SaveChangesAsync();

            var baseline = await MeasureScopedReadsAsync(options, counter, targetRegion, staff);

            // Add 8 unrelated regions (16 counties, 32 towns, 160 locations, 16 assignments, 8 reps).
            for (int r = 0; r < 8; r++)
            {
                string rep = $"rep-other-{r}";
                await SeedRegionAsync(setup, $"Unrelated-{r}", 2, 2, 5, rep, $"mgr-other-{r}");
                staff[rep] = new(rep, $"Other Rep {r}", [BusinessRoles.FieldSalesperson], true);
            }

            var afterGrowth = await MeasureScopedReadsAsync(options, counter, targetRegion, staff);

            Assert.Equal(baseline.SingleTownRows, afterGrowth.SingleTownRows);
            Assert.Equal(baseline.SingleTownFingerprintBytes, afterGrowth.SingleTownFingerprintBytes);
            Assert.Equal(baseline.TransferPreviewRows, afterGrowth.TransferPreviewRows);
            Assert.Equal(baseline.TransferPreviewFingerprintBytes, afterGrowth.TransferPreviewFingerprintBytes);
            Assert.Equal(baseline.TransferReviewRows, afterGrowth.TransferReviewRows);
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync();
        }
    }

    private static async Task AssertNoBlockingOnUnrelatedRegionAsync(
        DbContextOptions<DirectoryDbContext> options,
        SeededRegion unrelated,
        string tag,
        Func<DirectoryDbContext, Task> runScopedRead)
    {
        await using var readerDb = new DirectoryDbContext(options);
        await using var tx = await readerDb.Database.BeginTransactionAsync(IsolationLevel.Serializable);

        await runScopedRead(readerDb);

        // Verify no table-level shared (S) locks were acquired on any directory/coverage table.
        var tableSharedLocks = await readerDb.Database.SqlQuery<string>($"""
            SELECT t.[name] AS [Value]
            FROM sys.dm_tran_locks AS l
            INNER JOIN sys.tables AS t
                ON l.resource_type = 'OBJECT'
               AND l.resource_associated_entity_id = CAST(t.object_id AS BIGINT)
            WHERE l.request_session_id = @@SPID
              AND l.request_mode IN ('S', 'SIX', 'X')
              AND t.[name] IN (
                  'Regions', 'Counties', 'Towns', 'Locations', 'TerritoryAssignments', 'RepReportingLines')
            """).ToArrayAsync();
        Assert.Empty(tableSharedLocks);

        // Execute concurrent writes to the unrelated region on a separate connection with a short lock timeout.
        await using var writerDb = new DirectoryDbContext(options);
        await writerDb.Database.OpenConnectionAsync();
        await writerDb.Database.ExecuteSqlRawAsync("SET LOCK_TIMEOUT 3000;");

        string updatedName = $"{tag}-{Guid.NewGuid():N}";
        Assert.Equal(1, await writerDb.Regions.Where(row => row.Id == unrelated.RegionId)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, updatedName)));
        Assert.Equal(1, await writerDb.Counties.Where(row => row.Id == unrelated.CountyId)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, updatedName)));
        Assert.Equal(1, await writerDb.Towns.Where(row => row.Id == unrelated.TownIds[0])
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, updatedName)));
        Assert.Equal(1, await writerDb.Locations.Where(row => row.Id == unrelated.LocationIds[0])
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Name, updatedName)));

        Guid newLocId = Guid.NewGuid();
        string newLocName = "Concurrent-" + newLocId.ToString("N");
        await writerDb.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO [Locations] ([Id], [CustomerId], [TownId], [Name], [NormalizedName]) VALUES ({newLocId}, {unrelated.CustomerId}, {unrelated.TownIds[0]}, {newLocName}, {newLocName.ToUpperInvariant()})");

        Assert.Equal(1, await writerDb.RepReportingLines.Where(row => row.RepSubject == unrelated.RepSubject)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ManagerSubject, "mgr-updated-" + tag)));

        await tx.CommitAsync();
    }

    private static async Task<ScopedMeasurements> MeasureScopedReadsAsync(
        DbContextOptions<DirectoryDbContext> options,
        SqlRowCountInterceptor counter,
        SeededRegion target,
        IReadOnlyDictionary<string, StaffDirectoryEntry> staff)
    {
        var scopedStaff = new Dictionary<string, StaffDirectoryEntry>(StringComparer.Ordinal)
        {
            ["actor"] = staff["actor"],
            ["rep-target"] = staff["rep-target"],
            ["rep-recv"] = staff["rep-recv"]
        };

        await using var db = new DirectoryDbContext(options);
        var ownership = new CoverageOwnershipReader(db);

        counter.Reset();
        var townInputs = await AssignmentImpactInputs.ReadForTargetAsync(
            db, ownership, new(TerritoryLevel.Town, target.TownIds[0]), "rep-target", CancellationToken.None);
        int singleTownRows = counter.TotalRows;
        int singleTownFpBytes = townInputs.SerializeFingerprint(scopedStaff, BusinessRoles.HeadOfficeUser).Length;

        counter.Reset();
        var selected = await db.TerritoryAssignments.AsNoTracking()
            .Where(row => row.Id == target.CountyAssignmentId).ToArrayAsync();
        var transferInputs = await AssignmentImpactInputs.ReadForTargetsAsync(
            db, ownership, selected, "rep-target", ["rep-target", "rep-recv"], CancellationToken.None);
        int transferRows = counter.TotalRows;
        int transferFpBytes = transferInputs.SerializeFingerprint(scopedStaff, BusinessRoles.HeadOfficeUser).Length;

        counter.Reset();
        _ = await AssignmentImpactInputs.ReadTransferReviewAsync(
            db, ownership, "rep-target", [], "mgr-target", CancellationToken.None);
        int reviewRows = counter.TotalRows;

        return new(singleTownRows, singleTownFpBytes, transferRows, transferFpBytes, reviewRows);
    }

    private static async Task<SeededRegion> SeedRegionAsync(
        DirectoryDbContext db,
        string prefix,
        int countyCount,
        int townsPerCounty,
        int locationsPerTown,
        string repSubject,
        string managerSubject)
    {
        Guid regionId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO [Regions] ([Id], [Name], [NormalizedName], [IsArchived]) VALUES ({regionId}, {prefix}, {prefix.ToUpperInvariant()}, 0)");

        Guid customerId = Guid.NewGuid();
        string customerName = $"{prefix} Customer";
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO [Customers] ([Id], [Name]) VALUES ({customerId}, {customerName})");

        if (!await db.RepReportingLines.AnyAsync(row => row.RepSubject == repSubject))
        {
            db.RepReportingLines.Add(RepReportingLine.Create(repSubject, managerSubject));
            await db.SaveChangesAsync();
        }

        Guid firstCountyId = Guid.Empty;
        List<Guid> townIds = [];
        List<Guid> locationIds = [];

        for (int c = 0; c < countyCount; c++)
        {
            Guid countyId = Guid.NewGuid();
            if (c == 0) firstCountyId = countyId;
            string countyName = $"{prefix}-County-{c}";
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO [Counties] ([Id], [Name], [NormalizedName], [RegionId], [IsArchived]) VALUES ({countyId}, {countyName}, {countyName.ToUpperInvariant()}, {regionId}, 0)");

            for (int t = 0; t < townsPerCounty; t++)
            {
                Guid townId = Guid.NewGuid();
                townIds.Add(townId);
                string townName = $"{prefix}-C{c}-Town-{t}";
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"INSERT INTO [Towns] ([Id], [Name], [NormalizedName], [CountyId], [IsArchived]) VALUES ({townId}, {townName}, {townName.ToUpperInvariant()}, {countyId}, 0)");

                for (int l = 0; l < locationsPerTown; l++)
                {
                    Guid locId = Guid.NewGuid();
                    locationIds.Add(locId);
                    string locName = $"{prefix}-C{c}-T{t}-Loc-{l}";
                    await db.Database.ExecuteSqlInterpolatedAsync(
                        $"INSERT INTO [Locations] ([Id], [CustomerId], [TownId], [Name], [NormalizedName]) VALUES ({locId}, {customerId}, {townId}, {locName}, {locName.ToUpperInvariant()})");
                }
            }
        }

        var countyAssignment = TerritoryAssignment.Create(repSubject, new(TerritoryLevel.County, firstCountyId));
        var townAssignment = TerritoryAssignment.Create(repSubject, new(TerritoryLevel.Town, townIds[1]));
        db.TerritoryAssignments.AddRange(countyAssignment, townAssignment);
        await db.SaveChangesAsync();

        return new(regionId, firstCountyId, townIds.ToArray(), locationIds.ToArray(), customerId, repSubject,
            countyAssignment.Id, townAssignment.Id);
    }

    private sealed record SeededRegion(
        Guid RegionId,
        Guid CountyId,
        Guid[] TownIds,
        Guid[] LocationIds,
        Guid CustomerId,
        string RepSubject,
        Guid CountyAssignmentId,
        Guid TownAssignmentId);

    private sealed record ScopedMeasurements(
        int SingleTownRows,
        int SingleTownFingerprintBytes,
        int TransferPreviewRows,
        int TransferPreviewFingerprintBytes,
        int TransferReviewRows);

    private sealed class SqlRowCountInterceptor : DbCommandInterceptor
    {
        private int _totalRows;
        public int TotalRows => Volatile.Read(ref _totalRows);
        public void Reset() => Interlocked.Exchange(ref _totalRows, 0);

        public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result) =>
            new CountingDbDataReader(result, () => Interlocked.Increment(ref _totalRows));

        public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            DbDataReader result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult<DbDataReader>(new CountingDbDataReader(result, () => Interlocked.Increment(ref _totalRows)));
    }

    private sealed class CountingDbDataReader(DbDataReader inner, Action onRow) : DbDataReader
    {
        public override bool Read()
        {
            bool read = inner.Read();
            if (read) onRow();
            return read;
        }

        public override async Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            bool read = await inner.ReadAsync(cancellationToken);
            if (read) onRow();
            return read;
        }

        public override int FieldCount => inner.FieldCount;
        public override int RecordsAffected => inner.RecordsAffected;
        public override bool HasRows => inner.HasRows;
        public override bool IsClosed => inner.IsClosed;
        public override int Depth => inner.Depth;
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
        public override IEnumerator GetEnumerator() => inner.GetEnumerator();
        public override void Close() => inner.Close();
        public override Task CloseAsync() => inner.CloseAsync();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override ValueTask DisposeAsync() => inner.DisposeAsync();
    }
}
