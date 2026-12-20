using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DevTree.Application;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Arena;

public record RunResult(string Status, int StatusId, string? Stdout, string? Stderr, string? CompileOutput, string? Message, double? Seconds, int? MemoryKb);

// Runs a program once on the input the user typed (the editor's "Run" button). Unlike a contest submission nothing is stored.
public interface ICodeRunner
{
    Task<RunResult> RunAsync(string language, string source, string stdin, CancellationToken ct);
}

public partial class CodeRunner(HttpClient http, Judge0Limits? limits = null, ILogger<CodeRunner>? logger = null) : ICodeRunner
{
    private readonly Judge0Limits _limits = limits ?? new Judge0Limits();
    private const int MaxOutputChars = 20_000;
    private const int MaxMessageChars = 300;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

    [GeneratedRegex("^[0-9a-fA-F-]{36}$")] private static partial Regex TokenPattern();
    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
    private static string? Unb64(string? s) => Judge0Sanitizer.DecodeBase64(s, MaxOutputChars);

    public async Task<RunResult> RunAsync(string language, string source, string stdin, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["source_code"] = B64(source),
            ["language_id"] = ArenaLanguages.Ids[language],
            ["stdin"] = B64(stdin),
            ["cpu_time_limit"] = _limits.Cpu(5),
            ["wall_time_limit"] = _limits.Wall(_limits.Cpu(5)),
            ["memory_limit"] = _limits.Memory(256 * 1024),
            ["number_of_runs"] = 1,
        };
        var token = await CreateAsync(body, ct);
        var deadline = DateTime.UtcNow + MaxWait;
        while (true)
        {
            var r = await GetAsync(token, ct);
            var statusId = Judge0Sanitizer.SafeStatusId(r.Status?.Id);
            if (statusId >= 3)
            {
                var message = Judge0Sanitizer.Clean(Unb64(r.Message), MaxMessageChars);
                if (statusId == 13)
                {
                    // Internal errors can carry host paths and stack frames: keep them in the server log, tell the user only the gist.
                    LogInternal(message);
                    message = "The code runner had an internal problem. Try again in a moment; if it keeps happening tell a coach.";
                }
                return new RunResult(Describe(statusId, r.Status?.Description), statusId, Unb64(r.Stdout), Unb64(r.Stderr), Unb64(r.CompileOutput), message,
                    Judge0Sanitizer.ParseSeconds(r.Time), Judge0Sanitizer.SafeMemoryKb(r.Memory));
            }
            if (DateTime.UtcNow > deadline) throw new Judge0Exception("Judge0 did not finish in time.", transient: true);
            await Task.Delay(PollInterval, ct);
        }
    }

    // Status 13 with a "/box/..." file error means Judge0's isolate sandbox could not be created for this run.
    // The local image builds a cgroup-v2-compatible isolate; stock Judge0 1.13.1 does not. That hint is for the operator's log only.
    private void LogInternal(string? message) =>
        logger?.LogWarning("Judge0 reported an internal error for a code run: {Message}{Hint}", message ?? "(no message)",
            message is not null && (message.Contains("/box/") || message.Contains("rb_sysopen") || message.Contains("isolate"))
                ? " - the sandbox could not start: verify docker-compose.judge0.yml builds devtree/judge0-cgv2 and that judge0-workers uses cgroup: host."
                : "");

    private static string Describe(int id, string? description) => id switch
    {
        3 => "Finished",
        5 => "Time limit exceeded",
        6 => "Compilation error",
        >= 7 and <= 12 => "Runtime error",
        13 => "Judge internal error",
        14 => "Exec format error",
        _ => "Error",
    };

    private async Task<string> CreateAsync(Dictionary<string, object> body, CancellationToken ct)
    {
        try
        {
            var response = await http.PostAsync("submissions?base64_encoded=true&wait=false", Judge0Json.Body(body), ct);
            // 422 = Judge0 refused one of our fields (a limit above its maximum, an unknown language id ...).
            // Retry once with only the three required fields so Judge0 uses its own default limits.
            if ((int)response.StatusCode == 422)
            {
                var detail = await ReadDetailAsync(response, ct);
                response.Dispose();
                var minimal = new Dictionary<string, object>
                {
                    ["source_code"] = body["source_code"],
                    ["language_id"] = body["language_id"],
                };
                if (body["stdin"] is string si && si.Length > 0) minimal["stdin"] = si;
                response = await http.PostAsync("submissions?base64_encoded=true&wait=false", Judge0Json.Body(minimal), ct);
                if ((int)response.StatusCode == 422)
                {
                    var detail2 = await ReadDetailAsync(response, ct);
                    response.Dispose();
                    throw new Judge0Exception($"Judge0 answered 422: {detail2 ?? detail ?? "no details"}", transient: false); // operator log only
                }
            }
            using (response)
            {
                if (!response.IsSuccessStatusCode)
                    throw new Judge0Exception($"Judge0 answered {(int)response.StatusCode}: {await ReadDetailAsync(response, ct) ?? response.ReasonPhrase}", transient: (int)response.StatusCode >= 500);
                var token = (await ReadJsonAsync<TokenResponse>(response, ct))?.Token;
                if (token is null || !TokenPattern().IsMatch(token)) throw new Judge0Exception("Judge0 returned an unexpected token.", transient: true);
                return token;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new Judge0Exception($"Judge0 is not reachable ({e.GetType().Name}: {e.Message}).", transient: true);
        }
    }

    // Judge0's validation message (for example {"language_id":["doesn't exist"]}). It never contains our code.
    private static async Task<string?> ReadDetailAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            return string.IsNullOrWhiteSpace(text) ? null : (text.Length > 300 ? text[..300] : text);
        }
        catch { return null; }
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try { return await response.Content.ReadFromJsonAsync<T>(ct); }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        { throw new Judge0Exception("Judge0 returned an unreadable answer.", transient: true); }
    }

    private async Task<ResultResponse> GetAsync(string token, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"submissions/{token}?base64_encoded=true&fields=status,stdout,stderr,compile_output,message,time,memory", ct);
            if (!response.IsSuccessStatusCode) throw new Judge0Exception($"Judge0 answered {(int)response.StatusCode}.", transient: false);
            return await ReadJsonAsync<ResultResponse>(response, ct) ?? throw new Judge0Exception("Empty answer from Judge0.", transient: true);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            throw new Judge0Exception($"Judge0 is not reachable ({e.GetType().Name}).", transient: true);
        }
    }

    private record TokenResponse([property: JsonPropertyName("token")] string? Token);
    private record StatusResponse([property: JsonPropertyName("id")] int Id, [property: JsonPropertyName("description")] string? Description);
    private record ResultResponse(
        [property: JsonPropertyName("status")] StatusResponse? Status,
        [property: JsonPropertyName("stdout")] string? Stdout,
        [property: JsonPropertyName("stderr")] string? Stderr,
        [property: JsonPropertyName("compile_output")] string? CompileOutput,
        [property: JsonPropertyName("message")] string? Message,
        [property: JsonPropertyName("time")] string? Time,
        [property: JsonPropertyName("memory")] int? Memory);
}
