using FieldSales.Identity.Services.Persistence;
using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Scopes;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;

namespace FieldSales.Identity.Services.Apis;

public sealed partial class ApiResourceEditorService
{
    public Task<AdminMutationResult> AttachScopeAsync(ScopeName name, ScopeName scopeName,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.AttachScope,
            name.Value,
            name.Value,
            audit => AttachScopeCoreAsync(name.Value, scopeName, audit, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> AttachScopeCoreAsync(string name, ScopeName scopeName,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        name = name?.Trim() ?? string.Empty;
        string scopeNameStr = scopeName.Value?.Trim() ?? string.Empty;

        var errors = new ValidationErrorDictionary();
        AddIdentifierError(errors, "Name", "API Resource", name);
        AddIdentifierError(errors, "AttachScope.ScopeName", "Scope", scopeNameStr);
        if (errors.HasErrors)
            return await this.audit.DeniedAsync(AuditAction.AttachScope, AuditReasonCode.ValidationFailed, name, name,
                "Scope attachment validation failed.", AdminMutationResult.ValidationFailure(errors),
                cancellationToken);

        ApiResource? entity = await LoadResourceAsync(name, false, cancellationToken);
        if (entity is null)
            return await this.audit.DeniedAsync(AuditAction.AttachScope, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' was not found.", AdminMutationResult.NotFoundResult(), cancellationToken);

        bool scopeExists = await configurationDbContext.ApiScopes
            .AsNoTracking()
            .AnyAsync(s => s.Name == scopeNameStr, cancellationToken);
        if (!scopeExists)
            return await this.audit.DeniedAsync(AuditAction.AttachScope, AuditReasonCode.NotFound, name, name,
                $"API Scope '{scopeNameStr}' was not found.", AdminMutationResult.NotFoundResult(), cancellationToken);

        if (entity.Scopes.All(s => s.Scope != scopeNameStr))
        {
            audit.TargetName = name;
            entity.Scopes.Add(new ApiResourceScope { Scope = scopeNameStr });
            await configurationDbContext.SaveChangesAsync(cancellationToken);

            await this.audit.SucceededAsync(AuditAction.AttachScope, name, name,
                $"Attached scope '{scopeNameStr}' to API Resource", cancellationToken);
        }

        return AdminMutationResult.Success();
    }

    public Task<AdminMutationResult> CreateScopeAsync(
        CreateApiResourceScopeCommand command,
        CancellationToken cancellationToken = default)
    {
        string target = command?.ResourceName.Value ?? string.Empty;
        return this.audit.RunAsync(
            AuditAction.CreateScope,
            target,
            target,
            _ => CreateScopeCoreAsync(command!, cancellationToken),
            cancellationToken);
    }

    private async Task<AdminMutationResult> CreateScopeCoreAsync(
        CreateApiResourceScopeCommand command,
        CancellationToken cancellationToken = default)
    {
        string name = command.ResourceName.Value?.Trim() ?? string.Empty;
        string scopeName = command.ScopeName?.Trim() ?? string.Empty;
        string? scopeDisplayName = NormalizeNullableString(command.DisplayName);

        ValidationErrorDictionary errors = ValidateScopeCreation(name, scopeName, scopeDisplayName);

        if (errors.HasErrors)
            return await audit.DeniedAsync(AuditAction.CreateScope, AuditReasonCode.ValidationFailed, name, name,
                "Scope creation validation failed.", AdminMutationResult.ValidationFailure(errors), cancellationToken);

        ApiResource? entity = await LoadResourceAsync(name, false, cancellationToken);
        if (entity is null)
            return await audit.DeniedAsync(AuditAction.CreateScope, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' was not found.", AdminMutationResult.NotFoundResult(), cancellationToken);

        if (await ScopeNameInUseAsync(scopeName, cancellationToken))
            return await audit.DeniedAsync(AuditAction.CreateScope, AuditReasonCode.NameCollision, name, name,
                $"A scope or identity resource named '{scopeName}' already exists.",
                AdminMutationResult.ConflictResult("CreateScope.ScopeName",
                    $"A scope or identity resource named '{scopeName}' already exists."),
                cancellationToken);

        var outcome = await CreateAndAttachScopeAsync(name, scopeName, scopeDisplayName, cancellationToken);
        if (outcome.Status == AdminMutationStatus.NotFound)
            return await audit.DeniedAsync(AuditAction.CreateScope, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' was not found.", AdminMutationResult.NotFoundResult(), cancellationToken);
        if (outcome.Status == AdminMutationStatus.Conflict)
            return await audit.DeniedAsync(AuditAction.CreateScope, AuditReasonCode.NameCollision, name, name,
                $"A scope or identity resource named '{scopeName}' already exists.",
                AdminMutationResult.ConflictResult("CreateScope.ScopeName",
                    $"A scope or identity resource named '{scopeName}' already exists."),
                cancellationToken);
        await audit.SucceededAsync(AuditAction.CreateScope, name, name,
            $"Created and attached new scope '{scopeName}' to API Resource", cancellationToken);
        return outcome;
    }

    private async Task<bool> ScopeNameInUseAsync(string scopeName, CancellationToken cancellationToken)
    {
        bool scopeCollision = await configurationDbContext.ApiScopes.AsNoTracking()
            .AnyAsync(s => s.Name == scopeName, cancellationToken);
        bool identityResourceCollision = await configurationDbContext.IdentityResources.AsNoTracking()
            .AnyAsync(r => r.Name == scopeName, cancellationToken);
        return scopeCollision || identityResourceCollision;
    }

    private Task<AdminMutationResult> CreateAndAttachScopeAsync(string name, string scopeName, string? scopeDisplayName,
        CancellationToken cancellationToken) =>
        IdentityTransactions.RunAsync(configurationDbContext, null, async transaction =>
        {
            ApiResource? current = await LoadResourceAsync(name, false, cancellationToken);
            if (current is null) return AdminMutationResult.NotFoundResult();
            try
            {
                configurationDbContext.ApiScopes.Add(new ApiScope
                {
                    Name = scopeName,
                    DisplayName = scopeDisplayName,
                    Enabled = true
                });
                current.Scopes.Add(new ApiResourceScope { Scope = scopeName });
                await configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return AdminMutationResult.Success();
            }
            catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
            {
                await transaction.RollbackAsync(cancellationToken);
                return AdminMutationResult.ConflictResult("CreateScope.ScopeName",
                    $"A scope or identity resource named '{scopeName}' already exists.");
            }
        }, cancellationToken);

    private static ValidationErrorDictionary ValidateScopeCreation(string name, string scopeName, string? scopeDisplayName)
    {
        var errors = new ValidationErrorDictionary();

        AddIdentifierError(errors, "Name", "API Resource", name);

        if (string.IsNullOrWhiteSpace(scopeName))
            errors.AddError("CreateScope.ScopeName", "Scope name is required.");
        else if (!ScopeValidationHelper.IsValidScopeName(scopeName))
            errors.AddError("CreateScope.ScopeName", "Scope name contains invalid characters.");
        else if (scopeName.Length > ValidationConstants.MaxScopeNameLength)
            errors.AddError("CreateScope.ScopeName",
                $"Scope name cannot exceed {ValidationConstants.MaxScopeNameLength} characters.");

        if (scopeDisplayName is not null && scopeDisplayName.Length > ValidationConstants.MaxDisplayNameLength)
            errors.AddError("CreateScope.DisplayName",
                $"Display name cannot exceed {ValidationConstants.MaxDisplayNameLength} characters.");
        return errors;
    }

    public Task<AdminMutationResult> DetachScopeAsync(ScopeName name, ScopeName scopeName,
        CancellationToken cancellationToken = default) =>
        this.audit.RunAsync(
            AuditAction.DetachScope,
            name.Value,
            name.Value,
            audit => DetachScopeCoreAsync(name.Value, scopeName, audit, cancellationToken),
            cancellationToken);

    private async Task<AdminMutationResult> DetachScopeCoreAsync(string name, ScopeName scopeName,
        AuditOperation audit, CancellationToken cancellationToken = default)
    {
        name = name?.Trim() ?? string.Empty;
        string scopeNameStr = scopeName.Value?.Trim() ?? string.Empty;

        ApiResource? entity = await LoadResourceAsync(name, false, cancellationToken);
        ApiResourceScope? scope = entity?.Scopes.FirstOrDefault(s => s.Scope == scopeNameStr);
        if (entity is null || scope is null)
            return await this.audit.DeniedAsync(AuditAction.DetachScope, AuditReasonCode.NotFound, name, name,
                $"API Resource '{name}' or scope '{scopeNameStr}' was not found.", AdminMutationResult.NotFoundResult(),
                cancellationToken);

        audit.TargetName = name;

        entity.Scopes.Remove(scope);
        await configurationDbContext.SaveChangesAsync(cancellationToken);

        await this.audit.SucceededAsync(AuditAction.DetachScope, name, name,
            $"Detached scope '{scopeNameStr}' from API Resource", cancellationToken);

        return AdminMutationResult.Success();
    }
}
