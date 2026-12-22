using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>Streams, verifies, stages, and atomically activates downloaded snapshots.</summary>
internal sealed class SnapshotImporter(RepWorkspace workspace, TimeProvider clock)
{
    internal ActiveSnapshot Apply(string gzipPath, ExpectedSnapshot expected, SnapshotHooks hooks, CancellationToken ct)
    {
        using SqliteConnection connection = SnapshotSchema.Open(workspace.SnapshotPath);
        hooks.OnConnectionOpened?.Invoke(connection);
        string generation = Guid.NewGuid().ToString("N");
        SnapshotManifest? manifest = null;
        Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements = [];
        Dictionary<Guid, StoredAvailability> availability = [];
        Dictionary<string, int> counts = SnapshotDocumentReader.Families.ToDictionary(family => family, _ => 0);
        ImportReferences references = new();
        SqliteTransaction? staging = null;
        int rows = 0, minor = 0;
        using ImportCommands commands = new(connection, generation);
        try
        {
            // The download is hashed as it is decompressed, in the one pass over the file.
            using (FileStream file = File.OpenRead(gzipPath))
            using (HashingReadStream compressed = new(file, long.MaxValue))
            using (GZipStream gzip = new(compressed, CompressionMode.Decompress))
            using (HashingReadStream plain = new(gzip, SnapshotStore.MaximumPlainBytes))
            {
                bool stagingCommitted = false;
                SqliteEngine.Execute(connection, "PRAGMA synchronous=NORMAL");
                try
                {
                    try
                    {
                        new SnapshotDocumentReader(plain).Read(received =>
                        {
                            minor = Validate(received);
                            manifest = received;
                            references.Reserve(received.Counts);
                            using SqliteCommand create = connection.CreateCommand();
                            create.CommandText = "INSERT INTO generations(id, state, manifest) VALUES($id, 'staged', $manifest)";
                            create.Parameters.AddWithValue("$id", generation);
                            create.Parameters.AddWithValue("$manifest", JsonSerializer.Serialize(received, SnapshotJsonContext.Default.SnapshotManifest));
                            create.ExecuteNonQuery();
                            // Every PreparedInsert binds $g to this staged generation row, so per-row FK checks and
                            // mid-import WAL checkpoints are disabled for the single staging transaction.
                            SqliteEngine.Execute(connection, "PRAGMA foreign_keys=OFF; PRAGMA wal_autocheckpoint=0;");
                        }, (family, entity) =>
                        {
                            ct.ThrowIfCancellationRequested();
                            staging ??= connection.BeginTransaction();
                            Insert(commands, staging, minor, family, entity, contactReplacements, availability, references);
                            counts[family]++;
                            if (++rows == SnapshotStore.BatchRows)
                            {
                                hooks.AtBoundary?.Invoke("import");
                                hooks.AtConnectionBoundary?.Invoke("import", connection);
                            }
                        }, ct);
                    }
                    catch (Exception failure) when (failure is JsonException or InvalidDataException)
                    {
                        // A download that isn't the one the server hashed is reported as that, whatever it failed on.
                        staging?.Dispose(); staging = null;
                        if (!DownloadMatches(compressed, expected.GzipSha256)) throw DownloadHashMismatch(failure);
                        if (failure is JsonException) throw new InvalidDataException("The downloaded snapshot is malformed.", failure);
                        throw;
                    }
                    staging?.Commit(); staging?.Dispose(); staging = null;
                    stagingCommitted = true;
                }
                finally
                {
                    staging?.Dispose(); staging = null;
                    RestoreDurabilityPragmas(connection, suppressErrors: !stagingCommitted);
                }
                if (!DownloadMatches(compressed, expected.GzipSha256)) throw DownloadHashMismatch(null);
                if (plain.FinishHash() != expected.PlainSha256)
                    throw new InvalidDataException("The downloaded snapshot does not match its content hash.");
            }
            VerifyCounts(manifest!.Counts, counts);
            references.Verify();
            SnapshotStore.WriteContactReplacements(connection, generation, manifest, contactReplacements);
            SnapshotStore.WriteAvailability(connection, generation, availability);
            // Keep only the old active copy's referenced shop identities before it can be retired.
            // The separate Unsent database is read, never rewritten, by a snapshot replacement.
            LocationRetention.BeforeActivation(workspace, connection);
            hooks.AtBoundary?.Invoke("before-activation");
            hooks.AtConnectionBoundary?.Invoke("before-activation", connection);
            ct.ThrowIfCancellationRequested();
            DateTimeOffset completed = clock.GetUtcNow();
            Activate(connection, generation, completed);
            hooks.AtBoundary?.Invoke("after-activation");
            hooks.AtConnectionBoundary?.Invoke("after-activation", connection);
            return new(generation, completed, manifest);
        }
        catch when (manifest is not null)
        {
            staging?.Dispose(); staging = null;
            // Never usable; deleted with the other retired generations. If storage itself failed, the next
            // open retires it instead, so the original error is never hidden.
            TryRetireStaged(connection, generation);
            throw;
        }
        finally { staging?.Dispose(); }
    }

    private static void RestoreDurabilityPragmas(SqliteConnection connection, bool suppressErrors)
    {
        const string RestoreSql = "PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON; PRAGMA wal_autocheckpoint=1000;";
        if (!suppressErrors)
        {
            SqliteEngine.Execute(connection, RestoreSql);
            return;
        }
        try { SqliteEngine.Execute(connection, RestoreSql); }
        catch (SqliteException) { }
    }

    /// <summary>Reads what is left of the download, so the hash covers the whole file, and compares it. Call once.</summary>
    private static bool DownloadMatches(HashingReadStream compressed, string expectedSha256)
    {
        compressed.CopyTo(Stream.Null);
        return compressed.FinishHash() == expectedSha256;
    }

    private static InvalidDataException DownloadHashMismatch(Exception? failure) =>
        new("The downloaded snapshot does not match its hash.", failure);

    private static readonly object BoxedZero = 0;
    private static readonly object BoxedOne = 1;

    /// <summary>One pre-built insert command and reusable parameter set per table for a staged import,
    /// created on first use so SQLite prepares each statement once without per-row parameter allocations.</summary>
    private sealed class ImportCommands(SqliteConnection connection, string generation) : IDisposable
    {
        private PreparedInsert? locations, categories, products, productAttributes, basePrices,
            lastStockCheckLines, recentOrderLines, recentOrderQuantities, lastCallLowLines,
            priceTiers, priceTierTerms, customerTiers, quantityBreaks,
            sentOrders, orderDespatches, removedLines;

        public PreparedInsert Locations => locations ??= Create(
            """
            INSERT INTO locations(generation, id, name, customer_id, customer_name, town_id, town_name, county_name, eircode, main_contact)
            VALUES($g, $id, $name, $customer, $customerName, $town, $townName, $county, $eircode, $contact)
            """,
            "$id", "$name", "$customer", "$customerName", "$town", "$townName", "$county", "$eircode", "$contact");

        public PreparedInsert Categories => categories ??= Create(
            "INSERT INTO categories(generation, id, parent_id, name) VALUES($g, $id, $parent, $name)",
            "$id", "$parent", "$name");

        public PreparedInsert Products => products ??= Create(
            """
            INSERT INTO products(generation, id, code, name, category_id, unit, quantity_step, minimum_quantity, parent_product_id)
            VALUES($g, $id, $code, $name, $category, $unit, $step, $minimum, $parent)
            """,
            "$id", "$code", "$name", "$category", "$unit", "$step", "$minimum", "$parent");

        public PreparedInsert ProductAttributes => productAttributes ??= Create(
            """
            INSERT INTO product_attributes(generation, product_id, position, name, value, is_archived)
            VALUES($g, $product, $position, $name, $value, $archived)
            """,
            "$product", "$position", "$name", "$value", "$archived");

        public PreparedInsert BasePrices => basePrices ??= Create(
            "INSERT INTO base_prices(generation, product_id, effective_from, amount) VALUES($g, $product, $from, $amount)",
            "$product", "$from", "$amount");

        public PreparedInsert LastStockCheckLines => lastStockCheckLines ??= Create(
            "INSERT INTO last_stock_check_lines(generation, location_id, product_id) VALUES($g, $location, $product)",
            "$location", "$product");

        public PreparedInsert RecentOrderLines => recentOrderLines ??= Create(
            "INSERT INTO recent_order_lines(generation, location_id, product_id) VALUES($g, $location, $product)",
            "$location", "$product");

        public PreparedInsert RecentOrderQuantities => recentOrderQuantities ??= Create(
            """
            INSERT INTO recent_order_quantities(generation, location_id, product_id, position, quantity, unit)
            VALUES($g, $location, $product, $position, $quantity, $unit)
            """,
            "$location", "$product", "$position", "$quantity", "$unit");

        public PreparedInsert LastCallLowLines => lastCallLowLines ??= Create(
            """
            INSERT INTO last_call_low_lines(generation, location_id, call_id, called_on, product_id)
            VALUES($g, $location, $call, $on, $product)
            """,
            "$location", "$call", "$on", "$product");

        public PreparedInsert PriceTiers => priceTiers ??= Create(
            "INSERT INTO price_tiers(generation, id, name, shape, percent_off) VALUES($g, $id, $name, $shape, $percent)",
            "$id", "$name", "$shape", "$percent");

        public PreparedInsert PriceTierTerms => priceTierTerms ??= Create(
            """
            INSERT INTO price_tier_terms(generation, tier_id, product_id, percent_off, fixed_price)
            VALUES($g, $tier, $product, $percent, $fixed)
            """,
            "$tier", "$product", "$percent", "$fixed");

        public PreparedInsert CustomerTiers => customerTiers ??= Create(
            "INSERT INTO customer_tiers(generation, customer_id, tier_id) VALUES($g, $customer, $tier)",
            "$customer", "$tier");

        public PreparedInsert QuantityBreaks => quantityBreaks ??= Create(
            "INSERT INTO quantity_breaks(generation, product_id, from_quantity, price) VALUES($g, $product, $from, $price)",
            "$product", "$from", "$price");

        public PreparedInsert SentOrders => sentOrders ??= Create(
            """
            INSERT INTO sent_orders(generation, order_id, location_id, status, rejection_reason, taken_on)
            VALUES($g, $order, $location, $status, $reason, $taken)
            """,
            "$order", "$location", "$status", "$reason", "$taken");

        public PreparedInsert OrderDespatches => orderDespatches ??= Create(
            "INSERT INTO order_despatches(generation, order_id, line_id, despatched_on, quantity) VALUES($g, $order, $line, $on, $quantity)",
            "$order", "$line", "$on", "$quantity");

        public PreparedInsert RemovedLines => removedLines ??= Create(
            """
            INSERT INTO removed_lines(generation, order_id, line_id, product_name, reason, removed_utc, told_utc)
            VALUES($g, $order, $line, $product, $reason, $removed, $told)
            """,
            "$order", "$line", "$product", "$reason", "$removed", "$told");

        private PreparedInsert Create(string sql, params ReadOnlySpan<string> parameterNames) =>
            new(connection, generation, sql, parameterNames);

        public void Dispose()
        {
            locations?.Dispose();
            categories?.Dispose();
            products?.Dispose();
            productAttributes?.Dispose();
            basePrices?.Dispose();
            lastStockCheckLines?.Dispose();
            recentOrderLines?.Dispose();
            recentOrderQuantities?.Dispose();
            lastCallLowLines?.Dispose();
            priceTiers?.Dispose();
            priceTierTerms?.Dispose();
            customerTiers?.Dispose();
            quantityBreaks?.Dispose();
            sentOrders?.Dispose();
            orderDespatches?.Dispose();
            removedLines?.Dispose();
        }
    }

    private sealed class PreparedInsert : IDisposable
    {
        private readonly SqliteCommand command;
        private readonly SqliteParameter[] parameters;

        public PreparedInsert(SqliteConnection connection, string generation, string sql, params ReadOnlySpan<string> parameterNames)
        {
            command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.AddWithValue("$g", generation);
            parameters = new SqliteParameter[parameterNames.Length];
            for (int i = 0; i < parameterNames.Length; i++)
            {
                SqliteParameter parameter = command.CreateParameter();
                parameter.ParameterName = parameterNames[i];
                parameter.Value = DBNull.Value;
                command.Parameters.Add(parameter);
                parameters[i] = parameter;
            }
            command.Prepare();
        }

        public SqliteCommand For(SqliteTransaction transaction)
        {
            command.Transaction = transaction;
            return command;
        }

        public void Set(int index, object? value) => parameters[index].Value = value ?? DBNull.Value;
        public void SetBoolAsInt(int index, bool value) => parameters[index].Value = value ? BoxedOne : BoxedZero;

        public void Dispose() => command.Dispose();
    }

    private static void VerifyCounts(SnapshotCounts declared, Dictionary<string, int> counts)
    {
        if (declared != new SnapshotCounts(counts["locations"], counts["categories"], counts["products"], counts["basePrices"],
                counts["productAttributes"], counts["lastStockCheckLines"], counts["recentOrderLines"], counts["lastCallLowLines"],
                counts["priceTiers"], counts["priceTierTerms"], counts["customerTiers"], counts["quantityBreaks"],
                counts["sentOrders"], counts["orderDespatches"], counts["removedLines"]))
            throw new InvalidDataException("The downloaded snapshot is incomplete: its counts do not match.");
    }

    /// <summary>Compact in-memory key and reference sets collected while rows stream, validated once all families are read.</summary>
    private sealed class ImportReferences
    {
        private readonly HashSet<Guid> productIds = [];
        private readonly HashSet<Guid> locationIds = [];
        private readonly Dictionary<Guid, bool> priceTiersIsPriceList = [];
        private readonly Dictionary<Guid, bool> sentOrdersIsAccepted = [];

        private readonly HashSet<Guid> attributeProductIds = [];
        private readonly HashSet<Guid> stockHistoryLocationIds = [];
        private readonly HashSet<Guid> stockHistoryProductIds = [];
        private readonly Dictionary<Guid, (Guid CallId, DateOnly CalledOn)> lastCallByLocation = [];
        private bool hasMultipleLastCallsPerLocation;
        private readonly HashSet<Guid> referencedTierIds = [];
        private readonly HashSet<Guid> pricingProductIds = [];
        private readonly HashSet<Guid> tierIdsWithNullFixedPrice = [];
        private readonly HashSet<Guid> sentOrderLocationIds = [];
        private readonly HashSet<Guid> despatchOrderIds = [];
        private readonly HashSet<Guid> removedLineOrderIds = [];

        public void Reserve(SnapshotCounts counts)
        {
            const int MaxReserve = 16_384;
            productIds.EnsureCapacity(Math.Min(counts.Products, MaxReserve));
            locationIds.EnsureCapacity(Math.Min(counts.Locations, MaxReserve));
            priceTiersIsPriceList.EnsureCapacity(Math.Min(counts.PriceTiers, MaxReserve));
            sentOrdersIsAccepted.EnsureCapacity(Math.Min(counts.SentOrders, MaxReserve));
            attributeProductIds.EnsureCapacity(Math.Min(counts.ProductAttributes, MaxReserve));
            int stockHistory = Math.Min(counts.LastStockCheckLines + counts.RecentOrderLines + counts.LastCallLowLines, MaxReserve);
            stockHistoryLocationIds.EnsureCapacity(stockHistory);
            stockHistoryProductIds.EnsureCapacity(stockHistory);
            lastCallByLocation.EnsureCapacity(Math.Min(counts.LastCallLowLines, MaxReserve));
            referencedTierIds.EnsureCapacity(Math.Min(counts.PriceTierTerms + counts.CustomerTiers, MaxReserve));
            pricingProductIds.EnsureCapacity(Math.Min(counts.PriceTierTerms + counts.QuantityBreaks, MaxReserve));
            sentOrderLocationIds.EnsureCapacity(Math.Min(counts.SentOrders, MaxReserve));
            despatchOrderIds.EnsureCapacity(Math.Min(counts.OrderDespatches, MaxReserve));
            removedLineOrderIds.EnsureCapacity(Math.Min(counts.RemovedLines, MaxReserve));
        }

        public void AddProduct(Guid productId) => productIds.Add(productId);
        public void AddLocation(Guid locationId) => locationIds.Add(locationId);
        public void AddPriceTier(Guid tierId, string shape) => priceTiersIsPriceList[tierId] = shape == SnapshotTierShapes.PriceList;
        public void AddSentOrder(Guid orderId, Guid locationId, string status)
        {
            sentOrdersIsAccepted[orderId] = status == SnapshotOrderStatuses.Accepted;
            sentOrderLocationIds.Add(locationId);
        }

        public void AddProductAttribute(Guid productId) => attributeProductIds.Add(productId);

        public void AddStockHistoryLine(Guid locationId, Guid productId)
        {
            stockHistoryLocationIds.Add(locationId);
            stockHistoryProductIds.Add(productId);
        }

        public void AddLastCallLowLine(Guid locationId, Guid callId, DateOnly calledOn, Guid productId)
        {
            stockHistoryLocationIds.Add(locationId);
            stockHistoryProductIds.Add(productId);
            if (lastCallByLocation.TryGetValue(locationId, out (Guid CallId, DateOnly CalledOn) existing))
            {
                if (existing.CallId != callId || existing.CalledOn != calledOn)
                    hasMultipleLastCallsPerLocation = true;
            }
            else
            {
                lastCallByLocation[locationId] = (callId, calledOn);
            }
        }

        public void AddPriceTierTerm(Guid tierId, Guid productId, decimal? fixedPrice)
        {
            referencedTierIds.Add(tierId);
            pricingProductIds.Add(productId);
            if (fixedPrice is null) tierIdsWithNullFixedPrice.Add(tierId);
        }

        public void AddCustomerTier(Guid tierId) => referencedTierIds.Add(tierId);
        public void AddQuantityBreak(Guid productId) => pricingProductIds.Add(productId);
        public void AddOrderDespatch(Guid orderId) => despatchOrderIds.Add(orderId);
        public void AddRemovedLine(Guid orderId) => removedLineOrderIds.Add(orderId);

        /// <summary>Refuses a staged generation whose rows name a product, Location or tier it does not carry.</summary>
        public void Verify()
        {
            foreach (Guid productId in attributeProductIds)
                if (!productIds.Contains(productId))
                    throw new InvalidDataException("An attribute refers to a product outside this snapshot.");

            // History rows (1.3) and the last Call's gaps (1.4) must name a Location and a product this snapshot carries.
            foreach (Guid productId in stockHistoryProductIds)
                if (!productIds.Contains(productId))
                    throw new InvalidDataException("A stock history row refers to a Location or product outside this snapshot.");
            foreach (Guid locationId in stockHistoryLocationIds)
                if (!locationIds.Contains(locationId))
                    throw new InvalidDataException("A stock history row refers to a Location or product outside this snapshot.");

            if (hasMultipleLastCallsPerLocation)
                throw new InvalidDataException("A Location's last Call gaps name more than one Call.");

            // 1.6: a term names a tier and a product this snapshot carries; a held tier is one it carries; a break's product too.
            foreach (Guid tierId in referencedTierIds)
                if (!priceTiersIsPriceList.ContainsKey(tierId))
                    throw new InvalidDataException("A tier, term or break refers to something outside this snapshot.");
            foreach (Guid productId in pricingProductIds)
                if (!productIds.Contains(productId))
                    throw new InvalidDataException("A tier, term or break refers to something outside this snapshot.");
            foreach (Guid tierId in tierIdsWithNullFixedPrice)
                if (priceTiersIsPriceList.TryGetValue(tierId, out bool isPriceList) && isPriceList)
                    throw new InvalidDataException("A tier, term or break refers to something outside this snapshot.");

            // 1.7: a sent order is at a Location this snapshot carries; a despatch is of an Accepted sent order it carries.
            foreach (Guid locationId in sentOrderLocationIds)
                if (!locationIds.Contains(locationId))
                    throw new InvalidDataException("A sent order or despatch refers to something outside this snapshot.");
            foreach (Guid orderId in despatchOrderIds)
                if (!sentOrdersIsAccepted.TryGetValue(orderId, out bool isAccepted) || !isAccepted)
                    throw new InvalidDataException("A sent order or despatch refers to something outside this snapshot.");

            // 1.9: a removed line is on an Accepted sent order this snapshot carries.
            foreach (Guid orderId in removedLineOrderIds)
                if (!sentOrdersIsAccepted.TryGetValue(orderId, out bool isAccepted) || !isAccepted)
                    throw new InvalidDataException("A removed line refers to an order outside this snapshot.");
        }
    }

    /// <summary>Makes the staged generation the active one, keeping only the generation it replaces besides it.</summary>
    /// <remarks>What is kept is decided by the active pointer, never by <c>completed</c>: that is the tablet's clock, which can
    /// be set back, and ordering by it could retire the generation being activated.</remarks>
    private static void Activate(SqliteConnection connection, string generation, DateTimeOffset completed)
    {
        using (SqliteTransaction activation = connection.BeginTransaction())
        using (SqliteCommand activate = connection.CreateCommand())
        {
            activate.Transaction = activation;
            activate.CommandText = """
                UPDATE generations SET state='retired' WHERE state='complete' AND id NOT IN (SELECT generation FROM active);
                UPDATE generations SET state='complete', completed=$when WHERE id=$g;
                INSERT INTO active(singleton, generation) VALUES(1, $g)
                    ON CONFLICT(singleton) DO UPDATE SET generation=excluded.generation;
                """;
            activate.Parameters.AddWithValue("$g", generation);
            activate.Parameters.AddWithValue("$when", completed.ToString("O", CultureInfo.InvariantCulture));
            activate.ExecuteNonQuery();
            activation.Commit();
        }
    }

    /// <summary>Marks a failed import's generation retired. A storage failure here is left for the next open to tidy up.</summary>
    private static void TryRetireStaged(SqliteConnection connection, string generation)
    {
        try
        {
            using SqliteCommand retire = connection.CreateCommand();
            retire.CommandText = "UPDATE generations SET state='retired' WHERE id=$g AND state='staged'";
            retire.Parameters.AddWithValue("$g", generation);
            retire.ExecuteNonQuery();
        }
        catch (SqliteException) { }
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
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) return false;
            bool isReplacement = reader.ValueTextEquals("mainContactReplacement"u8);
            if (!reader.Read()) return false;
            if (!isReplacement)
            {
                reader.Skip();
                continue;
            }
            if (reader.TokenType != JsonTokenType.StartObject)
            {
                valid = false;
                reader.Skip();
                continue;
            }
            bool hasBooleanIsInactive = false;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                if (reader.TokenType != JsonTokenType.PropertyName) return false;
                bool isStatus = reader.ValueTextEquals("isInactive"u8);
                if (!reader.Read()) return false;
                if (isStatus)
                    hasBooleanIsInactive = reader.TokenType is JsonTokenType.True or JsonTokenType.False;
                reader.Skip();
            }
            valid = hasBooleanIsInactive;
        }
        return valid;
    }

    private static bool HasProductAttributeFields(ReadOnlySpan<byte> entity)
    {
        const int All = 0b11111;
        int mask = 0;
        var reader = new Utf8JsonReader(entity);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) return false;
            if (reader.ValueTextEquals("productId"u8)) mask |= 1 << 0;
            else if (reader.ValueTextEquals("position"u8)) mask |= 1 << 1;
            else if (reader.ValueTextEquals("name"u8)) mask |= 1 << 2;
            else if (reader.ValueTextEquals("value"u8)) mask |= 1 << 3;
            else if (reader.ValueTextEquals("isArchived"u8)) mask |= 1 << 4;
            if (mask == All) return true;
            if (!reader.Read()) return false;
            reader.Skip();
        }
        return mask == All;
    }

    private static bool HasStockHistoryFields(ReadOnlySpan<byte> entity)
    {
        const int All = 0b11;
        int mask = 0;
        var reader = new Utf8JsonReader(entity);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) return false;
            if (reader.ValueTextEquals("locationId"u8)) mask |= 1 << 0;
            else if (reader.ValueTextEquals("productId"u8)) mask |= 1 << 1;
            if (mask == All) return true;
            if (!reader.Read()) return false;
            reader.Skip();
        }
        return mask == All;
    }

    private static bool HasLastCallLowLineFields(ReadOnlySpan<byte> entity)
    {
        const int All = 0b1111;
        int mask = 0;
        var reader = new Utf8JsonReader(entity);
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return false;
        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            if (reader.TokenType != JsonTokenType.PropertyName) return false;
            if (reader.ValueTextEquals("locationId"u8)) mask |= 1 << 0;
            else if (reader.ValueTextEquals("callId"u8)) mask |= 1 << 1;
            else if (reader.ValueTextEquals("calledOn"u8)) mask |= 1 << 2;
            else if (reader.ValueTextEquals("productId"u8)) mask |= 1 << 3;
            if (mask == All) return true;
            if (!reader.Read()) return false;
            reader.Skip();
        }
        return mask == All;
    }

    /// <summary>Checks the manifest and returns the snapshot's minor version.</summary>
    private int Validate(SnapshotManifest manifest)
    {
        string[] version = (manifest.Version ?? "").Split('.');
        if (manifest.Schema != SnapshotContract.Schema || version.Length != 2
            || !int.TryParse(version[0], NumberStyles.None, CultureInfo.InvariantCulture, out int major)
            || !int.TryParse(version[1], NumberStyles.None, CultureInfo.InvariantCulture, out int minor)
            || !SnapshotStore.ReadableMajors.Contains(major))
            throw new InvalidDataException("This app cannot read the downloaded snapshot version.");
        if (manifest.RepSubject != workspace.RepSubject)
            throw new InvalidDataException("The downloaded snapshot belongs to another rep.");
        if (manifest.Counts is null || HasNegativeCounts(manifest.Counts) || HasUnsupportedFamilies(manifest.Counts, minor))
            throw new InvalidDataException("The snapshot manifest is invalid.");
        return minor;
    }

    private static bool HasNegativeCounts(SnapshotCounts counts) =>
        counts.Locations < 0 || counts.Categories < 0 || counts.Products < 0 || counts.BasePrices < 0
        || counts.ProductAttributes < 0 || counts.LastStockCheckLines < 0 || counts.RecentOrderLines < 0
        || counts.LastCallLowLines < 0 || counts.PriceTiers < 0 || counts.PriceTierTerms < 0
        || counts.CustomerTiers < 0 || counts.QuantityBreaks < 0 || counts.SentOrders < 0 || counts.OrderDespatches < 0
        || counts.RemovedLines < 0;

    private static bool HasUnsupportedFamilies(SnapshotCounts counts, int minor) =>
        (minor == 0 && counts.ProductAttributes != 0)
        || (minor < 3 && (counts.LastStockCheckLines != 0 || counts.RecentOrderLines != 0))
        || (minor < 4 && counts.LastCallLowLines != 0)
        || (minor < 6 && (counts.PriceTiers != 0 || counts.PriceTierTerms != 0 || counts.CustomerTiers != 0 || counts.QuantityBreaks != 0))
        || (minor < 7 && (counts.SentOrders != 0 || counts.OrderDespatches != 0))
        || (minor < 9 && counts.RemovedLines != 0);

    private static void Insert(ImportCommands commands, SqliteTransaction transaction, int minor, string family,
        ReadOnlySpan<byte> entity, Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements,
        Dictionary<Guid, StoredAvailability> availability, ImportReferences references)
    {
        switch (family)
        {
            case "lastStockCheckLines": InsertLastStockCheckLine(commands.LastStockCheckLines, transaction, entity, references); return;
            case "recentOrderLines": InsertRecentOrderLine(commands, transaction, minor, entity, references); return;
            case "lastCallLowLines": InsertLastCallLowLine(commands.LastCallLowLines, transaction, entity, references); return;
            case "sentOrders": InsertSentOrder(commands.SentOrders, transaction, entity, references); return;
            case "orderDespatches": InsertOrderDespatch(commands.OrderDespatches, transaction, entity, references); return;
            case "removedLines": InsertRemovedLine(commands.RemovedLines, transaction, entity, references); return;
            case "products":
                SnapshotProduct product = Entity(entity, SnapshotJsonContext.Default.SnapshotProduct);
                SnapshotStore.CollectAvailability(product, minor, availability);
                InsertProduct(commands.Products, transaction, product, references);
                return;
            case "locations": InsertLocation(commands.Locations, transaction, entity, contactReplacements, references); return;
            case "categories": InsertCategory(commands.Categories, transaction, entity); return;
            case "productAttributes": InsertProductAttribute(commands.ProductAttributes, transaction, entity, references); return;
            case "basePrices": InsertBasePrice(commands.BasePrices, transaction, entity); return;
            case "priceTiers": InsertPriceTier(commands.PriceTiers, transaction, entity, references); return;
            case "priceTierTerms": InsertPriceTierTerm(commands.PriceTierTerms, transaction, entity, references); return;
            case "customerTiers": InsertCustomerTier(commands.CustomerTiers, transaction, entity, references); return;
            case "quantityBreaks": InsertQuantityBreak(commands.QuantityBreaks, transaction, entity, references); return;
            default: throw new InvalidDataException("Unknown snapshot family.");
        }
    }

    private static string? Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static void InsertLocation(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements, ImportReferences references)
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
        references.AddLocation(location.Id);
    }

    private static void InsertCategory(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotCategory category = Entity(entity, SnapshotJsonContext.Default.SnapshotCategory);
        insert.Set(0, category.Id.ToString());
        insert.Set(1, category.ParentId?.ToString());
        insert.Set(2, category.Name);
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertProduct(PreparedInsert insert, SqliteTransaction transaction, SnapshotProduct product, ImportReferences references)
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
        references.AddProduct(product.Id);
    }

    private static void InsertProductAttribute(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
    {
        if (!HasProductAttributeFields(entity))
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
        references.AddProductAttribute(attribute.ProductId);
    }

    private static void InsertBasePrice(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity)
    {
        SnapshotBasePrice price = Entity(entity, SnapshotJsonContext.Default.SnapshotBasePrice);
        insert.Set(0, price.ProductId.ToString());
        insert.Set(1, price.EffectiveFrom.ToString("O", CultureInfo.InvariantCulture));
        insert.Set(2, Number(price.Amount));
        insert.For(transaction).ExecuteNonQuery();
    }

    private static void InsertLastStockCheckLine(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
    {
        if (!HasStockHistoryFields(entity))
            throw new InvalidDataException("A stock history row is missing a required field.");
        SnapshotStockCheckLine line = Entity(entity, SnapshotJsonContext.Default.SnapshotStockCheckLine);
        insert.Set(0, line.LocationId.ToString());
        insert.Set(1, line.ProductId.ToString());
        Run(insert.For(transaction), "A stock history row is repeated.");
        references.AddStockHistoryLine(line.LocationId, line.ProductId);
    }

    private static void InsertRecentOrderLine(ImportCommands commands, SqliteTransaction transaction, int minor, ReadOnlySpan<byte> entity,
        ImportReferences references)
    {
        if (!HasStockHistoryFields(entity))
            throw new InvalidDataException("A stock history row is missing a required field.");
        SnapshotRecentOrderLine line = Entity(entity, SnapshotJsonContext.Default.SnapshotRecentOrderLine);
        string locationId = line.LocationId.ToString();
        string productId = line.ProductId.ToString();
        PreparedInsert insert = commands.RecentOrderLines;
        insert.Set(0, locationId);
        insert.Set(1, productId);
        Run(insert.For(transaction), "A stock history row is repeated.");
        InsertQuantities(commands, transaction, minor, line, locationId, productId);
        references.AddStockHistoryLine(line.LocationId, line.ProductId);
    }

    private static void InsertLastCallLowLine(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
    {
        if (!HasLastCallLowLineFields(entity))
            throw new InvalidDataException("A last Call gap row is missing a required field.");
        SnapshotLastCallLowLine gap = Entity(entity, SnapshotJsonContext.Default.SnapshotLastCallLowLine);
        if (gap.CallId == Guid.Empty) throw new InvalidDataException("A last Call gap row is invalid.");
        insert.Set(0, gap.LocationId.ToString());
        insert.Set(1, gap.CallId.ToString());
        insert.Set(2, gap.CalledOn.ToString("O", CultureInfo.InvariantCulture));
        insert.Set(3, gap.ProductId.ToString());
        Run(insert.For(transaction), "A last Call gap row is repeated.");
        references.AddLastCallLowLine(gap.LocationId, gap.CallId, gap.CalledOn, gap.ProductId);
    }

    private static void InsertPriceTier(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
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
        references.AddPriceTier(tier.Id, tier.Shape);
    }

    private static void InsertPriceTierTerm(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
    {
        SnapshotPriceTierTerm term = Entity(entity, SnapshotJsonContext.Default.SnapshotPriceTierTerm);
        if ((term.PercentOff is null) == (term.FixedPrice is null) || term.PercentOff is <= 0m or >= 100m || term.FixedPrice is <= 0m)
            throw new InvalidDataException("A tier term row is invalid.");
        insert.Set(0, term.TierId.ToString());
        insert.Set(1, term.ProductId.ToString());
        insert.Set(2, Number(term.PercentOff));
        insert.Set(3, Number(term.FixedPrice));
        insert.For(transaction).ExecuteNonQuery();
        references.AddPriceTierTerm(term.TierId, term.ProductId, term.FixedPrice);
    }

    private static void InsertCustomerTier(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
    {
        SnapshotCustomerTier held = Entity(entity, SnapshotJsonContext.Default.SnapshotCustomerTier);
        insert.Set(0, held.CustomerId.ToString());
        insert.Set(1, held.TierId.ToString());
        insert.For(transaction).ExecuteNonQuery();
        references.AddCustomerTier(held.TierId);
    }

    private static void InsertQuantityBreak(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
    {
        SnapshotQuantityBreak quantityBreak = Entity(entity, SnapshotJsonContext.Default.SnapshotQuantityBreak);
        if (quantityBreak.FromQuantity <= 0m || quantityBreak.Price <= 0m) throw new InvalidDataException("A quantity break row is invalid.");
        insert.Set(0, quantityBreak.ProductId.ToString());
        insert.Set(1, quantityBreak.FromQuantity.ToString("0.############", CultureInfo.InvariantCulture));
        insert.Set(2, Number(quantityBreak.Price));
        insert.For(transaction).ExecuteNonQuery();
        references.AddQuantityBreak(quantityBreak.ProductId);
    }

    private static void InsertSentOrder(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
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
        references.AddSentOrder(sent.OrderId, sent.LocationId, sent.Status);
    }

    private static void InsertOrderDespatch(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
    {
        SnapshotOrderDespatch despatch = Entity(entity, SnapshotJsonContext.Default.SnapshotOrderDespatch);
        if (despatch.LineId == Guid.Empty || despatch.DespatchedOn == default || despatch.Quantity <= 0m)
            throw new InvalidDataException("An order despatch row is invalid.");
        insert.Set(0, despatch.OrderId.ToString());
        insert.Set(1, despatch.LineId.ToString());
        insert.Set(2, despatch.DespatchedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        insert.Set(3, despatch.Quantity.ToString("0.############", CultureInfo.InvariantCulture));
        Run(insert.For(transaction), "An order despatch row is repeated.");
        references.AddOrderDespatch(despatch.OrderId);
    }

    private static void InsertRemovedLine(PreparedInsert insert, SqliteTransaction transaction, ReadOnlySpan<byte> entity,
        ImportReferences references)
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
        references.AddRemovedLine(removed.OrderId);
    }

    // A row the snapshot repeats breaks a key: that is a damaged snapshot, not a storage fault.
    private static void Run(SqliteCommand insert, string repeated)
    {
        try { insert.ExecuteNonQuery(); }
        catch (SqliteException error) when (error.SqliteErrorCode == 19) { throw new InvalidDataException(repeated, error); }
    }

    // 1.5 (T-5.1.6): a recent order product's quantities, newest first. Required from 1.5 on, refused before it.
    private static void InsertQuantities(ImportCommands commands, SqliteTransaction transaction, int minor,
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
