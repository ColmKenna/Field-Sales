using System.Linq.Expressions;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.Scopes;

internal static class ScopeClaimMutationHelper
{
    public static Task<TEntity?> LoadWithClaimsAsync<TEntity, TClaim>(
        DbSet<TEntity> dbSet,
        Expression<Func<TEntity, ICollection<TClaim>>> includeClaims,
        Expression<Func<TEntity, bool>> predicate,
        bool asNoTracking,
        CancellationToken cancellationToken)
        where TEntity : class
    {
        IQueryable<TEntity> query = dbSet
            .Include(includeClaims)
            .AsQueryable();

        if (asNoTracking)
            query = query.AsNoTracking();

        return query.FirstOrDefaultAsync(predicate, cancellationToken);
    }

    public static async Task<TResult> AddClaimAsync<TEntity, TClaim, TResult>(
        ConfigurationDbContext configurationDbContext,
        CategoryAudit categoryAudit,
        AuditOperation auditOperation,
        string name,
        ClaimType claimType,
        Func<CancellationToken, Task<TEntity?>> loadEntityAsync,
        Func<TEntity, ICollection<TClaim>> getClaims,
        Func<string, TClaim> createClaim,
        string notFoundDetails,
        string successDetails,
        TResult notFoundResult,
        TResult succeededResult,
        CancellationToken cancellationToken,
        Func<TEntity, Task<(bool Handled, TResult Result)>>? guardAsync = null)
        where TEntity : class
        where TClaim : UserClaim
    {
        TEntity? entity = await loadEntityAsync(cancellationToken);
        if (entity is null)
        {
            await categoryAudit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.NotFound, name, name,
                notFoundDetails, cancellationToken);
            return notFoundResult;
        }

        if (guardAsync is not null)
        {
            (bool handled, TResult guardResult) = await guardAsync(entity);
            if (handled)
                return guardResult;
        }

        ICollection<TClaim> claims = getClaims(entity);
        if (claims.All(c => c.Type != claimType.Value))
        {
            auditOperation.TargetName = name;
            claims.Add(createClaim(claimType.Value));
            await configurationDbContext.SaveChangesAsync(cancellationToken);

            await categoryAudit.SucceededAsync(AuditAction.AddClaim, name, name, successDetails, cancellationToken);
        }

        return succeededResult;
    }

    public static async Task<TResult> RemoveClaimAsync<TEntity, TClaim, TResult>(
        ConfigurationDbContext configurationDbContext,
        CategoryAudit categoryAudit,
        AuditOperation auditOperation,
        string name,
        ClaimType claimType,
        Func<CancellationToken, Task<TEntity?>> loadEntityAsync,
        Func<TEntity, ICollection<TClaim>> getClaims,
        string entityNotFoundDetails,
        string claimNotFoundDetails,
        string successDetails,
        TResult notFoundResult,
        TResult succeededResult,
        CancellationToken cancellationToken,
        Func<TEntity, Task<(bool Handled, TResult Result)>>? guardAsync = null)
        where TEntity : class
        where TClaim : UserClaim
    {
        TEntity? entity = await loadEntityAsync(cancellationToken);
        if (entity is null)
        {
            await categoryAudit.DeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, name, name,
                entityNotFoundDetails, cancellationToken);
            return notFoundResult;
        }

        if (guardAsync is not null)
        {
            (bool handled, TResult guardResult) = await guardAsync(entity);
            if (handled)
                return guardResult;
        }

        ICollection<TClaim> claims = getClaims(entity);
        TClaim? claim = claims.FirstOrDefault(c => c.Type == claimType.Value);
        if (claim is null)
        {
            await categoryAudit.DeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, name, name,
                claimNotFoundDetails, cancellationToken);
            return notFoundResult;
        }

        auditOperation.TargetName = name;
        claims.Remove(claim);
        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await categoryAudit.SucceededAsync(AuditAction.RemoveClaim, name, name, successDetails, cancellationToken);

        return succeededResult;
    }
}
