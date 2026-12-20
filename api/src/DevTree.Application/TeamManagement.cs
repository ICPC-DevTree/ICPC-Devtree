using System.Text.RegularExpressions;

namespace DevTree.Application;

// Kind is "user" (an account with the Coach role) or "virtual" (a name on file with no account).
public record CoachRef(string Kind, string Id, string Name);
public record ManagedMember(Guid UserId, string DisplayName, string? Handle, string? Email, bool IsCaptain);
public record ManagedTeamSummary(int Id, string Name, string? Institution, int MemberCount, CoachRef? Coach, DateTime CreatedAt);
public record ManagedTeam(int Id, string Name, string? Institution, DateTime CreatedAt, CoachRef? Coach,
    int MinSize, int MaxSize, IReadOnlyList<ManagedMember> Members);
public record CoachListItem(string Kind, string Id, string Name, string? Email, string? Institution, int TeamCount, int StudentCount);
public record StudentLink(Guid UserId, string DisplayName, string? Handle, string Email, Guid? CoachId, string? CoachName);
public record FreeStudent(Guid UserId, string DisplayName, string? Handle, string? Email);

public interface ITeamManagementStore
{
    // coachUserId null = every team (admins only). Otherwise only that coach's teams.
    Task<IReadOnlyList<ManagedTeamSummary>> ListTeamsAsync(Guid? coachUserId, CancellationToken ct);
    Task<ManagedTeam?> GetTeamAsync(int teamId, bool includeEmail, CancellationToken ct);
    Task<Guid?> GetTeamCoachUserIdAsync(int teamId, CancellationToken ct);
    Task<bool> TeamExistsAsync(int teamId, CancellationToken ct);
    Task<int> CreateTeamAsync(string name, string? institution, Guid? coachUserId, int? virtualCoachId, Guid createdBy, CancellationToken ct);
    Task UpdateTeamAsync(int teamId, string name, string? institution, CancellationToken ct);
    Task SetCoachAsync(int teamId, Guid? coachUserId, int? virtualCoachId, CancellationToken ct);
    Task<int> CountMembersAsync(int teamId, CancellationToken ct);
    Task<bool> IsInAnyTeamAsync(Guid userId, CancellationToken ct);
    Task<bool> IsCoachOfStudentAsync(Guid coachUserId, Guid studentId, CancellationToken ct);
    Task<bool> IsStudentAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<FreeStudent>> GetFreeStudentsAsync(Guid? coachUserId, string? search, bool includeEmail, int take, CancellationToken ct);

    Task<IReadOnlyList<StudentLink>> ListStudentsAsync(string? search, int take, CancellationToken ct);
    Task<bool> SetStudentCoachAsync(Guid studentId, Guid? coachId, CancellationToken ct); // false when the student is unknown
    Task<string?> GetTeamCoachNameAsync(int teamId, CancellationToken ct);

    Task<IReadOnlyList<CoachListItem>> ListCoachesAsync(CancellationToken ct);
    Task<bool> IsCoachAsync(Guid userId, CancellationToken ct);
    Task<bool> VirtualCoachExistsAsync(int id, CancellationToken ct);
    Task<int> CreateVirtualCoachAsync(string name, string? email, string? institution, CancellationToken ct);
    Task<bool> UpdateVirtualCoachAsync(int id, string name, string? email, string? institution, CancellationToken ct);
    Task<bool> DeleteVirtualCoachAsync(int id, CancellationToken ct); // its teams stay, without a coach
    // Removes a real coach from every team and student they had (used when the Coach role is taken away).
    Task ReleaseCoachAsync(Guid coachUserId, CancellationToken ct);
}

// Who may do what, in one place. Admin: everything. Coach: only the teams registered under them.
// A coach registers a team (it is assigned to them automatically) and fills it with their own students.
public partial class TeamManagementService(ITeamManagementStore store, ITeamStore teamStore, ITeamInviteStore invites, TeamOptions options)
{
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public record Actor(Guid Id, bool IsAdmin);

    public Task<IReadOnlyList<ManagedTeamSummary>> ListAsync(Actor who, CancellationToken ct) =>
        store.ListTeamsAsync(who.IsAdmin ? null : who.Id, ct);

    public async Task<ManagedTeam> GetAsync(Actor who, int teamId, CancellationToken ct)
    {
        await EnsureAccessAsync(who, teamId, ct);
        return await store.GetTeamAsync(teamId, who.IsAdmin, ct) ?? throw NotFound();
    }

    // A coach's new team always belongs to that coach. An admin chooses the coach (or leaves it empty).
    public async Task<int> CreateAsync(Actor who, string name, string? institution, Guid? coachUserId, int? virtualCoachId, CancellationToken ct)
    {
        name = ValidName(name); institution = CleanInstitution(institution);
        if (!who.IsAdmin) (coachUserId, virtualCoachId) = (who.Id, null);
        else await ValidateCoachAsync(coachUserId, virtualCoachId, ct);
        return await store.CreateTeamAsync(name, institution, coachUserId, virtualCoachId, who.Id, ct);
    }

    public async Task UpdateAsync(Actor who, int teamId, string name, string? institution, CancellationToken ct)
    {
        await EnsureAccessAsync(who, teamId, ct);
        await store.UpdateTeamAsync(teamId, ValidName(name), CleanInstitution(institution), ct);
    }

    // Only an admin can move a team to another coach (ICPC: the coach assignment is an administrative action).
    public async Task SetCoachAsync(Actor who, int teamId, Guid? coachUserId, int? virtualCoachId, CancellationToken ct)
    {
        if (!who.IsAdmin) throw new TeamException("Forbidden", "Only an admin can change a team's coach.");
        if (!await store.TeamExistsAsync(teamId, ct)) throw NotFound();
        await ValidateCoachAsync(coachUserId, virtualCoachId, ct);
        await store.SetCoachAsync(teamId, coachUserId, virtualCoachId, ct);
    }

    public async Task DeleteAsync(Actor who, int teamId, CancellationToken ct)
    {
        await EnsureAccessAsync(who, teamId, ct);
        await teamStore.DeleteAsync(teamId, ct);
    }

    public async Task AddMemberAsync(Actor who, int teamId, Guid userId, CancellationToken ct)
    {
        await EnsureAccessAsync(who, teamId, ct);
        await Gate.WaitAsync(ct);
        try
        {
            if (!await store.IsStudentAsync(userId, ct)) throw new TeamException("NotFound", "That student was not found.");
            // A coach can only put their own students on a team.
            if (!who.IsAdmin && !await store.IsCoachOfStudentAsync(who.Id, userId, ct)) throw new TeamException("NotFound", "That student was not found.");
            if (await store.IsInAnyTeamAsync(userId, ct)) throw new TeamException("AlreadyInTeam", "That student is already in a team.");
            if (await store.CountMembersAsync(teamId, ct) >= TeamLogic.MaxSize) throw new TeamException("TeamFull", $"A team can have at most {TeamLogic.MaxSize} members.");
            await teamStore.AddMemberAsync(teamId, userId, ct);
        }
        finally { Gate.Release(); }
    }

    public async Task RemoveMemberAsync(Actor who, int teamId, Guid userId, CancellationToken ct)
    {
        await EnsureAccessAsync(who, teamId, ct);
        await Gate.WaitAsync(ct);
        try
        {
            var team = await teamStore.GetAsync(teamId, ct) ?? throw NotFound();
            if (team.Members.All(m => m.UserId != userId)) throw new TeamException("NotFound", "That person is not in this team.");
            await teamStore.RemoveMemberAsync(teamId, userId, ct); // an empty team stays: the coach registered it
        }
        finally { Gate.Release(); }
    }

    // A link for students to join this team (the same links team captains create). Works while there is room.
    public async Task<string> InviteAsync(Actor who, int teamId, CancellationToken ct)
    {
        await EnsureAccessAsync(who, teamId, ct);
        if (await store.CountMembersAsync(teamId, ct) >= TeamLogic.MaxSize) throw new TeamException("TeamFull", $"A team can have at most {TeamLogic.MaxSize} members.");
        return await invites.CreateAsync(teamId, who.Id, options.InviteLifetime, ct);
    }

    public Task<IReadOnlyList<FreeStudent>> FreeStudentsAsync(Actor who, string? search, CancellationToken ct) =>
        store.GetFreeStudentsAsync(who.IsAdmin ? null : who.Id, search?.Trim(), who.IsAdmin, 50, ct);

    // ---- Admin only (the controller enforces the role) ----

    public Task<IReadOnlyList<CoachListItem>> ListCoachesAsync(CancellationToken ct) => store.ListCoachesAsync(ct);

    public Task<IReadOnlyList<StudentLink>> ListStudentsAsync(string? search, CancellationToken ct) => store.ListStudentsAsync(search?.Trim(), 50, ct);

    // Decides which coach follows a student. A coach can then put that student on their teams. coachId null removes the link.
    public async Task SetStudentCoachAsync(Guid studentId, Guid? coachId, CancellationToken ct)
    {
        if (coachId is { } c && !await store.IsCoachAsync(c, ct)) throw new TeamException("InvalidCoach", "That account is not a coach.");
        if (!await store.SetStudentCoachAsync(studentId, coachId, ct)) throw new TeamException("NotFound", "Student not found.");
    }

    public async Task<int> CreateVirtualCoachAsync(string name, string? email, string? institution, CancellationToken ct) =>
        await store.CreateVirtualCoachAsync(ValidPerson(name), CleanEmail(email), CleanInstitution(institution), ct);

    public async Task UpdateVirtualCoachAsync(int id, string name, string? email, string? institution, CancellationToken ct)
    {
        if (!await store.UpdateVirtualCoachAsync(id, ValidPerson(name), CleanEmail(email), CleanInstitution(institution), ct)) throw NotFound();
    }

    public async Task DeleteVirtualCoachAsync(int id, CancellationToken ct)
    {
        if (!await store.DeleteVirtualCoachAsync(id, ct)) throw NotFound();
    }

    private async Task EnsureAccessAsync(Actor who, int teamId, CancellationToken ct)
    {
        if (!await store.TeamExistsAsync(teamId, ct)) throw NotFound();
        if (who.IsAdmin) return;
        // Same answer as "not found" so a coach cannot probe other coaches' teams.
        if (await store.GetTeamCoachUserIdAsync(teamId, ct) != who.Id) throw NotFound();
    }

    private async Task ValidateCoachAsync(Guid? coachUserId, int? virtualCoachId, CancellationToken ct)
    {
        if (coachUserId is not null && virtualCoachId is not null) throw new TeamException("InvalidCoach", "Choose a real coach or a virtual coach, not both.");
        if (coachUserId is { } u && !await store.IsCoachAsync(u, ct)) throw new TeamException("InvalidCoach", "That account is not a coach.");
        if (virtualCoachId is { } v && !await store.VirtualCoachExistsAsync(v, ct)) throw new TeamException("InvalidCoach", "That virtual coach does not exist.");
    }

    private static TeamException NotFound() => new("NotFound", "Team not found.");

    private static string ValidName(string name)
    {
        name = name.Trim();
        return ValidTeamName().IsMatch(name) ? name : throw new TeamException("InvalidName", "Use 3 to 40 letters, digits, spaces, _ or -.");
    }

    private static string ValidPerson(string name)
    {
        name = name.Trim();
        return name.Length is >= 2 and <= 100 ? name : throw new TeamException("InvalidName", "A name needs 2 to 100 characters.");
    }

    private static string? CleanInstitution(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        return value.Length <= 120 ? value : throw new TeamException("InvalidName", "The institution name is too long (120 characters).");
    }

    private static string? CleanEmail(string? value)
    {
        value = value?.Trim();
        if (string.IsNullOrEmpty(value)) return null;
        return value.Length <= 256 && value.Contains('@') ? value : throw new TeamException("InvalidName", "Enter a valid email address.");
    }

    [GeneratedRegex(@"^[\p{L}\p{N} _\-]{3,40}$")]
    private static partial Regex ValidTeamName();
}
