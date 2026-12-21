using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.EntityFramework.Entities;
using FieldSales.Identity.Services.AuditLogs;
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
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.GenerateSecret,
                AuditReasonCode.NotFound,
                clientId,
                clientId,
                "Client not found.",
                ClientSecretGenerateResult.Failed("Client not found."),
                cancellationToken);

        string? trimmedDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        if (trimmedDescription is not null &&
            trimmedDescription.Length > ValidationConstants.MaxClientSecretDescriptionLength)
        {
            string message =
                $"Secret description cannot exceed {ValidationConstants.MaxClientSecretDescriptionLength} characters.";
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.GenerateSecret,
                AuditReasonCode.ValidationFailed,
                clientId,
                clientId,
                message,
                ClientSecretGenerateResult.ValidationFailure("Description", message),
                cancellationToken);
        }

        if (expiration.HasValue && expiration.Value.ToUniversalTime() <= timeProvider.GetUtcNow().UtcDateTime)
        {
            const string message = "Expiration date must be in the future.";
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.GenerateSecret,
                AuditReasonCode.ValidationFailed,
                clientId,
                clientId,
                message,
                ClientSecretGenerateResult.ValidationFailure("Expiration", message),
                cancellationToken);
        }

        return await ClientEntityHelper.RunSerializableClientMutationAsync(
            configurationDbContext,
            audit,
            AuditAction.GenerateSecret,
            clientId,
            operation,
            () => configurationDbContext.Clients
                .Include(c => c.ClientSecrets)
                .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken),
            () => SerializableMutationOutcome<ClientSecretGenerateResult>.Deny(
                ClientSecretGenerateResult.Failed("Client not found."),
                AuditReasonCode.NotFound,
                "Client not found."),
            (client, _) =>
            {
                GeneratedClientSecret generated = ClientSecretFactory.Create(timeProvider, trimmedDescription,
                    expiration);
                client.ClientSecrets.Add(generated.Secret);
                return Task.FromResult(SerializableMutationOutcome<ClientSecretGenerateResult>.Commit(
                    ClientSecretGenerateResult.Succeeded(generated.Plaintext),
                    "Generated new client secret"));
            },
            cancellationToken);
    }

    private async Task<ClientSecretRevokeResult> RevokeClientSecretCoreAsync(string clientId, int secretId,
        AuditOperation operation, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return await ClientEntityHelper.DenyAsync(
                audit,
                AuditAction.RevokeSecret,
                AuditReasonCode.NotFound,
                clientId,
                clientId,
                "Client not found.",
                ClientSecretRevokeResult.Failed("Client not found.", AuditReasonCode.NotFound,
                    AdminMutationStatus.NotFound),
                cancellationToken);

        DateTimeOffset utcNow = timeProvider.GetUtcNow();

        return await ClientEntityHelper.RunSerializableClientMutationAsync(
            configurationDbContext,
            audit,
            AuditAction.RevokeSecret,
            clientId,
            operation,
            () => configurationDbContext.Clients
                .Include(c => c.ClientSecrets)
                .FirstOrDefaultAsync(c => c.ClientId == clientId, cancellationToken),
            () => SerializableMutationOutcome<ClientSecretRevokeResult>.Deny(
                ClientSecretRevokeResult.Failed("Client not found.", AuditReasonCode.NotFound,
                    AdminMutationStatus.NotFound),
                AuditReasonCode.NotFound,
                "Client not found."),
            (client, _) =>
            {
                ClientSecret? secret = client.ClientSecrets.FirstOrDefault(s => s.Id == secretId);
                if (secret is null)
                    return Task.FromResult(SerializableMutationOutcome<ClientSecretRevokeResult>.Deny(
                        ClientSecretRevokeResult.Failed("Secret not found.", AuditReasonCode.NotFound,
                            AdminMutationStatus.NotFound),
                        AuditReasonCode.NotFound,
                        "Secret not found."));

                bool IsUsable(ClientSecret candidate) =>
                    !candidate.Expiration.HasValue || candidate.Expiration.Value > utcNow.UtcDateTime;
                // An expired secret can always go: removing it never takes away the client's last way to authenticate.
                bool removesLastUsable =
                    IsUsable(secret) && !client.ClientSecrets.Any(s => s.Id != secretId && IsUsable(s));
                if (client.RequireClientSecret && removesLastUsable)
                {
                    const string message =
                        "This is the last usable secret on a confidential client and cannot be revoked. Generate a usable replacement secret first, or disable the client's secret requirement.";

                    return Task.FromResult(SerializableMutationOutcome<ClientSecretRevokeResult>.Deny(
                        ClientSecretRevokeResult.Failed(message, AuditReasonCode.LastUsableSecret),
                        AuditReasonCode.LastUsableSecret,
                        message));
                }

                client.ClientSecrets.Remove(secret);
                return Task.FromResult(SerializableMutationOutcome<ClientSecretRevokeResult>.Commit(
                    ClientSecretRevokeResult.Succeeded(),
                    "Revoked client secret"));
            },
            cancellationToken);
    }
}
