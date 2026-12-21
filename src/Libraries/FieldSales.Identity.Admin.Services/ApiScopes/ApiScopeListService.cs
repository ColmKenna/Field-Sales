using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Scopes;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.ApiScopes;

public sealed class ApiScopeListService(
    ConfigurationDbContext configurationDbContext,
    IScopeUsageService scopeUsageService,
    IAuditWriter auditWriter) : IApiScopeListService
{
    private readonly IAuditWriter auditWriter = auditWriter;
    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;
    private readonly IScopeUsageService scopeUsageService = scopeUsageService;

    public async Task<ListResult<ApiScopeListItem>> GetApiScopesAsync(
        ListQuery query,
        CancellationToken cancellationToken = default)
    {
        Pagination pagination = query.Pagination.Normalize();

        IQueryable<ApiScope> dbQuery =
            ScopeListQueryHelper.ApplyNameFilter(configurationDbContext.ApiScopes.AsNoTracking(), query.Filter);

        int totalCount = await dbQuery.CountAsync(cancellationToken);

        List<ApiScopeListItem> items = await dbQuery
            .OrderBy(s => s.Name)
            .ThenBy(s => s.DisplayName)
            .Skip(pagination.Skip)
            .Take(pagination.PageSize)
            .Select(s => new ApiScopeListItem
            {
                Name = s.Name,
                DisplayName = s.DisplayName,
                Enabled = s.Enabled,
                ClientReferenceCount = 0
            })
            .ToListAsync(cancellationToken);

        await ScopeListQueryHelper.HydrateClientReferenceCountsAsync(
            items,
            scopeUsageService,
            item => item.Name,
            (item, count) => item.ClientReferenceCount = count,
            cancellationToken);

        return ListResult<ApiScopeListItem>.Page(items, totalCount, pagination);
    }

    public Task<ApiScopeDeleteResult> DeleteApiScopeAsync(string name,
        CancellationToken cancellationToken = default) =>
        ScopeSerializableDeleteHelper.DeleteAsync(
            configurationDbContext,
            scopeUsageService,
            auditWriter,
            AuditCategory.ApiScope,
            entityLabel: "API Scope",
            name,
            ct => configurationDbContext.ApiScopes.FirstOrDefaultAsync(s => s.Name == name, ct),
            scope => scope.DisplayName,
            scope => configurationDbContext.ApiScopes.Remove(scope),
            outcome => outcome switch
            {
                ScopeDeleteOutcome.Deleted => ApiScopeDeleteResult.Deleted,
                ScopeDeleteOutcome.NotFound => ApiScopeDeleteResult.NotFound,
                _ => ApiScopeDeleteResult.Blocked
            },
            cancellationToken);
}