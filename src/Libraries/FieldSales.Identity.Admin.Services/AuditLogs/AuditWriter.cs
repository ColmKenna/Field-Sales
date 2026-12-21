using System.Text.Json;
using FieldSales.Identity.Services.Users;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FieldSales.Identity.Services.AuditLogs;

public sealed partial class AuditWriter(
    IServiceScopeFactory scopeFactory,
    ILogger<AuditWriter> logger,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider) : IAuditWriter
{
    private readonly IHttpContextAccessor httpContextAccessor = httpContextAccessor;
    private readonly ILogger<AuditWriter> logger = logger;
    private readonly IServiceScopeFactory scopeFactory = scopeFactory;
    private readonly TimeProvider timeProvider = timeProvider;

    public async Task WriteAsync(AdminAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        HttpContext? context = httpContextAccessor.HttpContext;
        (string actorSubjectId, string actorName) = AuditActorResolver.Resolve(context?.User);
        string correlationId = context?.TraceIdentifier ?? string.Empty;
        string? ipAddress = context?.Connection.RemoteIpAddress?.ToString();
        DateTime timestamp = timeProvider.GetUtcNow().UtcDateTime;

        LogLevel logLevel = auditEvent.Outcome switch
        {
            AuditOutcome.Succeeded => LogLevel.Information,
            AuditOutcome.Denied => LogLevel.Warning,
            _ => LogLevel.Error
        };

        // Log to telemetry first (Fallback Policy): the structured log is the durable
        // record if the subsequent database write below fails.
        LogAuditEvent(
            logger,
            logLevel,
            auditEvent.Category, auditEvent.Action, auditEvent.Outcome, auditEvent.ReasonCode,
            actorName, actorSubjectId, auditEvent.TargetName, auditEvent.TargetId, auditEvent.Details);

        try
        {
            // A fresh scope (and hence a fresh store instance) so this write never shares a
            // connection/transaction with whatever the caller's own scope was mid-way through -
            // including a transaction that caller just rolled back.
            using IServiceScope scope = scopeFactory.CreateScope();
            IAdminAuditStore store = scope.ServiceProvider.GetRequiredService<IAdminAuditStore>();

            var record = new AuditLogRecord(
                timestamp,
                correlationId,
                UserId.Create(actorSubjectId),
                actorName,
                ipAddress,
                auditEvent.Category,
                auditEvent.Action,
                auditEvent.Outcome,
                auditEvent.ReasonCode,
                auditEvent.Outcome == AuditOutcome.Succeeded,
                auditEvent.TargetId,
                auditEvent.TargetName,
                SerializeAuditValue(auditEvent.OldValues),
                SerializeAuditValue(auditEvent.NewValues),
                auditEvent.Details);

            await store.WriteAsync(record, cancellationToken);
        }
        catch (Exception ex)
        {
            // Telemetry Fallback policy: the structured log above already captured this
            // event, so a persistence failure here must not fail the caller's mutation.
            LogAuditPersistFailed(
                logger,
                auditEvent.Category,
                auditEvent.Action,
                auditEvent.TargetName,
                ex.GetType().Name);
        }
    }

    private static string? SerializeAuditValue(object? value)
    {
        if (value is null)
            return null;

        return value is IAuditValue
            ? JsonSerializer.Serialize(value, value.GetType(), AuditJsonOptions.Default)
            : "{\"redacted\":true}";
    }

    [LoggerMessage(Message = "AUDIT [{Category}/{Action}] Outcome: {Outcome} ({ReasonCode}) | Actor: {ActorName} ({ActorSubjectId}) | Target: {TargetName} ({TargetId}) | Details: {Details}")]
    private static partial void LogAuditEvent(
        ILogger logger,
        LogLevel logLevel,
        AuditCategory category,
        AuditAction action,
        AuditOutcome outcome,
        AuditReasonCode reasonCode,
        string actorName,
        string actorSubjectId,
        string? targetName,
        string? targetId,
        string? details);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to persist audit log entry for action {Category}/{Action} on {TargetName} ({ExceptionType}). The telemetry log was successfully recorded.")]
    private static partial void LogAuditPersistFailed(
        ILogger logger,
        AuditCategory category,
        AuditAction action,
        string? targetName,
        string exceptionType);
}