using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using FieldSales.Snapshot.Contracts;

namespace FieldSales.Tablet.Core.Tests;

/// <summary>Characterization tests locking minor-version family gating and UTF-8 field validation edge cases
/// before decomposing <see cref="SnapshotImporter"/>.</summary>
[Trait("Category", "Integration")]
public sealed class SnapshotImportCharacterizationTests : IDisposable
{
    private readonly TestTablet tablet = new();
    public void Dispose() => tablet.Dispose();

    private SnapshotStore Store() => new(tablet.Workspace(), tablet.Clock);

    private async Task<ActiveSnapshot> ApplyRawJsonAsync(string json, string version)
    {
        EncodedSnapshot encoded = EncodedSnapshot.FromJson(Encoding.UTF8.GetBytes(json), version);
        string gzip = Path.Combine(tablet.Root, $"{Guid.NewGuid():N}.gz");
        Directory.CreateDirectory(tablet.Root);
        await File.WriteAllBytesAsync(gzip, encoded.Gzip);
        return await Store().ApplyAsync(gzip, encoded.Expected);
    }

    private Task<ActiveSnapshot> ApplyJsonAsync(JsonObject json, string version) =>
        ApplyRawJsonAsync(json.ToJsonString(), version);

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.1")]
    [InlineData("1.3")]
    [InlineData("1.4")]
    [InlineData("1.5")]
    [InlineData("1.6")]
    [InlineData("1.7")]
    [InlineData("1.9")]
    public async Task Should_ImportMinimalSnapshot_When_AllRequiredFamiliesForMinorVersionArePresent(string version)
    {
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: version);
        JsonObject json = JsonSerializer.SerializeToNode(snapshot, SnapshotContract.JsonOptions)!.AsObject();

        ActiveSnapshot active = await ApplyJsonAsync(json, version);

        Assert.Equal(version, active.Manifest.Version);
    }

    [Theory]
    [InlineData("1.0", "locations")]
    [InlineData("1.0", "categories")]
    [InlineData("1.0", "products")]
    [InlineData("1.0", "basePrices")]
    [InlineData("1.1", "productAttributes")]
    [InlineData("1.3", "lastStockCheckLines")]
    [InlineData("1.3", "recentOrderLines")]
    [InlineData("1.4", "lastCallLowLines")]
    [InlineData("1.5", "lastCallLowLines")]
    [InlineData("1.6", "priceTiers")]
    [InlineData("1.6", "priceTierTerms")]
    [InlineData("1.6", "customerTiers")]
    [InlineData("1.6", "quantityBreaks")]
    [InlineData("1.7", "sentOrders")]
    [InlineData("1.7", "orderDespatches")]
    [InlineData("1.9", "removedLines")]
    public async Task Should_RefuseSnapshot_When_ARequiredFamilyForMinorVersionIsMissing(string version, string omittedFamily)
    {
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: version);
        JsonObject json = JsonSerializer.SerializeToNode(snapshot, SnapshotContract.JsonOptions)!.AsObject();
        json.Remove(omittedFamily);

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, version));

        Assert.Equal("The snapshot is missing a required field.", refused.Message);
    }

    [Theory]
    [InlineData("1.0", "productAttributes")]
    [InlineData("1.1", "lastStockCheckLines")]
    [InlineData("1.1", "recentOrderLines")]
    [InlineData("1.3", "lastCallLowLines")]
    [InlineData("1.4", "priceTiers")]
    [InlineData("1.5", "priceTiers")]
    [InlineData("1.5", "priceTierTerms")]
    [InlineData("1.5", "customerTiers")]
    [InlineData("1.5", "quantityBreaks")]
    [InlineData("1.6", "sentOrders")]
    [InlineData("1.6", "orderDespatches")]
    [InlineData("1.7", "removedLines")]
    public async Task Should_RefuseSnapshot_When_ManifestDeclaresNonZeroCountForFutureVersionFamily(string version, string futureFamily)
    {
        TabletSnapshot snapshot = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: version);
        JsonObject json = JsonSerializer.SerializeToNode(snapshot, SnapshotContract.JsonOptions)!.AsObject();
        json["manifest"]!["counts"]![futureFamily] = 1;

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, version));

        Assert.Equal("The snapshot manifest is invalid.", refused.Message);
    }

    [Theory]
    [InlineData("productAttributes", "name", "An attribute row is missing a required field.")]
    [InlineData("productAttributes", "value", "An attribute row is missing a required field.")]
    public async Task Should_RefuseSnapshot_When_ProductAttributeStringRequiredFieldIsOmitted(string family, string omittedField, string expectedMessage)
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        Guid productId = baseline.Products[0].Id;
        TabletSnapshot snapshot = baseline with
        {
            ProductAttributes = [new(productId, 0, "Pack", "Box", false)],
            Manifest = baseline.Manifest with { Counts = baseline.Manifest.Counts with { ProductAttributes = 1 } }
        };
        JsonObject json = JsonSerializer.SerializeToNode(snapshot, SnapshotContract.JsonOptions)!.AsObject();
        json[family]![0]!.AsObject().Remove(omittedField);

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, SnapshotContract.CurrentVersion));

        Assert.Equal(expectedMessage, refused.Message);
    }

    [Theory]
    [InlineData("lastStockCheckLines", "A stock history row is missing a required field.")]
    [InlineData("recentOrderLines", "A stock history row is missing a required field.")]
    public async Task Should_RefuseSnapshot_When_DuplicatePropertyMasksMissingRequiredField(string family, string expectedMessage)
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        Guid locationId = baseline.Locations[0].Id;
        JsonObject json = JsonSerializer.SerializeToNode(baseline, SnapshotContract.JsonOptions)!.AsObject();
        json["manifest"]!["counts"]![family] = 1;
        string raw = json.ToJsonString();
        string duplicateRow = $$$"""{"locationId":"{{{locationId}}}","locationId":"{{{locationId}}}"}""";
        string patched = raw.Replace($"\"{family}\":[]", $"\"{family}\":[{duplicateRow}]", StringComparison.Ordinal);

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyRawJsonAsync(patched, SnapshotContract.CurrentVersion));

        Assert.Equal(expectedMessage, refused.Message);
    }

    [Fact]
    public async Task Should_RefuseSnapshot_When_RequiredFieldAppearsOnlyInsideNestedObject()
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        Guid locationId = baseline.Locations[0].Id;
        Guid productId = baseline.Products[0].Id;
        JsonObject json = JsonSerializer.SerializeToNode(baseline, SnapshotContract.JsonOptions)!.AsObject();
        json["manifest"]!["counts"]!["lastStockCheckLines"] = 1;
        json["lastStockCheckLines"] = new JsonArray(new JsonObject
        {
            ["locationId"] = locationId.ToString(),
            ["nested"] = new JsonObject { ["productId"] = productId.ToString() }
        });

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, SnapshotContract.CurrentVersion));

        Assert.Equal("A stock history row is missing a required field.", refused.Message);
    }

    [Fact]
    public async Task Should_RefuseSnapshot_When_LastCallLowLineHasRequiredFieldOnlyInsideNestedObject()
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: SnapshotContract.CurrentVersion);
        Guid locationId = baseline.Locations[0].Id;
        Guid productId = baseline.Products[0].Id;
        JsonObject json = JsonSerializer.SerializeToNode(baseline, SnapshotContract.JsonOptions)!.AsObject();
        json["manifest"]!["counts"]!["lastCallLowLines"] = 1;
        json["lastCallLowLines"] = new JsonArray(new JsonObject
        {
            ["locationId"] = locationId.ToString(),
            ["callId"] = Guid.NewGuid().ToString(),
            ["calledOn"] = "2026-09-28",
            ["nested"] = new JsonObject { ["productId"] = productId.ToString() }
        });

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, SnapshotContract.CurrentVersion));

        Assert.Equal("A last Call gap row is missing a required field.", refused.Message);
    }

    [Theory]
    [InlineData("number", "The downloaded snapshot is malformed.")]
    [InlineData("object", "The downloaded snapshot is malformed.")]
    [InlineData("array", "The downloaded snapshot is malformed.")]
    [InlineData("nested-only", "A main-contact replacement must identify an outgoing contact and no active Main.")]
    public async Task Should_RefuseSnapshot_When_MainContactReplacementIsInactiveHasInvalidTokenOrNesting(string fault, string expectedMessage)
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
        JsonObject replacement = json["locations"]![0]!["mainContactReplacement"]!.AsObject();
        switch (fault)
        {
            case "number": replacement["isInactive"] = 1; break;
            case "object": replacement["isInactive"] = new JsonObject(); break;
            case "array": replacement["isInactive"] = new JsonArray(); break;
            case "nested-only":
                replacement.Remove("isInactive");
                replacement["extra"] = new JsonObject { ["isInactive"] = true };
                break;
        }

        InvalidDataException refused = await Assert.ThrowsAsync<InvalidDataException>(() => ApplyJsonAsync(json, "1.2"));

        Assert.Equal(expectedMessage, refused.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Should_AcceptSnapshot_When_MainContactReplacementHasBooleanIsInactiveAndExtraNestedObject(bool isInactive)
    {
        TabletSnapshot baseline = Snapshots.Build("colm", locations: 1, products: 1, pricesPerProduct: 1, version: "1.2");
        TabletSnapshot withGap = baseline with
        {
            Locations = [baseline.Locations[0] with
            {
                MainContact = null,
                MainContactReplacement = new(baseline.Locations[0].MainContact!.Id, "Mary Walsh", isInactive)
            }]
        };
        JsonObject json = JsonSerializer.SerializeToNode(withGap, SnapshotContract.JsonOptions)!.AsObject();
        JsonObject replacement = json["locations"]![0]!["mainContactReplacement"]!.AsObject();
        replacement["extra"] = new JsonObject { ["nested"] = "value" };

        ActiveSnapshot active = await ApplyJsonAsync(json, "1.2");

        Assert.Equal("1.2", active.Manifest.Version);
    }
}
