using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Caching.Memory;

namespace NetStoneMCP.Services;

public sealed class ToolCacheSettings
{
    public int MaxEntries { get; init; } = 4096;
    public int CharacterIdSeconds { get; init; } = 1800;
    public int ProfileSeconds { get; init; } = 300;
    public int JobsSeconds { get; init; } = 300;
    public int MountsSeconds { get; init; } = 600;
    public int RosterSeconds { get; init; } = 120;
    public int HousingSeconds { get; init; } = 120;
    public int WorldsSeconds { get; init; } = 43200;
    public int MarketSeconds { get; init; } = 60;
    public int XivapiSeconds { get; init; } = 86400;
    public int CollectSeconds { get; init; } = 1800;
    public int StoreCategoriesSeconds { get; init; } = 21600;
    public int StoreProductsSeconds { get; init; } = 300;
    public int MaintenanceSeconds { get; init; } = 300;
    public int TopicsSeconds { get; init; } = 600;
    public int PostSeconds { get; init; } = 1800;
    public int ReleaseSeconds { get; init; } = 900;
    public int VersionsSeconds { get; init; } = 600;
}

// Only tool data is size limited. Framework services may use their own IMemoryCache.
public sealed class ToolCache : IDisposable
{
    internal static readonly ToolCache Disabled = new(new ToolCacheSettings { MaxEntries = 0 });
    internal ToolCacheSettings Settings { get; }
    private readonly MemoryCache? _values;
    private readonly Dictionary<object, object> _pending = new();
    private readonly Lock _gate = new();

    public ToolCache(ToolCacheSettings? settings = null)
    {
        Settings = settings ?? new();
        if (Settings.MaxEntries > 0)
            _values = new MemoryCache(new MemoryCacheOptions { SizeLimit = Settings.MaxEntries });
    }

    public void Dispose() => _values?.Dispose();

    private bool TryGet<T>(object key, [NotNullWhen(true)] out T? value)
    {
        value = default;
        if (_values == null) return false;
        var hit = _values.TryGetValue(key, out value) && value != null;
        ToolCallPolicy.RecordCacheLookup(hit);
        return hit;
    }

    internal void Store<T>(object key, T value, int seconds)
    {
        if (seconds > 0 && value != null)
            _values?.Set(key, value, new MemoryCacheEntryOptions
            {
                Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(seconds)
            });
    }

    private sealed class Pending<T>
    {
        public readonly CancellationTokenSource Source = new();
        public readonly TaskCompletionSource<T> Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waiters;
    }

    internal async Task<T> GetAsync<T>(object key, int seconds, Func<CancellationToken, Task<T>> load, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_values == null) return await load(ct);

        Pending<T> pending;
        bool start;
        lock (_gate)
        {
            if (TryGet<T>(key, out var cached)) return cached;
            pending = Join<T>(key, out start);
        }
        return await WaitAsync(key, pending, start, load, value => Store(key, value, seconds), ct);
    }

    // Reserve the missing batch under the same lock used for publishing. A concurrent
    // caller either joins that batch or sees its completed entries, never half a fill.
    internal async Task<Dictionary<TKey, TValue>> GetBatchAsync<TKey, TValue>(
        IReadOnlyList<TKey> ids, Func<TKey, object> itemKey, Func<List<TKey>, object> batchKey,
        int seconds, Func<List<TKey>, CancellationToken, Task<Dictionary<TKey, TValue>>> load,
        CancellationToken ct, int batchSize = int.MaxValue, Func<TValue, bool>? cacheable = null,
        IEqualityComparer<TKey>? comparer = null) where TKey : notnull
    {
        var result = new Dictionary<TKey, TValue>(comparer);
        var index = 0;
        while (index < ids.Count)
        {
            ct.ThrowIfCancellationRequested();
            var missing = new List<TKey>();
            object key;
            Pending<Dictionary<TKey, TValue>>? pending;
            bool start = false;
            lock (_gate)
            {
                while (index < ids.Count && missing.Count < batchSize)
                {
                    var id = ids[index++];
                    if (TryGet<TValue>(itemKey(id), out var hit)) result[id] = hit;
                    else missing.Add(id);
                }
                if (missing.Count == 0) break;
                key = batchKey(missing);
                pending = _values == null ? null : Join<Dictionary<TKey, TValue>>(key, out start);
            }

            void Publish(Dictionary<TKey, TValue> rows)
            {
                foreach (var (id, value) in rows)
                    if (cacheable == null || cacheable(value)) Store(itemKey(id), value, seconds);
            }

            var rows = pending == null ? await load(missing, ct)
                : await WaitAsync(key, pending, start, token => load(missing, token), Publish, ct);
            foreach (var (id, value) in rows) result[id] = value;
        }
        return result;
    }

    private Pending<T> Join<T>(object key, out bool start)
    {
        start = !_pending.TryGetValue(key, out var existing);
        var pending = start ? new Pending<T>() : (Pending<T>)existing!;
        if (start) _pending.Add(key, pending);
        pending.Waiters++;
        return pending;
    }

    private async Task<T> WaitAsync<T>(object key, Pending<T> pending, bool start,
        Func<CancellationToken, Task<T>> load, Action<T> publish, CancellationToken ct)
    {
        // Start outside the lock, in the initiating tool's HTTP budget context.
        if (start) _ = LoadAsync(key, load, publish, pending);
        try
        {
            return await pending.Completion.Task.WaitAsync(ct);
        }
        finally
        {
            bool cancel;
            lock (_gate)
            {
                cancel = --pending.Waiters == 0 && !pending.Completion.Task.IsCompleted;
                if (cancel) _pending.Remove(key);
            }
            if (cancel)
            {
                using var source = pending.Source;
                source.Cancel();
            }
        }
    }

    private async Task LoadAsync<T>(object key, Func<CancellationToken, Task<T>> load, Action<T> publish, Pending<T> pending)
    {
        try
        {
            var value = await load(pending.Source.Token);
            lock (_gate)
            {
                if (pending.Waiters == 0) return;
                publish(value);
                _pending.Remove(key);
                pending.Completion.SetResult(value);
            }
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                if (pending.Waiters == 0) return;
                _pending.Remove(key);
                pending.Completion.SetException(error);
            }
        }
        finally
        {
            // The final cancelled waiter owns cancellation and can still be using Source.
            if (pending.Completion.Task.IsCompleted) pending.Source.Dispose();
        }
    }
}
