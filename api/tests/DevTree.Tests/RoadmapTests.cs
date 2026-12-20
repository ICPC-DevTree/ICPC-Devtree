using DevTree.Application;
using DevTree.Domain;
using static DevTree.Tests.TestData;

namespace DevTree.Tests;

public class TopicCatalogTests
{
    [Fact]
    public void Every_prerequisite_edge_connects_two_known_topics()
    {
        foreach (var (pre, next) in TopicCatalog.Edges)
        {
            Assert.Contains(pre, TopicCatalog.Topics);
            Assert.Contains(next, TopicCatalog.Topics);
        }
    }

    [Fact]
    public void Topics_are_unique()
    {
        Assert.Equal(TopicCatalog.Topics.Length, TopicCatalog.Topics.Distinct().Count());
    }

    [Fact]
    public void The_prerequisite_graph_has_no_cycle()
    {
        // Kahn's algorithm: a topic order exists only if there is no cycle.
        var remaining = TopicCatalog.Topics.ToDictionary(t => t, t => TopicCatalog.PrerequisitesOf(t).Count);
        var queue = new Queue<string>(remaining.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        var visited = 0;
        while (queue.Count > 0)
        {
            var topic = queue.Dequeue();
            visited++;
            foreach (var (_, to) in TopicCatalog.Edges.Where(e => e.From == topic))
                if (--remaining[to] == 0) queue.Enqueue(to);
        }
        Assert.Equal(TopicCatalog.Topics.Length, visited);
    }

    [Fact]
    public void Solved_problems_are_counted_once_per_topic()
    {
        var nodes = TopicCatalog.Count([new SolvedProblemTags(1, ["dp", "dp", "greedy"]), new SolvedProblemTags(2, ["dp", "unknown tag"])]);

        Assert.Equal(2, nodes.Single(n => n.Topic == "dp").Solved);
        Assert.Equal(1, nodes.Single(n => n.Topic == "greedy").Solved);
        Assert.DoesNotContain(nodes, n => n.Topic == "unknown tag");
    }
}

public class RoadmapLogicTests
{
    private static IReadOnlyList<RoadmapTopic> Evaluate(params (string Topic, int Solved)[] solved)
    {
        var counts = solved.ToDictionary(s => s.Topic, s => s.Solved);
        return RoadmapLogic.Evaluate(TopicCatalog.Topics
            .Select(t => new TopicNode(t, counts.GetValueOrDefault(t), TopicCatalog.PrerequisitesOf(t))).ToList());
    }

    [Fact]
    public void A_new_student_starts_with_a_topic_that_needs_nothing_else()
    {
        var (topic, _) = RoadmapLogic.Pick(Evaluate());

        Assert.Equal("implementation", topic);
    }

    [Fact]
    public void A_topic_stays_locked_until_its_prerequisites_are_covered()
    {
        var topics = Evaluate(("implementation", RoadmapLogic.CoveredAt));
        var dp = topics.Single(t => t.Topic == "dp");

        Assert.False(dp.Unlocked);
        Assert.Equal(["brute force", "greedy"], dp.Missing.ToArray());
        Assert.NotEqual("dp", RoadmapLogic.Pick(topics).Topic);
    }

    [Fact]
    public void A_topic_opens_once_every_prerequisite_has_enough_solved_problems()
    {
        var topics = Evaluate(("implementation", 5), ("sortings", 3), ("brute force", 3), ("greedy", 3));
        var dp = topics.Single(t => t.Topic == "dp");

        Assert.True(dp.Unlocked);
        Assert.Empty(dp.Missing);
    }

    [Fact]
    public void The_weakest_open_topic_is_chosen()
    {
        // Everything open has 4 solved except "strings" with 1.
        var solved = TopicCatalog.Topics.Select(t => (t, 4)).Where(x => x.t != "strings").Append(("strings", 1)).ToArray();

        Assert.Equal("strings", RoadmapLogic.Pick(Evaluate(solved)).Topic);
    }

    [Fact]
    public void A_locked_topic_is_never_chosen_even_when_it_is_the_weakest()
    {
        // "shortest paths" has 0 solved but needs "graphs", which has 0.
        var solved = TopicCatalog.Topics.Where(t => t != "shortest paths" && t != "graphs").Select(t => (t, 4)).ToArray();

        var pick = RoadmapLogic.Pick(Evaluate(solved)).Topic;

        Assert.Equal("graphs", pick);
    }

    [Fact]
    public void When_everything_open_is_mastered_there_is_no_next_topic()
    {
        var all = TopicCatalog.Topics.Select(t => (t, RoadmapLogic.MasteredAt)).ToArray();

        var (topic, reason) = RoadmapLogic.Pick(Evaluate(all));

        Assert.Null(topic);
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }
}

public class RoadmapServiceTests
{
    private sealed class FakeGraph(Func<IReadOnlyList<TopicNode>> load) : ITopicGraph
    {
        public Task<IReadOnlyList<TopicNode>> LoadAsync(Guid studentId, IReadOnlyList<SolvedProblemTags> solved, CancellationToken ct) =>
            Task.FromResult(load());
    }

    private sealed class DownGraph : ITopicGraph
    {
        public Task<IReadOnlyList<TopicNode>> LoadAsync(Guid studentId, IReadOnlyList<SolvedProblemTags> solved, CancellationToken ct) =>
            throw new GraphUnavailableException("down");
    }

    private static readonly IReadOnlyList<ProblemItem> Unsolved =
    [
        Item(1, 800, "math"), Item(2, 900, "implementation"), Item(3, 1900, "implementation"), Item(4, 800, "implementation"),
    ];

    [Fact]
    public async Task Without_a_graph_the_roadmap_is_computed_in_memory()
    {
        var service = new RoadmapService(new FakeSubmissionStore([], Unsolved));

        var roadmap = await service.BuildAsync(Guid.NewGuid(), default);

        Assert.Equal("sql", roadmap.Source);
        Assert.False(roadmap.Degraded);
        Assert.Equal("implementation", roadmap.NextTopic);
        // Only problems of the chosen topic, closest to the student's level (800) first.
        Assert.Equal([4, 2, 3], roadmap.Problems.Select(p => p.Id).ToArray());
    }

    [Fact]
    public async Task When_the_graph_is_down_the_app_falls_back_and_says_so()
    {
        var service = new RoadmapService(new FakeSubmissionStore([], Unsolved), new DownGraph());

        var roadmap = await service.BuildAsync(Guid.NewGuid(), default);

        Assert.Equal("sql", roadmap.Source);
        Assert.True(roadmap.Degraded);
        Assert.NotNull(roadmap.NextTopic);
    }

    [Fact]
    public async Task When_the_graph_answers_its_data_is_used()
    {
        var graph = new FakeGraph(() => [new TopicNode("dp", 0, []), new TopicNode("math", 9, [])]);
        var service = new RoadmapService(new FakeSubmissionStore([], Unsolved), graph);

        var roadmap = await service.BuildAsync(Guid.NewGuid(), default);

        Assert.Equal("graph", roadmap.Source);
        Assert.Equal("dp", roadmap.NextTopic);
    }

    [Fact]
    public async Task Only_accepted_submissions_count_towards_a_topic()
    {
        var rows = new[]
        {
            Row(1, Verdict.Accepted, 1, 800, "implementation"), Row(2, Verdict.WrongAnswer, 1, 800, "implementation"),
            Row(3, Verdict.WrongAnswer, 1, 800, "implementation"),
        };
        var service = new RoadmapService(new FakeSubmissionStore(rows, Unsolved));

        var roadmap = await service.BuildAsync(Guid.NewGuid(), default);

        Assert.Equal(1, roadmap.Topics.Single(t => t.Topic == "implementation").Solved);
    }
}
