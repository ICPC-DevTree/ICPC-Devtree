using DevTree.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo4j.Driver;

namespace DevTree.Infrastructure.Graph;

// The only class that talks to Memgraph (Bolt, through the Neo4j driver).
//   Nodes:         (:Topic {name}), (:Problem {id}), (:Student {id})
//   Relationships: (:Topic)-[:PREREQUISITE_OF]->(:Topic), (:Problem)-[:IN_TOPIC]->(:Topic), (:Student)-[:SOLVED]->(:Problem)
// If Memgraph is unreachable it throws GraphUnavailableException and RoadmapService falls back to the in-memory result.
public sealed class MemgraphTopicGraph(IDriver driver, ILogger<MemgraphTopicGraph> logger, TimeProvider clock) : ITopicGraph
{
    // After a failure the graph is skipped for a short while, so a dead Memgraph does not slow every request.
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(30);

    private const string SyncQuery = """
        MERGE (s:Student {id: $id})
        WITH s
        UNWIND $rows AS row
        MERGE (p:Problem {id: row.id})
        MERGE (s)-[:SOLVED]->(p)
        WITH p, row
        UNWIND row.tags AS tag
        MATCH (t:Topic {name: tag})
        MERGE (p)-[:IN_TOPIC]->(t)
        """;

    // The one Cypher query behind the roadmap: solved problems per topic, plus the topic's prerequisites.
    private const string ReadQuery = """
        MATCH (t:Topic)
        OPTIONAL MATCH (:Student {id: $id})-[:SOLVED]->(p:Problem)-[:IN_TOPIC]->(t)
        WITH t, count(DISTINCT p) AS solved
        OPTIONAL MATCH (pre:Topic)-[:PREREQUISITE_OF]->(t)
        RETURN t.name AS topic, solved, collect(pre.name) AS prerequisites
        ORDER BY topic
        """;

    private readonly SemaphoreSlim seedLock = new(1, 1);
    private volatile bool seeded;
    private long downUntilTicks;

    public async Task<IReadOnlyList<TopicNode>> LoadAsync(Guid studentId, IReadOnlyList<SolvedProblemTags> solved, CancellationToken ct)
    {
        if (clock.GetUtcNow().UtcTicks < Interlocked.Read(ref downUntilTicks))
            throw new GraphUnavailableException("Memgraph was unreachable a moment ago.");

        try
        {
            await EnsureSeededAsync(ct);
            var id = studentId.ToString("N");
            var rows = solved
                .Select(p => new Dictionary<string, object> { ["id"] = p.ProblemId, ["tags"] = p.Tags.ToList() })
                .ToList();

            await using var session = driver.AsyncSession();
            await session.ExecuteWriteAsync(async tx =>
            {
                // The student's SOLVED edges are rebuilt from the database each time, so un-marking a problem is reflected too.
                var wipe = await tx.RunAsync("MATCH (:Student {id: $id})-[r:SOLVED]->() DELETE r", new { id });
                await wipe.ConsumeAsync();
                var fill = await tx.RunAsync(SyncQuery, new { id, rows });
                await fill.ConsumeAsync();
                return 0;
            });

            var cursor = await session.RunAsync(ReadQuery, new { id });
            var records = await cursor.ToListAsync();
            // Memgraph keeps data in memory: after a restart the topics are gone. Seed again on the next call.
            if (records.Count == 0) throw new InvalidOperationException("The topic graph is empty.");
            return records
                .Select(r => new TopicNode(
                    r["topic"].As<string>(),
                    (int)r["solved"].As<long>(),
                    r["prerequisites"].As<List<string>>()))
                .ToList();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            seeded = false;
            Interlocked.Exchange(ref downUntilTicks, clock.GetUtcNow().Add(Cooldown).UtcTicks);
            logger.LogWarning(e, "Memgraph is not available; using the in-memory roadmap.");
            throw new GraphUnavailableException("Memgraph is not available.", e);
        }
    }

    // Idempotent: indexes, topics and prerequisite edges are created once per process (MERGE keeps repeats harmless).
    private async Task EnsureSeededAsync(CancellationToken ct)
    {
        if (seeded) return;
        await seedLock.WaitAsync(ct);
        try
        {
            if (seeded) return;

            foreach (var index in new[] { "CREATE INDEX ON :Topic(name)", "CREATE INDEX ON :Problem(id)", "CREATE INDEX ON :Student(id)" })
            {
                try
                {
                    await using var indexSession = driver.AsyncSession();
                    var created = await indexSession.RunAsync(index);
                    await created.ConsumeAsync();
                }
                catch (Neo4jException)
                {
                    // The index already exists.
                }
            }

            await using var session = driver.AsyncSession();
            await session.ExecuteWriteAsync(async tx =>
            {
                var topics = await tx.RunAsync(
                    "UNWIND $names AS name MERGE (:Topic {name: name})",
                    new { names = TopicCatalog.Topics.ToList() });
                await topics.ConsumeAsync();

                var edges = await tx.RunAsync(
                    "UNWIND $edges AS e MATCH (a:Topic {name: e.pre}), (b:Topic {name: e.next}) MERGE (a)-[:PREREQUISITE_OF]->(b)",
                    new { edges = TopicCatalog.Edges.Select(e => new Dictionary<string, object> { ["pre"] = e.From, ["next"] = e.To }).ToList() });
                await edges.ConsumeAsync();
                return 0;
            });
            seeded = true;
        }
        finally
        {
            seedLock.Release();
        }
    }
}

public static class GraphRegistration
{
    public static IServiceCollection AddDevTreeGraph(this IServiceCollection services, IConfiguration config)
    {
        services.AddScoped<RoadmapService>();

        // Memgraph is optional: without MEMGRAPH_URI the roadmap is computed in memory.
        if (config["Memgraph:Uri"] is { Length: > 0 } uri)
        {
            // Never connect anonymously: the database holds student progress, so it must run with authentication.
            var user = config["Memgraph:User"];
            var password = config["Memgraph:Password"];
            if (string.IsNullOrWhiteSpace(user) || string.IsNullOrEmpty(password))
                throw new InvalidOperationException("Memgraph:Uri is set, so Memgraph:User and Memgraph:Password are required (the graph database must not be used without authentication). Leave Memgraph:Uri empty to compute the roadmap in memory.");
            services.AddSingleton<IDriver>(_ => GraphDatabase.Driver(
                uri,
                AuthTokens.Basic(user, password),
                o => o.WithConnectionTimeout(TimeSpan.FromSeconds(2)).WithMaxTransactionRetryTime(TimeSpan.FromSeconds(3))));
            services.AddSingleton<ITopicGraph, MemgraphTopicGraph>();
        }
        return services;
    }
}
