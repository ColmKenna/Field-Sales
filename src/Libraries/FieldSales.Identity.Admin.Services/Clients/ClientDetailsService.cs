using System.Data;
using Duende.IdentityServer.EntityFramework.DbContexts;
using Duende.IdentityServer.Validation;
using FieldSales.Identity.Services.AuditLogs;
using FieldSales.Identity.Services.Persistence;
using FieldSales.Identity.Services.Validation;
using Microsoft.EntityFrameworkCore;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

public sealed partial class ClientDetailsService(
    ConfigurationDbContext configurationDbContext,
    IAuditWriter auditWriter,
    IClientConfigurationValidator clientConfigurationValidator,
    TimeProvider timeProvider)
    : IClientOverviewService,
        IClientAuthenticationService,
        IClientPermissionsService,
        IClientSecretsService,
        IClientTokenSettingsService
{
    private const string GrantTypeAuthorizationCode = Duende.IdentityModel.OidcConstants.GrantTypes.AuthorizationCode;
    private const string GrantTypeClientCredentials = Duende.IdentityModel.OidcConstants.GrantTypes.ClientCredentials;
    private const string GrantTypeHybrid = "hybrid";
    private const string GrantTypeImplicit = "implicit";
    private const string GrantTypeDeviceCode = "urn:ietf:params:oauth:grant-type:device_code";

    public const string DisabledAtPropertyKey = "admin:disabledAt";
    public const int MinimumDisabledDaysBeforeDelete = 90;
    private readonly CategoryAudit audit = AuditOperation.For(auditWriter, AuditCategory.Client);
    private readonly IClientConfigurationValidator clientConfigurationValidator = clientConfigurationValidator;

    private readonly ConfigurationDbContext configurationDbContext = configurationDbContext;
    private readonly TimeProvider timeProvider = timeProvider;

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

    private readonly record struct SerializableMutationOutcome<TResult>(
        TResult Result,
        bool Succeeded,
        AuditReasonCode? DenialReason,
        string AuditDetails)
    {
        public static SerializableMutationOutcome<TResult> Commit(TResult result, string auditDetails) =>
            new(result, true, null, auditDetails);

        public static SerializableMutationOutcome<TResult> Deny(
            TResult result,
            AuditReasonCode reasonCode,
            string auditDetails) =>
            new(result, false, reasonCode, auditDetails);
    }

    private static SerializableMutationOutcome<AdminMutationResult> DenyMutationOutcome(
        AdminMutationResult outcome,
        string fallbackDetails) =>
        SerializableMutationOutcome<AdminMutationResult>.Deny(
            outcome,
            outcome.Status == AdminMutationStatus.NotFound
                ? AuditReasonCode.NotFound
                : AuditReasonCode.ValidationFailed,
            outcome.ErrorMessage ?? fallbackDetails);

    private async Task<TResult> RunSerializableClientMutationAsync<TResult>(
        AuditAction action,
        string clientId,
        AuditOperation audit,
        Func<Task<Client?>> loadClient,
        Func<SerializableMutationOutcome<TResult>> notFoundOutcome,
        Func<Client, string, Task<SerializableMutationOutcome<TResult>>> mutate,
        CancellationToken cancellationToken)
    {
        audit.TargetName = clientId;

        var (outcome, targetName) = await IdentityTransactions.RunAsync(
            configurationDbContext,
            IsolationLevel.Serializable,
            async transaction =>
            {
                string attemptTargetName = clientId;
                audit.TargetName = attemptTargetName;

                Client? client = await loadClient();
                if (client is null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return (Outcome: notFoundOutcome(), TargetName: attemptTargetName);
                }

                attemptTargetName = client.ClientName ?? clientId;
                audit.TargetName = attemptTargetName;

                SerializableMutationOutcome<TResult> mutationOutcome = await mutate(client, attemptTargetName);
                if (!mutationOutcome.Succeeded)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return (Outcome: mutationOutcome, TargetName: attemptTargetName);
                }

                await configurationDbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return (Outcome: mutationOutcome, TargetName: attemptTargetName);
            },
            cancellationToken);

        if (!outcome.Succeeded)
            return await DenyAsync(
                action,
                outcome.DenialReason!.Value,
                clientId,
                targetName,
                outcome.AuditDetails,
                outcome.Result,
                cancellationToken);

        await this.audit.SucceededAsync(action, clientId, targetName, outcome.AuditDetails, cancellationToken);
        return outcome.Result;
    }

    private async Task<Client?> LoadCompleteClientAsync(
        string clientId,
        bool asNoTracking,
        CancellationToken cancellationToken)
    {
        IQueryable<Client> query = configurationDbContext.Clients
            .AsSplitQuery()
            .Include(client => client.AllowedGrantTypes)
            .Include(client => client.RedirectUris)
            .Include(client => client.PostLogoutRedirectUris)
            .Include(client => client.AllowedCorsOrigins)
            .Include(client => client.AllowedScopes)
            .Include(client => client.ClientSecrets)
            .Include(client => client.Claims)
            .Include(client => client.IdentityProviderRestrictions)
            .Include(client => client.Properties)
            .AsQueryable();

        if (asNoTracking)
            query = query.AsNoTracking();

        return await query.FirstOrDefaultAsync(client => client.ClientId == clientId, cancellationToken);
    }

    private async Task<string?> ValidateClientAsync(
        Duende.IdentityServer.Models.Client proposed,
        CancellationToken cancellationToken)
    {
        var validationContext = new ClientConfigurationValidationContext(proposed);
        await clientConfigurationValidator.ValidateAsync(validationContext, cancellationToken);
        return validationContext.IsValid
            ? null
            : validationContext.ErrorMessage ?? "Invalid client configuration.";
    }

    private static void ReplaceCollection<TValue, TEntity>(
        ICollection<TEntity> target,
        IEnumerable<TValue> values,
        Func<TValue, TEntity> create)
    {
        target.Clear();
        foreach (TValue value in values) target.Add(create(value));
    }
}
