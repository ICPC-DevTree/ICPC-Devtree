using System.Text.Json.Serialization;

namespace DevTree.Application;

public record TelegramOptions(bool Enabled, string BotUsername, int DailyHourUtc, TimeSpan HintDelay, TimeSpan SolutionDelay);

public record TelegramUpdate([property: JsonPropertyName("message")] TelegramMessage? Message);
public record TelegramMessage(
    [property: JsonPropertyName("chat")] TelegramChat? Chat,
    [property: JsonPropertyName("text")] string? Text);
public record TelegramChat(
    [property: JsonPropertyName("id")] long Id,
    [property: JsonPropertyName("type")] string? Type);

public record LinkInfo(Guid UserId, long ChatId, bool OptedOut, int? CurrentProblemId, DateTime? LastSentAt);

public class TelegramApiException(int status, string message) : Exception(message)
{
    public int Status => status; // 0 = network failure
}

public interface ITelegramClient
{
    Task SendMessageAsync(long chatId, string text, CancellationToken ct);
    Task SetWebhookAsync(string url, string secret, CancellationToken ct);
}

// One-time codes that tie a Telegram chat to a signed-in website user.
public interface ILinkCodes
{
    string Create(Guid userId);
    Guid? Consume(string code); // null if unknown, used already or expired
}

public interface ITelegramStore
{
    Task<LinkInfo?> GetByChatAsync(long chatId, CancellationToken ct);
    Task<LinkInfo?> GetByUserAsync(Guid userId, CancellationToken ct);
    Task LinkAsync(Guid userId, long chatId, CancellationToken ct);
    Task UnlinkAsync(Guid userId, CancellationToken ct);
    Task SetOptOutAsync(Guid userId, bool optedOut, CancellationToken ct);
    Task RecordSentAsync(Guid userId, int? problemId, DateTime at, CancellationToken ct);
    Task<IReadOnlyList<LinkInfo>> GetDueAsync(DateTime dayStartUtc, int take, CancellationToken ct);
}

public class TelegramBot(
    ITelegramStore store, ITelegramClient client, ILinkCodes codes, IProblemStore problems,
    ISubmissionStore submissions, TelegramOptions options, TimeProvider clock)
{
    private const int MaxText = 3500; // Telegram's limit is 4096

    private const string Help =
        "Commands:\n/today - show today's problem again\n/hint - topics of today's problem\n/solution - the editorial\n/stop - pause daily problems\n/resume - turn them back on";

    public async Task HandleAsync(TelegramUpdate update, CancellationToken ct)
    {
        // Private chats only: a group must not be able to link or read someone's account.
        if (update.Message is not { Chat: { Type: "private" } chat, Text: { } raw } || string.IsNullOrWhiteSpace(raw)) return;

        var parts = raw.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var command = parts[0].StartsWith('/') ? parts[0].Split('@')[0].ToLowerInvariant() : "";
        var argument = parts.Length > 1 ? parts[1] : "";

        if (command == "/start" && argument.Length > 0)
        {
            var userId = codes.Consume(argument.ToUpperInvariant());
            if (userId is null)
            {
                await Reply(chat.Id, "That code is invalid or has expired. Create a new one on the Telegram page of the website.", ct);
                return;
            }
            await store.LinkAsync(userId.Value, chat.Id, ct);
            await Reply(chat.Id, $"Linked! You will get one problem a day, matched to your level.\n\n{Help}", ct);
            return;
        }

        var link = await store.GetByChatAsync(chat.Id, ct);
        if (link is null)
        {
            await Reply(chat.Id, "This chat is not linked yet. Open the Telegram page on the website, press \"Link Telegram\", and use the button or send me the code with /start CODE.", ct);
            return;
        }

        switch (command)
        {
            case "/today": await Today(link, ct); break;
            case "/hint": await Hint(link, ct); break;
            case "/solution": await Solution(link, ct); break;
            case "/stop":
                await store.SetOptOutAsync(link.UserId, true, ct);
                await Reply(chat.Id, "Daily problems are paused. Send /resume to start again.", ct);
                break;
            case "/resume":
                await store.SetOptOutAsync(link.UserId, false, ct);
                await Reply(chat.Id, "Daily problems are back on.", ct);
                break;
            default: await Reply(chat.Id, Help, ct); break;
        }
    }

    // Picks an unsolved Codeforces problem near the user's level, preferring weak topics.
    public async Task SendDailyAsync(LinkInfo link, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var summary = ProgressCalculator.Summarize(await submissions.GetRowsAsync(link.UserId, ct), now, 0);
        var target = summary.TargetRating;

        IReadOnlyList<ProblemItem> candidates = [];
        foreach (var (low, high) in new[] { (target - 100, target + 200), (target - 500, target + 500), (0, 3500) })
        {
            candidates = (await submissions.GetUnsolvedAsync(link.UserId, low, high, ct)).Where(p => p.Id != link.CurrentProblemId).ToList();
            if (candidates.Count > 0) break;
        }

        var ranked = ProgressCalculator.Recommend(candidates, summary, 20);
        if (ranked.Count == 0)
        {
            await Reply(link.ChatId, "No problem for today: the problem library has nothing for you yet. Ask an admin to import the Codeforces problem set.", ct);
            await store.RecordSentAsync(link.UserId, null, now, ct);
            return;
        }

        // Stable per user and day, different between days.
        var day = (int)(now.Date - DateTime.UnixEpoch).TotalDays;
        var problem = ranked[(int)((BitConverter.ToUInt32(link.UserId.ToByteArray(), 0) + (uint)day) % (uint)ranked.Count)];

        await Reply(link.ChatId, Describe(problem, "Daily problem") + $"\n\nTry it on your own first. /hint {After(options.HintDelay)}, /solution {After(options.SolutionDelay)}. /stop pauses these messages.", ct);
        await store.RecordSentAsync(link.UserId, problem.Id, now, ct);
    }

    private async Task Today(LinkInfo link, CancellationToken ct)
    {
        if (await CurrentProblem(link, ct) is { } p) await Reply(link.ChatId, Describe(p, "Today's problem"), ct);
    }

    private async Task Hint(LinkInfo link, CancellationToken ct)
    {
        if (await CurrentProblem(link, ct) is not { } p) return;
        if (Locked(link, options.HintDelay) is { } wait)
        {
            await Reply(link.ChatId, $"The hint unlocks in {wait} min. Give the problem a real try first.", ct);
            return;
        }
        var topics = p.Tags.Count > 0 ? string.Join(", ", p.Tags) : "no topics listed";
        await Reply(link.ChatId, $"Topics: {topics}.\nRating: {p.Rating?.ToString() ?? "unknown"}.\nThink about which of these ideas fits the constraints.", ct);
    }

    private async Task Solution(LinkInfo link, CancellationToken ct)
    {
        if (await CurrentProblem(link, ct) is not { } p) return;
        // Whatever the settings say, the solution never opens before the hint does.
        if (Locked(link, options.SolutionDelay < options.HintDelay ? options.HintDelay : options.SolutionDelay) is { } wait)
        {
            await Reply(link.ChatId, $"The solution unlocks in {wait} min. Try the /hint first.", ct);
            return;
        }
        var editorial = (await problems.GetEditorialsAsync(p.Id, ct)).FirstOrDefault();
        if (editorial is null)
        {
            await Reply(link.ChatId, "There is no editorial for this problem yet. Ask your coach, or read the discussion on Codeforces.", ct);
            return;
        }
        var text = editorial.Markdown.Length > MaxText ? editorial.Markdown[..MaxText] + "\n(shortened, see the website for the full text)" : editorial.Markdown;
        await Reply(link.ChatId, $"Editorial for {p.Title}:\n\n{text}", ct);
    }

    private async Task<ProblemItem?> CurrentProblem(LinkInfo link, CancellationToken ct)
    {
        var problem = link.CurrentProblemId is { } id ? await problems.GetAsync(id, ct) : null;
        if (problem is null) await Reply(link.ChatId, "You have no problem yet. Your first one arrives soon.", ct);
        return problem;
    }

    // Minutes left until unlocked, or null when it is open.
    private int? Locked(LinkInfo link, TimeSpan delay)
    {
        var left = (link.LastSentAt ?? clock.GetUtcNow().UtcDateTime) + delay - clock.GetUtcNow().UtcDateTime;
        return left > TimeSpan.Zero ? (int)Math.Ceiling(left.TotalMinutes) : null;
    }

    private static string Describe(ProblemItem p, string heading) =>
        $"{heading}\n\n{p.Title}\nRating: {p.Rating?.ToString() ?? "unrated"}\n{p.StatementUrl}";

    private static string After(TimeSpan delay) => delay <= TimeSpan.Zero ? "works right away" : $"unlock after {(int)delay.TotalMinutes} min";

    // Plain text only: nothing a user or editor wrote is ever interpreted as formatting.
    private Task Reply(long chatId, string text, CancellationToken ct) => client.SendMessageAsync(chatId, text, ct);
}
