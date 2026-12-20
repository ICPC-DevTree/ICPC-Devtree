using DevTree.Application;
using DevTree.Infrastructure.Limits;

namespace DevTree.Infrastructure.Arena;

public enum RunRefusal { None, Backlog, UserBusy, SiteBusy, RateLimited }

// Proof that a run may use the shared Judge0. Dispose it when the run ends (it gives the slots back).
public sealed class RunPermit : IAsyncDisposable
{
    private readonly List<IUsageLease> _slots;
    private readonly List<(UsageRule Rule, string Subject)> _counted;
    private readonly IUsageLimiter _limiter;

    internal RunPermit(RunRefusal refusal, TimeSpan retryAfter, List<IUsageLease> slots, List<(UsageRule, string)> counted, IUsageLimiter limiter)
    {
        Refusal = refusal;
        RetryAfter = retryAfter;
        _slots = slots;
        _counted = counted;
        _limiter = limiter;
    }

    public RunRefusal Refusal { get; }
    public TimeSpan RetryAfter { get; }

    // The run never reached the sandbox (it is down): the user does not pay for it.
    public async Task RefundAsync()
    {
        foreach (var (rule, subject) in _counted) await _limiter.RefundAsync(rule, subject, CancellationToken.None);
        _counted.Clear();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var slot in _slots) await slot.DisposeAsync();
        _slots.Clear();
    }
}

// Decides who may use the shared Judge0 for an editor "Run", across ALL API instances (the in-process RunGate only
// sees its own instance). Contest judging has priority, so runs pause while the judging queue is long. Then:
// one run at a time per user, a site-wide cap on runs in flight, and per-user budgets per minute, hour and day.
public sealed class RunAdmission(IUsageLimiter limiter, UsageRules rules, IArenaStore store, ArenaOptions options)
{
    public async Task<RunPermit> EnterAsync(Guid userId, CancellationToken ct)
    {
        var slots = new List<IUsageLease>();
        var counted = new List<(UsageRule, string)>();
        var subject = UsageKey.User(userId);

        async Task<RunPermit> Refuse(RunRefusal why, TimeSpan retryAfter)
        {
            foreach (var (rule, s) in counted) await limiter.RefundAsync(rule, s, CancellationToken.None);
            foreach (var slot in slots) await slot.DisposeAsync();
            return new RunPermit(why, retryAfter, [], [], limiter);
        }

        if (await store.CountAllPendingAsync(ct) >= options.RunBacklogLimit) return await Refuse(RunRefusal.Backlog, TimeSpan.FromSeconds(15));

        var mine = await limiter.TryLeaseAsync(rules.Get(Rule.RunUserActive), subject, ct);
        if (mine is null) return await Refuse(RunRefusal.UserBusy, TimeSpan.FromSeconds(5));
        slots.Add(mine);

        var site = await limiter.TryLeaseAsync(rules.Get(Rule.RunGlobalActive), "all", ct);
        if (site is null) return await Refuse(RunRefusal.SiteBusy, TimeSpan.FromSeconds(5));
        slots.Add(site);

        foreach (var name in new[] { Rule.RunUserMinute, Rule.RunUserHour, Rule.RunUserDay })
        {
            var rule = rules.Get(name);
            var result = await limiter.ConsumeAsync(rule, subject, ct);
            if (!result.Allowed) return await Refuse(RunRefusal.RateLimited, result.RetryAfter);
            counted.Add((rule, subject));
        }
        return new RunPermit(RunRefusal.None, TimeSpan.Zero, slots, counted, limiter);
    }
}
