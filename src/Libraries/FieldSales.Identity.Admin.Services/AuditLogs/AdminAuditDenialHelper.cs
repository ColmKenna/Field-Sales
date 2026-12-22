namespace FieldSales.Identity.Services.AuditLogs;

internal static class AdminAuditDenialHelper
{
    public static async Task<TResult> DeniedAsync<TResult>(
        this CategoryAudit audit,
        AuditAction action,
        AuditReasonCode reasonCode,
        string? targetId,
        string? targetName,
        string details,
        TResult result,
        CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(action, reasonCode, targetId, targetName, details, cancellationToken);
        return result;
    }
}
