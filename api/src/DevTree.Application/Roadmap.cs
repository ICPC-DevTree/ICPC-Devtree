using DevTree.Domain;

namespace DevTree.Application;

// One topic as the roadmap logic sees it: how many problems the student solved in it, and what it builds on.
public record TopicNode(string Topic, int Solved, IReadOnlyList<string> Prerequisites);

public record SolvedProblemTags(int ProblemId, IReadOnlyList<string> Tags);

public record RoadmapTopic(
    string Topic, int Solved, bool Unlocked, bool Covered, IReadOnlyList<string> Prerequisites, IReadOnlyList<string> Missing);

// Source is "graph" (Memgraph answered) or "sql" (computed in memory). Degraded means the graph was expected but unreachable.
public record Roadmap(
    string Source, bool Degraded, string? NextTopic, string Reason, IReadOnlyList<RoadmapTopic> Topics, IReadOnlyList<ProblemItem> Problems);

public class GraphUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public interface ITopicGraph
{
    // Loads the topic graph for one student (Memgraph in production). Throws GraphUnavailableException when it cannot.
    Task<IReadOnlyList<TopicNode>> LoadAsync(Guid studentId, IReadOnlyList<SolvedProblemTags> solved, CancellationToken ct);
}

// The topic graph itself. Topic names are the Codeforces tags, so imported problems line up with it.
public static class TopicCatalog
{
    public static readonly string[] Topics =
    [
        "implementation", "math", "brute force", "sortings", "strings", "bitmasks", "greedy", "binary search",
        "two pointers", "data structures", "number theory", "combinatorics", "geometry", "constructive algorithms",
        "dp", "dfs and similar", "graphs", "trees", "shortest paths", "dsu",
    ];

    // (From, To): From is a prerequisite of To.
    public static readonly (string From, string To)[] Edges =
    [
        ("implementation", "brute force"), ("implementation", "sortings"), ("implementation", "strings"),
        ("implementation", "bitmasks"), ("implementation", "dfs and similar"),
        ("math", "number theory"), ("math", "combinatorics"), ("math", "geometry"),
        ("sortings", "greedy"), ("sortings", "binary search"), ("sortings", "two pointers"), ("sortings", "data structures"),
        ("greedy", "constructive algorithms"), ("greedy", "dp"), ("brute force", "dp"),
        ("dfs and similar", "graphs"), ("dfs and similar", "trees"), ("graphs", "shortest paths"),
        ("data structures", "dsu"),
    ];

    public static IReadOnlyList<string> PrerequisitesOf(string topic) =>
        Edges.Where(e => e.To == topic).Select(e => e.From).ToList();

    // The in-memory version of what Memgraph computes: solved problems per topic, with the prerequisites attached.
    public static IReadOnlyList<TopicNode> Count(IReadOnlyList<SolvedProblemTags> solved)
    {
        var counts = Topics.ToDictionary(t => t, _ => 0);
        foreach (var problem in solved)
            foreach (var tag in problem.Tags.Distinct())
                if (counts.ContainsKey(tag)) counts[tag]++;
        return Topics.Select(t => new TopicNode(t, counts[t], PrerequisitesOf(t))).ToList();
    }
}

public static class RoadmapLogic
{
    // Solved problems needed in a topic before the topics that build on it open up.
    public const int CoveredAt = 3;

    // From here on a topic is no longer the weakest link.
    public const int MasteredAt = 10;

    public static IReadOnlyList<RoadmapTopic> Evaluate(IReadOnlyList<TopicNode> nodes)
    {
        var solved = nodes.ToDictionary(n => n.Topic, n => n.Solved);
        return nodes.Select(n =>
        {
            var missing = n.Prerequisites
                .Where(p => solved.GetValueOrDefault(p) < CoveredAt)
                .Order(StringComparer.Ordinal).ToList();
            return new RoadmapTopic(
                n.Topic, n.Solved, missing.Count == 0, n.Solved >= CoveredAt,
                n.Prerequisites.Order(StringComparer.Ordinal).ToList(), missing);
        }).ToList();
    }

    // The weakest topic whose prerequisites are covered. Ties go to the more basic topic, then to the name.
    public static (string? Topic, string Reason) Pick(IReadOnlyList<RoadmapTopic> topics)
    {
        var next = topics
            .Where(t => t.Unlocked && t.Solved < MasteredAt)
            .OrderBy(t => t.Solved).ThenBy(t => t.Prerequisites.Count).ThenBy(t => t.Topic, StringComparer.Ordinal)
            .FirstOrDefault();
        if (next is null) return (null, "You have mastered every topic that is open to you. Pick any problem you like.");

        var reason = next.Prerequisites.Count == 0
            ? $"You have solved {next.Solved} in {next.Topic}, and it needs nothing else first."
            : $"You have covered {string.Join(", ", next.Prerequisites)}, and solved only {next.Solved} in {next.Topic}.";
        return (next.Topic, reason);
    }
}

// Orchestrates one roadmap: graph first, the in-memory calculation when the graph is missing or down.
public class RoadmapService(ISubmissionStore store, ITopicGraph? graph = null, TimeProvider? clock = null)
{
    public async Task<Roadmap> BuildAsync(Guid userId, CancellationToken ct)
    {
        var rows = await store.GetRowsAsync(userId, ct);
        var solved = rows
            .Where(r => r.Verdict == Verdict.Accepted)
            .GroupBy(r => r.ProblemId)
            .Select(g => new SolvedProblemTags(g.Key, g.First().Tags))
            .ToList();

        IReadOnlyList<TopicNode> nodes;
        var source = "sql";
        var degraded = false;
        if (graph is null)
            nodes = TopicCatalog.Count(solved);
        else
        {
            try
            {
                nodes = await graph.LoadAsync(userId, solved, ct);
                source = "graph";
            }
            catch (GraphUnavailableException)
            {
                nodes = TopicCatalog.Count(solved);
                degraded = true;
            }
        }

        var topics = RoadmapLogic.Evaluate(nodes);
        var (next, reason) = RoadmapLogic.Pick(topics);
        IReadOnlyList<ProblemItem> problems = next is null ? Array.Empty<ProblemItem>() : await RecommendAsync(userId, next, rows, ct);
        return new Roadmap(source, degraded, next, reason, topics, problems);
    }

    private async Task<IReadOnlyList<ProblemItem>> RecommendAsync(Guid userId, string topic, IReadOnlyList<SubmissionRow> rows, CancellationToken ct)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;
        var target = ProgressCalculator.Summarize(rows, now, 0).TargetRating;
        var unsolved = await store.GetUnsolvedAsync(userId, Math.Max(0, target - 300), target + 300, ct);
        return unsolved
            .Where(p => p.Tags.Contains(topic))
            .OrderBy(p => Math.Abs((p.Rating ?? 0) - target)).ThenBy(p => p.Id)
            .Take(5)
            .ToList();
    }
}

public record ResourceLink(string Title, string Url, string Source);

public class ResourcesUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public interface ILearningResources
{
    // Web results for one of the known topics. Throws ResourcesUnavailableException when the search service fails.
    Task<IReadOnlyList<ResourceLink>> FindAsync(string topic, CancellationToken ct);
}
