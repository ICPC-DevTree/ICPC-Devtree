using System.Linq.Expressions;
using DevTree.Domain;

namespace DevTree.Application;

public static class Levels
{
    public static readonly string[] All = ["beginner", "intermediate", "advanced", "expert", "unrated"];

    public static string Of(int? rating) => rating switch
    {
        null => "unrated",
        < 1200 => "beginner",
        < 1600 => "intermediate",
        < 2100 => "advanced",
        _ => "expert",
    };

    // Inclusive-exclusive rating range for a rated level.
    public static (int Min, int Max)? Range(string level) => level switch
    {
        "beginner" => (0, 1200),
        "intermediate" => (1200, 1600),
        "advanced" => (1600, 2100),
        "expert" => (2100, int.MaxValue),
        _ => null,
    };
}

public record ProblemFilter(string? Search, string? Level, string? Tag, int? Year, string? Source, string? Sort, int Page, int PageSize);

public record ProblemItem(int Id, string Source, string ExternalId, string Title, int? Year, int? Rating, string StatementUrl, List<string> Tags, bool HasEditorial);

public record PageResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

public record FilterOptions(IReadOnlyList<string> Sources, IReadOnlyList<int> Years, IReadOnlyList<string> Tags);

public record EditorialSummary(int Id, int ProblemId, string ProblemTitle, string Source, int? Year, int? Rating, string? Author);

public record EditorialDto(int Id, string Markdown, Guid? AuthorId, string? Author, DateTime CreatedAt);

// Query logic lives here (plain LINQ) so it can be tested without a database.
public static class ProblemQueries
{
    public static readonly Expression<Func<Problem, ProblemItem>> ToItem = p => new ProblemItem(
        p.Id, p.Source, p.ExternalId, p.Title, p.Year, p.Rating, p.StatementUrl,
        p.Tags.OrderBy(t => t.Name).Select(t => t.Name).ToList(),
        p.Editorials.Any());

    public static readonly Expression<Func<Editorial, EditorialSummary>> ToSummary = e => new EditorialSummary(
        e.Id, e.ProblemId, e.Problem.Title, e.Problem.Source, e.Problem.Year, e.Problem.Rating,
        e.Author == null ? null : e.Author.DisplayName);

    public const string ArenaSource = "Arena";

    public static IQueryable<Problem> Filter(this IQueryable<Problem> query, ProblemFilter f)
    {
        // Contest problems are secret until their contest starts, so they never appear in the library.
        query = query.Where(p => p.Source != ArenaSource);
        if (!string.IsNullOrWhiteSpace(f.Search))
        {
            var term = f.Search.Trim().ToLower();
            query = query.Where(p => p.Title.ToLower().Contains(term) || p.ExternalId.ToLower() == term);
        }
        if (!string.IsNullOrEmpty(f.Tag)) query = query.Where(p => p.Tags.Any(t => t.Name == f.Tag));
        if (f.Year is { } year) query = query.Where(p => p.Year == year);
        if (!string.IsNullOrEmpty(f.Source)) query = query.Where(p => p.Source == f.Source);
        if (!string.IsNullOrEmpty(f.Level))
        {
            if (Levels.Range(f.Level) is { } range)
                {
                var (min, max) = range;
                query = query.Where(p => p.Rating >= min && p.Rating < max);
            }
            else
                query = query.Where(p => p.Rating == null);
        }
        return query;
    }

    // Unrated problems go last; Id keeps pages stable.
    public static IQueryable<Problem> Sort(this IQueryable<Problem> query, string? sort) => sort switch
    {
        "rating" => query.OrderBy(p => p.Rating == null).ThenBy(p => p.Rating).ThenBy(p => p.Id),
        "-rating" => query.OrderBy(p => p.Rating == null).ThenByDescending(p => p.Rating).ThenBy(p => p.Id),
        _ => query.OrderByDescending(p => p.Year).ThenByDescending(p => p.Id),
    };
}
