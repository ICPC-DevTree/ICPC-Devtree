using System.Data;
using DevTree.Application;
using DevTree.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Limits;

// The rule names used across the app. A rule is changed in configuration as Limits:<Name>:Limit and
// Limits:<Name>:WindowSeconds (environment: Limits__<Name>__Limit).
public static class Rule
{
    public const string LoginAccount = "LoginAccount";
    public const string LoginIp = "LoginIp";
    public const string OtpVerify = "OtpVerify";
    public const string RegisterIp = "RegisterIp";
    public const string EmailRecipient = "EmailRecipient";
    public const string EmailClient = "EmailClient";
    public const string EmailGlobalHour = "EmailGlobalHour";
    public const string EmailGlobalDay = "EmailGlobalDay";
    public const string RunUserMinute = "RunUserMinute";
    public const string RunUserHour = "RunUserHour";
    public const string RunUserDay = "RunUserDay";
    public const string RunUserActive = "RunUserActive";
    public const string RunGlobalActive = "RunGlobalActive";
    public const string AiUserDay = "AiUserDay";
    public const string AiGlobalDay = "AiGlobalDay";
    public const string AiUserActive = "AiUserActive";
    public const string AiGlobalActive = "AiGlobalActive";
    public const string StatementFetchClient = "StatementFetchClient";
    public const string StatementFetchGlobal = "StatementFetchGlobal";
    public const string ResourcesGlobalDay = "ResourcesGlobalDay";
}

// Reads every limit from configuration, with safe defaults, so an operator can tune them without a rebuild.
public sealed class UsageRules(IConfiguration config)
{
    // Older settings that already exist keep working: they are used when no Limits:<Name> value is set.
    private static readonly Dictionary<string, string> LegacyLimitKeys = new()
    {
        [Rule.AiUserDay] = "Llm:DailyLimitPerUser",
        [Rule.AiGlobalDay] = "Llm:DailyLimitGlobal",
        [Rule.AiGlobalActive] = "Llm:MaxConcurrent",
        [Rule.RunGlobalActive] = "Arena:MaxConcurrentRuns",
        [Rule.EmailGlobalHour] = "Email:MaxPerHour",
        [Rule.EmailGlobalDay] = "Email:MaxPerDay",
    };

    private Dictionary<string, (int Limit, int Seconds)> Defaults()
    {
        // A model-call slot must outlive the longest allowed call, or a second call could start while the first still runs.
        var aiSlot = (int)Math.Clamp(config.GetValue("Llm:TotalTimeoutSeconds", 100.0), 10, 600) + 30;
        return new()
        {
            [Rule.LoginAccount] = (20, 15 * 60),
            [Rule.LoginIp] = (120, 10 * 60),
            [Rule.OtpVerify] = (10, 15 * 60),
            [Rule.RegisterIp] = (20, 60 * 60),
            [Rule.EmailRecipient] = (4, 60 * 60),
            [Rule.EmailClient] = (10, 60 * 60),
            [Rule.EmailGlobalHour] = (150, 60 * 60),
            [Rule.EmailGlobalDay] = (400, 24 * 60 * 60),
            [Rule.RunUserMinute] = (12, 60),
            [Rule.RunUserHour] = (200, 60 * 60),
            [Rule.RunUserDay] = (800, 24 * 60 * 60),
            [Rule.RunUserActive] = (1, 90),
            [Rule.RunGlobalActive] = (4, 90),
            [Rule.AiUserDay] = (20, 24 * 60 * 60),
            [Rule.AiGlobalDay] = (500, 24 * 60 * 60),
            [Rule.AiUserActive] = (1, aiSlot),
            [Rule.AiGlobalActive] = (4, aiSlot),
            [Rule.StatementFetchClient] = (10, 10 * 60),
            [Rule.StatementFetchGlobal] = (25, 60),
            [Rule.ResourcesGlobalDay] = (100, 24 * 60 * 60),
        };
    }

    public UsageRule Get(string name)
    {
        var (limit, seconds) = Defaults().TryGetValue(name, out var d) ? d : throw new ArgumentException($"Unknown limit '{name}'.", nameof(name));
        if (LegacyLimitKeys.TryGetValue(name, out var legacy)) limit = config.GetValue(legacy, limit);
        limit = config.GetValue($"Limits:{name}:Limit", limit);
        seconds = config.GetValue($"Limits:{name}:WindowSeconds", seconds);
        return new UsageRule(name, Math.Clamp(limit, 1, 1_000_000), TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 7 * 24 * 60 * 60)));
    }
}

internal static class UsageWindow
{
    // Keys stay short: a long subject is replaced by its hash.
    public static string Subject(string subject) => subject.Length <= 48 ? subject : UsageKey.Hashed(subject);

    // Fixed windows aligned to the UTC clock: every instance computes the same window for the same moment.
    public static (string Key, DateTime End) For(UsageRule rule, string subject, DateTime nowUtc)
    {
        var seconds = Math.Max(1L, (long)rule.Window.TotalSeconds);
        var unix = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        var bucket = unix / seconds;
        var end = DateTimeOffset.FromUnixTimeSeconds((bucket + 1) * seconds).UtcDateTime;
        return ($"C{rule.Name}:{Subject(subject)}:{bucket}", end);
    }
}

// In-process counters. Used when there is no shared store (tests, a single instance) and as the fallback when
// the database cannot be reached. Memory is bounded: when it is full new subjects are refused, not remembered.
public sealed class MemoryUsageLimiter(TimeProvider clock) : IUsageLimiter
{
    private const int MaxEntries = 200_000;
    private readonly object _lock = new();
    private readonly Dictionary<string, (int Count, DateTime Expires)> _counters = [];
    private readonly Dictionary<string, Dictionary<Guid, DateTime>> _leases = [];
    private DateTime _nextSweep = DateTime.MinValue;

    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public Task<LimitResult> ConsumeAsync(UsageRule rule, string subject, CancellationToken ct)
    {
        var now = Now;
        var (key, end) = UsageWindow.For(rule, subject, now);
        lock (_lock)
        {
            Sweep(now);
            if (_counters.TryGetValue(key, out var entry))
            {
                if (entry.Count >= rule.Limit) return Task.FromResult(new LimitResult(false, end - now));
                _counters[key] = (entry.Count + 1, entry.Expires);
            }
            else
            {
                if (_counters.Count >= MaxEntries) return Task.FromResult(new LimitResult(false, TimeSpan.FromSeconds(30)));
                _counters[key] = (1, end);
            }
        }
        return Task.FromResult(new LimitResult(true, TimeSpan.Zero));
    }

    public Task RefundAsync(UsageRule rule, string subject, CancellationToken ct)
    {
        var (key, _) = UsageWindow.For(rule, subject, Now);
        lock (_lock)
            if (_counters.TryGetValue(key, out var entry) && entry.Count > 0)
                _counters[key] = (entry.Count - 1, entry.Expires);
        return Task.CompletedTask;
    }

    public Task<IUsageLease?> TryLeaseAsync(UsageRule rule, string subject, CancellationToken ct)
    {
        var now = Now;
        var key = $"L{rule.Name}:{UsageWindow.Subject(subject)}";
        lock (_lock)
        {
            Sweep(now);
            if (!_leases.TryGetValue(key, out var held))
            {
                if (_leases.Count >= MaxEntries) return Task.FromResult<IUsageLease?>(null);
                held = [];
                _leases[key] = held;
            }
            foreach (var expired in held.Where(l => l.Value <= now).Select(l => l.Key).ToList()) held.Remove(expired);
            if (held.Count >= rule.Limit) return Task.FromResult<IUsageLease?>(null);
            var id = Guid.NewGuid();
            held[id] = now + rule.Window;
            return Task.FromResult<IUsageLease?>(new Lease(this, key, id));
        }
    }

    private void Release(string key, Guid id)
    {
        lock (_lock)
            if (_leases.TryGetValue(key, out var held) && held.Remove(id) && held.Count == 0)
                _leases.Remove(key);
    }

    private void Sweep(DateTime now)
    {
        if (now < _nextSweep) return;
        _nextSweep = now.AddMinutes(1);
        foreach (var key in _counters.Where(c => c.Value.Expires <= now).Select(c => c.Key).ToList()) _counters.Remove(key);
        foreach (var (key, held) in _leases.ToList())
        {
            foreach (var id in held.Where(l => l.Value <= now).Select(l => l.Key).ToList()) held.Remove(id);
            if (held.Count == 0) _leases.Remove(key);
        }
    }

    private sealed class Lease(MemoryUsageLimiter owner, string key, Guid id) : IUsageLease
    {
        public ValueTask DisposeAsync()
        {
            owner.Release(key, id);
            return ValueTask.CompletedTask;
        }
    }
}

// The shared store: one row per counter (or per lease) in dbo.UsageCounters, so all API instances see the same numbers.
// Every step is a single atomic statement; nothing relies on a lock held in this process. If SQL Server cannot be
// used (down, table missing) the memory limiter takes over for a short while, so limits keep working per instance.
public sealed class DbUsageLimiter(IServiceScopeFactory scopes, MemoryUsageLimiter fallback, TimeProvider clock, ILogger<DbUsageLimiter> logger) : IUsageLimiter
{
    private const int MaxKeyLength = 160;
    private static readonly TimeSpan RetryDatabaseAfter = TimeSpan.FromSeconds(30);

    private const string IncrementSql =
        "UPDATE dbo.UsageCounters SET [Count] = [Count] + 1 WHERE [Key] = @key AND [Count] < @limit";
    // WITH (UPDLOCK, HOLDLOCK) makes two requests that create the same counter at the same moment take turns.
    private const string InsertSql =
        "INSERT INTO dbo.UsageCounters ([Key], [Count], [ExpiresAt]) SELECT @key, 1, @expires " +
        "WHERE NOT EXISTS (SELECT 1 FROM dbo.UsageCounters WITH (UPDLOCK, HOLDLOCK) WHERE [Key] = @key)";
    private const string RefundSql =
        "UPDATE dbo.UsageCounters SET [Count] = [Count] - 1 WHERE [Key] = @key AND [Count] > 0";
    // The slot is taken only if fewer than @max unexpired slots exist for this subject. The range lock makes the
    // count and the insert one step, so parallel requests (on any instance) cannot both take the last slot.
    private const string LeaseSql =
        "INSERT INTO dbo.UsageCounters ([Key], [Count], [ExpiresAt]) SELECT @key, 1, DATEADD(SECOND, @ttl, SYSUTCDATETIME()) " +
        "WHERE (SELECT COUNT(*) FROM dbo.UsageCounters WITH (UPDLOCK, HOLDLOCK) WHERE [Key] LIKE @pattern ESCAPE '\\' AND [ExpiresAt] > SYSUTCDATETIME()) < @max";
    private const string ReleaseSql = "DELETE FROM dbo.UsageCounters WHERE [Key] = @key";
    private const string PurgeSql = "DELETE TOP (500) FROM dbo.UsageCounters WHERE [ExpiresAt] < SYSUTCDATETIME()";

    private DateTime _databaseDownUntil = DateTime.MinValue;
    private DateTime _nextPurge = DateTime.MinValue;
    private int _isSqlServer = -1; // -1 not checked yet

    public async Task<LimitResult> ConsumeAsync(UsageRule rule, string subject, CancellationToken ct)
    {
        if (!DatabaseUsable()) return await fallback.ConsumeAsync(rule, subject, ct);
        try { return await ConsumeInDatabaseAsync(rule, subject, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            MarkDatabaseDown(e);
            return await fallback.ConsumeAsync(rule, subject, ct);
        }
    }

    public async Task RefundAsync(UsageRule rule, string subject, CancellationToken ct)
    {
        if (!DatabaseUsable()) { await fallback.RefundAsync(rule, subject, ct); return; }
        try
        {
            var (key, _) = UsageWindow.For(rule, subject, clock.GetUtcNow().UtcDateTime);
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DevTreeDbContext>();
            await db.Database.ExecuteSqlRawAsync(RefundSql, new object[] { P("@key", SqlDbType.NVarChar, Fit(key)) }, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            MarkDatabaseDown(e);
            await fallback.RefundAsync(rule, subject, ct);
        }
    }

    public async Task<IUsageLease?> TryLeaseAsync(UsageRule rule, string subject, CancellationToken ct)
    {
        if (!DatabaseUsable()) return await fallback.TryLeaseAsync(rule, subject, ct);
        try
        {
            var prefix = $"L{rule.Name}:{UsageWindow.Subject(subject)}:";
            var key = prefix + Guid.NewGuid().ToString("N");
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DevTreeDbContext>();
            var rows = await db.Database.ExecuteSqlRawAsync(LeaseSql, new object[]
            {
                P("@key", SqlDbType.NVarChar, Fit(key)),
                P("@pattern", SqlDbType.NVarChar, EscapeLike(prefix) + "%"),
                P("@ttl", SqlDbType.Int, (int)Math.Ceiling(rule.Window.TotalSeconds)),
                P("@max", SqlDbType.Int, rule.Limit),
            }, ct);
            return rows == 1 ? new DbLease(this, Fit(key)) : null;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            MarkDatabaseDown(e);
            return await fallback.TryLeaseAsync(rule, subject, ct);
        }
    }

    private async Task<LimitResult> ConsumeInDatabaseAsync(UsageRule rule, string subject, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var (rawKey, end) = UsageWindow.For(rule, subject, now);
        var key = Fit(rawKey);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<DevTreeDbContext>();

        object[] Increment() => [P("@key", SqlDbType.NVarChar, key), P("@limit", SqlDbType.Int, rule.Limit)];
        object[] Insert() => [P("@key", SqlDbType.NVarChar, key), P("@expires", SqlDbType.DateTime2, end.AddHours(1))];

        // 1) count it if the counter exists and has room, 2) else create it, 3) else (it appeared meanwhile) try 1 again.
        var counted = await db.Database.ExecuteSqlRawAsync(IncrementSql, Increment(), ct) == 1
            || await db.Database.ExecuteSqlRawAsync(InsertSql, Insert(), ct) == 1
            || await db.Database.ExecuteSqlRawAsync(IncrementSql, Increment(), ct) == 1;

        await PurgeAsync(db, now);
        return counted ? new LimitResult(true, TimeSpan.Zero) : new LimitResult(false, end - now);
    }

    // Old rows are removed a little at a time, at most once every two minutes per instance.
    private async Task PurgeAsync(DevTreeDbContext db, DateTime now)
    {
        if (now < _nextPurge) return;
        _nextPurge = now.AddMinutes(2);
        try { await db.Database.ExecuteSqlRawAsync(PurgeSql); }
        catch (Exception e) { logger.LogDebug("Could not purge old usage counters: {Error}", e.GetType().Name); }
    }

    private async Task ReleaseAsync(string key)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<DevTreeDbContext>();
            await db.Database.ExecuteSqlRawAsync(ReleaseSql, new object[] { P("@key", SqlDbType.NVarChar, key) });
        }
        catch (Exception e)
        {
            // The slot expires on its own; nothing else to do.
            logger.LogDebug("Could not release a usage slot: {Error}", e.GetType().Name);
        }
    }

    private bool DatabaseUsable()
    {
        if (clock.GetUtcNow().UtcDateTime < _databaseDownUntil) return false;
        if (_isSqlServer < 0)
        {
            using var scope = scopes.CreateScope();
            _isSqlServer = scope.ServiceProvider.GetRequiredService<DevTreeDbContext>().Database.IsSqlServer() ? 1 : 0;
        }
        return _isSqlServer == 1;
    }

    private void MarkDatabaseDown(Exception e)
    {
        _databaseDownUntil = clock.GetUtcNow().UtcDateTime + RetryDatabaseAfter;
        logger.LogWarning("Shared usage limits are unavailable ({Error}); counting in memory for {Seconds} s.", e.GetType().Name, (int)RetryDatabaseAfter.TotalSeconds);
    }

    private static SqlParameter P(string name, SqlDbType type, object value) => new(name, type) { Value = value };

    // The column holds 160 characters. Keys built from the rule names and bounded subjects are far shorter;
    // this only guards against a future caller passing something long.
    private static string Fit(string key) => key.Length <= MaxKeyLength ? key : "H" + UsageKey.Hashed(key);

    private static string EscapeLike(string text) =>
        text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_").Replace("[", "\\[");

    private sealed class DbLease(DbUsageLimiter owner, string key) : IUsageLease
    {
        private int _released;
        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) await owner.ReleaseAsync(key);
        }
    }
}

public static class LimitsRegistration
{
    public static IServiceCollection AddDevTreeLimits(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<UsageRules>();
        services.AddSingleton<MemoryUsageLimiter>();
        services.AddSingleton<IUsageLimiter, DbUsageLimiter>();
        return services;
    }
}
