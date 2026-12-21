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
        if (string.IsNullOrWhiteSpace(name))
        {
            const string message = "Scope name is required.";
            return await DenyAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, name, displayName ?? name,
                message, AdminMutationResult.ValidationFailure(string.Empty, message), cancellationToken);
        }

        if (!ScopeValidationHelper.IsValidScopeName(name))
        {
            const string message = "Scope name contains invalid characters. Spaces are not allowed.";
            return await DenyAsync(AuditAction.Create, AuditReasonCode.ValidationFailed, name, displayName ?? name,
                message, AdminMutationResult.ValidationFailure(string.Empty, message), cancellationToken);
        }

        string? collisionMessage = await ResourceNameCollisionChecker.CheckForApiScopeAsync(
            configurationDbContext, name, cancellationToken) switch
        {
            ResourceNameCollision.ApiScope => "A scope with this name already exists.",
            ResourceNameCollision.IdentityResource => "An identity resource with this name already exists.",
            _ => null
        };

        if (collisionMessage is not null)
            return await DenyAsync(AuditAction.Create, AuditReasonCode.NameCollision, name, displayName ?? name,
                collisionMessage, AdminMutationResult.ConflictResult(string.Empty, collisionMessage),
                cancellationToken);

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
            return await DenyAsync(AuditAction.Update, AuditReasonCode.NotFound, name, name,
                $"API Scope '{name}' was not found.", false, cancellationToken);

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
            return await DenyAsync(AuditAction.AddClaim, AuditReasonCode.ValidationFailed, name, name,
                "Claim type is required and must not exceed the maximum length.", false, cancellationToken);

        ApiScope? entity = await LoadScopeAsync(name, false, cancellationToken);
        if (entity is null)
            return await DenyAsync(AuditAction.AddClaim, AuditReasonCode.NotFound, name, name,
                $"API Scope '{name}' was not found.", false, cancellationToken);

        if (entity.UserClaims.All(c => c.Type != claimType.Value))
        {
            audit.TargetName = name;
            entity.UserClaims.Add(new ApiScopeClaim { Type = claimType.Value });
            await configurationDbContext.SaveChangesAsync(cancellationToken);

            await this.audit.SucceededAsync(AuditAction.AddClaim, name, name,
                $"Added claim '{claimType}' to API Scope '{name}'", cancellationToken);
        }

        return true;
    }

    public Task<bool> RemoveClaimAsync(ScopeName name, ClaimType claimType,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.RemoveClaim,
            name.Value,
            name.Value,
            audit => RemoveClaimCoreAsync(name.Value, claimType, audit, cancellationToken),
            cancellationToken);

    private async Task<bool> RemoveClaimCoreAsync(string name, ClaimType claimType,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        ApiScope? entity = await LoadScopeAsync(name, false, cancellationToken);
        ApiScopeClaim? claim = entity?.UserClaims.FirstOrDefault(c => c.Type == claimType.Value);
        if (entity is null || claim is null)
            return await DenyAsync(AuditAction.RemoveClaim, AuditReasonCode.NotFound, name, name,
                $"API Scope '{name}' or claim '{claimType}' was not found.", false, cancellationToken);

        audit.TargetName = name;

        entity.UserClaims.Remove(claim);
        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await this.audit.SucceededAsync(AuditAction.RemoveClaim, name, name,
            $"Removed claim '{claimType}' from API Scope '{name}'", cancellationToken);

        return true;
    }

    private async Task<ApiScope?> LoadScopeAsync(string name, bool asNoTracking, CancellationToken cancellationToken)
    {
        IQueryable<ApiScope> query = configurationDbContext.ApiScopes
            .Include(s => s.UserClaims)
            .AsQueryable();

        if (asNoTracking)
            query = query.AsNoTracking();

        return await query.FirstOrDefaultAsync(s => s.Name == name, cancellationToken);
    }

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
}
