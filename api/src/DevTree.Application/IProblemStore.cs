using DevTree.Domain;

namespace DevTree.Application;

public interface IProblemStore
{
    Task<PageResult<ProblemItem>> SearchAsync(ProblemFilter filter, CancellationToken ct);
    // The two halves of SearchAsync, so a caller can keep the (page independent) total and fetch only the page that is needed.
    Task<int> CountAsync(ProblemFilter filter, CancellationToken ct);
    Task<IReadOnlyList<ProblemItem>> PageAsync(ProblemFilter filter, CancellationToken ct);
    Task<ProblemItem?> GetAsync(int id, CancellationToken ct);
    Task<FilterOptions> GetFilterOptionsAsync(CancellationToken ct);

    Task<IReadOnlyList<EditorialDto>> GetEditorialsAsync(int problemId, CancellationToken ct);
    Task<IReadOnlyList<EditorialSummary>> GetArchiveAsync(int? year, string? level, CancellationToken ct);
    Task<Editorial?> FindEditorialAsync(int id, CancellationToken ct);
    Task<int> AddEditorialAsync(Editorial editorial, CancellationToken ct);
    Task SaveAsync(CancellationToken ct);
    Task DeleteEditorialAsync(Editorial editorial, CancellationToken ct);

    Task<ImportResult> ImportAsync(IReadOnlyList<ImportedProblem> problems, CancellationToken ct);
}
