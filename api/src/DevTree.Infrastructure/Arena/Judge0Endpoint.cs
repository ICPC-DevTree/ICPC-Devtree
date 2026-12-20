using DevTree.Application;
using System.Net;
using System.Net.Sockets;

namespace DevTree.Infrastructure.Arena;

// The Judge0 auth token / RapidAPI key travel in a request header. Over plain http that is only acceptable on a
// network we control (docker network, loopback, private LAN); anything else must be https.
public static class Judge0Endpoint
{
    public static Uri Validate(string baseUrl, bool allowInsecureHttp)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidOperationException("Setting 'Judge0:BaseUrl' must be an absolute http(s) address without credentials.");
        if (uri.Scheme == Uri.UriSchemeHttp && !allowInsecureHttp && !IsPrivateHost(uri.Host))
            throw new InvalidOperationException(
                $"'Judge0:BaseUrl' uses plain http to '{uri.Host}', which is not a private/internal address: the Judge0 token would cross the network unencrypted. " +
                "Use https (reverse proxy or tunnel), a private address, or set Judge0:AllowInsecureHttp=true to override knowingly.");
        return uri;
    }

    public static bool IsPrivateHost(string host)
    {
        if (host.StartsWith('[') && host.EndsWith(']')) host = host[1..^1];
        if (IPAddress.TryParse(host, out var ip)) return IsPrivate(ip);
        host = host.ToLowerInvariant().TrimEnd('.');
        return host == "localhost" || !host.Contains('.') // a bare name such as "judge0-server" only resolves on the docker network
            || host.EndsWith(".localhost") || host.EndsWith(".internal") || host.EndsWith(".local") || host.EndsWith(".svc") || host.EndsWith(".cluster.local");
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily switch
        {
            AddressFamily.InterNetwork => b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] is >= 64 and <= 127),
            AddressFamily.InterNetworkV6 => ip.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC,
            _ => false,
        };
    }
}

// One /api/run at a time per user, a cool-down between runs, and a global cap on runs in flight,
// so the editor's Run button can never starve contest judging of Judge0 capacity.
public class RunGate(ArenaOptions options)
{
    public enum Refusal { None, InProgress, Cooldown, Busy }

    private readonly object _lock = new();
    private readonly Dictionary<Guid, DateTime> _last = new();
    private readonly HashSet<Guid> _inFlight = new();
    private readonly TimeSpan _cooldown = TimeSpan.FromSeconds(2);

    public IDisposable? TryEnter(Guid user, DateTime now, out Refusal refusal)
    {
        lock (_lock)
        {
            refusal = Refusal.None;
            if (_inFlight.Contains(user)) { refusal = Refusal.InProgress; return null; }
            if (_last.TryGetValue(user, out var last) && now - last < _cooldown) { refusal = Refusal.Cooldown; return null; }
            if (_inFlight.Count >= Math.Max(1, options.MaxConcurrentRuns)) { refusal = Refusal.Busy; return null; }
            _inFlight.Add(user);
            _last[user] = now;
            if (_last.Count > 5000)
                foreach (var old in _last.Where(x => now - x.Value > TimeSpan.FromMinutes(5) && !_inFlight.Contains(x.Key)).Select(x => x.Key).ToList()) _last.Remove(old);
            return new Lease(this, user);
        }
    }

    private sealed class Lease(RunGate gate, Guid user) : IDisposable
    {
        private int _done;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 1) return;
            lock (gate._lock) gate._inFlight.Remove(user);
        }
    }
}
