namespace DevTree.Infrastructure.Import;

// Codeforces allows one request every two seconds, shared by the whole application.
public class CodeforcesThrottle : DelegatingHandler
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2.1);
    private static DateTime _next = DateTime.MinValue;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            var wait = _next - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            try { return await base.SendAsync(request, ct); }
            finally { _next = DateTime.UtcNow + Interval; }
        }
        finally
        {
            Gate.Release();
        }
    }
}
