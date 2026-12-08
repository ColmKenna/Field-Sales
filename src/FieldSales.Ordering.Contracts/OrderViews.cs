namespace FieldSales.Ordering.Contracts;

/// <summary>Head office's read-only views of orders (T-7.1.2): the H-31 order list and the H-02 order record. Nothing in
/// either view changes an order.</summary>
public static class OrderViewContract
{
    public const string OrdersPath = "/ordering/orders";
    public const string Pending = "Pending";
    public const string Accepted = "Accepted";
    public const string All = "All";

    /// <summary>The most orders one list page returns.</summary>
    public const int PageSize = 50;

    /// <summary>The longest search text the list accepts.</summary>
    public const int MaximumSearchLength = 100;

    /// <summary>The reference head office reads and searches an order by until orders are numbered (WI-069 D1): "O-" and
    /// the first eight characters of its id.</summary>
    public static string Reference(Guid orderId) => "O-" + orderId.ToString("N")[..8].ToUpperInvariant();

    public static string OrderPath(Guid orderId) => $"{OrdersPath}/{orderId}";
}

/// <summary>One order in the list. <see cref="Status"/> is <see cref="OrderViewContract.Pending"/> or
/// <see cref="OrderViewContract.Accepted"/>; a Pending order is accepted at <see cref="DueUtc"/>, when it has one.</summary>
public sealed record OrderListItem(Guid Id, string Reference, string Location, string Rep, string Status, DateTimeOffset? DueUtc,
    decimal Value);

/// <summary>A choice for a list filter: the value sent back and the name shown.</summary>
public sealed record OrderListChoice(string Value, string Name);

/// <summary>One page of the order list for a business day. <see cref="Matching"/> counts every order the filters match;
/// <see cref="DayOrders"/> and <see cref="DayPending"/> count the day's orders under every filter except status.
/// <see cref="CutOff"/> is the day's cut-off in the business time zone, if it has one. The choices list the Locations and
/// reps with orders that day. <see cref="Today"/> is the business day now, so the footer can say "today".</summary>
public sealed record OrderListPage(DateOnly Date, DateOnly Today, string Status, int Page, int Matching, IReadOnlyList<OrderListItem> Orders,
    int DayOrders, int DayPending, TimeOnly? CutOff, IReadOnlyList<OrderListChoice> Locations, IReadOnlyList<OrderListChoice> Reps);

/// <summary>A line as captured: quantity in <see cref="Unit"/> at <see cref="Price"/>, which came from
/// <see cref="PriceLabel"/>.</summary>
public sealed record OrderRecordLine(string ProductCode, string ProductName, decimal Quantity, string Unit, decimal Price,
    string PriceLabel, decimal Amount);

/// <summary>An order as head office reads it on H-02: who captured it and when, what happened to it, its notes as sentences,
/// its lines as captured and both totals. <see cref="TotalAccepted"/> is empty until the order is accepted.</summary>
public sealed record OrderRecord(Guid Id, string Reference, string Location, string CapturedBy, DateOnly TakenOn,
    DateTimeOffset ReceivedUtc, string Status, DateTimeOffset? DueUtc, DateTimeOffset? AcceptedUtc, IReadOnlyList<string> Notes,
    IReadOnlyList<OrderRecordLine> Lines, decimal TotalAsCaptured, decimal? TotalAccepted);
