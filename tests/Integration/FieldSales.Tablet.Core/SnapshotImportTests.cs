using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FieldSales.Snapshot.Contracts;
using Microsoft.Data.Sqlite;
using SQLitePCL;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>The staged import (SnapshotStore.Apply): it reads the downloaded file once, hashing it as it decompresses, and
/// imports in batches of <see cref="SnapshotStore.BatchRows"/> rows.</summary>
[Trait("Category", "Integration")]
public sealed class SnapshotImportTests : IDisposable
{
    private readonly TestTablet tablet = new();
    public void Dispose() => tablet.Dispose();

    private SnapshotStore Store() => new(tablet.Workspace(), tablet.Clock);

    [Theory]
    [InlineData("byte-flipped")]
    [InlineData("bytes-appended")]
    public async Task Should_RefuseTheDownloadAndKeepTheOldSnapshot_When_TheFileNoLongerMatchesItsHash(string damage)
    {
        ActiveSnapshot old = await tablet.SyncAsync(Snapshots.Build("colm", locations: 2, products: 20));
        EncodedSnapshot next = EncodedSnapshot.From(Snapshots.Build("colm", locations: 3, products: 30, label: "N"));
        byte[] file = damage == "byte-flipped" ? [.. next.Gzip] : [.. next.Gzip, .. "trailing"u8.ToArray()];
        if (damage == "byte-flipped") file[file.Length / 2] ^= 0x5A;
        string gzip = Path.Combine(tablet.Root, "next.gz");
        await File.WriteAllBytesAsync(gzip, file);

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => Store().ApplyAsync(gzip, next.Expected));

        Assert.Equal("The downloaded snapshot does not match its hash.", refused.Message);
        Assert.Equal(old.Generation, Store().ReadActive()!.Generation);
        Assert.DoesNotContain(Store().Generations(), row => row.State == "staged");
    }

    [Fact]
    public async Task Should_ImportEveryRow_When_TheSnapshotSpansSeveralBatches()
    {
        TabletSnapshot large = Snapshots.Build("colm", locations: 3, products: 1500);
        Assert.True(large.Products.Count + large.BasePrices.Count > 2 * SnapshotStore.BatchRows);
        EncodedSnapshot encoded = EncodedSnapshot.From(large);
        string gzip = Path.Combine(tablet.Root, "large.gz");
        Directory.CreateDirectory(tablet.Root);
        await File.WriteAllBytesAsync(gzip, encoded.Gzip);

        ActiveSnapshot active = await Store().ApplyAsync(gzip, encoded.Expected);

        Assert.Equal(large.Manifest.Counts, active.Manifest.Counts);
        Assert.Equal(large.Locations.Count + large.Categories.Count + large.Products.Count + large.BasePrices.Count,
            Store().Generations().Single(row => row.Generation == active.Generation).Rows);
    }

    [Fact]
    public async Task Should_CountRowsAcrossAllChildTables_When_QueryingGenerations()
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        Guid locationId = baseline.Locations[0].Id;
        Guid customerId = baseline.Locations[0].CustomerId;
        Guid productId = baseline.Products[0].Id;
        Guid tierId = Guid.NewGuid();
        Guid orderId = Guid.NewGuid();
        Guid lineId = Guid.NewGuid();
        Guid removedLineId = Guid.NewGuid();

        TabletSnapshot full = baseline with
        {
            ProductAttributes = [new(productId, 0, "Pack", "Box", false)],
            LastStockCheckLines = [new(locationId, productId)],
            RecentOrderLines = [new(locationId, productId, [new(6m, "Each")])],
            LastCallLowLines = [new(locationId, Guid.NewGuid(), new DateOnly(2026, 9, 28), productId)],
            PriceTiers = [new(tierId, "Gold", SnapshotTierShapes.Percentage, 10m)],
            PriceTierTerms = [new(tierId, productId, 15m, null)],
            CustomerTiers = [new(customerId, tierId)],
            QuantityBreaks = [new(productId, 10m, 2.00m)],
            SentOrders = [new(orderId, locationId, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 30))],
            OrderDespatches = [new(orderId, lineId, new DateOnly(2026, 10, 1), 6m)],
            RemovedLines = [new(orderId, removedLineId, "Widget", "no longer available", new DateTimeOffset(2026, 9, 30, 12, 0, 0, TimeSpan.Zero), null)],
            Manifest = baseline.Manifest with
            {
                Counts = baseline.Manifest.Counts with
                {
                    ProductAttributes = 1,
                    LastStockCheckLines = 1,
                    RecentOrderLines = 1,
                    LastCallLowLines = 1,
                    PriceTiers = 1,
                    PriceTierTerms = 1,
                    CustomerTiers = 1,
                    QuantityBreaks = 1,
                    SentOrders = 1,
                    OrderDespatches = 1,
                    RemovedLines = 1
                }
            }
        };

        ActiveSnapshot active = await tablet.SyncAsync(full);

        // 1 location + 2 categories + 1 product + 1 base price + 1 attribute + 1 stock check + 1 recent order + 1 quantity
        // + 1 last call low + 1 price tier + 1 tier term + 1 customer tier + 1 quantity break + 1 sent order + 1 despatch + 1 removed line = 17 rows
        long expectedRows = full.Locations.Count + full.Categories.Count + full.Products.Count + full.BasePrices.Count
            + full.ProductAttributes!.Count + full.LastStockCheckLines!.Count + full.RecentOrderLines!.Count
            + full.RecentOrderLines[0].Quantities!.Count + full.LastCallLowLines!.Count
            + full.PriceTiers!.Count + full.PriceTierTerms!.Count + full.CustomerTiers!.Count + full.QuantityBreaks!.Count
            + full.SentOrders!.Count + full.OrderDespatches!.Count + full.RemovedLines!.Count;

        Assert.Equal(expectedRows, Store().Generations().Single(row => row.Generation == active.Generation).Rows);

        // Two more syncs retire the full generation; purging removes all 16 child tables and the generation row.
        await tablet.SyncAsync(Snapshots.Build("colm", locations: 1, products: 1, label: "B", version: SnapshotContract.CurrentVersion));
        await tablet.SyncAsync(Snapshots.Build("colm", locations: 1, products: 1, label: "C", version: SnapshotContract.CurrentVersion));
        Assert.Contains(Store().Generations(), row => row.Generation == active.Generation && row.State == "retired" && row.Rows == expectedRows);

        await Store().PurgeRetiredAsync();
        Assert.DoesNotContain(Store().Generations(), row => row.Generation == active.Generation);
    }

    private async Task<ActiveSnapshot> ApplyJsonAsync(JsonObject json, string version)
    {
        EncodedSnapshot encoded = EncodedSnapshot.FromJson(Encoding.UTF8.GetBytes(json.ToJsonString()), version);
        string gzip = Path.Combine(tablet.Root, $"{Guid.NewGuid():N}.gz");
        Directory.CreateDirectory(tablet.Root);
        await File.WriteAllBytesAsync(gzip, encoded.Gzip);
        return await Store().ApplyAsync(gzip, encoded.Expected);
    }

    private static TabletSnapshot SnapshotWithRequiredFieldFamilies()
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        Guid locationId = baseline.Locations[0].Id;
        Guid productId = baseline.Products[0].Id;
        return baseline with
        {
            ProductAttributes = [new(productId, 0, "Pack", "Box", false)],
            LastStockCheckLines = [new(locationId, productId)],
            RecentOrderLines = [new(locationId, productId, [new(6m, "Each")])],
            LastCallLowLines = [new(locationId, Guid.NewGuid(), new DateOnly(2026, 9, 28), productId)],
            Manifest = baseline.Manifest with
            {
                Counts = baseline.Manifest.Counts with
                {
                    ProductAttributes = 1,
                    LastStockCheckLines = 1,
                    RecentOrderLines = 1,
                    LastCallLowLines = 1
                }
            }
        };
    }

    [Theory]
    [InlineData("productAttributes", "productId", "An attribute row is missing a required field.")]
    [InlineData("productAttributes", "position", "An attribute row is missing a required field.")]
    [InlineData("productAttributes", "isArchived", "An attribute row is missing a required field.")]
    [InlineData("lastStockCheckLines", "locationId", "A stock history row is missing a required field.")]
    [InlineData("lastStockCheckLines", "productId", "A stock history row is missing a required field.")]
    [InlineData("recentOrderLines", "locationId", "A stock history row is missing a required field.")]
    [InlineData("recentOrderLines", "productId", "A stock history row is missing a required field.")]
    [InlineData("lastCallLowLines", "locationId", "A last Call gap row is missing a required field.")]
    [InlineData("lastCallLowLines", "callId", "A last Call gap row is missing a required field.")]
    [InlineData("lastCallLowLines", "calledOn", "A last Call gap row is missing a required field.")]
    [InlineData("lastCallLowLines", "productId", "A last Call gap row is missing a required field.")]
    public async Task Should_RefuseSnapshot_When_ARequiredValueTypeFieldIsOmitted(string family, string omittedField, string expectedMessage)
    {
        JsonObject json = JsonSerializer.SerializeToNode(SnapshotWithRequiredFieldFamilies(), SnapshotContract.JsonOptions)!.AsObject();
        json[family]![0]!.AsObject().Remove(omittedField);

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, SnapshotContract.CurrentVersion));

        Assert.Equal(expectedMessage, refused.Message);
    }

    [Theory]
    [InlineData("missing-isInactive", "A main-contact replacement must identify an outgoing contact and no active Main.")]
    [InlineData("null-isInactive", "The downloaded snapshot is malformed.")]
    [InlineData("string-isInactive", "The downloaded snapshot is malformed.")]
    [InlineData("wrong-case-container", "A main-contact replacement must identify an outgoing contact and no active Main.")]
    public async Task Should_RefuseSnapshot_When_MainContactReplacementIsInactiveIsInvalid(string fault, string expectedMessage)
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: "1.2");
        TabletSnapshot withGap = baseline with
        {
            Locations = [baseline.Locations[0] with
            {
                MainContact = null,
                MainContactReplacement = new(baseline.Locations[0].MainContact!.Id, "Mary Walsh", true)
            }]
        };
        JsonObject json = JsonSerializer.SerializeToNode(withGap, SnapshotContract.JsonOptions)!.AsObject();
        JsonObject location = json["locations"]![0]!.AsObject();
        JsonObject replacement = location["mainContactReplacement"]!.AsObject();
        switch (fault)
        {
            case "missing-isInactive": replacement.Remove("isInactive"); break;
            case "null-isInactive": replacement["isInactive"] = null; break;
            case "string-isInactive": replacement["isInactive"] = "true"; break;
            case "wrong-case-container":
                location.Remove("mainContactReplacement");
                location["MainContactReplacement"] = replacement;
                break;
        }

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, "1.2"));

        Assert.Equal(expectedMessage, refused.Message);
    }

    [Theory]
    [InlineData("1.4", "omitted", null)]
    [InlineData("1.4", "null", null)]
    [InlineData("1.4", "present", "A recent order row has quantities this version doesn't carry.")]
    [InlineData("1.5", "omitted", "A recent order row is missing its quantities.")]
    [InlineData("1.5", "null", "A recent order row is missing its quantities.")]
    [InlineData("1.5", "empty", "A recent order row's quantities are invalid.")]
    [InlineData("1.5", "present", null)]
    public async Task Should_EnforceRecentOrderQuantitiesContract_When_ImportingVersion14Versus15(string version, string quantitiesState, string? expectedError)
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: version);
        Guid locationId = baseline.Locations[0].Id;
        Guid productId = baseline.Products[0].Id;
        TabletSnapshot snapshot = baseline with
        {
            RecentOrderLines = [new(locationId, productId, [new(12m, "Each"), new(6m, "Each")])],
            Manifest = baseline.Manifest with { Counts = baseline.Manifest.Counts with { RecentOrderLines = 1 } }
        };
        JsonObject json = JsonSerializer.SerializeToNode(snapshot, SnapshotContract.JsonOptions)!.AsObject();
        JsonObject row = json["recentOrderLines"]![0]!.AsObject();
        switch (quantitiesState)
        {
            case "omitted": row.Remove("quantities"); break;
            case "null": row["quantities"] = null; break;
            case "empty": row["quantities"] = new JsonArray(); break;
        }

        if (expectedError is not null)
        {
            InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, version));
            Assert.Equal(expectedError, refused.Message);
            return;
        }

        ActiveSnapshot active = await ApplyJsonAsync(json, version);
        IReadOnlyDictionary<Guid, IReadOnlyList<OrderedQuantity>> stored = Store().ReadOrderedQuantities(active.Generation, locationId);
        if (version == "1.4")
            Assert.Empty(stored);
        else
            Assert.Equal([new OrderedQuantity(12m, "Each"), new OrderedQuantity(6m, "Each")], stored[productId]);
    }

    [Fact]
    public async Task Should_RefuseNonObjectEntryAndSkipUnknownAdditiveFields_When_StreamingUtf8Rows()
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        JsonObject validWithFutureFields = JsonSerializer.SerializeToNode(baseline, SnapshotContract.JsonOptions)!.AsObject();
        validWithFutureFields["futureScalar"] = "ignored";
        validWithFutureFields["futureArray"] = new JsonArray(new JsonObject { ["id"] = 1, ["nested"] = new JsonArray(1, 2, 3) });

        ActiveSnapshot active = await ApplyJsonAsync(validWithFutureFields, SnapshotContract.CurrentVersion);
        Assert.Equal(baseline.Manifest.Counts, active.Manifest.Counts);

        JsonObject nonObjectEntry = JsonSerializer.SerializeToNode(baseline, SnapshotContract.JsonOptions)!.AsObject();
        nonObjectEntry["products"]!.AsArray()[0] = 42;
        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(nonObjectEntry, SnapshotContract.CurrentVersion));
        Assert.Equal("A snapshot entry must be an object.", refused.Message);
    }

    [Fact]
    public async Task Should_StageInOneTransactionWithoutLeftJoinScansAndRestorePragmasBeforeActivation()
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 3, products: 1500, pricesPerProduct: 2, version: SnapshotContract.CurrentVersion);
        Assert.True(baseline.Products.Count + baseline.BasePrices.Count > 2 * SnapshotStore.BatchRows);
        Guid locationId = baseline.Locations[0].Id;
        Guid customerId = baseline.Locations[0].CustomerId;
        Guid productId = baseline.Products[0].Id;
        Guid tierId = Guid.NewGuid();
        Guid orderId = Guid.NewGuid();

        TabletSnapshot full = baseline with
        {
            ProductAttributes = [new(productId, 0, "Pack", "Box", false)],
            LastStockCheckLines = [new(locationId, productId)],
            RecentOrderLines = [new(locationId, productId, [new(6m, "Each")])],
            LastCallLowLines = [new(locationId, Guid.NewGuid(), new DateOnly(2026, 9, 28), productId)],
            PriceTiers = [new(tierId, "Gold", SnapshotTierShapes.Percentage, 10m)],
            PriceTierTerms = [new(tierId, productId, 15m, null)],
            CustomerTiers = [new(customerId, tierId)],
            QuantityBreaks = [new(productId, 10m, 2.00m)],
            SentOrders = [new(orderId, locationId, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 30))],
            OrderDespatches = [new(orderId, Guid.NewGuid(), new DateOnly(2026, 10, 1), 6m)],
            RemovedLines = [new(orderId, Guid.NewGuid(), "Widget", "no longer available", new DateTimeOffset(2026, 9, 30, 12, 0, 0, TimeSpan.Zero), null)],
            Manifest = baseline.Manifest with
            {
                Counts = baseline.Manifest.Counts with
                {
                    ProductAttributes = 1,
                    LastStockCheckLines = 1,
                    RecentOrderLines = 1,
                    LastCallLowLines = 1,
                    PriceTiers = 1,
                    PriceTierTerms = 1,
                    CustomerTiers = 1,
                    QuantityBreaks = 1,
                    SentOrders = 1,
                    OrderDespatches = 1,
                    RemovedLines = 1
                }
            }
        };

        EncodedSnapshot encoded = EncodedSnapshot.From(full);
        string gzip = Path.Combine(tablet.Root, "single-tx.gz");
        Directory.CreateDirectory(tablet.Root);
        await File.WriteAllBytesAsync(gzip, encoded.Gzip);

        List<string> tracedSql = [];
        (long ForeignKeys, long Synchronous, long WalAutocheckpoint)? pragmasAtImport = null;
        (long ForeignKeys, long Synchronous, long WalAutocheckpoint)? pragmasBeforeActivation = null;
        long? committedChildRowsAtImport = null;

        SnapshotHooks hooks = new()
        {
            OnConnectionOpened = connection =>
            {
                raw.sqlite3_trace(connection.Handle!, (_, statement) => tracedSql.Add(statement.utf8_to_string()), null);
            },
            AtConnectionBoundary = (boundary, connection) =>
            {
                if (boundary == "import")
                {
                    pragmasAtImport = ReadPragmas(connection);
                    // In WAL mode, a second reader sees only committed transactions: 0 child rows proves all 2,000 rows are still in one uncommitted staging transaction.
                    using SqliteConnection reader = SnapshotSchema.Open(tablet.Workspace().SnapshotPath);
                    using SqliteCommand count = reader.CreateCommand();
                    count.CommandText = """
                        SELECT (SELECT COUNT(*) FROM locations l JOIN generations g ON g.id=l.generation WHERE g.state='staged')
                             + (SELECT COUNT(*) FROM categories c JOIN generations g ON g.id=c.generation WHERE g.state='staged')
                             + (SELECT COUNT(*) FROM products p JOIN generations g ON g.id=p.generation WHERE g.state='staged')
                             + (SELECT COUNT(*) FROM base_prices b JOIN generations g ON g.id=b.generation WHERE g.state='staged')
                        """;
                    committedChildRowsAtImport = (long)count.ExecuteScalar()!;
                }
                else if (boundary == "before-activation")
                {
                    pragmasBeforeActivation = ReadPragmas(connection);
                }
            }
        };

        ActiveSnapshot active = await Store().ApplyAsync(gzip, encoded.Expected, hooks);

        Assert.Equal(full.Manifest.Counts, active.Manifest.Counts);
        Assert.Equal((0L, 1L, 0L), pragmasAtImport);
        Assert.Equal(0L, committedChildRowsAtImport);
        Assert.Equal((1L, 2L, 1000L), pragmasBeforeActivation);
        Assert.DoesNotContain(tracedSql, sql => sql.Contains("LEFT JOIN", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, tracedSql.Count(sql => sql.TrimStart().StartsWith("BEGIN", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(2, tracedSql.Count(sql => sql.TrimStart().StartsWith("COMMIT", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task Should_RestoreDurabilityPragmas_When_StagedImportIsCancelled()
    {
        TabletSnapshot large = Snapshots.Build("colm", locations: 3, products: 1500, pricesPerProduct: 2, version: SnapshotContract.CurrentVersion);
        EncodedSnapshot encoded = EncodedSnapshot.From(large);
        string gzip = Path.Combine(tablet.Root, "cancel-pragmas.gz");
        Directory.CreateDirectory(tablet.Root);
        await File.WriteAllBytesAsync(gzip, encoded.Gzip);

        List<string> tracedSql = [];
        using CancellationTokenSource cancel = new();
        SnapshotHooks hooks = new()
        {
            OnConnectionOpened = connection =>
            {
                raw.sqlite3_trace(connection.Handle!, (_, statement) => tracedSql.Add(statement.utf8_to_string()), null);
            },
            AtBoundary = boundary => { if (boundary == "import") cancel.Cancel(); }
        };

        await Assert.ThrowsAsync<OperationCanceledException>(() => Store().ApplyAsync(gzip, encoded.Expected, hooks, cancel.Token));

        int disableIndex = tracedSql.FindLastIndex(sql => sql.Contains("PRAGMA foreign_keys=OFF", StringComparison.OrdinalIgnoreCase));
        int restoreFullIndex = tracedSql.FindLastIndex(sql => sql.Contains("PRAGMA synchronous=FULL", StringComparison.OrdinalIgnoreCase));
        int restoreFkIndex = tracedSql.FindLastIndex(sql => sql.Contains("PRAGMA foreign_keys=ON", StringComparison.OrdinalIgnoreCase));
        int restoreWalIndex = tracedSql.FindLastIndex(sql => sql.Contains("PRAGMA wal_autocheckpoint=1000", StringComparison.OrdinalIgnoreCase));
        Assert.True(disableIndex >= 0);
        Assert.True(restoreFullIndex > disableIndex);
        Assert.True(restoreFkIndex > disableIndex);
        Assert.True(restoreWalIndex > disableIndex);
    }

    public static TheoryData<string, string, bool> InvalidReferenceCases()
    {
        (string Fault, string ExpectedMessage)[] cases =
        [
            ("productAttributes-missing-product", "An attribute refers to a product outside this snapshot."),
            ("lastStockCheckLines-missing-product", "A stock history row refers to a Location or product outside this snapshot."),
            ("lastStockCheckLines-missing-location", "A stock history row refers to a Location or product outside this snapshot."),
            ("recentOrderLines-missing-product", "A stock history row refers to a Location or product outside this snapshot."),
            ("recentOrderLines-missing-location", "A stock history row refers to a Location or product outside this snapshot."),
            ("lastCallLowLines-missing-product", "A stock history row refers to a Location or product outside this snapshot."),
            ("lastCallLowLines-missing-location", "A stock history row refers to a Location or product outside this snapshot."),
            ("lastCallLowLines-multiple-callIds", "A Location's last Call gaps name more than one Call."),
            ("lastCallLowLines-multiple-calledOn", "A Location's last Call gaps name more than one Call."),
            ("priceTierTerms-missing-tier", "A tier, term or break refers to something outside this snapshot."),
            ("priceTierTerms-missing-product", "A tier, term or break refers to something outside this snapshot."),
            ("priceTierTerms-priceList-null-fixedPrice", "A tier, term or break refers to something outside this snapshot."),
            ("customerTiers-missing-tier", "A tier, term or break refers to something outside this snapshot."),
            ("quantityBreaks-missing-product", "A tier, term or break refers to something outside this snapshot."),
            ("sentOrders-missing-location", "A sent order or despatch refers to something outside this snapshot."),
            ("orderDespatches-missing-order", "A sent order or despatch refers to something outside this snapshot."),
            ("orderDespatches-non-accepted-order", "A sent order or despatch refers to something outside this snapshot."),
            ("removedLines-missing-order", "A removed line refers to an order outside this snapshot."),
            ("removedLines-non-accepted-order", "A removed line refers to an order outside this snapshot.")
        ];

        TheoryData<string, string, bool> data = [];
        foreach ((string fault, string expectedMessage) in cases)
        {
            data.Add(fault, expectedMessage, false);
            data.Add(fault, expectedMessage, true);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(InvalidReferenceCases))]
    public async Task Should_RejectInvalidCrossTableReferences_EvenWhenChildFamiliesAppearBeforeParents(
        string fault, string expectedMessage, bool childFamiliesFirst)
    {
        TabletSnapshot snapshot = BuildFullReferenceSnapshot(fault);
        JsonObject json = JsonSerializer.SerializeToNode(snapshot, SnapshotContract.JsonOptions)!.AsObject();
        if (childFamiliesFirst) json = ReorderChildFamiliesFirst(json);

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, SnapshotContract.CurrentVersion));

        Assert.Equal(expectedMessage, refused.Message);
        Assert.DoesNotContain(Store().Generations(), row => row.State == "staged");
    }

    [Fact]
    public async Task Should_AcceptValidReferences_When_ChildFamiliesAppearBeforeParentFamilies()
    {
        TabletSnapshot valid = BuildFullReferenceSnapshot(fault: null);
        JsonObject json = ReorderChildFamiliesFirst(JsonSerializer.SerializeToNode(valid, SnapshotContract.JsonOptions)!.AsObject());

        ActiveSnapshot active = await ApplyJsonAsync(json, SnapshotContract.CurrentVersion);

        Assert.Equal(valid.Manifest.Counts, active.Manifest.Counts);
    }

    private static (long ForeignKeys, long Synchronous, long WalAutocheckpoint) ReadPragmas(SqliteConnection connection)
    {
        long Read(string pragma)
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = pragma;
            return (long)command.ExecuteScalar()!;
        }
        return (Read("PRAGMA foreign_keys"), Read("PRAGMA synchronous"), Read("PRAGMA wal_autocheckpoint"));
    }

    private static JsonObject ReorderChildFamiliesFirst(JsonObject source)
    {
        string[] order =
        [
            "manifest",
            "productAttributes",
            "lastStockCheckLines",
            "recentOrderLines",
            "lastCallLowLines",
            "priceTierTerms",
            "customerTiers",
            "quantityBreaks",
            "orderDespatches",
            "removedLines",
            "sentOrders",
            "priceTiers",
            "basePrices",
            "products",
            "categories",
            "locations"
        ];
        JsonObject reordered = [];
        foreach (string key in order)
            if (source.TryGetPropertyValue(key, out JsonNode? value))
                reordered[key] = value?.DeepClone();
        return reordered;
    }

    private static TabletSnapshot BuildFullReferenceSnapshot(string? fault)
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 2, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        Guid locationId = baseline.Locations[0].Id;
        Guid customerId = baseline.Locations[0].CustomerId;
        Guid productId = baseline.Products[0].Id;
        Guid secondProductId = baseline.Products[1].Id;
        Guid unknownId = Guid.NewGuid();
        Guid percentageTierId = Guid.NewGuid();
        Guid priceListTierId = Guid.NewGuid();
        Guid acceptedOrderId = Guid.NewGuid();
        Guid heldOrderId = Guid.NewGuid();
        Guid callId = Guid.NewGuid();
        DateOnly calledOn = new(2026, 9, 28);

        SnapshotProductAttribute[] attributes =
        [
            new(fault == "productAttributes-missing-product" ? unknownId : productId, 0, "Pack", "Box", false)
        ];
        SnapshotStockCheckLine[] stockChecks =
        [
            new(
                fault == "lastStockCheckLines-missing-location" ? unknownId : locationId,
                fault == "lastStockCheckLines-missing-product" ? unknownId : productId)
        ];
        SnapshotRecentOrderLine[] recentOrders =
        [
            new(
                fault == "recentOrderLines-missing-location" ? unknownId : locationId,
                fault == "recentOrderLines-missing-product" ? unknownId : productId,
                [new(6m, "Each")])
        ];
        SnapshotLastCallLowLine[] lastCallLowLines = fault switch
        {
            "lastCallLowLines-multiple-callIds" =>
            [
                new(locationId, callId, calledOn, productId),
                new(locationId, Guid.NewGuid(), calledOn, secondProductId)
            ],
            "lastCallLowLines-multiple-calledOn" =>
            [
                new(locationId, callId, calledOn, productId),
                new(locationId, callId, calledOn.AddDays(1), secondProductId)
            ],
            _ =>
            [
                new(
                    fault == "lastCallLowLines-missing-location" ? unknownId : locationId,
                    callId,
                    calledOn,
                    fault == "lastCallLowLines-missing-product" ? unknownId : productId)
            ]
        };
        SnapshotPriceTier[] priceTiers =
        [
            new(percentageTierId, "Gold", SnapshotTierShapes.Percentage, 10m),
            new(priceListTierId, "Special", SnapshotTierShapes.PriceList, null)
        ];
        SnapshotPriceTierTerm[] priceTierTerms = fault switch
        {
            "priceTierTerms-missing-tier" => [new(unknownId, productId, 15m, null)],
            "priceTierTerms-missing-product" => [new(percentageTierId, unknownId, 15m, null)],
            "priceTierTerms-priceList-null-fixedPrice" => [new(priceListTierId, productId, 15m, null)],
            _ => [new(percentageTierId, productId, 15m, null), new(priceListTierId, secondProductId, null, 1.99m)]
        };
        SnapshotCustomerTier[] customerTiers =
        [
            new(customerId, fault == "customerTiers-missing-tier" ? unknownId : percentageTierId)
        ];
        SnapshotQuantityBreak[] quantityBreaks =
        [
            new(fault == "quantityBreaks-missing-product" ? unknownId : productId, 10m, 2.00m)
        ];
        SnapshotSentOrder[] sentOrders =
        [
            new(acceptedOrderId, fault == "sentOrders-missing-location" ? unknownId : locationId, SnapshotOrderStatuses.Accepted, TakenOn: new DateOnly(2026, 9, 30)),
            new(heldOrderId, locationId, SnapshotOrderStatuses.Held, TakenOn: new DateOnly(2026, 9, 30))
        ];
        SnapshotOrderDespatch[] orderDespatches =
        [
            new(
                fault switch
                {
                    "orderDespatches-missing-order" => unknownId,
                    "orderDespatches-non-accepted-order" => heldOrderId,
                    _ => acceptedOrderId
                },
                Guid.NewGuid(), new DateOnly(2026, 10, 1), 6m)
        ];
        SnapshotRemovedLine[] removedLines =
        [
            new(
                fault switch
                {
                    "removedLines-missing-order" => unknownId,
                    "removedLines-non-accepted-order" => heldOrderId,
                    _ => acceptedOrderId
                },
                Guid.NewGuid(), "Widget", "no longer available", new DateTimeOffset(2026, 9, 30, 12, 0, 0, TimeSpan.Zero), null)
        ];

        return baseline with
        {
            ProductAttributes = attributes,
            LastStockCheckLines = stockChecks,
            RecentOrderLines = recentOrders,
            LastCallLowLines = lastCallLowLines,
            PriceTiers = priceTiers,
            PriceTierTerms = priceTierTerms,
            CustomerTiers = customerTiers,
            QuantityBreaks = quantityBreaks,
            SentOrders = sentOrders,
            OrderDespatches = orderDespatches,
            RemovedLines = removedLines,
            Manifest = baseline.Manifest with
            {
                Counts = baseline.Manifest.Counts with
                {
                    ProductAttributes = attributes.Length,
                    LastStockCheckLines = stockChecks.Length,
                    RecentOrderLines = recentOrders.Length,
                    LastCallLowLines = lastCallLowLines.Length,
                    PriceTiers = priceTiers.Length,
                    PriceTierTerms = priceTierTerms.Length,
                    CustomerTiers = customerTiers.Length,
                    QuantityBreaks = quantityBreaks.Length,
                    SentOrders = sentOrders.Length,
                    OrderDespatches = orderDespatches.Length,
                    RemovedLines = removedLines.Length
                }
            }
        };
    }
}
