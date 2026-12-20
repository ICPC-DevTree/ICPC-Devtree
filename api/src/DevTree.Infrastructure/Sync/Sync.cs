using System.Collections.Concurrent;
using System.Threading.Channels;
using DevTree.Application;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DevTree.Infrastructure.Sync;

public record SyncStatus(string State, DateTime? FinishedAt = null, string? Message = null);

// In-memory queue and status; a restart only means the user presses "Sync" again.
public class SyncQueue
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>();
    private readonly ConcurrentDictionary<Guid, SyncStatus> _status = new();
    private readonly object _lock = new();

    public ChannelReader<Guid> Reader => _channel.Reader;

    public SyncStatus Get(Guid userId) => _status.GetValueOrDefault(userId) ?? new SyncStatus("never");

    public void Set(Guid userId, SyncStatus status) => _status[userId] = status;

    // Queues at most one job per user, and reuses a recent result (cache).
    public bool Request(Guid userId)
    {
        lock (_lock)
        {
            var s = Get(userId);
            var age = DateTime.UtcNow - s.FinishedAt;
            if (s.State is "queued" || (s.State == "done" && age < Cooldown) || (s.State == "failed" && age < RetryDelay))
                return false;
            // While running, a handle change calls Reset first, so the new handle is queued.
            if (s.State is "running") return false;
            _status[userId] = new SyncStatus("queued");
            return _channel.Writer.TryWrite(userId);
        }
    }

    public void Reset(Guid userId) => _status.TryRemove(userId, out _);
}

public class SyncWorker(SyncQueue queue, IServiceScopeFactory scopes, ILogger<SyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stopping)
    {
        await foreach (var userId in queue.Reader.ReadAllAsync(stopping))
        {
            queue.Set(userId, new SyncStatus("running"));
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<ISubmissionStore>();
                var client = scope.ServiceProvider.GetRequiredService<ICodeforcesClient>();

                var handle = await store.GetHandleAsync(userId, stopping);
                var added = handle is null
                    ? 0
                    : await store.SaveSubmissionsAsync(userId, handle, await client.GetSubmissionsAsync(handle, stopping), stopping);

                queue.Set(userId, new SyncStatus("done", DateTime.UtcNow, $"Imported {added} new submissions."));
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return;
            }
            catch (HandleNotFoundException e)
            {
                queue.Set(userId, new SyncStatus("failed", DateTime.UtcNow, e.Message));
            }
            catch (Exception e) // one failed job must not stop the worker
            {
                logger.LogWarning(e, "Sync failed for user {UserId}", userId);
                queue.Set(userId, new SyncStatus("failed", DateTime.UtcNow, "Codeforces is unavailable. Try again later."));
            }
        }
    }
}

public static class SyncRegistration
{
    public static IServiceCollection AddDevTreeSync(this IServiceCollection services)
    {
        services.AddSingleton<SyncQueue>();
        services.AddSingleton<HandleChallenges>();
        services.AddHostedService<SyncWorker>();
        return services;
    }
}
