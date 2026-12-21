using System.Data;
using Duende.IdentityServer.EntityFramework.DbContexts;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Persistence;

namespace FieldSales.Identity.Services.Scopes;

internal readonly record struct ScopeDeleteDenial(AuditReasonCode Reason, string Details);

internal enum ScopeDeleteOutcome
{
    Deleted,
    NotFound,
    Blocked
}

internal static class ScopeSerializableDeleteHelper
{
    public static Task<TResult> DeleteAsync<TEntity, TResult>(
        ConfigurationDbContext configurationDbContext,
        IScopeUsageService scopeUsageService,
        IAuditWriter auditWriter,
        AuditCategory category,
        string entityLabel,
        string name,
        Func<CancellationToken, Task<TEntity?>> loadEntityAsync,
        Func<TEntity, string?> getDisplayName,
        Action<TEntity> removeEntity,
        Func<ScopeDeleteOutcome, TResult> mapOutcome,
        CancellationToken cancellationToken,
        Func<TEntity, ScopeDeleteDenial?>? checkBlocked = null)
        where TEntity : class
    {
        string targetName = name;

        return AuditOperation.RunAsync(auditWriter, category, AuditAction.Delete, name, targetName, async audit =>
        {
            var (outcome, deniedReason, deniedDetails) = await IdentityTransactions.RunAsync(
                configurationDbContext,
                IsolationLevel.Serializable,
                async transaction =>
                {
                    TEntity? entity = await loadEntityAsync(cancellationToken);
                    if (entity is null)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return (Outcome: ScopeDeleteOutcome.NotFound,
                            Reason: AuditReasonCode.NotFound,
                            Details: (string?)$"{entityLabel} '{name}' was not found.");
                    }

                    targetName = getDisplayName(entity) ?? name;
                    audit.TargetName = targetName;

                    if (checkBlocked?.Invoke(entity) is { } denial)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return (Outcome: ScopeDeleteOutcome.Blocked,
                            Reason: denial.Reason,
                            Details: (string?)denial.Details);
                    }

                    ScopeUsageCounts referenceCounts = await scopeUsageService.GetClientReferenceCountsAsync(
                        ScopeSet.FromStrings([name]), cancellationToken);
                    if (referenceCounts[ScopeName.Create(name)] > 0)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return (Outcome: ScopeDeleteOutcome.Blocked,
                            Reason: AuditReasonCode.ReferencedResource,
                            Details: (string?)$"{entityLabel} '{name}' is referenced by one or more clients.");
                    }

                    removeEntity(entity);
                    await configurationDbContext.SaveChangesAsync(cancellationToken);

                    await transaction.CommitAsync(cancellationToken);
                    return (Outcome: ScopeDeleteOutcome.Deleted,
                        Reason: AuditReasonCode.Succeeded,
                        Details: (string?)null);
                },
                cancellationToken);

            if (outcome != ScopeDeleteOutcome.Deleted)
            {
                await auditWriter.WriteAsync(new AdminAuditEvent(
                    category, AuditAction.Delete, AuditOutcome.Denied, deniedReason,
                    name, targetName, Details: deniedDetails), cancellationToken);
                return mapOutcome(outcome);
            }

            await auditWriter.WriteAsync(new AdminAuditEvent(
                category, AuditAction.Delete, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                name, targetName,
                Details: $"Deleted {entityLabel} '{name}'"), cancellationToken);
            return mapOutcome(ScopeDeleteOutcome.Deleted);
        }, cancellationToken);
    }
}
