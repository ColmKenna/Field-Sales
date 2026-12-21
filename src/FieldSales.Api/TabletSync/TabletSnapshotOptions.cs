using System.ComponentModel.DataAnnotations;

namespace FieldSales.Api.TabletSync;

/// <summary>Settings for the rep's Morning Snapshot, from the <c>TabletSnapshot</c> configuration section.</summary>
/// <remarks>Configuration only, until MI-12 decides where settings are kept and who changes them (WI-049 D2).</remarks>
public sealed class TabletSnapshotOptions
{
    public const string Section = "TabletSnapshot";

    /// <summary>How many of a Location's most recent Accepted Orders feed its Suggested List (T-5.4.1). Default 3.</summary>
    [Range(1, 10)]
    public int SuggestedListOrderCount { get; set; } = 3;

    /// <summary>How many days back the rep's own orders carry their status to the tablet (T-7.5.1, WI-075 D1). Default 30.</summary>
    [Range(1, 365)]
    public int SentOrderDays { get; set; } = 30;

    /// <summary>How many days a served snapshot is kept to judge work captured against it (upload snapshot check). Work
    /// naming a snapshot older than this is judged against one built for the rep when it arrives. Default 30.</summary>
    [Range(1, 365)]
    public int ServedSnapshotDays { get; set; } = 30;

    /// <summary>Maximum total weighted item count held in the in-memory served snapshot view cache. Default 200,000.</summary>
    [Range(1, 10_000_000)]
    public long ServedSnapshotCacheSizeLimit { get; set; } = 200_000;

    /// <summary>Sliding expiration window in minutes for cached served snapshot views. Default 120 (2 hours).</summary>
    [Range(1, 1440)]
    public int ServedSnapshotCacheSlidingMinutes { get; set; } = 120;

    /// <summary>Absolute expiration window in hours for cached served snapshot views. Default 24.</summary>
    [Range(1, 720)]
    public int ServedSnapshotCacheAbsoluteHours { get; set; } = 24;
}
