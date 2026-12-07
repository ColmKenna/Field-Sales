using System.Text.Json;
using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Ordering;

/// <summary>Where a release to the warehouse stands.</summary>
public enum OrderReleaseStatus { Pending, Confirmed, Rejected }

/// <summary>An accepted order's release to the warehouse, saved in the same transaction that accepts it so it can't be
/// lost (T-7.1.1). Its body is fixed when it is created: every attempt sends the same id and the same body.</summary>
public sealed class OrderReleaseRequest
{
    private OrderReleaseRequest() { }

    public Guid Id { get; private set; }
    public Guid OrderId { get; private set; }
    public string Body { get; private set; } = "";
    public DateTimeOffset CreatedUtc { get; private set; }
    public OrderReleaseStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public DateTimeOffset NextAttemptUtc { get; private set; }

    /// <summary>The release of a whole accepted order, built from the order exactly as it was received.</summary>
    public static OrderReleaseRequest For(ReceivedOrder order, string receivedBody)
    {
        if (order.Status != OrderLifecycleStatus.Accepted || order.AcceptedUtc is not { } acceptedUtc)
            throw new InvalidOperationException("Only an accepted order is released to the warehouse.");
        TabletOrder captured = JsonSerializer.Deserialize(receivedBody, OrderJsonContext.Default.TabletOrder)
            ?? throw new InvalidOperationException($"Order {order.Id} has no readable received body.");
        if (captured.Id != order.Id || captured.Lines is not { Count: > 0 })
            throw new InvalidOperationException($"Order {order.Id}'s received body doesn't describe it.");

        Guid releaseId = Guid.NewGuid();
        WarehouseRelease release = new(releaseId, order.Id, order.LocationId, order.OrderedById, order.TakenOn,
            [.. captured.Lines.Select(line => new WarehouseReleaseLine(line.Id, line.ProductId, line.ProductCode, line.Quantity, line.Unit))]);
        return new()
        {
            Id = releaseId, OrderId = order.Id, Body = JsonSerializer.Serialize(release, WarehouseJsonContext.Default.WarehouseRelease),
            CreatedUtc = acceptedUtc, Status = OrderReleaseStatus.Pending, NextAttemptUtc = acceptedUtc
        };
    }
}
