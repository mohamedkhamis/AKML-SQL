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
    public async Task The_server_level_and_allowed_databases_are_one_line_under_the_name()
    {
        // Live QA cycle 2 (M5): two lines in one grid cell were drawn on top of each other.
        _account.As("ana", TeamPermissions.RunRead);
        var cut = await OpenAsync();

        var row = cut.WaitForElement("[data-testid=conn-shared-s1]");
        var sub = Assert.Single(row.QuerySelectorAll(".akml-connmgr-row-sub"));
        Assert.Equal("sql01 · Read only · Sales, SalesArchive", System.Text.RegularExpressions.Regex.Replace(sub.TextContent, @"\s+", " ").Trim());
    }

    [Fact]
    public async Task Without_personal_connections_the_form_is_replaced_by_choose_a_shared_connection()
    {
        // Live QA cycle 2 (M4): the full new-connection form (with Test and Connect) was shown to a role that can't use it.
        _team.CanAddPersonal = false;
        _team.PersonalList.Clear();
        _account.As("ana", TeamPermissions.RunRead);
        var cut = await OpenAsync();

        cut.WaitForElement("[data-testid=conn-choose-shared]");
        Assert.Contains("Choose a shared connection from the list to connect.", cut.Find("[data-testid=conn-choose-shared]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=conn-server-input]"));
        Assert.Empty(cut.FindAll("[data-testid=conn-test-btn]"));
        Assert.True(cut.Find("[data-testid=conn-connect-btn]").HasAttribute("disabled"));

        cut.Find("[data-testid=conn-shared-s1]").Click();
        cut.WaitForElement("[data-testid=conn-shared-pane]");
        Assert.Empty(cut.FindAll("[data-testid=conn-choose-shared]"));
        Assert.False(cut.Find("[data-testid=conn-connect-btn]").HasAttribute("disabled"));
        Assert.NotNull(cut.Find("[data-testid=conn-test-btn]"));
    }

    [Fact]
    public async Task With_nothing_shared_the_pane_says_to_ask_an_administrator()
    {
        _team.CanAddPersonal = false;
        _team.SharedList.Clear();
        _team.PersonalList.Clear();
        _account.As("ana", TeamPermissions.RunRead);
        var cut = await OpenAsync();

        cut.WaitForAssertion(() => Assert.Contains("No connection is shared with you yet. Ask an administrator to share one.",
            cut.Find("[data-testid=conn-choose-shared]").TextContent));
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
