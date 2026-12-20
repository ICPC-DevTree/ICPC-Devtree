using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure;

public class EfArenaStore(DevTreeDbContext db) : IArenaStore
{
    private static ContestInfo Info(Contest c) => new(c.Id, c.Title, c.StartsAt, c.EndsAt, c.FreezesAt ?? c.EndsAt, c.CreatedById);

    public async Task<IReadOnlyList<ContestInfo>> ListContestsAsync(CancellationToken ct) =>
        (await db.Contests.AsNoTracking().OrderByDescending(c => c.StartsAt).Take(100).ToListAsync(ct)).Select(Info).ToList();

    public async Task<ContestInfo?> GetContestAsync(int id, CancellationToken ct) =>
        await db.Contests.AsNoTracking().Where(c => c.Id == id).Select(c => Info(c)).FirstOrDefaultAsync(ct);

    public async Task<IReadOnlyList<ContestProblemInfo>> GetProblemsAsync(int contestId, CancellationToken ct) =>
        await db.ContestProblems.AsNoTracking().Where(p => p.ContestId == contestId).OrderBy(p => p.Label)
            .Select(p => new ContestProblemInfo(p.ProblemId, p.Label, p.Problem.Title, p.TimeLimitMs, p.MemoryLimitKb)).ToListAsync(ct);

    public async Task<ProblemStatement?> GetStatementAsync(int contestId, string label, CancellationToken ct)
    {
        var p = await db.ContestProblems.AsNoTracking().Where(x => x.ContestId == contestId && x.Label == label)
            .Select(x => new { Info = new ContestProblemInfo(x.ProblemId, x.Label, x.Problem.Title, x.TimeLimitMs, x.MemoryLimitKb), x.Statement })
            .FirstOrDefaultAsync(ct);
        if (p is null) return null;
        var samples = await db.ContestTestCases.AsNoTracking().Where(t => t.ContestId == contestId && t.ProblemId == p.Info.ProblemId && t.IsSample)
            .OrderBy(t => t.Ordinal).Select(t => new SampleTest(t.Input, t.ExpectedOutput)).ToListAsync(ct);
        return new ProblemStatement(p.Info, p.Statement, samples);
    }

    public async Task<int> CreateContestAsync(string title, DateTime startsAt, DateTime endsAt, DateTime freezesAt, Guid createdBy, CancellationToken ct)
    {
        var c = new Contest { Title = title, StartsAt = startsAt, EndsAt = endsAt, FreezesAt = freezesAt, CreatedById = createdBy };
        db.Contests.Add(c);
        await db.SaveChangesAsync(ct);
        return c.Id;
    }

    public async Task<bool> DeleteContestAsync(int id, CancellationToken ct)
    {
        // Submissions keep their rows (ContestId becomes null), so remove the contest's own submissions first.
        await db.Submissions.Where(s => s.ContestId == id).ExecuteDeleteAsync(ct);
        return await db.Contests.Where(c => c.Id == id).ExecuteDeleteAsync(ct) > 0;
    }

    public async Task<bool> AddProblemAsync(int contestId, string label, string title, string statement, int timeLimitMs, int memoryLimitKb, IReadOnlyList<NewTest> tests, ProblemOrigin? origin, CancellationToken ct)
    {
        if (await db.ContestProblems.AnyAsync(p => p.ContestId == contestId && p.Label == label, ct)) return false;
        var problem = new Problem { Source = ProblemQueries.ArenaSource, ExternalId = Guid.NewGuid().ToString("N"), Title = title, StatementUrl = origin?.Url ?? $"/contests/{contestId}", Rating = origin?.Rating };
        // Imported problems keep their tags; the problem itself stays hidden from the Problem Library (Source is Arena).
        var names = (origin?.Tags ?? []).Select(t => t.Trim().ToLowerInvariant()).Where(t => t.Length is > 0 and <= 60).Distinct().ToList();
        if (names.Count > 0)
        {
            var known = await db.Tags.Where(t => names.Contains(t.Name)).ToDictionaryAsync(t => t.Name, StringComparer.OrdinalIgnoreCase, ct);
            foreach (var name in names) problem.Tags.Add(known.TryGetValue(name, out var tag) ? tag : new Tag { Name = name });
        }
        var cp = new ContestProblem
        {
            ContestId = contestId, Problem = problem, Label = label, Statement = statement, TimeLimitMs = timeLimitMs, MemoryLimitKb = memoryLimitKb,
            Tests = tests.Select((t, i) => new ContestTestCase { ContestId = contestId, Ordinal = i, Input = t.Input, ExpectedOutput = t.ExpectedOutput, IsSample = t.IsSample }).ToList(),
        };
        db.ContestProblems.Add(cp);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return false; } // lost a race for the same label
        return true;
    }

    public async Task<long> AddSubmissionAsync(Guid userId, int contestId, int problemId, string language, string source, DateTime at, CancellationToken ct)
    {
        var s = new Submission { UserId = userId, ContestId = contestId, ProblemId = problemId, Language = language, SourceCode = source, Verdict = Verdict.Pending, CreatedAt = at };
        db.Submissions.Add(s);
        await db.SaveChangesAsync(ct);
        return s.Id;
    }

    public async Task<JudgeJob?> GetJobAsync(long id, CancellationToken ct)
    {
        var s = await db.Submissions.AsNoTracking().Where(x => x.Id == id && x.Verdict == Verdict.Pending && x.ContestId != null)
            .Select(x => new { x.Id, ContestId = x.ContestId!.Value, x.ProblemId, x.Language, Source = x.SourceCode }).FirstOrDefaultAsync(ct);
        if (s is null || s.Source is null) return null;
        var p = await db.ContestProblems.AsNoTracking().Where(x => x.ContestId == s.ContestId && x.ProblemId == s.ProblemId).Select(x => new { x.TimeLimitMs, x.MemoryLimitKb }).FirstOrDefaultAsync(ct);
        if (p is null) return null;
        var tests = await db.ContestTestCases.AsNoTracking().Where(t => t.ContestId == s.ContestId && t.ProblemId == s.ProblemId).OrderBy(t => t.Ordinal)
            .Select(t => new JudgeTest(t.Input, t.ExpectedOutput)).ToListAsync(ct);
        return new JudgeJob(s.Id, s.ContestId, s.ProblemId, s.Language, s.Source, p.TimeLimitMs, p.MemoryLimitKb, tests);
    }

    public async Task<int?> SetResultAsync(long id, Verdict verdict, decimal? seconds, int? memoryKb, string? detail, CancellationToken ct)
    {
        // Only a still-pending run can be decided, so a duplicate job can never overwrite a result.
        var rows = await db.Submissions.Where(s => s.Id == id && s.Verdict == Verdict.Pending)
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.Verdict, verdict).SetProperty(s => s.ExecutionSeconds, seconds)
                .SetProperty(s => s.MemoryKb, memoryKb).SetProperty(s => s.JudgeDetail, detail), ct);
        return rows == 0 ? null : await db.Submissions.Where(s => s.Id == id).Select(s => s.ContestId).FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<long>> GetPendingIdsAsync(CancellationToken ct) =>
        await db.Submissions.AsNoTracking().Where(s => s.ContestId != null && s.Verdict == Verdict.Pending).OrderBy(s => s.Id).Select(s => s.Id).ToListAsync(ct);

    public async Task<IReadOnlyList<long>> ResetJudgeErrorsAsync(int contestId, CancellationToken ct)
    {
        var ids = await db.Submissions.Where(s => s.ContestId == contestId && s.Verdict == Verdict.Other).Select(s => s.Id).ToListAsync(ct);
        await db.Submissions.Where(s => ids.Contains(s.Id)).ExecuteUpdateAsync(u => u.SetProperty(s => s.Verdict, Verdict.Pending).SetProperty(s => s.JudgeDetail, (string?)null), ct);
        return ids;
    }

    public Task<int> CountRecentAsync(Guid userId, DateTime since, CancellationToken ct) =>
        db.Submissions.CountAsync(s => s.UserId == userId && s.ContestId != null && s.CreatedAt >= since, ct);

    public Task<int> CountPendingAsync(Guid userId, CancellationToken ct) =>
        db.Submissions.CountAsync(s => s.UserId == userId && s.ContestId != null && s.Verdict == Verdict.Pending, ct);

    public Task<int> CountAllPendingAsync(CancellationToken ct) =>
        db.Submissions.CountAsync(s => s.ContestId != null && s.Verdict == Verdict.Pending, ct);

    public async Task<IReadOnlyList<MySubmission>> GetMineAsync(int contestId, Guid userId, CancellationToken ct) =>
        await db.Submissions.AsNoTracking().Where(s => s.ContestId == contestId && s.UserId == userId)
            .OrderByDescending(s => s.CreatedAt).Take(200)
            .Select(s => new MySubmission(s.Id, db.ContestProblems.Where(p => p.ContestId == contestId && p.ProblemId == s.ProblemId).Select(p => p.Label).FirstOrDefault() ?? "?",
                s.Language, s.Verdict, s.ExecutionSeconds, s.JudgeDetail, s.CreatedAt)).ToListAsync(ct);

    public async Task<IReadOnlyList<ScoreSubmission>> GetScoringAsync(int contestId, CancellationToken ct) =>
        await db.Submissions.AsNoTracking().Where(s => s.ContestId == contestId)
            .Select(s => new ScoreSubmission(s.UserId, s.ProblemId, s.Verdict, s.CreatedAt)).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, Participant>> GetParticipantsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct)
    {
        var users = await db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id)).Select(u => new { u.Id, u.DisplayName }).ToListAsync(ct);
        var teams = await db.TeamMembers.AsNoTracking().Where(m => userIds.Contains(m.UserId)).Select(m => new { m.UserId, m.TeamId, m.Team.Name }).ToDictionaryAsync(m => m.UserId, ct);
        return users.ToDictionary(u => u.Id, u => teams.TryGetValue(u.Id, out var t) ? new Participant(u.Id, $"t{t.TeamId}", t.Name) : new Participant(u.Id, $"u{u.Id}", u.DisplayName));
    }
}
