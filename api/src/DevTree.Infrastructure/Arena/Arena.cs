using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using DevTree.Application;
using DevTree.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Arena;

// Talks to a self-hosted Judge0 CE that is reachable only on the internal judge network.
public partial class Judge0Client(HttpClient http, Judge0Limits? limits = null) : IJudge0Client
{
    private readonly Judge0Limits _limits = limits ?? new Judge0Limits();
    private const int MaxCompileOutputChars = 4000;
    [GeneratedRegex("^[0-9a-fA-F-]{36}$")] private static partial Regex TokenPattern();
    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    public async Task<string> CreateAsync(JudgeRequest r, CancellationToken ct)
    {
        // Judge0's own limits are the real enforcement: they are applied inside its sandbox, not by this app.
        // We only clamp them to the server maximums so a long problem limit cannot trigger the "no limits" 422 retry below.
        var cpu = _limits.Cpu(r.CpuSeconds);
        var body = new Dictionary<string, object>
        {
            ["source_code"] = B64(r.Source),
            ["language_id"] = r.LanguageId,
            ["stdin"] = B64(r.Stdin),
            ["expected_output"] = B64(r.ExpectedOutput),
            ["cpu_time_limit"] = cpu,
            ["wall_time_limit"] = _limits.Wall(cpu),
            ["memory_limit"] = _limits.Memory(r.MemoryKb),
            ["number_of_runs"] = 1,
        };
        var response = await SendAsync(() => http.PostAsync("submissions?base64_encoded=true&wait=false", Judge0Json.Body(body), ct), allow422: true);
        if ((int)response.StatusCode == 422)
        {
            // Judge0 refused a field (a limit above its maximum ...): retry with only the required ones.
            var detail = await response.Content.ReadAsStringAsync(ct);
            response.Dispose();
            body.Remove("wall_time_limit"); body.Remove("memory_limit"); body.Remove("number_of_runs"); body.Remove("cpu_time_limit");
            if (r.ExpectedOutput.Length == 0) body.Remove("expected_output");
            if (r.Stdin.Length == 0) body.Remove("stdin");
            response = await SendAsync(() => http.PostAsync("submissions?base64_encoded=true&wait=false", Judge0Json.Body(body), ct), allow422: true);
            if ((int)response.StatusCode == 422)
            {
                var detail2 = await response.Content.ReadAsStringAsync(ct);
                response.Dispose();
                var d = string.IsNullOrWhiteSpace(detail2) ? detail : detail2;
                throw new Judge0Exception($"Judge0 answered 422: {(d.Length > 300 ? d[..300] : d)}", transient: false);
            }
        }
        using var _ = response;
        var token = (await ReadJsonAsync<TokenResponse>(response, ct))?.Token;
        if (token is null || !TokenPattern().IsMatch(token)) throw new Judge0Exception("Judge0 returned an unexpected token.", transient: true);
        return token;
    }

    // A malformed answer is a judge-side problem, never a contestant's: report it as transient so it is retried.
    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try { return await response.Content.ReadFromJsonAsync<T>(ct); }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException)
        { throw new Judge0Exception("Judge0 returned an unreadable answer.", transient: true); }
    }

    public async Task<JudgeResult> GetAsync(string token, CancellationToken ct)
    {
        if (!TokenPattern().IsMatch(token)) throw new Judge0Exception("Bad token.", transient: false);
        using var response = await SendAsync(() => http.GetAsync($"submissions/{token}?base64_encoded=true&fields=status,compile_output,time,memory", ct));
        var r = await ReadJsonAsync<ResultResponse>(response, ct) ?? throw new Judge0Exception("Empty answer from Judge0.", transient: true);
        // Judge0's answer is untrusted input: bound and clean every field before the rest of the app sees it.
        return new JudgeResult(Judge0Sanitizer.SafeStatusId(r.Status?.Id), Judge0Sanitizer.DecodeBase64(r.CompileOutput, MaxCompileOutputChars),
            Judge0Sanitizer.ParseSeconds(r.Time), Judge0Sanitizer.SafeMemoryKb(r.Memory));
    }

    private static async Task<HttpResponseMessage> SendAsync(Func<Task<HttpResponseMessage>> send, bool allow422 = false)
    {
        HttpResponseMessage response;
        try { response = await send(); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            throw new Judge0Exception($"Judge0 is not reachable ({e.GetType().Name}).", transient: true);
        }
        if (response.IsSuccessStatusCode || (allow422 && (int)response.StatusCode == 422)) return response;
        var code = (int)response.StatusCode;
        response.Dispose();
        // 5xx, a full queue (503), rate limits and timeouts may pass; other 4xx mean the request itself is wrong.
        throw new Judge0Exception($"Judge0 answered {code}.", transient: code >= 500 || code is 408 or 429);
    }

    private record TokenResponse([property: JsonPropertyName("token")] string? Token);
    private record StatusResponse([property: JsonPropertyName("id")] int Id);
    private record ResultResponse(
        [property: JsonPropertyName("status")] StatusResponse? Status,
        [property: JsonPropertyName("compile_output")] string? CompileOutput,
        [property: JsonPropertyName("time")] string? Time,
        [property: JsonPropertyName("memory")] int? Memory);
}

public class JudgeQueue
{
    private readonly Channel<(long Id, int Attempt)> _channel = Channel.CreateUnbounded<(long, int)>();
    public void Enqueue(long id, int attempt = 0) => _channel.Writer.TryWrite((id, attempt));
    public ChannelReader<(long Id, int Attempt)> Reader => _channel.Reader;
}

public class JudgeWorker(JudgeQueue queue, IServiceScopeFactory scopes, ArenaOptions options, IConfiguration config, ILogger<JudgeWorker> logger) : BackgroundService
{
    private const int MaxAttempts = 5;

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        if (!options.Enabled) return;
        if (string.IsNullOrEmpty(config["Judge0:AuthToken"]) && !config.GetSection("Judge0:Headers").GetChildren().Any(h => !string.IsNullOrEmpty(h.Value)))
            logger.LogWarning("Judge0 is configured without an auth token (Judge0:AuthToken). Anyone who can reach it can run code and read stored tests.");

        // Anything still pending after a restart is judged again; the queue itself lives in memory only.
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            foreach (var id in await scope.ServiceProvider.GetRequiredService<IArenaStore>().GetPendingIdsAsync(stopping)) queue.Enqueue(id);
        }
        catch (Exception e) when (!stopping.IsCancellationRequested) { logger.LogWarning(e, "Could not re-queue pending submissions"); }

        await Task.WhenAll(Enumerable.Range(0, options.Workers).Select(_ => Loop(stopping)));
    }

    private async Task Loop(CancellationToken stopping)
    {
        try
        {
            await foreach (var (id, attempt) in queue.Reader.ReadAllAsync(stopping)) await ProcessAsync(id, attempt, stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
    }

    private async Task ProcessAsync(long id, int attempt, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var sp = scope.ServiceProvider;
        try
        {
            if (await sp.GetRequiredService<SubmissionJudge>().JudgeAsync(id, ct) is { } contestId)
                await sp.GetRequiredService<IScoreboardNotifier>().ChangedAsync(contestId, ct);
        }
        catch (Judge0Exception e) when (e.Transient && attempt + 1 < MaxAttempts)
        {
            var wait = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Arena:RetryBaseSeconds", 2.0), 0.01, 60) * (1 << attempt));
            logger.LogWarning("Judge0 problem for submission {Id} (attempt {Attempt}): {Message}. Retrying in {Wait}s.", id, attempt + 1, e.Message, wait.TotalSeconds);
            _ = Task.Delay(wait, ct).ContinueWith(t => { if (!t.IsCanceled) queue.Enqueue(id, attempt + 1); }, TaskScheduler.Default);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Out of retries, or a request Judge0 refuses: record a judge error (never a penalty) and move on.
            logger.LogError("Giving up on submission {Id}: {Message}", id, e is Judge0Exception ? e.Message : e.GetType().Name);
            var store = sp.GetRequiredService<IArenaStore>();
            // The contestant only sees a generic text: exception messages can name internal hosts, ports or Judge0 validation output.
            if (await store.SetResultAsync(id, Verdict.Other, null, null, "The judge was unavailable. A coach can rejudge.", ct) is { } contestId)
                await sp.GetRequiredService<IScoreboardNotifier>().ChangedAsync(contestId, ct);
        }
    }
}

public static class ArenaRegistration
{
    public static IServiceCollection AddDevTreeArena(this IServiceCollection services, IConfiguration config)
    {
        var enabled = config.GetValue<bool>("Arena:Enabled");
        var options = new ArenaOptions(
            enabled,
            Math.Clamp(config.GetValue("Arena:Workers", 2), 1, 8),
            Math.Clamp(config.GetValue("Arena:MaxSourceBytes", 65536), 1024, 262144),
            TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Arena:CooldownSeconds", 10), 0, 300)),
            Math.Clamp(config.GetValue("Arena:MaxPendingPerUser", 5), 1, 50),
            Math.Clamp(config.GetValue("Arena:MaxConcurrentRuns", 4), 1, 32),
            Math.Clamp(config.GetValue("Arena:RunBacklogLimit", 20), 1, 1000),
            Math.Clamp(config.GetValue("Arena:MaxStdinBytes", 100_000), 0, 1_000_000));
        services.AddSingleton(options);
        services.AddSingleton<JudgeQueue>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<RunGate>();
        services.AddScoped<RunAdmission>();
        if (!enabled) return services;

        var baseUrl = config["Judge0:BaseUrl"] is { Length: > 0 } u ? u.TrimEnd('/') + "/" : throw new InvalidOperationException("Missing setting 'Judge0:BaseUrl' (Arena is enabled).");
        Judge0Endpoint.Validate(baseUrl, config.GetValue<bool>("Judge0:AllowInsecureHttp"));
        var authToken = config["Judge0:AuthToken"];
        var authHeader = config["Judge0:AuthHeader"] ?? "X-Auth-Token";
        // Keep these equal to MAX_CPU_TIME_LIMIT / MAX_WALL_TIME_LIMIT / MAX_MEMORY_LIMIT in docker-compose.judge0.yml.
        var limits = new Judge0Limits(
            Math.Clamp(config.GetValue("Judge0:MaxCpuSeconds", 10.0), 1, 60),
            Math.Clamp(config.GetValue("Judge0:MaxWallSeconds", 20.0), 1, 120),
            Math.Clamp(config.GetValue("Judge0:MaxMemoryKb", 524_288), 16 * 1024, 2 * 1024 * 1024));
        services.AddSingleton(limits);
        // Never follow a redirect: the auth header would be replayed to whatever host answers. The code runner may
        // receive up to MAX_FILE_SIZE of output, so it gets a larger response buffer than the judge client.
        services.AddHttpClient<IJudge0Client, Judge0Client>(http => ConfigureJudgeClient(http, config, baseUrl, authHeader, authToken, 1024 * 1024))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        services.AddHttpClient<ICodeRunner, CodeRunner>(http => ConfigureJudgeClient(http, config, baseUrl, authHeader, authToken, 4 * 1024 * 1024))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        var poll = TimeSpan.FromMilliseconds(Math.Clamp(config.GetValue("Judge0:PollMs", 400), 50, 5000));
        var maxWait = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Judge0:MaxWaitSeconds", 60), 5, 300));
        services.AddScoped(sp => new SubmissionJudge(sp.GetRequiredService<IArenaStore>(), sp.GetRequiredService<IJudge0Client>(), poll, maxWait));
        services.AddHostedService<JudgeWorker>();
        return services;
    }

    private static void ConfigureJudgeClient(HttpClient http, IConfiguration config, string baseUrl, string authHeader, string? authToken, int maxResponseBytes)
    {
        http.BaseAddress = new Uri(baseUrl);
        http.Timeout = TimeSpan.FromSeconds(15);
        http.MaxResponseContentBufferSize = maxResponseBytes;
        if (!string.IsNullOrEmpty(authToken)) http.DefaultRequestHeaders.TryAddWithoutValidation(authHeader, authToken);
        foreach (var header in config.GetSection("Judge0:Headers").GetChildren())
            if (!string.IsNullOrEmpty(header.Value)) http.DefaultRequestHeaders.TryAddWithoutValidation(header.Key, header.Value);
    }
}
