using DevTree.Application;

namespace DevTree.Tests;

// One in-memory world that is both stores, so the service sees consistent data.
internal sealed class FakeTeamWorld : ITeamManagementStore, ITeamStore
{
    public record FakeTeam(int Id, string Name, string? Institution, Guid? CoachId, int? VirtualCoachId, List<Guid> Members);
    public record FakeUser(Guid Id, string Name, bool IsCoach, Guid? CoachId);

    public readonly List<FakeTeam> Teams = [];
    public readonly Dictionary<Guid, FakeUser> Users = [];
    public readonly HashSet<int> VirtualCoaches = [];
    private int nextId = 1;

    public Guid AddUser(string name, bool coach = false, Guid? coachId = null)
    {
        var u = new FakeUser(Guid.NewGuid(), name, coach, coachId);
        Users[u.Id] = u;
        return u.Id;
    }

    public int AddTeam(string name, Guid? coachId, params Guid[] members)
    {
        var t = new FakeTeam(nextId++, name, null, coachId, null, [.. members]);
        Teams.Add(t);
        return t.Id;
    }

    private FakeTeam T(int id) => Teams.Single(t => t.Id == id);
    private CoachRef? Ref(FakeTeam t) => t.CoachId is { } c ? new CoachRef("user", c.ToString(), Users[c].Name) : t.VirtualCoachId is { } v ? new CoachRef("virtual", v.ToString(), $"virtual {v}") : null;

    // ITeamManagementStore
    public Task<IReadOnlyList<ManagedTeamSummary>> ListTeamsAsync(Guid? coachUserId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<ManagedTeamSummary>>(Teams.Where(t => coachUserId is null || t.CoachId == coachUserId)
            .Select(t => new ManagedTeamSummary(t.Id, t.Name, t.Institution, t.Members.Count, Ref(t), DateTime.UtcNow)).ToList());
    public Task<ManagedTeam?> GetTeamAsync(int teamId, bool includeEmail, CancellationToken ct)
    {
        var t = Teams.SingleOrDefault(x => x.Id == teamId);
        return Task.FromResult(t is null ? null : new ManagedTeam(t.Id, t.Name, t.Institution, DateTime.UtcNow, Ref(t), TeamLogic.MinSize, TeamLogic.MaxSize,
            t.Members.Select((m, i) => new ManagedMember(m, Users[m].Name, null, includeEmail ? "x@x" : null, i == 0)).ToList()));
    }
    public Task<Guid?> GetTeamCoachUserIdAsync(int teamId, CancellationToken ct) => Task.FromResult(T(teamId).CoachId);
    public Task<bool> TeamExistsAsync(int teamId, CancellationToken ct) => Task.FromResult(Teams.Any(t => t.Id == teamId));
    public Task<int> CreateTeamAsync(string name, string? institution, Guid? coachUserId, int? virtualCoachId, Guid createdBy, CancellationToken ct)
    {
        Teams.Add(new FakeTeam(nextId, name, institution, coachUserId, virtualCoachId, []));
        return Task.FromResult(nextId++);
    }
    public Task UpdateTeamAsync(int teamId, string name, string? institution, CancellationToken ct)
    {
        var i = Teams.FindIndex(t => t.Id == teamId);
        Teams[i] = Teams[i] with { Name = name, Institution = institution };
        return Task.CompletedTask;
    }
    public Task SetCoachAsync(int teamId, Guid? coachUserId, int? virtualCoachId, CancellationToken ct)
    {
        var i = Teams.FindIndex(t => t.Id == teamId);
        Teams[i] = Teams[i] with { CoachId = coachUserId, VirtualCoachId = virtualCoachId };
        return Task.CompletedTask;
    }
    public Task<int> CountMembersAsync(int teamId, CancellationToken ct) => Task.FromResult(T(teamId).Members.Count);
    public Task<bool> IsInAnyTeamAsync(Guid userId, CancellationToken ct) => Task.FromResult(Teams.Any(t => t.Members.Contains(userId)));
    public Task<bool> IsCoachOfStudentAsync(Guid coachUserId, Guid studentId, CancellationToken ct) => Task.FromResult(Users[studentId].CoachId == coachUserId);
    public Task<bool> IsStudentAsync(Guid userId, CancellationToken ct) => Task.FromResult(Users.TryGetValue(userId, out var u) && !u.IsCoach);
    public Task<IReadOnlyList<FreeStudent>> GetFreeStudentsAsync(Guid? coachUserId, string? search, bool includeEmail, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FreeStudent>>(Users.Values.Where(u => !u.IsCoach && !Teams.Any(t => t.Members.Contains(u.Id)) && (coachUserId is null || u.CoachId == coachUserId))
            .Select(u => new FreeStudent(u.Id, u.Name, null, includeEmail ? "x@x" : null)).ToList());
    public Task<IReadOnlyList<StudentLink>> ListStudentsAsync(string? search, int take, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<StudentLink>>(Users.Values.Where(u => !u.IsCoach).Select(u => new StudentLink(u.Id, u.Name, null, "x@x", u.CoachId, null)).ToList());
    public Task<bool> SetStudentCoachAsync(Guid studentId, Guid? coachId, CancellationToken ct)
    {
        if (!Users.TryGetValue(studentId, out var u) || u.IsCoach) return Task.FromResult(false);
        Users[studentId] = u with { CoachId = coachId };
        return Task.FromResult(true);
    }
    public Task<string?> GetTeamCoachNameAsync(int teamId, CancellationToken ct) => Task.FromResult(Ref(T(teamId))?.Name);
    public Task<IReadOnlyList<CoachListItem>> ListCoachesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<CoachListItem>>([]);
    public Task<bool> IsCoachAsync(Guid userId, CancellationToken ct) => Task.FromResult(Users.TryGetValue(userId, out var u) && u.IsCoach);
    public Task<bool> VirtualCoachExistsAsync(int id, CancellationToken ct) => Task.FromResult(VirtualCoaches.Contains(id));
    public Task<int> CreateVirtualCoachAsync(string name, string? email, string? institution, CancellationToken ct) { VirtualCoaches.Add(100); return Task.FromResult(100); }
    public Task<bool> UpdateVirtualCoachAsync(int id, string name, string? email, string? institution, CancellationToken ct) => Task.FromResult(VirtualCoaches.Contains(id));
    public Task<bool> DeleteVirtualCoachAsync(int id, CancellationToken ct) => Task.FromResult(VirtualCoaches.Remove(id));
    public Task ReleaseCoachAsync(Guid coachUserId, CancellationToken ct) => Task.CompletedTask;

    // ITeamStore (only what the management service uses)
    public Task<TeamRecord?> GetByUserAsync(Guid userId, CancellationToken ct) => throw new NotSupportedException();
    public Task<TeamRecord?> GetAsync(int teamId, CancellationToken ct)
    {
        var t = Teams.SingleOrDefault(x => x.Id == teamId);
        return Task.FromResult(t is null ? null : new TeamRecord(t.Id, t.Name, t.Members.Select(m => new MemberRef(m, Users[m].Name, null)).ToList()));
    }
    public Task<int> CreateAsync(Guid userId, string name, CancellationToken ct) => throw new NotSupportedException();
    public Task AddMemberAsync(int teamId, Guid userId, CancellationToken ct) { T(teamId).Members.Add(userId); return Task.CompletedTask; }
    public Task RemoveMemberAsync(int teamId, Guid userId, CancellationToken ct) { T(teamId).Members.Remove(userId); return Task.CompletedTask; }
    public Task DeleteAsync(int teamId, CancellationToken ct) { Teams.RemoveAll(t => t.Id == teamId); return Task.CompletedTask; }
    public Task<IReadOnlyList<MemberRef>> GetFreeCandidatesAsync(Guid forUserId, int take, CancellationToken ct) => throw new NotSupportedException();
    public Task<IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>>> GetStrengthsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct) => throw new NotSupportedException();
}

internal sealed class FakeTokens : ITeamInviteStore
{
    public Task<string> CreateAsync(int teamId, Guid issuerId, TimeSpan lifetime, CancellationToken ct) => Task.FromResult($"t{teamId}");
    public Task<TeamInviteInfo?> FindUsableAsync(string token, CancellationToken ct) =>
        Task.FromResult<TeamInviteInfo?>(int.TryParse(token.TrimStart('t'), out var id) ? new TeamInviteInfo(id, null) : null);
    public Task<InviteeInfo?> GetInviteeAsync(Guid userId, CancellationToken ct) => Task.FromResult<InviteeInfo?>(new InviteeInfo(true, null, false));
    public Task<bool> RedeemAsync(string token, Guid userId, CancellationToken ct) => Task.FromResult(true);
}

public class TeamManagementTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private readonly FakeTeamWorld world = new();
    private readonly TeamManagementService service;

    public TeamManagementTests() => service = new TeamManagementService(world, world, new FakeTokens(), new TeamOptions(TimeSpan.FromDays(7)));

    private static TeamManagementService.Actor Coach(Guid id) => new(id, false);
    private static TeamManagementService.Actor Admin() => new(Guid.NewGuid(), true);

    [Fact]
    public async Task A_coach_team_is_assigned_to_that_coach_whatever_the_request_says()
    {
        var coach = world.AddUser("Coach A", coach: true);
        var other = world.AddUser("Coach B", coach: true);
        var id = await service.CreateAsync(Coach(coach), "Alpha Team", "Cairo Uni", other, null, Ct);
        Assert.Equal(coach, world.Teams.Single(t => t.Id == id).CoachId);
    }

    [Fact]
    public async Task An_admin_can_choose_the_coach_and_it_must_be_a_real_one()
    {
        var coach = world.AddUser("Coach A", coach: true);
        var student = world.AddUser("Student");
        var id = await service.CreateAsync(Admin(), "Alpha Team", null, coach, null, Ct);
        Assert.Equal(coach, world.Teams.Single(t => t.Id == id).CoachId);
        Assert.Equal("InvalidCoach", (await Assert.ThrowsAsync<TeamException>(() => service.CreateAsync(Admin(), "Beta Team", null, student, null, Ct))).Code);
        Assert.Equal("InvalidCoach", (await Assert.ThrowsAsync<TeamException>(() => service.CreateAsync(Admin(), "Gamma Team", null, null, 999, Ct))).Code);
        Assert.Equal("InvalidCoach", (await Assert.ThrowsAsync<TeamException>(() => service.CreateAsync(Admin(), "Delta Team", null, coach, 1, Ct))).Code);
    }

    [Fact]
    public async Task A_team_name_is_validated()
    {
        var coach = world.AddUser("Coach A", coach: true);
        Assert.Equal("InvalidName", (await Assert.ThrowsAsync<TeamException>(() => service.CreateAsync(Coach(coach), "x", null, null, null, Ct))).Code);
    }

    [Fact]
    public async Task A_coach_sees_only_their_own_teams_and_an_admin_sees_all()
    {
        var a = world.AddUser("Coach A", coach: true);
        var b = world.AddUser("Coach B", coach: true);
        var mine = world.AddTeam("Mine", a);
        world.AddTeam("Theirs", b);
        Assert.Equal([mine], (await service.ListAsync(Coach(a), Ct)).Select(t => t.Id));
        Assert.Equal(2, (await service.ListAsync(Admin(), Ct)).Count);
    }

    [Fact]
    public async Task A_coach_cannot_open_change_or_delete_another_coachs_team()
    {
        var a = world.AddUser("Coach A", coach: true);
        var b = world.AddUser("Coach B", coach: true);
        var theirs = world.AddTeam("Theirs", b);
        Assert.Equal("NotFound", (await Assert.ThrowsAsync<TeamException>(() => service.GetAsync(Coach(a), theirs, Ct))).Code);
        Assert.Equal("NotFound", (await Assert.ThrowsAsync<TeamException>(() => service.UpdateAsync(Coach(a), theirs, "Renamed", null, Ct))).Code);
        Assert.Equal("NotFound", (await Assert.ThrowsAsync<TeamException>(() => service.DeleteAsync(Coach(a), theirs, Ct))).Code);
        Assert.Equal("NotFound", (await Assert.ThrowsAsync<TeamException>(() => service.InviteAsync(Coach(a), theirs, Ct))).Code);
        Assert.Single(world.Teams);
    }

    [Fact]
    public async Task A_coach_can_add_only_their_own_students()
    {
        var coach = world.AddUser("Coach A", coach: true);
        var mine = world.AddUser("Mine", coachId: coach);
        var stranger = world.AddUser("Stranger");
        var team = world.AddTeam("Alpha Team", coach);

        await service.AddMemberAsync(Coach(coach), team, mine, Ct);
        Assert.Equal("NotFound", (await Assert.ThrowsAsync<TeamException>(() => service.AddMemberAsync(Coach(coach), team, stranger, Ct))).Code);
        await service.AddMemberAsync(Admin(), team, stranger, Ct); // an admin can add anyone
        Assert.Equal(2, world.Teams.Single().Members.Count);
    }

    [Fact]
    public async Task A_student_cannot_be_in_two_teams_and_a_team_has_at_most_four()
    {
        var admin = Admin();
        var first = world.AddTeam("First", null);
        var second = world.AddTeam("Second", null);
        var students = Enumerable.Range(0, 5).Select(i => world.AddUser($"S{i}")).ToList();

        foreach (var s in students.Take(4)) await service.AddMemberAsync(admin, first, s, Ct);
        Assert.Equal("TeamFull", (await Assert.ThrowsAsync<TeamException>(() => service.AddMemberAsync(admin, first, students[4], Ct))).Code);
        Assert.Equal("AlreadyInTeam", (await Assert.ThrowsAsync<TeamException>(() => service.AddMemberAsync(admin, second, students[0], Ct))).Code);
        Assert.Equal("TeamFull", (await Assert.ThrowsAsync<TeamException>(() => service.InviteAsync(admin, first, Ct))).Code);
    }

    [Fact]
    public async Task A_coach_account_cannot_be_added_as_a_member()
    {
        var coach = world.AddUser("Coach A", coach: true);
        var team = world.AddTeam("Alpha Team", coach);
        Assert.Equal("NotFound", (await Assert.ThrowsAsync<TeamException>(() => service.AddMemberAsync(Admin(), team, coach, Ct))).Code);
    }

    [Fact]
    public async Task Removing_the_last_member_keeps_the_team_the_coach_registered()
    {
        var coach = world.AddUser("Coach A", coach: true);
        var s = world.AddUser("S", coachId: coach);
        var team = world.AddTeam("Alpha Team", coach, s);
        await service.RemoveMemberAsync(Coach(coach), team, s, Ct);
        Assert.Empty(world.Teams.Single().Members);
        Assert.Equal("NotFound", (await Assert.ThrowsAsync<TeamException>(() => service.RemoveMemberAsync(Coach(coach), team, s, Ct))).Code);
    }

    [Fact]
    public async Task Only_an_admin_can_move_a_team_to_another_coach()
    {
        var a = world.AddUser("Coach A", coach: true);
        var b = world.AddUser("Coach B", coach: true);
        var team = world.AddTeam("Alpha Team", a);
        Assert.Equal("Forbidden", (await Assert.ThrowsAsync<TeamException>(() => service.SetCoachAsync(Coach(a), team, b, null, Ct))).Code);
        await service.SetCoachAsync(Admin(), team, b, null, Ct);
        Assert.Equal(b, world.Teams.Single().CoachId);
        await service.SetCoachAsync(Admin(), team, null, null, Ct); // no coach is allowed
        Assert.Null(world.Teams.Single().CoachId);
    }

    [Fact]
    public async Task An_admin_links_a_student_to_a_coach_and_only_to_a_real_coach()
    {
        var coach = world.AddUser("Coach A", coach: true);
        var student = world.AddUser("S");
        var other = world.AddUser("Other");
        await service.SetStudentCoachAsync(student, coach, Ct);
        Assert.Equal(coach, world.Users[student].CoachId);
        await service.SetStudentCoachAsync(student, null, Ct);
        Assert.Null(world.Users[student].CoachId);
        Assert.Equal("InvalidCoach", (await Assert.ThrowsAsync<TeamException>(() => service.SetStudentCoachAsync(student, other, Ct))).Code);
        Assert.Equal("NotFound", (await Assert.ThrowsAsync<TeamException>(() => service.SetStudentCoachAsync(coach, null, Ct))).Code);
    }

    [Fact]
    public async Task Only_a_coach_sees_the_students_without_a_team_who_are_theirs()
    {
        var coach = world.AddUser("Coach A", coach: true);
        world.AddUser("Mine", coachId: coach);
        world.AddUser("Stranger");
        Assert.Single(await service.FreeStudentsAsync(Coach(coach), null, Ct));
        Assert.Equal(2, (await service.FreeStudentsAsync(Admin(), null, Ct)).Count);
        Assert.All(await service.FreeStudentsAsync(Coach(coach), null, Ct), s => Assert.Null(s.Email)); // emails are for admins
    }
}
