using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Caching.Memory;

namespace DevTree.Infrastructure.Caching;

/// <summary>
/// Server-side cache for the Problem Library (one copy for everybody, the library is not personal).
/// - Every entry is stored under the current <see cref="Version"/>; <see cref="Invalidate"/> bumps it, so the next read
///   after a problem or editorial is added, changed or deleted goes to the database again (old entries just age out).
/// - Concurrent requests for the same missing entry wait for one database query instead of starting many
///   (this is what used to pile up and time out when several students opened the library together).
/// - Free-text searches go to their own small cache (<c>adhoc</c>) with a short life, so a flood of different search
///   words can neither push the shared pages out nor grow memory: both caches have a fixed size.
/// - At most <see cref="MaxConcurrentLoads"/> database loads run at once; a request that cannot get a turn in a few
///   seconds fails with <see cref="LibraryBusyException"/> (the API answers 503) instead of piling up on SQL Server.
/// - <see cref="ETag"/> lets the browser re-validate a page it already has with a tiny 304 answer and no database work.
/// </summary>
public sealed class ProblemLibraryCache(IMemoryCache cache, TimeProvider clock, IMemoryCache? adhocCache = null)
{
    public static readonly TimeSpan PageTtl = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan SearchTtl = TimeSpan.FromSeconds(15);
    public const int MaxConcurrentLoads = 8;
    public static readonly TimeSpan LoadWait = TimeSpan.FromSeconds(5);

    private readonly IMemoryCache _adhoc = adhocCache ?? cache;
    private readonly SemaphoreSlim _loads = new(MaxConcurrentLoads, MaxConcurrentLoads);
    public static readonly TimeSpan FiltersTtl = TimeSpan.FromMinutes(10);

    // Locks are shared by key hash (not one per key) so the number of locks stays fixed however many filters are used.
    private const int Stripes = 256;
    private readonly SemaphoreSlim[] _gates = Enumerable.Range(0, Stripes).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    // Starts at the process start time, so a restart never reuses an ETag that a browser still holds.
    private long _version = clock.GetUtcNow().UtcTicks;

    public long Version => Interlocked.Read(ref _version);

    public void Invalidate() => Interlocked.Increment(ref _version);

    /// <summary>
    /// A validator for the answer to <paramref name="scope"/>. It changes when the library changes and at the latest every
    /// minute, so a browser is never more than about a minute behind even if the database was edited outside the API.
    /// </summary>
    public string ETag(string scope)
    {
        var minute = clock.GetUtcNow().ToUnixTimeSeconds() / 60;
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)), 0, 8);
        return $"\"{Version:x}-{minute:x}-{hash}\"";
    }

    // adhoc: the answer depends on text a visitor typed (a search), so it is kept in the small separate cache.
    public async Task<T> GetOrAddAsync<T>(string key, TimeSpan ttl, Func<CancellationToken, Task<T>> load, CancellationToken ct, bool adhoc = false)
    {
        var store = adhoc ? _adhoc : cache;
        var entryKey = $"problem-library:{Version:x}:{key}";
        if (store.TryGetValue(entryKey, out var cached) && cached is T hit) return hit;

        var gate = _gates[(uint)entryKey.GetHashCode() % Stripes];
        // Waiting for the same page being loaded by someone else is fine, but never for long.
        if (!await gate.WaitAsync(LoadWait, ct)) throw new LibraryBusyException();
        try
        {
            // Somebody else may have loaded it while this request waited.
            if (store.TryGetValue(entryKey, out cached) && cached is T loaded) return loaded;

            if (!await _loads.WaitAsync(LoadWait, ct)) throw new LibraryBusyException();
            T value;
            try { value = await load(ct); }
            finally { _loads.Release(); }
            store.Set(entryKey, value, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl, Size = 1 });
            return value;
        }
        finally
        {
            gate.Release();
        }
    }
}

/// <summary>Too many library queries are running at once; the caller should answer 503 and ask the client to retry.</summary>
public sealed class LibraryBusyException() : Exception("The problem library is busy.");
