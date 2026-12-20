using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DevTree.Application;
using DevTree.Infrastructure.Limits;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Llm;

// Answers are kept in a cache of their own (fixed size), never in the app-wide memory cache, so nothing else can
// evict them and they cannot evict anything else.
public sealed class AiResultCache : IDisposable
{
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = 500 });

    public bool TryGet(string key, [NotNullWhen(true)] out Understanding? value)
    {
        if (_cache.TryGetValue(key, out Understanding? hit) && hit is not null) { value = hit; return true; }
        value = null;
        return false;
    }

    public void Set(string key, Understanding value, TimeSpan ttl) =>
        _cache.Set(key, value, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl, Size = 1 });

    public void Dispose() => _cache.Dispose();
}

// Every model call costs money, so it is guarded in layers (see Rule.Ai*, all counted in the shared store so they hold
// across API instances and restarts):
//   - answers already known are free and need no slot;
//   - one call at a time per user, and a site-wide cap on parallel calls;
//   - a per-user and a site-wide daily budget (refunded when no usable answer came back);
//   - one overall deadline for the whole request (retries and provider fallbacks included) and one per call;
//   - the model's output length and the size of its HTTP reply are capped (see LlmSettings), and the reply is parsed
//     into a fixed shape with length limits (UnderstandingParser).
public partial class UnderstandingService(
    IEnumerable<ILlmProvider> providers, AiResultCache results, IUsageLimiter limiter, UsageRules rules, IConfiguration config, ILogger<UnderstandingService> logger)
{
    public const int MinStatementChars = 30;
    public const int MaxStatementChars = 8000;
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    // Null when the text may be sent to the model, otherwise a short reason for the user.
    public static string? Validate(string? statement)
    {
        if (string.IsNullOrWhiteSpace(statement)) return "Paste the problem statement.";
        if (statement.Length > MaxStatementChars) return $"The statement is too long (limit {MaxStatementChars} characters).";
        if (statement.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) return "The statement contains characters that are not allowed.";
        if (Whitespace().Replace(statement.Trim(), " ").Length < MinStatementChars) return "That is too short to be a problem statement.";
        return null;
    }

    public async Task<UnderstandingResult> AnalyzeAsync(string statement, Guid userId, CancellationToken ct)
    {
        var all = providers.ToList();
        var wanted = config["Llm:Provider"];
        var provider = all.FirstOrDefault(p => p.Name == wanted) ?? all.FirstOrDefault()
            ?? throw new LlmNotConfiguredException();

        // Same statement (ignoring whitespace) from any user reuses one answer.
        var normalized = Whitespace().Replace(statement.Trim(), " ");
        // The key holds the prompt version, so changing the system prompt never serves an answer made with the old one.
        var key = $"understand:{provider.Name}:{UnderstandingPrompt.Version}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))}";
        if (results.TryGet(key, out var hit)) return new(hit, true);

        var subject = UsageKey.User(userId);
        await using var userSlot = await limiter.TryLeaseAsync(rules.Get(Rule.AiUserActive), subject, ct)
            ?? throw new LlmBusyException(global: false);

        // Counted before the call: a slow or cancelled call still costs credits. It is given back only when nothing usable came back.
        var dayRule = rules.Get(Rule.AiUserDay);
        var siteRule = rules.Get(Rule.AiGlobalDay);
        if (!(await limiter.ConsumeAsync(dayRule, subject, ct)).Allowed) throw new LlmQuotaExceededException(dayRule.Limit);
        if (!(await limiter.ConsumeAsync(siteRule, "all", ct)).Allowed)
        {
            await limiter.RefundAsync(dayRule, subject, CancellationToken.None);
            throw new LlmBudgetExceededException();
        }

        async Task GiveBackAsync()
        {
            await limiter.RefundAsync(dayRule, subject, CancellationToken.None);
            await limiter.RefundAsync(siteRule, "all", CancellationToken.None);
        }

        var siteSlot = await limiter.TryLeaseAsync(rules.Get(Rule.AiGlobalActive), "all", ct);
        if (siteSlot is null)
        {
            await GiveBackAsync();
            throw new LlmBusyException(global: true);
        }
        await using var siteGuard = siteSlot;

        // A model sometimes returns cut-off or slightly malformed JSON: ask again once, then try the other configured providers.
        // The whole request (every attempt together) has one deadline, and each call has its own shorter one.
        Understanding? result = null;
        var failures = new List<string>();
        var order = new[] { provider }.Concat(all.Where(p => p != provider)).ToList();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(LlmSettings.TotalTimeout(config));
        foreach (var candidate in order)
        {
            for (var attempt = 0; attempt < 2 && result is null && !budget.IsCancellationRequested; attempt++)
            {
                try
                {
                    using var call = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
                    call.CancelAfter(LlmSettings.CallTimeout(config));
                    var raw = await candidate.CompleteAsync(UnderstandingPrompt.System, UnderstandingPrompt.User(statement), call.Token);
                    result = UnderstandingParser.Parse(raw);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Our own time limit, not the user leaving.
                    logger.LogWarning("{Provider} ran out of time (attempt {Attempt})", candidate.Name, attempt + 1);
                    failures.Add($"{candidate.Name}: timed out");
                    break;
                }
                catch (FormatException e)
                {
                    logger.LogWarning("Unusable reply from {Provider} (attempt {Attempt}): {Reason}", candidate.Name, attempt + 1, e.Message);
                    failures.Add($"{candidate.Name}: {e.Message}");
                }
                catch (LlmException e)
                {
                    logger.LogWarning(e, "{Provider} failed (attempt {Attempt})", candidate.Name, attempt + 1);
                    failures.Add($"{candidate.Name}: {e.Message}");
                    break; // provider down: go to the next one instead of repeating the same call
                }
            }
            if (result is not null || budget.IsCancellationRequested) break;
        }
        if (result is null)
        {
            // Nothing usable came back: give the user's request back (a failed call must not eat the daily limit).
            await GiveBackAsync();
            throw new LlmException(string.Join(" | ", failures.TakeLast(3)));
        }

        // Only validated answers are cached.
        results.Set(key, result, Ttl);
        return new(result, false);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}

public static class LlmRegistration
{
    public static IServiceCollection AddDevTreeLlm(this IServiceCollection services, IConfiguration config)
    {
        services.AddMemoryCache(o => o.SizeLimit = 5000);
        services.AddSingleton<AiResultCache>();
        services.AddScoped<UnderstandingService>();

        // Abliterator (the sponsor's OpenAI-compatible API): the key stays on the server, the browser never sees it.
        if (config["Abliterator:ApiKey"] is { Length: > 0 } abliteratorKey
            && Uri.TryCreate((config["Abliterator:BaseUrl"] ?? "").TrimEnd('/') + "/", UriKind.Absolute, out var abliteratorUrl))
        {
            services.AddHttpClient<OpenAiCompatibleProvider>(http =>
            {
                http.BaseAddress = abliteratorUrl;
                http.Timeout = LlmSettings.CallTimeout(config) + TimeSpan.FromSeconds(5);
                http.MaxResponseContentBufferSize = LlmSettings.MaxResponseBytes;
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {abliteratorKey}");
            });
            services.AddTransient<ILlmProvider>(sp => sp.GetRequiredService<OpenAiCompatibleProvider>());
        }

        if (config["Gemini:ApiKey"] is { Length: > 0 } geminiKey)
        {
            services.AddHttpClient<GeminiProvider>(http =>
            {
                http.BaseAddress = new Uri(config["Gemini:BaseUrl"] ?? "https://generativelanguage.googleapis.com/");
                http.Timeout = LlmSettings.CallTimeout(config) + TimeSpan.FromSeconds(5);
                http.MaxResponseContentBufferSize = LlmSettings.MaxResponseBytes;
                http.DefaultRequestHeaders.Add("x-goog-api-key", geminiKey);
            });
            services.AddTransient<ILlmProvider>(sp => sp.GetRequiredService<GeminiProvider>());
        }

        if (config["Groq:ApiKey"] is { Length: > 0 } groqKey)
        {
            services.AddHttpClient<GroqProvider>(http =>
            {
                http.BaseAddress = new Uri(config["Groq:BaseUrl"] ?? "https://api.groq.com/");
                http.Timeout = LlmSettings.CallTimeout(config) + TimeSpan.FromSeconds(5);
                http.MaxResponseContentBufferSize = LlmSettings.MaxResponseBytes;
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {groqKey}");
            });
            services.AddTransient<ILlmProvider>(sp => sp.GetRequiredService<GroqProvider>());
        }
        return services;
    }
}
