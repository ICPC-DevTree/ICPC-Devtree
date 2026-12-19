using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure;

public class EfTelegramStore(DevTreeDbContext db) : ITelegramStore
{
    private static LinkInfo Info(TelegramLink l) => new(l.UserId, l.ChatId, l.OptedOut, l.CurrentProblemId, l.LastSentAt);

    public async Task<LinkInfo?> GetByChatAsync(long chatId, CancellationToken ct) =>
        await db.TelegramLinks.AsNoTracking().Where(l => l.ChatId == chatId).Select(l => Info(l)).FirstOrDefaultAsync(ct);

    public async Task<LinkInfo?> GetByUserAsync(Guid userId, CancellationToken ct) =>
        await db.TelegramLinks.AsNoTracking().Where(l => l.UserId == userId).Select(l => Info(l)).FirstOrDefaultAsync(ct);

    // One chat per account and one account per chat: a new link replaces older ones.
    public async Task LinkAsync(Guid userId, long chatId, CancellationToken ct)
    {
        await db.TelegramLinks.Where(l => l.UserId == userId || l.ChatId == chatId).ExecuteDeleteAsync(ct);
        db.TelegramLinks.Add(new TelegramLink { UserId = userId, ChatId = chatId });
        await db.SaveChangesAsync(ct);
    }

    public Task UnlinkAsync(Guid userId, CancellationToken ct) =>
        db.TelegramLinks.Where(l => l.UserId == userId).ExecuteDeleteAsync(ct);

    public Task SetOptOutAsync(Guid userId, bool optedOut, CancellationToken ct) =>
        db.TelegramLinks.Where(l => l.UserId == userId).ExecuteUpdateAsync(s => s.SetProperty(l => l.OptedOut, optedOut), ct);

    public Task RecordSentAsync(Guid userId, int? problemId, DateTime at, CancellationToken ct) =>
        db.TelegramLinks.Where(l => l.UserId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.LastSentAt, at).SetProperty(l => l.CurrentProblemId, problemId), ct);

    public async Task<IReadOnlyList<LinkInfo>> GetDueAsync(DateTime dayStartUtc, int take, CancellationToken ct) =>
        await db.TelegramLinks.AsNoTracking()
            .Where(l => !l.OptedOut && (l.LastSentAt == null || l.LastSentAt < dayStartUtc))
            .OrderBy(l => l.LastSentAt).ThenBy(l => l.UserId)
            .Take(take)
            .Select(l => Info(l))
            .ToListAsync(ct);
}
