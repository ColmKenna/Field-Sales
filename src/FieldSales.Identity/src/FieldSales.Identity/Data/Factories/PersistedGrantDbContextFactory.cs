using Duende.IdentityServer.EntityFramework.Options;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FieldSales.Identity.Data.Factories;

public sealed class PersistedGrantDbContextFactory : IDesignTimeDbContextFactory<FieldSalesPersistedGrantDbContext>
{
    public FieldSalesPersistedGrantDbContext CreateDbContext(string[] args)
    {
        var services = new ServiceCollection();
        services.AddSingleton(new OperationalStoreOptions());
        ServiceProvider serviceProvider = services.BuildServiceProvider();

        var optionsBuilder = new DbContextOptionsBuilder<FieldSalesPersistedGrantDbContext>();
        optionsBuilder.UseApplicationServiceProvider(serviceProvider);
        optionsBuilder.UseSqlServer(
            "Server=(localdb)\\mssqllocaldb;Database=IdentityOperationalDb_DesignTime;Trusted_Connection=True;MultipleActiveResultSets=true",
            sql => sql.MigrationsAssembly(typeof(PersistedGrantDbContextFactory).Assembly.FullName));

        return new FieldSalesPersistedGrantDbContext(optionsBuilder.Options);
    }
}