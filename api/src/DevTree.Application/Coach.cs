using System.Text;

namespace DevTree.Application;

public record StudentRow(Guid UserId, string Name, string? Handle, int Solved, DateTime? LastSubmissionAt);
public record SolvedRow(Guid UserId, int ProblemId, string Title, int? Rating, DateTime At);
public record SessionRecord(int Id, DateTime Date, string Title);
public record AttendanceRow(int SessionId, Guid UserId);

// coachId is the signed-in coach. Null means "everyone" and is passed for admins only.
// A coach therefore only ever sees their own students and their own training sessions.
public interface ICoachStore
{
    Task<IReadOnlyList<StudentRow>> GetStudentsAsync(Guid? coachId, CancellationToken ct);
    // First accepted solve per student and problem since the given time, for the given students only.
    Task<IReadOnlyList<SolvedRow>> GetSolvedSinceAsync(IReadOnlyCollection<Guid> studentIds, DateTime since, CancellationToken ct);
    Task<IReadOnlyList<SessionRecord>> GetSessionsAsync(Guid? coachId, CancellationToken ct);
    Task<IReadOnlyList<AttendanceRow>> GetAttendanceAsync(Guid? coachId, CancellationToken ct);
    Task<int> CreateSessionAsync(DateTime date, string title, Guid createdBy, CancellationToken ct);
    Task<bool> DeleteSessionAsync(Guid? coachId, int id, CancellationToken ct);
    Task<bool> SetAttendanceAsync(Guid? coachId, int sessionId, IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}

public record RosterEntry(Guid UserId, string Name, string? Handle, int Solved, DateTime? LastActiveAt,
    int? DaysIdle, bool Stuck, int Attended, int SessionsTotal);

public record SolvedProblem(int ProblemId, string Title, int? Rating, IReadOnlyList<string> Solvers);

public static class CoachLogic
{
    public const int StuckDays = 7;

    // A student is "stuck" when they have a handle but no submission for 7 days (or ever).
    // Students without a handle cannot be tracked, so they are never called stuck.
    public static IReadOnlyList<RosterEntry> Roster(
        IReadOnlyList<StudentRow> students, IReadOnlyList<SessionRecord> sessions, IReadOnlyList<AttendanceRow> attendance, DateTime now)
    {
        var sessionIds = sessions.Select(s => s.Id).ToHashSet();
        var attended = attendance.Where(a => sessionIds.Contains(a.SessionId)).GroupBy(a => a.UserId).ToDictionary(g => g.Key, g => g.Count());
        return students.Select(s =>
        {
            int? idle = s.LastSubmissionAt is { } last ? Math.Max(0, (int)(now - last).TotalDays) : null;
            var stuck = s.Handle is not null && (s.LastSubmissionAt is null || now - s.LastSubmissionAt.Value >= TimeSpan.FromDays(StuckDays));
            return new RosterEntry(s.UserId, s.Name, s.Handle, s.Solved, s.LastSubmissionAt, idle, stuck, attended.GetValueOrDefault(s.UserId), sessions.Count);
        })
        .OrderByDescending(r => r.Stuck).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ThenBy(r => r.UserId)
        .ToList();
    }

    public static IReadOnlyList<SolvedProblem> SolvedByProblem(IReadOnlyList<SolvedRow> rows, IReadOnlyDictionary<Guid, string> names) =>
        rows.GroupBy(r => r.ProblemId)
            .Select(g => new SolvedProblem(g.Key, g.First().Title, g.First().Rating,
                g.OrderBy(r => r.At).Select(r => names.GetValueOrDefault(r.UserId, "?")).Distinct().ToList()))
            .OrderByDescending(p => p.Solvers.Count).ThenBy(p => p.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
}

public static class Csv
{
    // Cells starting with = + - @ (or tab/CR) are treated as formulas by Excel, so a student who
    // names themselves "=HYPERLINK(...)" could attack the coach who opens the export. Prefix a quote.
    public static string Cell(object? value)
    {
        var s = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "";
        if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@' or '\t' or '\r') s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    public static string Build(IEnumerable<string> header, IEnumerable<IEnumerable<object?>> rows)
    {
        var sb = new StringBuilder();
        sb.Append(string.Join(',', header.Select(Cell))).Append("\r\n");
        foreach (var row in rows) sb.Append(string.Join(',', row.Select(Cell))).Append("\r\n");
        return sb.ToString();
    }
}
