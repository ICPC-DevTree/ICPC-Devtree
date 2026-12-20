using DevTree.Application;
using DevTree.Domain;

namespace DevTree.Tests;

internal static class TestData
{
    public static readonly DateTime Now = new(2026, 12, 18, 12, 0, 0, DateTimeKind.Utc);

    public static SubmissionRow Row(int problemId, Verdict verdict, int daysAgo, int? rating = 800, params string[] tags) =>
        new(problemId, verdict, Now.AddDays(-daysAgo), rating, tags);

    public static ProblemItem Item(int id, int? rating, params string[] tags) =>
        new(id, "Codeforces", $"{id}A", $"Problem {id}", null, rating, "https://codeforces.com/x", tags.ToList(), false);
}

// An in-memory ISubmissionStore for logic tests. The real one is tested against EF in StoreTests.
internal sealed class FakeSubmissionStore(IReadOnlyList<SubmissionRow> rows, IReadOnlyList<ProblemItem>? unsolved = null) : ISubmissionStore
{
    public Task<string?> GetHandleAsync(Guid userId, CancellationToken ct) => Task.FromResult<string?>(null);
    public Task<int> SaveSubmissionsAsync(Guid userId, string handle, IReadOnlyList<ImportedSubmission> submissions, CancellationToken ct) => Task.FromResult(0);
    public Task ClearImportedAsync(Guid userId, CancellationToken ct) => Task.CompletedTask;
    public Task<IReadOnlyList<SubmissionRow>> GetRowsAsync(Guid userId, CancellationToken ct) => Task.FromResult(rows);
    public Task<IReadOnlyList<ProblemItem>> GetUnsolvedAsync(Guid userId, int minRating, int maxRating, CancellationToken ct) =>
        Task.FromResult(unsolved ?? Array.Empty<ProblemItem>());
    public Task<bool> MarkSolvedAsync(Guid userId, int problemId, CancellationToken ct) => Task.FromResult(true);
    public Task UnmarkSolvedAsync(Guid userId, int problemId, CancellationToken ct) => Task.CompletedTask;
    public Task<IReadOnlyList<int>> GetSolvedProblemIdsAsync(Guid userId, CancellationToken ct) => Task.FromResult<IReadOnlyList<int>>([]);
}
