using FieldSales.StaffAccess;

namespace FieldSales.Api;

/// <summary>Staff display names for subjects stored on records (order reps and deciders, WI-076's availability changer).</summary>
internal static partial class StaffNames
{
    /// <summary>Each person's display name from the staff directory, read with the caller's token; someone the directory doesn't
    /// know reads as their subject. Empty when the directory can't be read.</summary>
    public static async Task<IReadOnlyDictionary<string, string>?> ReadAsync(HttpContext http, IStaffDirectory staff,
        string[] subjects, ILogger logger, CancellationToken cancellationToken)
    {
        string[] valid = [.. subjects.Where(StaffDirectoryContract.ValidSubject).Distinct(StringComparer.Ordinal)];
        Dictionary<string, string> names = new(StringComparer.Ordinal);
        if (valid.Length == 0) return names;
        string authorization = http.Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            foreach (string[] batch in valid.Chunk(StaffDirectoryContract.MaximumSubjects))
                foreach (var entry in StaffDirectoryContract.Validate(
                             await staff.LookupAsync(authorization["Bearer ".Length..].Trim(), batch, cancellationToken)).Values)
                    names[entry.Subject] = entry.DisplayName;
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested) // A timeout is an outage.
        {
            LogStaffNamesUnavailable(logger, exception);
            return null;
        }
        foreach (string subject in valid) names.TryAdd(subject, subject);
        return names;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Staff names could not be read from the staff directory.")]
    private static partial void LogStaffNamesUnavailable(ILogger logger, Exception exception);
}
