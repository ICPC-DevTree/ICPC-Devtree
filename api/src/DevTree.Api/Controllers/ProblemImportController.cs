using System.ComponentModel.DataAnnotations;
using DevTree.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DevTree.Api.Controllers;

public record ImportPreviewRequest([Required, StringLength(ProblemImportService.MaxInputLength, MinimumLength = 1)] string Input);

// Looks a problem up on an external platform and returns a draft. Nothing is saved here:
// the coach reviews and edits the draft, then saves it with the normal "add problem" call.
[ApiController, Authorize(Policy = Policies.CoachOnly)]
[Route("api/problem-import")]
public class ProblemImportController(ProblemImportService import, ArenaOptions options, ILogger<ProblemImportController> logger) : ControllerBase
{
    [HttpGet("platforms")]
    public IActionResult Platforms() => options.Enabled ? Ok(import.Platforms) : Problem(statusCode: 404, title: "The contest arena is not enabled on this server.");

    [HttpPost("preview"), EnableRateLimiting(Policies.ImportRate)]
    public async Task<IActionResult> Preview(ImportPreviewRequest r, CancellationToken ct)
    {
        if (!options.Enabled) return Problem(statusCode: 404, title: "The contest arena is not enabled on this server.");
        try { return Ok(await import.PreviewAsync(r.Input, ct)); }
        catch (ProblemImportException e)
        {
            if (e.Status >= 500) logger.LogWarning(e, "Problem import failed");
            return Problem(statusCode: e.Status, title: e.Message);
        }
    }
}
