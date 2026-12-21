using System.Security.Claims;
using FieldSales.StaffAccess;
using FieldSales.Api.Catalogue;
using FieldSales.Api.Directory;
using FieldSales.Api.Coverage;
using FieldSales.Api.Ordering;
using FieldSales.Api.Pricing;
using FieldSales.Api.TabletSync;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();
builder.AddSqlServerDbContext<CatalogueDbContext>("CatalogueDb");
builder.AddSqlServerDbContext<DirectoryDbContext>("DirectoryDb");
builder.AddSqlServerDbContext<OrderingDbContext>("OrderingDb");
builder.Services.AddScoped<GeographyStore>();
builder.Services.AddScoped<CustomerStore>();
builder.Services.AddScoped<FieldSales.Api.Pricing.CustomerTierPricing>();
builder.Services.AddScoped<CoverageReadStore>();
builder.Services.AddScoped<RepTerritoryReader>();
builder.Services.AddScoped<LocationCoverageReader>();
builder.Services.AddScoped<UnassignedCoverageReader>();
builder.Services.AddScoped<CoverageOwnershipReader>();
builder.Services.AddScoped<AssignmentHistoryWriter>();
builder.Services.AddScoped<AssignmentHistoryReadStore>();
builder.Services.AddScoped<CoverageStaffProvider>();
builder.Services.AddScoped<TerritoryAssignmentStore>();
builder.Services.AddScoped<AssignmentTransferStore>();
builder.Services.AddScoped<AssignmentReviewStore>();
builder.Services.AddSingleton<AssignmentPreviewProofs>();
builder.Services.AddScoped<RestrictionPermissionWriter>();
builder.Services.AddScoped<RestrictionPermissionStore>();
builder.Services.AddScoped<RestrictionPermissionCohortStore>();
builder.Services.AddScoped<ReportingLineStore>();
builder.Services.AddScoped<IDirectorySnapshotReader, DirectorySnapshotReader>();
builder.Services.AddScoped<ICatalogueSnapshotReader, CatalogueSnapshotReader>();
builder.Services.AddScoped<IOrderingSnapshotReader, OrderingSnapshotReader>();
builder.Services.AddScoped<TabletSnapshotBuilder>();
builder.Services.AddOptions<TabletSnapshotOptions>().Bind(builder.Configuration.GetSection(TabletSnapshotOptions.Section))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddScoped<TabletWorkReceiver>();
builder.Services.AddSingleton<ServedSnapshotCache>();
builder.Services.AddScoped<ServedSnapshots>();
builder.Services.AddScoped<ICapturedWorkCheck, CapturedWorkCheck>();
builder.Services.AddOptions<OrderCutOffOptions>().Bind(builder.Configuration.GetSection(OrderCutOffOptions.Section)).ValidateOnStart();
builder.Services.AddSingleton<IValidateOptions<OrderCutOffOptions>, OrderCutOffOptionsValidator>();
// Validated at start-up above, so the schedule always reads.
builder.Services.AddSingleton(services =>
    OrderCutOffSchedule.From(services.GetRequiredService<IOptions<OrderCutOffOptions>>().Value, out _)!);
builder.Services.AddOptions<OrderAcceptanceOptions>().Bind(builder.Configuration.GetSection(OrderAcceptanceOptions.Section));
builder.Services.AddScoped<OrderAcceptance>();
builder.Services.AddOptions<ProductRetirementOptions>().BindConfiguration("ProductRetirement")
    .Validate(options => options.WindowDays > 0 && options.WindowDays <= DateTime.UtcNow.Subtract(DateTime.MinValue).Days,
        "ProductRetirement:WindowDays must be positive and fit within the calendar.")
    .ValidateOnStart();
builder.Services.AddScoped<ProductRetirement>();
builder.Services.AddScoped<OrderDecisions>();
builder.Services.AddScoped<OrderDespatches>();
// T-7.4.1: each kind of order annotation is an annotator; a later one is registered beside New location.
builder.Services.AddOptions<OrderAnnotationOptions>().Bind(builder.Configuration.GetSection(OrderAnnotationOptions.Section))
    .ValidateDataAnnotations().ValidateOnStart();
builder.Services.AddScoped<IOrderAnnotator, NewLocationAnnotator>();
builder.Services.AddScoped<IOrderAnnotator, RepFlaggedAnnotator>();
builder.Services.AddScoped<OrderAnnotations>();
// T-8.4.1: accepting an order removes lines whose products are gone for good, reading availability from the catalogue.
builder.Services.AddScoped<IOrderProductAvailability, CatalogueOrderProductAvailability>();
builder.Services.AddScoped<OrderAcceptanceRecords>();
builder.Services.AddHostedService<OrderAcceptanceWorker>();
builder.Services.AddScoped<WarehouseReleaseSender>();
builder.Services.AddHostedService<WarehouseReleaseWorker>();
builder.Services.AddOptions<WarehouseReleaseOptions>().Bind(builder.Configuration.GetSection(WarehouseReleaseOptions.Section))
    .ValidateDataAnnotations()
    .Validate(options => options.IsComplete,
        $"{WarehouseReleaseOptions.Section} needs an https BaseAddress and an ApiKey from the secret store when it is Enabled.")
    .ValidateOnStart();
// Omits AddSafeReadResilience() by design: retries follow the release's own schedule, always
// with the same release id and body, and one attempt is bounded by the configured timeout alone.
builder.Services.AddHttpClient<WarehouseReleaseClient>((services, http) =>
{
    WarehouseReleaseOptions warehouse = services.GetRequiredService<IOptions<WarehouseReleaseOptions>>().Value;
    if (Uri.TryCreate(warehouse.BaseAddress, UriKind.Absolute, out Uri? address))
        http.BaseAddress = address.AbsoluteUri.EndsWith('/') ? address : new Uri(address.AbsoluteUri + "/");
    http.Timeout = TimeSpan.FromSeconds(warehouse.TimeoutSeconds);
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddLocationCoordinates(builder.Configuration);
builder.Services.AddScoped<ContactStore>();
builder.Services.AddScoped<GeographyUsageReader>();
builder.Services.AddKeyedScoped<FieldSales.ReferenceData.IReferenceUsageSource>("directory", (services, _) =>
    new FieldSales.Api.ForeignKeyUsageSource<County>(() => services.GetRequiredService<DirectoryDbContext>().Counties,
        county => county.RegionId, "counties", "regions", "county", "counties"));
builder.Services.AddKeyedScoped<FieldSales.ReferenceData.IReferenceUsageSource>("directory", (services, _) =>
    new FieldSales.Api.ForeignKeyUsageSource<Town>(() => services.GetRequiredService<DirectoryDbContext>().Towns,
        town => town.CountyId, "towns", "counties", "town", "towns"));
builder.Services.AddKeyedScoped<FieldSales.ReferenceData.IReferenceUsageSource>("directory", (services, _) =>
    new FieldSales.Api.ForeignKeyUsageSource<Location>(() => services.GetRequiredService<DirectoryDbContext>().Locations,
        location => location.TownId, "locations", "towns", "location", "locations"));
builder.Services.AddKeyedScoped<FieldSales.ReferenceData.IReferenceUsageSource, TerritoryGeographyUsageSource>("directory");
builder.Services.AddKeyedScoped<IReferenceListStore, LocationTypeListStore>(DirectoryTypeEndpoints.ServicesKey);
builder.Services.AddKeyedScoped<IReferenceListStore, ContactTypeListStore>(DirectoryTypeEndpoints.ServicesKey);
builder.Services.AddKeyedScoped<FieldSales.ReferenceData.IReferenceUsageSource>(DirectoryTypeEndpoints.ServicesKey, (services, _) =>
    new FieldSales.Api.ForeignKeyUsageSource<Location>(() => services.GetRequiredService<DirectoryDbContext>().Locations,
        location => location.LocationTypeId, "locations", FieldSales.ReferenceData.ReferenceListKeys.LocationTypes, "location", "locations"));
builder.Services.AddKeyedScoped<FieldSales.ReferenceData.IReferenceUsageSource>(DirectoryTypeEndpoints.ServicesKey, (services, _) =>
    new FieldSales.Api.ForeignKeyUsageSource<Contact>(() => services.GetRequiredService<DirectoryDbContext>().Contacts,
        contact => contact.ContactTypeId, "contacts", FieldSales.ReferenceData.ReferenceListKeys.ContactTypes, "contact", "contacts"));
builder.Services.AddKeyedScoped<ReferenceCatalogueRegistry>(DirectoryTypeEndpoints.ServicesKey, (services, key) => new(
    services.GetKeyedServices<IReferenceListStore>(key), services.GetKeyedServices<FieldSales.ReferenceData.IReferenceUsageSource>(key)));
builder.Services.AddKeyedScoped<FieldSales.ReferenceData.IReferenceUsageReader>(DirectoryTypeEndpoints.ServicesKey, (services, key) =>
    new ReferenceUsageReader(services.GetRequiredKeyedService<ReferenceCatalogueRegistry>(key),
        services.GetRequiredService<ILogger<ReferenceUsageReader>>()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<IReferenceListStore, BrandListStore>();
builder.Services.AddScoped<IReferenceListStore, ProductProfileListStore>();
builder.Services.AddScoped<IReferenceListStore, AttributeNameListStore>();
builder.Services.AddScoped<IReferenceListStore, SupplierListStore>();
builder.Services.AddScoped<IReferenceListStore, RestrictionGroupListStore>();
builder.Services.AddScoped<FieldSales.ReferenceData.IReferenceUsageSource, ProductBrandUsageSource>();
builder.Services.AddScoped<FieldSales.ReferenceData.IReferenceUsageSource, ProductReferenceUsageSource>();
builder.Services.AddScoped<FieldSales.ReferenceData.IReferenceUsageSource>(services =>
    new FieldSales.Api.ForeignKeyUsageSource<RestrictionPermission>(() => services.GetRequiredService<CatalogueDbContext>().RestrictionPermissions,
        row => row.RestrictionGroupId, RestrictionGroupListStore.PermissionSource, FieldSales.ReferenceData.ReferenceListKeys.RestrictionGroups,
        "permission", "permissions"));
builder.Services.AddScoped<RestrictionPermissionReader>();
builder.Services.AddScoped<ReferenceCatalogueRegistry>();
builder.Services.AddScoped<FieldSales.ReferenceData.IReferenceUsageReader, ReferenceUsageReader>();
builder.Services.AddScoped<ProductBrandAssignments>();
builder.Services.AddScoped<ProductReferenceAssignments>();
builder.Services.AddHttpClient<IStaffRoleLookup, HttpStaffRoleLookup>().AddSafeReadResilience();
builder.Services.AddHttpClient<IStaffDirectory, HttpStaffDirectory>().AddSafeReadResilience();

const string roleLookupUnavailableKey = StaffApiContract.LookupUnavailableKey;

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = builder.Configuration.Required("Authentication:Authority", "Authentication:Authority is required.", allowBlank: true);
        options.Audience = StaffApiContract.Audience;
        options.RequireHttpsMetadata = true;
        options.MapInboundClaims = false;
        options.TokenValidationParameters.RoleClaimType = "role";
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                string? subject = context.Principal.GetStaffSubject();
                string authorization = context.Request.Headers.Authorization.ToString();
                if (string.IsNullOrWhiteSpace(subject)
                    || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                {
                    context.Fail("The staff token has no subject or bearer value.");
                    return;
                }
                // The policy returns Forbidden for a valid token lacking this scope.
                // Such a token cannot call the identity lookup endpoint either.
                if (!context.Principal!.HasScope(StaffApiContract.Scope))
                    return;

                try
                {
                    IStaffRoleLookup lookup = context.HttpContext.RequestServices
                        .GetRequiredService<IStaffRoleLookup>();
                    StaffRoleLookupResult result = await lookup.GetRolesAsync(
                        authorization["Bearer ".Length..].Trim(), subject,
                        context.HttpContext.RequestAborted);
                    if (!result.TokenAccepted)
                    {
                        context.Fail("The staff token is no longer accepted.");
                        return;
                    }
                    StaffRoleClaims.ReplaceBusinessRoles(context.Principal!, result.Roles);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    context.HttpContext.Items[roleLookupUnavailableKey] = true;
                    context.Fail($"Current staff roles could not be checked: {exception.GetType().Name}");
                }
            },
            OnChallenge = context =>
            {
                if (context.HttpContext.Items.ContainsKey(roleLookupUnavailableKey))
                {
                    context.HandleResponse();
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                }
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("HeadOfficeCatalogue", policy => policy
        .RequireAuthenticatedUser()
        .RequireRole(BusinessRoles.HeadOfficeUser)
        .RequireAssertion(context => context.User.HasScope(StaffApiContract.Scope)));
    // WI-060 D9: price tiers are head office's commercial terms.
    options.AddPolicy(PriceTierEndpoints.Policy, policy => policy
        .RequireAuthenticatedUser()
        .RequireRole(BusinessRoles.HeadOfficeUser)
        .RequireAssertion(context => context.User.HasScope(StaffApiContract.Scope)));
    // WI-067: Operations' view of warehouse releases is head office's.
    options.AddPolicy(OrderReleaseEndpoints.Policy, policy => policy
        .RequireAuthenticatedUser()
        .RequireRole(BusinessRoles.HeadOfficeUser)
        .RequireAssertion(context => context.User.HasScope(StaffApiContract.Scope)));
    options.AddPolicy("HeadOfficeDirectory", policy => policy
        .RequireAuthenticatedUser()
        .RequireRole(BusinessRoles.HeadOfficeUser)
        .RequireAssertion(context => context.User.HasScope(StaffApiContract.Scope)));
    options.AddPolicy("StaffApi", policy => policy
        .RequireAuthenticatedUser()
        .RequireRole(BusinessRoles.All)
        .RequireAssertion(context => context.User.HasScope(StaffApiContract.Scope)));
    options.AddPolicy(TabletSyncEndpoints.Policy, policy => policy
        .RequireAuthenticatedUser()
        .RequireRole(BusinessRoles.FieldSalesperson)
        .RequireAssertion(context => context.User.HasScope(StaffApiContract.Scope)));
    options.AddPolicy("ManageCoverage", policy => policy
        .RequireAuthenticatedUser()
        .RequireRole(BusinessRoles.SalesManager, BusinessRoles.HeadOfficeUser)
        .RequireAssertion(context => context.User.HasScope(StaffApiContract.Scope)));
    options.FallbackPolicy = options.GetPolicy("StaffApi");
});

WebApplication app = builder.Build();
if (!app.Environment.IsEnvironment("Testing"))
{
    using var registrationScope = app.Services.CreateScope();
    registrationScope.ServiceProvider.GetRequiredService<ReferenceCatalogueRegistry>().ValidateRegistrations();
}
await DatabaseStartup.EnsureSchemaAsync<CatalogueDbContext>(app.Services, app.Environment, "CatalogueDb",
    context => context.Database.MigrateAsync(), context => context.Database.GetPendingMigrationsAsync());
await DatabaseStartup.EnsureSchemaAsync<DirectoryDbContext>(app.Services, app.Environment, "DirectoryDb",
    context => context.Database.MigrateAsync(), context => context.Database.GetPendingMigrationsAsync());
await DatabaseStartup.EnsureSchemaAsync<OrderingDbContext>(app.Services, app.Environment, "OrderingDb",
    context => context.Database.MigrateAsync(), context => context.Database.GetPendingMigrationsAsync());
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseAuthorization();
app.MapGet("/staff/session", (ClaimsPrincipal user) => Results.Ok(new StaffSessionResponse(
        user.GetStaffSubject()!, user.FindAll("role").Select(claim => claim.Value)
            .Where(BusinessRoles.Contains).ToArray())))
    .RequireAuthorization("StaffApi");
app.MapCategoryEndpoints();
app.MapProductEndpoints();
app.MapPriceTierEndpoints();
app.MapCustomerTierEndpoints();
app.MapReferenceListEndpoints();
app.MapGeographyEndpoints();
app.MapCustomerEndpoints();
app.MapCoverageEndpoints();
app.MapDirectoryTypeEndpoints();
app.MapContactEndpoints();
app.MapTabletSyncEndpoints();
app.MapOrderReleaseEndpoints();
app.MapOrderViewEndpoints();
app.MapDefaultEndpoints();
app.Run();

public partial class Program;
