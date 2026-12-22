using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Data;

public class FieldSalesPersistedGrantDbContext(DbContextOptions<FieldSalesPersistedGrantDbContext> options)
    : PersistedGrantDbContext<FieldSalesPersistedGrantDbContext>(options)
{
    public const string PersistedGrantsCreationTimeIndexName = "IX_PersistedGrants_CreationTime_Id";

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<PersistedGrant>(entity =>
        {
            var index = entity
                .HasIndex(g => new { g.CreationTime, g.Id }, PersistedGrantsCreationTimeIndexName)
                .IsDescending(true, true);

            if (Database.IsSqlServer())
            {
                index.IncludeProperties(g => new
                {
                    g.Key,
                    g.Type,
                    g.SubjectId,
                    g.SessionId,
                    g.ClientId,
                    g.Description,
                    g.Expiration
                });
            }
        });
    }
}
