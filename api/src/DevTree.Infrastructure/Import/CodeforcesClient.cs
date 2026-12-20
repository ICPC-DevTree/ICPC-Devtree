using System.Net;
using System.Net.Http.Json;
using DevTree.Application;
using DevTree.Domain;

namespace DevTree.Infrastructure.Import;

// The host is fixed by server configuration; no URL ever comes from a request.
public class CodeforcesClient(HttpClient http) : ICodeforcesClient
{
    private sealed record Envelope<T>(string Status, T? Result);
    private sealed record ProblemSet(List<CfProblem> Problems);
    private sealed record CfProblem(int? ContestId, string Index, string Name, int? Rating, string[]? Tags);
    private sealed record CfContest(int Id, long? StartTimeSeconds);

    public async Task<IReadOnlyList<ImportedProblem>> GetProblemsAsync(CancellationToken ct)
    {
        var set = await GetAsync<ProblemSet>("problemset.problems", ct);

        var contests = await GetAsync<List<CfContest>>("contest.list?gym=false", ct);
        var years = contests
            .Where(c => c.StartTimeSeconds is not null)
            .ToDictionary(c => c.Id, c => DateTimeOffset.FromUnixTimeSeconds(c.StartTimeSeconds!.Value).Year);

        return set.Problems
            .Where(p => p.ContestId is not null && !string.IsNullOrWhiteSpace(p.Index) && !string.IsNullOrWhiteSpace(p.Name))
            .Select(p => ToProblem(p, years.TryGetValue(p.ContestId!.Value, out var year) ? year : null))
            .ToList();
    }

    private sealed record CfUser(string Handle, string? FirstName, string? LastName, string? Organization, string? City);

    public async Task<CodeforcesUser?> GetUserAsync(string handle, CancellationToken ct)
    {
        using var response = await http.GetAsync($"user.info?handles={Uri.EscapeDataString(handle)}", ct);
        if (response.StatusCode == HttpStatusCode.BadRequest) return null;
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<Envelope<List<CfUser>>>(ct);
        if (body is not { Status: "OK", Result: { Count: 1 } })
            return null;
        var u = body.Result[0];
        return new CodeforcesUser(u.Handle, u.FirstName, u.LastName, u.Organization, u.City);
    }

    private sealed record CfSubmission(
        long Id, long CreationTimeSeconds, CfProblem Problem, string? ProgrammingLanguage, string? Verdict, int? TimeConsumedMillis);

    public async Task<IReadOnlyList<ImportedSubmission>> GetSubmissionsAsync(string handle, CancellationToken ct)
    {
        // The newest 10,000 submissions are more than enough for the dashboard.
        using var response = await http.GetAsync($"user.status?handle={Uri.EscapeDataString(handle)}&from=1&count=10000", ct);
        if (response.StatusCode == HttpStatusCode.BadRequest) throw new HandleNotFoundException();
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<Envelope<List<CfSubmission>>>(ct);
        if (body is not { Status: "OK", Result: not null })
            throw new HttpRequestException("Codeforces 'user.status' did not return OK.");

        return body.Result
            // Unfinished judgements are picked up by a later sync.
            .Where(s => s.Verdict is not (null or "TESTING") && s.Problem is { ContestId: not null, Index: not null, Name: not null })
            .Select(s => new ImportedSubmission(
                s.Id.ToString(),
                ToProblem(s.Problem, null),
                Map(s.Verdict!),
                Truncate(s.ProgrammingLanguage ?? "", 60),
                s.TimeConsumedMillis / 1000m,
                DateTimeOffset.FromUnixTimeSeconds(s.CreationTimeSeconds).UtcDateTime))
            .ToList();
    }

    private static ImportedProblem ToProblem(CfProblem p, int? year)
    {
        var index = Uri.EscapeDataString(p.Index);
        var url = p.ContestId >= 100_000
            ? $"https://codeforces.com/gym/{p.ContestId}/problem/{index}"
            : $"https://codeforces.com/problemset/problem/{p.ContestId}/{index}";
        return new ImportedProblem("Codeforces", $"{p.ContestId}{p.Index}", p.Name, year, p.Rating, url, p.Tags);
    }

    private static Verdict Map(string verdict) => verdict switch
    {
        "OK" => Verdict.Accepted,
        "WRONG_ANSWER" => Verdict.WrongAnswer,
        "TIME_LIMIT_EXCEEDED" => Verdict.TimeLimit,
        "RUNTIME_ERROR" => Verdict.RuntimeError,
        "MEMORY_LIMIT_EXCEEDED" => Verdict.MemoryLimit,
        "COMPILATION_ERROR" => Verdict.CompileError,
        _ => Verdict.Other,
    };

    private static string Truncate(string value, int max) => value.Length > max ? value[..max] : value;

    private async Task<T> GetAsync<T>(string method, CancellationToken ct)
    {
        var body = await http.GetFromJsonAsync<Envelope<T>>(method, ct);
        return body is { Status: "OK", Result: not null }
            ? body.Result
            : throw new HttpRequestException($"Codeforces '{method}' did not return OK.");
    }
}
