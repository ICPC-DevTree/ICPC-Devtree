using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure.Seed;

public static class DevSeeder
{
    private static readonly (string Id, string Title, int Rating, string Url, string[] Tags)[] Problems =
    [
        ("4A", "Watermelon", 800, "https://codeforces.com/problemset/problem/4/A", ["math", "brute force"]),
        ("71A", "Way Too Long Words", 800, "https://codeforces.com/problemset/problem/71/A", ["strings"]),
        ("231A", "Team", 800, "https://codeforces.com/problemset/problem/231/A", ["greedy", "brute force"]),
        ("1A", "Theatre Square", 1000, "https://codeforces.com/problemset/problem/1/A", ["math"]),
        ("455A", "Boredom", 1500, "https://codeforces.com/problemset/problem/455/A", ["dp"]),
        ("580C", "Kefa and Park", 1500, "https://codeforces.com/problemset/problem/580/C", ["graphs", "trees", "dfs and similar"]),
        ("20C", "Dijkstra?", 1900, "https://codeforces.com/problemset/problem/20/C", ["graphs", "shortest paths"]),
    ];

    public static async Task SeedAsync(DevTreeDbContext db, CancellationToken ct = default)
    {
        await new EfProblemStore(db).ImportAsync(ProblemImport.ParseJson(CuratedProblems.Json()), ct); // idempotent
        if (await db.Problems.AnyAsync(p => p.Source == "Codeforces", ct)) return;

        var tags = await db.Tags.ToDictionaryAsync(t => t.Name, StringComparer.OrdinalIgnoreCase, ct);
        foreach (var name in Problems.SelectMany(p => p.Tags))
            if (!tags.ContainsKey(name)) tags[name] = new Tag { Name = name };

        db.Problems.AddRange(Problems.Select(p => new Problem
        {
            Source = "Codeforces",
            ExternalId = p.Id,
            Title = p.Title,
            Rating = p.Rating,
            StatementUrl = p.Url,
            Tags = p.Tags.Select(n => tags[n]).ToList(),
        }));

        await db.SaveChangesAsync(ct);
    }
}
