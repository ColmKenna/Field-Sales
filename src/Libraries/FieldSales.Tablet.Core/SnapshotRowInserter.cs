using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>Validates and binds individual UTF-8 snapshot rows into prepared SQLite insert commands.</summary>
internal static class SnapshotRowInserter
{
    private static readonly byte[][] ProductAttributeFields =
    [
        "productId"u8.ToArray(), "position"u8.ToArray(), "name"u8.ToArray(), "value"u8.ToArray(), "isArchived"u8.ToArray()
    ];

    private static readonly byte[][] StockHistoryFields =
    [
        "locationId"u8.ToArray(), "productId"u8.ToArray()
    ];

    private static readonly byte[][] LastCallLowLineFields =
    [
        "locationId"u8.ToArray(), "callId"u8.ToArray(), "calledOn"u8.ToArray(), "productId"u8.ToArray()
    ];

    internal static void Insert(SnapshotImportCommands commands, SqliteTransaction transaction, int minor, string family,
        ReadOnlySpan<byte> entity, Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements,
        Dictionary<Guid, StoredAvailability> availability)
    {
        switch (family)
        {
            case "lastStockCheckLines": InsertLastStockCheckLine(commands.LastStockCheckLines, transaction, entity); return;
            case "recentOrderLines": InsertRecentOrderLine(commands, transaction, minor, entity); return;
            case "lastCallLowLines": InsertLastCallLowLine(commands.LastCallLowLines, transaction, entity); return;
            case "sentOrders": InsertSentOrder(commands.SentOrders, transaction, entity); return;
            case "orderDespatches": InsertOrderDespatch(commands.OrderDespatches, transaction, entity); return;
            case "removedLines": InsertRemovedLine(commands.RemovedLines, transaction, entity); return;
            case "products":
                SnapshotProduct product = Entity(entity, SnapshotJsonContext.Default.SnapshotProduct);
                SnapshotStore.CollectAvailability(product, minor, availability);
                InsertProduct(commands.Products, transaction, product);
                return;
            case "locations": InsertLocation(commands.Locations, transaction, entity, contactReplacements); return;
            case "categories": InsertCategory(commands.Categories, transaction, entity); return;
            case "productAttributes": InsertProductAttribute(commands.ProductAttributes, transaction, entity); return;
            case "basePrices": InsertBasePrice(commands.BasePrices, transaction, entity); return;
            case "priceTiers": InsertPriceTier(commands.PriceTiers, transaction, entity); return;
            case "priceTierTerms": InsertPriceTierTerm(commands.PriceTierTerms, transaction, entity); return;
            case "customerTiers": InsertCustomerTier(commands.CustomerTiers, transaction, entity); return;
            case "quantityBreaks": InsertQuantityBreak(commands.QuantityBreaks, transaction, entity); return;
            default: throw new InvalidDataException("Unknown snapshot family.");
        }
    }

    /// <summary>Checks a Location's main-contact replacement and records it. A Location may carry at most one.</summary>
    private static void RegisterContactReplacement(ReadOnlySpan<byte> entity, SnapshotLocation location,
        Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements)
    {
        if (location.MainContactReplacement is not { } replacement) return;
        if (location.MainContact is not null || replacement.ContactId == Guid.Empty || string.IsNullOrWhiteSpace(replacement.Name)
            || !HasValidMainContactReplacementStatus(entity))
            throw new InvalidDataException("A main-contact replacement must identify an outgoing contact and no active Main.");
        if (!contactReplacements.TryAdd(location.Id, replacement))
            throw new InvalidDataException("A main-contact replacement Location is repeated.");
    }

    private static bool HasValidMainContactReplacementStatus(ReadOnlySpan<byte> entity)
    {
        var reader = new Utf8JsonReader(entity);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
        bool valid = false;
        while (TryReadProperty(ref reader))
        {
            bool isReplacement = reader.ValueTextEquals("mainContactReplacement"u8);
            if (!reader.Read()) return false;
            if (isReplacement) valid = HasBooleanIsInactive(ref reader);
            else reader.Skip();
        }
        return reader.TokenType == JsonTokenType.EndObject && valid;
    }

    private static bool HasBooleanIsInactive(ref Utf8JsonReader reader)
    {
        if (reader.TokenType != JsonTokenType.StartObject) { reader.Skip(); return false; }
        bool hasBooleanIsInactive = false;
        while (TryReadProperty(ref reader))
        {
            bool isStatus = reader.ValueTextEquals("isInactive"u8);
            if (!reader.Read()) return false;
            if (isStatus) hasBooleanIsInactive = reader.TokenType is JsonTokenType.True or JsonTokenType.False;
            reader.Skip();
        }
        return reader.TokenType == JsonTokenType.EndObject && hasBooleanIsInactive;
    }

    private static bool HasRequiredFields(ReadOnlySpan<byte> entity, byte[][] requiredFields)
    {
        int all = (1 << requiredFields.Length) - 1;
        int mask = 0;
        var reader = new Utf8JsonReader(entity);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
        while (TryReadProperty(ref reader))
        {
            mask |= MatchFieldBit(ref reader, requiredFields);
            if (mask == all) return true;
            if (!reader.Read()) return false;
            reader.Skip();
        }
        return false;
    }

    private static bool TryReadProperty(ref Utf8JsonReader reader) =>
        reader.Read() && reader.TokenType == JsonTokenType.PropertyName;

    private static int MatchFieldBit(ref Utf8JsonReader reader, byte[][] requiredFields)
    {
        for (int i = 0; i < requiredFields.Length; i++)
        {
            if (reader.ValueTextEquals(requiredFields[i])) return 1 << i;
        }
        return 0;
    }

    private static string? Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static void InsertLocation(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements)
    {
        SnapshotLocation location = Entity(entity, SnapshotJsonContext.Default.SnapshotLocation);
        // The serializer doesn't enforce non-nullable members, so a row without its town arrives with a null Town.
        if (location.Town is null) throw new InvalidDataException("A Location row is missing its town.");
        RegisterContactReplacement(entity, location, contactReplacements);
        insert.Set(0, location.Id.ToString());
        insert.Set(1, location.Name);
        insert.Set(2, location.CustomerId.ToString());
        insert.Set(3, location.CustomerName);
        insert.Set(4, location.Town.Id.ToString());
        insert.Set(5, location.Town.Name);
        insert.Set(6, location.Town.CountyName);
        insert.Set(7, location.Eircode);
        insert.Set(8, location.MainContact is null ? null : JsonSerializer.Serialize(location.MainContact, SnapshotJsonContext.Default.SnapshotContact));
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertCategory(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotCategory category = Entity(entity, SnapshotJsonContext.Default.SnapshotCategory);
        insert.Set(0, category.Id.ToString());
        insert.Set(1, category.ParentId?.ToString());
        insert.Set(2, category.Name);
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertProduct(PreparedInsert insert, SqliteTransaction transaction, SnapshotProduct product)
    {
        insert.Set(0, product.Id.ToString());
        insert.Set(1, product.Code);
        insert.Set(2, product.Name);
        insert.Set(3, product.CategoryId.ToString());
        insert.Set(4, product.Unit);
        insert.Set(5, Number(product.QuantityStep));
        insert.Set(6, Number(product.MinimumQuantity));
        insert.Set(7, product.ParentProductId?.ToString());
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertProductAttribute(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        if (!HasRequiredFields(entity, ProductAttributeFields))
            throw new InvalidDataException("An attribute row is missing a required field.");
        SnapshotProductAttribute attribute = Entity(entity, SnapshotJsonContext.Default.SnapshotProductAttribute);
        if (string.IsNullOrWhiteSpace(attribute.Name) || attribute.Value is null || attribute.Position < 0)
            throw new InvalidDataException("An attribute row is invalid.");
        insert.Set(0, attribute.ProductId.ToString());
        insert.Set(1, attribute.Position);
        insert.Set(2, attribute.Name);
        insert.Set(3, attribute.Value);
        insert.SetBoolAsInt(4, attribute.IsArchived);
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertBasePrice(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotBasePrice price = Entity(entity, SnapshotJsonContext.Default.SnapshotBasePrice);
        insert.Set(0, price.ProductId.ToString());
        insert.Set(1, price.EffectiveFrom.ToString("O", CultureInfo.InvariantCulture));
        insert.Set(2, Number(price.Amount));
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertLastStockCheckLine(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        if (!HasRequiredFields(entity, StockHistoryFields))
            throw new InvalidDataException("A stock history row is missing a required field.");
        SnapshotStockCheckLine line = Entity(entity, SnapshotJsonContext.Default.SnapshotStockCheckLine);
        insert.Set(0, line.LocationId.ToString());
        insert.Set(1, line.ProductId.ToString());
        Run(insert.For(transaction), "A stock history row is repeated.");
    }

    private static void InsertRecentOrderLine(SnapshotImportCommands commands, SqliteTransaction transaction, int minor, ReadOnlySpan<byte> entity)
    {
        if (!HasRequiredFields(entity, StockHistoryFields))
            throw new InvalidDataException("A stock history row is missing a required field.");
        SnapshotRecentOrderLine line = Entity(entity, SnapshotJsonContext.Default.SnapshotRecentOrderLine);
        string locationId = line.LocationId.ToString();
        string productId = line.ProductId.ToString();
        PreparedInsert insert = commands.RecentOrderLines;
        insert.Set(0, locationId);
        insert.Set(1, productId);
        Run(insert.For(transaction), "A stock history row is repeated.");
        InsertQuantities(commands, transaction, minor, line, locationId, productId);
    }

    private static void InsertLastCallLowLine(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        if (!HasRequiredFields(entity, LastCallLowLineFields))
            throw new InvalidDataException("A last Call gap row is missing a required field.");
        SnapshotLastCallLowLine gap = Entity(entity, SnapshotJsonContext.Default.SnapshotLastCallLowLine);
        if (gap.CallId == Guid.Empty) throw new InvalidDataException("A last Call gap row is invalid.");
        insert.Set(0, gap.LocationId.ToString());
        insert.Set(1, gap.CallId.ToString());
        insert.Set(2, gap.CalledOn.ToString("O", CultureInfo.InvariantCulture));
        insert.Set(3, gap.ProductId.ToString());
        Run(insert.For(transaction), "A last Call gap row is repeated.");
    }

    private static void InsertPriceTier(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotPriceTier tier = Entity(entity, SnapshotJsonContext.Default.SnapshotPriceTier);
        bool percentage = tier.Shape == SnapshotTierShapes.Percentage;
        if (tier.Id == Guid.Empty || string.IsNullOrWhiteSpace(tier.Name)
            || !(percentage ? tier.PercentOff is > 0m and < 100m : tier.Shape == SnapshotTierShapes.PriceList && tier.PercentOff is null))
            throw new InvalidDataException("A price tier row is invalid.");
        insert.Set(0, tier.Id.ToString());
        insert.Set(1, tier.Name);
        insert.Set(2, tier.Shape);
        insert.Set(3, Number(tier.PercentOff));
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertPriceTierTerm(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotPriceTierTerm term = Entity(entity, SnapshotJsonContext.Default.SnapshotPriceTierTerm);
        if ((term.PercentOff is null) == (term.FixedPrice is null) || term.PercentOff is <= 0m or >= 100m || term.FixedPrice is <= 0m)
            throw new InvalidDataException("A tier term row is invalid.");
        insert.Set(0, term.TierId.ToString());
        insert.Set(1, term.ProductId.ToString());
        insert.Set(2, Number(term.PercentOff));
        insert.Set(3, Number(term.FixedPrice));
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertCustomerTier(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotCustomerTier held = Entity(entity, SnapshotJsonContext.Default.SnapshotCustomerTier);
        insert.Set(0, held.CustomerId.ToString());
        insert.Set(1, held.TierId.ToString());
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertQuantityBreak(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotQuantityBreak quantityBreak = Entity(entity, SnapshotJsonContext.Default.SnapshotQuantityBreak);
        if (quantityBreak.FromQuantity <= 0m || quantityBreak.Price <= 0m) throw new InvalidDataException("A quantity break row is invalid.");
        insert.Set(0, quantityBreak.ProductId.ToString());
        insert.Set(1, quantityBreak.FromQuantity.ToString("0.############", CultureInfo.InvariantCulture));
        insert.Set(2, Number(quantityBreak.Price));
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertSentOrder(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotSentOrder sent = Entity(entity, SnapshotJsonContext.Default.SnapshotSentOrder);
        if (sent.OrderId == Guid.Empty || !SnapshotOrderStatuses.All.Contains(sent.Status)
            || (sent.RejectionReason is not null && (sent.Status != SnapshotOrderStatuses.Rejected || string.IsNullOrWhiteSpace(sent.RejectionReason)
                || sent.RejectionReason.Length > SnapshotStore.MaximumRejectionReasonLength)))
            throw new InvalidDataException("A sent order row is invalid.");
        insert.Set(0, sent.OrderId.ToString());
        insert.Set(1, sent.LocationId.ToString());
        insert.Set(2, sent.Status);
        insert.Set(3, sent.RejectionReason);
        insert.Set(4, sent.TakenOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Run(insert.For(transaction), "A sent order row is repeated.");
    }

    private static void InsertOrderDespatch(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotOrderDespatch despatch = Entity(entity, SnapshotJsonContext.Default.SnapshotOrderDespatch);
        if (despatch.LineId == Guid.Empty || despatch.DespatchedOn == default || despatch.Quantity <= 0m)
            throw new InvalidDataException("An order despatch row is invalid.");
        insert.Set(0, despatch.OrderId.ToString());
        insert.Set(1, despatch.LineId.ToString());
        insert.Set(2, despatch.DespatchedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        insert.Set(3, despatch.Quantity.ToString("0.############", CultureInfo.InvariantCulture));
        Run(insert.For(transaction), "An order despatch row is repeated.");
    }

    private static void InsertRemovedLine(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotRemovedLine removed = Entity(entity, SnapshotJsonContext.Default.SnapshotRemovedLine);
        if (removed.OrderId == Guid.Empty || removed.LineId == Guid.Empty || string.IsNullOrWhiteSpace(removed.ProductName)
            || string.IsNullOrWhiteSpace(removed.Reason) || removed.RemovedUtc == default || removed.ToldUtc == default(DateTimeOffset))
            throw new InvalidDataException("A removed line row is invalid.");
        insert.Set(0, removed.OrderId.ToString());
        insert.Set(1, removed.LineId.ToString());
        insert.Set(2, removed.ProductName);
        insert.Set(3, removed.Reason);
        insert.Set(4, removed.RemovedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        insert.Set(5, removed.ToldUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Run(insert.For(transaction), "A removed line row is repeated.");
    }

    // A row the snapshot repeats breaks a key: that is a damaged snapshot, not a storage fault.
    private static void Run(SqliteCommand insert, string repeated)
    {
        try { insert.ExecuteNonQuery(); }
        catch (SqliteException error) when (error.SqliteErrorCode == 19) { throw new InvalidDataException(repeated, error); }
    }

    // 1.5 (T-5.1.6): a recent order product's quantities, newest first. Required from 1.5 on, refused before it.
    private static void InsertQuantities(SnapshotImportCommands commands, SqliteTransaction transaction, int minor,
        SnapshotRecentOrderLine line, string locationId, string productId)
    {
        bool present = line.Quantities is not null;
        if (present != (minor >= 5))
            throw new InvalidDataException(minor >= 5 ? "A recent order row is missing its quantities." : "A recent order row has quantities this version doesn't carry.");
        if (!present) return;
        IReadOnlyList<SnapshotOrderedQuantity> quantities = line.Quantities!;
        if (quantities.Count == 0)
            throw new InvalidDataException("A recent order row's quantities are invalid.");
        for (int i = 0; i < quantities.Count; i++)
        {
            SnapshotOrderedQuantity each = quantities[i];
            if (each is null || each.Quantity <= 0m || string.IsNullOrWhiteSpace(each.Unit))
                throw new InvalidDataException("A recent order row's quantities are invalid.");
        }
        PreparedInsert insert = commands.RecentOrderQuantities;
        SqliteCommand command = insert.For(transaction);
        insert.Set(0, locationId);
        insert.Set(1, productId);
        for (int position = 0; position < quantities.Count; position++)
        {
            insert.Set(2, position);
            insert.Set(3, quantities[position].Quantity.ToString(CultureInfo.InvariantCulture));
            insert.Set(4, quantities[position].Unit);
            command.ExecuteNonQuery();
        }
    }

    private static T Entity<T>(ReadOnlySpan<byte> entity, JsonTypeInfo<T> typeInfo) =>
        JsonSerializer.Deserialize(entity, typeInfo) ?? throw new InvalidDataException("A snapshot entry is empty.");
}
