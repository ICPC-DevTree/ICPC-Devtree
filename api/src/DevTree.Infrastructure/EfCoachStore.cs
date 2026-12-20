using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure;

public class EfCoachStore(DevTreeDbContext db) : ICoachStore
{
    // A coach's sessions only; null (admin) means all of them.
    private IQueryable<TrainingSession> Sessions(Guid? coachId) =>
        coachId is { } id ? db.TrainingSessions.Where(s => s.CreatedById == id) : db.TrainingSessions;

    public async Task<IReadOnlyList<StudentRow>> GetStudentsAsync(Guid? coachId, CancellationToken ct)
    {
        var students = db.Users.AsNoTracking().Where(u => db.UserRoles.Any(r => r.UserId == u.Id && db.Roles.Any(x => x.Id == r.RoleId && x.Name == Role.Student)));
        // The core of "a coach sees only their own students".
        if (coachId is { } id) students = students.Where(u => u.CoachId == id);
        return await students.Select(u => new StudentRow(
            u.Id, u.DisplayName, u.CodeforcesHandle,
            // Hand-marked solves are a personal note, not a result: they never reach what a coach sees.
            db.Submissions.Where(s => s.UserId == u.Id && s.ContestId == null && s.Language != EfSubmissionStore.ManualLanguage && s.Verdict == Verdict.Accepted).Select(s => s.ProblemId).Distinct().Count(),
            db.Submissions.Where(s => s.UserId == u.Id && s.ContestId == null && s.Language != EfSubmissionStore.ManualLanguage).Max(s => (DateTime?)s.CreatedAt))).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<SolvedRow>> GetSolvedSinceAsync(IReadOnlyCollection<Guid> studentIds, DateTime since, CancellationToken ct)
    {
        var ids = studentIds.ToList();
        return await db.Submissions.AsNoTracking()
            .Where(s => s.Verdict == Verdict.Accepted && s.ContestId == null && s.Language != EfSubmissionStore.ManualLanguage && ids.Contains(s.UserId))
            .GroupBy(s => new { s.UserId, s.ProblemId, s.Problem.Title, s.Problem.Rating })
            .Where(g => g.Min(s => s.CreatedAt) >= since)
            .Select(g => new SolvedRow(g.Key.UserId, g.Key.ProblemId, g.Key.Title, g.Key.Rating, g.Min(s => s.CreatedAt)))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<SessionRecord>> GetSessionsAsync(Guid? coachId, CancellationToken ct) =>
        await Sessions(coachId).AsNoTracking().OrderByDescending(s => s.Date).ThenByDescending(s => s.Id)
            .Select(s => new SessionRecord(s.Id, s.Date, s.Title)).ToListAsync(ct);

    public async Task<IReadOnlyList<AttendanceRow>> GetAttendanceAsync(Guid? coachId, CancellationToken ct)
    {
        var rows = db.Attendances.AsNoTracking();
        if (coachId is not null)
        {
            var sessionIds = await Sessions(coachId).Select(s => s.Id).ToListAsync(ct);
            rows = rows.Where(a => sessionIds.Contains(a.SessionId));
        }
        return await rows.Select(a => new AttendanceRow(a.SessionId, a.UserId)).ToListAsync(ct);
    }

    public async Task<int> CreateSessionAsync(DateTime date, string title, Guid createdBy, CancellationToken ct)
    {
        var session = new TrainingSession { Date = date, Title = title, CreatedById = createdBy };
        db.TrainingSessions.Add(session);
        await db.SaveChangesAsync(ct);
        return session.Id;
    }

    public async Task<bool> DeleteSessionAsync(Guid? coachId, int id, CancellationToken ct) =>
        await Sessions(coachId).Where(s => s.Id == id).ExecuteDeleteAsync(ct) > 0;

    public async Task<bool> SetAttendanceAsync(Guid? coachId, int sessionId, IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        // Someone else's session looks exactly like a missing one (404), so ids cannot be probed.
        if (!await Sessions(coachId).AnyAsync(s => s.Id == sessionId, ct)) return false;
        // A manual transaction must run inside the retrying execution strategy.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            // A retry must not see the entities added by the failed attempt.
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Attendances.Where(a => a.SessionId == sessionId).ExecuteDeleteAsync(ct);
            db.Attendances.AddRange(userIds.Distinct().Select(u => new Attendance { SessionId = sessionId, UserId = u }));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        });
        return true;
    }
}
