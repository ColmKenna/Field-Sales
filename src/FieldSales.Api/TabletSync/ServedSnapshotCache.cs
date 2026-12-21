using System.Collections.Concurrent;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.Options;

namespace FieldSales.Api.TabletSync;

/// <summary>Composite cache key matching <c>ServedSnapshots</c>'s <c>(RepSubject, BuiltUtc)</c> key with ordinal string
/// comparison (matching <c>Latin1_General_100_BIN2</c>) and UTC normalization.</summary>
internal readonly struct ServedSnapshotKey : IEquatable<ServedSnapshotKey>
{
    public string RepSubject { get; }
    public DateTimeOffset BuiltUtc { get; }

    public ServedSnapshotKey(string repSubject, DateTimeOffset builtUtc)
    {
        RepSubject = repSubject;
        BuiltUtc = builtUtc.ToUniversalTime();
    }

    public bool Equals(ServedSnapshotKey other) =>
        string.Equals(RepSubject, other.RepSubject, StringComparison.Ordinal)
        && BuiltUtc.UtcTicks == other.BuiltUtc.UtcTicks;

    public override bool Equals(object? obj) => obj is ServedSnapshotKey other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(RepSubject is null ? 0 : StringComparer.Ordinal.GetHashCode(RepSubject), BuiltUtc.UtcTicks);
}

/// <summary>Singleton bounded in-memory cache of immutable <see cref="SnapshotView"/> instances keyed by
/// <c>(RepSubject, BuiltUtc)</c>, with single-flight miss coalescing and retention enforcement.</summary>
public sealed class ServedSnapshotCache : IDisposable
{
    private readonly MemoryCache cache;
    private readonly IOptions<TabletSnapshotOptions> options;
    private readonly TimeProvider clock;
    private readonly ConcurrentDictionary<ServedSnapshotKey, Lazy<Task<SnapshotView?>>> inflight = new();

    public ServedSnapshotCache(IOptions<TabletSnapshotOptions> options, TimeProvider clock)
    {
        this.options = options;
        this.clock = clock;
        cache = new MemoryCache(new MemoryCacheOptions
        {
            SizeLimit = options.Value.ServedSnapshotCacheSizeLimit,
            Clock = new TimeProviderSystemClock(clock)
        });
    }

    /// <summary>Returns the cached <see cref="SnapshotView"/> for <paramref name="repSubject"/> and
    /// <paramref name="builtUtc"/>, or coalesces concurrent cache misses to load and index it once via
    /// <paramref name="loadFactsAsync"/>. Never caches <see langword="null"/> results or snapshots older than
    /// <see cref="TabletSnapshotOptions.ServedSnapshotDays"/>.</summary>
    internal async Task<SnapshotView?> GetOrLoadAsync(
        string repSubject,
        DateTimeOffset builtUtc,
        Func<CancellationToken, Task<ServedSnapshotFacts?>> loadFactsAsync,
        CancellationToken ct)
    {
        ServedSnapshotKey key = new(repSubject, builtUtc);

        if (IsBeyondRetention(key.BuiltUtc))
        {
            cache.Remove(key);
            ServedSnapshotFacts? uncached = await loadFactsAsync(ct);
            return uncached is null ? null : new SnapshotView(uncached);
        }

        if (cache.TryGetValue(key, out SnapshotView? cached) && cached is not null)
            return cached;

        while (true)
        {
            if (IsBeyondRetention(key.BuiltUtc))
            {
                cache.Remove(key);
                ServedSnapshotFacts? uncached = await loadFactsAsync(ct);
                return uncached is null ? null : new SnapshotView(uncached);
            }

            if (cache.TryGetValue(key, out cached) && cached is not null)
                return cached;

            Lazy<Task<SnapshotView?>>? created = null;
            created = new Lazy<Task<SnapshotView?>>(
                () => LoadAndCacheAsync(key, created!, loadFactsAsync, ct),
                LazyThreadSafetyMode.ExecutionAndPublication);

            Lazy<Task<SnapshotView?>> active = inflight.GetOrAdd(key, created);
            bool isLeader = ReferenceEquals(active, created);

            try
            {
                return isLeader
                    ? await active.Value
                    : await active.Value.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (!isLeader && !ct.IsCancellationRequested)
            {
                // The leader request was canceled while this waiter is still active; retry so a surviving caller loads it.
            }
        }
    }

    internal bool TryGet(string repSubject, DateTimeOffset builtUtc, out SnapshotView? view)
    {
        ServedSnapshotKey key = new(repSubject, builtUtc);
        if (IsBeyondRetention(key.BuiltUtc))
        {
            cache.Remove(key);
            view = null;
            return false;
        }
        return cache.TryGetValue(key, out view) && view is not null;
    }

    /// <summary>Clears all cached entries (used by integration test harness resets).</summary>
    internal void Clear() => cache.Clear();

    public void Dispose() => cache.Dispose();

    private async Task<SnapshotView?> LoadAndCacheAsync(
        ServedSnapshotKey key,
        Lazy<Task<SnapshotView?>> entry,
        Func<CancellationToken, Task<ServedSnapshotFacts?>> loadFactsAsync,
        CancellationToken ct)
    {
        try
        {
            ServedSnapshotFacts? facts = await loadFactsAsync(ct);
            if (facts is null) return null;

            SnapshotView view = new(facts);
            DateTimeOffset now = clock.GetUtcNow();
            TabletSnapshotOptions settings = options.Value;
            DateTimeOffset retentionExpiry = key.BuiltUtc.AddDays(settings.ServedSnapshotDays);
            if (now <= retentionExpiry)
            {
                DateTimeOffset configuredAbsolute = now.AddHours(settings.ServedSnapshotCacheAbsoluteHours);
                DateTimeOffset absoluteExpiration = configuredAbsolute < retentionExpiry ? configuredAbsolute : retentionExpiry;

                using ICacheEntry cacheEntry = cache.CreateEntry(key);
                cacheEntry.Value = view;
                cacheEntry.Size = view.Weight;
                cacheEntry.SlidingExpiration = TimeSpan.FromMinutes(settings.ServedSnapshotCacheSlidingMinutes);
                cacheEntry.AbsoluteExpiration = absoluteExpiration;
            }
            return view;
        }
        finally
        {
            inflight.TryRemove(new KeyValuePair<ServedSnapshotKey, Lazy<Task<SnapshotView?>>>(key, entry));
        }
    }

    private bool IsBeyondRetention(DateTimeOffset builtUtc) =>
        builtUtc < clock.GetUtcNow().AddDays(-options.Value.ServedSnapshotDays);

#pragma warning disable CS0618 // MemoryCacheOptions.Clock still uses ISystemClock
    private sealed class TimeProviderSystemClock(TimeProvider timeProvider) : ISystemClock
    {
        public DateTimeOffset UtcNow => timeProvider.GetUtcNow();
    }
#pragma warning restore CS0618
}
