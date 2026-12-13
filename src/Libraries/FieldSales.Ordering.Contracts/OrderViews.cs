namespace FieldSales.Ordering.Contracts;

/// <summary>Head office's read-only views of orders (T-7.1.2): the H-31 order list and the H-02 order record. Nothing in
/// either view changes an order.</summary>
public static class OrderViewContract
{
    public const string OrdersPath = "/ordering/orders";
    public const string Pending = "Pending";
    public const string Accepted = "Accepted";
    public const string Held = "Held";
    public const string Rejected = "Rejected";
    public const string All = "All";

    /// <summary>Head office's hand decisions on an order before its cut-off (T-7.2.1, H2.9).</summary>
    public const string Hold = "Hold";
    public const string Reject = "Reject";
    public const string Release = "Release";

    /// <summary>The most orders one list page returns.</summary>
    public const int PageSize = 50;

    /// <summary>The longest search text the list accepts.</summary>
    public const int MaximumSearchLength = 100;

    /// <summary>The reference head office reads and searches an order by until orders are numbered (WI-069 D1): "O-" and
    /// the first eight characters of its id.</summary>
    public static string Reference(Guid orderId) => "O-" + orderId.ToString("N")[..8].ToUpperInvariant();

    /// <summary>H-06: every Held order, oldest hold first (T-7.2.2).</summary>
    public const string HeldPath = OrdersPath + "/held";

    public static string HeldPagePath(int page) => page <= 1 ? HeldPath : $"{HeldPath}?page={page}";

    public static string OrderPath(Guid orderId) => $"{OrdersPath}/{orderId}";
    public static string HoldPath(Guid orderId) => $"{OrderPath(orderId)}/hold";
    public static string RejectPath(Guid orderId) => $"{OrderPath(orderId)}/reject";
    public static string ReleasePath(Guid orderId) => $"{OrderPath(orderId)}/release";

    /// <summary>Recording what the warehouse sent (T-7.3.1, H-03): the form's data, and where a despatch is posted.</summary>
    public const string Despatch = "Despatch";
    public static string DespatchFormPath(Guid orderId) => $"{OrderPath(orderId)}/despatch";
    public static string DespatchesPath(Guid orderId) => $"{OrderPath(orderId)}/despatches";

    /// <summary>How much of an Accepted order has gone (T-7.3.1): nothing yet, some of it, or every line in full.</summary>
    public const string NotSent = "NotSent";
    public const string PartlySent = "PartlySent";
    public const string AllSent = "AllSent";
}

/// <summary>A quantity of a line the warehouse sent on one day, in the line's unit.</summary>
public sealed record OrderLineSent(DateOnly On, decimal Quantity);

/// <summary>One line on H-03: as ordered, what has been sent against it in date order, and what is still outstanding.</summary>
public sealed record DespatchFormLine(Guid LineId, string ProductCode, string ProductName, decimal Ordered, string Unit,
    IReadOnlyList<OrderLineSent> Sent, decimal Outstanding);

/// <summary>What H-03 needs to record a despatch: the order, whether it can take one now (it is Accepted), the business day
/// today, which the date defaults to, the day it was accepted, the earliest date allowed, and its lines still to supply. A line
/// removed at acceptance isn't one (T-8.4.1).</summary>
public sealed record DespatchForm(Guid Id, string Reference, string Location, string Status, string? Fulfilment, DateOnly Today,
    DateOnly? AcceptedOn, IReadOnlyList<DespatchFormLine> Lines);

/// <summary>A despatch to record: the day the warehouse sent it and the quantity sent for each line, in the line's unit. A line
/// sending nothing may be left out or given 0. Problems come back keyed by "despatchedOn", "lines" or the line's id.</summary>
public sealed record DespatchRequest(DateOnly? DespatchedOn, IReadOnlyList<DespatchRequestLine>? Lines);

public sealed record DespatchRequestLine(Guid LineId, decimal Quantity);

/// <summary>Hold a Pending order with a note that stays internal to head office.</summary>
public sealed record OrderHoldRequest(string? Note);

/// <summary>Reject a Pending or Held order with a reason the rep and customer see.</summary>
public sealed record OrderRejectRequest(string? Reason);

/// <summary>A hand decision on an order as head office reads it: its note or reason, who made it and when.</summary>
public sealed record OrderDecisionRecord(string Text, string By, DateTimeOffset AtUtc);

/// <summary>One order in the list. <see cref="Status"/> is Pending, Accepted, Held or Rejected; a Pending order is accepted at
/// <see cref="DueUtc"/>, when it has one.</summary>
public sealed record OrderListItem(Guid Id, string Reference, string Location, string Rep, string Status, DateTimeOffset? DueUtc,
    decimal Value);

/// <summary>A choice for a list filter: the value sent back and the name shown.</summary>
public sealed record OrderListChoice(string Value, string Name);

/// <summary>One page of the order list for a business day. <see cref="Matching"/> counts every order the filters match;
/// <see cref="DayOrders"/> and <see cref="DayPending"/> count the day's orders under every filter except status.
/// <see cref="CutOff"/> is the day's cut-off in the business time zone, if it has one. The choices list the Locations and
/// reps with orders that day. <see cref="Today"/> is the business day now, so the footer can say "today".
/// <see cref="DayHeld"/> counts the day's Held orders under the same filters (T-7.2.1).</summary>
public sealed record OrderListPage(DateOnly Date, DateOnly Today, string Status, int Page, int Matching, IReadOnlyList<OrderListItem> Orders,
    int DayOrders, int DayPending, TimeOnly? CutOff, IReadOnlyList<OrderListChoice> Locations, IReadOnlyList<OrderListChoice> Reps,
    int DayHeld = 0);

/// <summary>One held order on H-06: its reference, Location, the internal hold note and when it was held.</summary>
public sealed record HeldOrderItem(Guid Id, string Reference, string Location, string Note, DateTimeOffset HeldUtc);

/// <summary>One page of every Held order, oldest hold first (T-7.2.2). <see cref="Total"/> counts all of them, for H-06's
/// heading and H-01's "2 orders on hold" line. <see cref="NowUtc"/> is the API's time, so "held 2d 3h" agrees with the
/// hold times.</summary>
public sealed record HeldOrderList(int Page, int Total, IReadOnlyList<HeldOrderItem> Orders, DateTimeOffset NowUtc);

/// <summary>A line as captured: quantity in <see cref="Unit"/> at <see cref="Price"/>, which came from
/// <see cref="PriceLabel"/>.</summary>
/// <remarks>Once the order is Accepted, <see cref="Sent"/> lists what the warehouse has sent against the line in date order and
/// <see cref="Outstanding"/> what is left (T-7.3.1); both are empty before then. <see cref="RemovedReason"/> says, in words, why a
/// line was removed at acceptance ("no longer available", T-8.4.1); such a line has no despatch figures, and its
/// <see cref="Amount"/> counts only in the captured total.</remarks>
public sealed record OrderRecordLine(string ProductCode, string ProductName, decimal Quantity, string Unit, decimal Price,
    string PriceLabel, decimal Amount, IReadOnlyList<OrderLineSent>? Sent = null, decimal? Outstanding = null,
    string? RemovedReason = null);

/// <summary>An order as head office reads it on H-02: who captured it and when, what happened to it, its notes as sentences,
/// its lines as captured and both totals. <see cref="TotalAccepted"/> is empty until the order is accepted, and leaves out any line
/// removed at acceptance (T-8.4.1). <see cref="Hold"/> and <see cref="Rejection"/> are head office's hand decisions, kept once
/// made; <see cref="Actions"/> names the decisions the order's status allows now (T-7.2.1). <see cref="Fulfilment"/> says how
/// much of an Accepted order has gone (T-7.3.1), and is empty for any other.</summary>
public sealed record OrderRecord(Guid Id, string Reference, string Location, string CapturedBy, DateOnly TakenOn,
    DateTimeOffset ReceivedUtc, string Status, DateTimeOffset? DueUtc, DateTimeOffset? AcceptedUtc, IReadOnlyList<string> Notes,
    IReadOnlyList<OrderRecordLine> Lines, decimal TotalAsCaptured, decimal? TotalAccepted, OrderDecisionRecord? Hold = null,
    OrderDecisionRecord? Rejection = null, IReadOnlyList<string>? Actions = null, string? Fulfilment = null);
