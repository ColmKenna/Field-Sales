using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FieldSales.Api.TabletSync;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.Ordering;

public enum ReceiveOutcome { Received, AlreadyReceived, Refused, Conflict }

/// <summary>What receiving one item did. A refused or conflicting item carries an <see cref="UploadFaults"/> code and a
/// sentence saying what was wrong.</summary>
public sealed record ReceiveResult(ReceiveOutcome Outcome, string? Fault = null, string? Detail = null)
{
    public static ReceiveResult Received { get; } = new(ReceiveOutcome.Received);
    public static ReceiveResult AlreadyReceived { get; } = new(ReceiveOutcome.AlreadyReceived);
    public static ReceiveResult Conflict { get; } = new(ReceiveOutcome.Conflict, UploadFaults.IdInUse, "Another item already has this id.");
    public static ReceiveResult Refused(string fault, string detail) => new(ReceiveOutcome.Refused, fault, detail);
}

/// <summary>Receives a rep's finished work exactly once (T-4.1.2).</summary>
/// <remarks>
/// Work is judged as captured (BR-NEW-006): never against the catalogue, the directory or anything else that may have changed
/// since the rep's snapshot. Its structure is checked first; then an order or Call is judged against the snapshot it names, as
/// it was served to the rep (upload snapshot check, <see cref="ICapturedWorkCheck"/>): a Location or product that snapshot
/// didn't hold is refused, and an order with a price it never offered is received but held for head office. An item is stored with its id as the
/// key, so a re-send is answered "already received" and never stored twice, even when two copies arrive at once.
/// The rep is the signed-in caller; an item naming anyone else is refused. A told record (T-8.5.1) is checked against what the
/// server holds: it must name an order the rep captured.
/// </remarks>
public sealed class TabletWorkReceiver(OrderingDbContext db, TimeProvider clock, OrderCutOffSchedule cutOffs,
    IOptions<OrderAcceptanceOptions> acceptance, ICapturedWorkCheck check)
{
    public async Task<ReceiveResult> ReceiveOrderAsync(Guid id, string repSubject, byte[] body, CancellationToken ct)
    {
        TabletOrder? order = ReadOrder(id, body, out ReceiveResult? refused);
        if (order is null) return refused!;
        if (!string.Equals(order.CapturingRep, repSubject, StringComparison.Ordinal))
            return ReceiveResult.Refused(UploadFaults.NotYours, "The order was captured by a different rep.");
        return await StoreAsync(id, ReceivedWorkKind.Order, repSubject, body, () => check.CheckOrderAsync(repSubject, order, ct),
            (now, verdict) =>
        {
            // The cut-off is fixed at first receipt, so a later schedule change never moves it (BR-NEW-009).
            DateTimeOffset? due = acceptance.Value.Enabled ? cutOffs.NextAfter(now) : null;
            ReceivedOrder received = ReceivedOrder.Pending(order, now, due);
            db.Orders.Add(received);
            db.OrderProductUnits.AddRange(OrderProductUnit.From(order));
            db.OrderLifecycleEvents.Add(OrderLifecycleEvent.Received(received));
            if (verdict.Outcome == CapturedWorkOutcome.Held)
            {
                // Held in the same transaction as its receipt, so the cut-off never sees it Pending (upload snapshot check).
                received.Hold($"Held as received. {verdict.Detail}", ReceivedOrder.ReceiveCheckActor, now);
                db.OrderLifecycleEvents.Add(OrderLifecycleEvent.HeldOnReceipt(received));
            }
            return Task.CompletedTask;
        }, ct);
    }

    /// <summary>Stores a recorded Call as received (T-5.3.1). Only its structure is checked; the Location it names may have
    /// been reassigned since the rep's snapshot, and that never refuses it. Its stock entries are kept beside the ledger row
    /// so the Location's next Suggested List can start from them (T-5.4.1).</summary>
    public async Task<ReceiveResult> ReceiveCallAsync(Guid id, string repSubject, byte[] body, CancellationToken ct)
    {
        TabletCall? call = ReadCall(id, body, out ReceiveResult? refused);
        if (call is null) return refused!;
        if (!string.Equals(call.CapturingRep, repSubject, StringComparison.Ordinal))
            return ReceiveResult.Refused(UploadFaults.NotYours, "The call was recorded by a different rep.");
        return await StoreAsync(id, ReceivedWorkKind.Call, repSubject, body, () => check.CheckCallAsync(repSubject, call, ct),
            (now, _) =>
        {
            db.Calls.Add(ReceivedCall.From(call, now));
            return Task.CompletedTask;
        }, ct);
    }

    /// <summary>Stores the rep's told record and applies it to the order's removed lines (T-8.5.1, WI-081 D5). Only the rep who
    /// captured the order can tell its shop. Lines it names that weren't removed, or are already told, are left as they are.</summary>
    public async Task<ReceiveResult> ReceiveToldAsync(Guid id, string repSubject, byte[] body, CancellationToken ct)
    {
        TabletTold? told = ReadTold(id, body, out ReceiveResult? refused);
        if (told is null) return refused!;
        if (!string.Equals(told.CapturingRep, repSubject, StringComparison.Ordinal))
            return ReceiveResult.Refused(UploadFaults.NotYours, "The told record was made by a different rep.");
        var order = await db.Orders.AsNoTracking().Where(order => order.Id == told.OrderId)
            .Select(order => new { order.CapturingRep, order.LocationId }).SingleOrDefaultAsync(ct);
        if (order is null) return Incomplete("The told record names an order this server doesn't have.");
        if (!string.Equals(order.CapturingRep, repSubject, StringComparison.Ordinal))
            return ReceiveResult.Refused(UploadFaults.NotYours, "The order was captured by a different rep.");
        if (order.LocationId != told.LocationId) return Incomplete("The told record names a different Location from its order.");
        return await StoreAsync(id, ReceivedWorkKind.Told, repSubject, body, () => Task.FromResult(CapturedWorkVerdict.Passed),
            (_, _) => ApplyToldAsync(told, repSubject, ct), ct);
    }

    // A told record tells the named lines still untold, at the time the rep told the shop. An undo takes back only the lines the
    // told record it names told (their told time is that record's), so a line another record told stays told.
    private async Task ApplyToldAsync(TabletTold told, string repSubject, CancellationToken ct)
    {
        TabletTold? source = told.Kind == ToldKind.Told ? told : await ReadStoredToldAsync(told.Undoes!.Value, repSubject, ct);
        if (source is not { Kind: ToldKind.Told } || source.OrderId != told.OrderId) return;
        Guid[] lineIds = [.. source.LineIds];
        List<OrderRemovedLine> lines = await db.OrderRemovedLines
            .Where(line => line.OrderId == source.OrderId && lineIds.Contains(line.LineId)).ToListAsync(ct);
        foreach (OrderRemovedLine line in lines)
            if (told.Kind == ToldKind.Told) line.Tell(source.RecordedUtc);
            else line.Untell(source.RecordedUtc);
    }

    private async Task<TabletTold?> ReadStoredToldAsync(Guid id, string repSubject, CancellationToken ct)
    {
        string? body = await db.ReceivedWork.AsNoTracking()
            .Where(item => item.Id == id && item.Kind == ReceivedWorkKind.Told && item.RepSubject == repSubject)
            .Select(item => item.Body).SingleOrDefaultAsync(ct);
        return body is null ? null : JsonSerializer.Deserialize(body, ToldJsonContext.Default.TabletTold);
    }

    // Stores the ledger row and, through `record`, what the item adds to the order lifecycle, unless the item is already held.
    // An item the server already has is answered before `judge` runs, so a re-send is never judged again after what it named has
    // changed or been forgotten.
    private async Task<ReceiveResult> StoreAsync(Guid id, ReceivedWorkKind kind, string repSubject, byte[] body,
        Func<Task<CapturedWorkVerdict>> judge, Func<DateTimeOffset, CapturedWorkVerdict, Task> record, CancellationToken ct)
    {
        string hash = Convert.ToHexStringLower(SHA256.HashData(body));
        if (await ExistingAsync(id, kind, repSubject, hash, ct) is { } existing) return existing;
        CapturedWorkVerdict verdict = await judge();
        if (verdict.Outcome == CapturedWorkOutcome.Refused) return ReceiveResult.Refused(UploadFaults.NotYours, verdict.Detail!);

        DateTimeOffset now = clock.GetUtcNow();
        db.ReceivedWork.Add(ReceivedWork.Create(id, kind, repSubject, now, hash, Encoding.UTF8.GetString(body)));
        await record(now, verdict);
        try
        {
            // One SaveChanges is one transaction: the ledger row with its order or Call row and an order's first lifecycle
            // event, or with the told times a told record changes, are stored together or not at all.
            await db.SaveChangesAsync(ct);
            return ReceiveResult.Received;
        }
        catch (DbUpdateException error) when (SqlServerErrors.IsUniqueViolation(error))
        {
            // Another copy of the same item was stored first.
            db.ChangeTracker.Clear();
            return await ExistingAsync(id, kind, repSubject, hash, ct) ?? throw new InvalidOperationException("The stored item vanished.", error);
        }
    }

    private async Task<ReceiveResult?> ExistingAsync(Guid id, ReceivedWorkKind kind, string repSubject, string hash, CancellationToken ct)
    {
        var stored = await db.ReceivedWork.AsNoTracking().Where(item => item.Id == id)
            .Select(item => new { item.Kind, item.RepSubject, item.ContentSha256 }).SingleOrDefaultAsync(ct);
        if (stored is null) return null;
        // Never confirm another rep's item, nor an item of another kind, as this caller's.
        if (stored.Kind != kind || !string.Equals(stored.RepSubject, repSubject, StringComparison.Ordinal)) return ReceiveResult.Conflict;
        if (stored.ContentSha256 != hash)
        {
            DateTimeOffset now = clock.GetUtcNow().ToUniversalTime();
            await db.ReceivedWork.Where(item => item.Id == id).ExecuteUpdateAsync(set => set
                .SetProperty(item => item.ResentWithChangesCount, item => item.ResentWithChangesCount + 1)
                .SetProperty(item => item.LastResentWithChangesUtc, now), ct);
        }
        return ReceiveResult.AlreadyReceived;
    }

    // Structure only: the body must be a finished order this server can read, with what the order lifecycle needs.
    internal static TabletOrder? ReadOrder(Guid id, byte[] body, out ReceiveResult? refused)
    {
        refused = null;
        TabletOrder? order = null;
        try
        {
            using (JsonDocument document = JsonDocument.Parse(body))
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    order = JsonSerializer.Deserialize(body, OrderJsonContext.Default.TabletOrder);
        }
        catch (JsonException) { } // Unreadable JSON is refused as corrupt below.
        if (order is null) refused = ReceiveResult.Refused(UploadFaults.Corrupt, "The order couldn't be read.");
        else refused = StructureFault(id, order);
        return refused is null ? order : null;
    }

    private static ReceiveResult? StructureFault(Guid id, TabletOrder order) => order switch
    {
        { Schema: not OrderContract.Schema } => ReceiveResult.Refused(UploadFaults.Unsupported, "This isn't an order."),
        { Version: < 1 or > OrderContract.CurrentVersion } => ReceiveResult.Refused(UploadFaults.Unsupported, "This order version isn't supported."),
        _ when order.Id != id => Incomplete("The order's id doesn't match where it was sent."),
        { State: not OrderState.ReadyToSend } => Incomplete("Only an order that is Ready to Send can be received."),
        _ when order.LocationId == Guid.Empty || order.OrderedById == Guid.Empty => Incomplete("The order has no Location."),
        _ when string.IsNullOrWhiteSpace(order.CapturingRep) => Incomplete("The order has no capturing rep."),
        _ when order.TakenOn == default => Incomplete("The order has no date."),
        _ when !IsSnapshot(order.Snapshot) => Incomplete("The order has no snapshot reference."),
        _ when order.Lines is not { Count: > 0 } => Incomplete("The order has no lines."),
        _ when !order.Lines.All(IsLine) => Incomplete("An order line is incomplete."),
        _ when order.Lines.Select(line => line.Id).Distinct().Count() != order.Lines.Count => Incomplete("Two order lines share an id."),
        _ when order.Flag is { IsWellFormed: false } => Incomplete("The order's note for head office can't be read."),
        _ => null
    };

    // Structure only: the body must be a Call this server can read, naming who, where, when, how, and something recorded.
    internal static TabletCall? ReadCall(Guid id, byte[] body, out ReceiveResult? refused)
    {
        refused = null;
        TabletCall? call = null;
        bool hasChannel = false;
        try
        {
            using (JsonDocument document = JsonDocument.Parse(body))
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    // A missing channel would read as the enum's default, so its presence is checked on the raw body.
                    hasChannel = document.RootElement.TryGetProperty("channel", out JsonElement channel) && channel.ValueKind == JsonValueKind.String;
                    call = JsonSerializer.Deserialize(body, CallJsonContext.Default.TabletCall);
                }
        }
        catch (JsonException) { } // Unreadable JSON is refused as corrupt below.
        refused = call is null ? ReceiveResult.Refused(UploadFaults.Corrupt, "The call couldn't be read.") : CallFault(id, call, hasChannel);
        return refused is null ? call : null;
    }

    private static ReceiveResult? CallFault(Guid id, TabletCall call, bool hasChannel) => call switch
    {
        { Schema: not CallContract.Schema } => ReceiveResult.Refused(UploadFaults.Unsupported, "This isn't a call."),
        { Version: < 1 or > CallContract.CurrentVersion } => ReceiveResult.Refused(UploadFaults.Unsupported, "This call version isn't supported."),
        _ when call.Id != id => Incomplete("The call's id doesn't match where it was sent."),
        _ when call.LocationId == Guid.Empty => Incomplete("The call has no Location."),
        _ when string.IsNullOrWhiteSpace(call.CapturingRep) => Incomplete("The call has no rep."),
        _ when call.CalledOn == default || call.SavedAt == default => Incomplete("The call has no date."),
        _ when !hasChannel => Incomplete("The call has no channel."),
        _ when call.Snapshot is null || string.IsNullOrWhiteSpace(call.Snapshot.Version) || call.Snapshot.Version.Length > 20
            || call.Snapshot.BuiltUtc == default => Incomplete("The call has no snapshot reference."),
        _ when call.StockEntries is { } stock && !AreStockEntries(stock) => Incomplete("A stock entry is incomplete."),
        _ when call.FollowUpOf is { } original && (original == Guid.Empty || original == call.Id)
            => Incomplete("The call's follow-up link must name another call."),
        _ when call.CompetitorNotes is { } notes && !AreCompetitorNotes(notes) => Incomplete("A competitor note is incomplete."),
        _ when call.Content.Problem is { } problem => Incomplete($"The call can't be accepted: {problem}."),
        _ => null
    };

    // Each entry names a product once, with its captured code and name and a unit this system knows; counts are judged by
    // the shared rule in CallContent.Problem.
    private static bool AreStockEntries(IReadOnlyList<CallStockEntry?> stock) =>
        stock.All(entry => entry is not null && entry.ProductId != Guid.Empty && !string.IsNullOrWhiteSpace(entry.ProductCode)
            && !string.IsNullOrWhiteSpace(entry.ProductName) && FieldSales.Quantities.UnitOfMeasureExtensions.TryParse(entry.Unit, out _))
        && stock.Select(entry => entry!.ProductId).Distinct().Count() == stock.Count;

    // T-5.8.1 (WI-057 D8): each note once, carrying exactly the link its type names; its text is judged by CallContent.Problem.
    private static bool AreCompetitorNotes(IReadOnlyList<CallCompetitorNote?> notes) =>
        notes.All(note => note is { IsWellFormed: true }) && notes.Select(note => note!.Id).Distinct().Count() == notes.Count;

    // Structure only: the body must be a told record this server can read, naming the order, its lines and when (WI-081 D5).
    internal static TabletTold? ReadTold(Guid id, byte[] body, out ReceiveResult? refused)
    {
        refused = null;
        TabletTold? told = null;
        try
        {
            using (JsonDocument document = JsonDocument.Parse(body))
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                    told = JsonSerializer.Deserialize(body, ToldJsonContext.Default.TabletTold);
        }
        catch (JsonException) { } // Unreadable JSON is refused as corrupt below.
        refused = told is null ? ReceiveResult.Refused(UploadFaults.Corrupt, "The told record couldn't be read.") : ToldFault(id, told);
        return refused is null ? told : null;
    }

    private static ReceiveResult? ToldFault(Guid id, TabletTold told) => told switch
    {
        { Schema: not ToldContract.Schema } => ReceiveResult.Refused(UploadFaults.Unsupported, "This isn't a told record."),
        { Version: < 1 or > ToldContract.CurrentVersion } => ReceiveResult.Refused(UploadFaults.Unsupported, "This told record version isn't supported."),
        _ when told.Id != id => Incomplete("The told record's id doesn't match where it was sent."),
        _ when !Enum.IsDefined(told.Kind) => Incomplete("The told record doesn't say whether the shop was told or it was taken back."),
        _ when string.IsNullOrWhiteSpace(told.CapturingRep) => Incomplete("The told record has no rep."),
        _ when told.OrderId == Guid.Empty || told.LocationId == Guid.Empty => Incomplete("The told record has no order."),
        _ when told.RecordedUtc == default => Incomplete("The told record has no time."),
        _ when told.LineIds is not { Count: > 0 } || told.LineIds.Contains(Guid.Empty)
            || told.LineIds.Distinct().Count() != told.LineIds.Count => Incomplete("The told record's lines are incomplete."),
        _ when told.CallId == Guid.Empty => Incomplete("The told record's Call link must name a Call."),
        { Kind: ToldKind.Undo, Undoes: null } => Incomplete("An undo must name the told record it takes back."),
        { Kind: ToldKind.Undo } when told.Undoes == Guid.Empty || told.Undoes == told.Id
            => Incomplete("An undo must name the told record it takes back."),
        { Kind: ToldKind.Told, Undoes: not null } => Incomplete("Only an undo names another told record."),
        _ => null
    };

    private static ReceiveResult Incomplete(string detail) => ReceiveResult.Refused(UploadFaults.Incomplete, detail);

    private static bool IsSnapshot(OrderSnapshotRef? snapshot) =>
        snapshot is not null && !string.IsNullOrWhiteSpace(snapshot.Version) && snapshot.Version.Length <= 20 && snapshot.BuiltUtc != default;

    private static bool IsLine(OrderLine? line) => line is not null && line.Id != Guid.Empty && line.ProductId != Guid.Empty
        && !string.IsNullOrWhiteSpace(line.ProductCode) && line.Quantity > 0
        && FieldSales.Quantities.UnitOfMeasureExtensions.TryParse(line.Unit, out _)
        && line.Price is { Amount: >= 0 } && IsSnapshot(line.Snapshot);
}
