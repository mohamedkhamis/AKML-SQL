using AkmlSql.Core;
using AkmlSql.Engine.Schema;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Completion.Providers;
using AkmlSql.Engine.Handlers.Control;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.PostgreSql;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Team.Sessions;
using Microsoft.Data.SqlClient;
using Npgsql;
using Serilog;

namespace AkmlSql.Engine.Team.Connections;

/// <summary>
/// Spec 048 (US5, authorization.md §7): the connections of Team mode — the shared ones and their grants, each account's
/// personal ones — and the one gate <c>ConnectionChanged</c>, <c>TestSqlConnection</c>, <c>ListDatabases</c> and
/// <c>ChangeDatabase</c> go through for a signed-in user. Nothing here serves the named pipe, the owner while Team mode is off,
/// or a request with no sign-in session: those take the classic path (<see cref="TeamConnectDecision.Classic"/>).
/// </summary>
public sealed class TeamConnections
{
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(2);

    private readonly TeamServices _team;

    public TeamConnections(TeamServices team)
    {
        _team = team ?? throw new ArgumentNullException(nameof(team));
        Shared = new SharedConnectionStore(team.Store, team.Secrets);
        Personal = new PersonalConnectionStore(team.Store, team.Secrets);
        Resolver = new SharedConnectionResolver(Shared, team.Permissions);
    }

    public SharedConnectionStore Shared { get; }

    public PersonalConnectionStore Personal { get; }

    public SharedConnectionResolver Resolver { get; }

    /// <summary>The signed-in user a connection request is decided for; null when the classic path decides.</summary>
    public string? SignedInUser() => _team.Mode.IsOn && TeamPrincipal.Current is { SessionId: not null } p ? p.UserId : null;

    private bool Holds(string userId, string permission) => _team.Permissions.Get(userId)?.Permissions.Contains(permission) == true;

    /// <summary>The gate for the current bridge request (its browser's place and Windows user are the connection's).</summary>
    public TeamConnectDecision Decide(TeamConnectRequest request, RpcContext? ctx) =>
        SignedInUser() is { } userId
            ? Decide(userId, request, ctx, BridgeConnection.IsOnServer, BridgeConnection.BrowserUserResolved)
            : TeamConnectDecision.Classic;

    /// <param name="onServer">The browser runs on the AKML server (research R23).</param>
    /// <param name="callerResolved">Its Windows user was resolved (<c>BridgeCaller.Current</c>).</param>
    internal TeamConnectDecision Decide(string userId, TeamConnectRequest request, RpcContext? ctx, bool onServer, bool callerResolved)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!string.IsNullOrEmpty(request.SharedConnectionId)) return Resolver.Resolve(userId, request.SharedConnectionId!, request.Database);

        // A personal connection, or a typed connection string: both are the user's own (FR-031).
        if (!Holds(userId, TeamPermissions.ConnectionsPersonal)) return TeamConnectDecision.Refuse(ConnectionTexts.NeedsPersonal);

        PersonalConnectionRecord? personal = null;
        if (!string.IsNullOrEmpty(request.PersonalConnectionId))
        {
            personal = Personal.Get(userId, request.PersonalConnectionId!);
            if (personal == null) return TeamConnectDecision.Refuse(ConnectionTexts.NotFound);
            // Older tabs can reconnect with the stored credential. A typed password needs the version of the form it came from.
            if (request.PersonalRowVersion is { } expected ? expected != personal.RowVersion
                : !string.IsNullOrEmpty(personal.Kind == ConnectionKinds.PostgreSql ? PgPassword(request.ConnectionString) : SqlPassword(request.ConnectionString)))
                return TeamConnectDecision.Refuse(ConnectionTexts.Conflict);
        }

        var kind = personal != null ? SharedConnectionResolver.KindOf(personal.Kind) : request.Kind;
        return kind == DatabaseKind.PostgreSql
            ? DecidePostgres(userId, request, personal, ctx)
            : DecideSqlServer(userId, request, personal, ctx, onServer, callerResolved);
    }

    private TeamConnectDecision DecideSqlServer(string userId, TeamConnectRequest request, PersonalConnectionRecord? personal, RpcContext? ctx,
        bool onServer, bool callerResolved)
    {
        string connectionString;
        string? typed;
        if (personal != null)
        {
            // The engine builds the string from the stored definition, so a remembered password only ever goes to its server.
            typed = SqlPassword(request.ConnectionString);
            var database = string.IsNullOrWhiteSpace(request.Database) ? personal.Database : request.Database!;
            var password = typed ?? (personal.WindowsAuth ? null : Personal.Password(userId, personal.Id, personal.RowVersion));
            connectionString = TeamConnectionStrings.SqlServer(personal.Server, personal.Port, database, personal.Login, password,
                personal.Options, windowsAuth: personal.WindowsAuth);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.ConnectionString)) return TeamConnectDecision.Refuse("No connection string supplied.");
            connectionString = request.ConnectionString!;
            typed = SqlPassword(connectionString);
        }

        connectionString = SqlAliasResolution.Apply(connectionString);
        if (BridgeSqlTargetGuard.CheckTeam(connectionString, onServer, callerResolved) is { } refused) return TeamConnectDecision.Refuse(refused);

        // A new tab may take the password of the user's own tab it was opened from; never the machine's remembered logins.
        var supplied = BridgeSqlPassword.Supply(connectionString, request.CopyFromSessionId, ctx, fromBridge: true, engineRemembered: false);
        if (supplied.Missing)
            return TeamConnectDecision.Refuse("The server needs the password for this login.", DialectErrors.PasswordRequired);

        var db = DatabaseOf(supplied.ConnectionString, DatabaseKind.SqlServer);
        return TeamConnectDecision.Allow(new TeamConnectTarget(supplied.ConnectionString, DatabaseKind.SqlServer, db, null, null, false,
            personal?.Id, personal?.Name, Array.Empty<string>(), typed != null, personal?.RowVersion));
    }

    private TeamConnectDecision DecidePostgres(string userId, TeamConnectRequest request, PersonalConnectionRecord? personal, RpcContext? ctx)
    {
        string connectionString;
        string? typed;
        if (personal != null)
        {
            typed = PgPassword(request.ConnectionString);
            var database = string.IsNullOrWhiteSpace(request.Database) ? personal.Database : request.Database!;
            connectionString = TeamConnectionStrings.PostgreSql(personal.Server, personal.Port, database, personal.Login,
                typed ?? Personal.Password(userId, personal.Id, personal.RowVersion), personal.Options);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.ConnectionString)) return TeamConnectDecision.Refuse("No connection string supplied.");
            connectionString = request.ConnectionString!;
            typed = PgPassword(connectionString);
        }

        if (PgTargetGuard.Check(connectionString, fromBridge: true) is { } refusal) return TeamConnectDecision.Refuse(refusal.Message, refusal.Code);
        connectionString = ConnectionChangedHandler.CopyPassword(connectionString, (int)DatabaseKind.PostgreSql, request.CopyFromSessionId, ctx);
        // Research R12: a role with nothing but reading opens its sessions read only, its own connections included.
        connectionString = PgConnectionFactory.WithReadOnly(connectionString, Resolver.ReadOnlyFor(userId, null));
        return TeamConnectDecision.Allow(new TeamConnectTarget(connectionString, DatabaseKind.PostgreSql, DatabaseOf(connectionString, DatabaseKind.PostgreSql),
            null, null, false, personal?.Id, personal?.Name, Array.Empty<string>(), typed != null, personal?.RowVersion));
    }

    /// <summary>
    /// Review of PR #262 (GA1, R32), FR-027: why a request on <paramref name="sessionId"/> may not work in
    /// <paramref name="database"/>; null when it may. A request that names its database itself — the grid's Apply
    /// (<c>ApplyChangesRequest.BaseCatalog</c>), Find Invalid Objects (<c>DatabaseName</c>) — runs on the session's login, so a
    /// session on a shared connection keeps to the databases the connection allows and needs its grant still: the check of a
    /// database switch (<see cref="ChangeDatabaseHandler.TeamCheck"/>). Any other session, a request with no signed-in user and
    /// an empty name are not checked here.
    /// </summary>
    public static string? SharedDatabaseRefusal(RpcContext? ctx, string sessionId, string? database)
    {
        if (ctx == null || string.IsNullOrEmpty(database)) return null;
        var session = ctx.Sessions.GetSession(sessionId);
        return session?.SharedConnectionId == null ? null : ChangeDatabaseHandler.TeamCheck(session, database!, ctx).Refusal;
    }

    /// <summary>Notes on the session which shared connection and level it is on (null for anything else).</summary>
    public static void Stamp(SessionState? session, TeamConnectTarget target) => session?.ChangeConnection(StampFor(target));

    /// <summary>The same note as a step of <see cref="SessionManager.UpdateSession"/>, so the shared login and its grant level
    /// arrive together (code review of PR #262: stamped afterwards, a run in between had the login and no level).</summary>
    public static Action<SessionState> StampFor(TeamConnectTarget target) => session =>
    {
        session.SharedConnectionId = target.SharedConnectionId;
        session.SharedConnectionName = target.SharedConnectionId == null ? null : target.ConnectionName;
        session.GrantLevel = target.GrantLevel;
    };

    /// <summary>
    /// A password typed for a personal connection, kept once the server accepted it when the user asked to remember it. Only
    /// for the account's own connection; never the machine's store.
    /// </summary>
    public bool RememberIfRequested(TeamConnectTarget target, bool remember)
    {
        if (!remember || !target.PasswordTyped || target.PersonalConnectionId is not { } id || SignedInUser() is not { } userId) return false;
        var password = target.Kind == DatabaseKind.PostgreSql ? PgPassword(target.ConnectionString) : SqlPassword(target.ConnectionString);
        if (string.IsNullOrEmpty(password)) return false;
        try
        {
            return Personal.Remember(userId, id, password!, target.PersonalRowVersion);
        }
        catch (Exception ex)
        {
            Log.Warning("TeamConnections: the password of a personal connection could not be kept ({Type})", ex.GetType().Name);
            return false;
        }
    }

    /// <summary>
    /// Spec 048 (T127, FR-030, authorization.md §7): after a change to grants, roles or a connection, every engine session on a
    /// shared connection is checked against what its user now holds. A session whose user holds no grant on it any more (or
    /// whose connection was deleted) is disconnected within the call and its user told why (<c>connectionRevoked</c>). A
    /// session whose level changed takes the new level; a PostgreSQL one that became read only, or stopped being, reopens on its
    /// next run with the matching option. Returns the engine sessions disconnected.
    /// <para>Code review of PR #262: a session whose connection no longer is what the definition says — another server, login,
    /// authentication, TLS option or password — is disconnected too and told the connection changed; it kept running as the
    /// old login on the old server. A session already disconnected is left alone: it was closed and announced again at every
    /// later recheck.</para>
    /// </summary>
    /// <param name="connectionId">Only sessions on this connection; null for all.</param>
    /// <param name="userIds">Only sessions of these users; null for all.</param>
    public IReadOnlyList<string> Recheck(string? connectionId = null, IReadOnlyCollection<string>? userIds = null)
    {
        // One after another: each reads the store after its own change, so the last to run writes the newest level.
        lock (_recheck) return RecheckCore(connectionId, userIds);
    }

    private readonly object _recheck = new();

    private IReadOnlyList<string> RecheckCore(string? connectionId, IReadOnlyCollection<string>? userIds)
    {
        if (_team.Context is not { } ctx) return Array.Empty<string>();
        var revoked = new List<string>();
        var notices = new Dictionary<(string User, string Message), List<string>>();
        var definitions = new Dictionary<string, string?>(StringComparer.Ordinal);

        bool Concerns(SessionState s) => s is { SharedConnectionId: { } on, OwnerUserId: { } by, IsConnected: true }
            && (connectionId == null || on == connectionId) && (userIds == null || userIds.Contains(by));
        var concerned = ctx.Sessions.AllSessionsForEngine().Where(Concerns).ToList();
        if (concerned.Count == 0) return revoked;
        // UI test 2026-12-29, LE-1: read once for everybody. Opening the store for each person took a second for every 80 signed in.
        var owners = concerned.Select(s => s.OwnerUserId!).Distinct(StringComparer.Ordinal).ToList();
        var levels = Shared.LevelsFor(owners);
        _team.Permissions.Preload(owners);
        var records = new Dictionary<string, SharedConnectionRecord?>(StringComparer.Ordinal);

        foreach (var session in concerned)
        {
            if (session.SharedConnectionId is not { } sharedId || session.OwnerUserId is not { } owner) continue;
            if (!Concerns(session)) continue;   // closed or moved to another connection meanwhile

            if (!levels.TryGetValue(owner, out var held)) levels[owner] = held = Shared.LevelsFor(owner);
            if (!records.TryGetValue(sharedId, out var record)) records[sharedId] = record = Shared.Get(sharedId);
            var level = record != null && held.TryGetValue(sharedId, out var l) ? l : null;
            // Code review of PR #262: a session with no database yet (a connect in progress, a re-key that cleared it) is in no
            // database the list excludes — as StatementGuard.CurrentDatabaseRefusal reads it; it was disconnected as "not allowed".
            var excludedDatabase = record is { AllowedDatabases.Count: > 0 } && !string.IsNullOrEmpty(session.DatabaseName)
                && !record.AllowedDatabases.Contains(session.DatabaseName, record.DatabaseComparer);
            if (record != null && !definitions.ContainsKey(record.Id)) definitions[record.Id] = DefinitionIdentity(record);
            var changed = record != null && level != null && !excludedDatabase
                && (definitions[record.Id] is not { } now || ConnectionIdentity(record.Kind, session.ConnectionString) != now);
            if (level == null || _team.Permissions.Get(owner) == null || excludedDatabase || changed)
            {
                var name = record?.Name ?? session.SharedConnectionName ?? "a shared connection";
                var database = session.DatabaseName;
                var reason = changed ? ConnectionTexts.Changed(name)
                    : excludedDatabase && level != null ? ConnectionTexts.DatabaseNotAllowed(name, database, record!.AllowedDatabases)
                    : ConnectionTexts.Revoked(name);
                CloseEngineSession(ctx, session.SessionId, reason);
                revoked.Add(session.SessionId);
                if (!notices.TryGetValue((owner, reason), out var list)) notices[(owner, reason)] = list = new List<string>();
                list.Add(session.SessionId);
                continue;
            }

            var readOnly = session.Kind == DatabaseKind.PostgreSql ? Resolver.ReadOnlyFor(owner, level) : (bool?)null;
            var reopen = false;
            session.ChangeConnection(s =>
            {
                // Only the session still on this shared connection takes the level (a connect may have moved it meanwhile).
                if (s.SharedConnectionId != sharedId) return;
                s.GrantLevel = level;
                if (readOnly is { } ro && s.IsConnected && !string.IsNullOrEmpty(s.ConnectionString)
                    && ro != PgConnectionFactory.IsReadOnly(s.ConnectionString))
                {
                    s.ConnectionString = PgConnectionFactory.WithReadOnly(s.ConnectionString, ro);
                    reopen = true;
                }
            });
            // the next run opens with the new option
            if (reopen) ctx.SessionConnections?.Dispose(session.SessionId, ConnectionTexts.AccessChanged(session.SharedConnectionName ?? "this connection"));
        }

        foreach (var ((user, reason), sessions) in notices)
        {
            Log.Information("TeamConnections: {Count} engine session(s) of user {User} disconnected: {Reason}",
                sessions.Count, user, reason);
            _team.Notifier.ConnectionRevoked(user, reason, sessions);
        }
        return revoked;
    }

    /// <summary>
    /// The engine closes a session for Team reasons — its grant was revoked, its sign-in session ended: no connection (what runs is
    /// cancelled), and, code review of PR #262, no schema or database list either. Left behind, SchemaPhaseA/B, completion and
    /// quick info kept serving the revoked connection's table and column names.
    /// </summary>
    /// <param name="reason">What a run this stops tells its user (UI test 2026-12-29, AD-17); null: that its connection was closed.</param>
    internal static void CloseEngineSession(RpcContext ctx, string sessionId, string? reason = null)
    {
        ctx.Sessions.DisconnectForEngine(sessionId);
        DatabaseProvider.InvalidateSession(sessionId);
        ctx.SchemaCache.RemoveSession(sessionId);
        if (ctx.SessionConnections is { } connections)
        {
            _ = connections.CloseAsync(sessionId, CloseWait, CancellationToken.None, reason).ContinueWith(
                t => Log.Warning(t.Exception, "Team: closing engine session {Session} failed", sessionId),
                TaskContinuationOptions.OnlyOnFaulted);
        }
    }

    // ── strings ──────────────────────────────────────────────────────────────────────────────────────────────

    private static string? SqlPassword(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try { return new SqlConnectionStringBuilder(connectionString).Password is { Length: > 0 } p ? p : null; }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException) { return null; }
    }

    private static string? PgPassword(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try { return new NpgsqlConnectionStringBuilder(connectionString).Password is { Length: > 0 } p ? p : null; }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Where and as whom the definition signs in now (<see cref="ConnectionIdentity"/>); null when its string cannot be
    /// built (a password this machine cannot unwrap).</summary>
    private string? DefinitionIdentity(SharedConnectionRecord record)
    {
        try
        {
            var password = record.UsesEngineWindowsAccount ? null : Shared.Password(record.Id, record.RowVersion);
            return ConnectionIdentity(record.Kind, SharedConnectionResolver.Build(record, record.DefaultDatabase, password));
        }
        catch (Exception ex)
        {
            Log.Warning("TeamConnections: the string of shared connection {Id} could not be built ({Type})", record.Id, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>
    /// The parts of a shared connection's string that say where and as whom it signs in: all but its database (a session moves
    /// between the allowed ones) and PostgreSQL's read-only option (<see cref="Recheck"/> sets that itself). A SQL Server alias is
    /// resolved first, as a database switch does.
    /// </summary>
    internal static string? ConnectionIdentity(string kind, string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try
        {
            if (kind == ConnectionKinds.PostgreSql)
            {
                var pg = new NpgsqlConnectionStringBuilder(connectionString);
                pg.Remove("Database");
                pg.Remove("Options");
                return pg.ConnectionString;
            }
            var sql = new SqlConnectionStringBuilder(SqlAliasResolution.Apply(connectionString));
            sql.Remove("Initial Catalog");
            return sql.ConnectionString;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The database a connection string names; null when it names none or does not parse. The one parser of it for the
    /// Team gate and the Test handler (code review of PR #262: they had a copy each, one answering empty and one null).</summary>
    internal static string? DatabaseNamed(string? connectionString, DatabaseKind kind)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try
        {
            var name = kind == DatabaseKind.PostgreSql
                ? new NpgsqlConnectionStringBuilder(connectionString).Database
                : new SqlConnectionStringBuilder(connectionString).InitialCatalog;
            return string.IsNullOrWhiteSpace(name) ? null : name;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    internal static string DatabaseOf(string connectionString, DatabaseKind kind) => DatabaseNamed(connectionString, kind) ?? string.Empty;
}
