namespace DevTree.Application;

public record PlatformStats(int Problems, int Tags, int Users, int Teams, int Contests);

public interface IStatsService
{
    Task<PlatformStats> GetAsync(CancellationToken ct);
}
