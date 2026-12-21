using System.Text.Json;
using System.Globalization;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core;

/// <summary>Streams a contract v1 snapshot one entity at a time, from the spike's verified bounded parser.</summary>
/// <remarks>
/// The only growable buffer is capped (1 MiB by default); each entity is framed as a bounded UTF-8 slice, never a whole family.
/// The manifest must come first, so a foreign or unsupported snapshot is refused before any row is written.
/// A field this app does not know (a later minor version) is skipped value by value, never buffered whole.
/// </remarks>
internal delegate void SnapshotRowHandler(string family, ReadOnlySpan<byte> utf8Json);

internal sealed class SnapshotDocumentReader(Stream input, int maximumBufferBytes = 1024 * 1024)
{
    private static readonly string[] OriginalFamilies = ["locations", "categories", "products", "basePrices"];
    private static readonly string[] HistoryFamilies = ["lastStockCheckLines", "recentOrderLines"];
    // 1.6 (T-6.4.2): what the tablet prices with.
    private static readonly string[] PricingFamilies = ["priceTiers", "priceTierTerms", "customerTiers", "quantityBreaks"];
    // 1.7 (T-7.5.1): the status of the rep's own recent orders and their despatches.
    private static readonly string[] SentOrderFamilies = ["sentOrders", "orderDespatches"];
    // 1.9 (T-8.5.1): the lines removed from the rep's accepted orders.
    private const string RemovedLineFamily = "removedLines";
    internal static readonly string[] Families = [.. OriginalFamilies, "productAttributes", .. HistoryFamilies, "lastCallLowLines",
        .. PricingFamilies, .. SentOrderFamilies, RemovedLineFamily];
    private byte[] buffer = new byte[Math.Min(64 * 1024, maximumBufferBytes)];
    private int start, length;
    private bool final;
    private JsonReaderState state;

    public void Read(Action<SnapshotManifest> manifest, SnapshotRowHandler row, CancellationToken ct)
    {
        RequireToken(JsonTokenType.StartObject, ct);
        HashSet<string> seen = new(StringComparer.Ordinal);
        bool hasManifest = false;
        bool requiresAttributes = false, requiresHistory = false, requiresLastCall = false, requiresPricing = false, requiresSentOrders = false,
            requiresRemovedLines = false;
        while (true)
        {
            var (token, name) = Token(ct);
            if (token == JsonTokenType.EndObject) break;
            if (token != JsonTokenType.PropertyName || name is null || !seen.Add(name))
                throw new InvalidDataException("The snapshot has an invalid or repeated field.");
            if (name == "manifest")
            {
                if (!TryReadValueOrArrayEnd(ct, out ReadOnlySpan<byte> value, out _))
                    throw new InvalidDataException("The snapshot manifest is missing.");
                SnapshotManifest received = JsonSerializer.Deserialize(value, SnapshotJsonContext.Default.SnapshotManifest)
                    ?? throw new InvalidDataException("The snapshot manifest is empty.");
                manifest(received);
                int minor = int.Parse(received.Version.Split('.')[1], CultureInfo.InvariantCulture);
                requiresAttributes = minor >= 1;
                requiresHistory = minor >= 3;
                requiresLastCall = minor >= 4;
                requiresPricing = minor >= 6;
                requiresSentOrders = minor >= 7;
                requiresRemovedLines = minor >= 9;
                hasManifest = true;
            }
            else if (Families.Contains(name))
            {
                if (!hasManifest) throw new InvalidDataException("The snapshot manifest must come first.");
                RequireToken(JsonTokenType.StartArray, ct);
                while (TryReadValueOrArrayEnd(ct, out ReadOnlySpan<byte> entity, out JsonTokenType tokenType))
                {
                    if (tokenType != JsonTokenType.StartObject)
                        throw new InvalidDataException("A snapshot entry must be an object.");
                    row(name, entity);
                }
            }
            else Skip(ct);
        }
        if (!hasManifest || OriginalFamilies.Any(family => !seen.Contains(family))
            || (requiresAttributes && !seen.Contains("productAttributes"))
            || (requiresHistory && HistoryFamilies.Any(family => !seen.Contains(family)))
            || (requiresLastCall && !seen.Contains("lastCallLowLines"))
            || (requiresPricing && PricingFamilies.Any(family => !seen.Contains(family)))
            || (requiresSentOrders && SentOrderFamilies.Any(family => !seen.Contains(family)))
            || (requiresRemovedLines && !seen.Contains(RemovedLineFamily)))
            throw new InvalidDataException("The snapshot is missing a required field.");
        // Read to the end so the plain hash covers every byte.
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var reader = new Utf8JsonReader(buffer.AsSpan(start, length - start), final, state);
            if (reader.Read()) throw new InvalidDataException("The snapshot has trailing content.");
            Commit(ref reader);
            if (final) return;
            Fill(ct);
        }
    }

    // An additive field from a newer minor version: arrays are skipped one element at a time.
    private void Skip(CancellationToken ct)
    {
        if (Peek(ct) == JsonTokenType.StartArray)
        {
            RequireToken(JsonTokenType.StartArray, ct);
            while (TryReadValueOrArrayEnd(ct, out _, out _)) { }
        }
        else if (!TryReadValueOrArrayEnd(ct, out _, out _))
            throw new InvalidDataException("A snapshot field has no value.");
    }

    private void RequireToken(JsonTokenType expected, CancellationToken ct)
    {
        if (Token(ct).Token != expected) throw new InvalidDataException($"The snapshot is malformed: expected {expected}.");
    }

    private JsonTokenType Peek(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var reader = new Utf8JsonReader(buffer.AsSpan(start, length - start), final, state);
            if (reader.Read()) return reader.TokenType;
            if (final) throw new InvalidDataException("The snapshot is truncated.");
            Fill(ct);
        }
    }

    private (JsonTokenType Token, string? Name) Token(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var reader = new Utf8JsonReader(buffer.AsSpan(start, length - start), final, state);
            if (reader.Read())
            {
                var result = (reader.TokenType, reader.TokenType == JsonTokenType.PropertyName ? reader.GetString() : null);
                Commit(ref reader);
                return result;
            }
            Commit(ref reader);
            if (final) throw new InvalidDataException("The snapshot is truncated.");
            Fill(ct);
        }
    }

    private bool TryReadValueOrArrayEnd(CancellationToken ct, out ReadOnlySpan<byte> value, out JsonTokenType tokenType)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> span = buffer.AsSpan(start, length - start);
            var reader = new Utf8JsonReader(span, final, state);
            if (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndArray)
                {
                    Commit(ref reader);
                    value = default;
                    tokenType = JsonTokenType.EndArray;
                    return false;
                }
                int valueStart = checked((int)reader.TokenStartIndex);
                JsonTokenType startToken = reader.TokenType;
                if (reader.TrySkip())
                {
                    int valueEnd = checked((int)reader.BytesConsumed);
                    Commit(ref reader);
                    value = span.Slice(valueStart, valueEnd - valueStart);
                    tokenType = startToken;
                    return true;
                }
            }
            if (final) throw new InvalidDataException("The snapshot is truncated.");
            // Reparse only this incomplete value, from the reader state before its first token.
            Fill(ct);
        }
    }

    private void Commit(ref Utf8JsonReader reader)
    {
        start += checked((int)reader.BytesConsumed);
        state = reader.CurrentState;
    }

    private void Fill(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        int remaining = length - start;
        buffer.AsSpan(start, remaining).CopyTo(buffer);
        start = 0;
        length = remaining;
        if (remaining == buffer.Length)
        {
            if (buffer.Length >= maximumBufferBytes) throw new InvalidDataException("A snapshot entry is too large.");
            Array.Resize(ref buffer, Math.Min(maximumBufferBytes, checked(buffer.Length * 2)));
        }
        int read = input.Read(buffer, length, buffer.Length - length);
        length += read;
        final = read == 0;
    }
}
