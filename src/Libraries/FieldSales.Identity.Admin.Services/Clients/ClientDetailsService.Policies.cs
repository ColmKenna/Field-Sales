using System.Globalization;
using Client = Duende.IdentityServer.EntityFramework.Entities.Client;

namespace FieldSales.Identity.Services.Clients;

public sealed partial class ClientDetailsService
{
    private static bool IsInteractiveClient(Client entity)
    {
        var grantTypes = entity.AllowedGrantTypes.Select(g => g.GrantType).ToList();
        if (grantTypes.Count == 0)
            return true;

        return grantTypes.Any(g => g != GrantTypeClientCredentials);
    }

    private readonly record struct PresetExpectation(
        bool RequirePkce,
        bool RequireClientSecret,
        string[] GrantTypes);

    private static (bool HasDrifted, string? DriftDetails) EvaluatePresetDrift(Client entity,
        List<string> currentGrantTypes)
    {
        string? preset = entity.Properties.FirstOrDefault(p => p.Key == ClientCreateService.PresetPropertyKey)?.Value;
        if (string.IsNullOrWhiteSpace(preset))
            return (false, null);

        PresetExpectation expected = GetPresetExpectation(preset);
        List<string> mismatches = CollectPresetMismatches(entity, preset, currentGrantTypes, expected);

        return mismatches.Count > 0
            ? (true, string.Join("; ", mismatches))
            : (false, null);
    }

    private static PresetExpectation GetPresetExpectation(string preset) => preset switch
    {
        "m2m" => new(false, true, [GrantTypeClientCredentials]),
        "spa-nobff" => new(true, false, [GrantTypeAuthorizationCode]),
        _ => new(true, true, [GrantTypeAuthorizationCode])
    };

    private static List<string> CollectPresetMismatches(
        Client entity,
        string preset,
        List<string> currentGrantTypes,
        PresetExpectation expected)
    {
        var mismatches = new List<string>();
        if (entity.RequirePkce != expected.RequirePkce)
            mismatches.Add(FormatRequirementMismatch(
                "PKCE", entity.RequirePkce, expected.RequirePkce, preset, "required", "optional"));

        if (entity.RequireClientSecret != expected.RequireClientSecret)
            mismatches.Add(FormatRequirementMismatch(
                "Client secret", entity.RequireClientSecret, expected.RequireClientSecret, preset, "required", "not required"));

        if (!currentGrantTypes.SequenceEqual(expected.GrantTypes, StringComparer.Ordinal))
            mismatches.Add(
                $"Grant types are [{string.Join(", ", currentGrantTypes)}], preset '{preset}' expects [{string.Join(", ", expected.GrantTypes)}]");

        return mismatches;
    }

    private static string FormatRequirementMismatch(
        string setting,
        bool actual,
        bool expected,
        string preset,
        string trueLabel,
        string falseLabel) =>
        $"{setting} is {(actual ? trueLabel : falseLabel)}, preset '{preset}' expects {(expected ? trueLabel : falseLabel)}";

    private static (bool CanDelete, string? BlockReason) EvaluateDeleteEligibility(Client entity, DateTimeOffset utcNow)
    {
        if (entity.Enabled)
            return (false, "Client must be disabled before it can be deleted.");

        string? disabledAtValue = entity.Properties.FirstOrDefault(p => p.Key == DisabledAtPropertyKey)?.Value;
        if (!DateTime.TryParse(disabledAtValue, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind,
                out DateTime disabledAt))
            return (false,
                $"Client must be disabled for at least {MinimumDisabledDaysBeforeDelete} days before it can be deleted.");

        double daysDisabled = (utcNow.UtcDateTime - disabledAt.ToUniversalTime()).TotalDays;
        if (daysDisabled < MinimumDisabledDaysBeforeDelete)
            return DenyRetentionPeriodBlocked(daysDisabled);

        return (true, null);
    }

    private static (bool CanDelete, string? BlockReason) DenyRetentionPeriodBlocked(double daysDisabled)
    {
        int daysRemaining = MinimumDisabledDaysBeforeDelete - (int)Math.Floor(daysDisabled);
        return (false,
            $"Client has been disabled for {(int)Math.Floor(daysDisabled)} day(s). It can be deleted in {daysRemaining} more day(s) (90-day retention rule).");
    }

    private static string DeriveClientType(Client entity)
    {
        string? grantType = entity.AllowedGrantTypes.Select(g => g.GrantType).FirstOrDefault();

        return grantType switch
        {
            null => "SPA with BFF",
            GrantTypeAuthorizationCode => "SPA with BFF",
            GrantTypeClientCredentials => "Machine to Machine",
            GrantTypeHybrid => "Hybrid App",
            GrantTypeImplicit => "Implicit App",
            GrantTypeDeviceCode => "Device App",
            _ => Prettify(grantType)
        };
    }

    private static string Prettify(string grantType)
    {
        string[] words = grantType.Replace('_', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" ", words.Select(w => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(w)));
    }
}