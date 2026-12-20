using System.ComponentModel.DataAnnotations;
using System.Text;
using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Auth;
using DevTree.Infrastructure.Email;
using DevTree.Infrastructure.Limits;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;

namespace DevTree.Api.Controllers;

public record RegisterRequest(
    [Required, EmailAddress, StringLength(256)] string Email,
    [Required, StringLength(128)] string Password,
    [Required, StringLength(100, MinimumLength = 2)] string DisplayName);
public record LoginRequest([Required, EmailAddress, StringLength(256)] string Email, [Required, StringLength(128)] string Password);
public record EmailRequest([Required, EmailAddress, StringLength(256)] string Email);
// Password: the one chosen at registration. Whoever confirms must know it, so a pending registration that someone else
// overwrote (same email, their own password) cannot be confirmed by the mailbox owner by accident.
public record ConfirmRequest([Required] Guid? UserId, [Required, StringLength(2000)] string Token, [StringLength(128)] string? Password = null);
public record ResetRequest(
    [Required, EmailAddress, StringLength(256)] string Email,
    [Required, StringLength(2000)] string Token,
    [Required, StringLength(128)] string Password);
public record OtpVerifyRequest([Required, StringLength(200)] string StateId, [Required, StringLength(12, MinimumLength = 4)] string Code);

[ApiController]
[Route("api/auth")]
public class AuthController(
    UserManager<User> users,
    SignInManager<User> signIn,
    AccountService accounts,
    IEnumerable<IAuthProvider> providers,
    IEmailSender email,
    IConfiguration config,
    IUsageLimiter limiter,
    UsageRules rules,
    EmailThrottle emailThrottle,
    ILogger<AuthController> logger) : ControllerBase
{
    // Checks the limit and answers 429 when it is used up. The subject is hashed/normalised by the caller.
    private async Task<IActionResult?> LimitAsync(string rule, string subject, CancellationToken ct)
    {
        var result = await limiter.ConsumeAsync(rules.Get(rule), subject, ct);
        return result.Allowed ? null : this.TooMany(result.RetryAfter, "Too many attempts. Wait a few minutes and try again.");
    }

    // Must pass before any endpoint that sends an email: stops one person from flooding a mailbox or using up the SMTP quota.
    private async Task<IActionResult?> EmailAllowedAsync(string address, CancellationToken ct)
    {
        var decision = await emailThrottle.ReserveAsync(address, ClientKey.Ip(HttpContext), ct);
        return decision.Permit switch
        {
            EmailPermit.Allowed => null,
            EmailPermit.ServiceBusy => this.TooMany(decision.RetryAfter, "We cannot send more emails right now. Try again later.", 503),
            _ => this.TooMany(decision.RetryAfter, "Too many emails were requested. Check your inbox and spam folder, or try again later."),
        };
    }

    private IAuthProvider? Provider(string name) => providers.FirstOrDefault(p => p.Name == name);

    [HttpGet("csrf")]
    public object Csrf([FromServices] IAntiforgery antiforgery) =>
        new { token = antiforgery.GetAndStoreTokens(HttpContext).RequestToken };

    [HttpGet("providers")]
    public object Providers() => new { mojoAuth = Provider(MojoAuthProvider.ProviderName) is not null };

    [HttpPost("register"), EnableRateLimiting(Policies.EmailRate)]
    public async Task<IActionResult> Register(RegisterRequest request, CancellationToken ct)
    {
        if (await LimitAsync(Rule.RegisterIp, ClientKey.Ip(HttpContext), ct) is { } slow) return slow;
        if (await EmailAllowedAsync(request.Email, ct) is { } tooMany) return tooMany;

        var user = new User { UserName = request.Email, Email = request.Email, DisplayName = request.DisplayName.Trim() };

        // Validate the password first, so the answer is the same whether or not the email is taken.
        foreach (var validator in users.PasswordValidators)
        {
            var check = await validator.ValidateAsync(users, user, request.Password);
            if (!check.Succeeded) return Invalid(check);
        }

        var existing = await users.FindByEmailAsync(request.Email);

        // The admin address never takes a password from self-registration: whoever registered first could
        // otherwise keep their password on the account the real owner later confirms (and gets Admin).
        // The owner proves the mailbox first (reset link or email code) and sets the password after that.
        if (accounts.IsAdminEmail(request.Email))
        {
            if (existing is null)
            {
                var name = request.Email.Split('@')[0];
                var adminUser = new User { UserName = request.Email, Email = request.Email, DisplayName = name[..Math.Min(name.Length, 100)] };
                var made = await users.CreateAsync(adminUser);
                if (!made.Succeeded) return Invalid(made);
                existing = adminUser;
            }
            BurnHashTime(user, request.Password);
            await SendAsync(existing.Email!, "Set up your account",
                $"Use 'Forgot password' to choose a password: {Link("forgot-password")}", ct);
            return Accepted(new { message = "Check your email to continue." });
        }

        if (existing is null)
        {
            var created = await users.CreateAsync(user, request.Password);
            if (!created.Succeeded) return Invalid(created);
            await SendConfirmationAsync(user, ct);
        }
        else if (!existing.EmailConfirmed)
        {
            // Unproven address: the latest registration wins, and older links stop working.
            if (await users.HasPasswordAsync(existing)) await users.RemovePasswordAsync(existing);
            existing.DisplayName = user.DisplayName;
            var added = await users.AddPasswordAsync(existing, request.Password);
            if (!added.Succeeded) return Invalid(added);
            await SendConfirmationAsync(existing, ct);
        }
        else
        {
            // A new account costs one password hash; spend the same here so timing does not reveal the address.
            BurnHashTime(user, request.Password);
            await SendAsync(existing.Email!, "You already have an account",
                $"Sign in or reset your password at {Link("forgot-password")}", ct);
        }

        return Accepted(new { message = "Check your email to continue." });
    }

    [HttpPost("resend-confirmation"), EnableRateLimiting(Policies.EmailRate)]
    public async Task<IActionResult> Resend(EmailRequest request, CancellationToken ct)
    {
        if (await EmailAllowedAsync(request.Email, ct) is { } tooMany) return tooMany;
        var user = await users.FindByEmailAsync(request.Email);
        if (user is { EmailConfirmed: false }) await SendConfirmationAsync(user, ct);
        return Accepted(new { message = "If that account needs confirming, we sent a new link." });
    }

    [HttpPost("confirm-email"), EnableRateLimiting(Policies.AuthRate)]
    public async Task<IActionResult> Confirm(ConfirmRequest request)
    {
        var user = await users.FindByIdAsync(request.UserId!.Value.ToString());
        var token = Decode(request.Token);
        if (user is null || token is null)
            return Problem(statusCode: 400, title: "This link is invalid or has expired.");

        // An account that already has a password (self-registration) is confirmed only by someone who knows that password.
        // If it does not match, somebody else registered this address after you: register again to take it back.
        if (await users.HasPasswordAsync(user)
            && (string.IsNullOrEmpty(request.Password) || !await users.CheckPasswordAsync(user, request.Password)))
            return Problem(statusCode: 400, title: "The password does not match the one used to register this address. If you did not choose it, register again.");

        if (!(await users.ConfirmEmailAsync(user, token)).Succeeded)
            return Problem(statusCode: 400, title: "This link is invalid or has expired.");

        await accounts.OnEmailConfirmedAsync(user);
        return NoContent();
    }

    [HttpPost("login"), EnableRateLimiting(Policies.AuthRate)]
    public async Task<IActionResult> Login(LoginRequest request, CancellationToken ct)
    {
        // Per client address AND per account, so guessing passwords for one account from many addresses is slowed too.
        if (await LimitAsync(Rule.LoginIp, ClientKey.Ip(HttpContext), ct) is { } slowIp) return slowIp;
        if (await LimitAsync(Rule.LoginAccount, UsageKey.Hashed(request.Email), ct) is { } slowAccount) return slowAccount;

        var result = await Provider(PasswordAuthProvider.ProviderName)!
            .AuthenticateAsync(new AuthCredential(request.Email, request.Password), ct);

        if (result.Status == AuthStatus.EmailNotConfirmed)
            return Problem(statusCode: 403, title: "Confirm your email before signing in.");
        if (result.Status != AuthStatus.Success)
            return Problem(statusCode: 401, title: "Wrong email or password, or the account is temporarily locked.");

        await SignInAsync((await users.FindByEmailAsync(result.Email!))!);
        return NoContent();
    }

    // Anonymous on purpose: a browser whose session already ran out must still get its cookie removed.
    // Signing out also rotates the security stamp, so a copy of this cookie (and any other session of the account)
    // is refused by the server from now on; other devices sign in again.
    [HttpPost("logout"), AllowAnonymous]
    public async Task<IActionResult> Logout()
    {
        var user = await users.GetUserAsync(User);
        if (user is not null) await users.UpdateSecurityStampAsync(user);
        await signIn.SignOutAsync();
        return NoContent();
    }

    [HttpPost("forgot-password"), EnableRateLimiting(Policies.EmailRate)]
    public async Task<IActionResult> Forgot(EmailRequest request, CancellationToken ct)
    {
        if (await EmailAllowedAsync(request.Email, ct) is { } tooMany) return tooMany;
        var user = await users.FindByEmailAsync(request.Email);
        if (user is not null)
        {
            var token = Encode(await users.GeneratePasswordResetTokenAsync(user));
            await SendAsync(user.Email!, "Reset your password",
                $"{Link("reset-password")}#email={Uri.EscapeDataString(user.Email!)}&token={token}", ct);
        }
        return Accepted(new { message = "If that account exists, we sent a reset link." });
    }

    [HttpPost("reset-password"), EnableRateLimiting(Policies.AuthRate)]
    public async Task<IActionResult> Reset(ResetRequest request)
    {
        var user = await users.FindByEmailAsync(request.Email);
        var token = Decode(request.Token);
        if (user is null || token is null) return Problem(statusCode: 400, title: "This link is invalid or has expired.");

        var result = await users.ResetPasswordAsync(user, token, request.Password);
        if (result.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.InvalidToken)))
            return Problem(statusCode: 400, title: "This link is invalid or has expired."); // same answer as an unknown email
        if (!result.Succeeded) return Invalid(result);

        // The reset rotated the security stamp, so every existing session (and any other unused link) is now void.
        // Using the emailed link proves the address.
        user.EmailConfirmed = true;
        await users.UpdateAsync(user);
        await users.SetLockoutEndDateAsync(user, null);
        await users.ResetAccessFailedCountAsync(user);
        await accounts.EnsureRolesAsync(user);
        await SendAsync(user.Email!, "Your password was changed",
            $"The password of your ICPC-DevTree account was just reset. If this was not you, reset it again at {Link("forgot-password")} and contact an administrator.", ct: default);
        return NoContent();
    }

    [HttpPost("otp/start"), EnableRateLimiting(Policies.EmailRate)]
    public async Task<IActionResult> OtpStart(EmailRequest request, CancellationToken ct)
    {
        var provider = Provider(MojoAuthProvider.ProviderName);
        if (provider is null) return NotFound();
        if (await EmailAllowedAsync(request.Email, ct) is { } tooMany) return tooMany;

        var stateId = await provider.StartAsync(request.Email, ct);
        return stateId is null
            ? Problem(statusCode: 502, title: "Could not send the code. Use your password instead.")
            : Ok(new { stateId });
    }

    [HttpPost("otp/verify"), EnableRateLimiting(Policies.AuthRate)]
    public async Task<IActionResult> OtpVerify(OtpVerifyRequest request, CancellationToken ct)
    {
        var provider = Provider(MojoAuthProvider.ProviderName);
        if (provider is null) return NotFound();
        // A code has few digits: only a handful of guesses per sign-in attempt, however many addresses they come from.
        if (await LimitAsync(Rule.OtpVerify, UsageKey.Hashed(request.StateId), ct) is { } slow) return slow;

        var result = await provider.AuthenticateAsync(new AuthCredential(request.StateId, request.Code), ct);
        if (result.Status != AuthStatus.Success) return Problem(statusCode: 401, title: "Wrong or expired code.");

        await SignInAsync(await accounts.LinkVerifiedEmailAsync(result.Email!));
        return NoContent();
    }

    private async Task SignInAsync(User user)
    {
        await accounts.EnsureRolesAsync(user);
        // Persistent ("remember me") cookie; the start time lets the server end the session at an absolute limit.
        var properties = new AuthenticationProperties { IsPersistent = true };
        properties.Items[AuthSetup.SessionStartKey] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);
        await signIn.SignInAsync(user, properties);
    }

    private async Task SendConfirmationAsync(User user, CancellationToken ct)
    {
        var token = Encode(await users.GenerateEmailConfirmationTokenAsync(user));
        await SendAsync(user.Email!, "Confirm your ICPC-DevTree account",
            $"{Link("confirm-email")}#userId={user.Id}&token={token}", ct);
    }

    // A mail outage must not change the response (that would reveal which accounts exist).
    private async Task SendAsync(string to, string subject, string body, CancellationToken ct)
    {
        try { await email.SendAsync(to, subject, body, ct); }
        catch (Exception e) { logger.LogError(e, "Could not send '{Subject}'", subject); }
    }

    private string Link(string path) => $"{config["App:PublicUrl"]!.TrimEnd('/')}/{path}";

    // The secret goes after '#': browsers never send it to the server, a proxy or a Referer header, so it cannot reach a log.
    private void BurnHashTime(User user, string password) => users.PasswordHasher.HashPassword(user, password);

    private static string Encode(string token) => WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(token));

    private static string? Decode(string token)
    {
        try { return Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(token)); }
        catch (FormatException) { return null; }
    }

    private IActionResult Invalid(IdentityResult result)
    {
        foreach (var error in result.Errors) ModelState.AddModelError(error.Code, error.Description);
        return ValidationProblem(ModelState);
    }
}
