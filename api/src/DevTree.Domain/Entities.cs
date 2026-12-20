using Microsoft.AspNetCore.Identity;

namespace DevTree.Domain;

public enum Verdict { Pending = 0, Accepted, WrongAnswer, TimeLimit, RuntimeError, MemoryLimit, CompileError, Other }

public class Role : IdentityRole<Guid>
{
    public const string Student = "Student", Coach = "Coach", Admin = "Admin";
}

public class User : IdentityUser<Guid>
{
    public User() => Id = Guid.NewGuid();
    public string DisplayName { get; set; } = "";
    public string? CodeforcesHandle { get; set; }
    // True only after the person proved they own the handle (a code placed on their Codeforces profile). Others see an unverified handle as absent.
    public bool CodeforcesVerified { get; set; }
    // The coach who follows this student. A coach sees only students whose CoachId is theirs (admins see everyone).
    // Deliberately not a foreign key: SQL Server cannot do ON DELETE SET NULL on a self-reference.
    public Guid? CoachId { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public ICollection<Submission> Submissions { get; set; } = [];
    public ICollection<TeamMember> Teams { get; set; } = [];
}

public class Problem
{
    public int Id { get; set; }
    public string Source { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public string Title { get; set; } = "";
    public int? Year { get; set; }
    public int? Rating { get; set; }
    public string StatementUrl { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public ICollection<Tag> Tags { get; set; } = [];
    public ICollection<Editorial> Editorials { get; set; } = [];
}

public class Tag
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public ICollection<Problem> Problems { get; set; } = [];
}

public class Editorial
{
    public int Id { get; set; }
    public int ProblemId { get; set; }
    public Problem Problem { get; set; } = null!;
    public Guid? AuthorId { get; set; }
    public User? Author { get; set; }
    public string Markdown { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Submission
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public int ProblemId { get; set; }
    public Problem Problem { get; set; } = null!;
    public int? ContestId { get; set; }
    public Contest? Contest { get; set; }
    public Verdict Verdict { get; set; }
    public string Language { get; set; } = "";
    public string? ExternalId { get; set; }
    public decimal? ExecutionSeconds { get; set; }
    public int? MemoryKb { get; set; }
    // Contest submissions only: the code that is sent to the sandbox, and the compiler message if any.
    public string? SourceCode { get; set; }
    public string? JudgeDetail { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class Team
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public Guid CreatedById { get; set; }
    public User CreatedBy { get; set; } = null!;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    // ICPC style: a team is registered by its institution's coach. Either a real coach (an account with the Coach role)
    // or a virtual coach (a name on file, no account), never both. Not foreign keys: removing a coach must not remove the team.
    public Guid? CoachId { get; set; }
    public int? VirtualCoachId { get; set; }
    public string? Institution { get; set; }
    public ICollection<TeamMember> Members { get; set; } = [];
}

// A one-time invitation to a team. Only a SHA-256 hash of the random token is stored, never the token itself.
public class TeamInvite
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public byte[] TokenHash { get; set; } = [];
    public int TeamId { get; set; }
    public Team Team { get; set; } = null!;
    public Guid CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    public Guid? UsedById { get; set; }
}

// A coach who has no account on the site (ICPC "virtual coach"). Created and managed by admins.
public class VirtualCoach
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Email { get; set; }
    public string? Institution { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public class TeamMember
{
    public int TeamId { get; set; }
    public Team Team { get; set; } = null!;
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public DateTime JoinedAt { get; set; } = DateTime.UtcNow;
}

public class Contest
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public DateTime StartsAt { get; set; }
    public DateTime EndsAt { get; set; }
    public DateTime? FreezesAt { get; set; }
    public Guid CreatedById { get; set; }
    public User CreatedBy { get; set; } = null!;
    public ICollection<ContestProblem> Problems { get; set; } = [];
    public ICollection<Standing> Standings { get; set; } = [];
}

public class ContestProblem
{
    public int ContestId { get; set; }
    public Contest Contest { get; set; } = null!;
    public int ProblemId { get; set; }
    public Problem Problem { get; set; } = null!;
    public string Label { get; set; } = "";
    public string Statement { get; set; } = "";
    public int TimeLimitMs { get; set; } = 2000;
    public int MemoryLimitKb { get; set; } = 262144;
    public ICollection<ContestTestCase> Tests { get; set; } = [];
}

// Hidden judge data; only IsSample tests are ever shown to contestants.
public class ContestTestCase
{
    public int Id { get; set; }
    public int ContestId { get; set; }
    public int ProblemId { get; set; }
    public ContestProblem ContestProblem { get; set; } = null!;
    public int Ordinal { get; set; }
    public string Input { get; set; } = "";
    public string ExpectedOutput { get; set; } = "";
    public bool IsSample { get; set; }
}

public class Standing
{
    public int Id { get; set; }
    public int ContestId { get; set; }
    public Contest Contest { get; set; } = null!;
    public int TeamId { get; set; }
    public Team Team { get; set; } = null!;
    public int Rank { get; set; }
    public int Solved { get; set; }
    public int PenaltyMinutes { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class TelegramLink
{
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
    public long ChatId { get; set; }
    public bool OptedOut { get; set; }
    public DateTime LinkedAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastSentAt { get; set; }
    public int? CurrentProblemId { get; set; }
}

// A training session the coach runs; Date is the day (UTC midnight).
public class TrainingSession
{
    public int Id { get; set; }
    public DateTime Date { get; set; }
    public string Title { get; set; } = "";
    public Guid CreatedById { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public ICollection<Attendance> Attendees { get; set; } = [];
}

public class Attendance
{
    public int SessionId { get; set; }
    public TrainingSession Session { get; set; } = null!;
    public Guid UserId { get; set; }
    public User User { get; set; } = null!;
}
