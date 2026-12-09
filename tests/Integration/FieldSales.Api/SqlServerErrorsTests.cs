using FieldSales.Api.Catalogue;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Api.Tests;

/// <summary>Real SQL Server errors, raised once per test class: a duplicate key (2627), a duplicate unique index row (2601), a foreign
/// key violation (547) and a deadlock victim (1205). SqlException can't be constructed directly, so tests that need one take it here.</summary>
public sealed class SqlErrorSamples(SqlServerFixture sql) : IAsyncLifetime
{
    public SqlException DuplicateKey { get; private set; } = null!;
    public SqlException DuplicateIndexRow { get; private set; } = null!;
    public SqlException ForeignKey { get; private set; } = null!;
    public SqlException Deadlock { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        string connectionString = sql.CreateConnectionString("SqlErrors");
        await using (SqlConnection master = new(sql.ConnectionString))
        {
            await master.OpenAsync();
            await ExecuteAsync(master, null, $"CREATE DATABASE [{new SqlConnectionStringBuilder(connectionString).InitialCatalog}]");
        }
        await using SqlConnection setup = new(connectionString);
        await setup.OpenAsync();
        await ExecuteAsync(setup, null, """
            CREATE TABLE Parents (Id int PRIMARY KEY, Code nvarchar(10) NOT NULL, Value int NOT NULL);
            CREATE UNIQUE INDEX UX_Parents_Code ON Parents (Code);
            CREATE TABLE Children (Id int PRIMARY KEY, ParentId int NOT NULL REFERENCES Parents (Id));
            INSERT INTO Parents (Id, Code, Value) VALUES (1, 'one', 0), (2, 'two', 0);
            """);
        DuplicateKey = await FailAsync(setup, "INSERT INTO Parents (Id, Code, Value) VALUES (1, 'other', 0)");
        DuplicateIndexRow = await FailAsync(setup, "INSERT INTO Parents (Id, Code, Value) VALUES (3, 'one', 0)");
        ForeignKey = await FailAsync(setup, "INSERT INTO Children (Id, ParentId) VALUES (1, 99)");
        Deadlock = await DeadlockAsync(connectionString);
    }

    public Task DisposeAsync() => Task.CompletedTask;

    // Two transactions each hold one row and ask for the other's; SQL Server picks the low-priority one as the victim.
    private static async Task<SqlException> DeadlockAsync(string connectionString)
    {
        await using SqlConnection first = new(connectionString), second = new(connectionString);
        await first.OpenAsync();
        await second.OpenAsync();
        await ExecuteAsync(second, null, "SET DEADLOCK_PRIORITY LOW");
        await using SqlTransaction firstTransaction = first.BeginTransaction(), secondTransaction = second.BeginTransaction();
        await ExecuteAsync(first, firstTransaction, "UPDATE Parents SET Value = 1 WHERE Id = 1");
        await ExecuteAsync(second, secondTransaction, "UPDATE Parents SET Value = 1 WHERE Id = 2");
        Task firstWaits = ExecuteAsync(first, firstTransaction, "UPDATE Parents SET Value = 2 WHERE Id = 2");
        SqlException victim = await Assert.ThrowsAsync<SqlException>(() =>
            ExecuteAsync(second, secondTransaction, "UPDATE Parents SET Value = 2 WHERE Id = 1"));
        await firstWaits;
        await firstTransaction.RollbackAsync();
        return victim;
    }

    private static async Task<SqlException> FailAsync(SqlConnection connection, string command) =>
        await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(connection, null, command));

    private static async Task ExecuteAsync(SqlConnection connection, SqlTransaction? transaction, string text)
    {
        await using SqlCommand command = new(text, connection, transaction) { CommandTimeout = 60 };
        await command.ExecuteNonQueryAsync();
    }
}

[Collection(SqlServerCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Requires", "SqlServer")]
[Trait("Area", "Catalogue")]
public sealed class SqlServerErrorsTests(SqlErrorSamples errors) : IClassFixture<SqlErrorSamples>
{
    [Fact]
    public void Should_RaiseTheExpectedErrorNumbers_When_SamplesAreCreated() =>
        Assert.Equal([2627, 2601, 547, 1205],
            new[] { errors.DuplicateKey, errors.DuplicateIndexRow, errors.ForeignKey, errors.Deadlock }.Select(error => error.Number));

    [Fact]
    public void Should_FindAUniqueViolation_When_DuplicateKeyOrIndexRowIsRaisedDirectlyOrWrapped()
    {
        foreach (SqlException error in new[] { errors.DuplicateKey, errors.DuplicateIndexRow })
        {
            Assert.True(SqlServerErrors.IsUniqueViolation(error));
            Assert.True(SqlServerErrors.IsUniqueViolation(new DbUpdateException("save failed", error)));
            Assert.False(SqlServerErrors.IsReferenceOrDeadlockConflict(error));
        }
    }

    [Fact]
    public void Should_FindAReferenceOrDeadlockConflict_When_ForeignKeyOrDeadlockIsRaisedDirectlyOrWrapped()
    {
        foreach (SqlException error in new[] { errors.ForeignKey, errors.Deadlock })
        {
            Assert.True(SqlServerErrors.IsReferenceOrDeadlockConflict(error));
            Assert.True(SqlServerErrors.IsReferenceOrDeadlockConflict(new DbUpdateException("save failed", error)));
            Assert.True(SqlServerErrors.IsReferenceOrDeadlockConflict(
                new InvalidOperationException("retry limit", new DbUpdateException("save failed", error))));
            Assert.False(SqlServerErrors.IsUniqueViolation(error));
        }
    }

    [Fact]
    public void Should_FindNoKnownError_When_TheExceptionIsNotOneOfThem()
    {
        Exception[] others = [new InvalidOperationException("UNIQUE constraint failed"), new DbUpdateException("save failed"),
            new DbUpdateException("save failed", new TimeoutException())];
        Assert.All(others, other => Assert.False(SqlServerErrors.IsReferenceOrDeadlockConflict(other)));
        Assert.All(others, other => Assert.False(SqlServerErrors.IsUniqueViolation(other)));
    }
}
