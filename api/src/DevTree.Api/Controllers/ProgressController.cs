using System.ComponentModel.DataAnnotations;
using DevTree.Application;
using DevTree.Infrastructure.Sync;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DevTree.Api.Controllers;

public record ProgressResponse(string? Handle, ProgressSummary Summary, IReadOnlyList<ProblemItem> Recommended);

// Always the signed-in user's own data.
[ApiController, Authorize]
[Route("api/progress")]
public class ProgressController(ISubmissionStore store, SyncQueue sync) : ControllerBase
{
    // utcOffset: minutes east of UTC, so streaks follow the user's calendar days.
    [HttpGet]
    public async Task<ProgressResponse> Get([FromQuery, Range(-840, 840)] int utcOffset, CancellationToken ct)
    {
        var userId = CurrentUser.Id(User);
        var summary = ProgressCalculator.Summarize(await store.GetRowsAsync(userId, ct), DateTime.UtcNow, utcOffset);
        var unsolved = await store.GetUnsolvedAsync(userId, summary.TargetRating - 100, summary.TargetRating + 200, ct);
        return new ProgressResponse(await store.GetHandleAsync(userId, ct), summary, ProgressCalculator.Recommend(unsolved, summary));
    }

    [HttpGet("verdicts")]
    public async Task<IReadOnlyList<VerdictStats.VerdictCount>> Verdicts(CancellationToken ct) =>
        ProgressCalculator.CountVerdicts(await store.GetRowsAsync(CurrentUser.Id(User), ct));

    // Problems the signed-in user has solved (imported or marked by hand).
    [HttpGet("solved")]
    public Task<IReadOnlyList<int>> Solved(CancellationToken ct) => store.GetSolvedProblemIdsAsync(CurrentUser.Id(User), ct);

    [HttpPut("solved/{problemId:int}")]
    public async Task<IActionResult> MarkSolved(int problemId, CancellationToken ct) =>
        await store.MarkSolvedAsync(CurrentUser.Id(User), problemId, ct) ? NoContent() : NotFound();

    [HttpDelete("solved/{problemId:int}")]
    public async Task<IActionResult> UnmarkSolved(int problemId, CancellationToken ct)
    {
        await store.UnmarkSolvedAsync(CurrentUser.Id(User), problemId, ct);
        return NoContent();
    }

    [HttpGet("status")]
    public SyncStatus Status() => sync.Get(CurrentUser.Id(User));

    [HttpPost("sync")]
    public async Task<IActionResult> Sync(CancellationToken ct)
    {
        var userId = CurrentUser.Id(User);
        if (await store.GetHandleAsync(userId, ct) is null)
            return Problem(statusCode: 400, title: "Add your Codeforces handle in your profile first.");

        sync.Request(userId); // a no-op if one is queued or finished recently
        return Accepted(sync.Get(userId));
    }
}
