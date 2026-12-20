using System.Security.Cryptography;
using System.Text;
using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure;

// Invites are random 256-bit tokens. Only their SHA-256 hash is stored, so a copy of the database cannot be used to join
// a team. A token is bound to one team on the server (the client never says which team), works once, and expires on a
// server-side clock. It also stops working when the person who issued it can no longer invite to that team.
public class EfTeamInviteStore(DevTreeDbContext db, TimeProvider clock) : ITeamInviteStore
{
    private const int TokenBytes = 32;
    private const int TokenLength = 43;     // 32 bytes as base64url, no padding
    private const int MaxActivePerTeam = 10;

    public async Task<string> CreateAsync(int teamId, Guid issuerId, TimeSpan lifetime, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        // Housekeeping: forget invites that ran out a day ago.
        await db.TeamInvites.Where(i => i.TeamId == teamId && i.ExpiresAt < now.AddDays(-1)).ExecuteDeleteAsync(ct);
        if (await db.TeamInvites.CountAsync(i => i.TeamId == teamId && i.UsedAt == null && i.ExpiresAt > now, ct) >= MaxActivePerTeam)
            throw new TeamException("TooManyInvites", "This team has too many open invite links. Wait for them to be used or to expire.");

        var token = Base64Url(RandomNumberGenerator.GetBytes(TokenBytes));
        db.TeamInvites.Add(new TeamInvite
        {
            TokenHash = Hash(token),
            TeamId = teamId,
            CreatedById = issuerId,
            CreatedAt = now,
            ExpiresAt = now + lifetime,
        });
        await db.SaveChangesAsync(ct);
        return token;
    }

    public async Task<TeamInviteInfo?> FindUsableAsync(string token, CancellationToken ct)
    {
        if (!WellFormed(token)) return null;
        var hash = Hash(token);
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.TeamInvites.AsNoTracking()
            .Where(i => i.TokenHash == hash && i.UsedAt == null && i.ExpiresAt > now)
            .Where(i => db.TeamMembers.Any(m => m.TeamId == i.TeamId && m.UserId == i.CreatedById)
                        || i.Team.CoachId == i.CreatedById
                        || (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id
                            where r.Name == Role.Admin && ur.UserId == i.CreatedById select ur.UserId).Any())
            .Select(i => new TeamInviteInfo(i.TeamId, i.Team.CoachId))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<InviteeInfo?> GetInviteeAsync(Guid userId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new InviteeInfo(
                (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where r.Name == Role.Student && ur.UserId == u.Id select ur.UserId).Any(),
                u.CoachId,
                u.LockoutEnabled && u.LockoutEnd != null && u.LockoutEnd > now))
            .FirstOrDefaultAsync(ct);
    }

    public async Task<bool> RedeemAsync(string token, Guid userId, CancellationToken ct)
    {
        if (!WellFormed(token)) return false;
        var hash = Hash(token);
        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                var now = clock.GetUtcNow().UtcDateTime;
                var invite = await db.TeamInvites.AsNoTracking().Where(i => i.TokenHash == hash).Select(i => new { i.Id, i.TeamId }).FirstOrDefaultAsync(ct);
                if (invite is null) return false;

                // The single UPDATE is what makes the link work once: only one caller can flip UsedAt from null.
                var taken = await db.TeamInvites
                    .Where(i => i.Id == invite.Id && i.UsedAt == null && i.ExpiresAt > now)
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.UsedAt, (DateTime?)now).SetProperty(i => i.UsedById, (Guid?)userId), ct);
                if (taken != 1) return false;

                if (await db.TeamMembers.AnyAsync(m => m.UserId == userId, ct)) throw new TeamException("AlreadyInTeam", "You are already in a team. Leave it first.");
                if (await db.TeamMembers.CountAsync(m => m.TeamId == invite.TeamId, ct) >= TeamLogic.MaxSize)
                    throw new TeamException("TeamFull", $"A team can have at most {TeamLogic.MaxSize} members.");

                db.TeamMembers.Add(new TeamMember { TeamId = invite.TeamId, UserId = userId });
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return true;
            }
            catch
            {
                db.ChangeTracker.Clear();
                await tx.RollbackAsync(CancellationToken.None); // the invite stays unused when the join did not happen
                throw;
            }
        });
    }

    // Only the exact shape we issue is looked up: anything else is rejected before it reaches the database.
    private static bool WellFormed(string? token) =>
        token is { Length: TokenLength } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static byte[] Hash(string token) => SHA256.HashData(Encoding.ASCII.GetBytes(token));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
