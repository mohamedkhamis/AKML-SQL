using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Connections;

/// <summary>
/// Spec 048 (T115, ipc-team.md §4.5, authorization.md §7): the four connection requests of a signed-in user, through the real
/// router. A connect to a shared connection stamps the session and ignores the browser's string; a refused one leaves the
/// session disconnected. A test says why a connection is refused, and gives an administrator <c>LoginCanWrite</c>. The
/// database list and switch keep to the allowed databases, and so does the statement check (<c>USE</c>, three-part names).
/// Personal connections need <c>connections.personal</c>, take the remembered password from the Team vault, and never another
/// user's tab password.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamConnectionFlowTests : IDisposable
{
    private const string Secret = "Shared-Password-7d1f";

    private readonly TeamEngineHarness _h = new();
    private readonly string _sales;

    public TeamConnectionFlowTests()
    {
        var dto = SharedConnectionStoreTests.Sales();
        dto.Server = "nowhere.invalid";   // the background schema load fails at once
        _sales = Connections.Shared.Create(dto, Secret).Connection!.Id;
        Connections.Shared.SetGrants(_sales, new[]
        {
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Level = GrantLevels.Read },
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = TeamStore.OwnerUserId, Level = GrantLevels.Full },
        });
        Connections.Resolver.Probe = (_, _, _, _) => Task.FromResult(new ConnectionProbe("SQL Server 16.0", false));
        Connections.Resolver.ListDatabases = (_, _, _) => Task.FromResult(new List<string> { "Sales", "SalesArchive", "HR", "master" });
    }

    public void Dispose() => _h.Dispose();

    private TeamConnections Connections => _h.Team.Connections;

    private SessionState? Session(string id) => _h.Engine.Context.Sessions.AllSessionsForEngine().FirstOrDefault(s => s.SessionId == id);

    private void Connect(TeamPrincipal principal, ConnectionInfo info) =>
        _h.SendRaw(principal, MessageTypes.ConnectionChanged, info);

    private ConnectionInfo SharedConnect(string sessionId, string? database = null) => new()
    {
        SessionId = sessionId, SharedConnectionId = _sales, DatabaseName = database ?? string.Empty,
        ConnectionString = "Server=evil.example;User ID=sa;Password=guess",
    };

    [Fact]
    public void A_shared_connect_stamps_the_session_and_ignores_the_browser_string()
    {
        var (anaId, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);

        Connect(ana, SharedConnect("tab-1"));

        var session = Session("tab-1")!;
        Assert.True(session.IsConnected);
        Assert.Equal(anaId, session.OwnerUserId);
        Assert.Equal((_sales, GrantLevels.Read, "Sales (prod)"), (session.SharedConnectionId, session.GrantLevel, session.SharedConnectionName));
        var b = new SqlConnectionStringBuilder(session.ConnectionString);
        Assert.Equal(("nowhere.invalid", "reporting", "Sales"), (b.DataSource, b.UserID, b.InitialCatalog));
        Assert.DoesNotContain("evil", session.ConnectionString, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_refused_connect_leaves_the_session_disconnected()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);
        Connect(ana, SharedConnect("tab-1"));
        Assert.True(Session("tab-1")!.IsConnected);

        Connect(ana, SharedConnect("tab-1", database: "HR"));

        Assert.False(Session("tab-1")!.IsConnected);
        Assert.Equal(string.Empty, Session("tab-1")!.ConnectionString);
    }

    [Fact]
    public void A_test_of_a_connection_not_granted_says_why()
    {
        var (_, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);

        var reply = _h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(dev, MessageTypes.TestSqlConnection,
            new TestSqlConnectionRequest { SharedConnectionId = _sales })!;

        Assert.False(reply.Ok);
        Assert.Equal(ConnectionTexts.NotGranted, reply.ErrorMessage);
    }

    [Fact]
    public void An_administrator_test_reports_whether_the_login_can_write_and_a_user_test_does_not()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);
        var checkedWrites = new List<bool>();
        Connections.Resolver.Probe = (_, _, checkWrites, _) =>
        {
            checkedWrites.Add(checkWrites);
            return Task.FromResult(new ConnectionProbe("SQL Server 16.0", checkWrites ? false : null));
        };

        var admin = _h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(_h.OwnerSession, MessageTypes.TestSqlConnection,
            new TestSqlConnectionRequest { SharedConnectionId = _sales })!;
        var user = _h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(ana, MessageTypes.TestSqlConnection,
            new TestSqlConnectionRequest { SharedConnectionId = _sales })!;

        Assert.True(admin.Ok, admin.ErrorMessage);
        Assert.False(admin.LoginCanWrite);
        Assert.True(user.Ok, user.ErrorMessage);
        Assert.Null(user.LoginCanWrite);
        // Code review of PR #262 (second round): the user's Test does not run the write check whose answer it never shows.
        Assert.Equal(new[] { true, false }, checkedWrites);
    }

    [Fact]
    public void The_database_list_of_a_shared_connection_holds_only_its_allowed_databases()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);

        var bySharedId = _h.Send<ListDatabasesRequest, ListDatabasesResponse>(ana, MessageTypes.ListDatabases,
            new ListDatabasesRequest { SharedConnectionId = _sales })!;
        Connect(ana, SharedConnect("tab-1"));
        var bySession = _h.Send<ListDatabasesRequest, ListDatabasesResponse>(ana, MessageTypes.ListDatabases,
            new ListDatabasesRequest { SessionId = "tab-1" })!;

        Assert.Equal(new[] { "Sales", "SalesArchive" }, bySharedId.Databases);
        Assert.Equal(new[] { "Sales", "SalesArchive" }, bySession.Databases);
    }

    [Fact]
    public void A_switch_to_a_database_outside_the_list_is_refused()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);
        Connect(ana, SharedConnect("tab-1"));

        var reply = _h.Send<ChangeDatabaseRequest, ChangeDatabaseResponse>(ana, MessageTypes.ChangeDatabase,
            new ChangeDatabaseRequest { SessionId = "tab-1", DatabaseName = "HR" })!;

        Assert.False(reply.Ok);
        Assert.Equal("Sales (prod) is limited to Sales, SalesArchive; HR is not one of them.", reply.ErrorMessage);
    }

    [Fact]
    public void A_session_still_on_a_removed_database_cannot_run_a_statement()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);
        Connect(ana, SharedConnect("tab-1"));
        Session("tab-1")!.DatabaseName = "Removed";
        var result = Run(ana, "tab-1", "SELECT 1;");
        Assert.True(StatementRefusalTexts.IsRefusal(result));
        Assert.Contains("Removed", Assert.Single(result.MessageDetails, m => m.Kind == ExecuteMessageKind.Error).Text);
    }

    [Fact]
    public void Use_of_an_unlisted_database_and_a_three_part_name_into_one_are_refused_before_anything_runs()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);
        Connect(ana, SharedConnect("tab-1"));

        var use = Run(ana, "tab-1", "USE HR;");
        var threePart = Run(ana, "tab-1", "SELECT * FROM HR.dbo.Salaries;");
        var allowed = Run(ana, "tab-1", "SELECT * FROM SalesArchive.dbo.Orders;");

        Assert.Equal("Line 1: USE HR — Sales (prod) is limited to Sales, SalesArchive. Nothing in the script was run.",
            Assert.Single(use.MessageDetails, m => m.Kind == ExecuteMessageKind.Error).Text);
        // Live QA cycle 2 (M3): a three-part name outside the list names the database it reaches.
        Assert.Equal("Line 1: SELECT reaches the database HR — Sales (prod) is limited to Sales, SalesArchive. Nothing in the script was run.",
            Assert.Single(threePart.MessageDetails, m => m.Kind == ExecuteMessageKind.Error).Text);
        Assert.False(StatementRefusalTexts.IsRefusal(allowed));
    }

    /// <summary>UI test 2026-12-29, AD-19: a refusal is recorded under the connection's name, as a run is, so an auditor's filter by
    /// that name finds both. It was recorded under the connection's internal id.</summary>
    [Fact]
    public void A_refusal_and_a_run_are_audited_under_the_same_connection()
    {
        var audit = new TeamTestKit.CapturingAuditLog();
        _h.Team.Audit = audit;
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);
        Connect(ana, SharedConnect("tab-1"));

        Run(ana, "tab-1", "SELECT 1;");
        Run(ana, "tab-1", "DELETE FROM dbo.T;");
        var run = Assert.Single(audit.Of(AuditEvents.StatementRun));
        var refused = Assert.Single(audit.Of(AuditEvents.StatementRefused));
        Assert.Equal("Sales (prod)", refused.ConnectionName);
        Assert.Equal((run.ConnectionName, run.Server, run.Database), (refused.ConnectionName, refused.Server, refused.Database));
    }

    private ExecuteQueryResult Run(TeamPrincipal principal, string sessionId, string sql) =>
        _h.Send<ExecuteQueryRequest, ExecuteQueryResult>(principal, MessageTypes.ExecuteQuery,
            new ExecuteQueryRequest { SessionId = sessionId, QueryId = Guid.NewGuid().ToString("N"), Sql = sql })!;

    // ── personal connections ─────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(ConnectionKinds.SqlServer)]
    [InlineData(ConnectionKinds.PostgreSql)]
    public void A_typed_password_requires_the_personal_definition_displayed_by_the_form(string kind)
    {
        var (owner, _, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);
        var dto = PersonalConnectionStoreTests.Mine();
        dto.Kind = kind;
        var first = Connections.Personal.Add(owner, dto, null, false).Connection!;
        var request = new TeamConnectRequest("Password=typed", kind == ConnectionKinds.PostgreSql ? DatabaseKind.PostgreSql : DatabaseKind.SqlServer,
            null, null, first.Id, null);
        TeamConnectDecision Decide(TeamConnectRequest input) => Connections.Decide(owner, input, _h.Engine.Context, false, false);

        Assert.Equal(ConnectionTexts.Conflict, Decide(request).Refusal);
        request = request with { PersonalRowVersion = first.RowVersion };
        Assert.NotNull(Decide(request).Target);
        var edit = first.ToDto();
        edit.Server = "new-host";
        var saved = Connections.Personal.Update(owner, edit, null, false);
        Assert.True(saved.Ok, saved.Message);
        Assert.Equal(ConnectionTexts.Conflict, Decide(request).Refusal);
        Assert.Equal(ConnectionTexts.Conflict, Connections.Personal.Update(owner, first.ToDto(), null, false).Message);
        Assert.Equal("new-host", Connections.Personal.Get(owner, first.Id)!.Server);
    }

    [Fact]
    public void Without_connections_personal_a_typed_or_personal_connection_is_refused()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);

        var reply = _h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(ana, MessageTypes.TestSqlConnection,
            new TestSqlConnectionRequest { ConnectionString = "Server=devbox;User ID=me;Password=mine;Encrypt=true" })!;
        var add = _h.Send<PersonalConnectionRequest, PersonalConnectionResponse>(ana, MessageTypes.PersonalConnectionRequest,
            new PersonalConnectionRequest { Action = PersonalConnectionActions.Add, Connection = PersonalConnectionStoreTests.Mine() })!;

        Assert.Equal(ConnectionTexts.NeedsPersonal, reply.ErrorMessage);
        Assert.False(add.Ok);
        Assert.Equal(ConnectionTexts.NeedsPersonal, Assert.Single(add.Problems));
    }

    [Fact]
    public void A_personal_connection_takes_its_remembered_password_and_only_to_its_own_server()
    {
        var (devId, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);
        var added = _h.Send<PersonalConnectionRequest, PersonalConnectionResponse>(dev, MessageTypes.PersonalConnectionRequest, new PersonalConnectionRequest
        {
            Action = PersonalConnectionActions.Add, Connection = PersonalConnectionStoreTests.Mine(), Password = "Dev-Pass-1", Remember = true,
        })!;
        Assert.True(added.Ok, string.Join(" ", added.Problems));
        Assert.True(added.Connection!.HasRememberedPassword);

        // The browser names the connection and points its string elsewhere: the engine builds it from the definition.
        var request = new TeamConnectRequest("Server=evil.example;User ID=ana_sql;Encrypt=true", DatabaseKind.SqlServer, "Other",
            null, added.Connection.Id, null);
        var target = Connections.Decide(devId, request, _h.Engine.Context, onServer: false, callerResolved: false).Target!;

        var b = new SqlConnectionStringBuilder(target.ConnectionString);
        Assert.Equal(("devbox", "ana_sql", "Dev-Pass-1", "Other"), (b.DataSource, b.UserID, b.Password, b.InitialCatalog));
        Assert.Equal(added.Connection.Id, target.PersonalConnectionId);
        Assert.Null(target.SharedConnectionId);
    }

    [Fact]
    public void Another_users_personal_connection_is_not_there()
    {
        var (devId, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);
        var (_, dave, _) = _h.SignedInUser("dave", BuiltInRoles.Developer);
        var mine = Connections.Personal.Add(devId, PersonalConnectionStoreTests.Mine(), "Dev-Pass-1", remember: true).Connection!;

        var list = _h.Send<ConnectionsListRequest, ConnectionsListResponse>(dave, MessageTypes.ConnectionsListRequest, new ConnectionsListRequest())!;
        var test = _h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(dave, MessageTypes.TestSqlConnection,
            new TestSqlConnectionRequest { PersonalConnectionId = mine.Id })!;
        var remove = _h.Send<PersonalConnectionRequest, PersonalConnectionResponse>(dave, MessageTypes.PersonalConnectionRequest,
            new PersonalConnectionRequest { Action = PersonalConnectionActions.Remove, Connection = new PersonalConnectionDto { Id = mine.Id } })!;

        Assert.Empty(list.Personal);
        Assert.Equal(ConnectionTexts.NotFound, test.ErrorMessage);
        Assert.False(remove.Ok);
        Assert.Single(Connections.Personal.List(devId));
        _ = dev;
    }

    [Fact]
    public void A_tab_password_of_another_user_is_never_copied()
    {
        var (_, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);
        var (_, dave, _) = _h.SignedInUser("dave", BuiltInRoles.Developer);
        const string target = "Server=nowhere.invalid;Database=Scratch;User ID=shared_sql;Encrypt=true;TrustServerCertificate=false";
        Connect(dev, new ConnectionInfo { SessionId = "dev-tab", ConnectionString = target + ";Password=Dev-Tab-Pass", DatabaseName = "Scratch" });
        Assert.True(Session("dev-tab")!.IsConnected);

        var reply = _h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(dave, MessageTypes.TestSqlConnection,
            new TestSqlConnectionRequest { ConnectionString = target, CopyPasswordFromSessionId = "dev-tab" })!;

        Assert.False(reply.Ok);
        Assert.Equal(DialectErrors.PasswordRequired, reply.ErrorCode);
    }

    // Review of PR #262 (R04): the engine signs in for a shared connection, and its session holds the stored password. That
    // password stays there — a request that names the session as its password source gets nothing, so no session without the
    // grant's level, its allowed databases and its revocation ever runs on the shared login.
    [Fact]
    public void The_stored_password_of_a_shared_connection_is_never_copied_into_another_session()
    {
        var (_, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);
        Connections.Shared.SetGrants(_sales, new[]
        {
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Developer, Level = GrantLevels.Read },
        });
        Connect(dev, SharedConnect("shared-tab"));
        var shared = Session("shared-tab")!;
        Assert.Equal((_sales, Secret), (shared.SharedConnectionId, new SqlConnectionStringBuilder(shared.ConnectionString).Password));

        // The shared connection's own server, login and security options, with no password and a database outside its list.
        var builder = new SqlConnectionStringBuilder(shared.ConnectionString) { InitialCatalog = "HR" };
        builder.Remove("Password");
        var typed = builder.ConnectionString;

        _h.SendRaw(dev, MessageTypes.ConnectionChanged,
            new ConnectionInfo { SessionId = "copy-tab", ConnectionString = typed, DatabaseName = "HR", CopyPasswordFromSessionId = "shared-tab" },
            afterBind: () => SamePageAs("shared-tab"));
        var test = _h.Send<TestSqlConnectionRequest, TestSqlConnectionResponse>(dev, MessageTypes.TestSqlConnection,
            new TestSqlConnectionRequest { ConnectionString = typed, CopyPasswordFromSessionId = "shared-tab" }, afterBind: () => SamePageAs("shared-tab"))!;
        var list = _h.Send<ListDatabasesRequest, ListDatabasesResponse>(dev, MessageTypes.ListDatabases,
            new ListDatabasesRequest { ConnectionString = typed, CopyPasswordFromSessionId = "shared-tab" }, afterBind: () => SamePageAs("shared-tab"))!;

        Assert.DoesNotContain(Secret, Session("copy-tab")?.ConnectionString ?? string.Empty);
        Assert.False(Session("copy-tab")?.IsConnected ?? false);
        Assert.Equal((false, DialectErrors.PasswordRequired), (test.Ok, test.ErrorCode));
        Assert.Equal((false, DialectErrors.PasswordRequired), (list.Ok, list.ErrorCode));
    }

    // The user's own connection keeps the spec 043 behavior: a new tab takes the password of the tab it was opened from.
    [Fact]
    public void A_tab_password_of_the_users_own_connection_is_still_copied()
    {
        var (devId, dev, _) = _h.SignedInUser("dev", BuiltInRoles.Developer);
        const string target = "Server=nowhere.invalid;Database=Scratch;User ID=own_sql;Encrypt=true;TrustServerCertificate=false";
        Connect(dev, new ConnectionInfo { SessionId = "dev-tab", ConnectionString = target + ";Password=Dev-Tab-Pass", DatabaseName = "Scratch" });
        Assert.Null(Session("dev-tab")!.SharedConnectionId);

        _h.SendRaw(dev, MessageTypes.ConnectionChanged,
            new ConnectionInfo { SessionId = "dev-tab-2", ConnectionString = target, DatabaseName = "Scratch", CopyPasswordFromSessionId = "dev-tab" },
            afterBind: () => SamePageAs("dev-tab"));

        Assert.Equal("Dev-Tab-Pass", new SqlConnectionStringBuilder(Session("dev-tab-2")!.ConnectionString).Password);
        _ = devId;
    }

    // The harness opens a bridge connection for every request, and a password is only ever copied within one web page
    // (SessionPasswordCopy): this makes the request in flight come from the page that connected the source tab.
    private void SamePageAs(string sourceSessionId) => Session(sourceSessionId)!.BridgeOrigin = AkmlSql.Engine.Pairing.BridgeConnection.Current;

    [Fact]
    public void The_connections_list_gives_the_granted_shared_connections_with_their_level_and_no_secret()
    {
        var (_, ana, _) = _h.SignedInUser("ana", BuiltInRoles.Analyst);

        var reply = _h.Send<ConnectionsListRequest, ConnectionsListResponse>(ana, MessageTypes.ConnectionsListRequest, new ConnectionsListRequest())!;

        var only = Assert.Single(reply.Shared);
        Assert.Equal((_sales, GrantLevels.Read, false), (only.Id, only.Level, only.UsesEngineWindowsAccount));
        Assert.Equal(new[] { "Sales", "SalesArchive" }, only.AllowedDatabases);
        Assert.False(reply.CanAddPersonal);
        var bytes = MessagePack.MessagePackSerializer.Serialize(reply);
        Assert.DoesNotContain(Secret, System.Text.Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain("reporting", System.Text.Encoding.UTF8.GetString(bytes));
    }
}
