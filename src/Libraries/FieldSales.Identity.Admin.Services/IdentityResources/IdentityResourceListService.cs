using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Scopes;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.IdentityResources;

public sealed class IdentityResourceListService(
    ConfigurationDbContext configurationDbContext,
    IScopeUsageService scopeUsageService,
    IAuditWriter auditWriter) : IIdentityResourceListService
{
    private readonly IAuditWriter auditWriter = auditWriter;
    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;
    private readonly IScopeUsageService scopeUsageService = scopeUsageService;

    public async Task<ListResult<IdentityResourceListItem>> GetIdentityResourcesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default)
    {
        Pagination pagination = query.Pagination.Normalize();

        IQueryable<IdentityResource> dbQuery =
            ScopeListQueryHelper.ApplyNameFilter(configurationDbContext.IdentityResources.AsNoTracking(), query.Filter);

        int totalCount = await dbQuery.CountAsync(cancellationToken);

        List<IdentityResourceListItem> items = await dbQuery
            .OrderBy(r => r.Name)
            .ThenBy(r => r.DisplayName)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(r => new IdentityResourceListItem
            {
                Name = r.Name,
                DisplayName = r.DisplayName,
                Description = r.Description,
                Enabled = r.Enabled,
                Required = r.Required,
                Emphasize = r.Emphasize,
                ShowInDiscoveryDocument = r.ShowInDiscoveryDocument,
                UserClaimsCount = r.UserClaims.Count,
                NonEditable = r.NonEditable,
                ClientReferenceCount = 0
            })
            .ToListAsync(cancellationToken);

        await ScopeListQueryHelper.HydrateClientReferenceCountsAsync(
            items,
            scopeUsageService,
            item => item.Name,
            (item, count) => item.ClientReferenceCount = count,
            cancellationToken);

        return ListResult<IdentityResourceListItem>.Page(items, totalCount, pagination);
    }

    public async Task<IdentityResourceDeleteResult> DeleteIdentityResourceAsync(string name,
        CancellationToken cancellationToken = default)
    {
        if (BuiltInIdentityResourcePolicy.IsProtectedName(name))
            return await DenyProtectedNameBlockedAsync(name, cancellationToken);

        return await ScopeSerializableDeleteHelper.DeleteAsync(
            configurationDbContext,
            scopeUsageService,
            auditWriter,
            AuditCategory.IdentityResource,
            entityLabel: "Identity Resource",
            name,
            ct => configurationDbContext.IdentityResources
                .Include(r => r.UserClaims)
                .FirstOrDefaultAsync(r => r.Name == name, ct),
            resource => resource.DisplayName,
            resource => configurationDbContext.IdentityResources.Remove(resource),
            outcome => outcome switch
            {
                ScopeDeleteOutcome.Deleted => IdentityResourceDeleteResult.Deleted,
                ScopeDeleteOutcome.NotFound => IdentityResourceDeleteResult.NotFound,
                _ => IdentityResourceDeleteResult.Blocked
            },
            cancellationToken,
            checkBlocked: resource => resource.NonEditable
                ? new ScopeDeleteDenial(AuditReasonCode.ProtectedResource, $"Identity Resource '{name}' is not editable.")
                : null);
    }

    private async Task<IdentityResourceDeleteResult> DenyProtectedNameBlockedAsync(string name, CancellationToken cancellationToken)
    {
        await auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.IdentityResource, AuditAction.Delete, AuditOutcome.Denied,
            AuditReasonCode.ProtectedResource,
            name, name, Details: $"'{name}' is a protected identity resource name."), cancellationToken);
        return IdentityResourceDeleteResult.Blocked;
    }
}