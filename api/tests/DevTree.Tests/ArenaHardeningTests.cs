using System.Net;
using System.Text;
using System.Text.Json;
using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Arena;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DevTree.Tests;

public class ArenaHardeningTests
{
    private static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    // ---- sanitiser -------------------------------------------------------------------------------------------

    [Fact]
    public void Decode_cuts_huge_output_without_decoding_all_of_it()
    {
        var huge = B64(new string('a', 500_000));
        var text = Judge0Sanitizer.DecodeBase64(huge, 1000)!;
        Assert.True(text.Length <= 1000 + Judge0Sanitizer.CutMarker.Length);
        Assert.EndsWith(Judge0Sanitizer.CutMarker, text);
    }

    [Fact]
    public void Decode_ignores_invalid_base64_and_keeps_judge0_line_wrapping()
    {
        Assert.Null(Judge0Sanitizer.DecodeBase64("%%% not base64 %%%", 100));
        var wrapped = string.Join("\n", Enumerable.Range(0, 3).Select(_ => B64("hello world, hello world!")));
        // three separately padded blobs are not one valid stream: must not throw
        Judge0Sanitizer.DecodeBase64(wrapped, 100);
        var one = B64(new string('x', 200)); var lined = string.Join("\n", Enumerable.Range(0, one.Length / 60 + 1).Select(i => one.Substring(i * 60, Math.Min(60, one.Length - i * 60))));
        Assert.Equal(new string('x', 200), Judge0Sanitizer.DecodeBase64(lined, 1000));
    }

    [Fact]
    public void Clean_removes_terminal_and_bidi_control_characters_and_sandbox_paths()
    {
        var dirty = "err\u001b[31m red\u001b[0m\u0007 \u202Eevil\u202C /box/main.cpp:3:1: error\r\nat /var/local/lib/isolate/12/box/Main.java:5 and /api/app/jobs/isolate_job.rb:70";
        var clean = Judge0Sanitizer.Clean(dirty, 1000)!;
        var codePoints = clean.Select(c => (int)c).ToArray();
        Assert.DoesNotContain(27, codePoints);
        Assert.DoesNotContain(7, codePoints);
        Assert.DoesNotContain(0x202E, codePoints);
        Assert.DoesNotContain("/box/", clean);
        Assert.DoesNotContain("isolate", clean);
        Assert.DoesNotContain("/api/", clean);
        Assert.DoesNotContain("\r", clean);
        Assert.Contains("main.cpp:3:1: error", clean);
        Assert.Contains("Main.java:5", clean);
    }

    [Fact]
    public void Clean_never_splits_a_surrogate_pair_when_cutting()
    {
        var s = new string('a', 9) + "😀😀";
        var cut = Judge0Sanitizer.Clean(s, 10)!;
        Assert.DoesNotContain("\uD83D" + Judge0Sanitizer.CutMarker, cut); // a lone high surrogate right before the marker
        Assert.StartsWith(new string('a', 9), cut);
    }

    [Theory]
    [InlineData("0.123", 0.123)]
    [InlineData("12", 12.0)]
    public void Seconds_are_parsed(string raw, double expected) => Assert.Equal(expected, Judge0Sanitizer.ParseSeconds(raw));

    [Theory]
    [InlineData("NaN")] [InlineData("Infinity")] [InlineData("-1")] [InlineData("999999")] [InlineData("abc")] [InlineData(null)]
    public void Hostile_seconds_are_dropped(string? raw) => Assert.Null(Judge0Sanitizer.ParseSeconds(raw));

    [Fact]
    public void Status_and_memory_are_range_checked()
    {
        Assert.Equal(0, Judge0Sanitizer.SafeStatusId(null));
        Assert.Equal(3, Judge0Sanitizer.SafeStatusId(3));
        Assert.Equal(13, Judge0Sanitizer.SafeStatusId(99));
        Assert.Equal(13, Judge0Sanitizer.SafeStatusId(-4));
        Assert.Equal(Verdict.Other, Judge0Status.ToVerdict(Judge0Sanitizer.SafeStatusId(99)));
        Assert.Null(Judge0Sanitizer.SafeMemoryKb(-5));
        Assert.Null(Judge0Sanitizer.SafeMemoryKb(int.MaxValue));
        Assert.Equal(2048, Judge0Sanitizer.SafeMemoryKb(2048));
    }

    [Fact]
    public void Limits_are_clamped_to_the_server_maximums()
    {
        var l = new Judge0Limits(10, 20, 524_288);
        Assert.Equal(10, l.Cpu(60));
        Assert.Equal(0.1, l.Cpu(0));
        Assert.Equal(0.1, l.Cpu(double.NaN));
        Assert.Equal(20, l.Wall(10));
        Assert.Equal(3, l.Wall(1));
        Assert.Equal(524_288, l.Memory(int.MaxValue));
        Assert.Equal(16 * 1024, l.Memory(1));
        Assert.Equal(262_144, l.Memory(262_144));
    }

    // ---- endpoint validation -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("http://judge0-server:2358/")]
    [InlineData("http://localhost:2358")]
    [InlineData("http://127.0.0.1:2358")]
    [InlineData("http://10.1.2.3:2358")]
    [InlineData("http://172.20.0.5:2358")]
    [InlineData("http://192.168.1.9:2358")]
    [InlineData("http://[::1]:2358")]
    [InlineData("http://host.docker.internal:2358")]
    [InlineData("https://judge.example.com")]
    [InlineData("https://judge0-ce.p.rapidapi.com/")]
    public void Safe_endpoints_are_accepted(string url) => Judge0Endpoint.Validate(url, false);

    [Theory]
    [InlineData("http://203.0.113.7:2358")]
    [InlineData("http://judge.example.com")]
    [InlineData("http://172.32.0.1:2358")]
    [InlineData("ftp://judge.example.com")]
    [InlineData("https://user:pass@judge.example.com")]
    [InlineData("not a url")]
    public void Unsafe_endpoints_are_refused(string url) => Assert.Throws<InvalidOperationException>(() => Judge0Endpoint.Validate(url, false));

    [Fact]
    public void Insecure_http_needs_an_explicit_override() => Judge0Endpoint.Validate("http://203.0.113.7:2358", true);

    [Fact]
    public void Arena_registration_rejects_a_public_http_judge0()
    {
        IConfiguration Cfg(string url) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Arena:Enabled"] = "true", ["Judge0:BaseUrl"] = url, ["Judge0:AuthToken"] = "t" }).Build();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddDevTreeArena(Cfg("http://203.0.113.7:2358")));
        new ServiceCollection().AddDevTreeArena(Cfg("http://judge0-server:2358"));
        new ServiceCollection().AddDevTreeArena(Cfg("https://judge.example.com"));
    }

    // ---- run gate -----------------------------------------------------------------------------------------------

    [Fact]
    public void Run_gate_serialises_per_user_and_caps_global_concurrency()
    {
        var gate = new RunGate(new ArenaOptions(true, 2, 65536, TimeSpan.FromSeconds(10), 5, MaxConcurrentRuns: 2));
        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();

        var la = gate.TryEnter(a, t0, out _);
        Assert.NotNull(la);
        Assert.Null(gate.TryEnter(a, t0, out var r1)); Assert.Equal(RunGate.Refusal.InProgress, r1);   // parallel run by the same user
        var lb = gate.TryEnter(b, t0, out _);
        Assert.NotNull(lb);
        Assert.Null(gate.TryEnter(c, t0, out var r2)); Assert.Equal(RunGate.Refusal.Busy, r2);          // global cap of 2

        la!.Dispose(); la.Dispose(); // double dispose must not free a second slot
        Assert.Null(gate.TryEnter(a, t0.AddSeconds(1), out var r3)); Assert.Equal(RunGate.Refusal.Cooldown, r3);
        var lc = gate.TryEnter(c, t0.AddSeconds(1), out _);
        Assert.NotNull(lc);
        Assert.Null(gate.TryEnter(Guid.NewGuid(), t0.AddSeconds(1), out var r4)); Assert.Equal(RunGate.Refusal.Busy, r4);
        lb!.Dispose(); lc!.Dispose();
        Assert.NotNull(gate.TryEnter(a, t0.AddSeconds(3), out _));
    }

    // ---- Judge0 client / code runner against a fake Judge0 ------------------------------------------------------------

    private sealed class FakeJudge0(Func<HttpRequestMessage, string?, (HttpStatusCode, string)> reply) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Url, string? Body)> Seen { get; } = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Seen.Add((request.Method, request.RequestUri!.PathAndQuery, body));
            var (code, json) = reply(request, body);
            return new HttpResponseMessage(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private const string Token = "11111111-2222-3333-4444-555555555555";
    private static HttpClient Client(HttpMessageHandler h) => new(h) { BaseAddress = new Uri("http://judge0-server:2358/") };

    [Fact]
    public async Task Judge0Client_clamps_limits_and_never_asks_for_test_data_back()
    {
        var fake = new FakeJudge0((req, _) => req.Method == HttpMethod.Post ? (HttpStatusCode.Created, $"{{\"token\":\"{Token}\"}}")
            : (HttpStatusCode.OK, "{\"status\":{\"id\":3},\"compile_output\":null,\"time\":\"0.01\",\"memory\":1000}"));
        var client = new Judge0Client(Client(fake));
        var token = await client.CreateAsync(new JudgeRequest("print(1)", 71, "in", "out", 60.0, 2_000_000), default);
        await client.GetAsync(token, default);

        using var doc = JsonDocument.Parse(fake.Seen[0].Body!);
        Assert.Equal(10, doc.RootElement.GetProperty("cpu_time_limit").GetDouble());
        Assert.Equal(20, doc.RootElement.GetProperty("wall_time_limit").GetDouble());
        Assert.Equal(524_288, doc.RootElement.GetProperty("memory_limit").GetInt32());
        Assert.False(doc.RootElement.TryGetProperty("enable_network", out _));
        Assert.False(doc.RootElement.TryGetProperty("callback_url", out _));
        Assert.False(doc.RootElement.TryGetProperty("additional_files", out _));
        Assert.False(doc.RootElement.TryGetProperty("compiler_options", out _));
        var fields = fake.Seen[1].Url;
        Assert.Contains("fields=status,compile_output,time,memory", fields);
        Assert.DoesNotContain("stdin", fields);
        Assert.DoesNotContain("expected_output", fields);
        Assert.DoesNotContain("stdout", fields);
    }

    [Fact]
    public async Task Judge0Client_sanitises_a_hostile_answer()
    {
        var hostile = $"{{\"status\":{{\"id\":99}},\"compile_output\":\"{B64("bad \u001b[2J /box/a.cpp")}\",\"time\":\"NaN\",\"memory\":-7}}";
        var client = new Judge0Client(Client(new FakeJudge0((_, _) => (HttpStatusCode.OK, hostile))));
        var r = await client.GetAsync(Token, default);
        Assert.Equal(13, r.StatusId);
        Assert.Null(r.Seconds);
        Assert.Null(r.MemoryKb);
        Assert.Equal("bad  a.cpp", r.CompileOutput);
    }

    [Fact]
    public async Task Judge0Client_treats_garbage_as_a_transient_judge_problem_not_a_verdict()
    {
        var client = new Judge0Client(Client(new FakeJudge0((_, _) => (HttpStatusCode.OK, "<html>proxy error</html>"))));
        var e = await Assert.ThrowsAsync<Judge0Exception>(() => client.GetAsync(Token, default));
        Assert.True(e.Transient);
        var e2 = await Assert.ThrowsAsync<Judge0Exception>(() => new Judge0Client(Client(new FakeJudge0((_, _) => (HttpStatusCode.OK, "{\"token\":\"../../etc/passwd\"}")))).CreateAsync(new JudgeRequest("x", 71, "", "", 1, 65536), default));
        Assert.True(e2.Transient);
        await Assert.ThrowsAsync<Judge0Exception>(() => client.GetAsync("../system_info", default)); // tokens are validated before they reach a URL
    }

    [Fact]
    public async Task CodeRunner_hides_internal_errors_and_cleans_output()
    {
        var internalMsg = B64("rb_sysopen: /box/stdin.txt: No such file; at /api/app/jobs/isolate_job.rb:70 host judge0-db");
        var json = $"{{\"status\":{{\"id\":13,\"description\":\"<b>Internal</b>\"}},\"stdout\":\"{B64("hi\u001b[31m")}\",\"stderr\":null,\"compile_output\":null,\"message\":\"{internalMsg}\",\"time\":\"0.1\",\"memory\":10}}";
        var fake = new FakeJudge0((req, _) => req.Method == HttpMethod.Post ? (HttpStatusCode.Created, $"{{\"token\":\"{Token}\"}}") : (HttpStatusCode.OK, json));
        var run = await new CodeRunner(Client(fake)).RunAsync("python", "print(1)", "", default);
        Assert.Equal(13, run.StatusId);
        Assert.Equal("Judge internal error", run.Status);
        Assert.Equal("hi", run.Stdout);
        foreach (var leak in new[] { "judge0-db", "/box/", "/api/", "isolate", "rb_sysopen", "docker-compose" }) Assert.DoesNotContain(leak, run.Message ?? "");
    }

    [Fact]
    public async Task CodeRunner_clamps_its_limits()
    {
        var fake = new FakeJudge0((req, _) => req.Method == HttpMethod.Post ? (HttpStatusCode.Created, $"{{\"token\":\"{Token}\"}}")
            : (HttpStatusCode.OK, "{\"status\":{\"id\":3},\"time\":\"0.01\",\"memory\":5}"));
        await new CodeRunner(Client(fake), new Judge0Limits(2, 3, 65_536)).RunAsync("cpp", "int main(){}", "", default);
        using var doc = JsonDocument.Parse(fake.Seen[0].Body!);
        Assert.Equal(2, doc.RootElement.GetProperty("cpu_time_limit").GetDouble());
        Assert.Equal(3, doc.RootElement.GetProperty("wall_time_limit").GetDouble());
        Assert.Equal(65_536, doc.RootElement.GetProperty("memory_limit").GetInt32());
    }

    // ---- contest judging never returns test data -----------------------------------------------------------------

    private sealed class ScriptedJudge(params JudgeResult[] results) : IJudge0Client
    {
        private int _i;
        public Task<string> CreateAsync(JudgeRequest request, CancellationToken ct) => Task.FromResult(Token);
        public Task<JudgeResult> GetAsync(string token, CancellationToken ct) => Task.FromResult(results[Math.Min(_i++, results.Length - 1)]);
    }

    private sealed class OneJobStore(JudgeJob job) : StubStore
    {
        public (Verdict Verdict, string? Detail)? Saved;
        public override Task<JudgeJob?> GetJobAsync(long submissionId, CancellationToken ct) => Task.FromResult<JudgeJob?>(job);
        public override Task<int?> SetResultAsync(long submissionId, Verdict verdict, decimal? seconds, int? memoryKb, string? detail, CancellationToken ct)
        { Saved = (verdict, detail); return Task.FromResult<int?>(job.ContestId); }
    }

    private static JudgeJob Job() => new(1, 1, 1, "cpp", "int main(){}", 1000, 65536, [new JudgeTest("SECRET-INPUT-1", "SECRET-OUTPUT-1"), new JudgeTest("SECRET-INPUT-2", "SECRET-OUTPUT-2")]);

    [Fact]
    public async Task Wrong_answer_and_runtime_error_carry_no_detail()
    {
        foreach (var status in new[] { 4, 5, 7, 11 })
        {
            var store = new OneJobStore(Job());
            await new SubmissionJudge(store, new ScriptedJudge(new JudgeResult(3, null, 0.1, 10), new JudgeResult(status, "SECRET-OUTPUT-2 SECRET-INPUT-2", 0.1, 10)), TimeSpan.Zero, TimeSpan.FromSeconds(5)).JudgeAsync(1, default);
            Assert.Null(store.Saved!.Value.Detail);
        }
    }

    [Fact]
    public async Task Compile_errors_show_only_cleaned_bounded_compiler_text()
    {
        var store = new OneJobStore(Job());
        var raw = "main.cpp:1: error\u001b[1m /box/main.cpp " + new string('x', 5000);
        await new SubmissionJudge(store, new ScriptedJudge(new JudgeResult(6, raw, 0, 0)), TimeSpan.Zero, TimeSpan.FromSeconds(5)).JudgeAsync(1, default);
        var d = store.Saved!.Value.Detail!;
        Assert.Equal(Verdict.CompileError, store.Saved.Value.Verdict);
        Assert.True(d.Length <= SubmissionJudge.MaxDetail + Judge0Sanitizer.CutMarker.Length);
        Assert.DoesNotContain(27, d.Select(c => (int)c));
        Assert.DoesNotContain("/box/", d);
    }

    [Fact]
    public async Task Unknown_judge_status_is_a_judge_error_with_a_generic_message()
    {
        var store = new OneJobStore(Job());
        await new SubmissionJudge(store, new ScriptedJudge(new JudgeResult(13, "stack trace at /api/x.rb", 0, 0)), TimeSpan.Zero, TimeSpan.FromSeconds(5)).JudgeAsync(1, default);
        Assert.Equal(Verdict.Other, store.Saved!.Value.Verdict);
        Assert.DoesNotContain("/api/", store.Saved.Value.Detail!);
    }

    // Only the two methods the judge calls are implemented.
    private abstract class StubStore : IArenaStore
    {
        public virtual Task<JudgeJob?> GetJobAsync(long submissionId, CancellationToken ct) => throw new NotImplementedException();
        public virtual Task<int?> SetResultAsync(long submissionId, Verdict verdict, decimal? seconds, int? memoryKb, string? detail, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<ContestInfo>> ListContestsAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<ContestInfo?> GetContestAsync(int id, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<ContestProblemInfo>> GetProblemsAsync(int contestId, CancellationToken ct) => throw new NotImplementedException();
        public Task<ProblemStatement?> GetStatementAsync(int contestId, string label, CancellationToken ct) => throw new NotImplementedException();
        public Task<int> CreateContestAsync(string title, DateTime startsAt, DateTime endsAt, DateTime freezesAt, Guid createdBy, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> DeleteContestAsync(int id, CancellationToken ct) => throw new NotImplementedException();
        public Task<bool> AddProblemAsync(int contestId, string label, string title, string statement, int timeLimitMs, int memoryLimitKb, IReadOnlyList<NewTest> tests, ProblemOrigin? origin, CancellationToken ct) => throw new NotImplementedException();
        public Task<long> AddSubmissionAsync(Guid userId, int contestId, int problemId, string language, string source, DateTime at, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<long>> GetPendingIdsAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<long>> ResetJudgeErrorsAsync(int contestId, CancellationToken ct) => throw new NotImplementedException();
        public Task<int> CountRecentAsync(Guid userId, DateTime since, CancellationToken ct) => throw new NotImplementedException();
        public Task<int> CountPendingAsync(Guid userId, CancellationToken ct) => throw new NotImplementedException();
        public virtual Task<int> CountAllPendingAsync(CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<MySubmission>> GetMineAsync(int contestId, Guid userId, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyList<ScoreSubmission>> GetScoringAsync(int contestId, CancellationToken ct) => throw new NotImplementedException();
        public Task<IReadOnlyDictionary<Guid, Participant>> GetParticipantsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct) => throw new NotImplementedException();
    }
}
