using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure;
using DevTree.Infrastructure.Auth;
using DevTree.Infrastructure.Email;
using DevTree.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DevTree.Tests;

public class AuthHardeningTests
{
    private const string Good = "Orchard-Maple-7482!";

    private sealed class ListLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information; // what production would print
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel)) Messages.Add(formatter(state, exception) + exception);
        }
    }

    private sealed class RecordingSender(bool fail = false) : IEmailSender
    {
        public TaskCompletionSource<string> Sent { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task SendAsync(string to, string subject, string body, CancellationToken ct)
        {
            Sent.TrySetResult(body);
            return fail ? throw new InvalidOperationException("boom " + body) : Task.CompletedTask;
        }
    }

    private static (UserManager<User> Users, PasswordAuthProvider Provider) SetUp()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<Microsoft.AspNetCore.DataProtection.IDataProtectionProvider>(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddDbContext<DevTreeDbContext>(o => o.UseInMemoryDatabase(Guid.NewGuid().ToString()));
        services.AddIdentityCore<User>(o =>
            {
                o.Lockout.MaxFailedAccessAttempts = 5;
                o.Tokens.PasswordResetTokenProvider = PasswordResetTokenProviderOptions.ProviderName;
            })
            .AddRoles<Role>().AddEntityFrameworkStores<DevTreeDbContext>().AddDefaultTokenProviders()
            .AddTokenProvider<PasswordResetTokenProvider>(PasswordResetTokenProviderOptions.ProviderName)
            .AddPasswordValidator<DevTreePasswordValidator>();
        var provider = services.BuildServiceProvider();
        var users = provider.GetRequiredService<UserManager<User>>();
        return (users, new PasswordAuthProvider(users));
    }

    // legacyPassword: stored as a hash without the validators, like an account made before the new rules.
    private static async Task<User> AddUserAsync(UserManager<User> users, string email, string? password = Good, bool confirmed = true, string? legacyPassword = null)
    {
        var user = new User { UserName = email, Email = email, DisplayName = "T", EmailConfirmed = confirmed };
        if (legacyPassword is not null) user.PasswordHash = users.PasswordHasher.HashPassword(user, legacyPassword);
        var created = legacyPassword is not null || password is null ? await users.CreateAsync(user) : await users.CreateAsync(user, password);
        Assert.True(created.Succeeded);
        return user;
    }

    // ---------- passwords ----------

    [Theory]
    [InlineData("Password123!")]
    [InlineData("Qwerty123456!")]
    [InlineData("aaaaaaaaaa1A!")]
    [InlineData("abcdefghij")]
    public async Task Common_or_trivial_passwords_are_rejected(string password)
    {
        var result = await new DevTreePasswordValidator().ValidateAsync(null!, new User { Email = "who@example.com" }, password);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task A_password_containing_the_email_name_is_rejected_but_a_good_one_passes()
    {
        var user = new User { Email = "alexander@example.com" };
        var validator = new DevTreePasswordValidator();
        Assert.False((await validator.ValidateAsync(null!, user, "My-Alexander-2026!")).Succeeded);
        Assert.True((await validator.ValidateAsync(null!, user, Good)).Succeeded);
    }

    // ---------- sign-in ----------

    [Fact]
    public async Task Correct_password_signs_in_and_existing_accounts_are_untouched()
    {
        var (users, provider) = SetUp();
        // An existing account whose password the new rules would reject must still be able to sign in.
        await AddUserAsync(users, "old@example.com", legacyPassword: "Password123!");
        var result = await provider.AuthenticateAsync(new AuthCredential("old@example.com", "Password123!"), default);
        Assert.Equal(AuthStatus.Success, result.Status);
    }

    [Fact]
    public async Task Unknown_email_and_wrong_password_give_the_same_answer()
    {
        var (users, provider) = SetUp();
        await AddUserAsync(users, "a@example.com");
        var unknown = await provider.AuthenticateAsync(new AuthCredential("nobody@example.com", Good), default);
        var wrong = await provider.AuthenticateAsync(new AuthCredential("a@example.com", "Wrong-Pass-123!"), default);
        Assert.Equal(unknown, wrong);
        Assert.Equal(AuthStatus.InvalidCredentials, unknown.Status);
    }

    [Fact]
    public async Task Account_without_a_password_cannot_sign_in_with_one()
    {
        var (users, provider) = SetUp();
        await AddUserAsync(users, "otp@example.com", password: null);
        var result = await provider.AuthenticateAsync(new AuthCredential("otp@example.com", Good), default);
        Assert.Equal(AuthStatus.InvalidCredentials, result.Status);
    }

    [Fact]
    public async Task Five_wrong_passwords_lock_the_account_even_for_the_right_password()
    {
        var (users, provider) = SetUp();
        await AddUserAsync(users, "lock@example.com");
        for (var i = 0; i < 5; i++)
            await provider.AuthenticateAsync(new AuthCredential("lock@example.com", "Wrong-Pass-123!"), default);

        var result = await provider.AuthenticateAsync(new AuthCredential("lock@example.com", Good), default);
        Assert.Equal(AuthStatus.InvalidCredentials, result.Status);
    }

    // ---------- tokens ----------

    [Fact]
    public async Task Reset_and_confirmation_tokens_are_not_interchangeable()
    {
        var (users, _) = SetUp();
        var user = await AddUserAsync(users, "t@example.com", confirmed: false);

        var reset = await users.GeneratePasswordResetTokenAsync(user);
        var confirm = await users.GenerateEmailConfirmationTokenAsync(user);

        Assert.False((await users.ConfirmEmailAsync(user, reset)).Succeeded);
        Assert.False((await users.ResetPasswordAsync(user, confirm, "Another-Pass-9371!")).Succeeded);
        Assert.True((await users.ResetPasswordAsync(user, reset, "Another-Pass-9371!")).Succeeded);
    }

    [Fact]
    public async Task A_reset_token_works_once_and_a_reset_voids_existing_sessions()
    {
        var (users, _) = SetUp();
        var user = await AddUserAsync(users, "s@example.com");
        var stamp = await users.GetSecurityStampAsync(user);
        var token = await users.GeneratePasswordResetTokenAsync(user);

        Assert.True((await users.ResetPasswordAsync(user, token, "Another-Pass-9371!")).Succeeded);
        Assert.NotEqual(stamp, await users.GetSecurityStampAsync(user));
        Assert.False((await users.ResetPasswordAsync(user, token, "Third-Pass-5513!")).Succeeded);
    }

    // ---------- email ----------

    [Fact]
    public void Smtp_messages_use_the_configured_team_name_or_the_default()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:From"] = "noreply@example.com",
        }).Build();

        using var message = SmtpEmailSender.CreateMessage(config, "student@example.com", "Confirm your email", "link");

        Assert.Equal("DevTree Team", message.From!.DisplayName);
        Assert.Equal("noreply@example.com", message.From.Address);
    }

    [Fact]
    public void Smtp_sender_name_can_be_overridden_by_configuration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:From"] = "noreply@example.com",
            ["Smtp:FromName"] = "DevTree Team",
        }).Build();

        using var message = SmtpEmailSender.CreateMessage(config, "student@example.com", "Confirm your email", "link");

        Assert.Equal("DevTree Team", message.From!.DisplayName);
    }

    [Fact]
    public async Task The_development_log_sender_never_prints_the_message_body_at_normal_levels()
    {
        var logger = new ListLogger<LogEmailSender>();
        await new LogEmailSender(logger).SendAsync("to@example.com", "Reset your password", "https://x/reset#token=SECRET-TOKEN", default);
        Assert.Contains(logger.Messages, m => m.Contains("to@example.com"));
        Assert.DoesNotContain(logger.Messages, m => m.Contains("SECRET-TOKEN"));
    }

    [Fact]
    public async Task The_unconfigured_sender_sends_and_logs_nothing_secret()
    {
        var logger = new ListLogger<UnconfiguredEmailSender>();
        await new UnconfiguredEmailSender(logger).SendAsync("to@example.com", "Confirm", "link#token=SECRET-TOKEN", default);
        Assert.DoesNotContain(logger.Messages, m => m.Contains("SECRET-TOKEN"));
    }

    [Fact]
    public async Task The_background_sender_delivers_without_waiting_and_does_not_log_failures_with_the_message()
    {
        var ok = new RecordingSender();
        var good = new BackgroundEmailSender(ok, new ListLogger<BackgroundEmailSender>());
        await good.StartAsync(default);
        await good.SendAsync("a@example.com", "S", "body", default);
        Assert.Equal("body", await ok.Sent.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        await good.StopAsync(default);

        var failing = new RecordingSender(fail: true);
        var logger = new ListLogger<BackgroundEmailSender>();
        var bad = new BackgroundEmailSender(failing, logger);
        await bad.StartAsync(default);
        await bad.SendAsync("a@example.com", "S", "link#token=SECRET-TOKEN", default);
        await failing.Sent.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (var i = 0; i < 50 && logger.Messages.Count == 0; i++) await Task.Delay(50);
        await bad.StopAsync(default);

        Assert.NotEmpty(logger.Messages);
        Assert.DoesNotContain(logger.Messages, m => m.Contains("SECRET-TOKEN"));
    }

    // ---------- database connection ----------

    [Fact]
    public void Production_connection_strings_always_verify_the_server_certificate()
    {
        var hardened = DependencyInjection.HardenConnectionString(
            "Server=db;Database=D;User Id=u;Password=p;Encrypt=False;TrustServerCertificate=True;MultipleActiveResultSets=True");
        var parsed = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(hardened);
        Assert.False(parsed.TrustServerCertificate);
        Assert.Equal(Microsoft.Data.SqlClient.SqlConnectionEncryptOption.Mandatory, parsed.Encrypt);
        Assert.True(parsed.MultipleActiveResultSets); // other settings are kept
        Assert.Equal("db", parsed.DataSource);
    }
}
