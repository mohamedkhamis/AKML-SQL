using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;
using AkmlSql.Core.Connections;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 030 — the browser-side "Connect to database" service. Spec 043: every query tab has its own engine session
/// (<see cref="SqlSessionState"/>); the members without a session parameter read and act on the ACTIVE tab's, whose
/// <see cref="SessionId"/> is the one used for <c>ConnectionChanged</c>, <c>DocumentChanged</c> and every completion
/// request, so the engine associates them with that tab's session. On connect it tells the paired engine (over the bridge)
/// which SQL Server + database to open; the engine connects under ITS OWN Windows identity when
/// Windows auth is chosen, then loads the schema (Phase A/B) so live IntelliSense works.
/// </summary>
public interface ISqlConnectionService
{
    /// <summary>The canonical engine-side session id for this browser session (stable for its lifetime).</summary>
    string SessionId { get; }

    bool IsConnected { get; }
    string? Server { get; }
    string? Database { get; }

    /// <summary>Raised when the connected state changes.</summary>
    event Action? StateChanged;

    /// <summary>
    /// Review finding WEB-01: changes whenever the session's target does — a connect, a disconnect, another database, or the
    /// bridge reopening on another engine. Results read under one generation are never edited under another. A fake that does
    /// not implement it never changes.
    /// </summary>
    int ConnectionGeneration => 0;

    /// <summary>
    /// Tell the paired engine to open a SQL Server connection. <paramref name="windowsAuth"/> = true
    /// builds an Integrated-Security connection string (no password — the engine uses its own Windows
    /// identity); otherwise SQL auth with <paramref name="user"/>/<paramref name="password"/>.
    /// The engine first opens the connection (the TestSqlConnection round trip), so a wrong password or an
    /// unreachable server fails here and the session is left as it was (review WEB-19). Only then is the
    /// ConnectionChanged notification sent; schema population runs asynchronously engine-side, so a
    /// successful return means "the server accepted the login", not "schema ready".
    /// </summary>
    Task<(bool Ok, string? Error)> ConnectAsync(
        string server, string database, bool windowsAuth, string? user, string? password, CancellationToken ct);

    /// <summary>
    /// Phase 4 — validate credentials WITHOUT changing the active session. Runs the SAME
    /// identifier + loopback (SSRF) guard as <see cref="ConnectAsync"/> FIRST, then sends the
    /// existing <c>TestSqlConnection</c> request/response IPC so the engine actually opens the
    /// connection and reports success/failure. Unlike ConnectAsync this is a real round-trip
    /// (the engine replies), so it is the only path that truly validates a SQL-auth password.
    ///
    /// SECURITY: the guard MUST run before the send because <c>TestSqlConnectionHandler</c> has
    /// no engine-side host check — it opens whatever connection string it is handed under the
    /// engine's identity. Skipping the guard here would re-open the confused-deputy/SSRF hole.
    /// </summary>
    Task<(bool Ok, string? Error)> TestAsync(
        string server, string database, bool windowsAuth, string? user, string? password, CancellationToken ct);

    /// <summary>
    /// Spec 030 — enumerate the user-accessible databases on <paramref name="server"/> so the connect
    /// dialog can offer a dropdown. Runs the SAME identifier + loopback (SSRF) guard as
    /// <see cref="ConnectAsync"/>/<see cref="TestAsync"/> FIRST (the engine opens the connection under
    /// its own identity), then round-trips a <c>ListDatabases</c> request against <c>master</c>. Does
    /// NOT change the active session. Returns the sorted names on success; a message on failure.
    /// </summary>
    Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListDatabasesAsync(
        string server, bool windowsAuth, string? user, string? password, CancellationToken ct);

    /// <summary>Disconnects (see <see cref="DisconnectSessionAsync"/>) and ignores the outcome.</summary>
    Task DisconnectAsync();

    /// <summary>
    /// Review finding WEB-06: end the session's database connection. An engine that advertises
    /// <c>session.disconnect.v1</c> rolls back an open transaction, closes the connection and confirms; only then is the
    /// browser's state cleared. When the engine cannot be reached (or is too old) the browser still forgets the
    /// connection, and the result says the engine's session could not be closed.
    /// </summary>
    async Task<DisconnectResult> DisconnectSessionAsync(CancellationToken ct)
    {
        await DisconnectAsync().ConfigureAwait(false);
        return new DisconnectResult(true, false, null);
    }

    /// <summary>Review finding WEB-02: list databases with the target's certificate choice (see <see cref="ConnectionTarget"/>).</summary>
    Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListDatabasesAsync(ConnectionTarget target, CancellationToken ct) =>
        ListDatabasesAsync(target.Server, target.WindowsAuth, target.User, target.Password, ct);

    /// <summary>
    /// Pushes the current editor text to the engine session (DocumentChanged) so the next completion
    /// has the live document. No-op when not connected or the bridge is closed.
    /// </summary>
    Task SendDocumentAsync(string documentText, CancellationToken ct);

    // ── Spec 041 (research R25–R28) — the toolbar's database selector ────────────────────────────────────
    // Default members: a fake that does not implement them reads "not available", as an older engine does.

    /// <summary>The connection uses Windows authentication (kept from connect; the guard needs it).</summary>
    bool WindowsAuth => true;

    /// <summary>The SQL Server login for SQL Server authentication, null for Windows; never the password.</summary>
    string? Login => null;

    /// <summary>The database selector can work: connected, and the engine advertises <c>session.database.v1</c>.</summary>
    bool CanChangeDatabase => false;

    /// <summary>The databases of the connected server, listed with the connection the engine holds.</summary>
    Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListDatabasesForSessionAsync(CancellationToken ct) =>
        Task.FromResult<(bool, IReadOnlyList<string>, string?)>((false, Array.Empty<string>(), "Switching database needs a newer engine."));

    /// <summary>Switch the session's database on its connection (#temp tables and SET options survive).</summary>
    Task<(bool Ok, string? Error, bool ConnectionWasReset)> ChangeDatabaseAsync(string database, CancellationToken ct) =>
        Task.FromResult<(bool, string?, bool)>((false, "Switching database needs a newer engine.", false));

    /// <summary>The database an execute ended in (a script's <c>USE</c>); raises <see cref="StateChanged"/> on a change.</summary>
    void ReportCurrentDatabase(string? database) { }

    // ── Spec 042 (PostgreSQL support) ────────────────────────────────────────────────────────────────────
    // Default members, as above: a fake that does not implement them is a SQL Server connection on an engine
    // without PostgreSQL support.

    /// <summary>The kind of the active connection (SQL Server until a PostgreSQL connection is made).</summary>
    AkmlSql.Core.DatabaseKind Kind => AkmlSql.Core.DatabaseKind.SqlServer;

    /// <summary>PostgreSQL's <c>server_version</c> text of the connected server (for example <c>18.1</c>), or null.</summary>
    string? ServerVersionText => null;

    /// <summary>The PostgreSQL transaction state after the last run (FR-016); always None for SQL Server.</summary>
    AkmlSql.Core.TransactionState TransactionState => AkmlSql.Core.TransactionState.None;

    /// <summary>
    /// Spec 042 (T085): the name the browser's schema cache is keyed by. A SQL Server's is its server name as typed; a
    /// PostgreSQL server's is <c>pg://host:port</c>, which no SQL Server name can equal, so the two kinds never share a cache.
    /// </summary>
    string? SchemaIdentity => Server;

    /// <summary>The paired engine advertises <c>dialect.postgresql.v1</c>, so the PostgreSQL choice can be offered (FR-006).</summary>
    bool EngineSupportsPostgres => false;

    /// <summary>Record the transaction state a run ended in; raises <see cref="StateChanged"/> on a change.</summary>
    void ReportTransactionState(AkmlSql.Core.TransactionState state) { }

    /// <summary>
    /// Spec 042 (T063): test a connection of either kind without changing the session. For SQL Server this is the
    /// existing test; for PostgreSQL the engine opens the connection, reads the server version and closes it. A server
    /// that wants a password the engine does not hold comes back as <see cref="ConnectResult.PasswordRequired"/>.
    /// </summary>
    async Task<ConnectResult> TestAsync(ConnectionTarget target, CancellationToken ct)
    {
        if (target.Kind == AkmlSql.Core.DatabaseKind.PostgreSql) return ConnectResult.Failed(SqlConnectionService.PostgresUnavailable);
        var (ok, error) = await TestAsync(target.Server, target.Database, target.WindowsAuth, target.User, target.Password, ct).ConfigureAwait(false);
        return new ConnectResult(ok, error);
    }

    /// <summary>
    /// Spec 047 (WEB-002, clarification Q1): Save with "Remember the password on the engine machine" checks the SQL Server
    /// login first, and the engine keeps the typed password only when the server accepted it
    /// (<c>TestSqlConnectionRequest.RememberPassword</c>; <see cref="ConnectResult.Remembered"/> says whether it is kept).
    /// Nothing is stored in the browser. The default (an implementation without remembering) is a plain test, never kept.
    /// </summary>
    Task<ConnectResult> TestAndRememberAsync(ConnectionTarget target, CancellationToken ct) => TestAsync(target, ct);

    /// <summary>Spec 042 (T063): connect to a server of either kind; see <see cref="TestAsync(ConnectionTarget, CancellationToken)"/>.</summary>
    async Task<ConnectResult> ConnectAsync(ConnectionTarget target, CancellationToken ct)
    {
        if (target.Kind == AkmlSql.Core.DatabaseKind.PostgreSql) return ConnectResult.Failed(SqlConnectionService.PostgresUnavailable);
        var (ok, error) = await ConnectAsync(target.Server, target.Database, target.WindowsAuth, target.User, target.Password, ct).ConfigureAwait(false);
        return new ConnectResult(ok, error);
    }

    /// <summary>Spec 042 (FR-105): does the engine hold a remembered PostgreSQL password for this server and login?</summary>
    Task<bool> HasRememberedPasswordAsync(string host, int? port, string user, CancellationToken ct) => Task.FromResult(false);

    /// <summary>
    /// Spec 042 (FR-106): ask the engine to forget the remembered PostgreSQL password. True when it had one, false when it had
    /// none; null when there is no confirmed answer (not paired, too old, no reply in time, or the engine said it could not —
    /// for example its store could not be written; review, round 2) — the password may still be there.
    /// </summary>
    Task<bool?> ForgetRememberedPasswordAsync(string host, int? port, string user, CancellationToken ct) => Task.FromResult<bool?>(false);

    /// <summary>Spec 043 follow-up: the paired engine can remember a SQL Server login's password (<c>credentials.sqlserver.v1</c>).</summary>
    bool EngineRemembersSqlServerPasswords => false;

    /// <summary>
    /// Spec 043 follow-up: does the engine hold a remembered password for this SQL Server and login? Review, round 3: one it would
    /// fill into a connection with this "Trust server certificate" choice (<paramref name="trustServerCertificate"/>; a server on
    /// the engine's own machine is always trusted) — a password remembered for a validated connection is never given to a
    /// trusting one. An engine before <c>credentials.sqlserver.v2</c> is not told and answers for any.
    /// </summary>
    Task<bool> HasRememberedSqlServerPasswordAsync(string server, string login, bool trustServerCertificate, CancellationToken ct) =>
        Task.FromResult(false);

    /// <summary>Spec 043 follow-up: ask the engine to forget a SQL Server login's remembered password; true when it had one, false
    /// when it had none, null when there is no confirmed answer (see <see cref="ForgetRememberedPasswordAsync"/>).</summary>
    Task<bool?> ForgetRememberedSqlServerPasswordAsync(string server, string login, CancellationToken ct) => Task.FromResult<bool?>(false);

    /// <summary>
    /// Spec 043 follow-up (review): the paired engine can give a new tab's Connect to database dialog the password of the tab it
    /// was opened from, so the dialog can test and list databases before any password is typed. Review, round 2: that needs
    /// <c>session.copy.v2</c> — an engine with only <c>session.copy.v1</c> ignores the list's copy source (and the page's
    /// identity), so its dialog asks for the password as before. The tab's own reconnect still copies from v1
    /// (<see cref="ConnectAsync(ConnectionTarget, SqlSessionState, CancellationToken)"/>).
    /// </summary>
    bool EngineCopiesSessionPasswords => false;

    /// <summary>
    /// Spec 043 follow-up (review, round 2): the query tab session with this engine session id, while its tab is open; null when
    /// there is none (closed, or a fake that has no sessions). The dialog compares a new tab's sign-in with the tab it was opened
    /// from before it offers that tab's password.
    /// </summary>
    SqlSessionState? FindSession(string sessionId) => null;

    // ── Spec 043 (research R1, R2) — query tabs ─────────────────────────────────────────────────────────────
    // Every query tab has its own SqlSessionState. The members above read and act on the ACTIVE tab's; the ones below name a
    // tab, for work that can outlive a tab switch (a run, its history record, an Apply, a rollback). Default members: a fake
    // that does not implement them is one session, as before tabs.

    /// <summary>The active tab's session; null in a fake that has no sessions.</summary>
    SqlSessionState? ActiveSession => null;

    /// <summary>A session for a new or restored tab (its id reused after a reload). Not active until <see cref="Activate"/>.</summary>
    SqlSessionState CreateSession(string? sessionId = null) => new(sessionId);

    /// <summary>Make <paramref name="session"/> the one the members above read; raises <see cref="StateChanged"/>.</summary>
    void Activate(SqlSessionState session) { }

    /// <summary>A closed tab's session: no longer kept up to date (after <see cref="DisconnectSessionAsync(SqlSessionState, bool, CancellationToken)"/>).</summary>
    void ForgetSession(SqlSessionState session) { }

    /// <summary><see cref="ConnectAsync(ConnectionTarget, CancellationToken)"/> for a given tab.</summary>
    Task<ConnectResult> ConnectAsync(ConnectionTarget target, SqlSessionState session, CancellationToken ct) => ConnectAsync(target, ct);

    /// <summary>UI test 2026-12-29, CN-4: a connect still on its way for this tab is not wanted any more; the tab stays as it is.</summary>
    void AbandonConnect(SqlSessionState session) { }

    /// <summary>
    /// A restored tab's first connect in this page (R2): <c>SessionDisconnect</c> for its persisted session id, the reply
    /// awaited (an open transaction left by the previous page is rolled back first), then a connect with its binding and
    /// <paramref name="password"/> when one is needed.
    /// </summary>
    Task<ConnectResult> ReattachAsync(SqlSessionState session, string? password, CancellationToken ct) =>
        Task.FromResult(ConnectResult.Failed("Reconnecting a query tab needs a newer web edition."));

    /// <summary>Disconnect a given tab; <paramref name="release"/> (the tab is closed) also tells the engine to forget the session.</summary>
    Task<DisconnectResult> DisconnectSessionAsync(SqlSessionState session, bool release, CancellationToken ct) => DisconnectSessionAsync(ct);

    /// <summary><see cref="SendDocumentAsync(string, CancellationToken)"/> for a given tab.</summary>
    Task SendDocumentAsync(SqlSessionState session, string documentText, CancellationToken ct) => SendDocumentAsync(documentText, ct);

    /// <summary><see cref="ReportCurrentDatabase(string?)"/> for the tab a run belonged to.</summary>
    void ReportCurrentDatabase(SqlSessionState session, string? database) => ReportCurrentDatabase(database);

    /// <summary><see cref="ReportTransactionState(AkmlSql.Core.TransactionState)"/> for the tab a run belonged to.</summary>
    void ReportTransactionState(SqlSessionState session, AkmlSql.Core.TransactionState state) => ReportTransactionState(state);

    /// <summary>A run on this tab came back without a connection: the tab shows disconnected and reconnects next time.</summary>
    void MarkConnectionLost(SqlSessionState session) { }

    /// <summary>Spec 048 (FR-030): the tab's shared connection was taken away; it shows disconnected with the text and stays so.</summary>
    void MarkConnectionRevoked(SqlSessionState session, string text) => MarkConnectionLost(session);
}

internal sealed class SqlConnectionService : ISqlConnectionService
{
    private readonly IEngineBridge _bridge;
    private readonly IDiagnosticsRingBuffer _diagnostics;
    private readonly IEngineAutoConnect? _autoConnect;

    /// <param name="team">Spec 048 (US5): the account's Team connections (the level a shared connection gives it).</param>
    /// <param name="autoConnect">CB-1: why the engine is not there, for a browser that never reached it since the page opened.</param>
    public SqlConnectionService(IEngineBridge bridge, IDiagnosticsRingBuffer diagnostics, ITeamConnections? team = null, IEngineAutoConnect? autoConnect = null)
    {
        _team = team;
        _autoConnect = autoConnect;
        if (team != null) team.Changed += OnTeamConnectionsChanged;
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _bridge.StateChanged += OnBridgeStateChanged;
        _active = CreateSession();
    }

    // ── Spec 043 (research R1): the sessions of the query tabs ────────────────────────────────────────────────────
    // Before tabs this service held one session's fields; they live in SqlSessionState now, one per tab. The members of
    // ISqlConnectionService read the ACTIVE one; the overloads that take a session act on that tab whatever is shown.
    private SqlSessionState _active;
    private readonly List<SqlSessionState> _sessions = new();

    public SqlSessionState ActiveSession => _active;

    public SqlSessionState CreateSession(string? sessionId = null)
    {
        var session = new SqlSessionState(sessionId);
        _sessions.Add(session);
        return session;
    }

    public void Activate(SqlSessionState session)
    {
        if (session == null) throw new ArgumentNullException(nameof(session));
        if (!_sessions.Contains(session)) _sessions.Add(session);
        if (ReferenceEquals(_active, session)) return;
        _active = session;
        StateChanged?.Invoke();
    }

    public void ForgetSession(SqlSessionState session)
    {
        session.IsReleased = true;   // a connect still on its way for it sends nothing now
        if (!ReferenceEquals(session, _active)) _sessions.Remove(session);
    }

    public SqlSessionState? FindSession(string sessionId) =>
        string.IsNullOrEmpty(sessionId) ? null : _sessions.FirstOrDefault(s => !s.IsReleased && s.SessionId == sessionId);

    // Review of US1: a release the engine could not be told about (the link was down) is sent when the engine is back, so a
    // closed tab's connection, transaction and schema cache do not wait for the engine's idle clean-up. Each is kept with the
    // engine the session was opened through (null: not known) and is sent only to that engine; another one never had it.
    private readonly Dictionary<string, string?> _pendingReleases = new();

    private void AddPendingRelease(SqlSessionState session)
    {
        lock (_pendingReleases) _pendingReleases[session.SessionId] = session.EngineUrl;
    }

    private async Task SendPendingReleasesAsync()
    {
        var url = _bridge.ConnectedUrl;
        string[] ids;
        lock (_pendingReleases)
        {
            ids = _pendingReleases
                .Where(p => p.Value == null || string.Equals(p.Value, url, StringComparison.OrdinalIgnoreCase))
                .Select(p => p.Key).ToArray();
        }
        foreach (var id in ids)
        {
            try
            {
                await _bridge.SendAsync<SessionDisconnectRequest, SessionDisconnectResponse>(
                    MessageTypes.SessionDisconnect, new SessionDisconnectRequest { SessionId = id, Release = true }, CancellationToken.None).ConfigureAwait(false);
                lock (_pendingReleases) _pendingReleases.Remove(id);
            }
            catch (Exception ex)
            {
                _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"A delayed release failed: {ex.GetType().Name}");
                return;   // the link went again: the next open tries the rest
            }
        }
    }

    /// <summary>The tab's own event, and the facade's when it is the active tab.</summary>
    private void Changed(SqlSessionState session)
    {
        session.RaiseChanged();
        if (ReferenceEquals(session, _active)) StateChanged?.Invoke();
    }

    public int ConnectionGeneration => _active.ConnectionGeneration;

    // The engine a session was opened on: the bridge reopening on another one is a new target for every connected tab.
    // A drop of the link alone changes nothing here (the status bar shows Offline or Cached, and the engine may well still
    // hold the session); a run that comes back without a connection says so (MarkConnectionLost).
    // UI test 2026-12-29, CN-10: the same engine after a restart holds none of the sessions. The tabs are marked as lost, and the shown
    // one connects again at once when that needs no password; the others do when they are shown, as after a reload.
    private void OnBridgeStateChanged(BridgeState state)
    {
        if (state != BridgeState.Open) return;
        bool pending;
        lock (_pendingReleases) pending = _pendingReleases.Count > 0;
        if (pending && _bridge.Advertises(CapabilitySessionDisconnect)) _ = SendPendingReleasesAsync();
        var url = _bridge.ConnectedUrl;
        var instance = _bridge.LastHandshake?.InstanceId;
        foreach (var session in _sessions.ToArray())
        {
            if (!session.IsConnected) continue;
            if (string.Equals(url, session.EngineUrl, StringComparison.OrdinalIgnoreCase))
            {
                if (instance == null || session.EngineInstance == null || instance == session.EngineInstance) continue;
                session.EngineRestarted = session.RestartToSay = true;
                session.RestartRolledBack |= session.TransactionState != AkmlSql.Core.TransactionState.None;
                MarkConnectionLost(session);
                if (ReferenceEquals(session, _active) && session.CanReconnectAlone) _ = ReattachAsync(session, null, CancellationToken.None);
                continue;
            }
            session.EngineUrl = url;
            session.EngineInstance = instance;
            session.ConnectionGeneration++;
            Changed(session);
        }
        ReadUnknownShared();
    }

    // UI test 2026-12-29, CB-3: only the editor and the Connect dialog read the list of shared connections. A tab that connects on another
    // page needs its row too: the name the status bar shows, and the level the grid goes by.
    private void ReadUnknownShared()
    {
        if (_team != null && _sessions.Any(s => s.IsConnected && s.SharedConnectionId is { } id && _team.FindShared(id) == null)) _ = _team.RefreshAsync();
    }

    /// <summary>A new target: the session now writes to a different server, database, login, kind or engine.</summary>
    private void NewTarget(SqlSessionState session)
    {
        session.ConnectionGeneration++;
        session.EngineUrl = _bridge.ConnectedUrl;
        session.EngineInstance = _bridge.LastHandshake?.InstanceId;
    }

    // One stable id per query tab — used by ConnectionChanged, DocumentChanged, and completion.
    public string SessionId => _active.SessionId;

    public bool IsConnected => _active.IsConnected;
    public string? Server => _active.Server;
    public string? Database => _active.Database;

    /// <summary>Spec 041: kept from connect — the guard judges a switch with the same authentication.</summary>
    public bool WindowsAuth => _active.WindowsAuth;

    /// <summary>Spec 041: the SQL Server login (shown in the status bar); never the password.</summary>
    public string? Login => _active.Login;

    /// <summary>The engine capability the database selector needs (contracts/ipc.md).</summary>
    public const string CapabilitySessionDatabase = "session.database.v1";

    public bool CanChangeDatabase =>
        IsConnected && _bridge.State == BridgeState.Open && Array.IndexOf(_bridge.EngineCapabilities ?? Array.Empty<string>(), CapabilitySessionDatabase) >= 0;

    public event Action? StateChanged;

    // ── Spec 042 ──────────────────────────────────────────────────────────────────────────────────────────
    public const string CapabilityPostgreSql = "dialect.postgresql.v1";

    public AkmlSql.Core.DatabaseKind Kind => _active.Kind;

    public string? ServerVersionText => _active.ServerVersionText;

    public AkmlSql.Core.TransactionState TransactionState => _active.TransactionState;

    /// <summary>
    /// The browser's schema-cache key for this connection: the server as the engine reaches it, scoped to the engine the session
    /// was opened through. Re-review REV-01: a SQL Server address is relative to the engine's computer — two engines can both
    /// reach a different <c>localhost/Sales</c> — so without the scope their schemas shared one cache entry, and the AI could be
    /// given the other engine's schema. The engine part goes last so a PostgreSQL key still starts <c>pg://</c>. Entries
    /// cached before the scope existed no longer match and are refetched.
    /// </summary>
    public string? SchemaIdentity
    {
        get
        {
            var server = Kind == AkmlSql.Core.DatabaseKind.PostgreSql && _active.PgServerKey != null ? _active.PgServerKey : Server;
            return server == null ? null : ScopeToEngine(server, _active.EngineUrl);
        }
    }

    /// <summary><c>"localhost (engine 10.0.0.5:47291)"</c>: <paramref name="server"/> as reached by the engine at <paramref name="engineUrl"/>.</summary>
    internal static string ScopeToEngine(string server, string? engineUrl)
    {
        var engine = Uri.TryCreate(engineUrl, UriKind.Absolute, out var uri) ? uri.Authority.ToLowerInvariant() : engineUrl ?? "unknown";
        return server + " (engine " + engine + ")";
    }

    public bool EngineSupportsPostgres => _bridge.Advertises(CapabilityPostgreSql);

    public void ReportTransactionState(AkmlSql.Core.TransactionState state) => ReportTransactionState(_active, state);

    public void ReportTransactionState(SqlSessionState session, AkmlSql.Core.TransactionState state)
    {
        if (!session.IsConnected || session.TransactionState == state) return;
        session.TransactionState = state;
        Changed(session);
    }

    // ── UI test 2026-12-29, CB-1: what went wrong with the AKML server itself ─────────────────────────────────────

    /// <summary>With Team mode on, what the classic texts call the engine is the AKML server (CN-16).</summary>
    private string Say(string text) => _bridge.TeamMode == TeamStates.On ? InTeamWords(text) : text;

    internal static string InTeamWords(string text) =>
        text.Replace("engine machine", "AKML server").Replace("the engine", "the AKML server").Replace("The engine", "The AKML server");

    private string CannotReach => Say("Can't reach the engine.");

    /// <summary>
    /// The link is not open: only a browser without a valid pairing is told to pair an engine, not one whose engine is away, also since
    /// before the page opened. The status bar beside it goes by the same failure.
    /// </summary>
    private string NotOpenText(string then) => AwayText(_bridge, _autoConnect) ?? $"Pair an engine first (Engine connections → Add), {then}.";

    /// <summary>Why the engine this browser is paired with is not there; null when it has to be paired first.</summary>
    internal static string? AwayText(IEngineBridge bridge, IEngineAutoConnect? autoConnect)
    {
        if (bridge.TeamMode == TeamStates.On) return "Can't reach the AKML server.";
        const string away = "Can't reach the engine.";
        if (bridge.State is BridgeState.Reconnecting or BridgeState.Connecting) return away;
        return autoConnect?.LastFailure switch
        {
            { Kind: EngineConnectFailureKind.Unreachable } => away,
            { Kind: EngineConnectFailureKind.Rejected } refused => refused.Message,
            { } => null,
            null => bridge.State == BridgeState.Failed ? away : null,
        };
    }

    /// <summary>
    /// A refusal is an answer and says it all. A request that never left, and one the link broke under, are told apart. Whatever else
    /// the socket throws means that nothing was sent; its own words are for the log.
    /// </summary>
    private string FailureText(Exception ex) => ex switch
    {
        EngineRefusedException => ex.Message,
        EngineLinkLostException { Sent: true } => Say("The connection to the engine was lost before it answered. Try again."),
        OperationCanceledException => Say("The engine did not answer in time. Try again."),
        MessagePack.MessagePackSerializationException => Say("The answer of the engine could not be read. Reload the page and try again."),
        _ => CannotReach,
    };

    // ── Spec 048 (US5, T128): Team connections ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// What a Team request carries in its connection string: only the database chosen and, for a personal connection, a password
    /// the user typed. The engine builds everything else from the stored definition and ignores the rest (authorization.md §7).
    /// </summary>
    internal static string TeamRequestString(ConnectionTarget target)
    {
        var builder = new System.Data.Common.DbConnectionStringBuilder();
        var pg = target.Kind == AkmlSql.Core.DatabaseKind.PostgreSql;
        if (!string.IsNullOrWhiteSpace(target.Database)) builder[pg ? "Database" : "Initial Catalog"] = target.Database.Trim();
        if (target.PersonalConnectionId != null && !string.IsNullOrEmpty(target.Password)) builder["Password"] = target.Password;
        return builder.ConnectionString;
    }

    private async Task<ConnectResult> TestTeamAsync(ConnectionTarget target, bool remember, CancellationToken ct)
    {
        if (_bridge.State != BridgeState.Open) return ConnectResult.Failed(CannotReach);
        try
        {
            var response = await _bridge.SendAsync<TestSqlConnectionRequest, TestSqlConnectionResponse>(MessageTypes.TestSqlConnection,
                new TestSqlConnectionRequest
                {
                    ConnectionString = TeamRequestString(target),
                    Kind = (int)target.Kind,
                    SharedConnectionId = target.SharedConnectionId,
                    PersonalConnectionId = target.PersonalConnectionId,
                    PersonalRowVersion = target.PersonalRowVersion,
                    RememberPassword = remember,
                    CopyPasswordFromSessionId = string.IsNullOrEmpty(target.Password) ? target.CopyPasswordFrom : null,
                }, ct).ConfigureAwait(false);
            if (response == null) return ConnectResult.Failed(Say("The engine did not return a result for the connection test."));
            return response.Ok
                ? new ConnectResult(true, ServerVersion: response.ServerVersion, Remembered: remember && response.Remembered)
                : new ConnectResult(false, string.IsNullOrEmpty(response.ErrorMessage) ? "The connection test failed." : response.ErrorMessage,
                    PasswordRequired: response.ErrorCode == DialectErrors.PasswordRequired, ErrorCode: response.ErrorCode);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"TestSqlConnection (Team) send failed: {ex.GetType().Name}");
            return ConnectResult.Failed(FailureText(ex));
        }
    }

    private async Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListTeamDatabasesAsync(ConnectionTarget target, CancellationToken ct)
    {
        if (_bridge.State != BridgeState.Open) return (false, Array.Empty<string>(), CannotReach);
        try
        {
            var response = await _bridge.SendAsync<ListDatabasesRequest, ListDatabasesResponse>(MessageTypes.ListDatabases,
                new ListDatabasesRequest
                {
                    ConnectionString = target.PersonalConnectionId != null && !string.IsNullOrEmpty(target.Password)
                        ? TeamRequestString(target with { Database = string.Empty }) : string.Empty,
                    Kind = (int)target.Kind,
                    SharedConnectionId = target.SharedConnectionId,
                    PersonalConnectionId = target.PersonalConnectionId,
                    PersonalRowVersion = target.PersonalRowVersion,
                    CopyPasswordFromSessionId = string.IsNullOrEmpty(target.Password) ? target.CopyPasswordFrom : null,
                }, ct).ConfigureAwait(false);
            if (response == null) return (false, Array.Empty<string>(), Say("The engine did not return a database list."));
            return response.Ok
                ? (true, response.Databases ?? new List<string>(), null)
                : (false, Array.Empty<string>(), string.IsNullOrEmpty(response.ErrorMessage) ? "Could not list databases." : response.ErrorMessage);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"ListDatabases (Team) send failed: {ex.GetType().Name}");
            return (false, Array.Empty<string>(), FailureText(ex));
        }
    }

    /// <summary>
    /// Spec 048 (US5): a connect to a Team connection. As for every connect, the engine first opens it (the test: a refusal says
    /// why) and only a connection the server accepted becomes the session's; the notification then names the connection by id
    /// and carries no credentials (a typed personal password only).
    /// </summary>
    private async Task<ConnectResult> ConnectTeamAsync(ConnectionTarget target, SqlSessionState session, int epoch, CancellationToken ct)
    {
        bool typed = !string.IsNullOrEmpty(target.Password);
        // UI test 2026-12-29, CN-12: the tab New query was opened from gives its password to the test too, or the test asks for it.
        // A shared connection never needs one: the engine signs in for it.
        target = target with { CopyPasswordFrom = typed || target.PersonalConnectionId == null ? null : target.CopyPasswordFrom ?? session.CopyPasswordFrom };
        var tested = await TestTeamAsync(target, remember: target.PersonalConnectionId != null && typed && target.RememberPassword, ct).ConfigureAwait(false);
        if (!tested.Ok)
        {
            if (tested.PasswordRequired || (!typed && tested.ErrorCode == DialectErrors.LoginFailed))
                return NotePasswordMissing(session, target, tested, refused: !tested.PasswordRequired);
            return tested;
        }
        if (Superseded(session, epoch) is { } superseded) return ConnectResult.Failed(superseded);

        try
        {
            await _bridge.SendNotificationAsync(MessageTypes.ConnectionChanged, new ConnectionInfo
            {
                SessionId = session.SessionId,
                ConnectionString = TeamRequestString(target),
                DatabaseName = target.Database?.Trim() ?? string.Empty,
                Kind = (int)target.Kind,
                SharedConnectionId = target.SharedConnectionId,
                PersonalConnectionId = target.PersonalConnectionId,
                PersonalRowVersion = target.PersonalRowVersion,
                CopyPasswordFromSessionId = target.CopyPasswordFrom,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"ConnectionChanged (Team) send failed: {ex.GetType().Name}");
            return ConnectResult.Failed(FailureText(ex));
        }

        var binding = ConnectionBinding.FromTarget(target, target.SavedConnectionId);
        if (target.PersonalConnectionId != null && typed && target.RememberPassword) binding.RememberPassword = tested.Remembered;
        session.Server = HistoryPlace.ServerText(target.Kind, target.Server, target.Port);   // GR-1: with its port, which History records
        session.Database = target.Database?.Trim();
        session.WindowsAuth = target.Kind == AkmlSql.Core.DatabaseKind.SqlServer && target.WindowsAuth;
        session.Login = session.WindowsAuth ? null : target.User?.Trim();
        session.Kind = target.Kind;
        session.PgServerKey = null;
        session.ServerVersionText = target.Kind == AkmlSql.Core.DatabaseKind.PostgreSql ? VersionNumberOf(tested.ServerVersion) : null;
        session.NoteNewConnection();
        session.EngineRestarted = false;
        session.IsConnected = true;
        session.MayBeOnEngine = true;
        session.Binding = binding;
        session.SharedConnectionId = target.SharedConnectionId;
        session.GrantLevel = target.SharedConnectionId == null ? null : _team?.FindShared(target.SharedConnectionId)?.Level;
        session.RevokedText = null;
        session.DisconnectedByUser = false;
        session.NeedsReattach = false;
        session.CopyPasswordFrom = null;
        ClearPasswordMissing(session);
        NewTarget(session);
        _diagnostics.Log(DiagnosticLevel.Info, "sql-connect",
            $"Requested engine connect to {(target.SharedConnectionId != null ? "shared" : "personal")} connection {session.Server}/{session.Database}.");
        Changed(session);
        ReadUnknownShared();
        return tested;
    }

    private readonly ITeamConnections? _team;

    // Spec 048 (FR-029): a level an administrator changed applies to the open tabs on that connection (the grid's rule) at once.
    private void OnTeamConnectionsChanged()
    {
        foreach (var session in _sessions.ToList())
        {
            // UI test 2026-12-29, CN-3: the user's own connection was saved: its tabs, and New query from them, go on with it.
            if (OwnConnectionOf(session.Binding) is { } own && session.Binding!.FollowSaved(own)) Changed(session);
            if (session.SharedConnectionId is not { } id || _team?.FindShared(id) is not { } shared || shared.Level == session.GrantLevel) continue;
            session.GrantLevel = shared.Level;
            Changed(session);
        }
    }

    private SavedSqlConnection? OwnConnectionOf(ConnectionBinding? binding) =>
        binding?.PersonalConnectionId is { } id && _team?.Personal.FirstOrDefault(p => p.Id == id) is { } row ? TeamSavedSqlConnectionStore.FromPersonal(row) : null;

    internal const string SharedConnectionGone = "The shared connection this tab used is no longer available to you.";
    internal const string OwnConnectionRemoved = "The connection this tab used was removed.";
    internal const string OwnConnectionsNotAllowed = "You no longer have permission to use your own connections.";
    internal static string OwnConnectionChanged(string name) => $"{name} was changed.";
    internal static string DatabaseNoLongerAllowed(string name, string database) => $"{name} no longer allows {database}.";

    /// <summary>
    /// UI test 2026-12-29, CN-3 and CN-6: a tab's reconnect to a connection of Team mode was refused. What the account may use is
    /// read again. A connection of the user's own that was only renamed, or lost its remembered password, is still the one the
    /// tab was on: it is opened as it is now. One that is gone, or leads somewhere else, is given up with the reason, so that the
    /// tab stops trying and its next run opens the Connect to database dialog. Any other failure stays a failure to report.
    /// </summary>
    private async Task<ConnectResult> AfterRefusedReattachAsync(SqlSessionState session, ConnectionBinding binding, long? version, string? password,
        ConnectResult refused, CancellationToken ct)
    {
        if (_team == null || (binding.SharedConnectionId == null && binding.PersonalConnectionId == null)) return refused;
        int epoch = session.ConnectEpoch;
        // Not answered, or the tab was connected or closed meanwhile: nothing is known, or nothing is left to say.
        if (await _team.RefreshAsync().ConfigureAwait(false) == null || session.IsReleased || session.ConnectEpoch != epoch) return refused;

        ConnectResult GivenUp(string text)
        {
            MarkConnectionRevoked(session, text);
            return refused with { Error = text };
        }

        if (binding.SharedConnectionId != null)
        {
            if (_team.FindShared(binding.SharedConnectionId) is not { } shared) return GivenUp(SharedConnectionGone);
            return TeamSavedSqlConnectionStore.FromShared(shared).AllowsDatabase(binding.Database)
                ? refused with { ConnectionName = shared.Name }
                : GivenUp(DatabaseNoLongerAllowed(shared.Name, binding.Database));
        }
        if (!_team.CanAddPersonal) return GivenUp(OwnConnectionsNotAllowed);
        if (OwnConnectionOf(binding) is not { } own) return GivenUp(OwnConnectionRemoved);
        if (own.RowVersion == version) return refused with { ConnectionName = own.Name };
        if (!binding.SameConnectionAs(own)) return GivenUp(OwnConnectionChanged(own.Name));
        binding.FollowSaved(own);
        return await ConnectAsync(binding.ToTarget(password), session, ct).ConfigureAwait(false) with { ConnectionName = own.Name };
    }

    /// <summary>
    /// Spec 048 (FR-030): an administrator took away the shared connection this session used. It shows disconnected with
    /// <paramref name="text"/> and does not reconnect by itself: the grant is gone.
    /// </summary>
    public void MarkConnectionRevoked(SqlSessionState session, string text)
    {
        session.NoteConnectionEnded();
        session.IsConnected = false;
        session.NeedsReattach = false;
        session.RevokedText = text;
        session.ConnectionGeneration++;
        Changed(session);
    }

    /// <summary>The text when a PostgreSQL connection is attempted against an engine that does not advertise it (FR-006).</summary>
    internal const string PostgresUnavailable =
        "The paired engine does not support PostgreSQL. Update the engine to a version that advertises dialect.postgresql.v1.";

    public Task<ConnectResult> TestAsync(ConnectionTarget target, CancellationToken ct) =>
        target.IsTeamConnection ? TestTeamAsync(target, remember: false, ct) :
        target.Kind == AkmlSql.Core.DatabaseKind.PostgreSql
            ? TestPostgresAsync(target, ct, CopySourceOf(target, null))
            : TestSqlServerAsync(target.Server, target.Database, target.WindowsAuth, target.User, target.Password, target.TrustServerCertificate, ct,
                CopySourceOf(target, null));

    /// <summary>
    /// Spec 047 (WEB-002): the test a Save with Remember runs. The same TestSqlConnection round trip as Test and Connect, asking
    /// the engine to keep the typed password once the server accepts it. PostgreSQL's test does not remember (follow-up).
    /// </summary>
    public Task<ConnectResult> TestAndRememberAsync(ConnectionTarget target, CancellationToken ct) =>
        target.IsTeamConnection ? TestTeamAsync(target, remember: !string.IsNullOrEmpty(target.Password), ct) :
        target.Kind == AkmlSql.Core.DatabaseKind.PostgreSql
            ? Task.FromResult(ConnectResult.Failed("Remembering a PostgreSQL password is done by Connect."))
            : TestSqlServerAsync(target.Server, target.Database, target.WindowsAuth, target.User, target.Password, target.TrustServerCertificate, ct,
                copyFrom: null, rememberPassword: !target.WindowsAuth && !string.IsNullOrEmpty(target.Password) && EngineRemembersSqlServerPasswords);

    public Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListDatabasesAsync(ConnectionTarget target, CancellationToken ct) =>
        target.IsTeamConnection ? ListTeamDatabasesAsync(target, ct) :
        target.Kind == AkmlSql.Core.DatabaseKind.PostgreSql
            ? ListPostgresDatabasesAsync(target, ct, CopySourceOf(target, null))
            : ListSqlServerDatabasesAsync(target.Server, target.WindowsAuth, target.User, target.Password, target.TrustServerCertificate, ct,
                CopySourceOf(target, null));

    /// <summary>
    /// Spec 043 follow-up (review): the engine session whose password a request with no password typed is sent with — the
    /// target's own (a new tab's Connect to database dialog), else the tab's (<paramref name="sessionCopy"/>). Null when a
    /// password is typed or the engine cannot copy one; the engine checks the server and login and answers PasswordRequired
    /// when they are not the other session's, so it never sends an empty password to the server.
    /// Review, round 2: the dialog's source needs <c>session.copy.v2</c> (an engine with only v1 ignores it on a database list,
    /// so the list would go out with no password at all); the tab's own source — New query's reconnect, through
    /// <c>ConnectionInfo</c> key 7 and <c>TestSqlConnectionRequest</c> key 2, which v1 engines honour — keeps working from v1.
    /// </summary>
    private string? CopySourceOf(ConnectionTarget target, string? sessionCopy)
    {
        if (!string.IsNullOrEmpty(target.Password)) return null;
        if (target.CopyPasswordFrom != null && EngineCopiesSessionPasswords) return target.CopyPasswordFrom;
        return sessionCopy != null && EngineCopiesTabPasswords ? sessionCopy : null;
    }

    // The tab's own copy (see CopySourceOf): any engine that copies at all.
    private bool EngineCopiesTabPasswords => _bridge.Advertises(CapabilitySessionCopy) || _bridge.Advertises(CapabilitySessionCopyV2);

    /// <summary>The databases the role may connect to (templates left out), listed by the engine through the typed database, or
    /// <c>postgres</c> when none is typed. The same parse and guard as Test; a remembered password is filled in by the engine.</summary>
    private async Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListPostgresDatabasesAsync(ConnectionTarget target, CancellationToken ct,
        string? copyFrom = null)
    {
        var (pg, error) = ParsePostgresTarget(target);
        if (pg is null) return (false, Array.Empty<string>(), Say(error!));
        if (_bridge.State != BridgeState.Open)
            return (false, Array.Empty<string>(), NotOpenText("then list databases"));
        if (!EngineSupportsPostgres) return (false, Array.Empty<string>(), PostgresUnavailable);

        try
        {
            var response = await _bridge.SendAsync<ListDatabasesRequest, ListDatabasesResponse>(
                MessageTypes.ListDatabases,
                new ListDatabasesRequest
                {
                    ConnectionString = BuildPostgresConnectionString(pg), Kind = (int)AkmlSql.Core.DatabaseKind.PostgreSql,
                    CopyPasswordFromSessionId = copyFrom,
                },
                ct).ConfigureAwait(false);
            if (response == null) return (false, Array.Empty<string>(), Say("The engine did not return a database list."));
            if (response.Ok) return (true, response.Databases ?? new List<string>(), null);
            return (false, Array.Empty<string>(), string.IsNullOrEmpty(response.ErrorMessage) ? "Could not list databases." : response.ErrorMessage);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"ListDatabases (PostgreSQL) send failed: {ex.Message}");
            return (false, Array.Empty<string>(), FailureText(ex));
        }
    }

    public Task<ConnectResult> ConnectAsync(ConnectionTarget target, CancellationToken ct) => ConnectAsync(target, _active, ct);

    public async Task<ConnectResult> ConnectAsync(ConnectionTarget target, SqlSessionState session, CancellationToken ct)
    {
        // CN-1: a run holds the engine's connection, and its rows are edited on it. Before anything is sent, and again
        // (Superseded) when the engine has tried the new connection: a run may start meanwhile.
        if (session.IsBusy) return ConnectResult.Failed(BusyTabText);
        int epoch = ++session.ConnectEpoch;
        if (session.IsReleased) return ConnectResult.Failed(ClosedTabText);

        // Spec 043 (R2): a restored tab's session may still be held by the engine from before the reload (an open transaction
        // and its locks). Whatever connects it first — showing the tab, its first run, or the Connect dialog — releases that first.
        if (session.NeedsReattach) await DisconnectStaleAsync(session, ct).ConfigureAwait(false);

        // Spec 048 (US5): a shared or personal connection of Team mode — the engine decides and signs in.
        if (target.IsTeamConnection) return await ConnectTeamAsync(target, session, epoch, ct).ConfigureAwait(false);

        // Spec 043 follow-up: a new tab opened on a connected tab takes that tab's password on the engine (nothing typed).
        var copyFrom = CopySourceOf(target, session.CopyPasswordFrom);
        bool nothingTyped = string.IsNullOrEmpty(target.Password);

        if (target.Kind != AkmlSql.Core.DatabaseKind.PostgreSql)
        {
            // A SQL login with nothing typed and no password the engine is asked to supply (neither from another tab nor one it
            // remembers for a binding that asked it to): ask, without sending an empty password to the server. Review: a login
            // whose Remember is off types its password even when the engine still holds one.
            if (!target.WindowsAuth && nothingTyped && copyFrom == null && !(target.RememberPassword && EngineRemembersSqlServerPasswords))
                return NotePasswordMissing(session, target, new ConnectResult(false, "Enter the password for this login.", PasswordRequired: true), refused: false);
            var sql = await ConnectSqlServerAsync(session, target.Server, target.Database, target.WindowsAuth, target.User, target.Password,
                target.TrustServerCertificate, ct, ConnectionBinding.FromTarget(target, target.SavedConnectionId), epoch, copyFrom).ConfigureAwait(false);
            // Review: the server refusing the password the engine supplied (remembered or copied) is as good as none — every quiet
            // retry would be another failed login, so the tab asks on its next run. A password the user typed is theirs to retype.
            bool refusedSupplied = !sql.Ok && !target.WindowsAuth && nothingTyped && sql.ErrorCode == DialectErrors.LoginFailed;
            return sql.PasswordRequired || refusedSupplied ? NotePasswordMissing(session, target, sql, refused: !sql.PasswordRequired) : sql;
        }

        // ConnectionChanged is a notification: the engine cannot say the password was wrong. So a PostgreSQL connect first
        // asks the engine to open the connection (the test), and only a server that accepted it becomes the session.
        var tested = await TestPostgresAsync(target, ct, copyFrom).ConfigureAwait(false);
        if (tested.PasswordRequired || (!tested.Ok && nothingTyped && IsPgPasswordRefused(tested)))
            NotePasswordMissing(session, target, tested, refused: !tested.PasswordRequired);
        if (!tested.Ok) return tested;

        var (pg, _) = ParsePostgresTarget(target);
        var connectionString = BuildPostgresConnectionString(pg!);
        if (Superseded(session, epoch) is { } supersededPg) return ConnectResult.Failed(supersededPg);
        try
        {
            await _bridge.SendNotificationAsync(
                MessageTypes.ConnectionChanged,
                new ConnectionInfo
                {
                    SessionId = session.SessionId,
                    ConnectionString = connectionString,
                    DatabaseName = pg!.Database,
                    Kind = (int)AkmlSql.Core.DatabaseKind.PostgreSql,
                    RememberPassword = pg.RememberPassword,
                    CopyPasswordFromSessionId = copyFrom,
                },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"ConnectionChanged (PostgreSQL) send failed: {ex.Message}");
            return ConnectResult.Failed(FailureText(ex));
        }

        session.Server = HistoryPlace.ServerText(AkmlSql.Core.DatabaseKind.PostgreSql, pg.Host, pg.Port);
        session.PgServerKey = PgConnectionString.ServerKey(pg.Host, pg.Port);
        session.Database = pg.Database;
        session.WindowsAuth = false;
        session.Login = pg.User;
        session.Kind = AkmlSql.Core.DatabaseKind.PostgreSql;
        session.ServerVersionText = VersionNumberOf(tested.ServerVersion);
        session.NoteNewConnection();
        session.EngineRestarted = false;
        session.IsConnected = true;
        session.MayBeOnEngine = true;
        session.Binding = ConnectionBinding.FromTarget(target, target.SavedConnectionId);
        session.SharedConnectionId = null;
        session.GrantLevel = null;
        session.RevokedText = null;
        session.DisconnectedByUser = false;
        session.NeedsReattach = false;
        session.CopyPasswordFrom = null;
        ClearPasswordMissing(session);
        NewTarget(session);
        _diagnostics.Log(DiagnosticLevel.Info, "sql-connect",
            $"Requested engine connect to PostgreSQL {session.Server}/{session.Database} as {pg.User} (tls={pg.SslMode}). Schema loads asynchronously.");
        Changed(session);
        return tested;
    }

    public async Task<bool> HasRememberedPasswordAsync(string host, int? port, string user, CancellationToken ct) =>
        await AskCredentialAsync(CredentialAction.Has, AkmlSql.Core.DatabaseKind.PostgreSql, host, port ?? SavedSqlConnection.DefaultPostgresPort, user, ct)
            .ConfigureAwait(false) == true;

    public Task<bool?> ForgetRememberedPasswordAsync(string host, int? port, string user, CancellationToken ct) =>
        AskCredentialAsync(CredentialAction.Forget, AkmlSql.Core.DatabaseKind.PostgreSql, host, port ?? SavedSqlConnection.DefaultPostgresPort, user, ct);

    /// <summary>The engine capability that lets a new tab take its password from the tab it was opened from (New query).</summary>
    public const string CapabilitySessionCopy = "session.copy.v1";

    /// <summary>
    /// Spec 043 follow-up (review, round 2): the engine also copies into a database list (<c>ListDatabasesRequest</c> key 3), and
    /// only for the page that connected the source session (<c>HandshakeRequest.ClientInstanceId</c>). Engines 1.26.1022.0927 and
    /// 1.26.1022.1042 advertise v1 and do neither, so the Connect to database dialog offers the other tab's password from v2 only.
    /// </summary>
    public const string CapabilitySessionCopyV2 = "session.copy.v2";

    /// <summary>The engine capability that lets a SQL Server login's password be remembered on the engine machine.</summary>
    public const string CapabilitySqlServerCredentials = "credentials.sqlserver.v1";

    /// <summary>
    /// Spec 043 follow-up (review, round 2): the engine says whether it kept a password it was asked to remember
    /// (<c>TestSqlConnectionResponse.Remembered</c>, key 4). An engine with only v1 never sends the key; it kept every password it
    /// was asked to, so its silence is not read as "not kept".
    /// </summary>
    public const string CapabilitySqlServerCredentialsV2 = "credentials.sqlserver.v2";

    public bool EngineRemembersSqlServerPasswords => _bridge.Advertises(CapabilitySqlServerCredentials) || EngineConfirmsRememberedPasswords;

    // v2: TestSqlConnectionResponse.Remembered is the engine's word (see CapabilitySqlServerCredentialsV2).
    private bool EngineConfirmsRememberedPasswords => _bridge.Advertises(CapabilitySqlServerCredentialsV2);

    public bool EngineCopiesSessionPasswords => _bridge.Advertises(CapabilitySessionCopyV2);

    // Review, round 3: the answer follows the rule the engine fills a password by, so the trust choice goes with the question
    // (CredentialRequest key 5) as BuildConnectionString puts it on the wire: always trusted for a server on the engine's machine.
    // Only to an engine that reads it (credentials.sqlserver.v2); an older one answers for any remembered password, as before.
    public async Task<bool> HasRememberedSqlServerPasswordAsync(string server, string login, bool trustServerCertificate, CancellationToken ct) =>
        await AskCredentialAsync(CredentialAction.Has, AkmlSql.Core.DatabaseKind.SqlServer, server, 0, login, ct,
            EngineConfirmsRememberedPasswords ? ConnectionBinding.EffectiveTrust(server, trustServerCertificate) : null).ConfigureAwait(false) == true;

    public Task<bool?> ForgetRememberedSqlServerPasswordAsync(string server, string login, CancellationToken ct) =>
        AskCredentialAsync(CredentialAction.Forget, AkmlSql.Core.DatabaseKind.SqlServer, server, 0, login, ct);

    /// <summary>Spec 043 follow-up (review): how long a question about a remembered password waits for the engine's answer.</summary>
    internal TimeSpan CredentialAnswerTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The engine's answer about a remembered password: whether it has (or, for Forget, had) one. Review: null when there is
    /// no answer — the bridge is not open, the engine cannot be asked, the reply did not come in time (the bridge waits for a
    /// reply forever, so this call puts a limit on it), the request failed or the engine refused it. A caller must not take
    /// null for "forgotten". <paramref name="trustServerCertificate"/> (review, round 3): a SQL Server Has's effective trust, null
    /// for anything else.
    /// </summary>
    private async Task<bool?> AskCredentialAsync(int action, AkmlSql.Core.DatabaseKind kind, string host, int port, string user, CancellationToken ct,
        bool? trustServerCertificate = null)
    {
        bool supported = kind == AkmlSql.Core.DatabaseKind.PostgreSql ? EngineSupportsPostgres : EngineRemembersSqlServerPasswords;
        if (_bridge.State != BridgeState.Open || !supported) return null;
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(user)) return null;
        try
        {
            var response = await _bridge.SendAsync<CredentialRequest, CredentialResponse>(
                MessageTypes.CredentialRequest,
                new CredentialRequest
                {
                    Action = action,
                    Kind = (int)kind,
                    Server = host.Trim(),
                    Port = port,
                    Login = user.Trim(),
                    TrustServerCertificate = trustServerCertificate,
                },
                CredentialAnswerTimeout, ct).ConfigureAwait(false);
            if (response is not { Ok: true }) return null;
            return response.Has;
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect",
                ex is OperationCanceledException && !ct.IsCancellationRequested
                    ? "Credential request: the engine did not answer in time."
                    : $"Credential request failed: {ex.Message}");
            return null;
        }
    }

    private async Task<ConnectResult> TestPostgresAsync(ConnectionTarget target, CancellationToken ct, string? copyFrom = null)
    {
        var (pg, error) = ParsePostgresTarget(target);
        if (pg is null) return ConnectResult.Failed(Say(error!));

        if (_bridge.State != BridgeState.Open)
            return ConnectResult.Failed(NotOpenText("then test the PostgreSQL connection"));
        if (!EngineSupportsPostgres) return ConnectResult.Failed(PostgresUnavailable);

        try
        {
            var response = await _bridge.SendAsync<TestSqlConnectionRequest, TestSqlConnectionResponse>(
                MessageTypes.TestSqlConnection,
                new TestSqlConnectionRequest
                {
                    ConnectionString = BuildPostgresConnectionString(pg), Kind = (int)AkmlSql.Core.DatabaseKind.PostgreSql,
                    CopyPasswordFromSessionId = copyFrom,
                },
                ct).ConfigureAwait(false);

            if (response == null) return ConnectResult.Failed(Say("The engine did not return a result for the connection test."));
            if (response.Ok)
            {
                _diagnostics.Log(DiagnosticLevel.Info, "sql-connect",
                    $"Test connection to PostgreSQL {pg.Host}:{pg.Port}/{pg.Database} succeeded ({response.ServerVersion}).");
                return new ConnectResult(true, null, false, response.ServerVersion);
            }

            // Review: the error code goes with the result, so a refused password (PgLoginFailed, SQLSTATE 28P01) is told apart
            // from any other failure without reading the server's words.
            var passwordRequired = response.ErrorCode == DialectErrors.PasswordRequired;
            return new ConnectResult(false,
                string.IsNullOrEmpty(response.ErrorMessage) ? "The connection test failed." : response.ErrorMessage, passwordRequired,
                ErrorCode: response.ErrorCode);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"TestSqlConnection (PostgreSQL) send failed: {ex.Message}");
            return ConnectResult.Failed(FailureText(ex));
        }
    }

    private static async Task<(bool Ok, string? Error)> ToTupleAsync(Task<ConnectResult> inner)
    {
        var result = await inner.ConfigureAwait(false);
        return (result.Ok, result.Error);
    }

    /// <summary>
    /// Spec 043 follow-up (review): nothing could supply the tab's password — the tab it was opened from is gone or another
    /// engine, or the remembered one was forgotten — or the server refused the password the engine supplied (a remembered or
    /// copied one that is out of date: <c>sqlserver.login-failed</c>, <c>postgresql.login-failed</c>). The tab stops
    /// reconnecting on its own (every quiet try would be refused again, and each refused login counts towards a lockout) and
    /// asks on its next run; a successful connect clears it.
    /// Review, round 2: only for the tab's own sign-in (<see cref="ConnectionBinding.SameSignInAs"/>; a tab with no binding yet
    /// has no other). Another server or login tried in the Connect to database dialog says nothing about the tab's password: the
    /// tab keeps reconnecting as it did, and a new tab keeps the tab it may copy from.
    /// Review, round 3: the mark says which sign-in it is about (<see cref="SqlSessionState.PasswordMissingFor"/>, the target
    /// without its password) and why (<paramref name="refused"/>: the server refused the password the engine supplied; else the
    /// engine had none to supply). A tab with no binding has nothing else to name it — the Status bar's restore of a remembered
    /// login on a fresh page — and the Connect to database dialog needs it to keep from sending the refused password again.
    /// </summary>
    private static ConnectResult NotePasswordMissing(SqlSessionState session, ConnectionTarget target, ConnectResult result, bool refused)
    {
        if (session.Binding is { } own && !own.SameSignInAs(target)) return result;
        session.CopyPasswordFrom = null;
        session.PasswordMissing = true;
        session.PasswordMissingFor = ConnectionBinding.FromTarget(target, target.SavedConnectionId);
        session.PasswordRefused = refused;
        return result;
    }

    // A connect that the server accepted: the tab has its password again.
    private static void ClearPasswordMissing(SqlSessionState session)
    {
        session.PasswordMissing = false;
        session.PasswordMissingFor = null;
        session.PasswordRefused = false;
    }

    /// <summary>
    /// Review: PostgreSQL refused the password (SQLSTATE 28P01) — the engine's <c>postgresql.login-failed</c> code, or, from an
    /// engine before the code (round 2: 1.26.1022.0927 and 1.26.1022.1042 send none), the server's words.
    /// </summary>
    internal static bool IsPgPasswordRefused(ConnectResult result) =>
        result.ErrorCode == DialectErrors.PgLoginFailed
        || (result.ErrorCode == null && result.Error != null
            && (result.Error.Contains("28P01", StringComparison.Ordinal)
                || result.Error.Contains("password authentication failed", StringComparison.OrdinalIgnoreCase)));

    /// <summary>"PostgreSQL 18.1" becomes "18.1"; anything else is kept as the engine sent it.</summary>
    internal static string? VersionNumberOf(string? serverVersion)
    {
        if (string.IsNullOrWhiteSpace(serverVersion)) return null;
        const string prefix = "PostgreSQL ";
        return serverVersion!.StartsWith(prefix, StringComparison.Ordinal) ? serverVersion.Substring(prefix.Length) : serverVersion;
    }

    // ── PostgreSQL target guard and connection string (spec 042, FR-102, FR-103) ──────────────────────────

    /// <summary>A PostgreSQL target after validation: every value checked and normalised, ready for the connection string.</summary>
    internal sealed record PgTarget(string Host, int Port, string Database, string User, string? Password, string SslMode,
        string? RootCertificatePath, bool RememberPassword);

    /// <summary>
    /// SECURITY (spec 042): the browser-side half of the PostgreSQL target guard, shared by test and connect (the engine
    /// repeats the rule in <c>PgTargetGuard</c>; this copy explains the refusal before a round trip). A PostgreSQL
    /// connection is always an explicit user and password, so a remote host is fine: the engine forwards what it is
    /// given and signs in as nothing of its own. What is refused is anything that would make it read a path or a
    /// setting the page chose: metacharacters in an identifier, a socket or UNC path as the host, a relative or network
    /// root certificate path, an unknown TLS mode.
    /// </summary>
    internal static (PgTarget? Target, string? Error) ParsePostgresTarget(ConnectionTarget target)
    {
        var (host, port, hostError) = ParseHostAndPort(target.Server, target.Port);
        if (host is null) return (null, hostError);

        var database = string.IsNullOrWhiteSpace(target.Database) ? "postgres" : target.Database.Trim();
        if (!IsSafeIdentifier(database)) return (null, "Database name contains invalid characters.");

        var user = (target.User ?? string.Empty).Trim();
        if (user.Length == 0) return (null, "A user name is required for PostgreSQL.");
        if (!IsSafeIdentifier(user)) return (null, "User name contains invalid characters.");

        var sslMode = string.IsNullOrWhiteSpace(target.SslMode) ? "prefer" : target.SslMode!.Trim().ToLowerInvariant();
        if (Array.IndexOf(SavedSqlConnection.SslModes, sslMode) < 0)
            return (null, "The TLS mode must be disable, prefer, require, verify-ca or verify-full.");

        var certificate = string.IsNullOrWhiteSpace(target.RootCertificatePath) ? null : target.RootCertificatePath!.Trim();
        if (certificate != null && !IsLocalAbsolutePath(certificate))
            return (null, "The root certificate must be a full local path on the engine machine, for example C:\\certs\\root.crt.");
        // verify-ca / verify-full without a certificate path are allowed: the engine machine's own trust store is used.

        // An empty password is "none": the engine fills in a remembered one, or asks for it.
        var password = string.IsNullOrEmpty(target.Password) ? null : target.Password;
        return (new PgTarget(host, port, database, user, password, sslMode, certificate, target.RememberPassword), null);
    }

    /// <summary>
    /// <c>host</c>, <c>host:port</c>, <c>[ipv6]</c> or <c>[ipv6]:port</c>; an unbracketed text with several colons is
    /// an IPv6 literal without a port. A port in the text wins over <paramref name="explicitPort"/>.
    /// </summary>
    internal static (string? Host, int Port, string? Error) ParseHostAndPort(string? server, int? explicitPort)
    {
        var text = (server ?? string.Empty).Trim();
        if (text.Length == 0) return (null, 0, "Host is required.");
        if (!IsSafeIdentifier(text)) return (null, 0, "Host name contains invalid characters.");
        if (text[0] == '/' || text[0] == '\\' || text.Contains('\\') || text.Contains('/'))
            return (null, 0, "A PostgreSQL server is addressed by host name or IP address, not by a path or a socket.");

        string host = text;
        string? portText = null;
        if (text[0] == '[')
        {
            var close = text.IndexOf(']');
            if (close < 0) return (null, 0, "The IPv6 address is missing its closing bracket.");
            host = text.Substring(1, close - 1);
            var rest = text.Substring(close + 1);
            if (rest.Length > 0)
            {
                if (rest[0] != ':') return (null, 0, "Host name contains invalid characters.");
                portText = rest.Substring(1);
            }
        }
        else
        {
            var firstColon = text.IndexOf(':');
            if (firstColon >= 0 && firstColon == text.LastIndexOf(':'))
            {
                host = text.Substring(0, firstColon);
                portText = text.Substring(firstColon + 1);
            }
        }

        if (host.Length == 0) return (null, 0, "Host is required.");

        var port = explicitPort ?? SavedSqlConnection.DefaultPostgresPort;
        if (portText != null)
        {
            if (!int.TryParse(portText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out port))
                return (null, 0, "The port must be a number between 1 and 65535.");
        }
        if (port is < 1 or > 65535) return (null, 0, "The port must be between 1 and 65535.");
        return (host, port, null);
    }

    /// <summary>A drive-rooted or slash-rooted local path without relative segments; network and device paths are not local.</summary>
    internal static bool IsLocalAbsolutePath(string path)
    {
        if (path.StartsWith("\\\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)) return false;
        var rooted = (path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && (path[2] == '\\' || path[2] == '/'))
                     || path[0] == '/';
        if (!rooted) return false;
        foreach (var segment in path.Split('\\', '/'))
        {
            if (segment == ".." || segment == ".") return false;
        }
        return !path.Any(char.IsControl);
    }

    internal static string BuildPostgresConnectionString(PgTarget target) =>
        PgConnectionString.Build(target.Host, target.Port, target.Database, target.User, target.Password, target.SslMode, target.RootCertificatePath);

    public Task<(bool Ok, string? Error)> ConnectAsync(
        string server, string database, bool windowsAuth, string? user, string? password, CancellationToken ct) =>
        ToTupleAsync(ConnectSqlServerAsync(_active, server, database, windowsAuth, user, password, trustServerCertificate: false, ct,
            new ConnectionBinding { Server = server ?? string.Empty, Database = database ?? string.Empty, WindowsAuth = windowsAuth, Login = windowsAuth ? null : user }));

    private async Task<ConnectResult> ConnectSqlServerAsync(SqlSessionState session,
        string server, string database, bool windowsAuth, string? user, string? password, bool trustServerCertificate, CancellationToken ct,
        ConnectionBinding binding, int epoch = 0, string? copyFrom = null)
    {
        // Identifier + loopback (SSRF) guard — single-sourced in ValidateTarget so ConnectAsync and
        // TestAsync enforce IDENTICAL rules. Runs before anything touches the bridge.
        var (ok, error) = ValidateTarget(server, database, windowsAuth);
        if (!ok) return ConnectResult.Failed(Say(error!));

        if (_bridge.State != BridgeState.Open)
            return ConnectResult.Failed(NotOpenText("then connect to a database"));

        // Review WEB-19: ConnectionChanged is a notification — the engine cannot say the password was wrong or the server
        // is down. So, as for PostgreSQL, the engine first opens the connection (the test) and only a server that accepted
        // it becomes the session; on failure the session and the form stay as they were. (A server that goes away between
        // the two shows up on the first run, as any later drop does.)
        // The test is where a typed password is known to be accepted, so the engine remembers it there when asked.
        bool remember = !windowsAuth && binding.RememberPassword && !string.IsNullOrEmpty(password) && EngineRemembersSqlServerPasswords;
        var tested = await TestSqlServerAsync(server, database, windowsAuth, user, password, trustServerCertificate, ct, copyFrom, remember).ConfigureAwait(false);
        if (!tested.Ok) return tested;
        // Review: a typed password the tab asked to keep is remembered only when the engine says it stored it (it may have
        // failed to write its store, or not offer remembering at all), so the tab never claims a password the engine lacks.
        // An engine with only credentials.sqlserver.v1 cannot say, and is taken at its word as before (TestSqlServerAsync).
        if (!windowsAuth && !string.IsNullOrEmpty(password) && binding.RememberPassword) binding.RememberPassword = remember && tested.Remembered;

        var connStr = BuildConnectionString(server.Trim(), database.Trim(), windowsAuth, user, password, trustServerCertificate);
        if (epoch != 0 && Superseded(session, epoch) is { } supersededText) return ConnectResult.Failed(supersededText);

        try
        {
            await _bridge.SendNotificationAsync(
                MessageTypes.ConnectionChanged,
                new ConnectionInfo
                {
                    SessionId = session.SessionId,
                    ConnectionString = connStr,
                    DatabaseName = database.Trim(),
                    ServerVersion = 0,
                    EngineEdition = 0,
                    CopyPasswordFromSessionId = windowsAuth ? null : copyFrom,
                },
                ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"ConnectionChanged send failed: {ex.Message}");
            return ConnectResult.Failed(FailureText(ex));
        }

        session.Server = server.Trim();
        session.Database = database.Trim();
        session.WindowsAuth = windowsAuth;
        session.Login = windowsAuth ? null : user?.Trim();
        session.Kind = AkmlSql.Core.DatabaseKind.SqlServer;
        session.PgServerKey = null;
        session.ServerVersionText = null;
        session.NoteNewConnection();
        session.EngineRestarted = false;
        session.IsConnected = true;
        session.MayBeOnEngine = true;
        session.Binding = binding;
        session.SharedConnectionId = null;
        session.GrantLevel = null;
        session.RevokedText = null;
        session.DisconnectedByUser = false;
        session.NeedsReattach = false;
        session.CopyPasswordFrom = null;
        ClearPasswordMissing(session);
        NewTarget(session);
        _diagnostics.Log(DiagnosticLevel.Info, "sql-connect",
            $"Requested engine connect to {session.Server}/{session.Database} (auth={(windowsAuth ? "Windows" : "SQL")}). Schema loads asynchronously.");
        Changed(session);
        return tested;
    }

    public Task<(bool Ok, string? Error)> TestAsync(
        string server, string database, bool windowsAuth, string? user, string? password, CancellationToken ct) =>
        ToTupleAsync(TestSqlServerAsync(server, database, windowsAuth, user, password, trustServerCertificate: false, ct));

    private async Task<ConnectResult> TestSqlServerAsync(
        string server, string database, bool windowsAuth, string? user, string? password, bool trustServerCertificate, CancellationToken ct,
        string? copyFrom = null, bool rememberPassword = false)
    {
        // SECURITY (Phase 4): run the SAME identifier + loopback guard as ConnectAsync, and run it
        // FIRST — before building the connection string and before sending anything to the engine.
        // TestSqlConnectionHandler opens whatever string it receives with no engine-side host check,
        // so omitting this would make Test an SSRF/confused-deputy hole. Behaviour is unchanged:
        // loopback-only; remote/UNC/Azure targets are rejected here, never reaching the engine.
        var (ok, error) = ValidateTarget(server, database, windowsAuth);
        if (!ok) return ConnectResult.Failed(Say(error!));

        if (_bridge.State != BridgeState.Open)
            return ConnectResult.Failed(NotOpenText("then test the database connection"));

        var connStr = BuildConnectionString(server.Trim(), database.Trim(), windowsAuth, user, password, trustServerCertificate);

        try
        {
            // Reuse the EXISTING TestSqlConnection request/response pair (the same the desktop shell
            // uses) — no new connect/test IPC. The engine opens the connection, then closes it, and
            // replies Ok / ErrorMessage. This is the only path that truly validates a SQL password.
            var response = await _bridge.SendAsync<TestSqlConnectionRequest, TestSqlConnectionResponse>(
                MessageTypes.TestSqlConnection,
                new TestSqlConnectionRequest { ConnectionString = connStr, CopyPasswordFromSessionId = windowsAuth ? null : copyFrom, RememberPassword = rememberPassword },
                ct).ConfigureAwait(false);

            if (response == null)
                return ConnectResult.Failed(Say("The engine did not return a result for the connection test."));

            if (response.Ok)
            {
                _diagnostics.Log(DiagnosticLevel.Info, "sql-connect",
                    $"Test connection to {server.Trim()}/{database.Trim()} succeeded (auth={(windowsAuth ? "Windows" : "SQL")}).");
                // Review, round 2: an engine before credentials.sqlserver.v2 never says (key 4); it kept what it was asked to keep.
                return new ConnectResult(true, ServerVersion: response.ServerVersion,
                    Remembered: rememberPassword && (response.Remembered || !EngineConfirmsRememberedPasswords));
            }

            return new ConnectResult(false, string.IsNullOrEmpty(response.ErrorMessage) ? "The connection test failed." : response.ErrorMessage,
                PasswordRequired: response.ErrorCode == DialectErrors.PasswordRequired, ErrorCode: response.ErrorCode);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"TestSqlConnection send failed: {ex.Message}");
            return ConnectResult.Failed(FailureText(ex));
        }
    }

    public Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListDatabasesAsync(
        string server, bool windowsAuth, string? user, string? password, CancellationToken ct) =>
        ListSqlServerDatabasesAsync(server, windowsAuth, user, password, trustServerCertificate: false, ct);

    private async Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListSqlServerDatabasesAsync(
        string server, bool windowsAuth, string? user, string? password, bool trustServerCertificate, CancellationToken ct,
        string? copyFrom = null)
    {
        // SECURITY: identical loopback/identifier guard as Connect/Test, run FIRST — the engine opens
        // this connection under its own identity, so an unguarded server is an SSRF/confused-deputy
        // lever. Enumerate against "master" (always present, and the guard requires a non-empty db).
        var (ok, error) = ValidateTarget(server, "master", windowsAuth);
        if (!ok) return (false, Array.Empty<string>(), Say(error!));

        if (_bridge.State != BridgeState.Open)
            return (false, Array.Empty<string>(), NotOpenText("then list databases"));

        var connStr = BuildConnectionString(server.Trim(), "master", windowsAuth, user, password, trustServerCertificate);

        try
        {
            var response = await _bridge.SendAsync<ListDatabasesRequest, ListDatabasesResponse>(
                MessageTypes.ListDatabases,
                new ListDatabasesRequest { ConnectionString = connStr, CopyPasswordFromSessionId = windowsAuth ? null : copyFrom },
                ct).ConfigureAwait(false);

            if (response == null)
                return (false, Array.Empty<string>(), Say("The engine did not return a database list."));
            if (response.Ok)
                return (true, response.Databases ?? new List<string>(), null);
            return (false, Array.Empty<string>(),
                string.IsNullOrEmpty(response.ErrorMessage) ? "Could not list databases." : response.ErrorMessage);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"ListDatabases send failed: {ex.Message}");
            return (false, Array.Empty<string>(), FailureText(ex));
        }
    }

    /// <summary>The engine capability that closes the session's connection on Disconnect (review WEB-06).</summary>
    public const string CapabilitySessionDisconnect = "session.disconnect.v1";

    internal const string DisconnectUnconfirmed =
        "The engine could not be reached, so its connection for this session may stay open — with any open transaction and " +
        "its locks — until the engine closes idle connections (20 minutes) or restarts.";

    internal const string DisconnectNeedsNewerEngine =
        "This engine is too old to close its connection on Disconnect, so it may stay open — with any open transaction and " +
        "its locks — until the engine closes idle connections (20 minutes) or restarts.";

    public async Task DisconnectAsync() => await DisconnectSessionAsync(CancellationToken.None).ConfigureAwait(false);

    public Task<DisconnectResult> DisconnectSessionAsync(CancellationToken ct) => DisconnectSessionAsync(_active, release: false, ct);

    /// <summary>
    /// Disconnect a tab. With <paramref name="release"/> (spec 043: the tab is closed) the engine also forgets the session; it
    /// is sent even when the tab is not connected in this page, because a restored tab's session may still be held by the
    /// engine from before the reload.
    /// </summary>
    /// <summary>The text a connect gives back when it gave way: the tab was closed, or a newer connect of it started.</summary>
    internal const string ClosedTabText = "This query tab was closed.";
    internal const string SupersededText = "A newer connect of this query tab replaced this one.";
    /// <summary>UI test 2026-12-29, CN-1: a tab's connection never changes under its own run.</summary>
    internal const string BusyTabText = "Wait for the current run to finish.";

    public void AbandonConnect(SqlSessionState session) => session.ConnectEpoch++;

    // Checked when a connect's ConnectionChanged is due, after its awaits.
    private static string? Superseded(SqlSessionState session, int epoch) =>
        session.IsReleased ? ClosedTabText : session.ConnectEpoch != epoch ? SupersededText : session.IsBusy ? BusyTabText : null;

    public async Task<DisconnectResult> DisconnectSessionAsync(SqlSessionState session, bool release, CancellationToken ct)
    {
        if (release)
        {
            // The tab is closing: a connect still on its way for it sends nothing now.
            session.IsReleased = true;
            session.ConnectEpoch++;
        }
        else
        {
            // Review of US1 (FR-002): the user's Disconnect leaves the tab with no connection. New query from it starts without one,
            // and a reload does not reconnect it (MarkConnectionLost, by contrast, keeps the binding to reconnect).
            session.Binding = null;
            session.NeedsReattach = false;
            session.DisconnectedByUser = true;
            session.ConnectEpoch++;
            // Spec 043 follow-up (review, round 4): and with it the mark of a password the tab was missing. The Connect to database
            // dialog opens an unbound tab on the mark's sign-in, so a mark kept past the user's Disconnect would bring back a
            // connection the user ended.
            ClearPasswordMissing(session);
        }
        if (!session.IsConnected && !release)
        {
            Changed(session);
            return new DisconnectResult(true, false, null);
        }

        if (_bridge.State != BridgeState.Open)
        {
            bool onEngine = session.IsConnected || session.MayBeOnEngine;
            ForgetConnection(session);
            // A session that never reached the engine has nothing there to close: nothing to send later, nothing to warn about.
            if (!onEngine) return new DisconnectResult(true, false, null);
            if (release) AddPendingRelease(session);
            return new DisconnectResult(false, false, DisconnectUnconfirmed);
        }
        if (!_bridge.Advertises(CapabilitySessionDisconnect))
        {
            ForgetConnection(session);
            return new DisconnectResult(false, false, DisconnectNeedsNewerEngine);
        }

        SessionDisconnectResponse? response;
        try
        {
            response = await _bridge.SendAsync<SessionDisconnectRequest, SessionDisconnectResponse>(
                MessageTypes.SessionDisconnect, new SessionDisconnectRequest { SessionId = session.SessionId, Release = release }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"SessionDisconnect failed: {ex.GetType().Name}");
            ForgetConnection(session);
            if (release) AddPendingRelease(session);
            return new DisconnectResult(false, false, DisconnectUnconfirmed);
        }

        // Any reply means the engine has already forgotten the session's connection; a refusal only says the close
        // itself waits for a statement that is still running.
        if (response is { RolledBack: true }) session.NoteConnectionEnded(rolledBack: true);
        ForgetConnection(session);
        if (response == null) return new DisconnectResult(false, false, DisconnectUnconfirmed);
        _diagnostics.Log(DiagnosticLevel.Info, "sql-connect", $"Disconnected (rolledBack={response.RolledBack}, ok={response.Ok}, release={release}).");
        return new DisconnectResult(response.Ok, response.RolledBack, response.Ok ? null : response.ErrorMessage);
    }

    /// <summary>
    /// Spec 043 (R2, contracts/ipc.md §1–§2): a restored tab's first connect in this page. The engine may still hold the session
    /// from before the reload (an open transaction and its locks), so it is disconnected first and the reply AWAITED — the
    /// engine applies a notification without waiting for an earlier request — and only then is the binding connected. An older
    /// engine without session.disconnect.v1 just reconnects.
    /// </summary>
    public Task<ConnectResult> ReattachAsync(SqlSessionState session, string? password, CancellationToken ct)
    {
        // One reattach per tab at a time: the status bar (after a reload on any page) and the editor page (showing the tab) may
        // both ask; a second SessionDisconnect sent after the first ConnectionChanged would drop the connection just made.
        lock (_reattachGate)
        {
            if (_reattaching.TryGetValue(session, out var running)) return running;
            var task = ReattachCoreAsync(session, password, ct);
            if (task.IsCompleted) return task;
            _reattaching[session] = task;
            _ = task.ContinueWith(_ => { lock (_reattachGate) _reattaching.Remove(session); }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return task;
        }
    }

    private readonly object _reattachGate = new();
    private readonly Dictionary<SqlSessionState, Task<ConnectResult>> _reattaching = new();

    private async Task<ConnectResult> ReattachCoreAsync(SqlSessionState session, string? password, CancellationToken ct)
    {
        if (session.Binding is not { } binding) return ConnectResult.Failed("This query tab has no connection to restore.");
        session.NeedsReattach = true;   // ConnectAsync releases the engine's stale session first
        int epoch = session.ConnectEpoch + 1;
        var version = binding.PersonalRowVersion;
        var result = await ConnectAsync(binding.ToTarget(password), session, ct).ConfigureAwait(false);
        if (!result.Ok && !result.PasswordRequired && !session.PasswordMissing && session.ConnectEpoch == epoch)
            result = await AfterRefusedReattachAsync(session, binding, version, password, result, ct).ConfigureAwait(false);
        if (result.Ok) session.NeedsReattach = false;
        return result;
    }

    // The engine applies a notification without waiting for an earlier request, so the disconnect is a request whose reply is
    // awaited before ConnectionChanged goes out. An older engine without session.disconnect.v1 just reconnects.
    private async Task DisconnectStaleAsync(SqlSessionState session, CancellationToken ct)
    {
        if (_bridge.State != BridgeState.Open || !_bridge.Advertises(CapabilitySessionDisconnect)) return;
        try
        {
            var response = await _bridge.SendAsync<SessionDisconnectRequest, SessionDisconnectResponse>(
                MessageTypes.SessionDisconnect, new SessionDisconnectRequest { SessionId = session.SessionId }, ct).ConfigureAwait(false);
            if (response is { RolledBack: true }) session.NoteConnectionEnded(rolledBack: true);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"Reattach: SessionDisconnect failed: {ex.GetType().Name}");
        }
    }

    /// <summary>
    /// Spec 043 (edge case "the engine is lost"): a run on this tab came back without a connection (the engine restarted and
    /// forgot the session, or the link was down). The tab shows disconnected and keeps its binding; its next run, or showing
    /// it when no password is needed, reconnects.
    /// </summary>
    public void MarkConnectionLost(SqlSessionState session)
    {
        if (!session.IsConnected) return;
        session.NoteConnectionEnded();
        session.IsConnected = false;
        session.NeedsReattach = session.Binding != null;
        session.ConnectionGeneration++;
        Changed(session);
    }

    private void ForgetConnection(SqlSessionState session)
    {
        session.NoteConnectionEnded();
        session.ConnectionGeneration++;
        session.IsConnected = false;
        session.Server = null;
        session.Database = null;
        session.Login = null;
        session.WindowsAuth = true;
        session.Kind = AkmlSql.Core.DatabaseKind.SqlServer;
        session.ServerVersionText = null;
        session.PgServerKey = null;
        session.TransactionState = AkmlSql.Core.TransactionState.None;
        session.SharedConnectionId = null;
        session.GrantLevel = null;
        session.RevokedText = null;
        Changed(session);
    }

    // ── Spec 041 (research R25–R28) — the database selector ─────────────────────────────────────────────

    public async Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListDatabasesForSessionAsync(CancellationToken ct)
    {
        if (!IsConnected || Server == null) return (false, Array.Empty<string>(), "Connect to a database server first.");
        // The same guard as connect, first — the engine lists under the session's identity. Spec 042: the PostgreSQL session was
        // judged by the PostgreSQL guard when it connected, and its server text (host:port) is not a SQL Server address.
        if (Kind != AkmlSql.Core.DatabaseKind.PostgreSql)
        {
            var (ok, error) = ValidateTarget(Server, Database ?? "master", WindowsAuth);
            if (!ok) return (false, Array.Empty<string>(), error);
        }
        if (_bridge.State != BridgeState.Open) return (false, Array.Empty<string>(), CannotReach);
        if (!CanChangeDatabase) return (false, Array.Empty<string>(), "Switching database needs a newer engine.");
        try
        {
            var response = await _bridge.SendAsync<ListDatabasesRequest, ListDatabasesResponse>(
                MessageTypes.ListDatabases, new ListDatabasesRequest { SessionId = SessionId }, ct).ConfigureAwait(false);
            if (response == null) return (false, Array.Empty<string>(), Say("The engine did not return a database list."));
            return response.Ok
                ? (true, response.Databases ?? new List<string>(), null)
                : (false, Array.Empty<string>(), string.IsNullOrEmpty(response.ErrorMessage) ? "Could not list databases." : response.ErrorMessage);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"ListDatabases (session) failed: {ex.Message}");
            return (false, Array.Empty<string>(), FailureText(ex));
        }
    }

    public async Task<(bool Ok, string? Error, bool ConnectionWasReset)> ChangeDatabaseAsync(string database, CancellationToken ct)
    {
        var session = _active;   // the database selector is the active tab's; the reply goes to that tab even after a switch
        if (!IsConnected || Server == null) return (false, "Connect to a database server first.", false);
        if (Kind == AkmlSql.Core.DatabaseKind.PostgreSql)
        {
            var name = (database ?? string.Empty).Trim();
            if (name.Length == 0) return (false, "Database is required.", false);
            if (!IsSafeIdentifier(name)) return (false, "Database name contains invalid characters.", false);
        }
        else
        {
            var (ok, error) = ValidateTarget(Server, database ?? string.Empty, WindowsAuth);
            if (!ok) return (false, error, false);
        }
        if (_bridge.State != BridgeState.Open) return (false, CannotReach, false);
        if (!CanChangeDatabase) return (false, "Switching database needs a newer engine.", false);
        try
        {
            var response = await _bridge.SendAsync<ChangeDatabaseRequest, ChangeDatabaseResponse>(
                MessageTypes.ChangeDatabase, new ChangeDatabaseRequest { SessionId = session.SessionId, DatabaseName = database!.Trim() }, ct).ConfigureAwait(false);
            if (response == null) return (false, Say("The engine did not answer."), false);
            if (!response.Ok) return (false, string.IsNullOrEmpty(response.ErrorMessage) ? "Could not switch database." : response.ErrorMessage, false);
            _diagnostics.Log(DiagnosticLevel.Info, "sql-connect", $"Switched to {response.DatabaseName}" + (response.ConnectionWasReset ? " (the connection was reopened)." : "."));
            // GR-7: a PostgreSQL switch is a new connection, as is a SQL Server one that had to be opened again.
            if (response.ConnectionWasReset) session.NoteNewConnection();
            int generation = session.ConnectionGeneration;
            ReportCurrentDatabase(session, string.IsNullOrEmpty(response.DatabaseName) ? database!.Trim() : response.DatabaseName);
            if (response.ConnectionWasReset && generation == session.ConnectionGeneration) Changed(session);   // the same database again
            // Spec 042 (FR-009): a PostgreSQL switch reconnects, and no transaction survives it.
            if (session.Kind == AkmlSql.Core.DatabaseKind.PostgreSql) ReportTransactionState(session, (AkmlSql.Core.TransactionState)response.TransactionState);
            return (true, null, response.ConnectionWasReset);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "sql-connect", $"ChangeDatabase failed: {ex.Message}");
            return (false, FailureText(ex), false);
        }
    }

    public void ReportCurrentDatabase(string? database) => ReportCurrentDatabase(_active, database);

    public void ReportCurrentDatabase(SqlSessionState session, string? database)
    {
        if (!session.IsConnected || string.IsNullOrEmpty(database)) return;
        if (string.Equals(session.Database, database, StringComparison.Ordinal)) return;
        session.Database = database;
        if (session.Binding != null) session.Binding.Database = database;   // a reload reconnects to where the script moved it
        NewTarget(session);
        Changed(session);
    }

    public Task SendDocumentAsync(string documentText, CancellationToken ct) => SendDocumentAsync(_active, documentText, ct);

    public async Task SendDocumentAsync(SqlSessionState session, string documentText, CancellationToken ct)
    {
        if (!session.IsConnected || _bridge.State != BridgeState.Open) return;
        try
        {
            await _bridge.SendNotificationAsync(
                MessageTypes.DocumentChanged,
                new DocumentChange
                {
                    SessionId = session.SessionId,
                    ChangeType = 0,
                    FullText = documentText ?? string.Empty,
                },
                ct).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort — a dropped DocumentChanged just means the next completion is stale.
        }
    }

    /// <summary>
    /// SECURITY (Phase 4): the SINGLE source of truth for the SQL-target guard, shared by
    /// <see cref="ConnectAsync"/>, <see cref="TestAsync"/> and <see cref="ListDatabasesAsync"/>.
    /// Enforces, in order: non-empty server/database, no connection-string metacharacters in the
    /// identifiers (<see cref="IsSafeIdentifier"/>), and the identity rule below. Pure/static (no
    /// bridge dependency) so every caller — and a unit test — gets identical behaviour. Returns
    /// (true, null) on pass; (false, message) on the first failure.
    ///
    /// <para>
    /// A remote SQL Server is allowed with SQL Server authentication: the engine forwards the login
    /// the user typed, so no identity of its own is at stake. Windows authentication, and any
    /// named-pipe/UNC address, stay limited to the engine's own machine, because both would sign in
    /// as the engine's service account. The engine enforces the same rule itself
    /// (<c>BridgeSqlTargetGuard</c>); this copy exists to explain the refusal before a round trip.
    /// </para>
    /// </summary>
    internal static (bool Ok, string? Error) ValidateTarget(string server, string database, bool windowsAuth)
    {
        if (string.IsNullOrWhiteSpace(server))
            return (false, "Server is required.");
        if (string.IsNullOrWhiteSpace(database))
            return (false, "Database is required.");

        // Reject connection-string metacharacters in the identifiers up front. The builder would
        // safely quote them anyway, but a ';' / quote / control char in a server or database name is
        // never legitimate — it can only be an attempt to inject extra keywords (e.g. flip Integrated
        // Security), so we refuse rather than silently quote it. (Passwords may legally contain ';'
        // and are left to the builder's quoting.)
        if (!IsSafeIdentifier(server))
            return (false, "Server name contains invalid characters.");
        if (!IsSafeIdentifier(database))
            return (false, "Database name contains invalid characters.");

        // Confused-deputy guard. With Windows authentication — or over a named pipe, which is SMB —
        // the engine signs in as ITSELF, so a browser-supplied remote host would let a hostile page
        // make the engine authenticate to a machine of its choosing (and leak NTLM credentials).
        // Those stay limited to the engine's own machine. A remote server with SQL Server
        // authentication uses only the login the user typed, so it is allowed.
        if (IsLoopbackServer(server))
            return (true, null);

        if (!IsRemoteTcpServer(server))
            return (false, "A remote SQL Server must be addressed over TCP: host, host\\instance or host,port. " +
                           "Named-pipe and UNC addresses would sign in as the engine's service account.");

        if (windowsAuth)
            return (false, "Windows authentication only works for a SQL Server on the engine's own machine (enter it as localhost). " +
                           "For a remote server, choose SQL Server authentication — the engine runs as a service and would sign in " +
                           "as that service account, not as you.");

        return (true, null);
    }

    /// <summary>
    /// True for a remote server reached over TCP — a bare host, <c>host\instance</c>,
    /// <c>host,port</c>, optionally with a <c>tcp:</c> prefix. False for UNC paths and the
    /// named-pipe / shared-memory / DAC protocol prefixes, which are not plain TCP.
    /// </summary>
    private static bool IsRemoteTcpServer(string server)
    {
        var s = (server ?? string.Empty).Trim();
        if (s.Length == 0 || s.StartsWith("\\\\")) return false;
        if (s.StartsWith("np:", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("lpc:", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("admin:", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    internal static string BuildConnectionString(string server, string database, bool windowsAuth, string? user, string? password,
        bool trustServerCertificate = false)
    {
        // Use DbConnectionStringBuilder (System.Data.Common, BCL — WASM-safe, unlike
        // Microsoft.Data.SqlClient) so each value is validated and properly quoted/escaped. This
        // prevents connection-string injection: a value containing ';', '=' or quotes is wrapped
        // rather than treated as a new keyword. Application Name aids diagnostics.
        //
        // Review WEB-02: the engine reaches a remote server over the network, where the bridge's TLS does not reach, so
        // the connection is always encrypted and the server's certificate is validated — unless the user ticked "Trust
        // server certificate" for this connection (a self-signed server they know). A SQL Server on the engine's own
        // machine (often a self-signed dev instance) keeps skipping validation: that hop never leaves the computer.
        bool loopback = IsLoopbackServer(server);
        var b = new System.Data.Common.DbConnectionStringBuilder
        {
            ["Server"] = server,
            ["Database"] = database,
            ["Encrypt"] = true,
            ["TrustServerCertificate"] = loopback || trustServerCertificate,
            ["Application Name"] = "AKML SQL Web",
            ["Connect Timeout"] = 15,
        };
        if (windowsAuth)
        {
            b["Integrated Security"] = true;
        }
        else
        {
            b["User ID"] = user ?? string.Empty;
            b["Password"] = password ?? string.Empty;
        }
        return b.ConnectionString;
    }

    /// <summary>
    /// SECURITY (spec 030): true only for a LOOPBACK SQL Server target. Strips an optional
    /// <c>tcp:</c> protocol prefix, the <c>\instance</c> suffix and the <c>,port</c> suffix, then
    /// matches the host against the loopback aliases. Rejects UNC (<c>\\</c>), named-pipe/other
    /// protocol prefixes, and any non-loopback host. This is the confused-deputy/SSRF guard for the
    /// localhost-scoped build; a LAN deployment must replace it with a configured allow-list.
    /// </summary>
    internal static bool IsLoopbackServer(string server)
    {
        var s = (server ?? string.Empty).Trim();
        if (s.Length == 0) return false;
        if (s.StartsWith("\\\\")) return false; // UNC path → not a loopback TCP host
        if (s.StartsWith("np:", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("lpc:", StringComparison.OrdinalIgnoreCase)
            || s.StartsWith("admin:", StringComparison.OrdinalIgnoreCase))
            return false; // non-TCP / DAC protocol prefixes
        if (s.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase)) s = s.Substring(4).Trim();

        var host = s;
        int slash = host.IndexOf('\\'); if (slash >= 0) host = host.Substring(0, slash); // drop \instance
        int comma = host.IndexOf(','); if (comma >= 0) host = host.Substring(0, comma);   // drop ,port
        host = host.Trim().Trim('[', ']').ToLowerInvariant();

        // Named local aliases — EXACT match only. A substring test like host.StartsWith("127.")
        // is a loopback-guard bypass: "127.0.0.1.attacker.com" begins with "127." yet is a
        // DNS-resolvable REMOTE host, so the engine would connect (under its own Windows identity)
        // to the attacker and leak NTLM credentials. "(localdb)" is a local instance moniker, not a
        // network host, so it is safe to allow exactly.
        if (host is "localhost" or "." or "(local)" or "(localdb)")
            return true;

        // IP literals — accept ONLY true loopback: 127.0.0.0/8 and ::1. IPAddress.IsLoopback
        // covers the whole 127/8 block and IPv6 ::1; IPAddress.TryParse fails for any FQDN, so a
        // hostname like "127.0.0.1.attacker.com" falls through to false here.
        return System.Net.IPAddress.TryParse(host, out var addr) && System.Net.IPAddress.IsLoopback(addr);
    }

    /// <summary>
    /// True when an identifier (server / database) is free of connection-string metacharacters and
    /// control characters. Server/database names never legitimately contain ';', '=', quotes or
    /// control chars, so their presence is treated as an injection attempt.
    /// </summary>
    private static bool IsSafeIdentifier(string value)
    {
        foreach (var ch in value)
        {
            if (ch == ';' || ch == '=' || ch == '"' || ch == '\'' || char.IsControl(ch))
                return false;
        }
        return true;
    }
}
