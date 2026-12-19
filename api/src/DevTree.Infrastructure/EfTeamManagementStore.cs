using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure;

public class EfTeamManagementStore(DevTreeDbContext db) : ITeamManagementStore
{
    private async Task<Dictionary<Guid, string>> CoachNamesAsync(IEnumerable<Guid> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.Users.AsNoTracking().Where(u => list.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.DisplayName, ct);
    }

    private async Task<Dictionary<int, string>> VirtualNamesAsync(IEnumerable<int> ids, CancellationToken ct)
    {
        var list = ids.Distinct().ToList();
        return await db.VirtualCoaches.AsNoTracking().Where(v => list.Contains(v.Id)).ToDictionaryAsync(v => v.Id, v => v.Name, ct);
    }

    private static CoachRef? Ref(Guid? userId, int? virtualId, IReadOnlyDictionary<Guid, string> users, IReadOnlyDictionary<int, string> virtuals) =>
        userId is { } u ? new CoachRef("user", u.ToString(), users.GetValueOrDefault(u, "(removed coach)"))
        : virtualId is { } v ? new CoachRef("virtual", v.ToString(), virtuals.GetValueOrDefault(v, "(removed coach)"))
        : null;

    public async Task<IReadOnlyList<ManagedTeamSummary>> ListTeamsAsync(Guid? coachUserId, CancellationToken ct)
    {
        var rows = await db.Teams.AsNoTracking().Where(t => coachUserId == null || t.CoachId == coachUserId)
            .OrderBy(t => t.Name).Take(500)
            .Select(t => new { t.Id, t.Name, t.Institution, t.CoachId, t.VirtualCoachId, t.CreatedAt, Count = t.Members.Count }).ToListAsync(ct);
        var users = await CoachNamesAsync(rows.Where(r => r.CoachId != null).Select(r => r.CoachId!.Value), ct);
        var virtuals = await VirtualNamesAsync(rows.Where(r => r.VirtualCoachId != null).Select(r => r.VirtualCoachId!.Value), ct);
        return rows.Select(r => new ManagedTeamSummary(r.Id, r.Name, r.Institution, r.Count, Ref(r.CoachId, r.VirtualCoachId, users, virtuals), r.CreatedAt)).ToList();
    }

    public async Task<ManagedTeam?> GetTeamAsync(int teamId, bool includeEmail, CancellationToken ct)
    {
        var t = await db.Teams.AsNoTracking().Where(x => x.Id == teamId)
            .Select(x => new { x.Id, x.Name, x.Institution, x.CreatedAt, x.CoachId, x.VirtualCoachId }).FirstOrDefaultAsync(ct);
        if (t is null) return null;
        var members = await db.TeamMembers.AsNoTracking().Where(m => m.TeamId == teamId).OrderBy(m => m.JoinedAt).ThenBy(m => m.UserId)
            .Select(m => new { m.UserId, m.User.DisplayName, m.User.CodeforcesHandle, m.User.Email }).ToListAsync(ct);
        var users = await CoachNamesAsync(t.CoachId is { } c ? [c] : [], ct);
        var virtuals = await VirtualNamesAsync(t.VirtualCoachId is { } v ? [v] : [], ct);
        return new ManagedTeam(t.Id, t.Name, t.Institution, t.CreatedAt, Ref(t.CoachId, t.VirtualCoachId, users, virtuals), TeamLogic.MinSize, TeamLogic.MaxSize,
            members.Select((m, i) => new ManagedMember(m.UserId, m.DisplayName, m.CodeforcesHandle, includeEmail ? m.Email : null, i == 0)).ToList());
    }

    public Task<Guid?> GetTeamCoachUserIdAsync(int teamId, CancellationToken ct) =>
        db.Teams.AsNoTracking().Where(t => t.Id == teamId).Select(t => t.CoachId).FirstOrDefaultAsync(ct);

    public Task<bool> TeamExistsAsync(int teamId, CancellationToken ct) => db.Teams.AnyAsync(t => t.Id == teamId, ct);

    public async Task<int> CreateTeamAsync(string name, string? institution, Guid? coachUserId, int? virtualCoachId, Guid createdBy, CancellationToken ct)
    {
        var team = new Team { Name = name, Institution = institution, CoachId = coachUserId, VirtualCoachId = virtualCoachId, CreatedById = createdBy };
        db.Teams.Add(team);
        await db.SaveChangesAsync(ct);
        return team.Id;
    }

    public Task UpdateTeamAsync(int teamId, string name, string? institution, CancellationToken ct) =>
        db.Teams.Where(t => t.Id == teamId).ExecuteUpdateAsync(u => u.SetProperty(t => t.Name, name).SetProperty(t => t.Institution, institution), ct);

    public Task SetCoachAsync(int teamId, Guid? coachUserId, int? virtualCoachId, CancellationToken ct) =>
        db.Teams.Where(t => t.Id == teamId).ExecuteUpdateAsync(u => u.SetProperty(t => t.CoachId, coachUserId).SetProperty(t => t.VirtualCoachId, virtualCoachId), ct);

    public Task<int> CountMembersAsync(int teamId, CancellationToken ct) => db.TeamMembers.CountAsync(m => m.TeamId == teamId, ct);
    public Task<bool> IsInAnyTeamAsync(Guid userId, CancellationToken ct) => db.TeamMembers.AnyAsync(m => m.UserId == userId, ct);
    public Task<bool> IsCoachOfStudentAsync(Guid coachUserId, Guid studentId, CancellationToken ct) => db.Users.AnyAsync(u => u.Id == studentId && u.CoachId == coachUserId, ct);

    private IQueryable<Guid> UsersInRole(string role) =>
        from ur in db.UserRoles join r in db.Roles on ur.RoleId equals r.Id where r.Name == role select ur.UserId;

    public Task<bool> IsStudentAsync(Guid userId, CancellationToken ct) => UsersInRole(Role.Student).AnyAsync(id => id == userId, ct);
    public Task<bool> IsCoachAsync(Guid userId, CancellationToken ct) => UsersInRole(Role.Coach).AnyAsync(id => id == userId, ct);

    public async Task<IReadOnlyList<FreeStudent>> GetFreeStudentsAsync(Guid? coachUserId, string? search, bool includeEmail, int take, CancellationToken ct)
    {
        var q = db.Users.AsNoTracking()
            .Where(u => UsersInRole(Role.Student).Contains(u.Id) && !db.TeamMembers.Any(m => m.UserId == u.Id))
            .Where(u => coachUserId == null || u.CoachId == coachUserId);
        if (!string.IsNullOrEmpty(search))
            q = q.Where(u => u.DisplayName.Contains(search) || (u.CodeforcesHandle != null && u.CodeforcesHandle.Contains(search)) || (includeEmail && u.Email != null && u.Email.Contains(search)));
        return await q.OrderBy(u => u.DisplayName).Take(take)
            .Select(u => new FreeStudent(u.Id, u.DisplayName, u.CodeforcesHandle, includeEmail ? u.Email : null)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<StudentLink>> ListStudentsAsync(string? search, int take, CancellationToken ct)
    {
        var q = db.Users.AsNoTracking().Where(u => UsersInRole(Role.Student).Contains(u.Id));
        if (!string.IsNullOrEmpty(search))
            q = q.Where(u => u.DisplayName.Contains(search) || (u.Email != null && u.Email.Contains(search)) || (u.CodeforcesHandle != null && u.CodeforcesHandle.Contains(search)));
        var rows = await q.OrderBy(u => u.DisplayName).Take(take).Select(u => new { u.Id, u.DisplayName, u.CodeforcesHandle, u.Email, u.CoachId }).ToListAsync(ct);
        var names = await CoachNamesAsync(rows.Where(r => r.CoachId != null).Select(r => r.CoachId!.Value), ct);
        return rows.Select(r => new StudentLink(r.Id, r.DisplayName, r.CodeforcesHandle, r.Email ?? "", r.CoachId, r.CoachId is { } c ? names.GetValueOrDefault(c) : null)).ToList();
    }

    public async Task<bool> SetStudentCoachAsync(Guid studentId, Guid? coachId, CancellationToken ct)
    {
        if (!await IsStudentAsync(studentId, ct)) return false;
        await db.Users.Where(u => u.Id == studentId).ExecuteUpdateAsync(u => u.SetProperty(x => x.CoachId, coachId), ct);
        return true;
    }

    public async Task<string?> GetTeamCoachNameAsync(int teamId, CancellationToken ct)
    {
        var t = await db.Teams.AsNoTracking().Where(x => x.Id == teamId).Select(x => new { x.CoachId, x.VirtualCoachId }).FirstOrDefaultAsync(ct);
        if (t?.CoachId is { } u) return await db.Users.AsNoTracking().Where(x => x.Id == u).Select(x => x.DisplayName).FirstOrDefaultAsync(ct);
        if (t?.VirtualCoachId is { } v) return await db.VirtualCoaches.AsNoTracking().Where(x => x.Id == v).Select(x => x.Name).FirstOrDefaultAsync(ct);
        return null;
    }

    public async Task<IReadOnlyList<CoachListItem>> ListCoachesAsync(CancellationToken ct)
    {
        var coaches = await db.Users.AsNoTracking().Where(u => UsersInRole(Role.Coach).Contains(u.Id)).OrderBy(u => u.DisplayName)
            .Select(u => new { u.Id, u.DisplayName, u.Email }).ToListAsync(ct);
        var teamCounts = await db.Teams.AsNoTracking().Where(t => t.CoachId != null).GroupBy(t => t.CoachId!.Value).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var studentCounts = await db.Users.AsNoTracking().Where(u => u.CoachId != null).GroupBy(u => u.CoachId!.Value).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);
        var virtuals = await db.VirtualCoaches.AsNoTracking().OrderBy(v => v.Name).ToListAsync(ct);
        var virtualCounts = await db.Teams.AsNoTracking().Where(t => t.VirtualCoachId != null).GroupBy(t => t.VirtualCoachId!.Value).Select(g => new { Id = g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Id, x => x.N, ct);

        return coaches.Select(c => new CoachListItem("user", c.Id.ToString(), c.DisplayName, c.Email, null, teamCounts.GetValueOrDefault(c.Id), studentCounts.GetValueOrDefault(c.Id)))
            .Concat(virtuals.Select(v => new CoachListItem("virtual", v.Id.ToString(), v.Name, v.Email, v.Institution, virtualCounts.GetValueOrDefault(v.Id), 0)))
            .ToList();
    }

    public Task<bool> VirtualCoachExistsAsync(int id, CancellationToken ct) => db.VirtualCoaches.AnyAsync(v => v.Id == id, ct);

    public async Task<int> CreateVirtualCoachAsync(string name, string? email, string? institution, CancellationToken ct)
    {
        var v = new VirtualCoach { Name = name, Email = email, Institution = institution };
        db.VirtualCoaches.Add(v);
        await db.SaveChangesAsync(ct);
        return v.Id;
    }

    public async Task<bool> UpdateVirtualCoachAsync(int id, string name, string? email, string? institution, CancellationToken ct) =>
        await db.VirtualCoaches.Where(v => v.Id == id).ExecuteUpdateAsync(u => u.SetProperty(v => v.Name, name).SetProperty(v => v.Email, email).SetProperty(v => v.Institution, institution), ct) > 0;

    public async Task<bool> DeleteVirtualCoachAsync(int id, CancellationToken ct)
    {
        await db.Teams.Where(t => t.VirtualCoachId == id).ExecuteUpdateAsync(u => u.SetProperty(t => t.VirtualCoachId, (int?)null), ct);
        return await db.VirtualCoaches.Where(v => v.Id == id).ExecuteDeleteAsync(ct) > 0;
    }

    public async Task ReleaseCoachAsync(Guid coachUserId, CancellationToken ct)
    {
        await db.Teams.Where(t => t.CoachId == coachUserId).ExecuteUpdateAsync(u => u.SetProperty(t => t.CoachId, (Guid?)null), ct);
        await db.Users.Where(u => u.CoachId == coachUserId).ExecuteUpdateAsync(u => u.SetProperty(x => x.CoachId, (Guid?)null), ct);
    }
}
