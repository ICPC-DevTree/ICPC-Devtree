using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure;

public class EfProblemStore(DevTreeDbContext db) : IProblemStore
{
    public async Task<PageResult<ProblemItem>> SearchAsync(ProblemFilter filter, CancellationToken ct)
    {
        var total = await CountAsync(filter, ct);
        // No second query when there is nothing to show (empty result, or a page past the end).
        IReadOnlyList<ProblemItem> items = (long)(filter.Page - 1) * filter.PageSize >= total
            ? Array.Empty<ProblemItem>()
            : await PageAsync(filter, ct);
        return new PageResult<ProblemItem>(items, total, filter.Page, filter.PageSize);
    }

    public Task<int> CountAsync(ProblemFilter filter, CancellationToken ct) =>
        db.Problems.AsNoTracking().Filter(filter).CountAsync(ct);

    // Only the requested page is read from SQL Server (OFFSET/FETCH); tags and the editorial flag are loaded for those rows only.
    public async Task<IReadOnlyList<ProblemItem>> PageAsync(ProblemFilter filter, CancellationToken ct) =>
        await db.Problems.AsNoTracking().Filter(filter).Sort(filter.Sort)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .Select(ProblemQueries.ToItem)
            .ToListAsync(ct);

    public Task<ProblemItem?> GetAsync(int id, CancellationToken ct) =>
        db.Problems.AsNoTracking().Where(p => p.Id == id && p.Source != ProblemQueries.ArenaSource).Select(ProblemQueries.ToItem).FirstOrDefaultAsync(ct);

    public async Task<FilterOptions> GetFilterOptionsAsync(CancellationToken ct) => new(
        await db.Problems.Where(p => p.Source != ProblemQueries.ArenaSource).Select(p => p.Source).Distinct().OrderBy(s => s).ToListAsync(ct),
        await db.Problems.Where(p => p.Year != null && p.Source != ProblemQueries.ArenaSource).Select(p => p.Year!.Value).Distinct().OrderByDescending(y => y).ToListAsync(ct),
        await db.Tags.Where(t => t.Problems.Any(p => p.Source != ProblemQueries.ArenaSource)).Select(t => t.Name).OrderBy(n => n).ToListAsync(ct));

    public async Task<IReadOnlyList<EditorialDto>> GetEditorialsAsync(int problemId, CancellationToken ct) =>
        await db.Editorials.AsNoTracking()
            .Where(e => e.ProblemId == problemId && e.Problem.Source != ProblemQueries.ArenaSource) // contest problems have no public editorial
            .OrderBy(e => e.CreatedAt)
            .Select(e => new EditorialDto(e.Id, e.Markdown, e.AuthorId, e.Author == null ? null : e.Author.DisplayName, e.CreatedAt))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<EditorialSummary>> GetArchiveAsync(int? year, string? level, CancellationToken ct)
    {
        var problems = db.Problems.Filter(new ProblemFilter(null, level, null, year, null, null, 1, 1));
        return await db.Editorials.AsNoTracking()
            .Where(e => problems.Any(p => p.Id == e.ProblemId))
            .OrderByDescending(e => e.Problem.Year).ThenBy(e => e.Problem.Rating).ThenBy(e => e.Id)
            .Take(500)
            .Select(ProblemQueries.ToSummary)
            .ToListAsync(ct);
    }

    public Task<Editorial?> FindEditorialAsync(int id, CancellationToken ct) =>
        db.Editorials.FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task<int> AddEditorialAsync(Editorial editorial, CancellationToken ct)
    {
        db.Editorials.Add(editorial);
        await db.SaveChangesAsync(ct);
        return editorial.Id;
    }

    public Task SaveAsync(CancellationToken ct) => db.SaveChangesAsync(ct);

    public async Task DeleteEditorialAsync(Editorial editorial, CancellationToken ct)
    {
        db.Editorials.Remove(editorial);
        await db.SaveChangesAsync(ct);
    }

    public async Task<ImportResult> ImportAsync(IReadOnlyList<ImportedProblem> problems, CancellationToken ct)
    {
        var sources = problems.Select(p => p.Source).Distinct().ToList();
        var ids = problems.Select(p => p.ExternalId).Distinct().ToList();
        var existing = await db.Problems.Include(p => p.Tags)
            .Where(p => sources.Contains(p.Source) && ids.Contains(p.ExternalId))
            .ToListAsync(ct);
        var tags = await db.Tags.ToDictionaryAsync(t => t.Name, StringComparer.OrdinalIgnoreCase, ct);

        var (added, updated) = ProblemImport.Merge(existing, tags, problems);
        db.Problems.AddRange(added);
        await db.SaveChangesAsync(ct);
        return new ImportResult(added.Count, updated);
    }
}
