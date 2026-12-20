using System.Text.Json;
using DevTree.Application;
using DevTree.Infrastructure.Limits;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DevTree.Infrastructure.Resources;

// "Learn this topic" links from Google, through SerpApi. The quota is small (2,000 searches), so:
// only the known topics can be searched, and every answer is kept for a week.
public class SerpApiResources(HttpClient http, IMemoryCache cache, IConfiguration config, IUsageLimiter limiter, UsageRules rules) : ILearningResources
{
    private static readonly TimeSpan Ttl = TimeSpan.FromDays(7);

    public async Task<IReadOnlyList<ResourceLink>> FindAsync(string topic, CancellationToken ct)
    {
        if (!TopicCatalog.Topics.Contains(topic)) throw new ArgumentException("Unknown topic.", nameof(topic));

        var key = $"resources:{topic}";
        if (cache.TryGetValue(key, out IReadOnlyList<ResourceLink>? hit) && hit is not null) return hit;

        // Even with the cache, a fixed daily ceiling (shared by all instances) keeps the paid quota safe.
        if (!(await limiter.ConsumeAsync(rules.Get(Rule.ResourcesGlobalDay), "all", ct)).Allowed)
            throw new ResourcesUnavailableException("The daily search budget is used up.");

        var query = Uri.EscapeDataString($"{topic} competitive programming tutorial");
        var apiKey = Uri.EscapeDataString(config["SerpApi:ApiKey"] ?? "");
        try
        {
            using var response = await http.GetAsync($"search.json?engine=google&num=8&q={query}&api_key={apiKey}", ct);
            if (!response.IsSuccessStatusCode)
                throw new ResourcesUnavailableException($"SerpApi returned {(int)response.StatusCode}.");

            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var links = new List<ResourceLink>();
            if (doc.RootElement.TryGetProperty("organic_results", out var results) && results.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in results.EnumerateArray())
                {
                    var title = item.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                    var link = item.TryGetProperty("link", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString() : null;
                    if (title is null || link is null) continue;
                    // Only plain web links; the title is cleaned like every other piece of third-party text.
                    if (!Uri.TryCreate(link, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) continue;
                    var clean = UnderstandingParser.Clean(title, 150);
                    if (clean.Length == 0) continue;
                    links.Add(new ResourceLink(clean, uri.AbsoluteUri, uri.Host));
                    if (links.Count == 6) break;
                }
            }

            cache.Set<IReadOnlyList<ResourceLink>>(key, links, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl, Size = 1 });
            return links;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new ResourcesUnavailableException("The search request failed.", e);
        }
    }
}

public static class ResourcesRegistration
{
    public static IServiceCollection AddDevTreeResources(this IServiceCollection services, IConfiguration config)
    {
        if (config["SerpApi:ApiKey"] is { Length: > 0 })
        {
            services.AddHttpClient<ILearningResources, SerpApiResources>(http =>
            {
                http.BaseAddress = new Uri("https://serpapi.com/");
                http.Timeout = TimeSpan.FromSeconds(10);
                http.MaxResponseContentBufferSize = 2 * 1024 * 1024;
            })
            // The api key travels in the query string, so the request URL must never reach the logs.
            .RemoveAllLoggers();
        }
        return services;
    }
}
