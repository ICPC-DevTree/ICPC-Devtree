using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure;

public class EfSubmissionStore(DevTreeDbContext db, IProblemStore problems) : ISubmissionStore
{
    // Hand-marked solves are Accepted submissions with this language and no Codeforces id.
    public const string ManualLanguage = "manual";

    public Task<string?> GetHandleAsync(Guid userId, CancellationToken ct) =>
        db.Users.Where(u => u.Id == userId).Select(u => u.CodeforcesHandle).FirstOrDefaultAsync(ct);

    public async Task<int> SaveSubmissionsAsync(Guid userId, string handle, IReadOnlyList<ImportedSubmission> submissions, CancellationToken ct)
    {
        // Make sure every submitted problem is in the library.
        await problems.ImportAsync(submissions.Select(s => s.Problem).DistinctBy(p => p.ExternalId).ToList(), ct);

        var ids = submissions.Select(s => s.Problem.ExternalId).Distinct().ToList();
        var problemIds = await db.Problems
            .Where(p => p.Source == "Codeforces" && ids.Contains(p.ExternalId))
            .ToDictionaryAsync(p => p.ExternalId, p => p.Id, StringComparer.OrdinalIgnoreCase, ct);
        var known = (await db.Submissions
            .Where(s => s.UserId == userId && s.ExternalId != null)
            .Select(s => s.ExternalId!)
            .ToListAsync(ct)).ToHashSet();

        // The handle may have changed while we were downloading.
        if (!string.Equals(await GetHandleAsync(userId, ct), handle, StringComparison.OrdinalIgnoreCase)) return 0;

        var added = submissions.Where(s => !known.Contains(s.ExternalId)).Select(s => new Submission
        {
            UserId = userId,
            ProblemId = problemIds[s.Problem.ExternalId],
            ExternalId = s.ExternalId,
            Verdict = s.Verdict,
            Language = s.Language,
            ExecutionSeconds = s.ExecutionSeconds,
            CreatedAt = s.CreatedAt,
        }).ToList();
        db.Submissions.AddRange(added);
        await db.SaveChangesAsync(ct);
        return added.Count;
    }

    public Task ClearImportedAsync(Guid userId, CancellationToken ct) =>
        db.Submissions.Where(s => s.UserId == userId && s.ExternalId != null).ExecuteDeleteAsync(ct);

    public async Task<IReadOnlyList<SubmissionRow>> GetRowsAsync(Guid userId, CancellationToken ct)
    {
        var submissions = await db.Submissions.AsNoTracking()
            .Where(s => s.UserId == userId && s.ContestId == null)
            .Select(s => new { s.ProblemId, s.Verdict, s.CreatedAt })
            .ToListAsync(ct);
        var ids = submissions.Select(s => s.ProblemId).Distinct().ToList();
        var details = await db.Problems.AsNoTracking()
            .Where(p => ids.Contains(p.Id))
            .Select(p => new { p.Id, p.Rating, Tags = p.Tags.Select(t => t.Name).ToList() })
            .ToDictionaryAsync(p => p.Id, ct);

        return submissions
            .Select(s => new SubmissionRow(s.ProblemId, s.Verdict, s.CreatedAt, details[s.ProblemId].Rating, details[s.ProblemId].Tags))
            .ToList();
    }

    public async Task<bool> MarkSolvedAsync(Guid userId, int problemId, CancellationToken ct)
    {
        // Contest problems are secret until their contest starts, so they cannot be marked from the library.
        if (!await db.Problems.AnyAsync(p => p.Id == problemId && p.Source != ProblemQueries.ArenaSource, ct)) return false;

        var already = await db.Submissions.AnyAsync(s => s.UserId == userId && s.ProblemId == problemId
            && s.ExternalId == null && s.ContestId == null && s.Language == ManualLanguage && s.Verdict == Verdict.Accepted, ct);
        if (!already)
        {
            db.Submissions.Add(new Submission { UserId = userId, ProblemId = problemId, Verdict = Verdict.Accepted, Language = ManualLanguage });
            await db.SaveChangesAsync(ct);
        }
        return true;
    }

    public async Task UnmarkSolvedAsync(Guid userId, int problemId, CancellationToken ct)
    {
        var manual = await db.Submissions
            .Where(s => s.UserId == userId && s.ProblemId == problemId && s.ExternalId == null && s.ContestId == null && s.Language == ManualLanguage)
            .ToListAsync(ct);
        if (manual.Count == 0) return;
        db.Submissions.RemoveRange(manual);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<int>> GetSolvedProblemIdsAsync(Guid userId, CancellationToken ct) =>
        await db.Submissions.AsNoTracking()
            .Where(s => s.UserId == userId && s.ContestId == null && s.Verdict == Verdict.Accepted)
            .Select(s => s.ProblemId).Distinct().ToListAsync(ct);

    public async Task<IReadOnlyList<ProblemItem>> GetUnsolvedAsync(Guid userId, int minRating, int maxRating, CancellationToken ct) =>
        await db.Problems.AsNoTracking()
            .Where(p => p.Source == "Codeforces" && p.Rating >= minRating && p.Rating <= maxRating
                && !db.Submissions.Any(s => s.UserId == userId && s.ProblemId == p.Id && s.Verdict == Verdict.Accepted))
            .OrderByDescending(p => p.Id)
            .Take(1000)
            .Select(ProblemQueries.ToItem)
            .ToListAsync(ct);
}
