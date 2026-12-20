using System.Net;
using System.Reflection;
using DevTree.Application;
using DevTree.Infrastructure.Arena;
using DevTree.Infrastructure.Caching;
using DevTree.Infrastructure.Email;
using DevTree.Infrastructure.Import;
using DevTree.Infrastructure.Limits;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace DevTree.Tests;

internal sealed class ManualClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => _now;
    public void Advance(TimeSpan by) => _now += by;
}

internal static class Cfg
{
    public static IConfiguration Of(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.ToDictionary(v => v.Key, v => (string?)v.Value)).Build();
}

public class UsageLimiterTests
{
    private static readonly UsageRule PerMinute = new("Test", 3, TimeSpan.FromMinutes(1));

    [Fact]
    public async Task Uses_are_allowed_up_to_the_limit_and_then_refused_with_a_retry_time()
    {
        var limiter = new MemoryUsageLimiter(new ManualClock());

        for (var i = 0; i < 3; i++) Assert.True((await limiter.ConsumeAsync(PerMinute, "a", default)).Allowed);
        var refused = await limiter.ConsumeAsync(PerMinute, "a", default);

        Assert.False(refused.Allowed);
        Assert.InRange(refused.RetryAfter.TotalSeconds, 1, 60);
    }

    [Fact]
    public async Task Subjects_do_not_share_a_counter_and_the_window_resets()
    {
        var clock = new ManualClock();
        var limiter = new MemoryUsageLimiter(clock);
        for (var i = 0; i < 3; i++) await limiter.ConsumeAsync(PerMinute, "a", default);

        Assert.True((await limiter.ConsumeAsync(PerMinute, "b", default)).Allowed);
        Assert.False((await limiter.ConsumeAsync(PerMinute, "a", default)).Allowed);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True((await limiter.ConsumeAsync(PerMinute, "a", default)).Allowed);
    }

    [Fact]
    public async Task A_refund_gives_one_use_back_and_never_goes_below_zero()
    {
        var limiter = new MemoryUsageLimiter(new ManualClock());
        for (var i = 0; i < 3; i++) await limiter.ConsumeAsync(PerMinute, "a", default);

        await limiter.RefundAsync(PerMinute, "a", default);
        Assert.True((await limiter.ConsumeAsync(PerMinute, "a", default)).Allowed);
        Assert.False((await limiter.ConsumeAsync(PerMinute, "a", default)).Allowed);

        for (var i = 0; i < 10; i++) await limiter.RefundAsync(PerMinute, "never-used", default);
        for (var i = 0; i < 3; i++) Assert.True((await limiter.ConsumeAsync(PerMinute, "never-used", default)).Allowed);
        Assert.False((await limiter.ConsumeAsync(PerMinute, "never-used", default)).Allowed);
    }

    [Fact]
    public async Task Parallel_requests_cannot_get_more_than_the_limit()
    {
        var limiter = new MemoryUsageLimiter(new ManualClock());
        var rule = new UsageRule("Race", 10, TimeSpan.FromHours(1));

        var results = await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Task.Run(() => limiter.ConsumeAsync(rule, "x", default))));

        Assert.Equal(10, results.Count(r => r.Allowed));
    }

    [Fact]
    public async Task Leases_cap_what_runs_at_once_and_give_the_slot_back_when_disposed()
    {
        var limiter = new MemoryUsageLimiter(new ManualClock());
        var rule = new UsageRule("Slots", 2, TimeSpan.FromMinutes(1));

        var one = await limiter.TryLeaseAsync(rule, "all", default);
        var two = await limiter.TryLeaseAsync(rule, "all", default);
        Assert.NotNull(one);
        Assert.NotNull(two);
        Assert.Null(await limiter.TryLeaseAsync(rule, "all", default));

        await one!.DisposeAsync();
        await one.DisposeAsync(); // releasing twice must not free a second slot
        var three = await limiter.TryLeaseAsync(rule, "all", default);
        Assert.NotNull(three);
        Assert.Null(await limiter.TryLeaseAsync(rule, "all", default));
    }

    [Fact]
    public async Task A_lease_that_is_never_released_expires_by_itself()
    {
        var clock = new ManualClock();
        var limiter = new MemoryUsageLimiter(clock);
        var rule = new UsageRule("Slots", 1, TimeSpan.FromSeconds(90));

        Assert.NotNull(await limiter.TryLeaseAsync(rule, "u", default));
        Assert.Null(await limiter.TryLeaseAsync(rule, "u", default));
        clock.Advance(TimeSpan.FromSeconds(91));

        Assert.NotNull(await limiter.TryLeaseAsync(rule, "u", default));
    }

    [Fact]
    public async Task Very_long_subjects_are_accepted_and_still_separate()
    {
        var limiter = new MemoryUsageLimiter(new ManualClock());
        var rule = new UsageRule("Long", 1, TimeSpan.FromHours(1));

        Assert.True((await limiter.ConsumeAsync(rule, new string('a', 5000), default)).Allowed);
        Assert.False((await limiter.ConsumeAsync(rule, new string('a', 5000), default)).Allowed);
        Assert.True((await limiter.ConsumeAsync(rule, new string('b', 5000), default)).Allowed);
    }
}

public class UsageRulesTests
{
    [Fact]
    public void Defaults_apply_and_configuration_overrides_them()
    {
        var plain = new UsageRules(Cfg.Of());
        Assert.Equal(4, plain.Get(Rule.EmailRecipient).Limit);

        var tuned = new UsageRules(Cfg.Of(("Limits:EmailRecipient:Limit", "9"), ("Limits:EmailRecipient:WindowSeconds", "120")));
        Assert.Equal(9, tuned.Get(Rule.EmailRecipient).Limit);
        Assert.Equal(TimeSpan.FromMinutes(2), tuned.Get(Rule.EmailRecipient).Window);
    }

    [Fact]
    public void Existing_settings_keep_working()
    {
        var rules = new UsageRules(Cfg.Of(("Llm:DailyLimitPerUser", "7"), ("Arena:MaxConcurrentRuns", "3"), ("Llm:MaxConcurrent", "2")));

        Assert.Equal(7, rules.Get(Rule.AiUserDay).Limit);
        Assert.Equal(3, rules.Get(Rule.RunGlobalActive).Limit);
        Assert.Equal(2, rules.Get(Rule.AiGlobalActive).Limit);
    }

    [Fact]
    public void Nonsense_values_are_clamped_and_unknown_names_are_rejected()
    {
        var rules = new UsageRules(Cfg.Of(("Limits:LoginIp:Limit", "-5"), ("Limits:LoginIp:WindowSeconds", "0")));

        Assert.Equal(1, rules.Get(Rule.LoginIp).Limit);
        Assert.Equal(TimeSpan.FromSeconds(1), rules.Get(Rule.LoginIp).Window);
        Assert.Throws<ArgumentException>(() => rules.Get("Nope"));
    }

    [Fact]
    public void A_model_call_slot_outlives_the_longest_allowed_call()
    {
        var rules = new UsageRules(Cfg.Of(("Llm:TotalTimeoutSeconds", "200")));

        Assert.True(rules.Get(Rule.AiUserActive).Window > TimeSpan.FromSeconds(200));
    }

    [Fact]
    public void Mailbox_keys_ignore_case_and_plus_tags_but_not_the_address()
    {
        Assert.Equal(UsageKey.Mailbox("Victim@Example.com"), UsageKey.Mailbox(" victim+spam1@example.com "));
        Assert.NotEqual(UsageKey.Mailbox("victim@example.com"), UsageKey.Mailbox("other@example.com"));
        Assert.NotEqual(UsageKey.Mailbox("victim@example.com"), UsageKey.Mailbox("victim@example.org"));
    }
}

public class EmailThrottleTests
{
    private static EmailThrottle Throttle(out MemoryUsageLimiter limiter, params (string, string)[] config)
    {
        limiter = new MemoryUsageLimiter(new ManualClock());
        return new EmailThrottle(limiter, new UsageRules(Cfg.Of(config)));
    }

    [Fact]
    public async Task One_mailbox_cannot_be_flooded_even_with_plus_tags_and_other_addresses()
    {
        var throttle = Throttle(out _, ("Limits:EmailRecipient:Limit", "2"), ("Limits:EmailClient:Limit", "100"));

        Assert.True((await throttle.ReserveAsync("victim@example.com", "ip1", default)).Allowed);
        Assert.True((await throttle.ReserveAsync("VICTIM+a@example.com", "ip2", default)).Allowed);
        var third = await throttle.ReserveAsync("victim+b@example.com", "ip3", default);

        Assert.Equal(EmailPermit.RecipientLimited, third.Permit);
        Assert.True(third.RetryAfter > TimeSpan.Zero);
    }

    [Fact]
    public async Task One_client_cannot_mail_many_people()
    {
        var throttle = Throttle(out _, ("Limits:EmailClient:Limit", "3"));

        for (var i = 0; i < 3; i++) Assert.True((await throttle.ReserveAsync($"user{i}@example.com", "ip1", default)).Allowed);
        Assert.Equal(EmailPermit.ClientLimited, (await throttle.ReserveAsync("user9@example.com", "ip1", default)).Permit);
        Assert.True((await throttle.ReserveAsync("user9@example.com", "ip2", default)).Allowed);
    }

    [Fact]
    public async Task The_whole_site_has_an_hourly_and_a_daily_budget()
    {
        var hourly = Throttle(out _, ("Email:MaxPerHour", "2"));
        Assert.True((await hourly.ReserveAsync("a@example.com", "ip1", default)).Allowed);
        Assert.True((await hourly.ReserveAsync("b@example.com", "ip2", default)).Allowed);
        Assert.Equal(EmailPermit.ServiceBusy, (await hourly.ReserveAsync("c@example.com", "ip3", default)).Permit);

        var daily = Throttle(out _, ("Email:MaxPerDay", "1"));
        Assert.True((await daily.ReserveAsync("a@example.com", "ip1", default)).Allowed);
        Assert.Equal(EmailPermit.ServiceBusy, (await daily.ReserveAsync("b@example.com", "ip2", default)).Permit);
    }

    [Fact]
    public async Task A_refused_request_does_not_use_up_the_narrower_limits()
    {
        var throttle = Throttle(out _, ("Email:MaxPerHour", "1"), ("Limits:EmailRecipient:Limit", "2"));
        Assert.True((await throttle.ReserveAsync("a@example.com", "ip1", default)).Allowed);

        // The site budget is gone, so nothing is sent for b@: b's own allowance must stay untouched.
        for (var i = 0; i < 5; i++) Assert.Equal(EmailPermit.ServiceBusy, (await throttle.ReserveAsync("b@example.com", "ip2", default)).Permit);
        Assert.Equal(EmailPermit.ServiceBusy, (await throttle.ReserveAsync("b@example.com", "ip2", default)).Permit); // never RecipientLimited
    }
}

public class ProblemLibraryLimitsTests
{
    [Fact]
    public async Task Searches_use_their_own_cache_and_cannot_push_out_the_browsing_pages()
    {
        var browse = new MemoryCache(new MemoryCacheOptions { SizeLimit = 5 });
        var adhoc = new MemoryCache(new MemoryCacheOptions { SizeLimit = 5 });
        var library = new ProblemLibraryCache(browse, TimeProvider.System, adhoc);
        var loads = 0;
        Task<int> Load(CancellationToken _) => Task.FromResult(++loads);

        await library.GetOrAddAsync("page:1", TimeSpan.FromMinutes(1), Load, default);
        for (var i = 0; i < 200; i++) await library.GetOrAddAsync($"count:search{i}", TimeSpan.FromSeconds(15), Load, default, adhoc: true);

        Assert.True(adhoc.Count <= 5);
        var before = loads;
        await library.GetOrAddAsync("page:1", TimeSpan.FromMinutes(1), Load, default);
        Assert.Equal(before, loads); // still cached
    }

    [Fact]
    public async Task When_too_many_loads_are_running_the_next_request_fails_fast_instead_of_queueing()
    {
        var cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var library = new ProblemLibraryCache(cache, TimeProvider.System);
        var release = new TaskCompletionSource();
        var started = 0;
        async Task<int> Slow(CancellationToken _) { Interlocked.Increment(ref started); await release.Task; return 1; }

        var running = Enumerable.Range(0, ProblemLibraryCache.MaxConcurrentLoads)
            .Select(i => library.GetOrAddAsync($"k{i}", TimeSpan.FromMinutes(1), Slow, default)).ToList();
        while (Volatile.Read(ref started) < ProblemLibraryCache.MaxConcurrentLoads) await Task.Delay(10);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<LibraryBusyException>(() => library.GetOrAddAsync("another", TimeSpan.FromMinutes(1), Slow, cts.Token));
        release.SetResult();
        await Task.WhenAll(running);
    }
}

public class StatementFetcherLimitsTests
{
    private const string Url = "https://codeforces.com/problemset/problem/1/A";
    private const string Page = "<html><body><div class=\"problem-statement\"><div>Hello</div></div></body></html>";

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref Calls);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static HttpResponseMessage Html(string body, string type = "text/html") =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, type) };

    private static StatementFetcher Fetcher(Handler handler, ManualClock? clock = null, params (string, string)[] config)
    {
        var cfg = Cfg.Of(config);
        clock ??= new ManualClock();
        return new StatementFetcher(new Factory(handler), new MemoryUsageLimiter(clock), new UsageRules(cfg), clock, NullLogger<StatementFetcher>.Instance);
    }

    [Fact]
    public async Task A_statement_is_downloaded_once_and_then_served_from_the_cache()
    {
        var handler = new Handler(_ => Html(Page));
        var fetcher = Fetcher(handler);

        var first = await fetcher.GetAsync(Url, "u:1", default);
        var second = await fetcher.GetAsync(Url, "u:2", default);

        Assert.NotNull(first);
        Assert.Equal(first, second);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Visitors_asking_at_the_same_moment_share_one_download()
    {
        var gate = new TaskCompletionSource();
        var handler = new Handler(_ => { gate.Task.Wait(); return Html(Page); });
        var fetcher = Fetcher(handler);

        var all = Enumerable.Range(0, 10).Select(i => Task.Run(() => fetcher.GetAsync(Url, $"u:{i}", default))).ToList();
        await Task.Delay(300);
        gate.SetResult();
        await Task.WhenAll(all);

        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task One_visitor_can_only_trigger_a_few_downloads_but_others_are_not_affected()
    {
        var handler = new Handler(_ => Html(Page));
        var fetcher = Fetcher(handler, config: [("Limits:StatementFetchClient:Limit", "2"), ("Limits:StatementFetchGlobal:Limit", "100")]);

        await fetcher.GetAsync("https://codeforces.com/problemset/problem/1/A", "ip:1", default);
        await fetcher.GetAsync("https://codeforces.com/problemset/problem/1/B", "ip:1", default);
        await Assert.ThrowsAsync<StatementThrottledException>(() => fetcher.GetAsync("https://codeforces.com/problemset/problem/1/C", "ip:1", default));
        Assert.NotNull(await fetcher.GetAsync("https://codeforces.com/problemset/problem/1/C", "ip:2", default));
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task The_whole_site_has_a_download_budget_per_source_host()
    {
        var handler = new Handler(_ => Html(Page));
        var fetcher = Fetcher(handler, config: [("Limits:StatementFetchGlobal:Limit", "2"), ("Limits:StatementFetchClient:Limit", "100")]);

        await fetcher.GetAsync("https://codeforces.com/problemset/problem/1/A", "ip:1", default);
        await fetcher.GetAsync("https://codeforces.com/problemset/problem/1/B", "ip:2", default);
        var ex = await Assert.ThrowsAsync<StatementThrottledException>(() => fetcher.GetAsync("https://codeforces.com/problemset/problem/1/C", "ip:3", default));

        Assert.True(ex.RetryAfter > TimeSpan.Zero);
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task When_the_source_site_refuses_us_we_stop_calling_it_for_a_while()
    {
        var clock = new ManualClock();
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var fetcher = Fetcher(handler, clock, ("Limits:StatementFetchClient:Limit", "100"), ("Limits:StatementFetchGlobal:Limit", "100"));

        await Assert.ThrowsAsync<StatementThrottledException>(() => fetcher.GetAsync("https://codeforces.com/problemset/problem/1/A", "ip:1", default));
        await Assert.ThrowsAsync<StatementThrottledException>(() => fetcher.GetAsync("https://codeforces.com/problemset/problem/1/B", "ip:2", default));
        Assert.Equal(1, handler.Calls); // the second request never left the server

        clock.Advance(TimeSpan.FromMinutes(11));
        await Assert.ThrowsAsync<StatementThrottledException>(() => fetcher.GetAsync("https://codeforces.com/problemset/problem/1/B", "ip:2", default));
        Assert.Equal(2, handler.Calls);
    }

    [Fact]
    public async Task A_page_that_has_no_statement_is_remembered_so_it_is_not_asked_for_again()
    {
        var handler = new Handler(_ => Html("<html>nothing here</html>"));
        var fetcher = Fetcher(handler);

        Assert.Null(await fetcher.GetAsync(Url, "u:1", default));
        Assert.Null(await fetcher.GetAsync(Url, "u:2", default));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Other_hosts_and_non_html_answers_are_never_used()
    {
        var handler = new Handler(_ => Html(Page, "application/octet-stream"));
        var fetcher = Fetcher(handler);

        Assert.Null(await fetcher.GetAsync("https://evil.example/problemset/problem/1/A", "u:1", default));
        Assert.Null(await fetcher.GetAsync("http://codeforces.com/problemset/problem/1/A", "u:1", default));
        Assert.Equal(0, handler.Calls);
        Assert.Null(await fetcher.GetAsync(Url, "u:1", default));
    }

    [Fact]
    public async Task A_huge_download_is_dropped()
    {
        var handler = new Handler(_ => Html(new string('x', 4 * 1024 * 1024)));
        var fetcher = Fetcher(handler);

        Assert.Null(await fetcher.GetAsync(Url, "u:1", default));
    }
}

public class RunAdmissionTests
{
    private class StoreProxy : DispatchProxy
    {
        public int Pending;
        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            method!.Name == nameof(IArenaStore.CountAllPendingAsync) ? Task.FromResult(Pending) : throw new NotImplementedException(method.Name);
    }

    private static (RunAdmission Admission, StoreProxy Store) Make(params (string, string)[] config)
    {
        var store = DispatchProxy.Create<IArenaStore, StoreProxy>();
        var proxy = (StoreProxy)(object)store;
        var options = new ArenaOptions(true, 2, 65536, TimeSpan.FromSeconds(10), 5, MaxConcurrentRuns: 2, RunBacklogLimit: 10);
        var limiter = new MemoryUsageLimiter(new ManualClock());
        return (new RunAdmission(limiter, new UsageRules(Cfg.Of(config)), store, options), proxy);
    }

    [Fact]
    public async Task A_user_runs_one_program_at_a_time_across_instances_and_gets_the_slot_back_afterwards()
    {
        var (admission, _) = Make();
        var user = Guid.NewGuid();

        await using (var first = await admission.EnterAsync(user, default))
        {
            Assert.Equal(RunRefusal.None, first.Refusal);
            await using var second = await admission.EnterAsync(user, default);
            Assert.Equal(RunRefusal.UserBusy, second.Refusal);
        }
        await using var again = await admission.EnterAsync(user, default);
        Assert.Equal(RunRefusal.None, again.Refusal);
    }

    [Fact]
    public async Task The_site_wide_number_of_runs_is_capped_so_one_crowd_cannot_fill_judge0()
    {
        var (admission, _) = Make(("Arena:MaxConcurrentRuns", "2"));

        await using var a = await admission.EnterAsync(Guid.NewGuid(), default);
        await using var b = await admission.EnterAsync(Guid.NewGuid(), default);
        await using var c = await admission.EnterAsync(Guid.NewGuid(), default);

        Assert.Equal(RunRefusal.None, a.Refusal);
        Assert.Equal(RunRefusal.None, b.Refusal);
        Assert.Equal(RunRefusal.SiteBusy, c.Refusal);
    }

    [Fact]
    public async Task Contest_judging_has_priority_over_editor_runs()
    {
        var (admission, store) = Make();
        store.Pending = 10;

        await using var permit = await admission.EnterAsync(Guid.NewGuid(), default);

        Assert.Equal(RunRefusal.Backlog, permit.Refusal);
        Assert.True(permit.RetryAfter > TimeSpan.Zero);
    }

    [Fact]
    public async Task A_user_has_a_budget_per_minute_and_a_refused_run_gives_its_slots_back()
    {
        var (admission, _) = Make(("Limits:RunUserMinute:Limit", "2"));
        var user = Guid.NewGuid();

        for (var i = 0; i < 2; i++) { await using var ok = await admission.EnterAsync(user, default); Assert.Equal(RunRefusal.None, ok.Refusal); }
        await using (var over = await admission.EnterAsync(user, default)) Assert.Equal(RunRefusal.RateLimited, over.Refusal);

        // The refusal did not leave a slot taken (otherwise this would say UserBusy).
        await using var after = await admission.EnterAsync(user, default);
        Assert.Equal(RunRefusal.RateLimited, after.Refusal);
    }

    [Fact]
    public async Task A_refunded_run_does_not_count_against_the_budget()
    {
        var (admission, _) = Make(("Limits:RunUserMinute:Limit", "1"));
        var user = Guid.NewGuid();

        await using (var failed = await admission.EnterAsync(user, default)) await failed.RefundAsync();

        await using var next = await admission.EnterAsync(user, default);
        Assert.Equal(RunRefusal.None, next.Refusal);
    }
}
