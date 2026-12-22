using FieldSales.Ordering.Contracts;

namespace FieldSales.Tablet.Core;

/// <summary>Precedence rules for determining an order's <see cref="OrderStanding"/> across tablet stores and screens.</summary>
internal static class OrderStandingRules
{
    // Sent outranks everything; among unsent items a claim outranks rejection and local state because the server may hold that body.
    internal static OrderStanding Resolve(bool sent, bool claimed, bool rejected, OrderState? state) =>
        sent ? OrderStanding.Sent
        : claimed ? OrderStanding.Sending
        : rejected ? OrderStanding.NeedsAttention
        : state switch
        {
            OrderState.InProgress => OrderStanding.InProgress,
            OrderState.ReadyToSend => OrderStanding.ReadyToSend,
            _ => OrderStanding.Unreadable
        };
}
