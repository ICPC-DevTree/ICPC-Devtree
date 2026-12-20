using DevTree.Application;
using DevTree.Infrastructure.Limits;

namespace DevTree.Infrastructure.Email;

public enum EmailPermit { Allowed, RecipientLimited, ClientLimited, ServiceBusy }

public readonly record struct EmailDecision(EmailPermit Permit, TimeSpan RetryAfter)
{
    public bool Allowed => Permit == EmailPermit.Allowed;
}

// Decides whether an email may be queued BEFORE anything is sent, so one person cannot use the site to flood
// somebody's mailbox (email bombing) or to burn through the SMTP provider's quota. Four layers, narrowest first:
//   one mailbox (case and "+tag" do not make a new one), one client (IP address), then the whole site per hour and per day.
// The limits depend only on what the caller typed, never on whether an account exists, so the answer does not leak accounts.
// Counters are shared by all API instances (see IUsageLimiter).
public sealed class EmailThrottle(IUsageLimiter limiter, UsageRules rules)
{
    public async Task<EmailDecision> ReserveAsync(string recipient, string clientKey, CancellationToken ct)
    {
        var taken = new List<(UsageRule Rule, string Subject)>();

        async Task<EmailDecision?> Check(UsageRule rule, string subject, EmailPermit refusal)
        {
            var result = await limiter.ConsumeAsync(rule, subject, ct);
            if (result.Allowed) { taken.Add((rule, subject)); return null; }
            // Nothing is sent, so the narrower counters taken so far are given back.
            foreach (var (r, s) in taken) await limiter.RefundAsync(r, s, ct);
            return new EmailDecision(refusal, result.RetryAfter);
        }

        return await Check(rules.Get(Rule.EmailRecipient), UsageKey.Mailbox(recipient), EmailPermit.RecipientLimited)
            ?? await Check(rules.Get(Rule.EmailClient), clientKey, EmailPermit.ClientLimited)
            ?? await Check(rules.Get(Rule.EmailGlobalHour), "all", EmailPermit.ServiceBusy)
            ?? await Check(rules.Get(Rule.EmailGlobalDay), "all", EmailPermit.ServiceBusy)
            ?? new EmailDecision(EmailPermit.Allowed, TimeSpan.Zero);
    }
}
