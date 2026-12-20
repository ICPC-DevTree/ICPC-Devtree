using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace DevTree.Infrastructure.Sync;

// Proof of owning a Codeforces handle: the server gives a random code, the person saves it in their own Codeforces
// profile (first name, last name, organization or city), and the server reads the profile from Codeforces to see it.
// Only the owner of a profile can edit it. Challenges live in memory for a short time; a restart means "ask again".
public sealed class HandleChallenges(TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);
    private const int MaxChecks = 10;

    public sealed class Challenge(string handle, string code, DateTime expiresAt)
    {
        public string Handle { get; } = handle;
        public string Code { get; } = code;
        public DateTime ExpiresAt { get; } = expiresAt;
        internal int Checks;
    }

    private readonly ConcurrentDictionary<Guid, Challenge> _open = new();

    public Challenge Issue(Guid userId, string handle)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var (id, c) in _open) if (c.ExpiresAt <= now) _open.TryRemove(id, out _);
        var code = "devtree-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(6)).ToLowerInvariant();
        var challenge = new Challenge(handle, code, now + Lifetime);
        _open[userId] = challenge; // a new request replaces the old code
        return challenge;
    }

    // The open challenge, counted as one check; null when there is none, it expired or too many checks were made.
    public Challenge? BeginCheck(Guid userId)
    {
        if (!_open.TryGetValue(userId, out var c)) return null;
        if (c.ExpiresAt <= clock.GetUtcNow().UtcDateTime || Interlocked.Increment(ref c.Checks) > MaxChecks)
        {
            _open.TryRemove(userId, out _);
            return null;
        }
        return c;
    }

    public void Clear(Guid userId) => _open.TryRemove(userId, out _);
}
