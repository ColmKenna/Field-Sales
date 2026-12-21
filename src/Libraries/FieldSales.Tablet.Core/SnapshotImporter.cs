using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;

namespace FieldSales.Tablet.Core;

/// <summary>Streams, verifies, stages, and atomically activates downloaded snapshots.</summary>
internal sealed class SnapshotImporter(RepWorkspace workspace, TimeProvider clock)
{
    internal ActiveSnapshot Apply(string gzipPath, ExpectedSnapshot expected, SnapshotHooks hooks, CancellationToken ct)
    {
        using SqliteConnection connection = SnapshotSchema.Open(workspace.SnapshotPath);
        string generation = Guid.NewGuid().ToString("N");
        SnapshotManifest? manifest = null;
        Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements = [];
        Dictionary<Guid, StoredAvailability> availability = [];
        Dictionary<string, int> counts = SnapshotDocumentReader.Families.ToDictionary(family => family, _ => 0);
        SqliteTransaction? batch = null;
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
                SqliteEngine.Execute(connection, "PRAGMA synchronous=NORMAL");
                try
                {
                    new SnapshotDocumentReader(plain).Read(received =>
                    {
                        minor = Validate(received);
                        manifest = received;
                        using SqliteCommand create = connection.CreateCommand();
                        create.CommandText = "INSERT INTO generations(id, state, manifest) VALUES($id, 'staged', $manifest)";
                        create.Parameters.AddWithValue("$id", generation);
                        create.Parameters.AddWithValue("$manifest", JsonSerializer.Serialize(received, SnapshotContract.JsonOptions));
                        create.ExecuteNonQuery();
                    }, (family, entity) =>
                    {
                        ct.ThrowIfCancellationRequested();
                        batch ??= connection.BeginTransaction();
                        Insert(commands, batch, minor, family, entity, contactReplacements, availability);
                        counts[family]++;
                        if (++rows % SnapshotStore.BatchRows == 0)
                        {
                            batch.Commit(); batch.Dispose(); batch = null;
                            if (rows == SnapshotStore.BatchRows) hooks.AtBoundary?.Invoke("import");
                        }
                    }, ct);
                }
                catch (Exception failure) when (failure is JsonException or InvalidDataException)
                {
                    // A download that isn't the one the server hashed is reported as that, whatever it failed on.
                    batch?.Dispose(); batch = null;
                    if (!DownloadMatches(compressed, expected.GzipSha256)) throw DownloadHashMismatch(failure);
                    if (failure is JsonException) throw new InvalidDataException("The downloaded snapshot is malformed.", failure);
                    throw;
                }
                batch?.Commit(); batch?.Dispose(); batch = null;
                SqliteEngine.Execute(connection, "PRAGMA synchronous=FULL");
                if (!DownloadMatches(compressed, expected.GzipSha256)) throw DownloadHashMismatch(null);
                if (plain.FinishHash() != expected.PlainSha256)
                    throw new InvalidDataException("The downloaded snapshot does not match its content hash.");
            }
            VerifyCounts(manifest!.Counts, counts);
            VerifyReferences(connection, generation);
            SnapshotStore.WriteContactReplacements(connection, generation, manifest, contactReplacements);
            SnapshotStore.WriteAvailability(connection, generation, availability);
            // Keep only the old active copy's referenced shop identities before it can be retired.
            // The separate Unsent database is read, never rewritten, by a snapshot replacement.
            LocationRetention.BeforeActivation(workspace, connection);
            hooks.AtBoundary?.Invoke("before-activation");
            ct.ThrowIfCancellationRequested();
            DateTimeOffset completed = clock.GetUtcNow();
            Activate(connection, generation, completed);
            hooks.AtBoundary?.Invoke("after-activation");
            return new(generation, completed, manifest);
        }
        catch when (manifest is not null)
        {
            batch?.Dispose(); batch = null;
            // Never usable; deleted with the other retired generations. If storage itself failed, the next
            // open retires it instead, so the original error is never hidden.
            TryRetireStaged(connection, generation);
            throw;
        }
        finally { batch?.Dispose(); }
    }

    /// <summary>Reads what is left of the download, so the hash covers the whole file, and compares it. Call once.</summary>
    private static bool DownloadMatches(HashingReadStream compressed, string expectedSha256)
    {
        compressed.CopyTo(Stream.Null);
        return compressed.FinishHash() == expectedSha256;
    }

    private static InvalidDataException DownloadHashMismatch(Exception? failure) =>
        new("The downloaded snapshot does not match its hash.", failure);

    /// <summary>One insert command per family for a staged import, reused row after row so SQLite prepares each statement once.
    /// Each row gets fresh parameters; a family always sets the same command text, which keeps its prepared statement.</summary>
    private sealed class ImportCommands(SqliteConnection connection, string generation) : IDisposable
    {
        private readonly Dictionary<string, SqliteCommand> commands = [];

        public SqliteCommand For(string family, SqliteTransaction transaction)
        {
            if (!commands.TryGetValue(family, out SqliteCommand? command)) commands[family] = command = connection.CreateCommand();
            command.Transaction = transaction;
            command.Parameters.Clear();
            command.Parameters.AddWithValue("$g", generation);
            return command;
        }

        public void Dispose()
        {
            foreach (SqliteCommand command in commands.Values) command.Dispose();
        }
    }

    private static void VerifyCounts(SnapshotCounts declared, Dictionary<string, int> counts)
    {
        if (declared != new SnapshotCounts(counts["locations"], counts["categories"], counts["products"], counts["basePrices"],
                counts["productAttributes"], counts["lastStockCheckLines"], counts["recentOrderLines"], counts["lastCallLowLines"],
                counts["priceTiers"], counts["priceTierTerms"], counts["customerTiers"], counts["quantityBreaks"],
                counts["sentOrders"], counts["orderDespatches"], counts["removedLines"]))
            throw new InvalidDataException("The downloaded snapshot is incomplete: its counts do not match.");
    }

    /// <summary>Refuses a staged generation whose rows name a product, Location or tier it does not carry.</summary>
    private static void VerifyReferences(SqliteConnection connection, string generation)
    {
        using (SqliteCommand references = connection.CreateCommand())
        {
            references.CommandText = """
                SELECT EXISTS(SELECT 1 FROM product_attributes v LEFT JOIN products p
                    ON p.generation=v.generation AND p.id=v.product_id WHERE v.generation=$g AND p.id IS NULL)
                """;
            references.Parameters.AddWithValue("$g", generation);
            if ((long)references.ExecuteScalar()! != 0)
                throw new InvalidDataException("An attribute refers to a product outside this snapshot.");
            // History rows (1.3) and the last Call's gaps (1.4) must name a Location and a product this snapshot carries.
            foreach (string table in (string[])["last_stock_check_lines", "recent_order_lines", "last_call_low_lines"])
            {
                references.CommandText = $"""
                    SELECT EXISTS(SELECT 1 FROM {table} h
                        LEFT JOIN products p ON p.generation=h.generation AND p.id=h.product_id
                        LEFT JOIN locations l ON l.generation=h.generation AND l.id=h.location_id
                        WHERE h.generation=$g AND (p.id IS NULL OR l.id IS NULL))
                    """;
                if ((long)references.ExecuteScalar()! != 0)
                    throw new InvalidDataException("A stock history row refers to a Location or product outside this snapshot.");
            }
            references.CommandText = """
                SELECT EXISTS(SELECT 1 FROM last_call_low_lines WHERE generation=$g
                    GROUP BY location_id HAVING COUNT(DISTINCT call_id) > 1 OR COUNT(DISTINCT called_on) > 1)
                """;
            if ((long)references.ExecuteScalar()! != 0)
                throw new InvalidDataException("A Location's last Call gaps name more than one Call.");
            // 1.6: a term names a tier and a product this snapshot carries; a held tier is one it carries; a break's product too.
            references.CommandText = """
                SELECT EXISTS(SELECT 1 FROM price_tier_terms t
                    LEFT JOIN price_tiers r ON r.generation=t.generation AND r.id=t.tier_id
                    LEFT JOIN products p ON p.generation=t.generation AND p.id=t.product_id
                    WHERE t.generation=$g AND (r.id IS NULL OR p.id IS NULL))
                OR EXISTS(SELECT 1 FROM customer_tiers c LEFT JOIN price_tiers r ON r.generation=c.generation AND r.id=c.tier_id
                    WHERE c.generation=$g AND r.id IS NULL)
                OR EXISTS(SELECT 1 FROM quantity_breaks b LEFT JOIN products p ON p.generation=b.generation AND p.id=b.product_id
                    WHERE b.generation=$g AND p.id IS NULL)
                OR EXISTS(SELECT 1 FROM price_tier_terms t JOIN price_tiers r ON r.generation=t.generation AND r.id=t.tier_id
                    WHERE t.generation=$g AND r.shape='PriceList' AND t.fixed_price IS NULL)
                """;
            if ((long)references.ExecuteScalar()! != 0)
                throw new InvalidDataException("A tier, term or break refers to something outside this snapshot.");
            // 1.7: a sent order is at a Location this snapshot carries; a despatch is of an Accepted sent order it carries.
            references.CommandText = """
                SELECT EXISTS(SELECT 1 FROM sent_orders o LEFT JOIN locations l ON l.generation=o.generation AND l.id=o.location_id
                    WHERE o.generation=$g AND l.id IS NULL)
                OR EXISTS(SELECT 1 FROM order_despatches d
                    LEFT JOIN sent_orders o ON o.generation=d.generation AND o.order_id=d.order_id
                    WHERE d.generation=$g AND (o.order_id IS NULL OR o.status <> 'Accepted'))
                """;
            if ((long)references.ExecuteScalar()! != 0)
                throw new InvalidDataException("A sent order or despatch refers to something outside this snapshot.");
            // 1.9: a removed line is on an Accepted sent order this snapshot carries.
            references.CommandText = """
                SELECT EXISTS(SELECT 1 FROM removed_lines r
                    LEFT JOIN sent_orders o ON o.generation=r.generation AND o.order_id=r.order_id
                    WHERE r.generation=$g AND (o.order_id IS NULL OR o.status <> 'Accepted'))
                """;
            if ((long)references.ExecuteScalar()! != 0)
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
    private static void RegisterContactReplacement(JsonElement entity, SnapshotLocation location,
        Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements)
    {
        if (location.MainContactReplacement is not { } replacement) return;
        if (!entity.TryGetProperty("mainContactReplacement", out JsonElement replacementJson)
            || replacementJson.ValueKind != JsonValueKind.Object
            || !replacementJson.TryGetProperty("isInactive", out JsonElement status)
            || status.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
            || location.MainContact is not null || replacement.ContactId == Guid.Empty || string.IsNullOrWhiteSpace(replacement.Name))
            throw new InvalidDataException("A main-contact replacement must identify an outgoing contact and no active Main.");
        if (!contactReplacements.TryAdd(location.Id, replacement))
            throw new InvalidDataException("A main-contact replacement Location is repeated.");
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
        JsonElement entity, Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements,
        Dictionary<Guid, StoredAvailability> availability)
    {
        SqliteCommand insert = commands.For(family, transaction);
        switch (family)
        {
            case "lastStockCheckLines" or "recentOrderLines":
                InsertStockHistoryLine(commands, transaction, insert, minor, family, entity);
                return;
            case "lastCallLowLines": InsertLastCallLowLine(insert, entity); return;
            case "sentOrders": InsertSentOrder(insert, entity); return;
            case "orderDespatches": InsertOrderDespatch(insert, entity); return;
            case "removedLines": InsertRemovedLine(insert, entity); return;
            case "products":
                SnapshotProduct product = Entity<SnapshotProduct>(entity);
                SnapshotStore.CollectAvailability(product, minor, availability);
                InsertProduct(insert, product);
                insert.ExecuteNonQuery();
                return;
            default:
                PrepareReferenceInsert(insert, family, entity, contactReplacements);
                insert.ExecuteNonQuery();
                return;
        }
    }

    private static void PrepareReferenceInsert(SqliteCommand insert, string family, JsonElement entity,
        Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements)
    {
        switch (family)
        {
            case "locations": InsertLocation(insert, entity, contactReplacements); break;
            case "categories": InsertCategory(insert, entity); break;
            case "productAttributes": InsertProductAttribute(insert, entity); break;
            case "basePrices": InsertBasePrice(insert, entity); break;
            case "priceTiers": InsertPriceTier(insert, entity); break;
            case "priceTierTerms": InsertPriceTierTerm(insert, entity); break;
            case "customerTiers": InsertCustomerTier(insert, entity); break;
            case "quantityBreaks": InsertQuantityBreak(insert, entity); break;
            default: throw new InvalidDataException("Unknown snapshot family.");
        }
    }

    private static void Add(SqliteCommand insert, string name, object? value) =>
        insert.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string? Number(decimal? value) => value?.ToString(CultureInfo.InvariantCulture);

    private static void InsertLocation(SqliteCommand insert, JsonElement entity,
        Dictionary<Guid, SnapshotMainContactReplacement> contactReplacements)
    {
        SnapshotLocation location = Entity<SnapshotLocation>(entity);
        // The serializer doesn't enforce non-nullable members, so a row without its town arrives with a null Town.
        if (location.Town is null) throw new InvalidDataException("A Location row is missing its town.");
        RegisterContactReplacement(entity, location, contactReplacements);
        insert.CommandText = """
            INSERT INTO locations(generation, id, name, customer_id, customer_name, town_id, town_name, county_name, eircode, main_contact)
            VALUES($g, $id, $name, $customer, $customerName, $town, $townName, $county, $eircode, $contact)
            """;
        Add(insert, "$id", location.Id.ToString()); Add(insert, "$name", location.Name); Add(insert, "$customer", location.CustomerId.ToString());
        Add(insert, "$customerName", location.CustomerName); Add(insert, "$town", location.Town.Id.ToString()); Add(insert, "$townName", location.Town.Name);
        Add(insert, "$county", location.Town.CountyName); Add(insert, "$eircode", location.Eircode);
        Add(insert, "$contact", location.MainContact is null ? null : JsonSerializer.Serialize(location.MainContact, SnapshotContract.JsonOptions));
    }

    private static void InsertCategory(SqliteCommand insert, JsonElement entity)
    {
        SnapshotCategory category = Entity<SnapshotCategory>(entity);
        insert.CommandText = "INSERT INTO categories(generation, id, parent_id, name) VALUES($g, $id, $parent, $name)";
        Add(insert, "$id", category.Id.ToString()); Add(insert, "$parent", category.ParentId?.ToString()); Add(insert, "$name", category.Name);
    }

    private static void InsertProduct(SqliteCommand insert, SnapshotProduct product)
    {
        insert.CommandText = """
            INSERT INTO products(generation, id, code, name, category_id, unit, quantity_step, minimum_quantity, parent_product_id)
            VALUES($g, $id, $code, $name, $category, $unit, $step, $minimum, $parent)
            """;
        Add(insert, "$id", product.Id.ToString()); Add(insert, "$code", product.Code); Add(insert, "$name", product.Name);
        Add(insert, "$category", product.CategoryId.ToString()); Add(insert, "$unit", product.Unit); Add(insert, "$step", Number(product.QuantityStep));
        Add(insert, "$minimum", Number(product.MinimumQuantity)); Add(insert, "$parent", product.ParentProductId?.ToString());
    }

    private static void InsertProductAttribute(SqliteCommand insert, JsonElement entity)
    {
        if (new[] { "productId", "position", "name", "value", "isArchived" }.Any(field => !entity.TryGetProperty(field, out _)))
            throw new InvalidDataException("An attribute row is missing a required field.");
        SnapshotProductAttribute attribute = Entity<SnapshotProductAttribute>(entity);
        if (string.IsNullOrWhiteSpace(attribute.Name) || attribute.Value is null || attribute.Position < 0)
            throw new InvalidDataException("An attribute row is invalid.");
        insert.CommandText = """
            INSERT INTO product_attributes(generation, product_id, position, name, value, is_archived)
            VALUES($g, $product, $position, $name, $value, $archived)
            """;
        Add(insert, "$product", attribute.ProductId.ToString()); Add(insert, "$position", attribute.Position);
        Add(insert, "$name", attribute.Name); Add(insert, "$value", attribute.Value); Add(insert, "$archived", attribute.IsArchived ? 1 : 0);
    }

    private static void InsertBasePrice(SqliteCommand insert, JsonElement entity)
    {
        SnapshotBasePrice price = Entity<SnapshotBasePrice>(entity);
        insert.CommandText = "INSERT INTO base_prices(generation, product_id, effective_from, amount) VALUES($g, $product, $from, $amount)";
        Add(insert, "$product", price.ProductId.ToString()); Add(insert, "$from", price.EffectiveFrom.ToString("O", CultureInfo.InvariantCulture));
        Add(insert, "$amount", Number(price.Amount));
    }

    private static void InsertStockHistoryLine(ImportCommands commands, SqliteTransaction transaction, SqliteCommand insert,
        int minor, string family, JsonElement entity)
    {
        if (!entity.TryGetProperty("locationId", out _) || !entity.TryGetProperty("productId", out _))
            throw new InvalidDataException("A stock history row is missing a required field.");
        SnapshotStockCheckLine line = Entity<SnapshotStockCheckLine>(entity);
        insert.CommandText = $"""
            INSERT INTO {(family == "lastStockCheckLines" ? "last_stock_check_lines" : "recent_order_lines")}(generation, location_id, product_id)
            VALUES($g, $location, $product)
            """;
        Add(insert, "$location", line.LocationId.ToString()); Add(insert, "$product", line.ProductId.ToString());
        Run(insert, "A stock history row is repeated.");
        if (family == "recentOrderLines") InsertQuantities(commands, transaction, minor, entity, line);
    }

    private static void InsertLastCallLowLine(SqliteCommand insert, JsonElement entity)
    {
        if (new[] { "locationId", "callId", "calledOn", "productId" }.Any(field => !entity.TryGetProperty(field, out _)))
            throw new InvalidDataException("A last Call gap row is missing a required field.");
        SnapshotLastCallLowLine gap = Entity<SnapshotLastCallLowLine>(entity);
        if (gap.CallId == Guid.Empty) throw new InvalidDataException("A last Call gap row is invalid.");
        insert.CommandText = """
            INSERT INTO last_call_low_lines(generation, location_id, call_id, called_on, product_id)
            VALUES($g, $location, $call, $on, $product)
            """;
        Add(insert, "$location", gap.LocationId.ToString()); Add(insert, "$call", gap.CallId.ToString());
        Add(insert, "$on", gap.CalledOn.ToString("O", CultureInfo.InvariantCulture)); Add(insert, "$product", gap.ProductId.ToString());
        Run(insert, "A last Call gap row is repeated.");
    }

    private static void InsertPriceTier(SqliteCommand insert, JsonElement entity)
    {
        SnapshotPriceTier tier = Entity<SnapshotPriceTier>(entity);
        bool percentage = tier.Shape == SnapshotTierShapes.Percentage;
        if (tier.Id == Guid.Empty || string.IsNullOrWhiteSpace(tier.Name)
            || !(percentage ? tier.PercentOff is > 0m and < 100m : tier.Shape == SnapshotTierShapes.PriceList && tier.PercentOff is null))
            throw new InvalidDataException("A price tier row is invalid.");
        insert.CommandText = "INSERT INTO price_tiers(generation, id, name, shape, percent_off) VALUES($g, $id, $name, $shape, $percent)";
        Add(insert, "$id", tier.Id.ToString()); Add(insert, "$name", tier.Name); Add(insert, "$shape", tier.Shape); Add(insert, "$percent", Number(tier.PercentOff));
    }

    private static void InsertPriceTierTerm(SqliteCommand insert, JsonElement entity)
    {
        SnapshotPriceTierTerm term = Entity<SnapshotPriceTierTerm>(entity);
        if ((term.PercentOff is null) == (term.FixedPrice is null) || term.PercentOff is <= 0m or >= 100m || term.FixedPrice is <= 0m)
            throw new InvalidDataException("A tier term row is invalid.");
        insert.CommandText = """
            INSERT INTO price_tier_terms(generation, tier_id, product_id, percent_off, fixed_price)
            VALUES($g, $tier, $product, $percent, $fixed)
            """;
        Add(insert, "$tier", term.TierId.ToString()); Add(insert, "$product", term.ProductId.ToString());
        Add(insert, "$percent", Number(term.PercentOff)); Add(insert, "$fixed", Number(term.FixedPrice));
    }

    private static void InsertCustomerTier(SqliteCommand insert, JsonElement entity)
    {
        SnapshotCustomerTier held = Entity<SnapshotCustomerTier>(entity);
        insert.CommandText = "INSERT INTO customer_tiers(generation, customer_id, tier_id) VALUES($g, $customer, $tier)";
        Add(insert, "$customer", held.CustomerId.ToString()); Add(insert, "$tier", held.TierId.ToString());
    }

    private static void InsertQuantityBreak(SqliteCommand insert, JsonElement entity)
    {
        SnapshotQuantityBreak quantityBreak = Entity<SnapshotQuantityBreak>(entity);
        if (quantityBreak.FromQuantity <= 0m || quantityBreak.Price <= 0m) throw new InvalidDataException("A quantity break row is invalid.");
        insert.CommandText = "INSERT INTO quantity_breaks(generation, product_id, from_quantity, price) VALUES($g, $product, $from, $price)";
        Add(insert, "$product", quantityBreak.ProductId.ToString());
        Add(insert, "$from", quantityBreak.FromQuantity.ToString("0.############", CultureInfo.InvariantCulture));
        Add(insert, "$price", Number(quantityBreak.Price));
    }

    private static void InsertSentOrder(SqliteCommand insert, JsonElement entity)
    {
        SnapshotSentOrder sent = Entity<SnapshotSentOrder>(entity);
        if (sent.OrderId == Guid.Empty || !SnapshotOrderStatuses.All.Contains(sent.Status)
            || (sent.RejectionReason is not null && (sent.Status != SnapshotOrderStatuses.Rejected || string.IsNullOrWhiteSpace(sent.RejectionReason)
                || sent.RejectionReason.Length > SnapshotStore.MaximumRejectionReasonLength)))
            throw new InvalidDataException("A sent order row is invalid.");
        insert.CommandText = """
            INSERT INTO sent_orders(generation, order_id, location_id, status, rejection_reason, taken_on)
            VALUES($g, $order, $location, $status, $reason, $taken)
            """;
        Add(insert, "$order", sent.OrderId.ToString()); Add(insert, "$location", sent.LocationId.ToString()); Add(insert, "$status", sent.Status);
        Add(insert, "$reason", sent.RejectionReason);
        Add(insert, "$taken", sent.TakenOn?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Run(insert, "A sent order row is repeated.");
    }

    private static void InsertOrderDespatch(SqliteCommand insert, JsonElement entity)
    {
        SnapshotOrderDespatch despatch = Entity<SnapshotOrderDespatch>(entity);
        if (despatch.LineId == Guid.Empty || despatch.DespatchedOn == default || despatch.Quantity <= 0m)
            throw new InvalidDataException("An order despatch row is invalid.");
        insert.CommandText = """
            INSERT INTO order_despatches(generation, order_id, line_id, despatched_on, quantity) VALUES($g, $order, $line, $on, $quantity)
            """;
        Add(insert, "$order", despatch.OrderId.ToString()); Add(insert, "$line", despatch.LineId.ToString());
        Add(insert, "$on", despatch.DespatchedOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(insert, "$quantity", despatch.Quantity.ToString("0.############", CultureInfo.InvariantCulture));
        Run(insert, "An order despatch row is repeated.");
    }

    private static void InsertRemovedLine(SqliteCommand insert, JsonElement entity)
    {
        SnapshotRemovedLine removed = Entity<SnapshotRemovedLine>(entity);
        if (removed.OrderId == Guid.Empty || removed.LineId == Guid.Empty || string.IsNullOrWhiteSpace(removed.ProductName)
            || string.IsNullOrWhiteSpace(removed.Reason) || removed.RemovedUtc == default || removed.ToldUtc == default(DateTimeOffset))
            throw new InvalidDataException("A removed line row is invalid.");
        insert.CommandText = """
            INSERT INTO removed_lines(generation, order_id, line_id, product_name, reason, removed_utc, told_utc)
            VALUES($g, $order, $line, $product, $reason, $removed, $told)
            """;
        Add(insert, "$order", removed.OrderId.ToString()); Add(insert, "$line", removed.LineId.ToString());
        Add(insert, "$product", removed.ProductName); Add(insert, "$reason", removed.Reason);
        Add(insert, "$removed", removed.RemovedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Add(insert, "$told", removed.ToldUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        Run(insert, "A removed line row is repeated.");
    }

    // A row the snapshot repeats breaks a key: that is a damaged snapshot, not a storage fault.
    private static void Run(SqliteCommand insert, string repeated)
    {
        try { insert.ExecuteNonQuery(); }
        catch (SqliteException error) when (error.SqliteErrorCode == 19) { throw new InvalidDataException(repeated, error); }
    }

    // 1.5 (T-5.1.6): a recent order product's quantities, newest first. Required from 1.5 on, refused before it.
    private static void InsertQuantities(ImportCommands commands, SqliteTransaction transaction, int minor,
        JsonElement entity, SnapshotStockCheckLine line)
    {
        bool present = entity.TryGetProperty("quantities", out JsonElement json) && json.ValueKind != JsonValueKind.Null;
        if (present != (minor >= 5))
            throw new InvalidDataException(minor >= 5 ? "A recent order row is missing its quantities." : "A recent order row has quantities this version doesn't carry.");
        if (!present) return;
        IReadOnlyList<SnapshotOrderedQuantity> quantities = Entity<SnapshotRecentOrderLine>(entity).Quantities ?? [];
        if (quantities.Count == 0 || quantities.Any(each => each is null || each.Quantity <= 0m || string.IsNullOrWhiteSpace(each.Unit)))
            throw new InvalidDataException("A recent order row's quantities are invalid.");
        for (int position = 0; position < quantities.Count; position++)
        {
            SqliteCommand insert = commands.For("recentOrderQuantities", transaction);
            insert.CommandText = """
                INSERT INTO recent_order_quantities(generation, location_id, product_id, position, quantity, unit)
                VALUES($g, $location, $product, $position, $quantity, $unit)
                """;
            insert.Parameters.AddWithValue("$location", line.LocationId.ToString());
            insert.Parameters.AddWithValue("$product", line.ProductId.ToString());
            insert.Parameters.AddWithValue("$position", position);
            insert.Parameters.AddWithValue("$quantity", quantities[position].Quantity.ToString(CultureInfo.InvariantCulture));
            insert.Parameters.AddWithValue("$unit", quantities[position].Unit);
            insert.ExecuteNonQuery();
        }
    }

    private static T Entity<T>(JsonElement entity) =>
        entity.Deserialize<T>(SnapshotContract.JsonOptions) ?? throw new InvalidDataException("A snapshot entry is empty.");
}
