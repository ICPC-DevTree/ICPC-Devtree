using System.Net;
using System.Net.Mail;
using DevTree.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Email;

// Development only: prints the message (with its secret link) to the API log.
public class LogEmailSender(ILogger<LogEmailSender> logger) : IEmailSender
{
    public Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        logger.LogInformation("EMAIL to {To}: {Subject}\n{Body}", to, subject, body);
        return Task.CompletedTask;
    }
}

public class SmtpEmailSender(IConfiguration config) : IEmailSender
{
    public async Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        using var client = new SmtpClient(config["Smtp:Host"], config.GetValue("Smtp:Port", 587))
        {
            EnableSsl = true,
            Credentials = new NetworkCredential(config["Smtp:User"], config["Smtp:Password"]),
        };
        using var message = new MailMessage(config["Smtp:From"]!, to, subject, body);
        await client.SendMailAsync(message, ct);
    }
}
