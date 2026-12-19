using DevTree.Application;
using DevTree.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DevTree.Infrastructure;

public class StatsService(DevTreeDbContext db) : IStatsService
{
    public async Task<PlatformStats> GetAsync(CancellationToken ct) => new(
        await db.Problems.CountAsync(ct),
        await db.Tags.CountAsync(ct),
        await db.Users.CountAsync(ct),
        await db.Teams.CountAsync(ct),
        await db.Contests.CountAsync(ct));
}
