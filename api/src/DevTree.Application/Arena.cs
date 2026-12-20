using System.Text;
using DevTree.Domain;

namespace DevTree.Application;

// RunBacklogLimit: the editor's Run button pauses while this many contest submissions are waiting to be judged (judging goes first).
public record ArenaOptions(bool Enabled, int Workers, int MaxSourceBytes, TimeSpan Cooldown, int MaxPendingPerUser, int MaxConcurrentRuns = 4,
    int RunBacklogLimit = 20, int MaxStdinBytes = 100_000);

public record ContestInfo(int Id, string Title, DateTime StartsAt, DateTime EndsAt, DateTime FreezesAt, Guid CreatedById);
public record ContestProblemInfo(int ProblemId, string Label, string Title, int TimeLimitMs, int MemoryLimitKb);
public record SampleTest(string Input, string ExpectedOutput);
public record ProblemStatement(ContestProblemInfo Problem, string Statement, IReadOnlyList<SampleTest> Samples);
public record NewTest(string Input, string ExpectedOutput, bool IsSample);
public record JudgeTest(string Input, string ExpectedOutput);
public record JudgeJob(long Id, int ContestId, int ProblemId, string Language, string Source, int TimeLimitMs, int MemoryLimitKb, IReadOnlyList<JudgeTest> Tests);
public record ScoreSubmission(Guid UserId, int ProblemId, Verdict Verdict, DateTime At);
public record Participant(Guid UserId, string Key, string Name);
public record MySubmission(long Id, string Label, string Language, Verdict Verdict, decimal? Seconds, string? Detail, DateTime At);

public interface IArenaStore
{
    Task<IReadOnlyList<ContestInfo>> ListContestsAsync(CancellationToken ct);
    Task<ContestInfo?> GetContestAsync(int id, CancellationToken ct);
    Task<IReadOnlyList<ContestProblemInfo>> GetProblemsAsync(int contestId, CancellationToken ct);
    Task<ProblemStatement?> GetStatementAsync(int contestId, string label, CancellationToken ct);
    Task<int> CreateContestAsync(string title, DateTime startsAt, DateTime endsAt, DateTime freezesAt, Guid createdBy, CancellationToken ct);
    Task<bool> DeleteContestAsync(int id, CancellationToken ct);
    // false when the label is already used in this contest.
    Task<bool> AddProblemAsync(int contestId, string label, string title, string statement, int timeLimitMs, int memoryLimitKb, IReadOnlyList<NewTest> tests, ProblemOrigin? origin, CancellationToken ct);

    Task<long> AddSubmissionAsync(Guid userId, int contestId, int problemId, string language, string source, DateTime at, CancellationToken ct);
    Task<JudgeJob?> GetJobAsync(long submissionId, CancellationToken ct); // null unless still Pending
    Task<int?> SetResultAsync(long submissionId, Verdict verdict, decimal? seconds, int? memoryKb, string? detail, CancellationToken ct); // returns contest id if it changed
    Task<IReadOnlyList<long>> GetPendingIdsAsync(CancellationToken ct);
    Task<IReadOnlyList<long>> ResetJudgeErrorsAsync(int contestId, CancellationToken ct);
    Task<int> CountRecentAsync(Guid userId, DateTime since, CancellationToken ct);
    Task<int> CountPendingAsync(Guid userId, CancellationToken ct);
    // Contest submissions of everybody that wait for a verdict: how long the judging queue is.
    Task<int> CountAllPendingAsync(CancellationToken ct);
    Task<IReadOnlyList<MySubmission>> GetMineAsync(int contestId, Guid userId, CancellationToken ct);
    Task<IReadOnlyList<ScoreSubmission>> GetScoringAsync(int contestId, CancellationToken ct);
    // A team competes as one entry; a student without a team competes alone.
    Task<IReadOnlyDictionary<Guid, Participant>> GetParticipantsAsync(IReadOnlyCollection<Guid> userIds, CancellationToken ct);
}

public interface IScoreboardNotifier { Task ChangedAsync(int contestId, CancellationToken ct); }

public record JudgeRequest(string Source, int LanguageId, string Stdin, string ExpectedOutput, double CpuSeconds, int MemoryKb);
public record JudgeResult(int StatusId, string? CompileOutput, double? Seconds, int? MemoryKb);

public class Judge0Exception(string message, bool transient) : Exception(message)
{
    public bool Transient => transient;
}

public interface IJudge0Client
{
    Task<string> CreateAsync(JudgeRequest request, CancellationToken ct);
    Task<JudgeResult> GetAsync(string token, CancellationToken ct);
}

public static class ArenaLanguages
{
    // Judge0 CE default language ids: C++ (GCC 9.2.0), Python (3.8.1), Java (OpenJDK 13.0.1, file must be Main).
    public static readonly IReadOnlyDictionary<string, int> Ids = new Dictionary<string, int> { ["cpp"] = 54, ["python"] = 71, ["java"] = 62 };
}

public static class Judge0Status
{
    // 1 queued, 2 processing, 3 accepted, 4 wrong answer, 5 time limit, 6 compile error, 7-12 runtime errors, 13 internal error, 14 exec format error.
    public static bool Finished(int id) => id >= 3;
    public static Verdict ToVerdict(int id) => id switch
    {
        3 => Verdict.Accepted,
        4 => Verdict.WrongAnswer,
        5 => Verdict.TimeLimit,
        6 => Verdict.CompileError,
        >= 7 and <= 12 => Verdict.RuntimeError,
        _ => Verdict.Other, // judge-side failure: never counted against the contestant
    };
}

// Runs one submission against every test, in order, and stops at the first failure (ICPC style).
public class SubmissionJudge(IArenaStore store, IJudge0Client judge, TimeSpan pollInterval, TimeSpan maxWait)
{
    public const int MaxDetail = 1500;

    // Returns the contest id when the result was stored, so the caller can refresh the scoreboard.
    public async Task<int?> JudgeAsync(long submissionId, CancellationToken ct)
    {
        var job = await store.GetJobAsync(submissionId, ct);
        if (job is null) return null;

        var languageId = ArenaLanguages.Ids[job.Language];
        var result = Verdict.Accepted;
        double seconds = 0; int memory = 0; string? detail = null;

        foreach (var test in job.Tests)
        {
            var token = await judge.CreateAsync(new JudgeRequest(job.Source, languageId, test.Input, test.ExpectedOutput, job.TimeLimitMs / 1000.0, job.MemoryLimitKb), ct);
            var r = await WaitAsync(token, ct);
            seconds = Math.Max(seconds, r.Seconds ?? 0);
            memory = Math.Max(memory, r.MemoryKb ?? 0);
            var verdict = Judge0Status.ToVerdict(r.StatusId);
            if (verdict == Verdict.Accepted) continue;
            result = verdict;
            // Only compiler output is shown; program output and test data are never returned.
            if (verdict == Verdict.CompileError) detail = Judge0Sanitizer.Clean(r.CompileOutput, MaxDetail);
            if (verdict == Verdict.Other) detail = "The judge had an internal error. A coach can rejudge.";
            break;
        }
        return await store.SetResultAsync(submissionId, result, (decimal)Math.Round(seconds, 3), memory, detail, ct);
    }

    private async Task<JudgeResult> WaitAsync(string token, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + maxWait;
        while (true)
        {
            var r = await judge.GetAsync(token, ct);
            if (Judge0Status.Finished(r.StatusId)) return r;
            if (DateTime.UtcNow > deadline) throw new Judge0Exception("Judge0 did not finish in time.", transient: true);
            await Task.Delay(pollInterval, ct);
        }
    }
}

public record Cell(string Label, string State, int Tries, int? Minute); // State: solved, failed, pending or none
public record BoardRow(int Rank, string Name, int Solved, int Penalty, IReadOnlyList<Cell> Cells);
public record Board(bool Frozen, IReadOnlyList<string> Problems, IReadOnlyList<BoardRow> Rows);

public static class ArenaScoring
{
    public const int WrongPenaltyMinutes = 20;

    public static string StateOf(ContestInfo c, DateTime now) =>
        now < c.StartsAt ? "upcoming" : now >= c.EndsAt ? "ended" : now >= c.FreezesAt ? "frozen" : "running";

    // ICPC rules: rank by problems solved, then total penalty. A solved problem costs the minutes from the
    // start to the first accepted run plus 20 for every earlier rejected run. Compile errors and judge errors
    // cost nothing. Runs after the first accepted one are ignored. While the board is frozen, every run
    // sent at or after the freeze time shows only as pending, whatever its verdict.
    public static Board Compute(ContestInfo c, IReadOnlyList<(int ProblemId, string Label)> problems,
        IEnumerable<ScoreSubmission> submissions, IReadOnlyDictionary<Guid, Participant> who, DateTime now, bool showLive)
    {
        var frozen = !showLive && now >= c.FreezesAt && now < c.EndsAt;
        var rows = new List<(string Name, int Solved, int Penalty, List<Cell> Cells)>();

        var byEntry = submissions
            .Where(s => s.UserId != c.CreatedById && s.At >= c.StartsAt && s.At <= c.EndsAt && who.ContainsKey(s.UserId))
            .GroupBy(s => who[s.UserId].Key);

        foreach (var entry in byEntry)
        {
            var name = who[entry.First().UserId].Name;
            int solved = 0, penalty = 0;
            var cells = new List<Cell>();
            foreach (var (problemId, label) in problems)
            {
                int tries = 0, pending = 0;
                int? solvedAt = null;
                foreach (var s in entry.Where(x => x.ProblemId == problemId).OrderBy(x => x.At))
                {
                    if (solvedAt is not null) break;
                    if (frozen && s.At >= c.FreezesAt) { pending++; continue; }
                    if (s.Verdict == Verdict.Pending) { pending++; continue; }
                    if (pending > 0) { pending++; continue; } // an earlier run is undecided, so this one cannot be scored yet
                    switch (s.Verdict)
                    {
                        case Verdict.Accepted: solvedAt = (int)(s.At - c.StartsAt).TotalMinutes; break;
                        case Verdict.CompileError or Verdict.Other: break;
                        default: tries++; break;
                    }
                }
                if (solvedAt is { } minute)
                {
                    solved++; penalty += minute + WrongPenaltyMinutes * tries;
                    cells.Add(new Cell(label, "solved", tries + 1, minute));
                }
                else cells.Add(new Cell(label, pending > 0 ? "pending" : tries > 0 ? "failed" : "none", tries + pending, null));
            }
            rows.Add((name, solved, penalty, cells));
        }

        var ordered = rows.OrderByDescending(r => r.Solved).ThenBy(r => r.Penalty).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var result = new List<BoardRow>();
        for (var i = 0; i < ordered.Count; i++)
        {
            var r = ordered[i];
            var rank = i > 0 && ordered[i - 1].Solved == r.Solved && ordered[i - 1].Penalty == r.Penalty ? result[i - 1].Rank : i + 1;
            result.Add(new BoardRow(rank, r.Name, r.Solved, r.Penalty, r.Cells));
        }
        return new Board(frozen, problems.Select(p => p.Label).ToList(), result);
    }
}
