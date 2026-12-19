namespace DevTree.Application;

// A problem on an external platform, found by a provider from a URL or an ID the user typed.
public record ProblemRef(string Platform, string ExternalId, string Url);

public record ImportedSample(string Input, string Output);

// Everything a platform could give us. Fields it could not give stay empty/null and are named in Missing,
// so the coach knows what to fill in by hand before saving.
public record ProblemDraft(
    string Platform, string ExternalId, string Url, string Title,
    string Statement, string InputDescription, string OutputDescription, string Constraints,
    IReadOnlyList<ImportedSample> Samples, int? TimeLimitMs, int? MemoryLimitMb,
    int? Rating, IReadOnlyList<string> Tags, IReadOnlyList<string> Missing);

// Saved next to an Arena problem so the origin, tags and difficulty are not lost.
public record ProblemOrigin(string Platform, string Url, int? Rating, IReadOnlyList<string>? Tags);

// Status is the HTTP status the API answers with: 400 bad input, 404 not found, 422 unsupported, 502 platform failure.
public class ProblemImportException(string message, int status) : Exception(message)
{
    public int Status => status;
}

// One implementation per platform. To support a new platform: implement this (only use its official API),
// register it in DependencyInjection, and nothing else changes.
public interface IProblemImportProvider
{
    string Platform { get; }
    // True when the URL belongs to this platform (even if it is not a problem page).
    bool OwnsHost(Uri url);
    // A reference when the input is a problem URL or an ID of this platform, otherwise null.
    ProblemRef? Parse(string input);
    Task<ProblemDraft> FetchAsync(ProblemRef problem, CancellationToken ct);
}

public class ProblemImportService(IEnumerable<IProblemImportProvider> providers)
{
    public const int MaxInputLength = 300;
    private readonly IProblemImportProvider[] all = providers.ToArray();

    public IReadOnlyList<string> Platforms => all.Select(p => p.Platform).ToList();

    public async Task<ProblemDraft> PreviewAsync(string? input, CancellationToken ct)
    {
        input = input?.Trim() ?? "";
        if (input.Length == 0) throw new ProblemImportException("Enter a problem URL or ID.", 400);
        if (input.Length > MaxInputLength) throw new ProblemImportException("That input is too long.", 400);

        var isUrl = input.Contains("://", StringComparison.Ordinal);
        if (isUrl)
        {
            if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
                throw new ProblemImportException("That is not a valid web address.", 400);
            var owner = all.FirstOrDefault(p => p.OwnsHost(uri))
                ?? throw new ProblemImportException($"This platform is not supported. Supported: {Supported()}.", 422);
            var found = owner.Parse(input)
                ?? throw new ProblemImportException($"That {owner.Platform} link is not a problem page.", 400);
            return await Fetch(owner, found, ct);
        }

        foreach (var provider in all)
            if (provider.Parse(input) is { } found) return await Fetch(provider, found, ct);
        throw new ProblemImportException($"Could not understand that problem ID. Use a problem URL, or an ID like 1A (Codeforces). Supported: {Supported()}.", 400);
    }

    private static async Task<ProblemDraft> Fetch(IProblemImportProvider provider, ProblemRef problem, CancellationToken ct)
    {
        try { return await provider.FetchAsync(problem, ct); }
        catch (ProblemImportException) { throw; }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new ProblemImportException($"{provider.Platform} did not answer. Try again later, or enter the problem by hand.", 502);
        }
    }

    private string Supported() => string.Join(", ", all.Select(p => p.Platform));
}
