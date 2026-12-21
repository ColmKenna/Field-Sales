using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Ordering;

/// <summary>Order annotation settings, from the <c>OrderAnnotations</c> configuration section (T-7.4.1).</summary>
public sealed class OrderAnnotationOptions
{
    public const string Section = "OrderAnnotations";

    /// <summary>How many of a Location's first accepted orders are annotated "New location" (3 as shipped; 0 turns it off).</summary>
    [Range(0, 100)]
    public int NewLocationOrders { get; set; } = 3;
}

/// <summary>Annotates a Location's first few orders, "New location — 2nd order" (HO-US-002 S2, BR-NEW-001). The number counts the
/// Location's orders already Accepted, plus this one; Pending, Held and Rejected orders don't count (WI-073 Q1, Q2).</summary>
public sealed class NewLocationAnnotator(OrderingDbContext db, IOptions<OrderAnnotationOptions> options) : IBatchOrderAnnotator
{
    public const string Kind = "NewLocation";

    public async Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct)
    {
        int limit = options.Value.NewLocationOrders;
        if (limit == 0) return [];
        Guid id = order.Order.Id, location = order.Order.LocationId;
        int accepted = await db.Orders.AsNoTracking()
            .Where(item => item.LocationId == location && item.Status == OrderLifecycleStatus.Accepted && item.Id != id)
            .Take(limit)
            .CountAsync(ct);
        return Note(accepted + 1, limit) is { } note ? [note] : [];
    }

    public async Task<IOrderAnnotationBatch> PrepareBatchAsync(IReadOnlyList<OrderAnnotationContext> orders, CancellationToken ct)
    {
        int limit = options.Value.NewLocationOrders;
        if (limit == 0 || orders.Count == 0) return EmptyBatch.Instance;

        Guid[] orderIds = [.. orders.Select(order => order.Order.Id)];
        Dictionary<Guid, int> acceptedByLocation = await db.Orders.AsNoTracking()
            .Where(item => orderIds.Contains(item.Id))
            .Select(item => item.LocationId)
            .Distinct()
            .Select(location => new
            {
                LocationId = location,
                Accepted = db.Orders.AsNoTracking()
                    .Where(item => item.LocationId == location && item.Status == OrderLifecycleStatus.Accepted)
                    .Take(limit)
                    .Count()
            })
            .ToDictionaryAsync(item => item.LocationId, item => item.Accepted, ct);

        return new PrefetchedBatch(acceptedByLocation, limit);
    }

    /// <summary>The note for a Location's <paramref name="number"/>th accepted order, or none once it is past
    /// <paramref name="limit"/>.</summary>
    public static OrderNote? Note(int number, int limit) =>
        number >= 1 && number <= limit ? new OrderNote(Kind, OrderAnnotationRank.NewLocation, $"New location — {Ordinal(number)} order") : null;

    private static string Ordinal(int number) => (number % 100) switch
    {
        11 or 12 or 13 => $"{number}th",
        _ => (number % 10) switch { 1 => $"{number}st", 2 => $"{number}nd", 3 => $"{number}rd", _ => $"{number}th" }
    };

    private sealed class EmptyBatch : IOrderAnnotationBatch
    {
        public static EmptyBatch Instance { get; } = new();
        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OrderNote>>([]);
    }

    private sealed class PrefetchedBatch(Dictionary<Guid, int> acceptedByLocation, int limit) : IOrderAnnotationBatch
    {
        public Task<IReadOnlyList<OrderNote>> AnnotateAsync(OrderAnnotationContext order, CancellationToken ct)
        {
            int accepted = acceptedByLocation.GetValueOrDefault(order.Order.LocationId);
            return Task.FromResult<IReadOnlyList<OrderNote>>(Note(accepted + 1, limit) is { } note ? [note] : []);
        }

        public void OnAccepted(OrderAnnotationContext order)
        {
            Guid location = order.Order.LocationId;
            acceptedByLocation[location] = acceptedByLocation.GetValueOrDefault(location) + 1;
        }
    }
}
