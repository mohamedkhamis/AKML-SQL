using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test of 2026-12-29, CN-2, CN-13 and CN-16 - Settings › Connections in Team mode: a shared connection can be connected but
/// not deleted (confirming the red button broke the page), a refusal is a message, a password is forgotten as the account's own,
/// and the words are Team mode's.
/// </summary>
public sealed class ConnectionsSectionTeamTests : IDisposable
{
    private readonly SettingsPageHost _host = new();
    private readonly FakeTeamAccount _account = new();
    private readonly FakeTeamConnections _team = new() { CanAddPersonal = true, ChecksVersions = true };

    public ConnectionsSectionTeamTests()
    {
        _account.As("dev", TeamPermissions.Work.ToArray());
        _team.SharedList.Add(new SharedConnectionSummaryDto { Id = "s1", Name = "Reports", Kind = ConnectionKinds.SqlServer, Server = "sql01", DefaultDatabase = "Sales", Level = GrantLevels.Read });
        _team.SharedList.Add(new SharedConnectionSummaryDto { Id = "s2", Name = "Warehouse", Kind = ConnectionKinds.PostgreSql, Server = "pg1,5433", DefaultDatabase = "dw", Level = GrantLevels.Read });
        _team.PersonalList.Add(new PersonalConnectionDto
        {
            Id = "p1", Name = "My PG", Kind = ConnectionKinds.PostgreSql, Server = "pg9", Port = 5432, Database = "mine", Login = "me", HasRememberedPassword = true, RowVersion = 3,
        });
        var s = _host.Ctx.Services;
        s.AddSingleton<ITeamAccount>(_account);
        s.AddSingleton<ITeamConnections>(_team);
        s.AddSingleton<ISavedSqlConnectionStore>(new TeamSavedSqlConnectionStore(_host.Stores.SavedSql, _account, _team));
        _host.Sql.EngineSupportsPostgres = true;
        _host.Bridge.SetState(BridgeState.Open);
    }

    public void Dispose() => _host.Dispose();

    private AngleSharp.Dom.IElement Row(IRenderedComponent<AkmlSql.Web.Pages.Settings> cut, string id) =>
        cut.WaitForElement($"[data-testid='saved-connection-{id}']");

    [Fact]
    public void A_shared_connection_is_not_deleted_or_changed_here()
    {
        var cut = _host.Open("settings/connections");

        foreach (var id in new[] { "shared:s1", "shared:s2" })
        {
            Assert.Null(Row(cut, id).QuerySelector("[data-testid^=saved-connection-delete]"));
            Assert.Null(Row(cut, id).QuerySelector("[data-testid^=settings-conn-forget]"));
            Assert.Equal("Managed by your administrator", Row(cut, id).QuerySelector("[data-testid^=settings-conn-managed]")!.TextContent);
            Assert.Contains("With a login your administrator stored", Row(cut, id).TextContent);
        }
        Assert.Contains("pg1:5433 / dw", Row(cut, "shared:s2").TextContent);
        Assert.NotNull(Row(cut, "p1").QuerySelector("[data-testid^=saved-connection-delete]"));
    }

    [Fact]
    public void Connect_on_a_shared_connection_connects_that_connection()
    {
        var cut = _host.Open("settings/connections");

        cut.WaitForElement("[data-testid='settings-conn-connect-shared:s2']").Click();

        cut.WaitForAssertion(() => Assert.Single(_host.Sql.Targets));
        Assert.Equal(("s2", "dw"), (_host.Sql.Targets[0].SharedConnectionId, _host.Sql.Targets[0].Database));
        Assert.Contains(_host.Notifications.Sent, n => n.Text == "Connected to Warehouse / dw.");
    }

    [Fact]
    public void A_refused_connect_names_the_connection()
    {
        _host.Sql.ConnectError = "The server was not found.";
        var cut = _host.Open("settings/connections");

        cut.WaitForElement("[data-testid='settings-conn-connect-shared:s2']").Click();

        cut.WaitForAssertion(() => Assert.Contains(_host.Notifications.Sent, n => n.Text == "Could not connect to Warehouse: The server was not found."));
    }

    [Fact]
    public void Connect_on_a_connection_of_ones_own_opens_the_dialog_on_it()
    {
        var cut = _host.Open("settings/connections");
        cut.WaitForElement("[data-testid=settings-conn-connect-p1]").Click();
        Assert.Equal("p1", _host.ConnManager.Prefill?.PersonalConnectionId);
        Assert.Equal(DatabaseKind.PostgreSql, _host.ConnManager.RequestedKind);
    }

    /// <summary>UI test 2026-12-29, CN-13: a Windows connection of the account's own that was changed in another window.</summary>
    [Theory]
    [InlineData("renamed", "Connected to localhost / mine.", 2)]
    [InlineData("moved", "“My box” was not connected. This connection was changed in another window. Check it, then try again.", 1)]
    [InlineData("removed", "“My box” was not connected. This connection was removed in another window.", 1)]
    [InlineData("refused", "Could not connect to My box: The disk is full.", 1)]
    public void Connect_on_a_connection_changed_elsewhere_uses_it_as_it_is_now_or_says_so(string change, string message, int asked)
    {
        var row = _team.PersonalList[0] = new PersonalConnectionDto
        {
            Id = "p1", Name = "My box", Kind = ConnectionKinds.SqlServer, Server = "localhost", Database = "mine", WindowsAuth = true, RowVersion = 3,
        };
        _host.Sql.Refusal = change == "refused" ? _ => "The disk is full." : _team.RefuseToOpen;
        var cut = _host.Open("settings/connections");
        var button = cut.WaitForElement("[data-testid=settings-conn-connect-p1]");
        if (change != "refused") row.RowVersion++;
        if (change == "renamed") row.Name = "Renamed";
        if (change == "moved") row.Server = @"localhost\dev";
        if (change == "removed") _team.PersonalList.Clear();

        button.Click();

        cut.WaitForAssertion(() => Assert.Equal(message, Assert.Single(_host.Notifications.Sent).Text));
        Assert.Equal(asked, _host.Sql.Targets.Count);
        if (change == "renamed") Assert.Contains("Renamed", Row(cut, "p1").TextContent);
        if (change == "moved") Assert.Contains(@"localhost\dev", Row(cut, "p1").TextContent);
        if (change == "removed") Assert.Empty(cut.FindAll("[data-testid=saved-connection-p1]"));
    }

    [Theory]
    [InlineData(false, "My PG: The remembered password was forgotten.")]
    [InlineData(true, "My PG: This connection was changed in another window. The remembered password was forgotten.")]
    public void Forget_password_works_on_a_connection_of_ones_own(bool renamedMeanwhile, string message)
    {
        var cut = _host.Open("settings/connections");
        var button = cut.WaitForElement("[data-testid=settings-conn-forget-p1]");
        if (renamedMeanwhile)
        {
            _team.PersonalList[0].Name = "Renamed";
            _team.PersonalList[0].RowVersion++;
        }

        button.Click();

        cut.WaitForAssertion(() => Assert.Equal((message, NotificationKind.Success), Assert.Single(_host.Notifications.Sent)));
        Assert.Empty(cut.FindAll("[data-testid=settings-conn-forget-p1]"));
        Assert.Empty(_host.Sql.Forgets);   // not the machine's store
        if (renamedMeanwhile) Assert.Contains("Renamed", Row(cut, "p1").TextContent);
    }

    [Theory]
    [InlineData("refused", "“My PG” was not deleted. The disk is full.")]
    [InlineData("gone", "Deleted the saved connection “My PG”.")]
    public void A_refused_delete_is_a_message(string why, string message)
    {
        var cut = _host.Open("settings/connections");
        var button = cut.WaitForElement("[data-testid=saved-connection-delete-p1]");
        if (why == "refused") _team.Refusal = (_, _) => "The disk is full.";
        else _team.PersonalList.Clear();

        button.Click();

        cut.WaitForAssertion(() => Assert.Equal(message, Assert.Single(_host.Notifications.Sent).Text));
        Assert.Equal(why == "refused" ? 1 : 0, cut.FindAll("[data-testid=saved-connection-p1]").Count);
        Assert.Contains("The password the AKML server remembers for it is deleted too.", Assert.Single(_host.Dialogs.Confirms).Details!);
        Assert.Contains(_host.Ctx.JSInterop.Invocations, i => i.Identifier == "import");   // the focus is looked after
    }

    [Fact]
    public void The_words_are_Team_modes_and_the_list_follows_the_server()
    {
        var cut = _host.Open("settings/connections");
        Row(cut, "p1");
        var text = cut.Find("[data-testid=saved-connection-p1]").Closest("table")!.ParentElement!.TextContent;
        Assert.DoesNotContain("engine", text);
        Assert.DoesNotContain("Pair", text);
        Assert.Contains("password remembered on the AKML server", text);

        // The list of engines above it: with Team mode no browser is paired, and "the one on this computer" is the server's.
        var intro = cut.Find("[data-testid=engine-connections-intro]").TextContent;
        Assert.Contains("The AKML server does the work for this page", intro);
        Assert.DoesNotContain("on this", intro);
        Assert.DoesNotContain("paired", cut.Find("#setting-connections-engines-help").TextContent);

        _team.SharedList.RemoveAt(0);
        cut.InvokeAsync(_team.RaiseChanged);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='saved-connection-shared:s1']")));
    }

    /// <summary>CN-16: also when the link breaks under a Disconnect.</summary>
    [Fact]
    public void A_disconnect_the_server_did_not_confirm_names_the_AKML_server()
    {
        _host.Sql.IsConnected = true;
        _host.Sql.Server = "localhost";
        _host.Sql.Database = "Sales";
        _host.Sql.ActiveSession = new SqlSessionState("tab") { IsConnected = true, Server = "localhost", Database = "Sales" };
        _host.Sql.DisconnectWarning = SqlConnectionService.DisconnectUnconfirmed;
        var cut = _host.Open("settings/connections");

        cut.WaitForElement("[data-testid=settings-sql-disconnect]").Click();

        cut.WaitForAssertion(() => Assert.StartsWith("Disconnected in this browser. The AKML server could not be reached",
            Assert.Single(_host.Notifications.Sent, n => n.Kind == NotificationKind.Warning).Text));
        Assert.DoesNotContain(_host.Notifications.Sent, n => n.Text.Contains("engine"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Connect_asks_before_it_drops_an_open_transaction(bool go)
    {
        _host.Sql.ActiveSession = new SqlSessionState("tab") { IsConnected = true, TransactionState = TransactionState.Open };
        _host.Dialogs.ConfirmAnswer = _ => go;
        var cut = _host.Open("settings/connections");

        cut.WaitForElement("[data-testid='settings-conn-connect-shared:s1']").Click();

        Assert.Contains("Connecting to another server rolls it back.", Assert.Single(_host.Dialogs.Confirms).Message);
        Assert.Equal(go ? 1 : 0, _host.Sql.Targets.Count);
    }
}
