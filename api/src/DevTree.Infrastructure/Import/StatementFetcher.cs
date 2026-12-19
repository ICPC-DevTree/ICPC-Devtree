using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Import;

public record StatementResult(string Html, string Url);

// Fetches the statement block of a problem page so the site can show it inline. Only two known hosts are ever contacted,
// redirects are not followed to other hosts, and the browser cleans the HTML again before showing it.
public partial class StatementFetcher(IHttpClientFactory factory, IMemoryCache cache, ILogger<StatementFetcher> logger)
{
    public const string ClientName = "statements";
    private const int MaxHtmlChars = 200_000;
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(12);
    private static readonly TimeSpan MissTtl = TimeSpan.FromMinutes(5);

    private record Site(string Host, string PathPrefix, string Marker);
    private static readonly Site[] Sites =
    [
        new("codeforces.com", "/problemset/problem/", "<div class=\"problem-statement\">"),
        new("open.kattis.com", "/problems/", "<div class=\"problembody\">"),
    ];

    [GeneratedRegex("<script\\b[^>]*>.*?</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex Scripts();
    [GeneratedRegex("(src|href)=\"/(?!/)", RegexOptions.IgnoreCase)] private static partial Regex RelativeUrls();

    public async Task<StatementResult?> GetAsync(string statementUrl, CancellationToken ct)
    {
        if (!Uri.TryCreate(statementUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        var site = Sites.FirstOrDefault(s => s.Host == uri.Host && uri.AbsolutePath.StartsWith(s.PathPrefix, StringComparison.Ordinal));
        if (site is null) return null;

        var key = $"statement:{uri}";
        if (cache.TryGetValue(key, out StatementResult? hit) && hit is not null) return hit;
        var missKey = $"statement-miss:{uri}";
        if (cache.TryGetValue(missKey, out _)) return null;

        var html = await DownloadAsync(uri, site, ct);
        var block = html is null ? null : ExtractBlock(html, site.Marker);
        if (block is null)
        {
            cache.Set(missKey, true, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = MissTtl, Size = 1 });
            return null;
        }

        block = Scripts().Replace(block, "");
        block = RelativeUrls().Replace(block, m => $"{m.Groups[1].Value}=\"https://{site.Host}/");
        if (block.Length > MaxHtmlChars) block = block[..MaxHtmlChars];
        var result = new StatementResult(block, uri.ToString());
        cache.Set(key, result, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl, Size = 1 });
        return result;
    }

    private async Task<string?> DownloadAsync(Uri uri, Site site, CancellationToken ct)
    {
        var http = factory.CreateClient(ClientName);
        try
        {
            // Follow at most two redirects, and only inside the same host.
            for (var hop = 0; hop < 3; hop++)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                request.Headers.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36");
                request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
                request.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
                using var response = await http.SendAsync(request, ct);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    var next = response.Headers.Location is { } l ? (l.IsAbsoluteUri ? l : new Uri(uri, l)) : null;
                    if (next is null || next.Scheme != Uri.UriSchemeHttps || next.Host != site.Host) return null;
                    uri = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning("Statement page {Url} answered {Status}", uri, (int)response.StatusCode);
                    return null;
                }
                return await response.Content.ReadAsStringAsync(ct);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Statement page {Url} could not be fetched: {Error}", uri, e.GetType().Name);
        }
        return null;
    }

    // Returns the <div> that starts at the marker, up to its matching closing tag.
    public static string? ExtractBlock(string html, string marker)
    {
        var start = html.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0) return null;
        var depth = 0;
        var i = start;
        while (i < html.Length)
        {
            var open = html.IndexOf("<div", i, StringComparison.OrdinalIgnoreCase);
            var close = html.IndexOf("</div>", i, StringComparison.OrdinalIgnoreCase);
            if (close < 0) return null;
            if (open >= 0 && open < close) { depth++; i = open + 4; }
            else
            {
                depth--;
                i = close + 6;
                if (depth == 0) return html[start..i];
            }
        }
        return null;
    }
}
