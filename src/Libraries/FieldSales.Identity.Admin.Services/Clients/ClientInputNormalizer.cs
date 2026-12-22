using FieldSales.Identity.Services.Validation;

namespace FieldSales.Identity.Services.Clients;

internal static class ClientInputNormalizer
{
    public static List<string> TrimmedDistinct(IEnumerable<string>? values) =>
        values?
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToList() ?? [];

    public static string? FirstInvalidHttpOrHttpsUri(IReadOnlyList<string> uris, int maxLength) =>
        uris.FirstOrDefault(uri => !UriValidationHelper.IsValidHttpOrHttpsUri(uri, maxLength));

    public static bool TryNormalizeCorsOrigins(
        IEnumerable<string>? raw,
        out List<string> origins,
        out string? invalidOrigin)
    {
        origins = [];
        invalidOrigin = null;

        if (raw is null)
            return true;

        foreach (string value in raw)
        {
            if (string.IsNullOrWhiteSpace(value))
                continue;

            string origin = value.Trim();
            if (!UriValidationHelper.TryNormalizeCorsOrigin(origin, ValidationConstants.MaxClientCorsOriginLength,
                    out string normalizedOrigin))
            {
                invalidOrigin = origin;
                return false;
            }

            if (!origins.Contains(normalizedOrigin, StringComparer.OrdinalIgnoreCase))
                origins.Add(normalizedOrigin);
        }

        return true;
    }
}
