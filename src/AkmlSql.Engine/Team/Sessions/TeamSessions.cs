using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Audit;
using Serilog;

namespace AkmlSql.Engine.Team.Sessions;

/// <summary>
/// Spec 048 (T055): what ending a sign-in session reaches outside the Team store — the bridge connections of that session and
/// the engine sessions (query tabs) bound to it. A seam so the session logic is tested without a transport or a database.
/// </summary>
public interface ITeamSessionEnvironment
{
    /// <summary>Closes the bridge connections of these sign-in sessions with <paramref name="reason"/>.</summary>
    int CloseBridgeConnections(IReadOnlyCollection<string> signInSessionIds, string reason);

    /// <summary>The engine sessions bound to these sign-in sessions.</summary>
    IReadOnlyList<string> EngineSessionsOf(IReadOnlyCollection<string> signInSessionIds);

    /// <summary>A query is running on the engine session.</summary>
    bool IsRunning(string engineSessionId);

    /// <summary>Closes the engine session's database connection (cancelling what runs) and marks it disconnected.</summary>
    void CloseEngineSession(string engineSessionId);
}

/// <summary>The engine's <see cref="ITeamSessionEnvironment"/>: <see cref="BridgeConnection"/> and the shared <see cref="RpcContext"/>.</summary>
public sealed class EngineSessionEnvironment : ITeamSessionEnvironment
{
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(2);
    private readonly Func<RpcContext?> _context;

    public EngineSessionEnvironment(Func<RpcContext?> context) => _context = context ?? throw new ArgumentNullException(nameof(context));

    public int CloseBridgeConnections(IReadOnlyCollection<string> signInSessionIds, string reason) =>
        BridgeConnection.CloseConnectionsForSignInSessions(signInSessionIds, reason);

    public IReadOnlyList<string> EngineSessionsOf(IReadOnlyCollection<string> signInSessionIds) =>
        _context()?.Sessions.SessionsBoundTo(signInSessionIds).Select(s => s.SessionId).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();

    public bool IsRunning(string engineSessionId) =>
        _context()?.SessionConnections?.TryGet(engineSessionId)?.IsRunning ?? false;

    public void CloseEngineSession(string engineSessionId)
    {
        if (_context() is not { } ctx) return;
        ctx.Sessions.DisconnectForEngine(engineSessionId);
        if (ctx.SessionConnections is { } connections)
        {
            _ = connections.CloseAsync(engineSessionId, CloseWait, CancellationToken.None).ContinueWith(
                t => Log.Warning(t.Exception, "TeamSessions: closing engine session {Session} failed", engineSessionId),
                TaskContinuationOptions.OnlyOnFaulted);
        }
    }
}

/// <summary>A sign-in session as the engine holds it (never the token).</summary>
public sealed record TeamSessionInfo(
    string SessionId,
    string UserId,
    DateTimeOffset CreatedUtc,
    DateTimeOffset LastActivityUtc,
    string? SourceAddress,
    string? BrowserLabel);

/// <summary>
/// Spec 048 (T055, research R5/R8, data-model §1.5): sign-in sessions. A token is 32 random bytes (base64url) and only its
/// SHA-256 is stored. Every request is served from memory: <see cref="Check"/> and <see cref="Validate"/> count as activity,
/// which is written to the store every 60 s and on dispose. Idle and maximum age are worked out from the current policy, so a
/// shorter policy takes effect at the next sweep (every 15 s). A session with a running query is not idle (FR-012).
/// <see cref="End"/> marks sessions ended, closes their browsers' connections and closes the engine sessions bound to them
/// within the call (SC-005). Sessions are rows, so they survive a restart (FR-016).
/// </summary>
public sealed class TeamSessions : ISignInSessionCheck, IDisposable
{
    private readonly TeamStore _store;
    private readonly TeamPolicyStore _policy;
    private readonly IAuditLog _audit;
    private readonly ITeamSessionEnvironment _env;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ConcurrentDictionary<string, Entry> _byId = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _idByHash = new(StringComparer.Ordinal);
    private readonly object _loadLock = new();
    private volatile bool _loaded;
    private Timer? _sweeper;
    private Timer? _flusher;

    public TeamSessions(TeamStore store, TeamPolicyStore policy, IAuditLog audit, ITeamSessionEnvironment env, Func<DateTimeOffset>? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _env = env ?? throw new ArgumentNullException(nameof(env));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Raised with the sign-in session ids that ended (for notices and caches).</summary>
    public event Action<IReadOnlyCollection<string>, string>? Ended;

    // ---------------------------------------------------------------- create / find

    public (string SessionId, string Token) Create(string userId, string? sourceAddress, string? browserLabel)
    {
        EnsureLoaded();
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var hash = HashOf(token);
        var id = Guid.NewGuid().ToString("N");
        var now = _clock();
        var policy = _policy.Get();
        var label = browserLabel is { Length: > 100 } ? browserLabel[..100] : browserLabel;

        using (var conn = _store.Open())
        {
            TeamStore.Exec(conn,
                "INSERT INTO sessions (id, token_hash, user_id, created_utc, last_activity_utc, idle_expires_utc, absolute_expires_utc, " +
                "source_address, browser_label) VALUES ($id, $h, $u, $t, $t, $i, $a, $s, $b)", null,
                ("$id", id), ("$h", hash), ("$u", userId), ("$t", TeamStore.Iso(now)),
                ("$i", TeamStore.Iso(now.AddMinutes(policy.IdleMinutes))), ("$a", TeamStore.Iso(now.AddHours(policy.MaxSessionHours))),
                ("$s", sourceAddress), ("$b", label));
        }

        var entry = new Entry(id, hash, userId, now, sourceAddress, label) { LastActivity = now };
        _byId[id] = entry;
        _idByHash[hash] = id;
        return (id, token);
    }

    /// <summary>The valid session a token belongs to (and counts as activity), or null.</summary>
    public TeamSessionInfo? Validate(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        EnsureLoaded();
        if (!_idByHash.TryGetValue(HashOf(token), out var id) || !_byId.TryGetValue(id, out var entry)) return null;
        if (ExpiryReason(entry, _clock(), _policy.Get()) != null) return null;
        Touch(entry);
        return entry.Info;
    }

    /// <summary>Why a token is not valid, in the words of data-model §1.5 (<c>signed_out</c> for one the engine does not know).</summary>
    public string WhyNotValid(string? token)
    {
        if (string.IsNullOrEmpty(token)) return "signed_out";
        EnsureLoaded();
        if (_idByHash.TryGetValue(HashOf(token), out var id) && _byId.TryGetValue(id, out var entry))
            return ExpiryReason(entry, _clock(), _policy.Get()) ?? "valid";

        using var conn = _store.OpenIfExists();
        if (conn == null) return "signed_out";
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT end_reason FROM sessions WHERE token_hash = $h";
        cmd.Parameters.AddWithValue("$h", HashOf(token));
        return cmd.ExecuteScalar() as string ?? "signed_out";
    }

    public SignInSessionCheck Check(string sessionId, string userId)
    {
        EnsureLoaded();
        if (!_byId.TryGetValue(sessionId, out var entry) || !string.Equals(entry.UserId, userId, StringComparison.Ordinal))
            return SignInSessionCheck.Ended(EndReasonInStore(sessionId) ?? "signed_out");
        if (ExpiryReason(entry, _clock(), _policy.Get()) is { } reason) return SignInSessionCheck.Ended(reason);
        Touch(entry);
        return SignInSessionCheck.ValidSession;
    }

    public void Touch(string sessionId)
    {
        if (_byId.TryGetValue(sessionId, out var entry)) Touch(entry);
    }

    public TeamSessionInfo? Get(string sessionId) => _byId.TryGetValue(sessionId, out var entry) ? entry.Info : null;

    /// <summary>The user's open sessions, newest first.</summary>
    public IReadOnlyList<TeamSessionInfo> ListOf(string userId)
    {
        EnsureLoaded();
        return _byId.Values.Where(e => e.UserId == userId).OrderByDescending(e => e.Created).Select(e => e.Info).ToList();
    }

    /// <summary>How many open sessions the user has.</summary>
    public int CountOf(string userId)
    {
        EnsureLoaded();
        return _byId.Values.Count(e => e.UserId == userId);
    }

    // ---------------------------------------------------------------- ending

    /// <summary>
    /// Ends these sessions with <paramref name="reason"/> (data-model §1.5) and returns how many were open. With
    /// <paramref name="closeOutside"/> false the caller closes the browsers' connections and the engine sessions itself (a Team
    /// transition does, with its own close reason and the grace of amendment A2).
    /// </summary>
    public int End(IReadOnlyCollection<string> sessionIds, string reason, bool closeOutside = true)
    {
        if (sessionIds == null || sessionIds.Count == 0) return 0;
        EnsureLoaded();
        var now = _clock();
        var ended = new List<Entry>();
        foreach (var id in sessionIds.Distinct(StringComparer.Ordinal))
        {
            if (_byId.TryRemove(id, out var entry))
            {
                _idByHash.TryRemove(entry.TokenHash, out _);
                ended.Add(entry);
            }
        }
        if (ended.Count == 0) return 0;

        using (var conn = _store.Open())
        using (var tx = conn.BeginTransaction())
        {
            foreach (var entry in ended)
            {
                TeamStore.Exec(conn,
                    "UPDATE sessions SET ended_utc = $t, end_reason = $r, last_activity_utc = $l WHERE id = $id AND ended_utc IS NULL", tx,
                    ("$t", TeamStore.Iso(now)), ("$r", reason), ("$l", TeamStore.Iso(entry.LastActivity)), ("$id", entry.Id));
            }
            tx.Commit();
        }

        var ids = ended.Select(e => e.Id).ToList();
        if (closeOutside) CloseOutside(ids, reason);
        foreach (var entry in ended)
        {
            _audit.Write(new AuditEvent
            {
                Event = AuditEvents.SessionEnded,
                Outcome = AuditOutcomes.Succeeded,
                UserId = entry.UserId,
                Target = "session:" + entry.Id,
                Details = JsonSerializer.Serialize(new { reason }),
            });
        }
        return ended.Count;
    }

    /// <summary>Ends every session of <paramref name="userId"/>, except <paramref name="exceptSessionId"/>.</summary>
    public int EndAllOf(string userId, string reason, string? exceptSessionId = null)
    {
        EnsureLoaded();
        var ids = _byId.Values.Where(e => e.UserId == userId && e.Id != exceptSessionId).Select(e => e.Id).ToList();
        return End(ids, reason);
    }

    /// <summary>Ends every session (Team mode turned off, a restore).</summary>
    public int EndAll(string reason, bool closeOutside = true)
    {
        EnsureLoaded();
        return End(_byId.Keys.ToList(), reason, closeOutside);
    }

    /// <summary>Ends sessions past their idle or maximum age. A session with a running query is not idle.</summary>
    public void Sweep()
    {
        EnsureLoaded();
        var now = _clock();
        var policy = _policy.Get();
        var expired = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var entry in _byId.Values)
        {
            var reason = ExpiryReason(entry, now, policy);
            if (reason == "idle" && HasRunningQuery(entry.Id))
            {
                Touch(entry);   // a running statement is activity (FR-012)
                continue;
            }
            if (reason == null) continue;
            if (!expired.TryGetValue(reason, out var list)) expired[reason] = list = new List<string>();
            list.Add(entry.Id);
        }
        foreach (var (reason, ids) in expired) End(ids, reason);
    }

    /// <summary>Writes the activity kept in memory to the store.</summary>
    public void Flush()
    {
        var dirty = _byId.Values.Where(e => e.Dirty).ToList();
        if (dirty.Count == 0 || !_store.Exists) return;
        var policy = _policy.Get();
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        foreach (var entry in dirty)
        {
            entry.Dirty = false;
            TeamStore.Exec(conn, "UPDATE sessions SET last_activity_utc = $l, idle_expires_utc = $i WHERE id = $id AND ended_utc IS NULL", tx,
                ("$l", TeamStore.Iso(entry.LastActivity)), ("$i", TeamStore.Iso(entry.LastActivity.AddMinutes(policy.IdleMinutes))),
                ("$id", entry.Id));
        }
        tx.Commit();
    }

    /// <summary>
    /// Re-reads the sessions after someone else changed the store (the support tool, research R22). A session that ended there
    /// has its connections closed here.
    /// </summary>
    /// <param name="closeEnded">False when the caller closes the connections itself (a Team transition the tool made).</param>
    public void Reload(bool closeEnded = true)
    {
        lock (_loadLock)
        {
            var before = _byId.Keys.ToHashSet(StringComparer.Ordinal);
            _byId.Clear();
            _idByHash.Clear();
            _loaded = false;
            LoadLocked();
            var gone = before.Where(id => !_byId.ContainsKey(id)).ToList();
            if (gone.Count == 0 || !closeEnded) return;
            foreach (var group in gone.GroupBy(id => EndReasonInStore(id) ?? "signed_out"))
                CloseOutside(group.ToList(), group.Key);
        }
    }

    public void StartBackground(TimeSpan sweepEvery, TimeSpan flushEvery)
    {
        _sweeper?.Dispose();
        _flusher?.Dispose();
        _sweeper = new Timer(_ => Safely(Sweep, "sweep"), null, sweepEvery, sweepEvery);
        _flusher = new Timer(_ => Safely(Flush, "flush"), null, flushEvery, flushEvery);
    }

    public void Dispose()
    {
        _sweeper?.Dispose();
        _flusher?.Dispose();
        Safely(Flush, "flush");
    }

    // ---------------------------------------------------------------- helpers

    private void CloseOutside(IReadOnlyCollection<string> signInSessionIds, string reason)
    {
        try
        {
            _env.CloseBridgeConnections(signInSessionIds, "session ended: " + reason);
            foreach (var engineSession in _env.EngineSessionsOf(signInSessionIds)) _env.CloseEngineSession(engineSession);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "TeamSessions: closing the connections of ended sessions failed");
        }
        try
        {
            Ended?.Invoke(signInSessionIds, reason);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "TeamSessions: an Ended subscriber failed");
        }
    }

    private bool HasRunningQuery(string signInSessionId)
    {
        try
        {
            return _env.EngineSessionsOf(new[] { signInSessionId }).Any(_env.IsRunning);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "TeamSessions: could not tell whether session {Session} runs a query", signInSessionId);
            return false;
        }
    }

    private static string? ExpiryReason(Entry entry, DateTimeOffset now, AkmlSql.Core.Ipc.Messages.TeamPolicyDto policy)
    {
        if (entry.Created.AddHours(policy.MaxSessionHours) <= now) return "max_age";
        if (entry.LastActivity.AddMinutes(policy.IdleMinutes) <= now) return "idle";
        return null;
    }

    private void Touch(Entry entry)
    {
        var now = _clock();
        if (now > entry.LastActivity)
        {
            entry.LastActivity = now;
            entry.Dirty = true;
        }
    }

    private string? EndReasonInStore(string sessionId)
    {
        using var conn = _store.OpenIfExists();
        if (conn == null) return null;
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT end_reason FROM sessions WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        return cmd.ExecuteScalar() as string;
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        lock (_loadLock)
        {
            if (!_loaded) LoadLocked();
        }
    }

    private void LoadLocked()
    {
        using (var conn = _store.OpenIfExists())
        {
            if (conn != null)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText =
                    "SELECT id, token_hash, user_id, created_utc, last_activity_utc, source_address, browser_label FROM sessions WHERE ended_utc IS NULL";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var entry = new Entry(reader.GetString(0), reader.GetString(1), reader.GetString(2),
                        TeamStore.ParseIso(reader.GetValue(3)) ?? DateTimeOffset.MinValue,
                        reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6))
                    {
                        LastActivity = TeamStore.ParseIso(reader.GetValue(4)) ?? DateTimeOffset.MinValue,
                    };
                    _byId[entry.Id] = entry;
                    _idByHash[entry.TokenHash] = entry.Id;
                }
            }
        }
        _loaded = true;
    }

    private static void Safely(Action action, string what)
    {
        try { action(); }
        catch (Exception ex) { Log.Warning(ex, "TeamSessions: {What} failed", what); }
    }

    internal static string HashOf(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class Entry
    {
        private long _lastActivityTicks;
        private int _dirty;

        public Entry(string id, string tokenHash, string userId, DateTimeOffset created, string? sourceAddress, string? browserLabel)
        {
            Id = id;
            TokenHash = tokenHash;
            UserId = userId;
            Created = created;
            SourceAddress = sourceAddress;
            BrowserLabel = browserLabel;
        }

        public string Id { get; }
        public string TokenHash { get; }
        public string UserId { get; }
        public DateTimeOffset Created { get; }
        public string? SourceAddress { get; }
        public string? BrowserLabel { get; }

        public DateTimeOffset LastActivity
        {
            get => new(Interlocked.Read(ref _lastActivityTicks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _lastActivityTicks, value.UtcTicks);
        }

        public bool Dirty
        {
            get => Volatile.Read(ref _dirty) != 0;
            set => Volatile.Write(ref _dirty, value ? 1 : 0);
        }

        public TeamSessionInfo Info => new(Id, UserId, Created, LastActivity, SourceAddress, BrowserLabel);
    }
}
