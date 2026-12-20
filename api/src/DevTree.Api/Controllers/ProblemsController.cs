using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure.Import;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using System.Text.Json;
using DevTree.Infrastructure.Caching;
using Microsoft.Net.Http.Headers;

namespace DevTree.Api.Controllers;

public class ProblemSearchRequest
{
    [StringLength(100)] public string? Search { get; set; }
    [RegularExpression("^(beginner|intermediate|advanced|expert|unrated)$")] public string? Level { get; set; }
    [StringLength(60)] public string? Tag { get; set; }
    [Range(1970, 2100)] public int? Year { get; set; }
    [StringLength(40)] public string? Source { get; set; }
    [RegularExpression("^(newest|rating|-rating)$")] public string? Sort { get; set; }
    [Range(1, 10_000)] public int Page { get; set; } = 1;
    [Range(1, 100)] public int PageSize { get; set; } = 20;
}

public record EditorialRequest([Required, StringLength(50_000, MinimumLength = 20)] string Markdown);

[ApiController]
[Route("api/problems")]
public class ProblemsController(IProblemStore store, ProblemLibraryCache library) : ControllerBase
{
    // The library is the same for everybody and changes rarely. The server keeps answers for a short time (the total is
    // kept apart from the page, so turning pages costs one small query), and the browser re-validates with an ETag:
    // a page it already holds is confirmed with an empty 304 answer, without touching SQL Server.
    // Anything that adds, changes or deletes a problem or editorial calls library.Invalidate().

    // Free text is the one input a visitor can vary without limit, so it is cleaned up (one cache entry per real query,
    // not per spacing), kept in its own small short-lived cache, and counted against a per-user/per-address limit.
    [HttpGet, EnableRateLimiting(Policies.ProblemSearchRate)]
    public async Task<ActionResult<PageResult<ProblemItem>>> Search([FromQuery] ProblemSearchRequest r, CancellationToken ct)
    {
        if (r.Search is not null && r.Search.Any(char.IsControl)) return Problem(statusCode: 400, title: "The search text contains characters that are not allowed.");
        var search = r.Search is null ? null : string.Join(' ', r.Search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (string.IsNullOrEmpty(search)) search = null;
        var adhoc = search is not null;

        try
        {
            // A tag or source that does not exist can only give an empty page: answer that without touching SQL Server or the cache.
            if (r.Tag is not null || r.Source is not null)
            {
                var known = await library.GetOrAddAsync("filters", ProblemLibraryCache.FiltersTtl, store.GetFilterOptionsAsync, ct);
                if ((r.Tag is not null && !known.Tags.Contains(r.Tag, StringComparer.OrdinalIgnoreCase)) || (r.Source is not null && !known.Sources.Contains(r.Source, StringComparer.OrdinalIgnoreCase)))
                    return new PageResult<ProblemItem>(Array.Empty<ProblemItem>(), 0, r.Page, r.PageSize);
            }
            return await SearchCoreAsync(r, search, adhoc, ct);
        }
        catch (LibraryBusyException)
        {
            Response.Headers.RetryAfter = "5";
            return Problem(statusCode: 503, title: "The problem library is busy. Try again in a moment.");
        }
    }

    private async Task<ActionResult<PageResult<ProblemItem>>> SearchCoreAsync(ProblemSearchRequest r, string? search, bool adhoc, CancellationToken ct)
    {
        var ttl = adhoc ? ProblemLibraryCache.SearchTtl : ProblemLibraryCache.PageTtl;
        var filter = new ProblemFilter(search, r.Level, r.Tag, r.Year, r.Source, r.Sort, r.Page, r.PageSize);
        // JSON keeps the key unambiguous whatever characters the search text contains.
        var filters = JsonSerializer.Serialize(new object?[] { filter.Search?.ToLowerInvariant(), filter.Level, filter.Tag, filter.Year, filter.Source });
        var pageScope = $"{filters}|{filter.Sort}|{filter.Page}|{filter.PageSize}";
        if (NotModified("page:" + pageScope)) return StatusCode(StatusCodes.Status304NotModified);

        var total = await library.GetOrAddAsync("count:" + filters, ttl, t => store.CountAsync(filter, t), ct, adhoc);
        IReadOnlyList<ProblemItem> items = (long)(filter.Page - 1) * filter.PageSize >= total
            ? Array.Empty<ProblemItem>()
            : await library.GetOrAddAsync("page:" + pageScope, ttl, t => store.PageAsync(filter, t), ct, adhoc);
        return new PageResult<ProblemItem>(items, total, filter.Page, filter.PageSize);
    }

    [HttpGet("filters")]
    public async Task<ActionResult<FilterOptions>> Filters(CancellationToken ct)
    {
        if (NotModified("filters")) return StatusCode(StatusCodes.Status304NotModified);
        return await library.GetOrAddAsync("filters", ProblemLibraryCache.FiltersTtl, store.GetFilterOptionsAsync, ct);
    }

    // Sets the validator headers and tells whether the browser's copy is still good.
    // "no-cache" means: the browser may keep the answer but must ask (cheaply) before using it.
    private bool NotModified(string scope)
    {
        var etag = library.ETag(scope);
        Response.Headers.ETag = etag;
        Response.Headers.CacheControl = "private, no-cache";
        var current = new EntityTagHeaderValue(etag);
        return Request.GetTypedHeaders().IfNoneMatch.Any(t => t.Compare(current, useStrongComparison: false));
    }

    [HttpGet("{id:int}")]
    public async Task<ActionResult<ProblemItem>> Get(int id, CancellationToken ct) =>
        await store.GetAsync(id, ct) is { } problem ? problem : NotFound();

    // The statement shown inside the site. 404 means the source site did not give it (the page then offers the original link).
    [HttpGet("{id:int}/statement"), EnableRateLimiting(Policies.StatementRate)]
    public async Task<IActionResult> Statement(int id, [FromServices] StatementFetcher fetcher, CancellationToken ct)
    {
        if (await store.GetAsync(id, ct) is not { } problem) return NotFound();
        try
        {
            return await fetcher.GetAsync(problem.StatementUrl, ClientKey.UserOrIp(HttpContext), ct) is { } result
                ? Ok(result)
                : Problem(statusCode: 404, title: "The statement is not available inside the site for this problem.");
        }
        catch (StatementThrottledException e)
        {
            // Not an error of the problem itself: the page keeps offering the original link.
            return this.TooMany(e.RetryAfter, "Statements are being loaded too often right now. Try again in a little while.");
        }
    }

    // Editorials of library problems are public. The author's account id is not: only the author and admins get it back
    // (the page needs it for the edit buttons), so ids of coach accounts are not handed to the whole internet.
    [HttpGet("{id:int}/editorials")]
    public async Task<IReadOnlyList<EditorialDto>> Editorials(int id, CancellationToken ct)
    {
        var me = User.Identity?.IsAuthenticated == true ? CurrentUser.Id(User) : (Guid?)null;
        var admin = User.IsInRole(Role.Admin);
        return (await store.GetEditorialsAsync(id, ct))
            .Select(e => admin || (me is not null && e.AuthorId == me) ? e : e with { AuthorId = null })
            .ToList();
    }

    [HttpPost("{id:int}/editorials"), Authorize(Policy = Policies.CoachOnly)]
    public async Task<IActionResult> AddEditorial(int id, EditorialRequest request, CancellationToken ct)
    {
        if (await store.GetAsync(id, ct) is null) return NotFound();

        var editorialId = await store.AddEditorialAsync(new Editorial
        {
            ProblemId = id,
            AuthorId = CurrentUser.Id(User),
            Markdown = request.Markdown,
        }, ct);
        library.Invalidate();
        return StatusCode(StatusCodes.Status201Created, new { id = editorialId });
    }
}

[ApiController]
[Route("api/editorials")]
public class EditorialsController(IProblemStore store, ProblemLibraryCache library) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<EditorialSummary>> Archive(
        [FromQuery, Range(1970, 2100)] int? year,
        [FromQuery, RegularExpression("^(beginner|intermediate|advanced|expert|unrated)$")] string? level,
        CancellationToken ct) => store.GetArchiveAsync(year, level, ct);

    [HttpPut("{id:int}"), Authorize(Policy = Policies.CoachOnly)]
    public async Task<IActionResult> Update(int id, EditorialRequest request, CancellationToken ct)
    {
        var editorial = await store.FindEditorialAsync(id, ct);
        if (editorial is null) return NotFound();
        if (!CanEdit(editorial)) return Forbid();

        editorial.Markdown = request.Markdown;
        await store.SaveAsync(ct);
        return NoContent();
    }

    [HttpDelete("{id:int}"), Authorize(Policy = Policies.CoachOnly)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var editorial = await store.FindEditorialAsync(id, ct);
        if (editorial is null) return NotFound();
        if (!CanEdit(editorial)) return Forbid();

        await store.DeleteEditorialAsync(editorial, ct);
        library.Invalidate();
        return NoContent();
    }

    // A coach may change only their own editorial; an admin may change any.
    private bool CanEdit(Editorial e) => User.IsInRole(Role.Admin) || e.AuthorId == CurrentUser.Id(User);
}

internal static class CurrentUser
{
    public static Guid Id(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
}
