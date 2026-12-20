using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure;

public class EfTeamStore(DevTreeDbContext db) : ITeamStore
{
    public async Task<TeamRecord?> GetByUserAsync(Guid userId, CancellationToken ct)
    {
        var teamId = await db.TeamMembers.Where(m => m.UserId == userId).Select(m => (int?)m.TeamId).FirstOrDefaultAsync(ct);
        return teamId is null ? null : await GetAsync(teamId.Value, ct);
    }

    public async Task<TeamRecord?> GetAsync(int teamId, CancellationToken ct)
    {
        var team = await db.Teams.AsNoTracking().Where(t => t.Id == teamId).Select(t => new { t.Id, t.Name }).FirstOrDefaultAsync(ct);
        if (team is null) return null;
        var members = await db.TeamMembers.AsNoTracking()
            .Where(m => m.TeamId == teamId)
            .OrderBy(m => m.JoinedAt).ThenBy(m => m.UserId)
            .Select(m => new MemberRef(m.UserId, m.User.DisplayName, m.User.CodeforcesVerified ? m.User.CodeforcesHandle : null))
            .ToListAsync(ct);
        return new TeamRecord(team.Id, team.Name, members);
    }

    public async Task<int> CreateAsync(Guid userId, string name, CancellationToken ct)
    {
        var team = new Team { Name = name, CreatedById = userId };
        team.Members.Add(new TeamMember { UserId = userId });
        db.Teams.Add(team);
        await db.SaveChangesAsync(ct);
        return team.Id;
    }

    public async Task AddMemberAsync(int teamId, Guid userId, CancellationToken ct)
    {
        db.TeamMembers.Add(new TeamMember { TeamId = teamId, UserId = userId });
        await db.SaveChangesAsync(ct);
    }

    public Task RemoveMemberAsync(int teamId, Guid userId, CancellationToken ct) =>
        db.TeamMembers.Where(m => m.TeamId == teamId && m.UserId == userId).ExecuteDeleteAsync(ct);

    public Task DeleteAsync(int teamId, CancellationToken ct) =>
        db.Teams.Where(t => t.Id == teamId).ExecuteDeleteAsync(ct);

    // Only students who proved their handle, who are in no team, and who follow the same coach as the person asking
    // (or, like them, follow none). Names and handles of other groups are never offered.
    public async Task<IReadOnlyList<MemberRef>> GetFreeCandidatesAsync(Guid forUserId, int take, CancellationToken ct)
    {
        var coachId = await db.Users.AsNoTracking().Where(u => u.Id == forUserId).Select(u => u.CoachId).FirstOrDefaultAsync(ct);
        return await db.Users.AsNoTracking()
            .Where(u => u.Id != forUserId && u.CodeforcesVerified && u.CodeforcesHandle != null && u.CoachId == coachId
                && (from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where r.Name == Role.Student && ur.UserId == u.Id select ur.UserId).Any()
                && !db.TeamMembers.Any(m => m.UserId == u.Id))
            .OrderBy(u => u.DisplayName)
            .Take(take)
            .Select(u => new MemberRef(u.Id, u.DisplayName, u.CodeforcesHandle))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>>> GetStrengthsAsync(
        IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var ids = userIds.ToList();
        var rows = await db.Submissions.AsNoTracking()
            // Real solves only: hand-marked solves and contest runs never count towards what a team looks like.
            .Where(s => ids.Contains(s.UserId) && s.Verdict == Verdict.Accepted && s.ContestId == null && s.Language != EfSubmissionStore.ManualLanguage)
            .SelectMany(s => s.Problem.Tags.Select(t => new { s.UserId, s.ProblemId, Tag = t.Name }))
            .Distinct()
            .ToListAsync(ct);

        return rows.GroupBy(r => r.UserId).ToDictionary(
            g => g.Key,
            g => (IReadOnlyDictionary<string, int>)g.GroupBy(r => r.Tag).ToDictionary(x => x.Key, x => x.Count()));
    }
}
