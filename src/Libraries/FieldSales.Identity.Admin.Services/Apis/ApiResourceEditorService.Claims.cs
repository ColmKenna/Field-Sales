using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;

namespace FieldSales.Identity.Services.Apis;

public sealed partial class ApiResourceEditorService
{
    public Task<AdminMutationResult> AddClaimAsync(AddApiResourceClaimCommand command,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.AddClaim,
            command?.ResourceName.Value ?? string.Empty,
            command?.ResourceName.Value ?? string.Empty,
            audit => AddClaimCoreAsync(command!, audit, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> AddClaimCoreAsync(AddApiResourceClaimCommand command,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        string name = command.ResourceName.Value?.Trim() ?? string.Empty;
        string claimType = command.ClaimType.Value?.Trim() ?? string.Empty;

        var errors = new ValidationErrorDictionary();
        AddIdentifierError(errors, "Name", "API Resource", name);
        if (string.IsNullOrWhiteSpace(claimType))
            errors.AddError("Claim.ClaimType", "Claim type is required.");
        else if (claimType.Length > ValidationConstants.MaxClaimTypeLength)
            errors.AddError("Claim.ClaimType",
                $"Claim type cannot exceed {ValidationConstants.MaxClaimTypeLength} characters.");
        if (errors.HasErrors)
            return await this.audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, name, name,
                "API Resource claim validation failed.", AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        ApiResource? entity = await LoadResourceAsync(name, false, cancellationToken);
        if (entity is null)
            return await this.audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' was not found.", AdminMutationResult.NotFoundResult(), cancellationToken);

        if (entity.UserClaims.All(c => c.Type != claimType))
        {
            audit.TargetName = name;
            entity.UserClaims.Add(new ApiResourceClaim { Type = claimType });
            await configurationDbContext.SaveChangesAsync(cancellationToken);

            await this.audit.SucceededAsync(AuditAction.AddClaim, name, name,
                $"Added claim '{claimType}' to API Resource", cancellationToken);
        }

        return AdminMutationResult.Success();
    }

    public Task<AdminMutationResult> RemoveClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.RemoveClaim,
            name.Value,
            name.Value,
            audit => RemoveClaimCoreAsync(name.Value, claimType.Value, audit, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> RemoveClaimCoreAsync(string name, string claimType,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        name = name?.Trim() ?? string.Empty;
        claimType = claimType?.Trim() ?? string.Empty;

        ApiResource? entity = await LoadResourceAsync(name, false, cancellationToken);
        ApiResourceClaim? claim = entity?.UserClaims.FirstOrDefault(c => c.Type == claimType);
        if (entity is null || claim is null)
            return await this.audit.DeniedAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' or claim '{claimType}' was not found.", AdminMutationResult.NotFoundResult(),
                cancellationToken);

        audit.TargetName = name;

        entity.UserClaims.Remove(claim);
        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await this.audit.SucceededAsync(AuditAction.RemoveClaim, name, name,
            $"Removed claim '{claimType}' from API Resource", cancellationToken);

        return AdminMutationResult.Success();
    }
}
