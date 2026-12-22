using System.Security.Cryptography;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Users;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;

namespace FieldSales.Identity.Services.SecretReveals;

public sealed partial class SecretRevealService : ISecretRevealService
{
    internal const string ProtectorPurpose = "FieldSales.Identity.Admin.SecretReveal.v1";
    private const int CleanupBatchSize = 100;
    private const int HandleGenerationAttempts = 3;
    internal static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    private readonly IAuditWriter auditWriter;
    private readonly IHttpContextAccessor httpContextAccessor;
    private readonly ILogger<SecretRevealService> logger;
    private readonly IDataProtector protector;

    private readonly ISecretRevealStore store;
    private readonly TimeProvider timeProvider;

    public SecretRevealService(
        ISecretRevealStore store,
        IDataProtectionProvider dataProtectionProvider,
        IHttpContextAccessor httpContextAccessor,
        TimeProvider timeProvider,
        IAuditWriter auditWriter,
        ILogger<SecretRevealService> logger)
    {
        this.store = store;
        protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
        this.httpContextAccessor = httpContextAccessor;
        this.timeProvider = timeProvider;
        this.auditWriter = auditWriter;
        this.logger = logger;
    }

    public async Task<SecretRevealTicket> IssueAsync(
        SecretRevealTarget target,
        string plaintext,
        CancellationToken cancellationToken = default)
    {
        SecretSecurityContext securityContext =
            await ResolveIssueSecurityContextAsync(target, plaintext, cancellationToken);
        DateTimeOffset now = timeProvider.GetUtcNow();
        DateTimeOffset expiresUtc = now.Add(Lifetime);
        string protectedPayload = BindingProtector(
            securityContext.ActorSubjectId.Value,
            securityContext.Purpose,
            securityContext.TargetId).Protect(plaintext);

        for (int attempt = 1; attempt <= HandleGenerationAttempts; attempt++)
        {
            SecretRevealTicket? ticket = await TryIssueHandleAsync(
                securityContext, protectedPayload, now, expiresUtc, cancellationToken);
            if (ticket is not null)
                return ticket;

            // Digest collision: loop around with a freshly generated handle.
        }

        var collisionFailure = new InvalidOperationException("Unable to allocate a secret reveal handle.");
        await AuditAsync(AuditAction.Issue, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
            securityContext.TargetId, "Secret reveal handle allocation failed.", cancellationToken);
        throw collisionFailure;
    }

    private async Task<SecretSecurityContext> ResolveIssueSecurityContextAsync(
        SecretRevealTarget target,
        string plaintext,
        CancellationToken cancellationToken)
    {
        SecretRevealPurpose purpose = target.Purpose;
        string targetId = target.TargetId;
        string normalizedTarget = NormalizeTarget(targetId);
        ValidatePurpose(purpose);
        if (normalizedTarget.Length == 0)
            await ThrowMissingTargetIdAsync(targetId, cancellationToken);

        if (string.IsNullOrEmpty(plaintext))
        {
            await AuditMissingPlaintextAsync(normalizedTarget, cancellationToken);
            throw new ArgumentException("A non-empty plaintext value is required.", nameof(plaintext));
        }

        UserId actorSubjectId = ResolveActorSubjectId();
        if (actorSubjectId.IsEmpty)
            await ThrowUnauthenticatedSubjectAsync(normalizedTarget, cancellationToken);

        return SecretSecurityContext.Create(actorSubjectId, purpose, normalizedTarget);
    }

    private async Task<SecretRevealTicket?> TryIssueHandleAsync(
        SecretSecurityContext securityContext,
        string protectedPayload,
        DateTimeOffset now,
        DateTimeOffset expiresUtc,
        CancellationToken cancellationToken)
    {
        byte[] rawHandle = RandomNumberGenerator.GetBytes(32);
        string handle = WebEncoders.Base64UrlEncode(rawHandle);
        byte[] digest = SHA256.HashData(rawHandle);

        SecretRevealInsertStatus insertStatus;
        try
        {
            insertStatus = await store.TryInsertAsync(
                digest, securityContext, protectedPayload, now, expiresUtc, cancellationToken);
        }
        catch (Exception ex)
        {
            await AuditAsync(AuditAction.Issue, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
                securityContext.TargetId, $"Secret reveal issuance failed ({ex.GetType().Name}).", cancellationToken);
            throw;
        }

        if (insertStatus != SecretRevealInsertStatus.Inserted)
            return null;

        await AuditAsync(AuditAction.Issue, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
            securityContext.TargetId, $"Issued {securityContext.Purpose} secret reveal.", cancellationToken);
        await TryCleanupExpiredAsync(now, cancellationToken);
        return new SecretRevealTicket(SecretRevealHandle.Create(handle), expiresUtc);
    }

    private async Task ThrowMissingTargetIdAsync(string targetId, CancellationToken cancellationToken)
    {
        await AuditAsync(AuditAction.Issue, AuditOutcome.Denied, AuditReasonCode.ValidationFailed,
            targetId, "Secret reveal target is invalid.", cancellationToken);
        throw new ArgumentException("A non-empty target ID is required.", nameof(targetId));
    }

    private Task AuditMissingPlaintextAsync(string normalizedTarget, CancellationToken cancellationToken) =>
        AuditAsync(AuditAction.Issue, AuditOutcome.Denied, AuditReasonCode.ValidationFailed,
            normalizedTarget, "Secret reveal payload is invalid.", cancellationToken);

    private async Task ThrowUnauthenticatedSubjectAsync(string normalizedTarget, CancellationToken cancellationToken)
    {
        await AuditAsync(AuditAction.Issue, AuditOutcome.Denied, AuditReasonCode.WrongContext,
            normalizedTarget, "Secret reveal issuance requires an authenticated subject.", cancellationToken);
        throw new InvalidOperationException("An authenticated subject is required to issue a secret reveal.");
    }

    public async Task<SecretRevealConsumeResult> ConsumeAsync(
        SecretRevealTarget target,
        SecretRevealHandle handle,
        CancellationToken cancellationToken = default)
    {
        SecretRevealPurpose purpose = target.Purpose;
        string targetId = target.TargetId;
        string normalizedTarget = NormalizeTarget(targetId);
        UserId actorSubjectId = ResolveActorSubjectId();
        if (!Enum.IsDefined(purpose)
            || normalizedTarget.Length == 0
            || actorSubjectId.IsEmpty
            || !TryDigestHandle(handle.Value, out byte[] digest))
            return await DenyConsumeUnavailableAsync(normalizedTarget, cancellationToken);

        var securityContext = SecretSecurityContext.Create(actorSubjectId, purpose, normalizedTarget);
        SecretRevealLookup lookup;
        try
        {
            lookup = await store.ConsumeAsync(
                digest, securityContext, timeProvider.GetUtcNow(), cancellationToken);
        }
        catch (Exception ex)
        {
            await AuditAsync(AuditAction.Consume, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
                normalizedTarget, $"Secret reveal consumption failed ({ex.GetType().Name}).", cancellationToken);
            throw;
        }

        if (lookup.Status != SecretRevealLookupStatus.Revealed)
            return await DenyLookupUnavailableAsync(lookup, normalizedTarget, cancellationToken);

        try
        {
            string plaintext = BindingProtector(actorSubjectId.Value, purpose, normalizedTarget)
                .Unprotect(lookup.ProtectedPayload!);
            await AuditAsync(AuditAction.Consume, AuditOutcome.Succeeded, AuditReasonCode.Succeeded,
                normalizedTarget, $"Consumed {purpose} secret reveal.", cancellationToken);
            return SecretRevealConsumeResult.Revealed(plaintext);
        }
        catch (CryptographicException)
        {
            LogSecretRevealUnprotectFailed(logger, normalizedTarget);
            await AuditAsync(AuditAction.Consume, AuditOutcome.Failed, AuditReasonCode.PersistenceFailure,
                normalizedTarget, "Consumed secret reveal payload could not be unprotected.", cancellationToken);
            return SecretRevealConsumeResult.Unavailable();
        }
    }

    private async Task<SecretRevealConsumeResult> DenyConsumeUnavailableAsync(string normalizedTarget, CancellationToken cancellationToken)
    {
        await AuditAsync(AuditAction.Consume, AuditOutcome.Denied, AuditReasonCode.WrongContext,
            normalizedTarget, "Secret reveal is unavailable.", cancellationToken);
        return SecretRevealConsumeResult.Unavailable();
    }

    private async Task<SecretRevealConsumeResult> DenyLookupUnavailableAsync(
        SecretRevealLookup lookup, string normalizedTarget, CancellationToken cancellationToken)
    {
        AuditReasonCode unavailableReason = lookup.Status switch
        {
            SecretRevealLookupStatus.WrongContext => AuditReasonCode.WrongContext,
            SecretRevealLookupStatus.Expired => AuditReasonCode.Expired,
            _ => AuditReasonCode.NotFound
        };
        await AuditAsync(AuditAction.Consume, AuditOutcome.Denied, unavailableReason,
            normalizedTarget, "Secret reveal is unavailable.", cancellationToken);
        return SecretRevealConsumeResult.Unavailable();
    }

    private async Task TryCleanupExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        try
        {
            await store.CleanupExpiredAsync(now, CleanupBatchSize, cancellationToken);
        }
        catch (Exception ex)
        {
            LogExpiredSecretRevealCleanupFailed(logger, ex);
        }
    }

    private IDataProtector BindingProtector(
        string actorSubjectId,
        SecretRevealPurpose purpose,
        string targetId) =>
        protector.CreateProtector(actorSubjectId, purpose.ToString(), targetId);

    private UserId ResolveActorSubjectId() =>
        UserId.Create(AuditActorResolver.Resolve(httpContextAccessor.HttpContext?.User).SubjectId.Trim());

    private static string NormalizeTarget(string? targetId) => targetId?.Trim() ?? string.Empty;

    private static void ValidatePurpose(SecretRevealPurpose purpose)
    {
        if (!Enum.IsDefined(purpose))
            throw new ArgumentOutOfRangeException(nameof(purpose));
    }

    private static bool TryDigestHandle(string? handle, out byte[] digest)
    {
        digest = Array.Empty<byte>();
        if (string.IsNullOrWhiteSpace(handle))
            return false;

        try
        {
            byte[] rawHandle = WebEncoders.Base64UrlDecode(handle);
            if (rawHandle.Length != 32)
                return false;

            digest = SHA256.HashData(rawHandle);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private Task AuditAsync(
        AuditAction action,
        AuditOutcome outcome,
        AuditReasonCode reasonCode,
        string targetId,
        string details,
        CancellationToken cancellationToken) =>
        auditWriter.WriteAsync(new AdminAuditEvent(
            AuditCategory.SecretReveal,
            action,
            outcome,
            reasonCode,
            string.IsNullOrWhiteSpace(targetId) ? null : targetId,
            string.IsNullOrWhiteSpace(targetId) ? null : targetId,
            Details: details), cancellationToken);

    [LoggerMessage(Level = LogLevel.Warning, Message = "A consumed secret reveal payload could not be unprotected for target {TargetId}.")]
    private static partial void LogSecretRevealUnprotectFailed(ILogger logger, string targetId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Expired secret reveal cleanup failed; issuance remains committed.")]
    private static partial void LogExpiredSecretRevealCleanupFailed(ILogger logger, Exception ex);
}