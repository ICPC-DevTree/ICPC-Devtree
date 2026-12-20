using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using DevTree.Application;
using DevTree.Infrastructure.Limits;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Import;

public record StatementResult(string Html, string Url);

// The statement could not be fetched right now because we are protecting the source site (and our own address
// from being banned by it). The API answers 429 and the page offers the original link instead.
public sealed class StatementThrottledException(TimeSpan retryAfter) : Exception("Statement requests are limited right now.")
{
    public TimeSpan RetryAfter { get; } = retryAfter;
}

// Fetches the statement block of a problem page so the site can show it inline. Only two known hosts are ever contacted,
// redirects are not followed to other hosts, and the browser cleans the HTML again before showing it.
//
// Anyone can open a problem page, so this class is what stops visitors from turning our server into a crawler of
// codeforces.com (which would get our address banned) or from filling memory:
//  - answers (and "not available" answers) come from a cache of fixed size, measured in characters;
//  - visitors asking for the same page at the same moment share one download;
//  - every download is counted per visitor and for the whole site (all instances), and only a few run at once;
//  - requests to codeforces.com also go through the shared 1-request-per-2-seconds throttle (see DependencyInjection);
//  - when the site refuses us (403/429/5xx, timeouts) we stop calling it for a while instead of retrying.
public partial class StatementFetcher(IHttpClientFactory factory, IUsageLimiter limiter, UsageRules rules, TimeProvider clock, ILogger<StatementFetcher> logger)
{
    public const string ClientName = "statements";
    private const int MaxHtmlChars = 200_000;
    private const int MaxDownloadBytes = 3 * 1024 * 1024;
    private const int MaxCacheChars = 24_000_000;
    private const int MaxParallelDownloads = 2;
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(12);
    private static readonly TimeSpan MissTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RefusedPause = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan FailedPause = TimeSpan.FromMinutes(1);

    private record Site(string Host, string PathPrefix, string Marker);
    private static readonly Site[] Sites =
    [
        new("codeforces.com", "/problemset/problem/", "<div class=\"problem-statement\">"),
        new("open.kattis.com", "/problems/", "<div class=\"problembody\">"),
    ];

    private enum Outcome { Found, NotFound, SiteRefused, SiteFailed }

    // Kept apart from the shared IMemoryCache: statements are big, and nothing else may be pushed out by them.
    private readonly MemoryCache _cache = new(new MemoryCacheOptions { SizeLimit = MaxCacheChars });
    private readonly ConcurrentDictionary<string, Lazy<Task<StatementResult?>>> _flights = new();
    private readonly ConcurrentDictionary<string, DateTime> _pausedUntil = new();
    private readonly SemaphoreSlim _downloads = new(MaxParallelDownloads, MaxParallelDownloads);

    [GeneratedRegex("<script\\b[^>]*>.*?</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex Scripts();
    [GeneratedRegex("(src|href)=\"/(?!/)", RegexOptions.IgnoreCase)] private static partial Regex RelativeUrls();

    // requester: who is asking (a user id, or the client address for a visitor who is not signed in).
    // Returns null when the site has no statement for this problem; throws StatementThrottledException when limited.
    public async Task<StatementResult?> GetAsync(string statementUrl, string requester, CancellationToken ct)
    {
        if (!Uri.TryCreate(statementUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return null;
        var site = Sites.FirstOrDefault(s => s.Host == uri.Host && uri.AbsolutePath.StartsWith(s.PathPrefix, StringComparison.Ordinal));
        if (site is null) return null;

        var key = uri.AbsoluteUri;
        if (_cache.TryGetValue("s:" + key, out StatementResult? hit) && hit is not null) return hit;
        if (_cache.TryGetValue("m:" + key, out _)) return null;

        // The download itself is not tied to this caller's token: other visitors may be waiting for the same page.
        var flight = _flights.GetOrAdd(key, k => new Lazy<Task<StatementResult?>>(() => LoadAsync(k, uri, site, requester)));
        return await flight.Value.WaitAsync(ct);
    }

    private async Task<StatementResult?> LoadAsync(string key, Uri uri, Site site, string requester)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
            var ct = timeout.Token;

            if (_pausedUntil.TryGetValue(site.Host, out var until) && until > clock.GetUtcNow().UtcDateTime)
                throw new StatementThrottledException(until - clock.GetUtcNow().UtcDateTime);

            var perVisitor = rules.Get(Rule.StatementFetchClient);
            var siteWide = rules.Get(Rule.StatementFetchGlobal);
            var own = await limiter.ConsumeAsync(perVisitor, requester, ct);
            if (!own.Allowed) throw new StatementThrottledException(own.RetryAfter);
            var all = await limiter.ConsumeAsync(siteWide, site.Host, ct);
            if (!all.Allowed)
            {
                await limiter.RefundAsync(perVisitor, requester, ct);
                throw new StatementThrottledException(all.RetryAfter);
            }

            // Never queue behind other downloads: a full house means "try again shortly".
            if (!await _downloads.WaitAsync(0, ct))
            {
                await limiter.RefundAsync(perVisitor, requester, ct);
                await limiter.RefundAsync(siteWide, site.Host, ct);
                throw new StatementThrottledException(TimeSpan.FromSeconds(5));
            }
            string? html;
            Outcome outcome;
            try { (outcome, html) = await DownloadAsync(uri, site, ct); }
            finally { _downloads.Release(); }

            switch (outcome)
            {
                case Outcome.SiteRefused:
                    _pausedUntil[site.Host] = clock.GetUtcNow().UtcDateTime + RefusedPause;
                    throw new StatementThrottledException(RefusedPause);
                case Outcome.SiteFailed:
                    _pausedUntil[site.Host] = clock.GetUtcNow().UtcDateTime + FailedPause;
                    throw new StatementThrottledException(FailedPause);
            }

            var block = html is null ? null : ExtractBlock(html, site.Marker);
            if (block is null)
            {
                _cache.Set("m:" + key, true, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = MissTtl, Size = 400 });
                return null;
            }

            block = Scripts().Replace(block, "");
            block = RelativeUrls().Replace(block, m => $"{m.Groups[1].Value}=\"https://{site.Host}/");
            if (block.Length > MaxHtmlChars) block = block[..MaxHtmlChars];
            var result = new StatementResult(block, uri.ToString());
            _cache.Set("s:" + key, result, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl, Size = block.Length + 200 });
            return result;
        }
        catch (OperationCanceledException)
        {
            throw new StatementThrottledException(FailedPause);
        }
        finally
        {
            _flights.TryRemove(key, out _);
        }
    }

    private async Task<(Outcome, string?)> DownloadAsync(Uri uri, Site site, CancellationToken ct)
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
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
                {
                    var next = response.Headers.Location is { } l ? (l.IsAbsoluteUri ? l : new Uri(uri, l)) : null;
                    if (next is null || next.Scheme != Uri.UriSchemeHttps || next.Host != site.Host) return (Outcome.NotFound, null);
                    uri = next;
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    logger.LogWarning("Statement page {Url} answered {Status}", uri, (int)response.StatusCode);
                    var code = (int)response.StatusCode;
                    // 403/429 mean the site is turning us away; 5xx means it is struggling. Either way: stop calling for a while.
                    return code is 403 or 429 ? (Outcome.SiteRefused, null) : code >= 500 ? (Outcome.SiteFailed, null) : (Outcome.NotFound, null);
                }
                if (response.Content.Headers.ContentType?.MediaType is not ("text/html" or "application/xhtml+xml")) return (Outcome.NotFound, null);
                if (response.Content.Headers.ContentLength > MaxDownloadBytes) return (Outcome.NotFound, null);
                return await ReadLimitedAsync(response.Content, ct);
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning("Statement page {Url} could not be fetched: {Error}", uri, e.GetType().Name);
            return (Outcome.SiteFailed, null);
        }
        return (Outcome.NotFound, null);
    }

    // Reads at most MaxDownloadBytes, whatever the Content-Length header claims (or leaves out).
    private static async Task<(Outcome, string?)> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxDownloadBytes) return (Outcome.NotFound, null);
            buffer.Write(chunk, 0, read);
        }
        return (Outcome.Found, Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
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
