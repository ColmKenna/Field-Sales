using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Validation;

namespace FieldSales.Identity.Services.Users;

public sealed partial class UserDetailsService
{
    public Task<ClaimChangeResult> AddClaimAsync(UserId userId, UserClaim claim,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.AddClaim,
            userId.Value,
            audit => AddClaimCoreAsync(userId, claim.Type ?? string.Empty, claim.Value ?? string.Empty, audit, cancellationToken),
            cancellationToken);

    private async Task<ClaimChangeResult> AddClaimCoreAsync(UserId userId, string claimType, string claimValue,
        AuditOperation audit, CancellationToken cancellationToken)
    {
        string type = ReservedClaimTypePolicy.Normalize(claimType);
        if (await ValidateNewClaimAsync(userId, type, claimValue, cancellationToken) is { } failure)
            return failure;

        ClaimMutationOutcome outcome = await store.AddClaimAsync(userId,
            new UserClaim(type, claimValue ?? string.Empty), cancellationToken);
        audit.TargetName = outcome.TargetName;
        switch (outcome.Status)
        {
            case ClaimMutationStatus.AlreadyExists:
                {
                    const string message = "This exact claim is already assigned to the user.";
                    await this.audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId,
                        outcome.TargetName,
                        message, cancellationToken);
                    return ClaimChangeResult.Failed(message);
                }

            case ClaimMutationStatus.UserNotFound:
                await this.audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.NotFound, userId, outcome.TargetName,
                    "User not found.", cancellationToken);
                return ClaimChangeResult.Failed("User not found.", AdminMutationStatus.NotFound);

            case ClaimMutationStatus.ValidationFailed:
                await this.audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName,
                    outcome.ErrorMessage!, cancellationToken);
                return ClaimChangeResult.Failed(outcome.ErrorMessage!);
        }

        await this.audit.SucceededAsync(AuditAction.AddClaim, userId, outcome.TargetName,
            $"Added claim type '{type}'", cancellationToken);

        return ClaimChangeResult.Succeeded();
    }

    private async Task<ClaimChangeResult?> ValidateNewClaimAsync(UserId userId, string type, string claimValue,
        CancellationToken cancellationToken)
    {
        if (type.Length == 0)
            return await audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId, userId,
                "Claim type is required.", ClaimChangeResult.Failed("Claim type is required."), cancellationToken);

        if (type.Length > ValidationConstants.MaxClaimTypeLength)
        {
            string message = $"Claim type cannot exceed {ValidationConstants.MaxClaimTypeLength} characters.";
            return await audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId, userId,
                message, ClaimChangeResult.Failed(message), cancellationToken);
        }

        if (string.IsNullOrWhiteSpace(claimValue))
        {
            const string message = "Claim value is required.";
            return await audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId, userId,
                message, ClaimChangeResult.Failed(message), cancellationToken);
        }

        if (claimValue.Length > ValidationConstants.MaxClaimValueLength)
        {
            string message = $"Claim value cannot exceed {ValidationConstants.MaxClaimValueLength} characters.";
            return await audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, userId, userId,
                message, ClaimChangeResult.Failed(message), cancellationToken);
        }

        // Reserved-Claim Guard. A stored claim of a framework-owned type is copied onto the
        // signed-in principal verbatim, so allowing free-text types here would let an
        // administrator mint a role grant that no role-based check can see. See
        // ReservedClaimTypePolicy for the full reasoning.
        if (reservedClaimTypes.IsReserved(type))
        {
            string message =
                $"'{type}' is a reserved claim type and cannot be assigned here. Roles are granted on the Roles tab; " +
                "identity and security claims are issued by the framework.";
            return await audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.ReservedClaimType, userId, userId,
                message, ClaimChangeResult.Failed(message), cancellationToken);
        }

        return null;
    }

    public Task<ClaimChangeResult> RemoveClaimAsync(UserId userId, UserClaim claim,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.RemoveClaim,
            userId.Value,
            audit => RemoveClaimCoreAsync(userId, claim.Type ?? string.Empty, claim.Value ?? string.Empty,
                audit, cancellationToken),
            cancellationToken);

    private async Task<ClaimChangeResult> RemoveClaimCoreAsync(UserId userId, string claimType, string claimValue,
        AuditOperation audit, CancellationToken cancellationToken)
    {
        string type = ReservedClaimTypePolicy.Normalize(claimType);
        if (type.Length == 0)
            return await this.audit.DeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.ValidationFailed, userId,
                userId, "Claim type is required.", ClaimChangeResult.Failed("Claim type is required."),
                cancellationToken);

        // Deliberately not gated by the Reserved-Claim Guard: removing a claim only ever
        // de-escalates, and reserved claims written before this policy existed need a way out.
        ClaimMutationOutcome outcome = await store.RemoveClaimAsync(userId,
            new UserClaim(type, claimValue ?? string.Empty), cancellationToken);
        audit.TargetName = outcome.TargetName;
        switch (outcome.Status)
        {
            case ClaimMutationStatus.UserNotFound:
                await this.audit.DeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, userId, outcome.TargetName,
                    "User not found.", cancellationToken);
                return ClaimChangeResult.Failed("User not found.", AdminMutationStatus.NotFound);

            case ClaimMutationStatus.ValidationFailed:
                await this.audit.DeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.ValidationFailed, userId,
                    outcome.TargetName,
                    outcome.ErrorMessage!, cancellationToken);
                return ClaimChangeResult.Failed(outcome.ErrorMessage!);
        }

        await this.audit.SucceededAsync(AuditAction.RemoveClaim, userId, outcome.TargetName,
            $"Removed claim type '{type}'", cancellationToken);

        return ClaimChangeResult.Succeeded();
    }
}
