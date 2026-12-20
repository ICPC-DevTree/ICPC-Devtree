using DevTree.Application;
using DevTree.Domain;
using DevTree.Infrastructure;
using DevTree.Infrastructure.Caching;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace DevTree.Tests;

public class ProblemLibraryCacheTests
{
    private static ProblemLibraryCache NewCache() => new(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }), TimeProvider.System);

    [Fact]
    public async Task A_second_read_comes_from_the_cache()
    {
        var cache = NewCache();
        var loads = 0;
        Task<int> Load(CancellationToken _) => Task.FromResult(++loads);

        var first = await cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), Load, default);
        var second = await cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), Load, default);

        Assert.Equal(1, first);
        Assert.Equal(1, second);
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task Invalidate_makes_the_next_read_load_again_and_changes_the_etag()
    {
        var cache = NewCache();
        var loads = 0;
        Task<int> Load(CancellationToken _) => Task.FromResult(++loads);
        await cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), Load, default);
        var before = cache.ETag("k");

        cache.Invalidate();

        Assert.Equal(2, await cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), Load, default));
        Assert.NotEqual(before, cache.ETag("k"));
    }

    [Fact]
    public async Task Different_scopes_get_different_etags()
    {
        var cache = NewCache();
        Assert.NotEqual(cache.ETag("page:1"), cache.ETag("page:2"));
        Assert.Equal(cache.ETag("page:1"), cache.ETag("page:1"));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Requests_for_the_same_missing_entry_share_one_load()
    {
        var cache = NewCache();
        var loads = 0;
        async Task<int> SlowLoad(CancellationToken _)
        {
            Interlocked.Increment(ref loads);
            await Task.Delay(100);
            return 42;
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), SlowLoad, default)));

        Assert.All(results, r => Assert.Equal(42, r));
        Assert.Equal(1, loads);
    }

    [Fact]
    public async Task A_failed_load_is_not_cached()
    {
        var cache = NewCache();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            cache.GetOrAddAsync<int>("k", TimeSpan.FromMinutes(1), _ => throw new InvalidOperationException("db down"), default));

        Assert.Equal(7, await cache.GetOrAddAsync("k", TimeSpan.FromMinutes(1), _ => Task.FromResult(7), default));
    }
}

public class ProblemLibraryStoreTests
{
    private static DevTreeDbContext NewDb(int problems)
    {
        var db = new DevTreeDbContext(new DbContextOptionsBuilder<DevTreeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.Database.EnsureCreated();
        for (var i = 1; i <= problems; i++)
            db.Problems.Add(new Problem { Source = "Codeforces", ExternalId = $"{i}A", Title = $"Problem {i}", Year = 2000 + i, Rating = 800 + i });
        db.Problems.Add(new Problem { Source = ProblemQueries.ArenaSource, ExternalId = "secret", Title = "Secret contest problem", Year = 2100 });
        db.SaveChanges();
        return db;
    }

    private static ProblemFilter Filter(int page, int size = 5, string? search = null) => new(search, null, null, null, null, null, page, size);

    [Fact]
    public async Task Only_the_requested_page_is_returned_and_the_total_covers_everything()
    {
        await using var db = NewDb(12);
        var store = new EfProblemStore(db);

        var page2 = await store.SearchAsync(Filter(2), default);

        Assert.Equal(12, page2.Total); // the hidden contest problem is not counted
        Assert.Equal(5, page2.Items.Count);
        Assert.Equal(["Problem 7", "Problem 6", "Problem 5", "Problem 4", "Problem 3"], page2.Items.Select(i => i.Title).ToArray()); // newest year first
    }

    [Fact]
    public async Task A_page_past_the_end_is_empty_but_keeps_the_total()
    {
        await using var db = NewDb(3);
        var store = new EfProblemStore(db);

        var result = await store.SearchAsync(Filter(9), default);

        Assert.Empty(result.Items);
        Assert.Equal(3, result.Total);
    }

    [Fact]
    public async Task Count_and_page_agree_with_search()
    {
        await using var db = NewDb(8);
        var store = new EfProblemStore(db);
        var filter = Filter(2, 3, "problem");

        var total = await store.CountAsync(filter, default);
        var page = await store.PageAsync(filter, default);
        var search = await store.SearchAsync(filter, default);

        Assert.Equal(8, total);
        Assert.Equal(search.Items.Select(i => i.Id), page.Select(i => i.Id));
        Assert.Equal(total, search.Total);
    }
}
