using System.Text.Json;
using DevTree.Application;
using DevTree.Infrastructure.Caching;
using DevTree.Infrastructure.Seed;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DevTree.Api.Controllers;

[ApiController, Authorize(Policy = Policies.AdminOnly)]
[Route("api/admin/import")]
public class ImportController(IProblemStore store, ProblemLibraryCache library, ILogger<ImportController> logger) : ControllerBase
{
    // One import at a time.
    private static readonly SemaphoreSlim Gate = new(1, 1);

    [HttpPost("codeforces")]
    public Task<IActionResult> Codeforces([FromServices] ICodeforcesClient client, CancellationToken ct) =>
        Run(() => client.GetProblemsAsync(ct), ct);

    [HttpPost("curated")]
    public Task<IActionResult> Curated(CancellationToken ct) =>
        Run(() => Task.FromResult(ProblemImport.ParseJson(CuratedProblems.Json())), ct);

    private async Task<IActionResult> Run(Func<Task<IReadOnlyList<ImportedProblem>>> load, CancellationToken ct)
    {
        if (!await Gate.WaitAsync(0, ct)) return Problem(statusCode: 409, title: "An import is already running.");
        try
        {
            var imported = await store.ImportAsync(await load(), ct);
            library.Invalidate();
            return Ok(imported);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(e, "Import source failed");
            return Problem(statusCode: 502, title: "The problem source is unavailable. Try again later.");
        }
        finally
        {
            Gate.Release();
        }
    }
}
