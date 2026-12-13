using FieldSales.Ordering.Contracts;

namespace FieldSales.Api.Ordering;

/// <summary>Who reported a despatch. Head office types it from the warehouse's report today; a warehouse feed would add its own
/// value here and record despatches through the same rules, without changing the model (T-7.3.1, "feed-ready").</summary>
public enum OrderDespatchSource { HeadOffice }

/// <summary>How much of an Accepted order has gone: nothing yet, some of it, or every line still to supply in full. Derived from
/// the order's despatches, never stored.</summary>
public enum OrderFulfilmentState { NotSent, PartlySent, AllSent }

/// <summary>What the warehouse sent against an order on one day: a dated record of quantities per line (T-7.3.1). An order may
/// have several. Despatches are only ever added: the database refuses to change or remove one, so a line's history is never
/// overwritten.</summary>
/// <remarks>Each order numbers its despatches from 1 and the order and number together are the key, so two people recording
/// against the same order at once can't both save: the second save fails and reads the order again. That is what keeps a
/// line's outstanding quantity from going below zero.</remarks>
public sealed class OrderDespatch
{
    public const int FirstNumber = 1;

    private OrderDespatch() { }

    public Guid OrderId { get; private set; }
    public int Number { get; private set; }
    /// <summary>The day the warehouse sent it, as its report says; on or before the day it was recorded.</summary>
    public DateOnly DespatchedOn { get; private set; }
    public DateTimeOffset RecordedUtc { get; private set; }
    public OrderDespatchSource Source { get; private set; }
    /// <summary>The Head Office User who recorded it.</summary>
    public string? RecordedBy { get; private set; }
    public List<OrderDespatchLine> Lines { get; private set; } = [];

    internal static OrderDespatch Create(Guid orderId, int number, DateOnly despatchedOn, DateTimeOffset recordedUtc,
        OrderDespatchSource source, string recordedBy, IEnumerable<(Guid LineId, decimal Quantity)> lines) => new()
    {
        OrderId = orderId, Number = number, DespatchedOn = despatchedOn, RecordedUtc = recordedUtc.ToUniversalTime(),
        Source = source, RecordedBy = recordedBy,
        Lines = [.. lines.Select(line => new OrderDespatchLine(orderId, number, line.LineId, line.Quantity))]
    };
}

/// <summary>The quantity of one order line a despatch sent, in the line's unit. Always more than zero: a line nothing was sent
/// for is left out.</summary>
public sealed class OrderDespatchLine
{
    private OrderDespatchLine() { }

    internal OrderDespatchLine(Guid orderId, int number, Guid lineId, decimal quantity)
    {
        OrderId = orderId; Number = number; LineId = lineId; Quantity = quantity;
    }

    public Guid OrderId { get; private set; }
    public int Number { get; private set; }
    public Guid LineId { get; private set; }
    public decimal Quantity { get; private set; }
}

/// <summary>One quantity of a line sent on one day.</summary>
public sealed record SentQuantity(DateOnly On, decimal Quantity);

/// <summary>A line as captured, with everything sent against it in date order. <see cref="Outstanding"/> is what was ordered less
/// everything sent; it is worked out each time and never stored.</summary>
public sealed record LineFulfilment(OrderLine Line, IReadOnlyList<SentQuantity> Sent)
{
    public decimal TotalSent => Sent.Sum(sent => sent.Quantity);
    public decimal Outstanding => Line.Quantity - TotalSent;
}

/// <summary>A despatch head office (or later a feed) wants to record: the day it went and what was sent for each line.</summary>
public sealed record DespatchEntry(DateOnly DespatchedOn, IReadOnlyList<(Guid LineId, decimal Quantity)> Lines);

/// <summary>An Accepted order's lines still to supply with what has been sent against each, and the rules for recording another
/// despatch (T-7.3.1, HO-US-004). A line removed at acceptance isn't one of them (WI-080 D10), so the rest can reach All sent.
/// </summary>
public sealed class OrderFulfilment
{
    /// <summary>The most decimal places a typed quantity may have (WI-072 Q7). Sending a line's whole outstanding quantity is
    /// always allowed, however many places the captured quantity had.</summary>
    public const int MaximumDecimalPlaces = 3;

    public const string DateField = "despatchedOn";
    public const string LinesField = "lines";

    private OrderFulfilment(IReadOnlyList<LineFulfilment> lines, bool distinctLines)
    {
        Lines = lines;
        HasDistinctLines = distinctLines;
    }

    public IReadOnlyList<LineFulfilment> Lines { get; }

    /// <summary>False when two captured lines share an id, so a despatch can't say which one it means. A tablet gives every
    /// line a new id, so this only guards against a malformed order.</summary>
    public bool HasDistinctLines { get; }

    /// <summary>An order with no line left to supply (every one was removed at acceptance, WI-080 D2) has sent nothing, so it is
    /// Not sent rather than All sent.</summary>
    public OrderFulfilmentState State => Lines.Count > 0 && Lines.All(line => line.Outstanding <= 0) ? OrderFulfilmentState.AllSent
        : Lines.Any(line => line.TotalSent > 0) ? OrderFulfilmentState.PartlySent
        : OrderFulfilmentState.NotSent;

    public bool AnythingOutstanding => Lines.Any(line => line.Outstanding > 0);

    /// <summary><see cref="State"/> as the order views name it.</summary>
    public string StateName => State switch
    {
        OrderFulfilmentState.AllSent => OrderViewContract.AllSent,
        OrderFulfilmentState.PartlySent => OrderViewContract.PartlySent,
        _ => OrderViewContract.NotSent
    };

    public static OrderFulfilment From(IReadOnlyList<OrderLine> lines, IEnumerable<OrderDespatch> despatches)
    {
        ILookup<Guid, SentQuantity> sent = despatches.OrderBy(despatch => despatch.DespatchedOn).ThenBy(despatch => despatch.Number)
            .SelectMany(despatch => despatch.Lines.Select(line => (line.LineId, Sent: new SentQuantity(despatch.DespatchedOn, line.Quantity))))
            .ToLookup(pair => pair.LineId, pair => pair.Sent);
        return new OrderFulfilment([.. lines.Select(line => new LineFulfilment(line, [.. sent[line.Id]]))],
            lines.Select(line => line.Id).Distinct().Count() == lines.Count);
    }

    /// <summary>Why <paramref name="entry"/> can't be recorded, keyed by <see cref="DateField"/>, <see cref="LinesField"/> or the
    /// line's id; empty when it can. <paramref name="acceptedOn"/> and <paramref name="today"/> are business days.</summary>
    public IReadOnlyDictionary<string, string> Problems(DespatchEntry entry, DateOnly acceptedOn, DateOnly today)
    {
        Dictionary<string, string> problems = [];
        if (entry.DespatchedOn > today) problems[DateField] = "The despatch date can't be in the future.";
        else if (entry.DespatchedOn < acceptedOn)
            problems[DateField] = $"The despatch date can't be before the order was accepted on {acceptedOn:d MMM yyyy}.";

        if (!HasDistinctLines)
        {
            problems[LinesField] = "Two lines on this order share an id, so a despatch can't name them. Ask support to check the order.";
            return problems;
        }
        Dictionary<Guid, LineFulfilment> byId = Lines.ToDictionary(line => line.Line.Id);
        if (entry.Lines.Any(line => !byId.ContainsKey(line.LineId))) problems[LinesField] = "A line isn't on this order.";
        else if (entry.Lines.Select(line => line.LineId).Distinct().Count() != entry.Lines.Count) problems[LinesField] = "A line is named twice.";
        else if (!entry.Lines.Any(line => line.Quantity > 0)) problems[LinesField] = "Enter a quantity for at least one line.";

        foreach ((Guid lineId, decimal quantity) in entry.Lines)
            if (byId.TryGetValue(lineId, out LineFulfilment? line) && QuantityProblem(quantity, line.Outstanding) is { } problem)
                problems[lineId.ToString()] = problem;
        return problems;
    }

    /// <summary>The despatch to save for <paramref name="entry"/>, numbered after the order's last; lines sending nothing are left
    /// out. Call only when <see cref="Problems"/> is empty.</summary>
    public static OrderDespatch Despatch(Guid orderId, int lastNumber, DespatchEntry entry, DateTimeOffset recordedUtc,
        OrderDespatchSource source, string recordedBy) =>
        OrderDespatch.Create(orderId, Math.Max(lastNumber + 1, OrderDespatch.FirstNumber), entry.DespatchedOn, recordedUtc, source,
            string.IsNullOrWhiteSpace(recordedBy) ? throw new ArgumentException("Say who recorded the despatch.", nameof(recordedBy)) : recordedBy,
            entry.Lines.Where(line => line.Quantity > 0));

    private static string? QuantityProblem(decimal quantity, decimal outstanding) => quantity switch
    {
        < 0 => "Can't be less than 0.",
        0 => null,
        _ when quantity > outstanding => $"Only {Number(Math.Max(outstanding, 0))} outstanding",
        _ when quantity != outstanding && decimal.Round(quantity, MaximumDecimalPlaces) != quantity
            => $"Use at most {MaximumDecimalPlaces} decimal places.",
        _ => null
    };

    /// <summary>A quantity without trailing zeros: 36, 1.5.</summary>
    public static string Number(decimal value) => value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
}
