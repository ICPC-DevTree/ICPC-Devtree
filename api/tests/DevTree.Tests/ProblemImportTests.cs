using DevTree.Application;
using DevTree.Infrastructure.Import;

namespace DevTree.Tests;

public class CodeforcesImportParseTests
{
    private static readonly CodeforcesImportProvider Provider = new(new HttpClient(), null!);

    [Theory]
    [InlineData("https://codeforces.com/problemset/problem/4/A", "4A")]
    [InlineData("https://codeforces.com/contest/1850/problem/B", "1850B")]
    [InlineData("https://www.codeforces.com/contest/1850/problem/C1/", "1850C1")]
    [InlineData("https://codeforces.com/problemset/problem/4/a?locale=en", "4A")]
    [InlineData("4A", "4A")]
    [InlineData("1850c1", "1850C1")]
    [InlineData("1850/B", "1850B")]
    [InlineData("cf:4A", "4A")]
    [InlineData("CF 4A", "4A")]
    public void Understands_problem_urls_and_ids(string input, string externalId)
    {
        var p = Provider.Parse(input);
        Assert.NotNull(p);
        Assert.Equal("Codeforces", p!.Platform);
        Assert.Equal(externalId, p.ExternalId);
        Assert.StartsWith("https://codeforces.com/", p.Url);
    }

    [Theory]
    [InlineData("https://codeforces.com/")]
    [InlineData("https://codeforces.com/contest/1850")]
    [InlineData("https://codeforces.com/profile/tourist")]
    [InlineData("https://evil.example/problemset/problem/4/A")]
    [InlineData("hello")]
    [InlineData("0A")]
    [InlineData("A")]
    [InlineData("4")]
    public void Rejects_everything_else(string input) => Assert.Null(Provider.Parse(input));

    [Fact]
    public void Gym_contests_get_a_gym_link() =>
        Assert.Equal("https://codeforces.com/gym/104000/problem/A", Provider.Parse("104000A")!.Url);

    [Fact]
    public void Only_the_codeforces_host_is_owned()
    {
        Assert.True(Provider.OwnsHost(new Uri("https://codeforces.com/x")));
        Assert.False(Provider.OwnsHost(new Uri("https://codeforces.com.evil.example/x")));
    }
}

public class ProblemImportServiceTests
{
    private sealed class FakeProvider(Func<ProblemRef, ProblemDraft> fetch) : IProblemImportProvider
    {
        public string Platform => "Fake";
        public bool OwnsHost(Uri url) => url.Host == "fake.example";
        public ProblemRef? Parse(string input) =>
            input.StartsWith("https://fake.example/p/") ? new ProblemRef("Fake", input[23..], input) : input.StartsWith("F-") ? new ProblemRef("Fake", input[2..], $"https://fake.example/p/{input[2..]}") : null;
        public Task<ProblemDraft> FetchAsync(ProblemRef problem, CancellationToken ct) => Task.FromResult(fetch(problem));
    }

    private static ProblemDraft Draft(ProblemRef p) => new(p.Platform, p.ExternalId, p.Url, "Title", "", "", "", "", [], null, null, 800, ["math"], ["statement"]);
    private static ProblemImportService Service(Func<ProblemRef, ProblemDraft>? fetch = null) => new([new FakeProvider(fetch ?? Draft)]);

    [Theory]
    [InlineData("", 400)]
    [InlineData("   ", 400)]
    [InlineData("not a problem", 400)]
    [InlineData("ftp://fake.example/p/1", 400)]
    [InlineData("https://other.example/problem/1", 422)]
    [InlineData("https://fake.example/other", 400)]
    public async Task Bad_input_is_explained(string input, int status)
    {
        var e = await Assert.ThrowsAsync<ProblemImportException>(() => Service().PreviewAsync(input, CancellationToken.None));
        Assert.Equal(status, e.Status);
    }

    [Fact]
    public async Task Too_long_input_is_refused()
    {
        var e = await Assert.ThrowsAsync<ProblemImportException>(() => Service().PreviewAsync(new string('a', 301), CancellationToken.None));
        Assert.Equal(400, e.Status);
    }

    [Fact]
    public async Task A_url_or_a_plain_id_gives_a_draft()
    {
        Assert.Equal("1", (await Service().PreviewAsync("https://fake.example/p/1", CancellationToken.None)).ExternalId);
        Assert.Equal("2", (await Service().PreviewAsync("  F-2 ", CancellationToken.None)).ExternalId);
    }

    [Fact]
    public async Task The_unsupported_message_lists_the_supported_platforms()
    {
        var e = await Assert.ThrowsAsync<ProblemImportException>(() => Service().PreviewAsync("https://other.example/x", CancellationToken.None));
        Assert.Contains("Fake", e.Message);
    }

    [Fact]
    public async Task A_platform_failure_becomes_a_502_and_an_import_error_keeps_its_status()
    {
        var down = Service(_ => throw new HttpRequestException("boom"));
        Assert.Equal(502, (await Assert.ThrowsAsync<ProblemImportException>(() => down.PreviewAsync("F-1", CancellationToken.None))).Status);
        var missing = Service(_ => throw new ProblemImportException("no such problem", 404));
        Assert.Equal(404, (await Assert.ThrowsAsync<ProblemImportException>(() => missing.PreviewAsync("F-1", CancellationToken.None))).Status);
    }
}
