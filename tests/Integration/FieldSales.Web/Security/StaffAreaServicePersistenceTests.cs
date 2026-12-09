using System.Security.Claims;
using FieldSales.Web.Data;
using FieldSales.Web.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace FieldSales.Web.Tests;

[Trait("Category", "Integration")]

public sealed class StaffAreaServicePersistenceTests
{
    [Theory]
    [InlineData(0, false, StaffLandingStatus.Denied, null)]
    [InlineData(1, false, StaffLandingStatus.Direct, "/Rep")]
    [InlineData(2, false, StaffLandingStatus.Choose, null)]
    [InlineData(2, true, StaffLandingStatus.Direct, "/Manager")]
    public async Task Landing_UsesRememberedAreaBeforeSingleOrMultipleChoices(int count, bool remember, StaffLandingStatus expected, string? route)
    {
        await using SqliteConnection connection = await OpenDatabaseAsync();
        await using ServiceProvider services = CreateServices(connection);
        StaffAreaService service = new(services.GetRequiredService<StaffWebDbContext>(), TimeProvider.System);
        string[] roles = new[] { StaffRoles.FieldSalesperson, StaffRoles.SalesManager }.Take(count).ToArray();
        ClaimsPrincipal user = User(roles);
        if (remember) Assert.True(await service.RememberAreaAsync(user, StaffAreas.Manager, CancellationToken.None));
        StaffLanding landing = await service.ResolveLandingAsync(user, CancellationToken.None);
        Assert.Equal(expected, landing.Status);
        Assert.Equal(route, landing.Route);
        Assert.Equal(count, landing.Areas.Count);
        if (remember)
        {
            StaffLanding revoked = await service.ResolveLandingAsync(User(StaffRoles.FieldSalesperson), CancellationToken.None);
            Assert.Equal("/Rep", revoked.Route);
        }
    }

    [Fact]
    public async Task RememberedAreaIsReturnedOnlyWhileStaffStillHasItsRole()
    {
        await using SqliteConnection connection = await OpenDatabaseAsync();
        await using ServiceProvider services = CreateServices(connection);
        await using StaffWebDbContext db = services.GetRequiredService<StaffWebDbContext>();
        StaffAreaService service = new(services.GetRequiredService<StaffWebDbContext>(), TimeProvider.System);
        ClaimsPrincipal user = User(StaffRoles.FieldSalesperson, StaffRoles.SalesManager);

        Assert.True(await service.RememberAreaAsync(user, StaffAreas.Manager, CancellationToken.None));
        Assert.Equal("/Manager", await service.GetLastPermittedAreaAsync(user, CancellationToken.None));
        Assert.Null(await service.GetLastPermittedAreaAsync(User(StaffRoles.FieldSalesperson), CancellationToken.None));
        Assert.Null(await service.GetLastPermittedAreaAsync(User(StaffRoles.HeadOfficeUser), CancellationToken.None));
    }

    [Fact]
    public async Task CannotRememberAnUnknownOrUnpermittedArea()
    {
        await using SqliteConnection connection = await OpenDatabaseAsync();
        await using ServiceProvider services = CreateServices(connection);
        await using StaffWebDbContext db = services.GetRequiredService<StaffWebDbContext>();
        StaffAreaService service = new(services.GetRequiredService<StaffWebDbContext>(), TimeProvider.System);

        Assert.False(await service.RememberAreaAsync(User(StaffRoles.FieldSalesperson), StaffAreas.Manager, CancellationToken.None));
        Assert.False(await service.RememberAreaAsync(User(StaffRoles.FieldSalesperson), "unknown", CancellationToken.None));
        Assert.Empty(await db.StaffAreaPreferences.ToListAsync());
    }

    [Fact]
    public async Task Should_NotWrite_When_RememberedAreaIsUnchanged()
    {
        await using SqliteConnection connection = await OpenDatabaseAsync();
        await using ServiceProvider services = CreateServices(connection);
        StaffWebDbContext db = services.GetRequiredService<StaffWebDbContext>();
        MovableClock clock = new();
        StaffAreaService service = new(db, clock);
        ClaimsPrincipal user = User(StaffRoles.FieldSalesperson, StaffRoles.SalesManager);
        DateTimeOffset first = clock.Now;

        Assert.True(await service.RememberAreaAsync(user, StaffAreas.Manager, CancellationToken.None));
        clock.Now = clock.Now.AddDays(1);
        Assert.True(await service.RememberAreaAsync(user, StaffAreas.Manager, CancellationToken.None));
        Assert.Equal(first, (await db.StaffAreaPreferences.AsNoTracking().SingleAsync()).UpdatedUtc);

        clock.Now = clock.Now.AddDays(1);
        Assert.True(await service.RememberAreaAsync(user, StaffAreas.Rep, CancellationToken.None));
        StaffAreaPreference changed = await db.StaffAreaPreferences.AsNoTracking().SingleAsync();
        Assert.Equal((StaffAreas.Rep, clock.Now), (changed.Area, changed.UpdatedUtc));
    }

    [Fact]
    public async Task Should_KeepThisVisit_When_AnotherFirstVisitSavesThePreferenceFirst()
    {
        await using SqliteConnection connection = await OpenDatabaseAsync();
        await using ServiceProvider services = CreateServices(connection);
        // The competing request's row lands between this request's read and its insert.
        await using StaffWebDbContext db = new(new DbContextOptionsBuilder<StaffWebDbContext>()
            .UseSqlite(connection).AddInterceptors(new CompetingInsert()).Options);
        StaffAreaService service = new(db, TimeProvider.System);

        Assert.True(await service.RememberAreaAsync(User(StaffRoles.FieldSalesperson, StaffRoles.SalesManager),
            StaffAreas.Manager, CancellationToken.None));

        StaffAreaPreference saved = await db.StaffAreaPreferences.AsNoTracking().SingleAsync();
        Assert.Equal(("staff-1", StaffAreas.Manager), (saved.SubjectId, saved.Area));
    }

    private sealed class MovableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class CompetingInsert : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            await using var command = eventData.Context!.Database.GetDbConnection().CreateCommand();
            command.CommandText = "INSERT INTO StaffAreaPreferences (SubjectId, Area, UpdatedUtc) VALUES ('staff-1', 'rep', '2026-12-01 09:00:00+00:00')";
            await command.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }

    private static async Task<SqliteConnection> OpenDatabaseAsync()
    {
        SqliteConnection connection = new("Data Source=:memory:");
        await connection.OpenAsync();
        return connection;
    }

    private static ServiceProvider CreateServices(SqliteConnection connection)
    {
        ServiceCollection services = new();
        services.AddDbContext<StaffWebDbContext>(options => options.UseSqlite(connection));
        ServiceProvider provider = services.BuildServiceProvider();
        provider.GetRequiredService<StaffWebDbContext>().Database.EnsureCreated();
        return provider;
    }

    private static ClaimsPrincipal User(params string[] roles) => new(new ClaimsIdentity(
        [new Claim("sub", "staff-1"), .. roles.Select(role => new Claim("role", role))],
        "Cookies", "name", "role"));
}
