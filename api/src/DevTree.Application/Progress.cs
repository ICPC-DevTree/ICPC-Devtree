using DevTree.Domain;

namespace DevTree.Application;

public record ImportedSubmission(string ExternalId, ImportedProblem Problem, Verdict Verdict, string Language, decimal? ExecutionSeconds, DateTime CreatedAt);

// One stored submission together with what the statistics need about its problem.
public record SubmissionRow(int ProblemId, Verdict Verdict, DateTime CreatedAt, int? Rating, IReadOnlyList<string> Tags);

public record RatingBucket(int? Rating, int Solved);
public record TopicStat(string Topic, int Solved, int Attempted);
public record WeakTopic(string Topic, string Reason);
public record DayActivity(DateOnly Date, int Submissions, int Solved);

public record ProgressSummary(
    int Solved, int Attempted, int Submissions, int CurrentStreak, int LongestStreak,
    IReadOnlyList<RatingBucket> ByRating, IReadOnlyList<TopicStat> ByTopic,
    IReadOnlyList<WeakTopic> WeakTopics, IReadOnlyList<DayActivity> Last30Days, int TargetRating);

public interface ISubmissionStore
{
    Task<string?> GetHandleAsync(Guid userId, CancellationToken ct);

    // Saves nothing if the user's handle is no longer the one the data was fetched for.
    Task<int> SaveSubmissionsAsync(Guid userId, string handle, IReadOnlyList<ImportedSubmission> submissions, CancellationToken ct);

    Task ClearImportedAsync(Guid userId, CancellationToken ct);
    Task<IReadOnlyList<SubmissionRow>> GetRowsAsync(Guid userId, CancellationToken ct);

    // Codeforces problems in a rating window that the user has not solved.
    Task<IReadOnlyList<ProblemItem>> GetUnsolvedAsync(Guid userId, int minRating, int maxRating, CancellationToken ct);

    // Hand-marked solves (no Codeforces handle needed). False when the problem does not exist or is a contest problem.
    Task<bool> MarkSolvedAsync(Guid userId, int problemId, CancellationToken ct);

    // Removes only the hand-marked solve; imported Codeforces submissions are never touched.
    Task UnmarkSolvedAsync(Guid userId, int problemId, CancellationToken ct);

    Task<IReadOnlyList<int>> GetSolvedProblemIdsAsync(Guid userId, CancellationToken ct);
}

public static class ProgressCalculator
{
    // Used to suggest practice when there is little data about a topic.
    public static readonly string[] CoreTopics =
        ["implementation", "math", "greedy", "dp", "data structures", "graphs", "binary search", "strings"];

    public static ProgressSummary Summarize(IReadOnlyList<SubmissionRow> rows, DateTime utcNow, int utcOffsetMinutes)
    {
        var offset = TimeSpan.FromMinutes(utcOffsetMinutes);
        DateOnly Day(DateTime utc) => DateOnly.FromDateTime(utc + offset);

        var problems = rows.GroupBy(r => r.ProblemId).Select(g => new
        {
            g.First().Rating,
            g.First().Tags,
            // The first accepted submission is when the problem counts as solved.
            SolvedAt = g.Where(r => r.Verdict == Verdict.Accepted).Select(r => (DateTime?)r.CreatedAt).Min(),
        }).ToList();
        var solved = problems.Where(p => p.SolvedAt is not null).ToList();

        var byRating = solved
            .GroupBy(p => p.Rating is { } r ? r / 200 * 200 : (int?)null)
            .OrderBy(g => g.Key is null).ThenBy(g => g.Key)
            .Select(g => new RatingBucket(g.Key, g.Count()))
            .ToList();

        var byTopic = problems
            .SelectMany(p => p.Tags.Select(tag => (tag, ok: p.SolvedAt is not null)))
            .GroupBy(x => x.tag)
            .Select(g => new TopicStat(g.Key, g.Count(x => x.ok), g.Count()))
            .OrderByDescending(t => t.Solved).ThenBy(t => t.Topic)
            .ToList();

        var solvedDays = solved.Select(p => Day(p.SolvedAt!.Value)).ToHashSet();
        var today = Day(utcNow);

        // A streak stays alive until a whole day passes without a solve.
        var current = 0;
        for (var d = solvedDays.Contains(today) ? today : today.AddDays(-1); solvedDays.Contains(d); d = d.AddDays(-1))
            current++;

        int longest = 0, run = 0;
        DateOnly? previous = null;
        foreach (var d in solvedDays.Order())
        {
            run = previous?.AddDays(1) == d ? run + 1 : 1;
            longest = Math.Max(longest, run);
            previous = d;
        }

        var submissionsPerDay = rows.GroupBy(r => Day(r.CreatedAt)).ToDictionary(g => g.Key, g => g.Count());
        var solvesPerDay = solved.GroupBy(p => Day(p.SolvedAt!.Value)).ToDictionary(g => g.Key, g => g.Count());
        var last30 = Enumerable.Range(0, 30)
            .Select(i => today.AddDays(i - 29))
            .Select(d => new DayActivity(d, submissionsPerDay.GetValueOrDefault(d), solvesPerDay.GetValueOrDefault(d)))
            .ToList();

        return new ProgressSummary(
            solved.Count, problems.Count, rows.Count, current, longest,
            byRating, byTopic, FindWeakTopics(byTopic), last30,
            TargetRating(solved.OrderByDescending(p => p.SolvedAt).Select(p => p.Rating)));
    }

    public static IReadOnlyList<VerdictStats.VerdictCount> CountVerdicts(IEnumerable<SubmissionRow> rows) =>
        rows.GroupBy(r => r.Verdict)
            .OrderByDescending(g => g.Count())
            .Select(g => new VerdictStats.VerdictCount(g.Key.ToString(), g.Count()))
            .ToList();

    private static List<WeakTopic> FindWeakTopics(List<TopicStat> topics)
    {
        var weak = topics
            .Where(t => t.Attempted >= 3 && t.Solved * 10 < t.Attempted * 7)
            .OrderBy(t => (double)t.Solved / t.Attempted).ThenByDescending(t => t.Attempted)
            .Take(3)
            .Select(t => new WeakTopic(t.Topic, $"solved {t.Solved} of {t.Attempted} tried"))
            .ToList();

        var solved = topics.ToDictionary(t => t.Topic, t => t.Solved);
        weak.AddRange(CoreTopics
            .Where(c => weak.All(w => w.Topic != c))
            .OrderBy(c => solved.GetValueOrDefault(c))
            .Take(5 - weak.Count)
            .Select(c => new WeakTopic(c, solved.GetValueOrDefault(c) is var n && n == 0 ? "none solved yet" : $"only {n} solved")));
        return weak;
    }

    // Median rating of the last 50 rated solves, plus a small stretch.
    private static int TargetRating(IEnumerable<int?> newestFirst)
    {
        var recent = newestFirst.OfType<int>().Take(50).Order().ToList();
        return recent.Count == 0 ? 800 : Math.Clamp((recent[recent.Count / 2] + 100) / 100 * 100, 800, 3500);
    }

    // Weak topics first, then closest to the target rating.
    public static IReadOnlyList<ProblemItem> Recommend(IEnumerable<ProblemItem> unsolved, ProgressSummary summary, int count = 8)
    {
        var weak = summary.WeakTopics.Select(w => w.Topic).ToHashSet();
        return unsolved
            .OrderByDescending(p => p.Tags.Any(weak.Contains))
            .ThenBy(p => Math.Abs((p.Rating ?? 0) - summary.TargetRating))
            .ThenByDescending(p => p.Id)
            .Take(count)
            .ToList();
    }
}
