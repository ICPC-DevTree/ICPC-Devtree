using System.Text.RegularExpressions;
using DevTree.Domain;

namespace DevTree.Application;

public record MemberRef(Guid UserId, string DisplayName, string? Handle);
public record TeamRecord(int Id, string Name, IReadOnlyList<MemberRef> Members); // Members: oldest first

public record TeamMemberInfo(Guid UserId, string DisplayName, string? Handle, IReadOnlyList<string> TopTopics);
public record TopicCoverage(string Topic, int Total, int Best, string? BestMember, bool Covered);
public record TeamPage(int Id, string Name, bool IsCaptain, int MinSize, int MaxSize,
    IReadOnlyList<TeamMemberInfo> Members, IReadOnlyList<TopicCoverage> Coverage);
public record Suggestion(string DisplayName, string? Handle, IReadOnlyList<string> Adds, IReadOnlyList<string> TopTopics);
public record InvitePreview(string TeamName, int MemberCount, int MaxSize);

public record TeamOptions(TimeSpan InviteLifetime);

public class TeamException(string code, string message) : Exception(message)
{
    public string Code => code;
}

// A usable invite: not expired, not used, and still backed by someone allowed to invite to that team.
public record TeamInviteInfo(int TeamId, Guid? TeamCoachId);
// What the join check needs to know about the signed-in user.
public record InviteeInfo(bool IsStudent, Guid? CoachId, bool IsLockedOut);

// Invites live in the database: random 256-bit tokens (only a hash is stored), one use each, with a hard expiry.
public interface ITeamInviteStore
{
    // Returns the raw token. It is shown once and cannot be recovered later.
    Task<string> CreateAsync(int teamId, Guid issuerId, TimeSpan lifetime, CancellationToken ct);
    // null for anything that is malformed, unknown, expired, already used or whose issuer lost the right to invite.
    Task<TeamInviteInfo?> FindUsableAsync(string token, CancellationToken ct);
    Task<InviteeInfo?> GetInviteeAsync(Guid userId, CancellationToken ct);
    // Marks the invite as used and adds the member in one transaction. false when the invite was taken in the meantime.
    Task<bool> RedeemAsync(string token, Guid userId, CancellationToken ct);
}

public interface ITeamStore
{
    Task<TeamRecord?> GetByUserAsync(Guid userId, CancellationToken ct);
    Task<TeamRecord?> GetAsync(int teamId, CancellationToken ct);
    Task<int> CreateAsync(Guid userId, string name, CancellationToken ct);
    Task AddMemberAsync(int teamId, Guid userId, CancellationToken ct);
    Task RemoveMemberAsync(int teamId, Guid userId, CancellationToken ct);
    Task DeleteAsync(int teamId, CancellationToken ct);

    // Verified students who are in no team and share the asking user's coach.
    Task<IReadOnlyList<MemberRef>> GetFreeCandidatesAsync(Guid forUserId, int take, CancellationToken ct);

    // Distinct solved problems per topic, per user.
    Task<IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>>> GetStrengthsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}

public static class TeamLogic
{
    public const int MinSize = 2, MaxSize = 4;
    private const int CoveredAt = 5; // a member with this many solved counts as covering a topic
    private const int Cap = 20;      // beyond this a topic is "strong enough" for suggestions

    public static IReadOnlyDictionary<string, int> Strengths(IEnumerable<SubmissionRow> rows) =>
        rows.GroupBy(r => r.ProblemId)
            .Where(g => g.Any(r => r.Verdict == Verdict.Accepted))
            .SelectMany(g => g.First().Tags)
            .GroupBy(t => t)
            .ToDictionary(g => g.Key, g => g.Count());

    public static IReadOnlyList<string> TopTopics(IReadOnlyDictionary<string, int>? strengths, int take = 3) =>
        (strengths ?? new Dictionary<string, int>()).Where(kv => kv.Value > 0)
            .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(take).Select(kv => kv.Key).ToList();

    public static IReadOnlyList<TopicCoverage> Coverage(
        IReadOnlyList<MemberRef> members, IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>> strengths) =>
        ProgressCalculator.CoreTopics.Select(topic =>
        {
            var per = members.Select(m => (m.DisplayName, N: strengths.GetValueOrDefault(m.UserId)?.GetValueOrDefault(topic) ?? 0)).ToList();
            var best = per.OrderByDescending(x => x.N).FirstOrDefault();
            return new TopicCoverage(topic, per.Sum(x => x.N), best.N, best.N > 0 ? best.DisplayName : null, best.N >= CoveredAt);
        }).ToList();

    // Candidates who are strong where the team is weak, best first.
    public static IReadOnlyList<Suggestion> Suggest(
        IReadOnlyList<MemberRef> members, IReadOnlyDictionary<Guid, IReadOnlyDictionary<string, int>> strengths,
        IReadOnlyList<MemberRef> candidates, int take = 5)
    {
        var teamBest = ProgressCalculator.CoreTopics.ToDictionary(t => t,
            t => members.Max(m => strengths.GetValueOrDefault(m.UserId)?.GetValueOrDefault(t) ?? 0));

        return candidates
            .Where(c => members.All(m => m.UserId != c.UserId))
            .Select(c =>
            {
                var theirs = strengths.GetValueOrDefault(c.UserId);
                var gains = ProgressCalculator.CoreTopics
                    .Select(t => (Topic: t, Gain: Math.Max(0, Math.Min(theirs?.GetValueOrDefault(t) ?? 0, Cap) - Math.Min(teamBest[t], Cap))))
                    .Where(x => x.Gain > 0).OrderByDescending(x => x.Gain).ThenBy(x => x.Topic).ToList();
                return (Candidate: c, Score: gains.Sum(x => x.Gain), Adds: gains.Take(3).Select(x => x.Topic).ToList());
            })
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ThenBy(x => x.Candidate.DisplayName)
            .Take(take)
            .Select(x => new Suggestion(x.Candidate.DisplayName, x.Candidate.Handle, x.Adds,
                TopTopics(strengths.GetValueOrDefault(x.Candidate.UserId))))
            .ToList();
    }
}

public partial class TeamService(ITeamStore store, ITeamInviteStore invites, TeamOptions options)
{
    // Joins and leaves are serialized so a team can never go over the size limit (single server).
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public async Task<int> CreateAsync(Guid userId, string name, CancellationToken ct)
    {
        name = name.Trim();
        if (!ValidName().IsMatch(name)) throw new TeamException("InvalidName", "Use 3 to 40 letters, digits, spaces, _ or -.");
        await Gate.WaitAsync(ct);
        try
        {
            if (await store.GetByUserAsync(userId, ct) is not null) throw new TeamException("AlreadyInTeam", "You are already in a team. Leave it first.");
            return await store.CreateAsync(userId, name, ct);
        }
        finally { Gate.Release(); }
    }

    public async Task<TeamPage?> GetPageAsync(Guid userId, CancellationToken ct)
    {
        var team = await store.GetByUserAsync(userId, ct);
        if (team is null) return null;
        var strengths = await store.GetStrengthsAsync(team.Members.Select(m => m.UserId).ToList(), ct);
        return new TeamPage(team.Id, team.Name, team.Members[0].UserId == userId, TeamLogic.MinSize, TeamLogic.MaxSize,
            team.Members.Select(m => new TeamMemberInfo(m.UserId, m.DisplayName, m.Handle, TeamLogic.TopTopics(strengths.GetValueOrDefault(m.UserId)))).ToList(),
            TeamLogic.Coverage(team.Members, strengths));
    }

    public async Task<string> InviteAsync(Guid userId, CancellationToken ct)
    {
        var team = await store.GetByUserAsync(userId, ct) ?? throw NotInTeam();
        if (team.Members.Count >= TeamLogic.MaxSize) throw Full();
        return await invites.CreateAsync(team.Id, userId, options.InviteLifetime, ct);
    }

    public async Task<InvitePreview> PreviewAsync(string token, CancellationToken ct)
    {
        var team = await FindInvitedAsync(token, ct);
        return new InvitePreview(team.Name, team.Members.Count, TeamLogic.MaxSize);
    }

    public async Task JoinAsync(Guid userId, string token, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var (team, invite) = await FindInvitedWithInfoAsync(token, ct);
            // Only a real, active student account may join, and a student of one coach cannot join another coach's team.
            var who = await invites.GetInviteeAsync(userId, ct);
            if (who is not { IsStudent: true, IsLockedOut: false }
                || (invite.TeamCoachId is { } coach && who.CoachId is { } mine && mine != coach))
                throw new TeamException("NotAllowed", "This account cannot join that team.");
            if (await store.GetByUserAsync(userId, ct) is not null) throw new TeamException("AlreadyInTeam", "You are already in a team. Leave it first.");
            if (team.Members.Count >= TeamLogic.MaxSize) throw Full();
            // Consumes the invite and adds the member together: a second use of the same link fails here.
            if (!await invites.RedeemAsync(token, userId, ct)) throw InvalidInvite();
        }
        finally { Gate.Release(); }
    }

    public async Task LeaveAsync(Guid userId, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var team = await store.GetByUserAsync(userId, ct) ?? throw NotInTeam();
            if (team.Members.Count == 1) await store.DeleteAsync(team.Id, ct);
            else await store.RemoveMemberAsync(team.Id, userId, ct);
        }
        finally { Gate.Release(); }
    }

    // The captain is the longest-standing member.
    public async Task RemoveAsync(Guid captainId, Guid memberId, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var team = await store.GetByUserAsync(captainId, ct) ?? throw NotInTeam();
            if (team.Members[0].UserId != captainId) throw new TeamException("NotCaptain", "Only the team captain can remove members.");
            if (memberId == captainId || team.Members.All(m => m.UserId != memberId)) throw new TeamException("NotFound", "That person is not in your team.");
            await store.RemoveMemberAsync(team.Id, memberId, ct);
        }
        finally { Gate.Release(); }
    }

    public async Task<IReadOnlyList<Suggestion>> SuggestAsync(Guid userId, CancellationToken ct)
    {
        var team = await store.GetByUserAsync(userId, ct) ?? throw NotInTeam();
        if (team.Members.Count >= TeamLogic.MaxSize) return [];
        var candidates = await store.GetFreeCandidatesAsync(userId, 200, ct);
        var ids = team.Members.Concat(candidates).Select(m => m.UserId).Distinct().ToList();
        return TeamLogic.Suggest(team.Members, await store.GetStrengthsAsync(ids, ct), candidates);
    }

    private async Task<TeamRecord> FindInvitedAsync(string token, CancellationToken ct) => (await FindInvitedWithInfoAsync(token, ct)).Team;

    private async Task<(TeamRecord Team, TeamInviteInfo Invite)> FindInvitedWithInfoAsync(string token, CancellationToken ct) =>
        await invites.FindUsableAsync(token, ct) is { } info && await store.GetAsync(info.TeamId, ct) is { } team
            ? (team, info)
            : throw InvalidInvite();

    // One message for every failure (unknown, damaged, expired, used) so a link cannot be probed.
    private static TeamException InvalidInvite() => new("InvalidInvite", "This invite link is invalid, expired or already used.");

    private static TeamException NotInTeam() => new("NotInTeam", "You are not in a team.");
    private static TeamException Full() => new("TeamFull", $"A team can have at most {TeamLogic.MaxSize} members.");

    [GeneratedRegex(@"^[\p{L}\p{N} _\-]{3,40}$")]
    private static partial Regex ValidName();
}
