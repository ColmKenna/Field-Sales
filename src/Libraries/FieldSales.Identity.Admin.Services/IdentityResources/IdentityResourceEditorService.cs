using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.IdentityResources;

public sealed class IdentityResourceEditorService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter) : IIdentityResourceEditorService
{
    private const string OpenIdClaimType = "openid";
    private readonly CategoryAudit audit = AuditOperation.For(auditWriter, AuditCategory.IdentityResource);
    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;

    public Task<AdminMutationResult> CreateAsync(CreateIdentityResourceCommand command,
        CancellationToken cancellationToken = default) =>
        CreateAsync(command.Name.Value, command.DisplayName, command.Description, command.Enabled, command.Required,
            command.Emphasize, command.ShowInDiscoveryDocument, command.UserClaims, cancellationToken);

    public Task<IdentityResourceEditResult> UpdateBasicsAsync(UpdateIdentityResourceBasicsCommand command,
        CancellationToken cancellationToken = default) =>
        UpdateBasicsAsync(command.Name.Value, command.DisplayName, command.Description, command.Enabled,
            command.Required,
            command.Emphasize, command.ShowInDiscoveryDocument, cancellationToken);

    public async Task<IdentityResourceEditorModel?> GetForEditAsync(ScopeName name,
        CancellationToken cancellationToken = default)
    {
        IdentityResource? entity = await LoadIdentityResourceAsync(name.Value, true, cancellationToken);
        return entity is null ? null : MapToEditorModel(entity);
    }

    public Task<AdminMutationResult> CreateAsync(
        string name,
        string? displayName,
        string? description,
        bool enabled,
        bool required,
        bool emphasize,
        bool showInDiscoveryDocument,
        List<string> userClaims,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.Create,
            name ?? string.Empty,
            displayName ?? name ?? string.Empty,
            audit => CreateCoreAsync(name ?? string.Empty, displayName, description, enabled, required, emphasize,
                showInDiscoveryDocument, userClaims ?? [], audit, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> CreateCoreAsync(
        string name,
        string? displayName,
        string? description,
        bool enabled,
        bool required,
        bool emphasize,
        bool showInDiscoveryDocument,
        List<string> userClaims,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        if (await ValidateNewResourceNameAsync(name, displayName, cancellationToken) is { } failure)
            return failure;

        audit.TargetName = displayName ?? name;

        var newResource = new IdentityResource
        {
            Name = name,
            DisplayName = displayName,
            Description = description,
            Enabled = enabled,
            Required = required,
            Emphasize = emphasize,
            ShowInDiscoveryDocument = showInDiscoveryDocument,
            UserClaims = userClaims.Select(c => new IdentityResourceClaim { Type = c }).ToList()
        };

        configurationDbContext.IdentityResources.Add(newResource);
        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await this.audit.SucceededAsync(AuditAction.Create, name, displayName ?? name,
            $"Created Identity Resource '{name}'", cancellationToken);

        return AdminMutationResult.Success();
    }

    private async Task<AdminMutationResult?> ValidateNewResourceNameAsync(string name, string? displayName,
        CancellationToken cancellationToken)
    {
        if (await ScopeNameValidator.ValidateFormatAsync(audit, name, displayName, "Resource name",
                cancellationToken) is { } formatFailure)
            return formatFailure;

        if (BuiltInIdentityResourcePolicy.IsProtectedName(name))
        {
            string message = $"'{name.Trim()}' is a protected identity resource name and cannot be created here.";
            return await DenyAsync(AuditAction.Create, AuditReasonCode.ProtectedResource, name, displayName ?? name,
                message, AdminMutationResult.DeniedResult(string.Empty, message), cancellationToken);
        }

        return await ScopeNameValidator.ValidateUniqueAcrossTablesAsync(
            configurationDbContext,
            audit,
            name,
            displayName,
            checkIdentityResourcesFirst: true,
            apiScopeCollisionMessage: "An API scope with this name already exists.",
            identityResourceCollisionMessage: "An identity resource with this name already exists.",
            cancellationToken);
    }

    public Task<IdentityResourceEditResult> UpdateBasicsAsync(
        string name,
        string? displayName,
        string? description,
        bool enabled,
        bool required,
        bool emphasize,
        bool showInDiscoveryDocument,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.Update,
            name ?? string.Empty,
            displayName ?? name ?? string.Empty,
            audit => UpdateBasicsCoreAsync(name ?? string.Empty, displayName, description, enabled, required, emphasize,
                showInDiscoveryDocument, audit, cancellationToken),
            cancellationToken);

    private async Task<IdentityResourceEditResult> UpdateBasicsCoreAsync(
        string name,
        string? displayName,
        string? description,
        bool enabled,
        bool required,
        bool emphasize,
        bool showInDiscoveryDocument,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        IdentityResource? entity = await configurationDbContext.IdentityResources
            .FirstOrDefaultAsync(r => r.Name == name, cancellationToken);

        if (entity is null)
            return await DenyAsync(AuditAction.Update, AuditReasonCode.NotFound, name, name,
                $"Identity Resource '{name}' was not found.", IdentityResourceEditResult.NotFound,
                cancellationToken);

        if (BuiltInIdentityResourcePolicy.IsProtected(entity))
        {
            string message = BuiltInIdentityResourcePolicy.ProtectedMessage(entity.Name);
            return await DenyAsync(AuditAction.Update, AuditReasonCode.ProtectedResource, name, displayName ?? name,
                message, IdentityResourceEditResult.Protected(message), cancellationToken);
        }

        audit.TargetName = displayName ?? name;

        entity.DisplayName = displayName;
        entity.Description = description;
        entity.Enabled = enabled;
        entity.Required = required;
        entity.Emphasize = emphasize;
        entity.ShowInDiscoveryDocument = showInDiscoveryDocument;

        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await this.audit.SucceededAsync(AuditAction.Update, name, displayName ?? name,
            $"Updated basic settings for Identity Resource '{name}'", cancellationToken);

        return IdentityResourceEditResult.Succeeded;
    }

    public Task<IdentityResourceEditResult> AddClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.AddClaim,
            name.Value,
            name.Value,
            audit => AddClaimCoreAsync(name.Value, claimType, audit, cancellationToken),
            cancellationToken);

    private async Task<IdentityResourceEditResult> AddClaimCoreAsync(string name, ClaimType claimType,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        // "openid" is a scope, never a user claim. Rejecting it on any resource predates the
        // resource-identity guard below and is kept because it is still correct — the two rules
        // are independent, and this one catches a nonsense edit the other has no opinion on.
        if (string.Equals(claimType.Value, OpenIdClaimType, StringComparison.OrdinalIgnoreCase))
        {
            string message =
                $"The '{OpenIdClaimType}' claim is protected and cannot be added. It is a scope, not a user claim.";
            return await DenyAsync(AuditAction.AddClaim, AuditReasonCode.ProtectedResource, name, name, message,
                IdentityResourceEditResult.Protected(message), cancellationToken);
        }

        return await ScopeClaimMutationHelper.AddClaimAsync(
            configurationDbContext,
            this.audit,
            audit,
            name,
            claimType,
            ct => LoadIdentityResourceAsync(name, false, ct),
            entity => entity.UserClaims,
            type => new IdentityResourceClaim { Type = type },
            notFoundDetails: $"Identity Resource '{name}' was not found.",
            successDetails: $"Added claim '{claimType}' to Identity Resource",
            notFoundResult: IdentityResourceEditResult.NotFound,
            succeededResult: IdentityResourceEditResult.Succeeded,
            cancellationToken,
            guardAsync: async entity =>
            {
                // Previously absent here while both sibling methods checked it. Without this, claims could
                // be added to a protected resource and then never removed, leaving it in exactly the state
                // the protection exists to prevent and with no recovery path in the UI.
                if (BuiltInIdentityResourcePolicy.IsProtected(entity))
                {
                    string message = BuiltInIdentityResourcePolicy.ProtectedMessage(entity.Name);
                    return (true, await DenyAsync(AuditAction.AddClaim, AuditReasonCode.ProtectedResource, name, name,
                        message, IdentityResourceEditResult.Protected(message), cancellationToken));
                }

                return (false, IdentityResourceEditResult.Succeeded);
            });
    }

    public Task<IdentityResourceEditResult> RemoveClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.RemoveClaim,
            name.Value,
            name.Value,
            audit => RemoveClaimCoreAsync(name.Value, claimType, audit, cancellationToken),
            cancellationToken);

    private async Task<IdentityResourceEditResult> RemoveClaimCoreAsync(string name, ClaimType claimType,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        if (string.Equals(claimType.Value, OpenIdClaimType, StringComparison.OrdinalIgnoreCase))
        {
            string message = $"The '{OpenIdClaimType}' claim is protected and cannot be removed.";
            return await DenyAsync(AuditAction.RemoveClaim, AuditReasonCode.ProtectedResource, name, name, message,
                IdentityResourceEditResult.Protected(message), cancellationToken);
        }

        return await ScopeClaimMutationHelper.RemoveClaimAsync(
            configurationDbContext,
            this.audit,
            audit,
            name,
            claimType,
            ct => LoadIdentityResourceAsync(name, false, ct),
            entity => entity.UserClaims,
            entityNotFoundDetails: $"Identity Resource '{name}' was not found.",
            claimNotFoundDetails: $"Claim '{claimType}' was not found on Identity Resource '{name}'.",
            successDetails: $"Removed claim '{claimType}' from Identity Resource",
            notFoundResult: IdentityResourceEditResult.NotFound,
            succeededResult: IdentityResourceEditResult.Succeeded,
            cancellationToken,
            guardAsync: async entity =>
            {
                // Checked ahead of the resource-level guard so the operator gets the specific reason
                // ("openid needs sub") rather than the general one, and so the invariant still holds if a
                // deployment ever clears the protection flag on a resource that has one.
                if (BuiltInIdentityResourcePolicy.IsInvariantClaim(entity.Name, claimType))
                {
                    string message = BuiltInIdentityResourcePolicy.InvariantClaimMessage(entity.Name, claimType);
                    return (true, await DenyAsync(AuditAction.RemoveClaim, AuditReasonCode.ProtectedResource, name, name,
                        message, IdentityResourceEditResult.Protected(message), cancellationToken));
                }

                if (BuiltInIdentityResourcePolicy.IsProtected(entity))
                {
                    string message = BuiltInIdentityResourcePolicy.ProtectedMessage(entity.Name);
                    return (true, await DenyAsync(AuditAction.RemoveClaim, AuditReasonCode.ProtectedResource, name, name,
                        message, IdentityResourceEditResult.Protected(message), cancellationToken));
                }

                return (false, IdentityResourceEditResult.Succeeded);
            });
    }

    private async Task<TResult> DenyAsync<TResult>(
        AuditAction action,
        AuditReasonCode reasonCode,
        string targetId,
        string targetName,
        string details,
        TResult result,
        CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(action, reasonCode, targetId, targetName, details, cancellationToken);
        return result;
    }

    private Task<IdentityResource?> LoadIdentityResourceAsync(string name, bool asNoTracking,
        CancellationToken cancellationToken) =>
        ScopeClaimMutationHelper.LoadWithClaimsAsync(
            configurationDbContext.IdentityResources,
            r => r.UserClaims,
            r => r.Name == name,
            asNoTracking,
            cancellationToken);

    private static IdentityResourceEditorModel MapToEditorModel(IdentityResource entity)
    {
        return new IdentityResourceEditorModel
        {
            Name = entity.Name,
            DisplayName = entity.DisplayName,
            Description = entity.Description,
            Enabled = entity.Enabled,
            Required = entity.Required,
            Emphasize = entity.Emphasize,
            ShowInDiscoveryDocument = entity.ShowInDiscoveryDocument,
            UserClaims = entity.UserClaims.Select(c => c.Type).OrderBy(c => c).ToList(),
            IsProtected = BuiltInIdentityResourcePolicy.IsProtected(entity)
        };
    }
}
