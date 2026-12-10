namespace FieldSales.Ordering.Contracts;

/// <summary>Head office's view of releases to the warehouse that aren't confirmed yet (T-7.1.1): those waiting to be sent or
/// retried, and those the warehouse refused, which Operations can send again under the same release id.</summary>
public static class OrderReleaseContract
{
    public const string ReleasesPath = "/ordering/releases";
    public const string Pending = "Pending";
    public const string Rejected = "Rejected";

    /// <summary>The most releases one list returns; refused releases come first.</summary>
    public const int ListLimit = 200;

    public static string ReplayPath(Guid releaseId) => $"{ReleasesPath}/{releaseId}/replay";
}

/// <summary>One unconfirmed release: <see cref="Status"/> is <see cref="OrderReleaseContract.Pending"/> or
/// <see cref="OrderReleaseContract.Rejected"/>.</summary>
public sealed record OrderReleaseListItem(Guid ReleaseId, Guid OrderId, string Status, DateTimeOffset CreatedUtc, int Attempts,
    DateTimeOffset? LastAttemptUtc, DateTimeOffset NextAttemptUtc, string? LastFailure);
