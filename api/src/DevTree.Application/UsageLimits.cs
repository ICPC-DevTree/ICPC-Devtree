using System.Security.Cryptography;
using System.Text;

namespace DevTree.Application;

// A named limit: at most Limit uses per Window (a fixed window aligned to the UTC clock).
// For a lease the numbers mean "at most Limit at the same time, each lease expiring after Window".
public record UsageRule(string Name, int Limit, TimeSpan Window);

public record LimitResult(bool Allowed, TimeSpan RetryAfter);

// Held while a scarce resource (a Judge0 slot, a model call) is in use. Disposing gives the slot back.
public interface IUsageLease : IAsyncDisposable { }

// Counters that every instance of the API shares (they live in the database), so a limit holds however many
// instances run. If the shared store is unreachable the implementation keeps counting in memory instead of
// letting everything through.
public interface IUsageLimiter
{
    // Counts one use of the rule for the subject. Allowed=false means the limit is reached; nothing was counted then.
    Task<LimitResult> ConsumeAsync(UsageRule rule, string subject, CancellationToken ct);

    // Takes back one use (a request that failed for our own reasons must not cost the user their quota).
    Task RefundAsync(UsageRule rule, string subject, CancellationToken ct);

    // A slot for the subject, or null when Limit slots are already taken. Slots expire by themselves,
    // so a crashed instance cannot keep one forever.
    Task<IUsageLease?> TryLeaseAsync(UsageRule rule, string subject, CancellationToken ct);
}

public static class UsageKey
{
    // Subjects become part of a storage key: keep them short, lower case and free of anything that could
    // collide or be abused (an email address, an IP, a client-chosen string ...).
    public static string Hashed(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value.Trim().ToLowerInvariant()));
        return "h" + Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
    }

    // The mailbox an address delivers to, as far as we can tell: case and "+tag" do not make a new recipient.
    public static string Mailbox(string email)
    {
        var address = email.Trim().ToLowerInvariant();
        var at = address.LastIndexOf('@');
        if (at <= 0) return Hashed(address);
        var local = address[..at];
        var plus = local.IndexOf('+');
        if (plus > 0) local = local[..plus];
        return Hashed(local + address[at..]);
    }

    public static string User(Guid id) => "u" + id.ToString("N");
}
