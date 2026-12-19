using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using DevTree.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Telegram;

public class LinkCodes(TimeProvider clock) : ILinkCodes
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // no 0/O/1/I
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private readonly ConcurrentDictionary<string, (Guid User, DateTime Expires)> _codes = new();

    public string Create(Guid userId)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var (code, entry) in _codes)
            if (entry.Expires <= now || entry.User == userId) _codes.TryRemove(code, out _);

        string created;
        do created = new string(Enumerable.Range(0, 8).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]).ToArray());
        while (!_codes.TryAdd(created, (userId, now + Lifetime)));
        return created;
    }

    public Guid? Consume(string code) =>
        _codes.TryRemove(code, out var entry) && entry.Expires > clock.GetUtcNow().UtcDateTime ? entry.User : null;
}

public class TelegramClient(HttpClient http, ILogger<TelegramClient> logger) : ITelegramClient
{
    public Task SendMessageAsync(long chatId, string text, CancellationToken ct) =>
        PostAsync("sendMessage", new Dictionary<string, object> { ["chat_id"] = chatId, ["text"] = text }, ct);

    public Task SetWebhookAsync(string url, string secret, CancellationToken ct) =>
        PostAsync("setWebhook", new Dictionary<string, object> { ["url"] = url, ["secret_token"] = secret, ["allowed_updates"] = new[] { "message" } }, ct);

    // Dictionaries keep the snake_case keys Telegram expects (the default serializer would camelCase them).
    private async Task PostAsync(string method, Dictionary<string, object> body, CancellationToken ct)
    {
        try
        {
            using var response = await http.PostAsJsonAsync(method, body, ct);
            if (!response.IsSuccessStatusCode) throw new TelegramApiException((int)response.StatusCode, $"Telegram {method} returned {(int)response.StatusCode}.");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            // The URL contains the bot token, so it is never logged or put in a message.
            logger.LogWarning("Telegram {Method} failed: {Type}", method, e.GetType().Name);
            throw new TelegramApiException(0, $"Telegram {method} failed.");
        }
    }
}

// Used when the bot is switched off, so the rest of the app still builds.
public class DisabledTelegramClient : ITelegramClient
{
    public Task SendMessageAsync(long chatId, string text, CancellationToken ct) => throw new InvalidOperationException("Telegram is disabled.");
    public Task SetWebhookAsync(string url, string secret, CancellationToken ct) => throw new InvalidOperationException("Telegram is disabled.");
}

public class TelegramScheduler(
    IServiceScopeFactory scopes, TelegramOptions options, TimeProvider clock, IConfiguration config, ILogger<TelegramScheduler> logger) : BackgroundService
{
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);
    private readonly Dictionary<Guid, DateTime> _retryAt = [];

    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        if (!options.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Telegram:TickSeconds", 60), 1, 3600)));
        while (await timer.WaitForNextTickAsync(stopping))
        {
            try { await RunOnceAsync(stopping); }
            catch (Exception e) when (!stopping.IsCancellationRequested) { logger.LogWarning(e, "Telegram scheduler tick failed"); }
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (now.Hour < options.DailyHourUtc) return;

        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<ITelegramStore>();
        var bot = scope.ServiceProvider.GetRequiredService<TelegramBot>();

        foreach (var link in await store.GetDueAsync(now.Date, 50, ct))
        {
            if (_retryAt.TryGetValue(link.UserId, out var next) && next > now) continue;
            // The list is a snapshot: the user may have sent /stop or been sent today's problem since.
            var fresh = await store.GetByUserAsync(link.UserId, ct);
            if (fresh is null || fresh.OptedOut || fresh.LastSentAt >= now.Date) continue;
            try
            {
                await bot.SendDailyAsync(fresh, ct);
                _retryAt.Remove(link.UserId);
            }
            catch (TelegramApiException e) when (e.Status is 400 or 403)
            {
                // The user blocked the bot or deleted the chat: stop trying.
                await store.UnlinkAsync(link.UserId, ct);
                logger.LogInformation("Unlinked a chat after Telegram status {Status}", e.Status);
            }
            catch (TelegramApiException e)
            {
                _retryAt[link.UserId] = now + RetryAfter;
                logger.LogWarning("Daily send failed (status {Status}); retrying later", e.Status);
            }
            await Task.Delay(50, ct); // stay far below Telegram's 30 messages per second
        }
    }
}

public class TelegramWebhookSetup(ITelegramClient client, TelegramOptions options, IConfiguration config, ILogger<TelegramWebhookSetup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        var publicUrl = config["App:PublicUrl"]?.TrimEnd('/');
        if (!options.Enabled || publicUrl is null) return;
        if (!publicUrl.StartsWith("https://", StringComparison.Ordinal))
        {
            logger.LogWarning("Telegram needs a public HTTPS address; App:PublicUrl is not HTTPS, so the webhook was not registered.");
            return;
        }
        try
        {
            await client.SetWebhookAsync($"{publicUrl}/api/telegram/webhook", config["Telegram:WebhookSecret"]!, stopping);
            logger.LogInformation("Telegram webhook registered.");
        }
        catch (Exception e) when (!stopping.IsCancellationRequested)
        {
            logger.LogError("Could not register the Telegram webhook: {Message}", e.Message);
        }
    }
}

public static class TelegramRegistration
{
    public static IServiceCollection AddDevTreeTelegram(this IServiceCollection services, IConfiguration config)
    {
        var enabled = config.GetValue<bool>("Telegram:Enabled");
        var options = new TelegramOptions(
            enabled,
            config["Telegram:BotUsername"] ?? "",
            Math.Clamp(config.GetValue("Telegram:DailyHourUtc", 6), 0, 23),
            TimeSpan.FromMinutes(Math.Clamp(config.GetValue("Telegram:HintDelayMinutes", 15), 0, 1440)),
            TimeSpan.FromMinutes(Math.Clamp(config.GetValue("Telegram:SolutionDelayMinutes", 60), 0, 1440)));
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ILinkCodes, LinkCodes>();
        services.AddScoped<TelegramBot>();

        if (!enabled)
        {
            services.AddSingleton<ITelegramClient, DisabledTelegramClient>();
            return services;
        }

        var token = Require(config, "Telegram:BotToken");
        Require(config, "Telegram:BotUsername");
        var secret = Require(config, "Telegram:WebhookSecret");
        // Telegram only accepts A-Z a-z 0-9 _ - in the secret, up to 256 characters.
        if (secret.Length < 16 || secret.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '_' or '-')))
            throw new InvalidOperationException("Telegram:WebhookSecret must be 16+ characters of letters, digits, _ or -.");

        var baseUrl = (config["Telegram:BaseUrl"] ?? "https://api.telegram.org").TrimEnd('/');
        services.AddHttpClient<ITelegramClient, TelegramClient>(http =>
        {
            http.BaseAddress = new Uri($"{baseUrl}/bot{token}/");
            http.Timeout = TimeSpan.FromSeconds(15);
        }).RemoveAllLoggers(); // request logs would contain the token in the URL

        services.AddHostedService<TelegramScheduler>();
        services.AddHostedService<TelegramWebhookSetup>();
        return services;
    }

    private static string Require(IConfiguration config, string key) =>
        config[key] is { Length: > 0 } v ? v : throw new InvalidOperationException($"Missing setting '{key}' (Telegram is enabled).");
}
