using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.ApiScopes;

public sealed class ApiScopeEditorService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter) : IApiScopeEditorService
{
    private readonly CategoryAudit audit = AuditOperation.For(auditWriter, AuditCategory.ApiScope);
    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;

    public Task<AdminMutationResult> CreateAsync(CreateApiScopeCommand command,
        CancellationToken cancellationToken = default) =>
        CreateAsync(command.Name.Value, command.DisplayName, command.Description, cancellationToken);

    public Task<bool> UpdateBasicsAsync(UpdateApiScopeBasicsCommand command,
        CancellationToken cancellationToken = default) =>
        UpdateBasicsAsync(command.Name.Value, command.DisplayName, command.Description, command.Enabled,
            command.Required,
            command.Emphasize, command.ShowInDiscoveryDocument, cancellationToken);

    public async Task<ApiScopeEditorModel?> GetForEditAsync(ScopeName name,
        CancellationToken cancellationToken = default)
    {
        ApiScope? entity = await LoadScopeAsync(name.Value, true, cancellationToken);
        return entity is null ? null : MapToEditorModel(entity);
    }

    public Task<AdminMutationResult> CreateAsync(
        string name,
        string? displayName,
        string? description,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.Create,
            name ?? string.Empty,
            displayName ?? name ?? string.Empty,
            audit => CreateCoreAsync(name ?? string.Empty, displayName, description, audit, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> CreateCoreAsync(
        string name,
        string? displayName,
        string? description,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        if (await ScopeNameValidator.ValidateFormatAsync(this.audit, name, displayName, "Scope name",
                cancellationToken) is { } formatFailure)
            return formatFailure;

        if (await ScopeNameValidator.ValidateUniqueAcrossTablesAsync(
                configurationDbContext,
                this.audit,
                name,
                displayName,
                checkIdentityResourcesFirst: false,
                apiScopeCollisionMessage: "A scope with this name already exists.",
                identityResourceCollisionMessage: "An identity resource with this name already exists.",
                cancellationToken) is { } collisionFailure)
            return collisionFailure;

        audit.TargetName = displayName ?? name;

        var newScope = new ApiScope
        {
            Name = name,
            DisplayName = displayName,
            Description = description,
            Enabled = true
        };

        configurationDbContext.ApiScopes.Add(newScope);
        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await this.audit.SucceededAsync(AuditAction.Create, name, displayName ?? name,
            $"Created API Scope '{name}'", cancellationToken);

        return AdminMutationResult.Success();
    }

    public Task<bool> UpdateBasicsAsync(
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

    private async Task<bool> UpdateBasicsCoreAsync(
        string name,
        string? displayName,
        string? description,
        bool enabled,
        bool required,
        bool emphasize,
        bool showInDiscoveryDocument,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        ApiScope? entity = await configurationDbContext.ApiScopes
            .FirstOrDefaultAsync(s => s.Name == name, cancellationToken);
        if (entity is null)
            return await HandleScopeNotFoundAsync(AuditAction.Update, name, cancellationToken);

        audit.TargetName = displayName ?? name;

        entity.DisplayName = displayName;
        entity.Description = description;
        entity.Enabled = enabled;
        entity.Required = required;
        entity.Emphasize = emphasize;
        entity.ShowInDiscoveryDocument = showInDiscoveryDocument;

        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await this.audit.SucceededAsync(AuditAction.Update, name, displayName ?? name,
            $"Updated basic settings for API Scope '{name}'", cancellationToken);

        return true;
    }

    public Task<bool> AddClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.AddClaim,
            name.Value,
            name.Value,
            audit => AddClaimCoreAsync(name.Value, claimType, audit, cancellationToken),
            cancellationToken);

    private async Task<bool> AddClaimCoreAsync(string name, ClaimType claimType,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        if (!claimType.IsValid)
            return await DenyInvalidClaimTypeAsync(name, cancellationToken);

        return await ScopeClaimMutationHelper.AddClaimAsync(
            configurationDbContext,
            this.audit,
            audit,
            name,
            claimType,
            ct => LoadScopeAsync(name, false, ct),
            entity => entity.UserClaims,
            type => new ApiScopeClaim { Type = type },
            notFoundDetails: $"API Scope '{name}' was not found.",
            successDetails: $"Added claim '{claimType}' to API Scope '{name}'",
            notFoundResult: false,
            succeededResult: true,
            cancellationToken);
    }

    private async Task<bool> DenyInvalidClaimTypeAsync(string name, CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, name, name,
            "Claim type is required and must not exceed the maximum length.", cancellationToken);
        return false;
    }

    public Task<bool> RemoveClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.RemoveClaim,
            name.Value,
            name.Value,
            audit => RemoveClaimCoreAsync(name.Value, claimType, audit, cancellationToken),
            cancellationToken);

    private Task<bool> RemoveClaimCoreAsync(string name, ClaimType claimType,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        string notFoundDetails = $"API Scope '{name}' or claim '{claimType}' was not found.";
        return ScopeClaimMutationHelper.RemoveClaimAsync(
            configurationDbContext,
            this.audit,
            audit,
            name,
            claimType,
            ct => LoadScopeAsync(name, false, ct),
            entity => entity.UserClaims,
            entityNotFoundDetails: notFoundDetails,
            claimNotFoundDetails: notFoundDetails,
            successDetails: $"Removed claim '{claimType}' from API Scope '{name}'",
            notFoundResult: false,
            succeededResult: true,
            cancellationToken);
    }

    private Task<ApiScope?> LoadScopeAsync(string name, bool asNoTracking, CancellationToken cancellationToken) =>
        ScopeClaimMutationHelper.LoadWithClaimsAsync(
            configurationDbContext.ApiScopes,
            s => s.UserClaims,
            s => s.Name == name,
            asNoTracking,
            cancellationToken);

    private static ApiScopeEditorModel MapToEditorModel(ApiScope entity)
    {
        return new ApiScopeEditorModel
        {
            Name = entity.Name,
            DisplayName = entity.DisplayName,
            Description = entity.Description,
            Enabled = entity.Enabled,
            Required = entity.Required,
            Emphasize = entity.Emphasize,
            ShowInDiscoveryDocument = entity.ShowInDiscoveryDocument,
            Claims = entity.UserClaims.Select(c => c.Type).OrderBy(c => c).ToList()
        };
    }

    private async Task<bool> HandleScopeNotFoundAsync(AuditAction action, string name,
        CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(action, AuditReasonCode.NotFound, name, name,
            $"API Scope '{name}' was not found.", cancellationToken);
        return false;
    }
}
