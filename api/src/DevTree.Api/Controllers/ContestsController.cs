using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.RegularExpressions;
using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Arena;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DevTree.Api.Controllers;

public record CreateContestRequest([Required, StringLength(150, MinimumLength = 3)] string Title, DateTime StartsAt, DateTime EndsAt, DateTime? FreezesAt);
// Empty input or output is a legal test, so these are not [Required].
public record TestRequest([MaxLength(200_000)] string Input, [MaxLength(200_000)] string ExpectedOutput, bool IsSample);
// Where an imported problem came from. Re-checked on the server, never trusted from the browser.
public record ImportInfoRequest(
    [Required, StringLength(40, MinimumLength = 1)] string Platform,
    [Required, StringLength(500, MinimumLength = 1)] string Url,
    [Range(0, 5000)] int? Rating,
    [MaxLength(30)] List<string>? Tags);
public record AddProblemRequest(
    [Required, RegularExpression("^[A-Z][0-9]?$")] string Label,
    [Required, StringLength(120, MinimumLength = 1)] string Title,
    [Required, StringLength(20_000, MinimumLength = 1)] string Statement,
    [Range(500, 10_000)] int TimeLimitMs,
    [Range(16, 512)] int MemoryLimitMb,
    [Required, MinLength(1), MaxLength(50)] List<TestRequest> Tests,
    ImportInfoRequest? Import = null);
public record SubmitRequest([Required, StringLength(10)] string Language, [Required, MaxLength(262_144)] string Source);

[ApiController, Authorize]
[Route("api/contests")]
public partial class ContestsController(IArenaStore store, ArenaOptions options, JudgeQueue queue, TimeProvider clock) : ControllerBase
{
    private const int MaxTotalTestChars = 2_000_000;
    private DateTime Now => clock.GetUtcNow().UtcDateTime;
    private Guid Me => CurrentUser.Id(User);
    private bool IsStaff => User.IsInRole(Role.Coach) || User.IsInRole(Role.Admin);

    private static object View(ContestInfo c, DateTime now) =>
        new { c.Id, c.Title, c.StartsAt, c.EndsAt, c.FreezesAt, state = ArenaScoring.StateOf(c, now) };

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        !options.Enabled ? Disabled() : Ok(new { contests = (await store.ListContestsAsync(ct)).Select(c => View(c, Now)) });

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        if (!options.Enabled) return Disabled();
        if (await store.GetContestAsync(id, ct) is not { } c) return NotFound();
        // Problem titles stay hidden until the contest starts (the author can always look).
        var visible = Now >= c.StartsAt || CanAuthor(c);
        var problems = visible ? await store.GetProblemsAsync(id, ct) : [];
        return Ok(new { contest = View(c, Now), canSubmit = options.Enabled && (CanAuthor(c) || (Now >= c.StartsAt && Now <= c.EndsAt)),
            problems = problems.Select(p => new { p.Label, p.Title, p.TimeLimitMs, memoryLimitMb = p.MemoryLimitKb / 1024 }) });
    }

    [HttpGet("{id:int}/problems/{label}")]
    public async Task<IActionResult> Problem(int id, string label, CancellationToken ct)
    {
        if (!options.Enabled) return Disabled();
        if (await store.GetContestAsync(id, ct) is not { } c) return NotFound();
        if (Now < c.StartsAt && !CanAuthor(c)) return NotFound();
        if (await store.GetStatementAsync(id, label.ToUpperInvariant(), ct) is not { } s) return NotFound();
        return Ok(new
        {
            s.Problem.Label, s.Problem.Title, s.Problem.TimeLimitMs, memoryLimitMb = s.Problem.MemoryLimitKb / 1024, s.Statement,
            samples = s.Samples.Select(x => new { x.Input, output = x.ExpectedOutput }),
            languages = ArenaLanguages.Ids.Keys,
        });
    }

    [HttpPost("{id:int}/problems/{label}/submissions"), RequestSizeLimit(400_000), EnableRateLimiting(Policies.SubmitRate)]
    public async Task<IActionResult> Submit(int id, string label, SubmitRequest r, CancellationToken ct)
    {
        if (!options.Enabled) return Disabled();
        if (await store.GetContestAsync(id, ct) is not { } c) return NotFound();
        var author = CanAuthor(c);
        if (!author && (Now < c.StartsAt || Now > c.EndsAt))
            return Problem(statusCode: 409, title: Now < c.StartsAt ? "The contest has not started." : "The contest is over.");

        var language = r.Language.ToLowerInvariant();
        if (!ArenaLanguages.Ids.ContainsKey(language)) return Problem(statusCode: 400, title: $"Language must be one of: {string.Join(", ", ArenaLanguages.Ids.Keys)}.");
        if (Encoding.UTF8.GetByteCount(r.Source) > options.MaxSourceBytes) return Problem(statusCode: 400, title: $"Source is too large (limit {options.MaxSourceBytes / 1024} KB).");
        if (string.IsNullOrWhiteSpace(r.Source) || r.Source.Contains('\0')) return Problem(statusCode: 400, title: "Source is empty or contains invalid characters.");

        var problem = (await store.GetProblemsAsync(id, ct)).FirstOrDefault(p => p.Label == label.ToUpperInvariant());
        if (problem is null) return NotFound();

        // Judging is the scarce resource: one run per cooldown window and a cap on undecided runs per user.
        if (await store.CountRecentAsync(Me, Now - options.Cooldown, ct) > 0)
            return Problem(statusCode: 429, title: $"Wait {options.Cooldown.TotalSeconds:0} seconds between submissions.");
        if (await store.CountPendingAsync(Me, ct) >= options.MaxPendingPerUser)
            return Problem(statusCode: 429, title: "You have too many submissions waiting to be judged.");

        var submissionId = await store.AddSubmissionAsync(Me, id, problem.ProblemId, language, r.Source, Now, ct);
        queue.Enqueue(submissionId);
        return Accepted(new { submissionId });
    }

    [HttpGet("{id:int}/submissions/mine")]
    public async Task<IActionResult> Mine(int id, CancellationToken ct) =>
        !options.Enabled ? Disabled() : Ok((await store.GetMineAsync(id, Me, ct)).Select(s => new
        {
            s.Id, s.Label, s.Language, verdict = s.Verdict.ToString(), s.Seconds, s.Detail, at = s.At,
        }));

    // Every poll and push share one computed board (see ScoreboardService). The ETag lets a browser that already holds the
    // current standings get an empty 304 instead of the whole table.
    [HttpGet("{id:int}/scoreboard")]
    public async Task<IActionResult> Scoreboard(int id, [FromServices] DevTree.Api.Hubs.ScoreboardService boards, [FromQuery] bool live = false, CancellationToken ct = default)
    {
        if (!options.Enabled) return Disabled();
        // Only staff may look past the freeze, and only when they ask for it.
        if (await boards.GetAsync(id, live && IsStaff, ct) is not { } entry) return NotFound();
        if (Now < entry.Contest.StartsAt && !CanAuthor(entry.Contest)) return Ok(new Board(false, [], []));

        // Personal pages never sit in a shared cache; a private copy must be re-checked with the server each time.
        Response.Headers.CacheControl = "private, no-cache";
        Response.Headers.ETag = entry.ETag;
        if (Request.Headers.IfNoneMatch.ToString().Split(',').Any(t => t.Trim() == entry.ETag)) return StatusCode(StatusCodes.Status304NotModified);
        return Ok(entry.Board);
    }

    // ---- staff only ----

    [HttpPost, Authorize(Policy = Policies.CoachOnly)]
    public async Task<IActionResult> Create(CreateContestRequest r, CancellationToken ct)
    {
        if (!options.Enabled) return Disabled();
        var start = r.StartsAt.ToUniversalTime(); var end = r.EndsAt.ToUniversalTime();
        var duration = end - start;
        if (duration < TimeSpan.FromMinutes(10) || duration > TimeSpan.FromDays(14)) return Problem(statusCode: 400, title: "A contest must last between 10 minutes and 14 days.");
        if (end < Now) return Problem(statusCode: 400, title: "The contest must end in the future.");
        var freeze = r.FreezesAt?.ToUniversalTime() ?? (duration > TimeSpan.FromHours(2) ? end.AddHours(-1) : end);
        if (freeze < start || freeze > end) return Problem(statusCode: 400, title: "The freeze time must be inside the contest.");
        var id = await store.CreateContestAsync(r.Title.Trim(), start, end, freeze, Me, ct);
        return Created($"/api/contests/{id}", new { id });
    }

    [HttpPost("{id:int}/problems"), Authorize(Policy = Policies.CoachOnly), RequestSizeLimit(4_000_000)]
    public async Task<IActionResult> AddProblem(int id, AddProblemRequest r, CancellationToken ct)
    {
        if (!options.Enabled) return Disabled();
        if (await store.GetContestAsync(id, ct) is not { } c) return NotFound();
        if (c.CreatedById != Me && !User.IsInRole(Role.Admin)) return Forbid();
        if (Now >= c.StartsAt) return Problem(statusCode: 409, title: "Problems cannot be added after the contest has started.");
        if (!r.Tests.Any(t => !t.IsSample) && r.Tests.Count < 2) return Problem(statusCode: 400, title: "Add at least one hidden (non-sample) test.");
        if (r.Tests.Sum(t => t.Input.Length + t.ExpectedOutput.Length) > MaxTotalTestChars) return Problem(statusCode: 400, title: "The tests are too large in total (2 MB).");
        var tests = r.Tests.Select(t => new NewTest(t.Input, t.ExpectedOutput, t.IsSample)).ToList();
        ProblemOrigin? origin = null;
        if (r.Import is { } i)
        {
            // Only a web link may be stored: blocks javascript: and similar in the UI.
            if (!Uri.TryCreate(i.Url, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps) return Problem(statusCode: 400, title: "The original problem link must be an https address.");
            origin = new ProblemOrigin(i.Platform.Trim(), url.ToString(), i.Rating, i.Tags?.Where(t => t is { Length: <= 60 }).ToList());
        }
        var ok = await store.AddProblemAsync(id, r.Label, r.Title.Trim(), r.Statement, r.TimeLimitMs, r.MemoryLimitMb * 1024, tests, origin, ct);
        return ok ? NoContent() : Problem(statusCode: 409, title: $"Label {r.Label} is already used in this contest.");
    }

    [HttpDelete("{id:int}"), Authorize(Policy = Policies.CoachOnly)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (await store.GetContestAsync(id, ct) is not { } c) return NotFound();
        if (c.CreatedById != Me && !User.IsInRole(Role.Admin)) return Forbid();
        return await store.DeleteContestAsync(id, ct) ? NoContent() : NotFound();
    }

    // Judge errors never cost a contestant anything; this puts those runs back in the queue.
    [HttpPost("{id:int}/rejudge"), Authorize(Policy = Policies.CoachOnly)]
    public async Task<IActionResult> Rejudge(int id, CancellationToken ct)
    {
        if (!options.Enabled) return Disabled();
        if (await store.GetContestAsync(id, ct) is not { } c) return NotFound();
        if (c.CreatedById != Me && !User.IsInRole(Role.Admin)) return Forbid();
        var ids = await store.ResetJudgeErrorsAsync(id, ct);
        foreach (var s in ids) queue.Enqueue(s);
        return Ok(new { requeued = ids.Count });
    }

    private bool CanAuthor(ContestInfo c) => c.CreatedById == Me || User.IsInRole(Role.Admin);
    private IActionResult Disabled() => Problem(statusCode: 404, title: "The contest arena is not enabled on this server.");
}
