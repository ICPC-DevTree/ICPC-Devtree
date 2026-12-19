using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DevTree.Application;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Llm;

public partial class UnderstandingService(
    IEnumerable<ILlmProvider> providers, IMemoryCache cache, IConfiguration config, ILogger<UnderstandingService> logger)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(24);

    // One user can spend at most this many model calls per UTC day (answers served from the cache are free).
    // The counter lives in memory, so a restart resets it: the per-minute rate limit is the second layer.
    private int DailyLimit => config.GetValue("Llm:DailyLimitPerUser", 20);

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
        if (cache.TryGetValue(key, out Understanding? hit) && hit is not null) return new(hit, true);

        var quotaKey = $"understand-quota:{userId:N}:{DateTime.UtcNow:yyyyMMdd}";
        var used = cache.TryGetValue(quotaKey, out int count) ? count : 0;
        if (used >= DailyLimit) throw new LlmQuotaExceededException(DailyLimit);
        // Counted before the call: a failed or slow call still costs credits.
        cache.Set(quotaKey, used + 1, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(26), Size = 1 });

        // A model sometimes returns cut-off or slightly malformed JSON: ask again once, then try the other configured providers.
        Understanding? result = null;
        var failures = new List<string>();
        var order = new[] { provider }.Concat(all.Where(p => p != provider)).ToList();
        foreach (var candidate in order)
        {
            for (var attempt = 0; attempt < 2 && result is null; attempt++)
            {
                try
                {
                    var raw = await candidate.CompleteAsync(UnderstandingPrompt.System, UnderstandingPrompt.User(statement), ct);
                    result = UnderstandingParser.Parse(raw);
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
            if (result is not null) break;
        }
        if (result is null)
        {
            // Nothing usable came back: give the user's request back (a failed call must not eat the daily limit).
            cache.Set(quotaKey, Math.Max(0, used), new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(26), Size = 1 });
            throw new LlmException(string.Join(" | ", failures.TakeLast(3)));
        }

        // Only validated answers are cached.
        cache.Set(key, result, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl, Size = 1 });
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
        services.AddScoped<UnderstandingService>();

        // Abliterator (the sponsor's OpenAI-compatible API): the key stays on the server, the browser never sees it.
        if (config["Abliterator:ApiKey"] is { Length: > 0 } abliteratorKey
            && Uri.TryCreate((config["Abliterator:BaseUrl"] ?? "").TrimEnd('/') + "/", UriKind.Absolute, out var abliteratorUrl))
        {
            services.AddHttpClient<OpenAiCompatibleProvider>(http =>
            {
                http.BaseAddress = abliteratorUrl;
                http.Timeout = TimeSpan.FromSeconds(180);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {abliteratorKey}");
            });
            services.AddTransient<ILlmProvider>(sp => sp.GetRequiredService<OpenAiCompatibleProvider>());
        }

        if (config["Gemini:ApiKey"] is { Length: > 0 } geminiKey)
        {
            services.AddHttpClient<GeminiProvider>(http =>
            {
                http.BaseAddress = new Uri(config["Gemini:BaseUrl"] ?? "https://generativelanguage.googleapis.com/");
                http.Timeout = TimeSpan.FromSeconds(120);
                http.DefaultRequestHeaders.Add("x-goog-api-key", geminiKey);
            });
            services.AddTransient<ILlmProvider>(sp => sp.GetRequiredService<GeminiProvider>());
        }

        if (config["Groq:ApiKey"] is { Length: > 0 } groqKey)
        {
            services.AddHttpClient<GroqProvider>(http =>
            {
                http.BaseAddress = new Uri(config["Groq:BaseUrl"] ?? "https://api.groq.com/");
                http.Timeout = TimeSpan.FromSeconds(120);
                http.DefaultRequestHeaders.Add("Authorization", $"Bearer {groqKey}");
            });
            services.AddTransient<ILlmProvider>(sp => sp.GetRequiredService<GroqProvider>());
        }
        return services;
    }
}
