using FieldSales.Api.TabletSync;
using FieldSales.Calls.Contracts;
using FieldSales.Ordering.Contracts;
using FieldSales.Snapshot.Contracts;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace FieldSales.Api.Tests;

[Trait("Category", "Unit")]
public sealed class ServedSnapshotCacheTests
{
    private static readonly DateTimeOffset MorningUtc = new(2026, 10, 1, 7, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly MorningDate = new(2026, 10, 1);

    [Fact]
    public async Task Should_LoadSnapshotOnceAcrossMultipleOrdersAndCalls_When_UsingSameServedSnapshot()
    {
        (ServedSnapshotFacts facts, Guid locationId, Guid productId) = SampleFacts();
        CountingReader reader = new((_, _) => Task.FromResult<ServedSnapshotFacts?>(facts));
        FakeTimeProvider clock = new(MorningUtc.AddHours(2));
        using ServedSnapshotCache cache = new(Options.Create(new TabletSnapshotOptions()), clock);
        CapturedWorkCheck check = new(reader, cache, (_, _) => throw new InvalidOperationException("Fallback should not run."));

        // Upload calls and orders using both UTC and equivalent +01:00 offset timestamps.
        DateTimeOffset dublinOffset = MorningUtc.ToOffset(TimeSpan.FromHours(1));
        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None)).Outcome);
        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckCallAsync("colm", Call(dublinOffset, locationId), CancellationToken.None)).Outcome);
        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckOrderAsync("colm", Order(MorningUtc, locationId, productId, 12.50m), CancellationToken.None)).Outcome);
        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckOrderAsync("colm", Order(dublinOffset, locationId, productId, 12.50m), CancellationToken.None)).Outcome);

        Assert.Equal(1, reader.CallCount);
    }

    [Fact]
    public async Task Should_TreatRepSubjectWithOrdinalComparison_When_LookingUpCachedSnapshots()
    {
        (ServedSnapshotFacts colmFacts, Guid colmLocation, _) = SampleFacts();
        (ServedSnapshotFacts upperFacts, Guid upperLocation, _) = SampleFacts();
        CountingReader reader = new((rep, _) => Task.FromResult<ServedSnapshotFacts?>(
            string.Equals(rep, "colm", StringComparison.Ordinal) ? colmFacts : upperFacts));
        FakeTimeProvider clock = new(MorningUtc.AddHours(1));
        using ServedSnapshotCache cache = new(Options.Create(new TabletSnapshotOptions()), clock);
        CapturedWorkCheck check = new(reader, cache, (_, _) => throw new InvalidOperationException("Fallback should not run."));

        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckCallAsync("colm", Call(MorningUtc, colmLocation), CancellationToken.None)).Outcome);
        Assert.Equal(CapturedWorkOutcome.Refused, (await check.CheckCallAsync("Colm", Call(MorningUtc, colmLocation), CancellationToken.None)).Outcome);
        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckCallAsync("Colm", Call(MorningUtc, upperLocation), CancellationToken.None)).Outcome);

        Assert.Equal(2, reader.CallCount);
    }

    [Fact]
    public async Task Should_KeepPricingUninitializedForCalls_AndInitializeLazilyOnFirstOrder()
    {
        (ServedSnapshotFacts facts, Guid locationId, Guid productId) = SampleFacts();
        CountingReader reader = new((_, _) => Task.FromResult<ServedSnapshotFacts?>(facts));
        FakeTimeProvider clock = new(MorningUtc.AddHours(1));
        using ServedSnapshotCache cache = new(Options.Create(new TabletSnapshotOptions()), clock);
        CapturedWorkCheck check = new(reader, cache, (_, _) => throw new InvalidOperationException("Fallback should not run."));

        for (int i = 0; i < 5; i++)
            Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None)).Outcome);

        Assert.True(cache.TryGet("colm", MorningUtc, out SnapshotView? cached));
        Assert.NotNull(cached);
        Assert.False(cached!.IsPricingInitialized);

        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckOrderAsync("colm", Order(MorningUtc, locationId, productId, 12.50m), CancellationToken.None)).Outcome);
        Assert.True(cached.IsPricingInitialized);
        Assert.Equal(1, reader.CallCount);
    }

    [Fact]
    public async Task Should_FallBackWithoutCaching_When_NamedSnapshotIsUnrecordedOrForged()
    {
        (ServedSnapshotFacts fallbackFacts, Guid locationId, Guid productId) = SampleFacts();
        TabletSnapshot fallbackSnapshot = ToTabletSnapshot("colm", MorningUtc.AddHours(2), fallbackFacts);
        CountingReader reader = new((_, _) => Task.FromResult<ServedSnapshotFacts?>(null));
        int fallbackCount = 0;
        FakeTimeProvider clock = new(MorningUtc.AddHours(2));
        using ServedSnapshotCache cache = new(Options.Create(new TabletSnapshotOptions()), clock);
        CapturedWorkCheck check = new(reader, cache, (_, _) =>
        {
            Interlocked.Increment(ref fallbackCount);
            return Task.FromResult(fallbackSnapshot);
        });

        DateTimeOffset forgedUtc = new(2026, 9, 20, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckCallAsync("colm", Call(forgedUtc, locationId), CancellationToken.None)).Outcome);
        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckOrderAsync("colm", Order(forgedUtc, locationId, productId, 12.50m), CancellationToken.None)).Outcome);

        Assert.False(cache.TryGet("colm", forgedUtc, out _));
        Assert.Equal(2, reader.CallCount);
        Assert.Equal(2, fallbackCount);
    }

    [Fact]
    public async Task Should_CoalesceConcurrentCacheMissesIntoSingleLoad_When_ParallelUploadsArrive()
    {
        (ServedSnapshotFacts facts, Guid locationId, Guid productId) = SampleFacts();
        TaskCompletionSource<bool> loaderStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<ServedSnapshotFacts?> releaseLoader = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CountingReader reader = new((_, _) =>
        {
            loaderStarted.TrySetResult(true);
            return releaseLoader.Task;
        });
        FakeTimeProvider clock = new(MorningUtc.AddHours(1));
        using ServedSnapshotCache cache = new(Options.Create(new TabletSnapshotOptions()), clock);
        CapturedWorkCheck check = new(reader, cache, (_, _) => throw new InvalidOperationException("Fallback should not run."));

        Task<CapturedWorkVerdict>[] concurrent = Enumerable.Range(0, 8)
            .Select(i => i % 2 == 0
                ? check.CheckOrderAsync("colm", Order(MorningUtc, locationId, productId, 12.50m), CancellationToken.None)
                : check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None))
            .ToArray();

        await loaderStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseLoader.SetResult(facts);
        CapturedWorkVerdict[] verdicts = await Task.WhenAll(concurrent);

        Assert.All(verdicts, verdict => Assert.Equal(CapturedWorkOutcome.Passed, verdict.Outcome));
        Assert.Equal(1, reader.CallCount);
    }

    [Fact]
    public async Task Should_RetryLoadForSurvivingWaiter_When_LeaderRequestIsCanceled()
    {
        (ServedSnapshotFacts facts, Guid locationId, _) = SampleFacts();
        TaskCompletionSource<bool> firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int call = 0;
        CountingReader reader = new(async (_, ct) =>
        {
            if (Interlocked.Increment(ref call) == 1)
            {
                firstStarted.TrySetResult(true);
                await Task.Delay(Timeout.Infinite, ct);
            }
            return facts;
        });
        FakeTimeProvider clock = new(MorningUtc.AddHours(1));
        using ServedSnapshotCache cache = new(Options.Create(new TabletSnapshotOptions()), clock);
        CapturedWorkCheck check = new(reader, cache, (_, _) => throw new InvalidOperationException("Fallback should not run."));

        using CancellationTokenSource leaderCts = new();
        Task<CapturedWorkVerdict> leader = check.CheckCallAsync("colm", Call(MorningUtc, locationId), leaderCts.Token);
        await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task<CapturedWorkVerdict> waiter = check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None);

        leaderCts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => leader);
        Assert.Equal(CapturedWorkOutcome.Passed, (await waiter).Outcome);
        Assert.Equal(2, reader.CallCount);
    }

    [Fact]
    public async Task Should_NeverServeCachedSnapshot_When_OlderThanServedSnapshotDays()
    {
        (ServedSnapshotFacts facts, Guid locationId, _) = SampleFacts();
        CountingReader reader = new((_, _) => Task.FromResult<ServedSnapshotFacts?>(facts));
        TabletSnapshotOptions settings = new()
        {
            ServedSnapshotDays = 30,
            ServedSnapshotCacheSlidingMinutes = 1440,
            ServedSnapshotCacheAbsoluteHours = 720
        };
        FakeTimeProvider clock = new(MorningUtc.AddHours(1));
        using ServedSnapshotCache cache = new(Options.Create(settings), clock);
        CapturedWorkCheck check = new(reader, cache, (_, _) => throw new InvalidOperationException("Fallback should not run."));

        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None)).Outcome);
        Assert.True(cache.TryGet("colm", MorningUtc, out _));
        Assert.Equal(1, reader.CallCount);

        // Advance past ServedSnapshotDays (30 days): cache must reject the expired snapshot and never serve it from cache.
        clock.Advance(TimeSpan.FromDays(31));
        Assert.False(cache.TryGet("colm", MorningUtc, out _));

        // Even if the database still returns the old row, it is never re-cached or served from cache.
        Assert.Equal(CapturedWorkOutcome.Passed, (await check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None)).Outcome);
        Assert.Equal(2, reader.CallCount);
        Assert.False(cache.TryGet("colm", MorningUtc, out _));
    }

    [Fact]
    public async Task Should_ExpireCachedSnapshot_When_SlidingOrAbsoluteExpirationElapses()
    {
        (ServedSnapshotFacts facts, Guid locationId, _) = SampleFacts();
        CountingReader reader = new((_, _) => Task.FromResult<ServedSnapshotFacts?>(facts));
        TabletSnapshotOptions settings = new()
        {
            ServedSnapshotDays = 30,
            ServedSnapshotCacheSlidingMinutes = 30,
            ServedSnapshotCacheAbsoluteHours = 2
        };
        FakeTimeProvider clock = new(MorningUtc);
        using ServedSnapshotCache cache = new(Options.Create(settings), clock);
        CapturedWorkCheck check = new(reader, cache, (_, _) => throw new InvalidOperationException("Fallback should not run."));

        await check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None);
        Assert.Equal(1, reader.CallCount);

        // Touch before sliding expiration (20 min < 30 min): stays cached.
        clock.Advance(TimeSpan.FromMinutes(20));
        await check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None);
        Assert.Equal(1, reader.CallCount);

        // Idle past sliding expiration (31 min > 30 min): evicted and reloaded.
        clock.Advance(TimeSpan.FromMinutes(31));
        Assert.False(cache.TryGet("colm", MorningUtc, out _));
        await check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None);
        Assert.Equal(2, reader.CallCount);

        // Keep touching every 20 minutes until past absolute expiration (2 hours = 120 min).
        for (int i = 0; i < 6; i++)
        {
            clock.Advance(TimeSpan.FromMinutes(20));
            _ = cache.TryGet("colm", MorningUtc, out _);
        }
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.False(cache.TryGet("colm", MorningUtc, out _));
    }

    [Fact]
    public async Task Should_RespectWeightedSizeLimit_When_CacheIsBounded()
    {
        (ServedSnapshotFacts facts, Guid locationId, _) = SampleFacts();
        long singleWeight = new SnapshotView(facts).Weight;
        CountingReader reader = new((_, _) => Task.FromResult<ServedSnapshotFacts?>(facts));
        TabletSnapshotOptions settings = new()
        {
            // Fits only one snapshot of this weight.
            ServedSnapshotCacheSizeLimit = singleWeight
        };
        FakeTimeProvider clock = new(MorningUtc);
        using ServedSnapshotCache cache = new(Options.Create(settings), clock);
        CapturedWorkCheck check = new(reader, cache, (_, _) => throw new InvalidOperationException("Fallback should not run."));

        DateTimeOffset secondUtc = MorningUtc.AddMinutes(5);
        await check.CheckCallAsync("colm", Call(MorningUtc, locationId), CancellationToken.None);
        Assert.True(cache.TryGet("colm", MorningUtc, out _));

        // Second snapshot exceeds SizeLimit unless the first is evicted (or the second is rejected until compaction).
        await check.CheckCallAsync("aoife", Call(secondUtc, locationId), CancellationToken.None);
        bool bothCached = cache.TryGet("colm", MorningUtc, out _) && cache.TryGet("aoife", secondUtc, out _);
        Assert.False(bothCached);
    }

    private static (ServedSnapshotFacts Facts, Guid LocationId, Guid ProductId) SampleFacts()
    {
        Guid locationId = Guid.NewGuid();
        Guid customerId = Guid.NewGuid();
        Guid productId = Guid.NewGuid();
        ServedSnapshotFacts facts = new(
            MorningDate,
            [new ServedLocation(locationId, customerId)],
            [new SnapshotBasePrice(productId, MorningDate, 12.50m)],
            [],
            [],
            [],
            [],
            [new ServedProduct(productId, "SUN-030", "Each")]);
        return (facts, locationId, productId);
    }

    private static TabletSnapshot ToTabletSnapshot(string rep, DateTimeOffset builtUtc, ServedSnapshotFacts facts) => new(
        new SnapshotManifest(SnapshotContract.Schema, SnapshotContract.CurrentVersion, rep, builtUtc, facts.BuildDate,
            new SnapshotCounts(facts.Locations.Count, 0, facts.ServedProducts.Count, facts.BasePrices.Count, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)),
        [.. facts.Locations.Select(loc => new SnapshotLocation(loc.Id, "Shop", loc.CustomerId, "Customer",
            new SnapshotTown(Guid.NewGuid(), "Arklow", "Wicklow"), null, null))],
        [],
        [.. facts.ServedProducts.Select(prod => new SnapshotProduct(prod.Id, prod.Code, "Product", Guid.NewGuid(), prod.Unit, 1m, 1m, null))],
        facts.BasePrices, [], [], [], [], facts.PriceTiers, facts.PriceTierTerms, facts.CustomerTiers, facts.QuantityBreaks, [], [], []);

    private static TabletCall Call(DateTimeOffset builtUtc, Guid locationId) =>
        new(CallContract.Schema, CallContract.CurrentVersion, Guid.NewGuid(), locationId, "colm", MorningDate,
            MorningUtc.AddHours(1), CallChannel.InPerson,
            new CallSnapshotRef(SnapshotContract.CurrentVersion, builtUtc), "Routine visit");

    private static TabletOrder Order(DateTimeOffset builtUtc, Guid locationId, Guid productId, decimal price)
    {
        OrderSnapshotRef sref = new(SnapshotContract.CurrentVersion, builtUtc);
        OrderLine line = new(Guid.NewGuid(), productId, "SUN-030", "SPF30 Sun Lotion 200ml", 6m, "Each",
            new OrderLinePrice(price, OrderContract.BasePriceKind, OrderContract.BasePriceLabel,
                [new OrderPriceCandidate(OrderContract.BasePriceKind, OrderContract.BasePriceLabel, price, true)]),
            sref);
        return new(OrderContract.Schema, OrderContract.CurrentVersion, Guid.NewGuid(), OrderState.ReadyToSend,
            locationId, locationId, "colm", MorningDate, null, sref, [line]);
    }

    private sealed class CountingReader(Func<string, CancellationToken, Task<ServedSnapshotFacts?>> read) : IServedSnapshotReader
    {
        private int count;
        public int CallCount => Volatile.Read(ref count);

        public Task<ServedSnapshotFacts?> ReadAsync(string repSubject, DateTimeOffset builtUtc, CancellationToken ct)
        {
            Interlocked.Increment(ref count);
            return read(repSubject, ct);
        }
    }
}
