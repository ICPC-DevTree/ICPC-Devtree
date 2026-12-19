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
/// - <see cref="ETag"/> lets the browser re-validate a page it already has with a tiny 304 answer and no database work.
/// </summary>
public sealed class ProblemLibraryCache(IMemoryCache cache, TimeProvider clock)
{
    public static readonly TimeSpan PageTtl = TimeSpan.FromSeconds(60);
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

    public async Task<T> GetOrAddAsync<T>(string key, TimeSpan ttl, Func<CancellationToken, Task<T>> load, CancellationToken ct)
    {
        var entryKey = $"problem-library:{Version:x}:{key}";
        if (cache.TryGetValue(entryKey, out var cached) && cached is T hit) return hit;

        var gate = _gates[(uint)entryKey.GetHashCode() % Stripes];
        await gate.WaitAsync(ct);
        try
        {
            // Somebody else may have loaded it while this request waited.
            if (cache.TryGetValue(entryKey, out cached) && cached is T loaded) return loaded;

            var value = await load(ct);
            cache.Set(entryKey, value, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl, Size = 1 });
            return value;
        }
        finally
        {
            gate.Release();
        }
    }
}
