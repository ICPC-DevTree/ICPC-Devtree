using System.Net;
using System.Net.Mail;
using System.Threading.Channels;
using DevTree.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Email;

// Development only. Logs who got which message, never the body: the body holds the secret link. A developer who
// needs the link can raise this one category to Debug (appsettings.Development.json does that).
public class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        logger.LogInformation("EMAIL (not sent, development) to {To}: {Subject}", to, subject);
        logger.LogDebug("EMAIL body for {To}:\n{Body}", to, body);
        return Task.CompletedTask;
    }
}

// Used outside Development when SMTP is not configured: nothing is sent and nothing secret is written anywhere.
// Sign-in keeps working; only emails (confirmation, reset) are missing until Smtp:Host is set.
public class UnconfiguredEmailSender(ILogger<UnconfiguredEmailSender> logger) : IEmailSender
{
    public Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        logger.LogError("Email '{Subject}' was not sent: Smtp:Host is not configured.", subject);
        return Task.CompletedTask;
    }
}

public class SmtpEmailSender(IConfiguration config) : IEmailSender
{
    public static MailMessage CreateMessage(IConfiguration config, string to, string subject, string body)
    {
        var from = new MailAddress(config["Smtp:From"]!, config["Smtp:FromName"] ?? "DevTree Team");
        return new MailMessage(from, new MailAddress(to)) { Subject = subject, Body = body };
    }

    public async Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        using var client = new SmtpClient(config["Smtp:Host"], config.GetValue("Smtp:Port", 587))
        {
            EnableSsl = true,
            Timeout = 25_000,
            Credentials = new NetworkCredential(config["Smtp:User"], config["Smtp:Password"]),
        };
        using var message = CreateMessage(config, to, subject, body);
        await client.SendMailAsync(message, ct);
    }
}

// Hands each message to a background worker, so a request takes the same time whether or not an email goes out
// (otherwise response time would show which addresses have an account). Failures are logged without the message.
// A short pause after each message keeps a burst from hitting the SMTP provider's per-second and per-minute limits.
public sealed class BackgroundEmailSender(IEmailSender inner, ILogger<BackgroundEmailSender> logger, TimeSpan? pause = null) : BackgroundService, IEmailSender
{
    private readonly Channel<(string To, string Subject, string Body)> _queue =
        Channel.CreateBounded<(string, string, string)>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropWrite });

    public Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        if (!_queue.Writer.TryWrite((to, subject, body)))
            logger.LogError("Email queue is full; '{Subject}' was dropped.", subject);
        return Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var (to, subject, body) in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    await inner.SendAsync(to, subject, body, timeout.Token);
                }
                catch (Exception e) when (e is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Log the type only: exception messages can echo the address or the message.
                    logger.LogError("Could not send '{Subject}' ({Error})", subject, e.GetType().Name);
                }
                if (pause is { } wait && wait > TimeSpan.Zero) await Task.Delay(wait, stoppingToken);
            }
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
