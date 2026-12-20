using System.Text.Json;
using DevTree.Domain;

namespace DevTree.Application;

public record ImportedProblem(string Source, string ExternalId, string Title, int? Year, int? Rating, string StatementUrl, string[]? Tags);

public record ImportResult(int Added, int Updated);

// The public part of a Codeforces profile that can carry an ownership code.
public record CodeforcesUser(string Handle, string? FirstName, string? LastName, string? Organization, string? City);

public interface ICodeforcesClient
{
    // null when Codeforces does not know the handle. Used to check that someone owns the handle they claim.
    Task<CodeforcesUser?> GetUserAsync(string handle, CancellationToken ct);

    Task<IReadOnlyList<ImportedProblem>> GetProblemsAsync(CancellationToken ct);

    // Newest first. Throws HandleNotFoundException for an unknown handle.
    Task<IReadOnlyList<ImportedSubmission>> GetSubmissionsAsync(string handle, CancellationToken ct);
}

public class HandleNotFoundException() : Exception("Codeforces does not know this handle.");

public static class ProblemImport
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    public static IReadOnlyList<ImportedProblem> ParseJson(string json)
    {
        var items = JsonSerializer.Deserialize<List<ImportedProblem>>(json, Json) ?? [];
        foreach (var p in items)
        {
            if (p is null || string.IsNullOrWhiteSpace(p.Source) || p.Source.Length > 40
                || string.IsNullOrWhiteSpace(p.ExternalId) || p.ExternalId.Length > 40
                || string.IsNullOrWhiteSpace(p.Title) || p.Title.Length > 200
                || p.Year is < 1970 or > 2100 || p.Rating is < 0 or > 5000
                || p.StatementUrl is null || p.StatementUrl.Length > 500
                // Only web links: blocks javascript: and similar in the UI.
                || !Uri.TryCreate(p.StatementUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps)
                throw new FormatException($"Invalid problem entry '{p?.ExternalId}'.");
        }
        return items;
    }

    // Adds new problems to the returned list and updates existing ones in place.
    public static (List<Problem> Added, int Updated) Merge(
        IEnumerable<Problem> existing, IDictionary<string, Tag> tags, IEnumerable<ImportedProblem> incoming)
    {
        var known = existing.ToDictionary(p => Key(p.Source, p.ExternalId));
        var seen = new HashSet<string>();
        var added = new List<Problem>();
        var updated = 0;

        foreach (var item in incoming)
        {
            var key = Key(item.Source, item.ExternalId);
            if (!seen.Add(key)) continue;

            var names = (item.Tags ?? [])
                .Select(t => t.Trim().ToLowerInvariant())
                .Where(t => t.Length is > 0 and <= 60)
                .Distinct()
                .ToList();
            foreach (var name in names)
                if (!tags.ContainsKey(name)) tags[name] = new Tag { Name = name };

            var isNew = !known.TryGetValue(key, out var problem);
            problem ??= new Problem { Source = item.Source, ExternalId = item.ExternalId };
            var before = Snapshot(problem);

            problem.Title = item.Title.Length > 200 ? item.Title[..200] : item.Title;
            problem.StatementUrl = item.StatementUrl;
            problem.Year = item.Year ?? problem.Year;
            problem.Rating = item.Rating ?? problem.Rating;
            foreach (var name in names)
                if (problem.Tags.All(t => !t.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    problem.Tags.Add(tags[name]);

            if (isNew) added.Add(problem);
            else if (before != Snapshot(problem)) updated++;
        }

        return (added, updated);
    }

    private static string Key(string source, string id) => $"{source}\n{id}".ToUpperInvariant();

    private static (string, string, int?, int?, int) Snapshot(Problem p) => (p.Title, p.StatementUrl, p.Year, p.Rating, p.Tags.Count);
}
