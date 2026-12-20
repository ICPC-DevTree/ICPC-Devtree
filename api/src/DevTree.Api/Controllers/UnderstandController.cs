using System.ComponentModel.DataAnnotations;
using DevTree.Application;
using DevTree.Infrastructure.Llm;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DevTree.Api.Controllers;

public record UnderstandRequest([Required, StringLength(8000, MinimumLength = 30)] string Statement);

[ApiController, Authorize]
[Route("api/understand")]
public class UnderstandController(UnderstandingService service, ILogger<UnderstandController> logger) : ControllerBase
{
    // 8000 characters is at most about 48 KB of JSON (every character escaped), so 64 KB is plenty.
    [HttpPost, RequestSizeLimit(64 * 1024), EnableRateLimiting(Policies.LlmRate)]
    public async Task<IActionResult> Analyze(UnderstandRequest request, CancellationToken ct)
    {
        if (UnderstandingService.Validate(request.Statement) is { } problem) return Problem(statusCode: 400, title: problem);
        try
        {
            return Ok(await service.AnalyzeAsync(request.Statement, CurrentUser.Id(User), ct));
        }
        catch (LlmQuotaExceededException e)
        {
            return Problem(statusCode: 429, title: $"You used your {e.Limit} AI requests for today. Try again tomorrow.");
        }
        catch (LlmBusyException e)
        {
            return e.Global
                ? this.TooMany(TimeSpan.FromSeconds(15), "The AI assistant is busy right now. Try again in a moment.", 503)
                : this.TooMany(TimeSpan.FromSeconds(10), "Your previous AI request is still running. Wait for it to finish.");
        }
        catch (LlmBudgetExceededException)
        {
            return this.TooMany(TimeSpan.FromHours(1), "The AI assistant has reached its daily capacity for everyone. Try again tomorrow.", 503);
        }
        catch (LlmNotConfiguredException)
        {
            return Problem(statusCode: 503, title: "The AI assistant is not set up on this server.");
        }
        catch (NotAProblemException)
        {
            return Problem(statusCode: 422, title: "That does not look like a problem statement.");
        }
        catch (LlmException e)
        {
            logger.LogWarning(e, "AI request failed");
            // The exception text (provider names, status codes, network errors) stays in the log; the user gets a fixed message.
            return Problem(statusCode: 502, title: "The AI assistant could not answer right now. Try again in a moment.");
        }
    }
}
