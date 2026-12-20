using FieldSales.Snapshot.Contracts;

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
}
