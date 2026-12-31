using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Review of PR #262 (R04): the engine gives the stored password of a shared connection to no other session, so the browser
/// must never count on that copy. A new query tab opened from a tab on a shared connection, a tab restored after a reload and
/// the database selector all name the shared connection (or the tab's own session) to the engine, which applies the grant,
/// its level and the allowed databases again; nothing is sent that would make the engine fall back to a typed connection.
/// </summary>
public sealed class SharedConnectionTabTests
{
    private sealed class RecordingBridge : IEngineBridge
    {
        public BridgeState State => BridgeState.Open;
        public string? ConnectedUrl => "ws://127.0.0.1:47291/";
        public string[] EngineCapabilities { get; } =
        {
            SqlConnectionService.CapabilitySessionDisconnect, SqlConnectionService.CapabilitySessionCopy,
            SqlConnectionService.CapabilitySessionCopyV2, SqlConnectionService.CapabilitySessionDatabase,
        };
        public string? EngineVersion => null;
        public event Action<BridgeState>? StateChanged { add { } remove { } }
        public event Action<DateTimeOffset?>? RetryScheduled { add { } remove { } }
        public event Action<TlsFingerprintMismatch>? FingerprintMismatchDetected { add { } remove { } }

        /// <summary>The engine's answer to a test; null for a connection that opens.</summary>
        public Func<TestSqlConnectionRequest, TestSqlConnectionResponse?>? Test { get; set; }

        /// <summary>Requests and notifications in the order they were sent.</summary>
        public List<(int Type, object Message)> Log { get; } = new();

        public ChangeDatabaseResponse ChangeReply { get; set; } = new() { Ok = true, DatabaseName = "SalesArchive" };

        /// <summary>What happens while the engine tries a connection.</summary>
        public Action? WhileTesting { get; set; }

        public IEnumerable<T> Sent<T>() => Log.Select(e => e.Message).OfType<T>();

        public Task<HandshakeResponse> ConnectAsync(EngineConnection c, string? b, string? p, CancellationToken ct) => Task.FromResult(new HandshakeResponse());

        public Task<TResponse> SendAsync<TRequest, TResponse>(int type, TRequest request, CancellationToken ct) where TRequest : class where TResponse : class
        {
            Log.Add((type, request));
            if (type == MessageTypes.TestSqlConnection) WhileTesting?.Invoke();
            object reply = type switch
            {
                MessageTypes.TestSqlConnection => Test?.Invoke((TestSqlConnectionRequest)(object)request) ?? new TestSqlConnectionResponse { Ok = true, ServerVersion = "16.0" },
                MessageTypes.SessionDisconnect => new SessionDisconnectResponse { Ok = true },
                MessageTypes.ListDatabases => new ListDatabasesResponse { Ok = true, Databases = new List<string> { "Sales", "SalesArchive" } },
                MessageTypes.ChangeDatabase => ChangeReply,
                _ => throw new InvalidOperationException($"Unexpected request {type}"),
            };
            return Task.FromResult((TResponse)reply);
        }

        public Task SendNotificationAsync<TPayload>(int type, TPayload payload, CancellationToken ct) where TPayload : class
        {
            Log.Add((type, payload));
            return Task.CompletedTask;
        }

        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => default;
    }

    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly RecordingBridge _bridge = new();
    private readonly FakeTeamConnections _team = new();

    public SharedConnectionTabTests() =>
        _team.SharedList.Add(new SharedConnectionSummaryDto
        {
            Id = "s1", Name = "Sales (prod)", Kind = ConnectionKinds.SqlServer, Server = "sql01", DefaultDatabase = "Sales",
            AllowedDatabases = new[] { "Sales", "SalesArchive" }, Level = GrantLevels.Read,
        });

    private (QueryTabs Tabs, SqlConnectionService Sql) Open()
    {
        var sql = new SqlConnectionService(_bridge, new FakeDiagnosticsRingBuffer(), _team);
        return (new QueryTabs(new EditorSessionStore(_db), sql, new FakeDialogService(), new FakeNotificationService(), new NoDownloads(), team: _team), sql);
    }

    // What the Connect to database dialog builds for a "Shared with you" row: the id, the database, no credentials.
    private static ConnectionTarget Shared(string database = "Sales") =>
        new(DatabaseKind.SqlServer, "sql01", database, WindowsAuth: false, SavedConnectionId: "shared-s1", SharedConnectionId: "s1");

    private void AssertNamesOnlyTheSharedConnection(SqlSessionState session, string database)
    {
        var test = Assert.Single(_bridge.Sent<TestSqlConnectionRequest>());
        var connect = Assert.Single(_bridge.Sent<ConnectionInfo>());
        Assert.Equal(("s1", (string?)null, (string?)null), (test.SharedConnectionId, test.PersonalConnectionId, test.CopyPasswordFromSessionId));
        Assert.Equal(("s1", (string?)null, (string?)null), (connect.SharedConnectionId, connect.PersonalConnectionId, connect.CopyPasswordFromSessionId));
        Assert.Equal((session.SessionId, database), (connect.SessionId, connect.DatabaseName));
        // Only the database chosen: no server, no login, no password. The engine builds the rest from what is stored.
        Assert.Equal("Initial Catalog=" + database, test.ConnectionString);
        Assert.Equal("Initial Catalog=" + database, connect.ConnectionString);
    }

    // UI test 2026-12-29, CN-1: whoever asks, a tab's connection stays while its query runs; its rows belong to that server.
    [Fact]
    public async Task A_tab_that_runs_a_query_keeps_its_connection()
    {
        _team.SharedList.Add(new SharedConnectionSummaryDto { Id = "s2", Name = "Sales (test)", Kind = ConnectionKinds.SqlServer, Server = "sql02", DefaultDatabase = "Sales" });
        var (tabs, sql) = Open();
        await tabs.LoadAsync();
        var session = tabs.Active!.Session;
        Assert.True((await sql.ConnectAsync(Shared(), session, CancellationToken.None)).Ok);
        _bridge.Log.Clear();
        var other = Shared() with { Server = "sql02", SavedConnectionId = "shared-s2", SharedConnectionId = "s2" };

        session.IsBusy = true;
        var refused = await sql.ConnectAsync(other, session, CancellationToken.None);

        Assert.Equal((false, SqlConnectionService.BusyTabText), (refused.Ok, refused.Error));
        Assert.Empty(_bridge.Log);

        // The query starts while the engine still tries the other connection.
        session.IsBusy = false;
        _bridge.WhileTesting = () => session.IsBusy = true;
        refused = await sql.ConnectAsync(other, session, CancellationToken.None);

        Assert.Equal((false, SqlConnectionService.BusyTabText), (refused.Ok, refused.Error));
        Assert.Empty(_bridge.Sent<ConnectionInfo>());
        Assert.Equal(("s1", "sql01", true), (session.SharedConnectionId, session.Server, session.IsConnected));
    }

    // ── UI test 2026-12-29, CN-6: a tab whose connection is no longer the user's stops trying and says so ──────────────────

    private static readonly TestSqlConnectionResponse NotGranted = new() { Ok = false, ErrorMessage = "This shared connection is not available to you." };

    private async Task<SqlSessionState> RestoredAsync(SqlConnectionService sql, QueryTabs tabs, ConnectionTarget target)
    {
        await tabs.LoadAsync();
        var session = tabs.Active!.Session;
        session.Restore(ConnectionBinding.FromTarget(target, target.SavedConnectionId));
        _bridge.Log.Clear();
        return session;
    }

    [Fact]
    public async Task A_restored_tab_whose_shared_connection_was_taken_away_stops_reconnecting_and_says_why()
    {
        var (tabs, sql) = Open();
        var session = await RestoredAsync(sql, tabs, Shared());
        _bridge.Test = _ => NotGranted;
        _team.WhileRefreshing = _team.SharedList.Clear;

        var result = await sql.ReattachAsync(session, null, CancellationToken.None);

        Assert.False(result.Ok);
        // The next run opens the Connect to database dialog instead of asking the engine again.
        Assert.Equal((false, false), (session.IsConnected, session.NeedsReattach));
        Assert.Equal("The shared connection this tab used is no longer available to you.", session.RevokedText);
        Assert.Equal("s1", session.Binding!.SharedConnectionId);   // the dialog reads from it what the tab was on
    }

    [Fact]
    public async Task A_restored_tab_on_a_database_its_connection_no_longer_allows_says_so()
    {
        var (tabs, sql) = Open();
        var session = await RestoredAsync(sql, tabs, Shared("Payroll"));
        _bridge.Test = _ => new() { Ok = false, ErrorMessage = "Sales (prod) is limited to Sales, SalesArchive; Payroll is not one of them." };

        await sql.ReattachAsync(session, null, CancellationToken.None);

        Assert.False(session.NeedsReattach);
        Assert.Equal("Sales (prod) no longer allows Payroll.", session.RevokedText);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_shared_connection_that_only_fails_is_tried_again_and_named_as_the_user_knows_it(bool listUnread)
    {
        var (tabs, sql) = Open();
        var session = await RestoredAsync(sql, tabs, Shared("sales"));   // SQL Server names a database in any case
        _bridge.Test = _ => new() { Ok = false, ErrorMessage = "The server was not found." };
        _team.RefreshFails = listUnread;

        var result = await sql.ReattachAsync(session, null, CancellationToken.None);

        Assert.Equal((false, "The server was not found."), (result.Ok, result.Error));
        Assert.Equal(listUnread ? null : "Sales (prod)", result.ConnectionName);
        Assert.Equal((true, (string?)null), (session.NeedsReattach, session.RevokedText));
    }

    [Fact]
    public async Task A_connect_the_user_made_meanwhile_is_not_undone_by_a_refused_reconnect()
    {
        var (tabs, sql) = Open();
        var session = await RestoredAsync(sql, tabs, Shared());
        _team.SharedList.Add(new SharedConnectionSummaryDto { Id = "s2", Name = "Other", Kind = ConnectionKinds.SqlServer, Server = "sql02", DefaultDatabase = "Sales" });
        _bridge.Test = r => r.SharedConnectionId == "s1" ? NotGranted : null;
        Task<ConnectResult>? other = null;
        _team.WhileRefreshing = () =>
        {
            _team.SharedList.RemoveAll(s => s.Id == "s1");
            other ??= sql.ConnectAsync(Shared() with { Server = "sql02", SavedConnectionId = "shared-s2", SharedConnectionId = "s2" }, session, CancellationToken.None);
        };

        await sql.ReattachAsync(session, null, CancellationToken.None);

        Assert.True((await other!).Ok);
        Assert.Equal((true, "s2", (string?)null), (session.IsConnected, session.SharedConnectionId, session.RevokedText));
    }

    // ── UI test 2026-12-29, CN-3: a changed connection of one's own ─────────────────────────────────────────────────────

    private const string Conflict = "Someone else changed this connection. Reload it and try again.";

    private PersonalConnectionDto Own(int version, string server = "devbox", bool remembered = true)
    {
        _team.CanAddPersonal = true;
        var row = new PersonalConnectionDto
        {
            Id = "p1", Name = "My dev box", Kind = ConnectionKinds.SqlServer, Server = server, Database = "Scratch", Login = "me",
            HasRememberedPassword = remembered, RowVersion = version,
        };
        _team.PersonalList.Clear();
        _team.PersonalList.Add(row);
        // The engine's rule: the version of the definition the browser shows must be the stored one, and a password must be there.
        _bridge.Test = r => r.PersonalRowVersion != _team.PersonalList.FirstOrDefault()?.RowVersion ? new() { Ok = false, ErrorMessage = Conflict }
            : !_team.PersonalList[0].HasRememberedPassword && r.CopyPasswordFromSessionId == null
                ? new() { Ok = false, ErrorMessage = "The server needs the password for this login.", ErrorCode = DialectErrors.PasswordRequired } : null;
        return row;
    }

    private static ConnectionTarget Target(PersonalConnectionDto row) => ConnectionBinding.FromSaved(TeamSavedSqlConnectionStore.FromPersonal(row)).ToTarget();

    [Fact]
    public async Task A_renamed_connection_of_ones_own_reconnects_its_tabs()
    {
        var (tabs, sql) = Open();
        var session = await RestoredAsync(sql, tabs, Target(Own(1)));
        Own(2).Name = "Renamed";

        var result = await sql.ReattachAsync(session, null, CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.True(session.IsConnected);
        Assert.Equal(2, session.Binding!.PersonalRowVersion);
        Assert.Equal(new long?[] { 1, 2 }, _bridge.Sent<TestSqlConnectionRequest>().Select(r => r.PersonalRowVersion));
    }

    [Fact]
    public async Task Saving_a_connection_of_ones_own_reaches_its_open_tabs_at_once()
    {
        var (tabs, sql) = Open();
        await tabs.LoadAsync();
        var first = tabs.Active!;
        Assert.True((await sql.ConnectAsync(Target(Own(1)), first.Session, CancellationToken.None)).Ok);
        Own(2);
        _team.RaiseChanged();
        _bridge.Log.Clear();

        Assert.Equal(2, first.Session.Binding!.PersonalRowVersion);
        var second = (await tabs.NewAsync(first))!.Session;
        Assert.True((await sql.ReattachAsync(second, null, CancellationToken.None)).Ok);
        Assert.Equal(2, Assert.Single(_bridge.Sent<TestSqlConnectionRequest>()).PersonalRowVersion);
        foreach (var tab in tabs.Tabs) await StoredAsync(tab, "ersonalRowVersion\":2");
        var (reloaded, _) = Open();
        await reloaded.LoadAsync();
        Assert.All(reloaded.Tabs, t => Assert.Equal(2, t.Session.Binding!.PersonalRowVersion));   // and their stored records
    }

    [Fact]
    public async Task A_forgotten_password_makes_the_tab_ask_for_it()
    {
        var (tabs, sql) = Open();
        var session = await RestoredAsync(sql, tabs, Target(Own(1)));
        Own(2, remembered: false);

        var result = await sql.ReattachAsync(session, null, CancellationToken.None);

        Assert.True(result.PasswordRequired);
        Assert.Equal((true, false, true), (session.PasswordMissing, session.CanReconnectAlone, session.NeedsReattach));
        Assert.False(session.Binding!.RememberPassword);
    }

    [Theory]
    [InlineData("server", "My dev box was changed.")]
    [InlineData("removed", "The connection this tab used was removed.")]
    [InlineData("permission", "You no longer have permission to use your own connections.")]
    public async Task A_connection_of_ones_own_that_is_another_one_now_is_never_opened_by_itself(string change, string text)
    {
        var (tabs, sql) = Open();
        var session = await RestoredAsync(sql, tabs, Target(Own(1)));
        if (change == "server") Own(2, "otherbox");
        else if (change == "removed") _team.PersonalList.Clear();
        else { _team.CanAddPersonal = false; _bridge.Test = _ => new() { Ok = false, ErrorMessage = "You don't have permission to add your own connections. Ask an administrator." }; }

        await sql.ReattachAsync(session, null, CancellationToken.None);

        Assert.Single(_bridge.Sent<TestSqlConnectionRequest>());
        Assert.Equal((false, false, text), (session.IsConnected, session.NeedsReattach, session.RevokedText));
        Assert.Equal(1, session.Binding!.PersonalRowVersion);
    }

    // UI test 2026-12-29, CN-12: New query takes the password from the open tab in the test too, not only in the connect after it.
    [Fact]
    public async Task A_new_tab_on_a_connection_of_ones_own_takes_the_open_tabs_password()
    {
        var (tabs, sql) = Open();
        await tabs.LoadAsync();
        var first = tabs.Active!;
        var row = Own(1, remembered: false);
        var engine = _bridge.Test;
        _bridge.Test = null;
        Assert.True((await sql.ConnectAsync(Target(row) with { Password = "typed" }, first.Session, CancellationToken.None)).Ok);
        _bridge.Test = engine;
        _bridge.Log.Clear();
        var second = (await tabs.NewAsync(first))!.Session;

        var result = await sql.ReattachAsync(second, null, CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(first.Session.SessionId, Assert.Single(_bridge.Sent<TestSqlConnectionRequest>()).CopyPasswordFromSessionId);
        Assert.Equal(first.Session.SessionId, Assert.Single(_bridge.Sent<ConnectionInfo>()).CopyPasswordFromSessionId);
        Assert.False(second.PasswordMissing);
    }

    // UI test 2026-12-29, CN-5: the message stays while it matters: "Connect again to use it." goes once every tab did.
    [Fact]
    public async Task The_message_about_a_lost_connection_goes_when_its_tabs_are_connected_again()
    {
        const string text = "An administrator changed Sales (prod). Connect again to use it.";
        var notes = new NotificationService();
        var sql = new SqlConnectionService(_bridge, new FakeDiagnosticsRingBuffer(), _team);
        var tabs = new QueryTabs(new EditorSessionStore(_db), sql, new FakeDialogService(), notes, new NoDownloads(), team: _team);
        await tabs.LoadAsync();
        var first = tabs.Active!.Session;
        Assert.True((await sql.ConnectAsync(Shared(), first, CancellationToken.None)).Ok);
        var second = (await tabs.NewAsync(tabs.Active))!.Session;
        Assert.True((await sql.ReattachAsync(second, null, CancellationToken.None)).Ok);

        _team.RaiseRevoked(text, first.SessionId, second.SessionId);
        Assert.Equal(text, Assert.Single(notes.Visible).Text);

        Assert.True((await sql.ConnectAsync(Shared(), first, CancellationToken.None)).Ok);
        Assert.Single(notes.Visible);
        Assert.True((await sql.ConnectAsync(Shared(), second, CancellationToken.None)).Ok);
        Assert.Empty(notes.Visible);
    }

    /// <summary>The tab's record is written after a pause; a fixed wait was too short on a busy computer.</summary>
    private async Task StoredAsync(QueryTab tab, string text)
    {
        for (int i = 0; i < 200; i++)
        {
            if ((await _db.GetAsync(StoreNames.EditorTabs, EditorSessionStore.TabKey(tab.Id)))?.Contains(text) == true) return;
            await Task.Delay(50);
        }
        Assert.Fail("The tab was not stored.");
    }

    [Fact]
    public async Task A_new_tab_opened_from_a_tab_on_a_shared_connection_connects_by_the_connections_id()
    {
        var (tabs, sql) = Open();
        await tabs.LoadAsync();
        var first = tabs.Active!;
        Assert.True((await sql.ConnectAsync(Shared(), first.Session, CancellationToken.None)).Ok);
        Assert.Equal(("s1", GrantLevels.Read), (first.Session.SharedConnectionId, first.Session.GrantLevel));
        _bridge.Log.Clear();

        var second = (await tabs.NewAsync(first))!;

        Assert.Equal("s1", second.Session.Binding!.SharedConnectionId);
        Assert.Null(second.Session.CopyPasswordFrom);   // that tab has no password to give
        Assert.True(second.Session.NeedsReattach && second.Session.CanReconnectAlone);   // so the editor connects it when it is shown

        Assert.True((await sql.ReattachAsync(second.Session, null, CancellationToken.None)).Ok);

        AssertNamesOnlyTheSharedConnection(second.Session, "Sales");
        Assert.Equal(("s1", GrantLevels.Read), (second.Session.SharedConnectionId, second.Session.GrantLevel));
    }

    [Fact]
    public async Task A_new_tab_opened_from_a_tab_on_the_users_own_connection_still_names_it_for_the_password()
    {
        var (tabs, sql) = Open();
        await tabs.LoadAsync();
        var first = tabs.Active!;
        var own = new ConnectionTarget(DatabaseKind.SqlServer, "db1.example.com", "Scratch", WindowsAuth: false, User: "me", Password: "typed");
        Assert.True((await sql.ConnectAsync(own, first.Session, CancellationToken.None)).Ok);

        var second = (await tabs.NewAsync(first))!;

        Assert.Equal(first.Session.SessionId, second.Session.CopyPasswordFrom);
    }

    [Fact]
    public async Task A_restored_tab_on_a_shared_connection_connects_by_the_connections_id_again()
    {
        var (tabs, sql) = Open();
        await tabs.LoadAsync();
        var first = tabs.Active!;
        Assert.True((await sql.ConnectAsync(Shared("SalesArchive"), first.Session, CancellationToken.None)).Ok);
        await tabs.PersistAsync(first);
        await StoredAsync(first, "SalesArchive");
        _bridge.Log.Clear();

        var (reloaded, reloadedSql) = Open();
        await reloaded.LoadAsync();
        var restored = Assert.Single(reloaded.Tabs).Session;

        // The tab's stored record carries the shared connection, and no credential (there is none in the browser).
        Assert.Equal(("s1", "SalesArchive", (string?)null), (restored.Binding!.SharedConnectionId, restored.Binding.Database, restored.Binding.Login));
        Assert.True(restored.NeedsReattach && restored.CanReconnectAlone);

        Assert.True((await reloadedSql.ReattachAsync(restored, null, CancellationToken.None)).Ok);

        AssertNamesOnlyTheSharedConnection(restored, "SalesArchive");
    }

    [Fact]
    public async Task The_database_selector_of_a_tab_on_a_shared_connection_asks_the_engine_by_the_tabs_session()
    {
        var (tabs, sql) = Open();
        await tabs.LoadAsync();
        var tab = tabs.Active!;
        Assert.True((await sql.ConnectAsync(Shared(), tab.Session, CancellationToken.None)).Ok);
        _bridge.Log.Clear();

        var listed = await sql.ListDatabasesForSessionAsync(CancellationToken.None);
        var switched = await sql.ChangeDatabaseAsync("SalesArchive", CancellationToken.None);

        Assert.True(listed.Ok && switched.Ok, listed.Error ?? switched.Error);
        var list = Assert.Single(_bridge.Sent<ListDatabasesRequest>());
        Assert.Equal((tab.Session.SessionId, string.Empty, (string?)null), (list.SessionId, list.ConnectionString ?? string.Empty, list.CopyPasswordFromSessionId));
        var change = Assert.Single(_bridge.Sent<ChangeDatabaseRequest>());
        Assert.Equal((tab.Session.SessionId, "SalesArchive"), (change.SessionId, change.DatabaseName));
        // The session stays the engine's shared one: no new connect, typed or copied, that would lose the grant.
        Assert.DoesNotContain(_bridge.Log, e => e.Type is MessageTypes.ConnectionChanged or MessageTypes.TestSqlConnection);
        Assert.Equal(("SalesArchive", "s1"), (tab.Session.Database, tab.Session.SharedConnectionId));
    }

    [Fact]
    public async Task A_database_the_shared_connection_does_not_allow_is_the_engines_refusal_and_the_tab_stays_where_it_was()
    {
        var (tabs, sql) = Open();
        await tabs.LoadAsync();
        var tab = tabs.Active!;
        Assert.True((await sql.ConnectAsync(Shared(), tab.Session, CancellationToken.None)).Ok);
        _bridge.ChangeReply = new ChangeDatabaseResponse { Ok = false, ErrorMessage = "Sales (prod) is limited to Sales, SalesArchive; HR is not one of them." };

        var switched = await sql.ChangeDatabaseAsync("HR", CancellationToken.None);

        Assert.Equal((false, "Sales (prod) is limited to Sales, SalesArchive; HR is not one of them."), (switched.Ok, switched.Error));
        Assert.Equal(("Sales", true), (tab.Session.Database, tab.Session.IsConnected));
    }

    [Fact]
    public void The_binding_of_a_shared_connection_offers_its_password_to_no_other_connection()
    {
        var shared = ConnectionBinding.FromTarget(Shared(), "shared-s1");
        // The Connect dialog's form on the same server: the binding of a shared connection holds no login, and neither does this.
        var sameServer = new ConnectionTarget(DatabaseKind.SqlServer, "sql01", "HR", WindowsAuth: false);
        var own = ConnectionBinding.FromTarget(sameServer, null);

        Assert.True(own.CopiesPasswordTo(sameServer));       // the spec 043 copy, for the user's own connection
        Assert.False(shared.CopiesPasswordTo(sameServer));
        Assert.False(shared.CopiesPasswordTo(Shared("SalesArchive")));
    }
}
