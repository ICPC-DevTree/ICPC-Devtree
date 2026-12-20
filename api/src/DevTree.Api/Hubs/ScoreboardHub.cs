using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using DevTree.Application;
using DevTree.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace DevTree.Api.Hubs;

// A computed scoreboard, shared by every request and every push for a short time. ETag identifies its exact content.
public sealed record ScoreboardEntry(ContestInfo Contest, Board Board, string ETag);

// Computes each scoreboard once and hands the same answer to everybody who asks (REST polls and hub pushes), instead of
// reading every submission of the contest again for every client. An answer is dropped when a result is stored
// (Invalidate) and in any case after a few seconds, so the freeze and the start/end times are always applied soon.
public sealed class ScoreboardService(IServiceScopeFactory scopes, TimeProvider clock)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(5);
    private const int MaxSlots = 2000;

    private sealed record Slot(long Generation, DateTime At, Task<ScoreboardEntry?> Task);
    private readonly ConcurrentDictionary<(int Contest, bool Live), Slot> _slots = new();
    private readonly ConcurrentDictionary<int, long> _generations = new();
    private readonly object _gate = new();

    public void Invalidate(int contestId) => _generations.AddOrUpdate(contestId, 1, (_, g) => g + 1);

    // null when the contest does not exist. live: the real standings, ignoring the freeze (staff only: the caller decides).
    public Task<ScoreboardEntry?> GetAsync(int contestId, bool live, CancellationToken ct)
    {
        var key = (contestId, live);
        var now = clock.GetUtcNow().UtcDateTime;
        var generation = _generations.GetValueOrDefault(contestId);
        Slot slot;
        lock (_gate)
        {
            if (!_slots.TryGetValue(key, out slot!) || slot.Generation != generation || now - slot.At >= Ttl || slot.Task.IsFaulted || slot.Task.IsCanceled)
            {
                if (_slots.Count >= MaxSlots) Prune(now);
                slot = new Slot(generation, now, Task.Run(() => ComputeAsync(contestId, live, now)));
                _slots[key] = slot;
            }
        }
        return slot.Task.WaitAsync(ct);
    }

    private void Prune(DateTime now)
    {
        foreach (var (key, slot) in _slots)
            if (now - slot.At >= Ttl) _slots.TryRemove(key, out _);
        if (_slots.Count >= MaxSlots) _slots.Clear();
    }

    private async Task<ScoreboardEntry?> ComputeAsync(int contestId, bool live, DateTime now)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IArenaStore>();
        if (await store.GetContestAsync(contestId, ct) is not { } c) return null;
        var problems = (await store.GetProblemsAsync(contestId, ct)).Select(p => (p.ProblemId, p.Label)).ToList();
        var subs = await store.GetScoringAsync(contestId, ct);
        var who = await store.GetParticipantsAsync(subs.Select(s => s.UserId).Distinct().ToList(), ct);
        var board = ArenaScoring.Compute(c, problems, subs, who, now, live);
        var etag = "\"" + Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(board)))[..32].ToLowerInvariant() + "\"";
        return new ScoreboardEntry(c, board, etag);
    }
}

// Who is subscribed to what. Keeps one connection from collecting groups without limit, one account from opening
// connections without limit, and tells the notifier which boards nobody is watching (those are not even computed).
public sealed class ScoreboardSubscriptions
{
    public const int MaxGroupsPerConnection = 4;
    public const int MaxJoinsPerConnection = 40;   // attempts, successful or not
    public const int MaxConnectionsPerUser = 10;

    public enum Budget { Ok, TooManyGroups, TooManyAttempts }

    private sealed class State(string user) { public readonly string User = user; public readonly HashSet<string> Groups = []; public int Attempts; }

    private readonly Dictionary<string, State> _connections = [];
    private readonly Dictionary<string, int> _perUser = [];
    private readonly Dictionary<string, int> _perGroup = [];
    private readonly object _gate = new();

    public bool TryOpen(string connectionId, string user)
    {
        lock (_gate)
        {
            _perUser.TryGetValue(user, out var n);
            if (n >= MaxConnectionsPerUser) return false;
            _perUser[user] = n + 1;
            _connections[connectionId] = new State(user);
            return true;
        }
    }

    public void Close(string connectionId)
    {
        lock (_gate)
        {
            if (!_connections.Remove(connectionId, out var s)) return;
            if (_perUser.TryGetValue(s.User, out var n)) { if (n <= 1) _perUser.Remove(s.User); else _perUser[s.User] = n - 1; }
            foreach (var g in s.Groups) Decrement(g);
        }
    }

    // Counts one join attempt and says whether this connection may take (one more) group.
    public Budget Spend(string connectionId, string group)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connectionId, out var s)) return Budget.TooManyAttempts;
            if (++s.Attempts > MaxJoinsPerConnection) return Budget.TooManyAttempts;
            return s.Groups.Contains(group) || s.Groups.Count < MaxGroupsPerConnection ? Budget.Ok : Budget.TooManyGroups;
        }
    }

    public void Add(string connectionId, string group)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connectionId, out var s) || !s.Groups.Add(group)) return;
            _perGroup[group] = _perGroup.GetValueOrDefault(group) + 1;
        }
    }

    public bool Remove(string connectionId, string group)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(connectionId, out var s) || !s.Groups.Remove(group)) return false;
            Decrement(group);
            return true;
        }
    }

    public bool HasSubscribers(string group) { lock (_gate) return _perGroup.GetValueOrDefault(group) > 0; }

    private void Decrement(string group)
    {
        if (!_perGroup.TryGetValue(group, out var n)) return;
        if (n <= 1) _perGroup.Remove(group); else _perGroup[group] = n - 1;
    }
}

// Carries only a "changed" ping. Clients then fetch the scoreboard over REST, where the freeze rules are applied once.
// Two kinds of group per contest: the public board (what contestants see, freeze applied) and the live board (staff who
// chose to see past the freeze). A ping goes to a group only when the board that group sees actually changed.
[Authorize]
public class ScoreboardHub(ScoreboardService boards, ScoreboardSubscriptions subscriptions, ArenaOptions options, IConfiguration config) : Hub
{
    public static string Group(int contestId, bool live = false) => live ? $"contest-{contestId}-live" : $"contest-{contestId}";

    public override async Task OnConnectedAsync()
    {
        var user = Context.UserIdentifier ?? Context.User?.Identity?.Name ?? Context.ConnectionId;
        if (!OriginAllowed() || !subscriptions.TryOpen(Context.ConnectionId, user))
        {
            Context.Abort();
            return;
        }
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        subscriptions.Close(Context.ConnectionId); // SignalR drops the connection's groups by itself
        return base.OnDisconnectedAsync(exception);
    }

    public Task Join(int contestId) => JoinAsync(contestId, live: false);

    // The real standings need the same role the REST endpoint asks for.
    public Task JoinLive(int contestId) => JoinAsync(contestId, live: true);

    public async Task Leave(int contestId)
    {
        if (contestId <= 0) return;
        foreach (var live in new[] { false, true })
        {
            var group = Group(contestId, live);
            if (subscriptions.Remove(Context.ConnectionId, group))
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, group);
        }
    }

    private async Task JoinAsync(int contestId, bool live)
    {
        if (!options.Enabled) throw new HubException("The contest arena is not enabled on this server.");
        if (contestId <= 0) throw new HubException("Unknown contest.");
        if (live && !Context.User!.IsInRole(Role.Coach) && !Context.User.IsInRole(Role.Admin)) throw new HubException("Not allowed.");

        var group = Group(contestId, live);
        switch (subscriptions.Spend(Context.ConnectionId, group))
        {
            case ScoreboardSubscriptions.Budget.TooManyAttempts:
                Context.Abort();
                throw new HubException("Too many requests.");
            case ScoreboardSubscriptions.Budget.TooManyGroups:
                throw new HubException("Too many contests are open on this connection.");
        }

        // Same rule as GET /api/contests/{id}: any signed-in user may follow a contest that exists. The answer is cached,
        // so guessing ids does not become a database query each time.
        if (await boards.GetAsync(contestId, false, Context.ConnectionAborted) is null) throw new HubException("Unknown contest.");

        await Groups.AddToGroupAsync(Context.ConnectionId, group);
        subscriptions.Add(Context.ConnectionId, group);
    }

    // A browser opening a socket for another site would carry the visitor's cookies: only this site (or a configured origin) may connect.
    private bool OriginAllowed()
    {
        var http = Context.GetHttpContext();
        var origin = http?.Request.Headers.Origin.ToString();
        if (http is null || string.IsNullOrEmpty(origin)) return true; // not a browser
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (string.Equals(uri.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase)) return true;
        var allowed = config["Cors:Origins"]?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        return allowed.Any(a => string.Equals(a.TrimEnd('/'), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class HubScoreboardNotifier(IHubContext<ScoreboardHub> hub, ScoreboardService boards, ScoreboardSubscriptions subscriptions, ILogger<HubScoreboardNotifier> logger) : IScoreboardNotifier
{
    // Results that arrive within this window are announced once.
    private static readonly TimeSpan Window = TimeSpan.FromMilliseconds(400);

    private readonly ConcurrentDictionary<int, byte> _scheduled = new();
    private readonly ConcurrentDictionary<(int Contest, bool Live), string> _sent = new();

    public Task ChangedAsync(int contestId, CancellationToken ct)
    {
        boards.Invalidate(contestId);
        if (_scheduled.TryAdd(contestId, 0)) _ = Task.Run(() => PushAsync(contestId));
        return Task.CompletedTask;
    }

    private async Task PushAsync(int contestId)
    {
        try
        {
            await Task.Delay(Window);
            _scheduled.TryRemove(contestId, out _); // a result stored from here on schedules the next push
            foreach (var live in new[] { false, true })
            {
                var group = ScoreboardHub.Group(contestId, live);
                if (!subscriptions.HasSubscribers(group)) { _sent.TryRemove((contestId, live), out _); continue; }
                var entry = await boards.GetAsync(contestId, live, CancellationToken.None);
                if (entry is null) continue;
                // A frozen board does not move while runs are judged, and a late run after a solve changes nothing visible.
                if (_sent.TryGetValue((contestId, live), out var last) && last == entry.ETag) continue;
                _sent[(contestId, live)] = entry.ETag;
                await hub.Clients.Group(group).SendAsync("changed", contestId);
            }
        }
        catch (Exception e)
        {
            logger.LogWarning("Could not announce a scoreboard change ({Error})", e.GetType().Name);
        }
    }
}
