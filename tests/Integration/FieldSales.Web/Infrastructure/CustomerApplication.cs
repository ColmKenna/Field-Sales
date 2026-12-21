extern alias CatalogueApi;


namespace FieldSales.Web.Tests;

public sealed class CustomerApplication(DirectorySqlServerFixture sql) : GeographyApplication(sql)
{
    protected override bool UseTestLocationUsage => false;
}
