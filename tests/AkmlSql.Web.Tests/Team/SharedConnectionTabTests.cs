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

        /// <summary>Requests and notifications in the order they were sent.</summary>
        public List<(int Type, object Message)> Log { get; } = new();

        public ChangeDatabaseResponse ChangeReply { get; set; } = new() { Ok = true, DatabaseName = "SalesArchive" };

        public IEnumerable<T> Sent<T>() => Log.Select(e => e.Message).OfType<T>();

        public Task<HandshakeResponse> ConnectAsync(EngineConnection c, string? b, string? p, CancellationToken ct) => Task.FromResult(new HandshakeResponse());

        public Task<TResponse> SendAsync<TRequest, TResponse>(int type, TRequest request, CancellationToken ct) where TRequest : class where TResponse : class
        {
            Log.Add((type, request));
            object reply = type switch
            {
                MessageTypes.TestSqlConnection => new TestSqlConnectionResponse { Ok = true, ServerVersion = "16.0" },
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
        await new EditorSessionStore(_db).FlushAsync();   // what the page does on dispose
        await Task.Delay(700);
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
