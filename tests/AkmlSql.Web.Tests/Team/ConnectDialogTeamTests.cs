using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T119, T129, web-ui.md §8, FR-030–FR-032): the Connect to database dialog in Team mode. It lists "Shared with you"
/// and "My connections"; Add connection is there only with connections.personal; Windows authentication of one's own only on
/// the server; a shared connection has no credential fields, its databases are the ones it allows, and Test and Connect send
/// its id. A revoked connection marks its tabs disconnected with the engine's text.
/// </summary>
public sealed class ConnectDialogTeamTests : BunitContext
{
    private readonly FakeSaveConnectionService _sql = new();
    private readonly FakeTeamAccount _account = new();
    private readonly FakeTeamConnections _team = new();
    private readonly ConnectionManagerController _controller = new();

    public ConnectDialogTeamTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _team.SharedList.Add(new SharedConnectionSummaryDto
        {
            Id = "s1", Name = "Sales (prod)", Kind = ConnectionKinds.SqlServer, Server = "sql01", DefaultDatabase = "Sales",
            AllowedDatabases = new[] { "Sales", "SalesArchive" }, Level = GrantLevels.Read,
        });
        _team.PersonalList.Add(new PersonalConnectionDto { Id = "p1", Name = "My dev box", Kind = ConnectionKinds.SqlServer, Server = "devbox", Database = "Scratch", Login = "me" });
        Services.AddSingleton<ISqlConnectionService>(_sql);
        Services.AddSingleton<ITeamAccount>(_account);
        Services.AddSingleton<ITeamConnections>(_team);
        Services.AddSingleton<ISavedSqlConnectionStore>(new TeamSavedSqlConnectionStore(new SavedSqlConnectionStore(new InMemoryIndexedDbAdapter()), _account, _team));
        Services.AddSingleton<IConnectionManagerController>(_controller);
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
    }

    private async Task<IRenderedComponent<ConnectionManagerModal>> OpenAsync()
    {
        var cut = Render<ConnectionManagerModal>();
        await cut.InvokeAsync(() => _controller.Open());
        cut.WaitForElement("[data-testid=connection-manager]");
        return cut;
    }

    [Fact]
    public async Task The_dialog_lists_the_shared_connections_and_the_users_own()
    {
        _account.As("ana", TeamPermissions.RunRead);

        var cut = await OpenAsync();

        cut.WaitForElement("[data-testid=conn-shared-s1]");
        Assert.Contains("Read only", cut.Find("[data-testid=conn-shared-s1]").TextContent);
        Assert.Equal("Sales, SalesArchive", cut.Find("[data-testid=conn-shared-allowed]").TextContent.Trim());
        Assert.Contains("My dev box", cut.Find("[data-testid=conn-personal-p1]").TextContent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Add_connection_is_offered_only_with_connections_personal(bool personal)
    {
        _team.CanAddPersonal = personal;
        _account.As("ana", personal ? new[] { TeamPermissions.RunRead, TeamPermissions.ConnectionsPersonal } : new[] { TeamPermissions.RunRead });

        var cut = await OpenAsync();

        cut.WaitForElement("[data-testid=conn-shared-s1]");
        Assert.Equal(personal ? 1 : 0, cut.FindAll("[data-testid=conn-new-btn]").Count);
        Assert.Equal(personal ? 1 : 0, cut.FindAll("[data-testid=conn-save-btn]").Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Windows_authentication_of_ones_own_is_offered_only_on_the_server(bool onServer)
    {
        _team.CanAddPersonal = true;
        _account.As("dev", TeamPermissions.ConnectionsPersonal);
        _account.CanManageTeamHere = onServer;

        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-new-btn]").Click();

        var windows = cut.Find("[data-testid=conn-auth-windows]");
        Assert.Equal(!onServer, windows.HasAttribute("disabled"));
        Assert.Equal(!onServer, cut.Find("[data-testid=conn-auth-sql]").HasAttribute("checked"));   // a new form starts on a login off the server
        if (onServer) Assert.Empty(cut.FindAll("[data-testid=conn-auth-windows-refused]"));
        else Assert.Equal(ConnectionManagerModal.WindowsFromAnotherComputerText, cut.Find("[data-testid=conn-auth-windows-refused]").TextContent.Trim());
    }

    [Fact]
    public async Task A_shared_connection_has_no_credential_fields_and_offers_only_its_databases()
    {
        _account.As("ana", TeamPermissions.RunRead);
        var cut = await OpenAsync();

        cut.WaitForElement("[data-testid=conn-shared-s1]").Click();

        cut.WaitForElement("[data-testid=conn-shared-pane]");
        Assert.Empty(cut.FindAll("[data-testid=conn-password-input]"));
        Assert.Empty(cut.FindAll("[data-testid=conn-login-input]"));
        Assert.Empty(cut.FindAll("[data-testid=conn-server-input]"));
        cut.WaitForAssertion(() => Assert.Equal(new[] { "Sales", "SalesArchive" },
            cut.FindAll("[data-testid=conn-shared-database] option").Select(o => o.TextContent).ToArray()));
        Assert.Equal("s1", _sql.Listed.Last().SharedConnectionId);
        Assert.DoesNotContain(_sql.Listed, t => t.WindowsAuth && t.SharedConnectionId == null);   // no Windows list off the server
    }

    [Theory]
    [InlineData("trust")]
    [InlineData("tls")]
    [InlineData("login")]
    public async Task Personal_targets_follow_the_displayed_version_login_and_security_options(string change)
    {
        var postgres = change != "trust";
        _sql.EngineSupportsPostgres = true;
        _team.CanAddPersonal = true;
        _account.As("dev", TeamPermissions.ConnectionsPersonal);
        var row = _team.PersonalList.Single();
        row.Kind = postgres ? ConnectionKinds.PostgreSql : ConnectionKinds.SqlServer;
        row.Options = new TeamSavedSqlConnectionStore.Options(TrustServerCertificate: true).ToJson();
        row.RowVersion = 7;
        var cut = await OpenAsync();
        cut.WaitForElement("[data-testid=conn-personal-p1]").Click();
        cut.Find(postgres ? "[data-testid=conn-pg-password]" : "[data-testid=conn-password-input]").Input("typed");
        row.RowVersion++;
        cut.Find("[data-testid=conn-test-btn]").Click();
        var original = Assert.Single(_sql.Tested);
        Assert.Equal("p1", original.PersonalConnectionId);
        Assert.Equal(7L, original.PersonalRowVersion);
        if (change == "tls") cut.Find("[data-testid=conn-pg-sslmode]").Change("verify-full");
        else if (change == "login") cut.Find("[data-testid=conn-pg-user]").Input("ME");
        else cut.Find("[data-testid=conn-trust-cert]").Change(false);
        cut.Find("[data-testid=conn-test-btn]").Click();
        var edited = _sql.Tested[1];
        Assert.Null(edited.PersonalConnectionId);
        if (change == "tls") Assert.Equal("verify-full", edited.SslMode);
        else if (change == "login") Assert.Equal("ME", edited.User);
        else Assert.False(edited.TrustServerCertificate);
    }

    [Fact]
    public async Task Test_and_connect_send_the_shared_id_and_no_credentials()
    {
        _account.As("ana", TeamPermissions.RunRead);
        var cut = await OpenAsync();
        cut.WaitForElement("[data-testid=conn-shared-s1]").Click();
        cut.WaitForElement("[data-testid=conn-shared-pane]");
        cut.Find("[data-testid=conn-shared-database]").Change("SalesArchive");

        cut.Find("[data-testid=conn-test-btn]").Click();
        cut.Find("[data-testid=conn-connect-btn]").Click();

        cut.WaitForAssertion(() => Assert.Single(_sql.Connected));
        foreach (var target in new[] { Assert.Single(_sql.Tested), _sql.Connected[0] })
        {
            Assert.Equal(("s1", "SalesArchive"), (target.SharedConnectionId, target.Database));
            Assert.Null(target.User);
            Assert.Null(target.Password);
            Assert.Null(target.PersonalConnectionId);
        }
    }

    // UI review 2026-12-03, TM1: a shared row's allowed databases are a line of their own, not drawn over "server · level".
    [Fact]
    public async Task A_shared_rows_server_level_and_allowed_databases_are_separate_lines()
    {
        _account.As("ana", TeamPermissions.RunRead);
        var cut = await OpenAsync();

        var row = cut.WaitForElement("[data-testid=conn-shared-s1]");

        var sub = Assert.Single(row.QuerySelectorAll(".akml-connmgr-row-sub"));
        Assert.Equal("sql01 · Read only", sub.TextContent.Trim());
        var allowed = row.QuerySelector("[data-testid=conn-shared-allowed]")!;
        Assert.Contains("akml-connmgr-row-allowed", allowed.ClassList);
        Assert.DoesNotContain("akml-connmgr-row-sub", allowed.ClassList);
    }

    // UI review 2026-12-03, TV6: the Database box shows the database Connect will open (the connection's default), also
    // when it is not the first one in the list the engine sends.
    [Fact]
    public async Task The_shared_database_box_shows_the_default_even_when_it_is_not_first()
    {
        _sql.SharedDatabases = new[] { "SalesArchive", "Sales" };
        _account.As("ana", TeamPermissions.RunRead);
        var cut = await OpenAsync();

        cut.WaitForElement("[data-testid=conn-shared-s1]").Click();

        cut.WaitForAssertion(() => Assert.Equal(new[] { "SalesArchive", "Sales" },
            cut.FindAll("[data-testid=conn-shared-database] option").Select(o => o.TextContent).ToArray()));
        var options = cut.FindAll("[data-testid=conn-shared-database] option");
        Assert.True(options.Single(o => o.TextContent == "Sales").HasAttribute("selected"));
        Assert.False(options.Single(o => o.TextContent == "SalesArchive").HasAttribute("selected"));
    }

    // UI review 2026-12-03, TM9: a member who may not add connections never gets a new-connection form whose only answer is
    // a refusal: the dialog opens on the first shared connection, or says who can add connections.
    [Fact]
    public async Task Without_connections_personal_the_dialog_opens_on_the_first_shared_connection()
    {
        _team.CanAddPersonal = false;
        _team.PersonalList.Clear();
        _account.As("ana", TeamPermissions.RunRead);

        var cut = await OpenAsync();

        cut.WaitForElement("[data-testid=conn-shared-pane]");
        Assert.Empty(cut.FindAll("[data-testid=conn-server-input]"));
        Assert.Contains("selected", cut.Find("[data-testid=conn-shared-s1]").ClassList);
    }

    [Fact]
    public async Task Without_connections_personal_or_a_shared_connection_there_is_no_form_and_no_connect()
    {
        _team.CanAddPersonal = false;
        _team.PersonalList.Clear();
        _team.SharedList.Clear();
        _account.As("ana", TeamPermissions.RunRead);

        var cut = await OpenAsync();

        cut.WaitForElement("[data-testid=conn-no-form]");
        Assert.Contains("Add personal connections", cut.Find("[data-testid=conn-no-form]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=conn-server-input]"));
        Assert.True(cut.Find("[data-testid=conn-connect-btn]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-testid=conn-test-btn]").HasAttribute("disabled"));
    }

    // UI review 2026-12-03, TM14: a tab whose shared connection was taken away does not get that server and database filled
    // in as a new connection of the user's own; the dialog says the connection is no longer available.
    [Fact]
    public async Task A_tab_on_a_shared_connection_that_was_removed_is_not_prefilled_as_a_personal_connection()
    {
        _team.CanAddPersonal = true;
        _account.As("dev", TeamPermissions.RunRead, TeamPermissions.ConnectionsPersonal);
        _account.CanManageTeamHere = true;
        var tab = new SqlSessionState("tab-1");
        var gone = new ConnectionBinding { Kind = DatabaseKind.SqlServer, Server = "sql09", Database = "Payroll", WindowsAuth = true, SharedConnectionId = "gone" };
        var cut = Render<ConnectionManagerModal>();

        await cut.InvokeAsync(() => _controller.Open(tab, gone));

        cut.WaitForElement("[data-testid=connection-manager]");
        cut.WaitForAssertion(() => Assert.Contains("no longer available", cut.Find("[data-testid=conn-message]").TextContent));
        Assert.Empty(cut.FindAll("[data-testid=conn-not-saved-note]"));
        Assert.NotEqual("sql09", cut.FindAll("[data-testid=conn-server-input]").FirstOrDefault()?.GetAttribute("value"));
    }

    // UI review 2026-12-03, EG2: while Test waits the dialog says so and the button keeps focus (a disabled button dropped it
    // to the page body, where Escape no longer reached the dialog); a second press does nothing.
    [Fact]
    public async Task While_a_test_waits_the_dialog_says_so_and_the_buttons_keep_focus()
    {
        _sql.TestGate = new TaskCompletionSource();
        var cut = await OpenAsync();

        cut.Find("[data-testid=conn-test-btn]").Click();

        cut.WaitForAssertion(() => Assert.Equal("Testing the connection…", cut.Find("[data-testid=conn-message]").TextContent.Trim()));
        var test = cut.Find("[data-testid=conn-test-btn]");
        Assert.False(test.HasAttribute("disabled"));
        Assert.Equal("true", test.GetAttribute("aria-disabled"));
        Assert.Equal("true", cut.Find("[data-testid=connection-manager]").GetAttribute("aria-busy"));
        test.Click();
        Assert.Single(_sql.Tested);

        _sql.TestGate.SetResult();
        cut.WaitForAssertion(() => Assert.Equal("Connection test succeeded.", cut.Find("[data-testid=conn-message]").TextContent.Trim()));
        Assert.Null(cut.Find("[data-testid=connection-manager]").GetAttribute("aria-busy"));
    }

    // EG2 (also seen): the SQL password prompt does not stay after switching back to Windows authentication.
    [Fact]
    public async Task Switching_to_windows_authentication_clears_the_password_prompt()
    {
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-auth-sql]").Change(true);
        cut.Find("[data-testid=conn-test-btn]").Click();
        Assert.Contains("Enter the SQL password", cut.Find("[data-testid=conn-message]").TextContent);

        cut.Find("[data-testid=conn-auth-windows]").Change(true);

        Assert.Empty(cut.FindAll("[data-testid=conn-message]"));
    }

    [Fact]
    public async Task A_revoked_connection_marks_its_tabs_disconnected_with_the_text()
    {
        var sql = new RevokeRecordingService();
        var notifications = new FakeNotificationService();
        var tabs = new QueryTabs(new EditorSessionStore(new InMemoryIndexedDbAdapter()), sql, new FakeDialogService(), notifications,
            new NoDownloads(), team: _team);
        var tab = (await tabs.NewAsync(null))!;

        _team.RaiseRevoked("Your access to Sales (prod) was removed.", tab.Session.SessionId, "someone-elses-tab");

        Assert.Equal(("Your access to Sales (prod) was removed.", tab.Session.SessionId), (sql.RevokedText, sql.RevokedSession));
        Assert.Contains(notifications.Sent, n => n.Text == "Your access to Sales (prod) was removed.");
    }

    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    /// <summary>Records <see cref="ISqlConnectionService.MarkConnectionRevoked"/>; the rest as the save tests' fake.</summary>
    private sealed class RevokeRecordingService : ISqlConnectionService
    {
        private readonly FakeSaveConnectionService _inner = new();
        public string? RevokedText { get; private set; }
        public string? RevokedSession { get; private set; }

        public void MarkConnectionRevoked(SqlSessionState session, string text)
        {
            RevokedText = text;
            RevokedSession = session.SessionId;
        }

        public string SessionId => "tab-session-7";
        public bool IsConnected => false;
        public string? Server => null;
        public string? Database => null;
        public event Action? StateChanged { add { } remove { } }
        public Task<(bool Ok, string? Error)> ConnectAsync(string server, string database, bool windowsAuth, string? user, string? password, CancellationToken ct) =>
            _inner.ConnectAsync(server, database, windowsAuth, user, password, ct);
        public Task<(bool Ok, string? Error)> TestAsync(string server, string database, bool windowsAuth, string? user, string? password, CancellationToken ct) =>
            _inner.TestAsync(server, database, windowsAuth, user, password, ct);
        public Task<(bool Ok, IReadOnlyList<string> Databases, string? Error)> ListDatabasesAsync(string server, bool windowsAuth, string? user, string? password, CancellationToken ct) =>
            _inner.ListDatabasesAsync(server, windowsAuth, user, password, ct);
        public Task DisconnectAsync() => Task.CompletedTask;
        public Task SendDocumentAsync(string documentText, CancellationToken ct) => Task.CompletedTask;
    }
}
