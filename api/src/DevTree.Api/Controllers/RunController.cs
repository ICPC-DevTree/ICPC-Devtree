using System.ComponentModel.DataAnnotations;
using System.Text;
using DevTree.Application;
using DevTree.Infrastructure.Arena;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Logging;

namespace DevTree.Api.Controllers;

public record RunCodeRequest([Required, StringLength(10)] string Language, [Required, MaxLength(262_144)] string Source, [MaxLength(100_000)] string? Stdin);

// The editor's "Run" button: runs the code once on the typed input in the same Judge0 sandbox the contests use.
[ApiController, Authorize]
[Route("api/run")]
public class RunController(IServiceProvider services, ArenaOptions options, TimeProvider clock, RunGate gate, RunAdmission admission, ILogger<RunController> logger) : ControllerBase
{
    [HttpPost, RequestSizeLimit(400_000), EnableRateLimiting(Policies.RunRate)]
    public async Task<IActionResult> Run(RunCodeRequest r, CancellationToken ct)
    {
        var runner = services.GetService(typeof(ICodeRunner)) as ICodeRunner;
        if (!options.Enabled || runner is null) return Problem(statusCode: 503, title: "Running code is not enabled on this server (the Contest Arena / Judge0 is off).");

        var language = r.Language.ToLowerInvariant();
        if (!ArenaLanguages.Ids.ContainsKey(language)) return Problem(statusCode: 400, title: $"Language must be one of: {string.Join(", ", ArenaLanguages.Ids.Keys)}.");
        if (Encoding.UTF8.GetByteCount(r.Source) > options.MaxSourceBytes) return Problem(statusCode: 400, title: $"Source is too large (limit {options.MaxSourceBytes / 1024} KB).");
        if (string.IsNullOrWhiteSpace(r.Source) || r.Source.Contains('\0')) return Problem(statusCode: 400, title: "Source is empty or contains invalid characters.");

        var stdin = r.Stdin ?? "";
        if (stdin.Contains('\0') || Encoding.UTF8.GetByteCount(stdin) > options.MaxStdinBytes)
            return Problem(statusCode: 400, title: $"Input is too large or contains invalid characters (limit {options.MaxStdinBytes / 1000} KB).");

        // Layer 1, this instance: one run at a time per user, a short cool-down, and a cap on runs in flight.
        using var lease = gate.TryEnter(CurrentUser.Id(User), clock.GetUtcNow().UtcDateTime, out var refusal);
        if (lease is null)
            return refusal switch
            {
                RunGate.Refusal.InProgress => Problem(statusCode: 429, title: "Your previous run is still going. Wait for it to finish."),
                RunGate.Refusal.Busy => Problem(statusCode: 503, title: "The code runner is busy. Try again in a few seconds."),
                _ => Problem(statusCode: 429, title: "Wait a moment between runs."),
            };

        // Layer 2, all instances: judging has priority, then per-user and site-wide limits on the shared Judge0.
        await using var permit = await admission.EnterAsync(CurrentUser.Id(User), ct);
        switch (permit.Refusal)
        {
            case RunRefusal.Backlog: return this.TooMany(permit.RetryAfter, "Contest submissions are being judged. Running code is paused for a moment.", 503);
            case RunRefusal.UserBusy: return this.TooMany(permit.RetryAfter, "Your previous run is still going. Wait for it to finish.");
            case RunRefusal.SiteBusy: return this.TooMany(permit.RetryAfter, "The code runner is busy. Try again in a few seconds.", 503);
            case RunRefusal.RateLimited: return this.TooMany(permit.RetryAfter, "You have run code too often. Wait a little and try again.");
        }

        try
        {
            return Ok(await runner.RunAsync(language, r.Source, stdin, ct));
        }
        catch (Judge0Exception e)
        {
            await permit.RefundAsync();
            // The exception text can name internal hosts or Judge0 validation output: log it, never return it.
            logger.LogWarning("Code run failed: {Message}", e.Message);
            return Problem(statusCode: 503, title: "The code runner is not available right now. Try again in a moment.");
        }
    }
}
