using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using FieldSales.Api.Ordering;
using FieldSales.Snapshot.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.TabletSync;

/// <summary>A Morning Snapshot as it was served to a rep: what that rep's captured work may name (upload snapshot
/// check).</summary>
/// <remarks>Keyed by the rep and the moment it was built, which every order, order line and Call names in its snapshot
/// reference. Only the facts a received item is judged against are kept, gzipped; names and contacts are not.</remarks>
public sealed class ServedSnapshot
{
    private ServedSnapshot() { }

    public string RepSubject { get; private set; } = "";
    public DateTimeOffset BuiltUtc { get; private set; }
    public byte[] Facts { get; private set; } = [];

    internal static ServedSnapshot From(TabletSnapshot snapshot) => new()
    {
        RepSubject = snapshot.Manifest.RepSubject, BuiltUtc = snapshot.Manifest.BuiltUtc.ToUniversalTime(),
        Facts = ServedSnapshotFacts.Compress(ServedSnapshotFacts.From(snapshot))
    };
}

/// <summary>What a served snapshot let the rep capture: its Locations (with their customers, for pricing), its products (with their
/// canonical code and unit) and everything the price engine priced them with.</summary>
public sealed record ServedSnapshotFacts(DateOnly BuildDate, IReadOnlyList<ServedLocation> Locations,
    IReadOnlyList<SnapshotBasePrice> BasePrices, IReadOnlyList<SnapshotPriceTier> PriceTiers, IReadOnlyList<SnapshotPriceTierTerm> PriceTierTerms,
    IReadOnlyList<SnapshotCustomerTier> CustomerTiers, IReadOnlyList<SnapshotQuantityBreak> QuantityBreaks,
    IReadOnlyList<ServedProduct> ServedProducts)
{
    public static ServedSnapshotFacts From(TabletSnapshot snapshot) => new(snapshot.Manifest.BuildDate,
        [.. snapshot.Locations.Select(location => new ServedLocation(location.Id, location.CustomerId))],
        snapshot.BasePrices, snapshot.PriceTiers ?? [],
        snapshot.PriceTierTerms ?? [], snapshot.CustomerTiers ?? [], snapshot.QuantityBreaks ?? [],
        [.. snapshot.Products.Select(product => new ServedProduct(product.Id, product.Code, product.Unit))]);

    internal static byte[] Compress(ServedSnapshotFacts facts)
    {
        using MemoryStream output = new();
        using (GZipStream gzip = new(output, CompressionLevel.Optimal, leaveOpen: true))
            JsonSerializer.Serialize(gzip, facts, ServedSnapshotJsonContext.Default.ServedSnapshotFacts);
        return output.ToArray();
    }

    internal static ServedSnapshotFacts Decompress(byte[] facts)
    {
        using GZipStream gzip = new(new MemoryStream(facts), CompressionMode.Decompress);
        return JsonSerializer.Deserialize(gzip, ServedSnapshotJsonContext.Default.ServedSnapshotFacts)
            ?? throw new InvalidDataException("A served snapshot's facts are empty.");
    }
}

public sealed record ServedLocation(Guid Id, Guid CustomerId);

public sealed record ServedProduct(Guid Id, string Code, string Unit);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ServedSnapshotFacts))]
internal sealed partial class ServedSnapshotJsonContext : JsonSerializerContext;

internal interface IServedSnapshotReader
{
    Task<ServedSnapshotFacts?> ReadAsync(string repSubject, DateTimeOffset builtUtc, CancellationToken ct);
}

/// <summary>Keeps each snapshot served to a rep for <see cref="TabletSnapshotOptions.ServedSnapshotDays"/> days, so work captured
/// against it is judged against what it held (upload snapshot check, BR-NEW-006).</summary>
public sealed class ServedSnapshots(OrderingDbContext db, IOptions<TabletSnapshotOptions> options, TimeProvider clock)
    : IServedSnapshotReader
{
    /// <summary>Records <paramref name="snapshot"/> as served, and forgets the rep's snapshots older than the retention period.</summary>
    public async Task RecordAsync(TabletSnapshot snapshot, CancellationToken ct)
    {
        string rep = snapshot.Manifest.RepSubject;
        DateTimeOffset expired = clock.GetUtcNow().AddDays(-options.Value.ServedSnapshotDays);
        await db.ServedSnapshots.Where(served => served.RepSubject == rep && served.BuiltUtc < expired).ExecuteDeleteAsync(ct);
        db.ServedSnapshots.Add(ServedSnapshot.From(snapshot));
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException error) when (SqlServerErrors.IsUniqueViolation(error))
        {
            // Two builds for the rep at the same instant: the first recorded is kept.
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>The facts of the snapshot built for <paramref name="repSubject"/> at <paramref name="builtUtc"/>; null when it was
    /// never served to that rep, or has been forgotten.</summary>
    public async Task<ServedSnapshotFacts?> ReadAsync(string repSubject, DateTimeOffset builtUtc, CancellationToken ct)
    {
        byte[]? facts = await db.ServedSnapshots.AsNoTracking()
            .Where(served => served.RepSubject == repSubject && served.BuiltUtc == builtUtc)
            .Select(served => served.Facts).SingleOrDefaultAsync(ct);
        return facts is null ? null : ServedSnapshotFacts.Decompress(facts);
    }
}
