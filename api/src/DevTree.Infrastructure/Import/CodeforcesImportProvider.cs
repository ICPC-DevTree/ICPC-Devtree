using System.Net;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using DevTree.Application;
using Microsoft.Extensions.Caching.Memory;

namespace DevTree.Infrastructure.Import;

// Uses only the official Codeforces API (https://codeforces.com/apiHelp). The API gives the title, tags, rating and year;
// it does not publish statements, samples or limits, and we do not scrape the website, so those are reported as missing.
public partial class CodeforcesImportProvider(HttpClient http, IMemoryCache cache) : IProblemImportProvider
{
    private static readonly TimeSpan Ttl = TimeSpan.FromHours(1);

    public string Platform => "Codeforces";

    public bool OwnsHost(Uri url) => url.Host is "codeforces.com" or "www.codeforces.com";

    [GeneratedRegex(@"^/(?:problemset/problem|contest|gym)/(\d{1,7})/(?:problem/)?([A-Za-z]\d?)/?$")]
    private static partial Regex UrlPath();
    [GeneratedRegex(@"^(?:cf[:\s-]?)?(\d{1,7})\s?/?\s?([A-Za-z]\d?)$", RegexOptions.IgnoreCase)]
    private static partial Regex PlainId();

    public ProblemRef? Parse(string input)
    {
        string? contest, index;
        if (input.Contains("://", StringComparison.Ordinal))
        {
            if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || !OwnsHost(uri)) return null;
            var m = UrlPath().Match(uri.AbsolutePath);
            if (!m.Success) return null;
            (contest, index) = (m.Groups[1].Value, m.Groups[2].Value);
        }
        else
        {
            var m = PlainId().Match(input.Trim());
            if (!m.Success) return null;
            (contest, index) = (m.Groups[1].Value, m.Groups[2].Value);
        }
        if (!int.TryParse(contest, out var id) || id <= 0) return null;
        index = index.ToUpperInvariant();
        var url = id >= 100_000
            ? $"https://codeforces.com/gym/{id}/problem/{index}"
            : $"https://codeforces.com/problemset/problem/{id}/{index}";
        return new ProblemRef(Platform, $"{id}{index}", url);
    }

    private sealed record Envelope(string Status, string? Comment, StandingsResult? Result);
    private sealed record StandingsResult(CfContest Contest, List<CfProblem> Problems);
    private sealed record CfContest(int Id, long? StartTimeSeconds);
    private sealed record CfProblem(int? ContestId, string Index, string Name, int? Rating, string[]? Tags);

    public async Task<ProblemDraft> FetchAsync(ProblemRef problem, CancellationToken ct)
    {
        var key = $"import:cf:{problem.ExternalId}";
        if (cache.TryGetValue(key, out ProblemDraft? hit) && hit is not null) return hit;

        var split = problem.ExternalId.Length - (char.IsDigit(problem.ExternalId[^1]) ? 2 : 1);
        var contestId = int.Parse(problem.ExternalId[..split]);
        var index = problem.ExternalId[split..];

        using var response = await http.GetAsync($"contest.standings?contestId={contestId}&from=1&count=1", ct);
        var body = response.StatusCode is HttpStatusCode.OK or HttpStatusCode.BadRequest
            ? await response.Content.ReadFromJsonAsync<Envelope>(ct) : null;
        if (body is { Status: "FAILED" }) throw new ProblemImportException("Codeforces does not have this contest (or it is private).", 404);
        if (body is not { Status: "OK", Result: not null }) throw new HttpRequestException("Codeforces answered with an error.");

        var found = body.Result.Problems.FirstOrDefault(p => p.Index.Equals(index, StringComparison.OrdinalIgnoreCase))
            ?? throw new ProblemImportException($"Contest {contestId} has no problem {index}.", 404);

        var missing = new List<string> { "statement", "input and output description", "constraints", "sample tests", "time limit", "memory limit" };
        if (found.Rating is null) missing.Add("difficulty");
        var draft = new ProblemDraft(
            Platform, problem.ExternalId, problem.Url, found.Name,
            Statement: "", InputDescription: "", OutputDescription: "", Constraints: "",
            Samples: [], TimeLimitMs: null, MemoryLimitMb: null,
            Rating: found.Rating, Tags: found.Tags ?? [],
            Missing: missing);
        cache.Set(key, draft, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = Ttl, Size = 1 });
        return draft;
    }
}
