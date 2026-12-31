using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Audit;
using Microsoft.Data.Sqlite;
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

    /// <summary>Sends an <c>AccountNotice</c> to the bridge connections of this sign-in session.</summary>
    void Notify(string signInSessionId, string kind, string? text);
}

/// <summary>The engine's <see cref="ITeamSessionEnvironment"/>: <see cref="BridgeConnection"/> and the shared <see cref="RpcContext"/>.</summary>
public sealed class EngineSessionEnvironment : ITeamSessionEnvironment
{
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
        if (_context() is { } ctx) AkmlSql.Engine.Team.Connections.TeamConnections.CloseEngineSession(ctx, engineSessionId);
    }

    public void Notify(string signInSessionId, string kind, string? text) =>
        BridgeConnection.NotifySignInSession(signInSessionId, TeamNotifier.Frame(kind, text));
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
/// except for what a page sends by itself; it is written to the store every 60 s and on dispose. The browsers of a session that
/// goes idle in a minute are warned (UI test 2026-12-29, SI-21). Idle and maximum age are worked out from the current policy, so a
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
    // Code review of PR #262: requests read these maps without a lock, so a reload never empties them in place. It builds new
    // ones and swaps them in with one assignment; Create, End and Reload change them under _loadLock, so neither a sign-in made
    // during a reload is dropped by the swap nor a session ended during it brought back.
    private volatile SessionMaps _maps = new();
    private readonly object _loadLock = new();
    private volatile bool _loaded;

    private ConcurrentDictionary<string, Entry> ById => _maps.ById;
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
        var label = CleanLabel(browserLabel);

        lock (_loadLock)
        {
            using (var conn = _store.Open())
            {
                TeamStore.Exec(conn,
                    "INSERT INTO sessions (id, token_hash, user_id, created_utc, last_activity_utc, idle_expires_utc, absolute_expires_utc, " +
                    "source_address, browser_label) VALUES ($id, $h, $u, $t, $t, $i, $a, $s, $b)", null,
                    ("$id", id), ("$h", hash), ("$u", userId), ("$t", TeamStore.Iso(now)),
                    ("$i", TeamStore.Iso(now.AddMinutes(policy.IdleMinutes))), ("$a", TeamStore.Iso(now.AddHours(policy.MaxSessionHours))),
                    ("$s", sourceAddress), ("$b", label));
            }
            _maps.Add(new Entry(id, hash, userId, now, sourceAddress, label) { LastActivity = now });
        }
        return (id, token);
    }

    /// <summary>The label is the browser's own word and is shown in lists: one line, no direction marks, at most 100 characters.</summary>
    private static string? CleanLabel(string? label)
    {
        if (label == null) return null;
        var clean = string.Concat(label.Where(c => !char.IsControl(c) && char.GetUnicodeCategory(c) is not (UnicodeCategory.Format
            or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate))).Trim();
        return clean.Length > 100 ? clean[..100] : clean;
    }

    /// <summary>The valid session a token belongs to (and counts as activity), or null.</summary>
    public TeamSessionInfo? Validate(string? token) => Validate(token, null, out _);

    /// <summary>
    /// The valid session a token belongs to, or null. UI test 2026-12-29, SI-21: it counts as activity, except when a page that
    /// used the session before connects again (<paramref name="reconnected"/>), which it does by itself after a link drop.
    /// </summary>
    /// <param name="page">The page's own id (<c>HandshakeRequest.ClientInstanceId</c>); null or unusable counts as a new page.</param>
    public TeamSessionInfo? Validate(string? token, string? page, out bool reconnected)
    {
        reconnected = false;
        if (string.IsNullOrEmpty(token)) return null;
        EnsureLoaded();
        var maps = _maps;
        if (!maps.IdByHash.TryGetValue(HashOf(token), out var id) || !maps.ById.TryGetValue(id, out var entry)) return null;
        if (ExpiryReason(entry, _clock(), _policy.Current()) != null) return null;
        reconnected = BridgeConnection.IsValidId(page) && !entry.AddPage(page!);
        if (reconnected) entry.IdleWarned = false;   // the page dropped the warning with the link: the next sweep says it again
        else Touch(entry);
        return entry.Info;
    }

    /// <summary>SI-21: the page that signed in, so that its first reconnect is known as one.</summary>
    public void RememberPage(string sessionId, string? page)
    {
        if (BridgeConnection.IsValidId(page) && ById.TryGetValue(sessionId, out var entry)) entry.AddPage(page!);
    }

    /// <summary>Why a token is not valid, in the words of data-model §1.5 (<see cref="TeamStore.MissingSessionReason"/> for one the store does not know).</summary>
    public string WhyNotValid(string? token)
    {
        if (string.IsNullOrEmpty(token)) return "unknown";
        EnsureLoaded();
        var maps = _maps;
        if (maps.IdByHash.TryGetValue(HashOf(token), out var id) && maps.ById.TryGetValue(id, out var entry))
            return ExpiryReason(entry, _clock(), _policy.Current()) ?? "valid";

        using var conn = _store.OpenIfExists();
        if (conn == null) return "unknown";
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT end_reason FROM sessions WHERE token_hash = $h";
        cmd.Parameters.AddWithValue("$h", HashOf(token));
        return cmd.ExecuteScalar() as string ?? TeamStore.MissingSessionReason(conn);
    }

    public SignInSessionCheck Check(string sessionId, string userId) => Check(sessionId, userId, isActivity: true);

    public SignInSessionCheck Check(string sessionId, string userId, bool isActivity)
    {
        EnsureLoaded();
        if (!ById.TryGetValue(sessionId, out var entry) || !string.Equals(entry.UserId, userId, StringComparison.Ordinal))
            return SignInSessionCheck.Ended(EndReasonInStore(sessionId));
        if (ExpiryReason(entry, _clock(), _policy.Current()) is { } reason) return SignInSessionCheck.Ended(reason);
        if (isActivity) Touch(entry);
        return SignInSessionCheck.ValidSession;
    }

    public void Touch(string sessionId)
    {
        if (ById.TryGetValue(sessionId, out var entry)) Touch(entry);
    }

    public TeamSessionInfo? Get(string sessionId) => ById.TryGetValue(sessionId, out var entry) ? entry.Info : null;

    /// <summary>The user's open sessions, newest first.</summary>
    public IReadOnlyList<TeamSessionInfo> ListOf(string userId)
    {
        EnsureLoaded();
        return ById.Values.Where(e => e.UserId == userId).OrderByDescending(e => e.Created).Select(e => e.Info).ToList();
    }

    /// <summary>How many open sessions the user has.</summary>
    public int CountOf(string userId)
    {
        EnsureLoaded();
        return ById.Values.Count(e => e.UserId == userId);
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
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        lock (_loadLock)
        {
            var maps = _maps;
            foreach (var id in sessionIds.Distinct(StringComparer.Ordinal))
            {
                if (maps.ById.TryRemove(id, out var entry))
                {
                    maps.IdByHash.TryRemove(entry.TokenHash, out _);
                    ended.Add(entry);
                }
            }
            if (ended.Count == 0) return 0;

            using var conn = _store.Open();
            using var tx = conn.BeginTransaction();
            foreach (var entry in ended)
            {
                TeamStore.Exec(conn,
                    "UPDATE sessions SET ended_utc = $t, end_reason = $r, last_activity_utc = $l WHERE id = $id AND ended_utc IS NULL", tx,
                    ("$t", TeamStore.Iso(now)), ("$r", reason), ("$l", TeamStore.Iso(entry.LastActivity)), ("$id", entry.Id));
                // For the audit: it opens the store for each name it is not given (UI test 2026-12-29, LE-1).
                if (!names.ContainsKey(entry.UserId)) names[entry.UserId] = NameOf(conn, tx, entry.UserId);
            }
            tx.Commit();
        }

        var ids = ended.Select(e => e.Id).ToList();
        if (closeOutside) CloseOutside(ids, reason);
        _audit.WriteAll(ended.Select(entry => new AuditEvent
        {
            Event = AuditEvents.SessionEnded,
            Outcome = AuditOutcomes.Succeeded,
            UserId = entry.UserId,
            Username = names.GetValueOrDefault(entry.UserId),
            Target = "session:" + entry.Id,
            Details = JsonSerializer.Serialize(new { reason }),
        }).ToList());
        return ended.Count;
    }

    /// <summary>Ends every session of <paramref name="userId"/>, except <paramref name="exceptSessionId"/>.</summary>
    public int EndAllOf(string userId, string reason, string? exceptSessionId = null)
    {
        EnsureLoaded();
        var ids = ById.Values.Where(e => e.UserId == userId && e.Id != exceptSessionId).Select(e => e.Id).ToList();
        return End(ids, reason);
    }

    /// <summary>Ends every session (Team mode turned off, a restore).</summary>
    public int EndAll(string reason, bool closeOutside = true)
    {
        EnsureLoaded();
        return End(ById.Keys.ToList(), reason, closeOutside);
    }

    /// <summary>Ends sessions past their idle or maximum age. A session with a running query is not idle.</summary>
    public void Sweep()
    {
        EnsureLoaded();
        var now = _clock();
        var policy = _policy.Get();
        var expired = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var entry in ById.Values)
        {
            var reason = ExpiryReason(entry, now, policy);
            if (reason == "idle" && HasRunningQuery(entry.Id))
            {
                Touch(entry);   // a running statement is activity (FR-012)
                continue;
            }
            if (reason == null)
            {
                WarnBeforeIdle(entry, now, policy);
                continue;
            }
            if (!expired.TryGetValue(reason, out var list)) expired[reason] = list = new List<string>();
            list.Add(entry.Id);
        }
        foreach (var (reason, ids) in expired) End(ids, reason);
    }

    /// <summary>Writes the activity kept in memory to the store.</summary>
    public void Flush()
    {
        var dirty = ById.Values.Where(e => e.Dirty).ToList();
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
        List<string> gone;
        lock (_loadLock)
        {
            var before = _maps;
            var fresh = Load(before);
            _maps = fresh;   // one assignment: a request sees the old sessions or the new, never none
            _loaded = true;
            gone = before.ById.Keys.Where(id => !fresh.ById.ContainsKey(id)).ToList();
        }
        if (gone.Count == 0 || !closeEnded) return;
        foreach (var group in gone.GroupBy(EndReasonInStore))
            CloseOutside(group.ToList(), group.Key);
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
        if (entry.IdleWarned)
        {
            entry.IdleWarned = false;
            Notify(entry, AccountNoticeKinds.IdleCleared, null);
        }
    }

    /// <summary>How long before the end the browsers are warned; the sweep makes it 45 to 60 seconds.</summary>
    private static readonly TimeSpan IdleWarningTime = TimeSpan.FromSeconds(60);

    internal const string IdleWarningText =
        "You will be signed out in about a minute, because nothing was done here for a while. Press a key or click anywhere to stay signed in.";

    private void WarnBeforeIdle(Entry entry, DateTimeOffset now, AkmlSql.Core.Ipc.Messages.TeamPolicyDto policy)
    {
        var last = entry.LastActivity;
        if (entry.IdleWarned || last.AddMinutes(policy.IdleMinutes) - now > IdleWarningTime || HasRunningQuery(entry.Id)) return;
        entry.IdleWarned = true;
        // A request that came in just now saw no warning to take back.
        if (entry.LastActivity != last) entry.IdleWarned = false;
        else Notify(entry, AccountNoticeKinds.IdleWarning, IdleWarningText);
    }

    private void Notify(Entry entry, string kind, string? text) => Safely(() => _env.Notify(entry.Id, kind, text), "notice");

    private static string? NameOf(SqliteConnection conn, SqliteTransaction tx, string userId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT username FROM users WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", userId);
        return cmd.ExecuteScalar() as string;
    }

    private string EndReasonInStore(string sessionId)
    {
        using var conn = _store.OpenIfExists();
        if (conn == null) return "unknown";
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT end_reason FROM sessions WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        return cmd.ExecuteScalar() as string ?? TeamStore.MissingSessionReason(conn);
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        lock (_loadLock)
        {
            if (_loaded) return;
            _maps = Load(null);
            _loaded = true;
        }
    }

    /// <summary>The open sessions in the store. A session already held keeps its entry, and with it the activity not yet
    /// flushed (a reload would otherwise move its idle clock back to the last flush).</summary>
    private SessionMaps Load(SessionMaps? previous)
    {
        var maps = new SessionMaps();
        using var conn = _store.OpenIfExists();
        if (conn == null) return maps;
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT id, token_hash, user_id, created_utc, last_activity_utc, source_address, browser_label FROM sessions WHERE ended_utc IS NULL";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var stored = TeamStore.ParseIso(reader.GetValue(4)) ?? DateTimeOffset.MinValue;
            if (previous != null && previous.ById.TryGetValue(id, out var held) && held.TokenHash == reader.GetString(1))
            {
                if (stored > held.LastActivity) held.LastActivity = stored;
                maps.Add(held);
                continue;
            }
            maps.Add(new Entry(id, reader.GetString(1), reader.GetString(2),
                TeamStore.ParseIso(reader.GetValue(3)) ?? DateTimeOffset.MinValue,
                reader.IsDBNull(5) ? null : reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetString(6))
            {
                LastActivity = stored,
            });
        }
        return maps;
    }

    private sealed class SessionMaps
    {
        public ConcurrentDictionary<string, Entry> ById { get; } = new(StringComparer.Ordinal);
        public ConcurrentDictionary<string, string> IdByHash { get; } = new(StringComparer.Ordinal);

        public void Add(Entry entry)
        {
            ById[entry.Id] = entry;
            IdByHash[entry.TokenHash] = entry.Id;
        }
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
        private bool _idleWarned;
        private readonly HashSet<string> _pages = new(StringComparer.Ordinal);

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

        /// <summary>
        /// Notes a page that uses the session (every load of a page is a new one); false when it did before. A session with very
        /// many page loads forgets the old ones, whose next reconnect then counts as activity once.
        /// </summary>
        public bool AddPage(string page)
        {
            lock (_pages)
            {
                if (_pages.Contains(page)) return false;
                if (_pages.Count >= 200) _pages.Clear();
                return _pages.Add(page);
            }
        }

        /// <summary>Its browsers show that it is about to go idle.</summary>
        public bool IdleWarned
        {
            get => Volatile.Read(ref _idleWarned);
            set => Volatile.Write(ref _idleWarned, value);
        }

        public bool Dirty
        {
            get => Volatile.Read(ref _dirty) != 0;
            set => Volatile.Write(ref _dirty, value ? 1 : 0);
        }

        public TeamSessionInfo Info => new(Id, UserId, Created, LastActivity, SourceAddress, BrowserLabel);
    }
}
