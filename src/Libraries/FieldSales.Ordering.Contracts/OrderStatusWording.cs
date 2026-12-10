namespace FieldSales.Ordering.Contracts;

/// <summary>An order's status as the rep and the customer read it (T-7.2.1, H2.9), for the tablet and self-service status views
/// (T-7.5.1). It takes no hold note: head office's note stays internal, so a held order reads only "On hold — we'll be in touch".
/// A rejected order reads with the reason head office gave, which concerns the order itself (BR-NEW-006).</summary>
public static class OrderStatusWording
{
    public const string OnHold = "On hold — we'll be in touch";

    public static string ForRepAndCustomer(string status, string? rejectionReason = null) => status switch
    {
        OrderViewContract.Pending => OrderViewContract.Pending,
        OrderViewContract.Accepted => OrderViewContract.Accepted,
        OrderViewContract.Held => OnHold,
        OrderViewContract.Rejected => string.IsNullOrWhiteSpace(rejectionReason) ? "Rejected" : $"Rejected — {rejectionReason.Trim()}",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Not an order status.")
    };
}