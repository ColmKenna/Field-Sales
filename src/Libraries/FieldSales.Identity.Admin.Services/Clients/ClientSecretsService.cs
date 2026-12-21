using System.Data;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Persistence;
using FieldSales.Identity.Services.Secrets;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

public sealed class ClientSecretsService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    TimeProvider timeProvider)
    : IClientSecretsService
{
    private readonly CategoryAudit audit = AuditOperation.For(auditWriter, AuditCategory.Client);
    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;
    private readonly TimeProvider timeProvider = timeProvider;

    public async Task<ClientSecretsModel?> GetClientSecretsAsync(ClientId clientId,
        CancellationToken cancellationToken = default)
    {
        if (clientId.IsEmpty)
            return null;

        Client? client = await configurationDbContext.Clients
            .AsNoTracking()
            .Include(c => c.ClientSecrets)
            .FirstOrDefaultAsync(c => c.ClientId == clientId.Value, cancellationToken);

        if (client is null)
            return null;

        return new ClientSecretsModel
        {
            ClientId = ClientId.Create(client.ClientId),
            ClientName = string.IsNullOrWhiteSpace(client.ClientName) ? client.ClientId : client.ClientName,
            RequireClientSecret = client.RequireClientSecret,
            Secrets = client.ClientSecrets
                .OrderBy(s => s.Id)
                .Select(s => new ClientSecretSummary
                {
                    Id = s.Id,
                    Description = s.Description,
                    Created = s.Created,
                    Expiration = s.Expiration
                })
                .ToList()
        };
    }

    public Task<ClientSecretGenerateResult> GenerateClientSecretAsync(ClientId clientId, string? description,
        DateTime? expiration = null, CancellationToken cancellationToken = default) =>
        audit.RunAsync(
            AuditAction.GenerateSecret,
            clientId.Value,
            clientId.Value,
            operation => GenerateClientSecretCoreAsync(clientId.Value, description, expiration, operation,
                cancellationToken),
            cancellationToken);

    public Task<ClientSecretRevokeResult> RevokeClientSecretAsync(ClientId clientId, int secretId,
        CancellationToken cancellationToken = default) =>
        audit.RunAsync(
            AuditAction.RevokeSecret,
            clientId.Value,
            clientId.Value,
            operation => RevokeClientSecretCoreAsync(clientId.Value, secretId, operation, cancellationToken),
            cancellationToken);

    private async Task<ClientSecretGenerateResult> GenerateClientSecretCoreAsync(string clientId, string? description,
        DateTime? expiration, AuditOperation operation, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return await DenySecretClientNotFoundAsync(clientId, clientId, cancellationToken);

        string? trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription is not null &&
            trimmedDescription.Length > ValidationConstants.MaxClientSecretDescriptionLength)
            return await DenySecretDescriptionTooLongAsync(clientId, cancellationToken);

        if (expiration.HasValue && expiration.Value.ToUniversalTime() <= timeProvider.GetUtcNow().UtcDateTime)
            return await DenySecretExpirationInPastAsync(clientId, cancellationToken);

        string targetName = clientId;
        operation.TargetName = targetName;

        var outcome = await IdentityTransactions.RunAsync(configurationDbContext, IsolationLevel.Serializable,
            async transaction =>
            {
                Client? client = await configurationDbContext.Clients
                    .Include(c => c.ClientSecrets)
                    .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);

                if (client is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return ClientSecretGenerateResult.Failed("Client not found.");
                }

                targetName = client.ClientName ?? clientId;
                operation.TargetName = targetName;

                GeneratedClientSecret generated = ClientSecretFactory.Create(timeProvider, trimmedDescription,
                    expiration);
                client.ClientSecrets.Add(generated.Secret);

                await configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ClientSecretGenerateResult.Succeeded(generated.Plaintext);
            }, cancellationToken);

        if (!outcome.Success)
            return await DenySecretClientNotFoundAsync(clientId, targetName, cancellationToken);

        await audit.SucceededAsync(AuditAction.GenerateSecret, clientId, targetName,
            "Generated new client secret", cancellationToken);
        return outcome;
    }

    private async Task<ClientSecretRevokeResult> RevokeClientSecretCoreAsync(string clientId, int secretId,
        AuditOperation operation, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return await DenyRevokeSecretClientNotFoundAsync(clientId, cancellationToken);

        string targetName = clientId;
        DateTimeOffset utcNow = timeProvider.GetUtcNow();
        operation.TargetName = targetName;

        var outcome = await IdentityTransactions.RunAsync(configurationDbContext, IsolationLevel.Serializable,
            async transaction =>
            {
                Client? client = await configurationDbContext.Clients
                    .Include(c => c.ClientSecrets)
                    .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken);

                if (client is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return ClientSecretRevokeResult.Failed(
                        "Client not found.", AuditReasonCode.NotFound, AdminMutationStatus.NotFound);
                }

                targetName = client.ClientName ?? clientId;
                operation.TargetName = targetName;

                ClientSecret? secret = client.ClientSecrets.FirstOrDefault(s => s.Id == secretId);
                if (secret is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return ClientSecretRevokeResult.Failed(
                        "Secret not found.", AuditReasonCode.NotFound, AdminMutationStatus.NotFound);
                }

                bool IsUsable(ClientSecret candidate) =>
                    !candidate.Expiration.HasValue || candidate.Expiration.Value > utcNow.UtcDateTime;
                // An expired secret can always go: removing it never takes away the client's last way to authenticate.
                bool removesLastUsable =
                    IsUsable(secret) && !client.ClientSecrets.Any(s => s.Id != secretId && IsUsable(s));
                if (client.RequireClientSecret && removesLastUsable)
                {
                    const string message =
                        "This is the last usable secret on a confidential client and cannot be revoked. Generate a usable replacement secret first, or disable the client's secret requirement.";

                    await transaction.RollbackAsync(cancellationToken);
                    return ClientSecretRevokeResult.Failed(message, AuditReasonCode.LastUsableSecret);
                }

                client.ClientSecrets.Remove(secret);
                await configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return ClientSecretRevokeResult.Succeeded();
            }, cancellationToken);

        if (!outcome.Success)
            return await DenyRevokeSecretFailedAsync(clientId, targetName, outcome, cancellationToken);

        await audit.SucceededAsync(AuditAction.RevokeSecret, clientId, targetName,
            "Revoked client secret", cancellationToken);
        return outcome;
    }

    private async Task<ClientSecretGenerateResult> DenySecretClientNotFoundAsync(string clientId, string targetName,
        CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(AuditAction.GenerateSecret, AuditReasonCode.NotFound, clientId, targetName,
            "Client not found.", cancellationToken);
        return ClientSecretGenerateResult.Failed("Client not found.");
    }

    private async Task<ClientSecretGenerateResult> DenySecretDescriptionTooLongAsync(string clientId,
        CancellationToken cancellationToken)
    {
        string message =
            $"Secret description cannot exceed {ValidationConstants.MaxClientSecretDescriptionLength} characters.";
        await audit.DeniedAsync(AuditAction.GenerateSecret, AuditReasonCode.ValidationFailed, clientId, clientId,
            message, cancellationToken);
        return ClientSecretGenerateResult.ValidationFailure("Description", message);
    }

    private async Task<ClientSecretGenerateResult> DenySecretExpirationInPastAsync(string clientId,
        CancellationToken cancellationToken)
    {
        const string message = "Expiration date must be in the future.";
        await audit.DeniedAsync(AuditAction.GenerateSecret, AuditReasonCode.ValidationFailed, clientId, clientId,
            message, cancellationToken);
        return ClientSecretGenerateResult.ValidationFailure("Expiration", message);
    }

    private async Task<ClientSecretRevokeResult> DenyRevokeSecretClientNotFoundAsync(string clientId,
        CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(AuditAction.RevokeSecret, AuditReasonCode.NotFound, clientId, clientId,
            "Client not found.", cancellationToken);
        return ClientSecretRevokeResult.Failed(
            "Client not found.", AuditReasonCode.NotFound, AdminMutationStatus.NotFound);
    }

    private async Task<ClientSecretRevokeResult> DenyRevokeSecretFailedAsync(string clientId, string targetName,
        ClientSecretRevokeResult outcome, CancellationToken cancellationToken)
    {
        await audit.DeniedAsync(AuditAction.RevokeSecret, AuditReasonCode.From(outcome.ReasonCode), clientId,
            targetName, outcome.ErrorMessage!, cancellationToken);
        return outcome;
    }
}
