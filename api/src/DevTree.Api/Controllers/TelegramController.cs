using System.Security.Cryptography;
using System.Text;
using DevTree.Application;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DevTree.Api.Controllers;

[ApiController]
[Route("api/telegram")]
public class TelegramController(
    TelegramOptions options, ITelegramStore store, ILinkCodes codes, TelegramBot bot, IConfiguration config,
    ILogger<TelegramController> logger) : ControllerBase
{
    public const string WebhookPath = "/api/telegram/webhook";

    [HttpGet, Authorize]
    public async Task<object> Status(CancellationToken ct)
    {
        var link = await store.GetByUserAsync(CurrentUser.Id(User), ct);
        return new { enabled = options.Enabled, botUsername = options.Enabled ? options.BotUsername : null, linked = link is not null, optedOut = link?.OptedOut ?? false };
    }

    [HttpPost("link-code"), Authorize, EnableRateLimiting(Policies.AuthRate)]
    public IActionResult LinkCode()
    {
        if (!options.Enabled) return Problem(statusCode: 404, title: "The Telegram bot is not set up on this server.");
        var code = codes.Create(CurrentUser.Id(User));
        return Ok(new { code, link = $"https://t.me/{options.BotUsername}?start={code}", expiresInMinutes = 15 });
    }

    [HttpPost("unlink"), Authorize]
    public async Task<IActionResult> Unlink(CancellationToken ct)
    {
        await store.UnlinkAsync(CurrentUser.Id(User), ct);
        return NoContent();
    }

    // Called by Telegram, not by a browser: it has no cookie, so it proves itself with the secret header.
    [HttpPost("webhook"), AllowAnonymous]
    public async Task<IActionResult> Webhook(TelegramUpdate update, CancellationToken ct)
    {
        if (!options.Enabled) return NotFound();

        var sent = Encoding.UTF8.GetBytes(Request.Headers["X-Telegram-Bot-Api-Secret-Token"].ToString());
        var expected = Encoding.UTF8.GetBytes(config["Telegram:WebhookSecret"]!);
        if (!CryptographicOperations.FixedTimeEquals(sent, expected)) return Unauthorized();

        try
        {
            await bot.HandleAsync(update, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            // Answer 200 anyway; otherwise Telegram retries the same update again and again.
            logger.LogWarning(e, "Telegram update failed");
        }
        return Ok();
    }
}
