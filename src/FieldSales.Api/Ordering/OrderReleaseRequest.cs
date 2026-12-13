using System.Text.Json;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Ordering;

/// <summary>Where a release to the warehouse stands.</summary>
public enum OrderReleaseStatus { Pending, Confirmed, Rejected }

/// <summary>An accepted order's release to the warehouse, saved in the same transaction that accepts it so it can't be
/// lost (T-7.1.1). Its body is fixed when it is created: every attempt sends the same id and the same body.</summary>
/// <remarks>The order stays Accepted whatever happens here. A transient failure is retried after 1, 5 and 15 minutes and
/// then hourly; a refusal waits for Operations to correct the cause and send it again (replay) under the same id.</remarks>
public sealed class OrderReleaseRequest
{
    public const int MaximumFailureLength = 1000;
    public const int MaximumReferenceLength = 100;

    private OrderReleaseRequest() { }

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string Body { get; private set; } = "";
    public DateTimeOffset CreatedUtc { get; private set; }
    public OrderReleaseStatus Status { get; private set; }
    /// <summary>Attempts since the release was created or last replayed; the retry delay grows with it.</summary>
    public int Attempts { get; private set; }
    public DateTimeOffset NextAttemptUtc { get; private set; }
    public DateTimeOffset? LastAttemptUtc { get; private set; }
    public string? LastFailure { get; private set; }
    public DateTimeOffset? ConfirmedUtc { get; private set; }
    public string? WarehouseReference { get; private set; }
    public DateTimeOffset? RejectedUtc { get; private set; }

    /// <summary>The order exactly as the rep sent it, checked to be <paramref name="order"/> with at least one line.</summary>
    public static TabletOrder Captured(ReceivedOrder order, string receivedBody)
    {
        TabletOrder captured = JsonSerializer.Deserialize(receivedBody, OrderJsonContext.Default.TabletOrder)
            ?? throw new InvalidOperationException($"Order {order.Id} has no readable received body.");
        if (captured.Id != order.Id || captured.Lines is not { Count: > 0 })
            throw new InvalidOperationException($"Order {order.Id}'s received body doesn't describe it.");
        return captured;
    }

    /// <summary>The release of an accepted order's <paramref name="lines"/>, as captured: every line except those removed when it
    /// was accepted (T-8.4.1). An order with no line left to supply has no release.</summary>
    public static OrderReleaseRequest For(ReceivedOrder order, IReadOnlyList<OrderLine> lines)
    {
        if (order.Status != OrderLifecycleStatus.Accepted || order.AcceptedUtc is not { } acceptedUtc)
            throw new InvalidOperationException("Only an accepted order is released to the warehouse.");
        if (lines is not { Count: > 0 })
            throw new InvalidOperationException($"Order {order.Id} has no line left to release.");

        Guid releaseId = Guid.NewGuid();
        WarehouseRelease release = new(releaseId, order.Id, order.LocationId, order.OrderedById, order.TakenOn,
            [.. lines.Select(line => new WarehouseReleaseLine(line.Id, line.ProductId, line.ProductCode, line.Quantity, line.Unit))]);
        return new()
        {
            Id = releaseId, OrderId = order.Id, Body = JsonSerializer.Serialize(release, WarehouseJsonContext.Default.WarehouseRelease),
            CreatedUtc = acceptedUtc, Status = OrderReleaseStatus.Pending, NextAttemptUtc = acceptedUtc
        };
    }

    /// <summary>How long to wait after the given number of failed attempts in a row: 1, 5 and 15 minutes, then hourly.</summary>
    public static TimeSpan RetryDelay(int failedAttempts) => failedAttempts switch
    {
        <= 1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(5),
        3 => TimeSpan.FromMinutes(15),
        _ => TimeSpan.FromHours(1)
    };

    /// <summary>Records how one attempt to send this release ended, and returns its line in the release log.</summary>
    public OrderReleaseLogEntry Record(WarehouseSendResult result, DateTimeOffset attemptedUtc)
    {
        if (Status != OrderReleaseStatus.Pending)
            throw new InvalidOperationException($"Release {Id} is {Status}; only a Pending release is sent.");
        DateTimeOffset at = attemptedUtc.ToUniversalTime();
        Attempts++;
        LastAttemptUtc = at;
        switch (result.Outcome)
        {
            case WarehouseSendOutcome.Confirmed:
                Status = OrderReleaseStatus.Confirmed;
                ConfirmedUtc = at;
                WarehouseReference = result.WarehouseReference;
                LastFailure = null;
                return OrderReleaseLogEntry.Of(Id, at, OrderReleaseLogKind.Confirmed, result.WarehouseReference);
            case WarehouseSendOutcome.Transient:
                LastFailure = Shorten(result.Failure);
                NextAttemptUtc = at + RetryDelay(Attempts);
                return OrderReleaseLogEntry.Of(Id, at, OrderReleaseLogKind.Failed, LastFailure);
            default:
                Status = OrderReleaseStatus.Rejected;
                RejectedUtc = at;
                LastFailure = Shorten(result.Failure);
                return OrderReleaseLogEntry.Of(Id, at, OrderReleaseLogKind.Rejected, LastFailure);
        }
    }

    /// <summary>Sends a refused release again, under the same id and body, once Operations has corrected the cause.</summary>
    public OrderReleaseLogEntry Replay(DateTimeOffset replayedUtc, string actor)
    {
        if (Status != OrderReleaseStatus.Rejected)
            throw new InvalidOperationException($"Release {Id} is {Status}; only a refused release is sent again.");
        DateTimeOffset at = replayedUtc.ToUniversalTime();
        Status = OrderReleaseStatus.Pending;
        RejectedUtc = null;
        Attempts = 0;
        NextAttemptUtc = at;
        return OrderReleaseLogEntry.Of(Id, at, OrderReleaseLogKind.Replayed, null, actor);
    }

    private static string? Shorten(string? failure) =>
        failure is { Length: > MaximumFailureLength } ? failure[..MaximumFailureLength] : failure;
}

public enum OrderReleaseLogKind { Confirmed, Failed, Rejected, Replayed }

/// <summary>One thing that happened to a release: an attempt's outcome, or a replay and who asked for it. Kept for audit;
/// the database refuses to change or remove an entry.</summary>
public sealed class OrderReleaseLogEntry
{
    private OrderReleaseLogEntry() { }

    public long Id { get; private set; }
    public Guid ReleaseId { get; private set; }
    public DateTimeOffset OccurredUtc { get; private set; }
    public OrderReleaseLogKind Kind { get; private set; }
    /// <summary>The warehouse reference of a confirmation, or what went wrong.</summary>
    public string? Detail { get; private set; }
    /// <summary>Who replayed the release; empty for the sender's own attempts.</summary>
    public string? Actor { get; private set; }

    internal static OrderReleaseLogEntry Of(Guid releaseId, DateTimeOffset occurredUtc, OrderReleaseLogKind kind, string? detail,
        string? actor = null) => new()
    {
        ReleaseId = releaseId, OccurredUtc = occurredUtc, Kind = kind, Detail = detail, Actor = actor
    };
}
