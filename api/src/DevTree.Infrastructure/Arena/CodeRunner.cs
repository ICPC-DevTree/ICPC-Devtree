using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using DevTree.Application;

namespace DevTree.Infrastructure.Arena;

public record RunResult(string Status, int StatusId, string? Stdout, string? Stderr, string? CompileOutput, string? Message, double? Seconds, int? MemoryKb);

// Runs a program once on the input the user typed (the editor's "Run" button). Unlike a contest submission nothing is stored.
public interface ICodeRunner
{
    Task<RunResult> RunAsync(string language, string source, string stdin, CancellationToken ct);
}

public partial class CodeRunner(HttpClient http) : ICodeRunner
{
    private const int MaxOutputChars = 20_000;
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

    [GeneratedRegex("^[0-9a-fA-F-]{36}$")] private static partial Regex TokenPattern();
    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
    private static string? Unb64(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        var text = Encoding.UTF8.GetString(Convert.FromBase64String(s.Replace("\n", "")));
        return text.Length > MaxOutputChars ? text[..MaxOutputChars] + "\n… (output cut)" : text;
    }

    public async Task<RunResult> RunAsync(string language, string source, string stdin, CancellationToken ct)
    {
        var body = new Dictionary<string, object>
        {
            ["source_code"] = B64(source),
            ["language_id"] = ArenaLanguages.Ids[language],
            ["stdin"] = B64(stdin),
            ["cpu_time_limit"] = 5,
            ["wall_time_limit"] = 10,
            ["memory_limit"] = 256 * 1024,
            ["number_of_runs"] = 1,
        };
        var token = await CreateAsync(body, ct);
        var deadline = DateTime.UtcNow + MaxWait;
        while (true)
        {
            var r = await GetAsync(token, ct);
            if (r.Status is { Id: >= 3 } status)
            {
                double? seconds = double.TryParse(r.Time, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : null;
                return new RunResult(Describe(status), status.Id, Unb64(r.Stdout), Unb64(r.Stderr), Unb64(r.CompileOutput), WithHint(status.Id, Unb64(r.Message)), seconds, r.Memory);
            }
            if (DateTime.UtcNow > deadline) throw new Judge0Exception("Judge0 did not finish in time.", transient: true);
            await Task.Delay(PollInterval, ct);
        }
    }

    // Status 13 with a "/box/..." file error means Judge0's isolate sandbox could not be created for this run.
    // The local image builds a cgroup-v2-compatible isolate; stock Judge0 1.13.1 does not.
    private static string? WithHint(int statusId, string? message) =>
        statusId == 13 && message is not null && (message.Contains("/box/") || message.Contains("rb_sysopen"))
            ? message + "\n\nThe sandbox could not start. Verify that docker-compose.judge0.yml builds devtree/judge0-cgv2 and that judge0-workers uses cgroup: host. The stock Judge0 1.13.1 image does not support Docker cgroup v2."
            : message;

    private static string Describe(StatusResponse s) => s.Id switch
    {
        3 => "Finished",
        5 => "Time limit exceeded",
        6 => "Compilation error",
        >= 7 and <= 12 => "Runtime error",
        13 => "Judge internal error",
        14 => "Exec format error",
        _ => s.Description ?? "Error",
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
                    throw new Judge0Exception($"Judge0 answered 422: {detail2 ?? detail ?? "no details"}", transient: false);
                }
            }
            using (response)
            {
                if (!response.IsSuccessStatusCode)
                    throw new Judge0Exception($"Judge0 answered {(int)response.StatusCode}: {await ReadDetailAsync(response, ct) ?? response.ReasonPhrase}", transient: (int)response.StatusCode >= 500);
                var token = (await response.Content.ReadFromJsonAsync<TokenResponse>(ct))?.Token;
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

    private async Task<ResultResponse> GetAsync(string token, CancellationToken ct)
    {
        try
        {
            using var response = await http.GetAsync($"submissions/{token}?base64_encoded=true&fields=status,stdout,stderr,compile_output,message,time,memory", ct);
            if (!response.IsSuccessStatusCode) throw new Judge0Exception($"Judge0 answered {(int)response.StatusCode}.", transient: false);
            return await response.Content.ReadFromJsonAsync<ResultResponse>(ct) ?? throw new Judge0Exception("Empty answer from Judge0.", transient: true);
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
