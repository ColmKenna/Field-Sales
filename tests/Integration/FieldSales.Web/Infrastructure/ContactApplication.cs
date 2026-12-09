extern alias CatalogueApi;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using DirectoryDbContext = CatalogueApi::FieldSales.Api.Directory.DirectoryDbContext;

namespace FieldSales.Web.Tests;

public sealed class ContactApplication(DirectorySqlServerFixture sql) : GeographyApplication(sql)
{
    protected override bool UseTestLocationUsage => false;

    public async Task ResetContactsAsync()
    {
        await using (var scope = Api.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DirectoryDbContext>();
            // Test cleanup breaks the intentional Main/link FK cycle inside a transaction,
            // then restores its trusted constraint before any scenario can run.
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync("""
                DISABLE TRIGGER [TR_Locations_MainGuard] ON [Locations];
                UPDATE [Locations] SET RetiredMainContactId=NULL;
                ALTER TABLE [Locations] NOCHECK CONSTRAINT [FK_Locations_MainContactLink];
                DELETE FROM [LocationContacts];
                UPDATE [Locations] SET MainContactId=NULL;
                ALTER TABLE [Locations] WITH CHECK CHECK CONSTRAINT [FK_Locations_MainContactLink];
                DELETE FROM [Contacts];
                ENABLE TRIGGER [TR_Locations_MainGuard] ON [Locations];
                """);
            await transaction.CommitAsync();
        }
        await ResetAsync();
    }
}
