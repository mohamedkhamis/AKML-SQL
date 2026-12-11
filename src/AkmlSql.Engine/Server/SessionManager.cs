using System.Collections.Concurrent;
using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team.Sessions;
using Serilog;

namespace AkmlSql.Engine.Server;

/// <summary>
/// The engine sessions (one per query window or web tab). Spec 048 (authorization.md §5, research R10): a session created by
/// a bridge principal is stamped with its user and sign-in session, and for any other principal it is absent — reads return
/// nothing and changes are ignored (and logged), so a foreign session is never named or confirmed. A caller with no principal
/// (the named pipe, in-process calls) sees every session, as before.
/// </summary>
public class SessionManager
{
    private const int MaxDocumentSizeChars = 10 * 1024 * 1024; // 10 MB
    private readonly ConcurrentDictionary<string, SessionState> _sessions = new();

    /// <summary>Spec 048: who the current request acts for; null over the named pipe.</summary>
    public Func<TeamPrincipal?> Principal { get; init; } = () => TeamPrincipal.Current;

    public int SessionCount => _sessions.Count;

    /// <summary>
    /// Spec 048: whether the current principal may use <paramref name="sessionId"/>. True when there is no principal, no such
    /// session (a request may create it) or the session is the principal's own.
    /// </summary>
    public bool IsAccessible(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return true;
        var principal = Principal();
        return principal == null || !_sessions.TryGetValue(sessionId!, out var session) || Owns(principal, session);
    }

    /// <summary>Spec 048: the sessions <paramref name="userId"/> created (for ending a sign-in session, revoking a grant).</summary>
    public IEnumerable<SessionState> SessionsOf(string userId) =>
        _sessions.Values.Where(s => string.Equals(s.OwnerUserId, userId, StringComparison.Ordinal)).ToList();

    /// <summary>
    /// Spec 048 (T127): every session, whoever owns it. For the engine's own housekeeping (a revoked grant disconnects the
    /// sessions on it), never for a request's answer.
    /// </summary>
    public IReadOnlyList<SessionState> AllSessionsForEngine() => _sessions.Values.ToList();

    /// <summary>Spec 048: every session id, whoever owns it (Team mode transitions clear them all).</summary>
    public IReadOnlyList<string> AllSessionIds() => _sessions.Keys.ToList();

    /// <summary>
    /// Spec 048 (research R8): the engine sessions last connected from any of <paramref name="signInSessionIds"/>, whoever
    /// asks. For the engine's own housekeeping (ending sign-in sessions), never for a request's answer.
    /// </summary>
    public IReadOnlyList<SessionState> SessionsBoundTo(IReadOnlyCollection<string> signInSessionIds)
    {
        var ids = new HashSet<string>(signInSessionIds, StringComparer.Ordinal);
        return _sessions.Values.Where(s => s.SignInSessionId is { } sid && ids.Contains(sid)).ToList();
    }

    /// <summary>
    /// Spec 048: the engine itself disconnects a session (its sign-in session ended, its grant was revoked), whoever the
    /// current request acts for. Like <see cref="Disconnect"/> otherwise.
    /// </summary>
    public void DisconnectForEngine(string sessionId)
    {
        if (!_sessions.TryGetValue(sessionId, out var session)) return;
        session.ChangeConnection(ClearConnection);
    }

    /// <summary>Spec 048: forgets every session (a Team mode transition or a restore).</summary>
    public void ClearAll() => _sessions.Clear();

    private static bool Owns(TeamPrincipal principal, SessionState session) =>
        string.Equals(session.OwnerUserId, principal.UserId, StringComparison.Ordinal);

    /// <summary>The session when the current principal may use it; null when it is absent or someone else's.</summary>
    private SessionState? Accessible(string sessionId, string operation)
    {
        if (!_sessions.TryGetValue(sessionId, out var session)) return null;
        var principal = Principal();
        if (principal == null || Owns(principal, session)) return session;
        Log.Warning("SessionManager.{Operation}: ignored for session {Session}: it is not user {User}'s", operation, sessionId, principal.UserId);
        return null;
    }

    /// <param name="stamp">Spec 048: notes the shared connection and grant level on the session in the same step as the new
    /// connection string (<see cref="SessionState.ChangeConnection"/>); null clears them.</param>
    public void UpdateSession(ConnectionInfo info, System.Action<SessionState>? stamp = null)
    {
        var principal = Principal();
        if (principal != null && _sessions.TryGetValue(info.SessionId, out var current) && !Owns(principal, current))
        {
            Log.Warning("SessionManager.UpdateSession: ignored for session {Session}: it is not user {User}'s", info.SessionId, principal.UserId);
            return;
        }

        // Scrub password before logging the connection string so the log is safe
        // to share. This is our primary diagnostic for diagnosing which connection
        // info is being associated with each session.
        var kind = DatabaseKindNames.FromInt(info.Kind);
        string scrubbedDataSource = ScrubbedDataSource(kind, info.ConnectionString);

        _sessions.AddOrUpdate(info.SessionId,
            _ =>
            {
                Log.Information(
                    "SessionManager.UpdateSession (CREATE): session={Session} server={Server} db={Db}",
                    info.SessionId, scrubbedDataSource, info.DatabaseName);
                var created = new SessionState
                {
                    SessionId = info.SessionId,
                    ConnectionString = info.ConnectionString,
                    ServerVersion = info.ServerVersion,
                    EngineEdition = info.EngineEdition,
                    DatabaseName = info.DatabaseName,
                    IsConnected = true,
                    Kind = kind,
                    // Spec 048: whose session this is, and the sign-in session it was opened in.
                    OwnerUserId = principal?.UserId,
                    SignInSessionId = principal?.SessionId,
                };
                stamp?.Invoke(created);   // before anyone can see the session
                return created;
            },
            (_, existing) =>
            {
                if (principal != null && !Owns(principal, existing))
                {
                    // Created by someone else between the check above and here: leave it as it is.
                    Log.Warning("SessionManager.UpdateSession: ignored for session {Session}: it is not user {User}'s",
                        info.SessionId, principal.UserId);
                    return existing;
                }
                string oldServer = ScrubbedDataSource(existing.Kind, existing.ConnectionString);
                Log.Information(
                    "SessionManager.UpdateSession (MODIFY): session={Session} oldServer={OldServer} newServer={NewServer} newDb={Db}",
                    info.SessionId, oldServer, scrubbedDataSource, info.DatabaseName);
                existing.ChangeConnection(s =>
                {
                    s.ConnectionString = info.ConnectionString;
                    s.ServerVersion = info.ServerVersion;
                    s.EngineEdition = info.EngineEdition;
                    s.DatabaseName = info.DatabaseName;
                    s.IsConnected = true;
                    // Spec 042: a new connection starts clean. Whatever search path the previous connection held
                    // (possibly of the other kind) does not carry over; its transaction went with the persistent
                    // connection, which the connection-changed handler disposes.
                    s.Kind = kind;
                    s.SearchPath = System.Array.Empty<string>();
                    s.ServerVersionText = string.Empty;
                    // Spec 043 follow-up (review): who connected it is noted again by the caller (SessionPasswordCopy.NoteConnected);
                    // until then no page may copy the new connection's password.
                    s.BridgeOrigin = null;
                    // Spec 048: the owner may come back from a new sign-in session (after signing in again); its end ends this one.
                    if (principal != null) s.SignInSessionId = principal.SessionId;
                    // A new connection: the shared connection and grant it uses come with it, in the same step (or none).
                    s.SharedConnectionId = null;
                    s.SharedConnectionName = null;
                    s.GrantLevel = null;
                    stamp?.Invoke(s);
                });
                return existing;
            });
    }

    public void UpdateDocument(DocumentChange change)
    {
        if (Accessible(change.SessionId, nameof(UpdateDocument)) is { } session)
        {
            if (change is { ChangeType: 0, FullText: not null }) // Full
            {
                if (change.FullText.Length > MaxDocumentSizeChars)
                {
                    Log.Warning("DocumentChange for session {SessionId} exceeds size limit ({Size:N0} chars), update ignored",
                        change.SessionId, change.FullText.Length);
                    return;
                }
                session.DocumentText = change.FullText;
            }
        }
    }

    /// <summary>
    /// Spec 041 (R26, R27): the session moved to another database on the same connection (the database selector,
    /// or a script's <c>USE</c>). Updates the database and connection string only — unlike
    /// <see cref="UpdateSession"/>, nothing here is a new connection, so the persistent one is kept.
    /// </summary>
    public void SetDatabase(string sessionId, string databaseName, string connectionString)
    {
        if (Accessible(sessionId, nameof(SetDatabase)) is not { } session) return;
        Log.Information("SessionManager.SetDatabase: session={Session} {OldDb} -> {NewDb}", sessionId, session.DatabaseName, databaseName);
        session.ChangeConnection(s =>
        {
            s.DatabaseName = databaseName;
            s.ConnectionString = connectionString;
        });
    }

    /// <summary>The session, or null when it does not exist or (spec 048) belongs to another user.</summary>
    public SessionState? GetSession(string sessionId)
    {
        if (string.IsNullOrEmpty(sessionId) || !_sessions.TryGetValue(sessionId, out var session)) return null;
        var principal = Principal();
        return principal == null || Owns(principal, session) ? session : null;
    }

    /// <summary>
    /// Spec 042: the database kind of a session. A missing, empty or unknown session is SQL Server, so a stray
    /// request, or one from a client that predates the feature, takes the existing path.
    /// </summary>
    public DatabaseKind KindOf(string? sessionId)
    {
        if (string.IsNullOrEmpty(sessionId)) return DatabaseKind.SqlServer;
        return GetSession(sessionId!) is { } session ? session.Kind : DatabaseKind.SqlServer;
    }

    /// <summary>
    /// The host (data source) of a connection string for logging, never the whole string: it may hold a
    /// password. Falls back to "(unknown)" when the string does not parse as the session's kind.
    /// </summary>
    private static string ScrubbedDataSource(DatabaseKind kind, string? connectionString)
    {
        try
        {
            if (kind == DatabaseKind.PostgreSql)
            {
                var pg = new Npgsql.NpgsqlConnectionStringBuilder(connectionString ?? string.Empty);
                return string.IsNullOrEmpty(pg.Host) ? "(unknown)" : pg.Host + ":" + pg.Port;
            }

            var cb = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(connectionString ?? string.Empty);
            return cb.DataSource ?? "(unknown)";
        }
        catch
        {
            return "(unknown)";
        }
    }

    /// <summary>
    /// The session no longer has a database connection: requests that need one answer "no connection" until the next
    /// <c>ConnectionChanged</c>. Its document is kept (completion still works offline).
    /// </summary>
    public void Disconnect(string sessionId)
    {
        if (Accessible(sessionId, nameof(Disconnect)) is not { } session) return;
        session.ChangeConnection(ClearConnection);
    }

    /// <summary>No connection, and so no shared connection or grant level either (code review of PR #262: left behind, a
    /// later recheck found the session still "on" the connection, closed it again and told its user again).</summary>
    private static void ClearConnection(SessionState s)
    {
        s.IsConnected = false;
        s.ConnectionString = string.Empty;
        s.SharedConnectionId = null;
        s.SharedConnectionName = null;
        s.GrantLevel = null;
    }

    public void RemoveSession(string sessionId)
    {
        if (Accessible(sessionId, nameof(RemoveSession)) is null) return;
        _sessions.TryRemove(sessionId, out _);
    }
}

public class SessionState
{
    public string SessionId { get; set; } = string.Empty;
    public string ConnectionString { get; set; } = string.Empty;
    public int ServerVersion { get; set; }
    public int EngineEdition { get; set; }
    public string DatabaseName { get; set; } = string.Empty;
    public bool IsConnected { get; set; }
    public string DocumentText { get; set; } = string.Empty;
    public int DocumentVersion { get; set; }

    /// <summary>Spec 042: SQL Server or PostgreSQL; decides which implementation serves the session's requests.</summary>
    public DatabaseKind Kind { get; set; } = DatabaseKind.SqlServer;

    /// <summary>Spec 042: PostgreSQL's <c>server_version</c> text (for example <c>18.1</c>) for the status bar; empty for SQL Server.</summary>
    public string ServerVersionText { get; set; } = string.Empty;

    /// <summary>Spec 042 (FR-061): the PostgreSQL search path (<c>current_schemas(false)</c>) at connect time and after <c>SET search_path</c>.</summary>
    public string[] SearchPath { get; set; } = System.Array.Empty<string>();

    /// <summary>
    /// Spec 043 follow-up (review): the web page that connected the session over the bridge (<c>BridgeConnection.Current</c>:
    /// <c>page:{id}</c>, or <c>socket:{id}</c> for a client that sends no page id); null when it was connected over the named
    /// pipe. A new query tab may take this session's password only from the same page (<c>SessionPasswordCopy</c>). It goes
    /// with the session when the tab is closed (<see cref="SessionManager.RemoveSession"/>).
    /// </summary>
    public string? BridgeOrigin { get; set; }

    /// <summary>
    /// Spec 043 follow-up (review, round 3): the SQL Server server, login and authentication the session's schema caches were
    /// loaded for (<c>ConnectionChangedHandler.ServerIdentity</c>: never the password or the database); null until the first
    /// <c>ConnectionChanged</c>. A connect whose identity differs drops the session's caches, or a database of the same
    /// name on the previous server would be offered for the new one. It survives <see cref="SessionManager.Disconnect"/>, which
    /// clears only the connection string, so a tab reattached to its own server keeps its caches and a tab disconnected and then
    /// connected elsewhere does not. Spec 043 follow-up (review, round 4): a PostgreSQL connect notes its own
    /// (<c>ConnectionChangedHandler.PostgresIdentity</c>: <c>pg://host:port</c> and the role), which never equals a SQL Server
    /// one, so a move between the kinds always counts as a move to another server.
    /// </summary>
    public string? SchemaIdentity { get; set; }

    /// <summary>
    /// Spec 048 (authorization.md §5): the user whose session this is — stamped when a bridge principal creates it (the owner,
    /// <c>owner</c>, while Team mode is not on); null for a session created over the named pipe. Only this user sees it.
    /// </summary>
    public string? OwnerUserId { get; set; }

    /// <summary>Spec 048: the sign-in session it was last connected from; ending that sign-in session closes this one.</summary>
    public string? SignInSessionId { get; set; }

    /// <summary>Spec 048 (authorization.md §7): the shared connection it is connected through, if any.</summary>
    public string? SharedConnectionId { get; set; }

    /// <summary>Spec 048: the name of that shared connection when it was connected (what a refusal or a revocation names).</summary>
    public string? SharedConnectionName { get; set; }

    /// <summary>Spec 048: the grant level (<c>read</c> · <c>readWrite</c> · <c>full</c>) that shared connection gives this user.</summary>
    public string? GrantLevel { get; set; }

    private readonly object _connectionLock = new();

    /// <summary>
    /// Code review of PR #262: the connection's identity — its string, database, kind, and the shared connection and grant level
    /// it is on — changes as one step under this lock, and <see cref="ConnectionSnapshot"/> reads it the same way. Changed field
    /// by field, a run answered between two writes paired the shared login with no grant level (and so with the role's full
    /// classes), or one shared connection's string with another's level.
    /// </summary>
    public void ChangeConnection(System.Action<SessionState> change)
    {
        lock (_connectionLock) change(this);
    }

    /// <summary>A detached copy of the connection's identity (see <see cref="ChangeConnection"/>): what a check reads.</summary>
    public SessionState ConnectionSnapshot()
    {
        lock (_connectionLock)
        {
            return new SessionState
            {
                SessionId = SessionId,
                ConnectionString = ConnectionString,
                DatabaseName = DatabaseName,
                Kind = Kind,
                IsConnected = IsConnected,
                OwnerUserId = OwnerUserId,
                SignInSessionId = SignInSessionId,
                SharedConnectionId = SharedConnectionId,
                SharedConnectionName = SharedConnectionName,
                GrantLevel = GrantLevel,
            };
        }
    }

    // The PostgreSQL transaction state (FR-016) lives on the session's persistent connection
    // (SessionConnection.TransactionState): it belongs to the connection that holds the transaction.
}
