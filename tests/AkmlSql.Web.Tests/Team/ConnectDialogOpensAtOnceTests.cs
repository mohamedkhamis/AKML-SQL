using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, LN-3: Connect showed nothing until the AKML server had answered, and the dialog opened by itself much later. It opens
/// at once, says that it reads the list, and fills in when the answer is there; what was typed or picked meanwhile stays.
/// </summary>
public sealed class ConnectDialogOpensAtOnceTests : BunitContext
{
    private readonly FakeEngineBridge _bridge = new();
    private readonly FakeTeamAccount _account = new();
    private readonly FakeSaveConnectionService _sql = new() { SqlRemembered = false };
    private readonly ConnectionManagerController _controller = new();
    private readonly SqlSessionState _tab = new("tab-1");
    private readonly TeamConnections _team;

    // The server.
    private readonly List<SharedConnectionSummaryDto> _shared = new() { Row("s1", "Reports", "sql01", "Sales"), Row("s2", "Sandbox", "sql02", "Lab") };
    private readonly List<PersonalConnectionDto> _own = new()
    {
        new() { Id = "p1", Name = "Laptop", Kind = ConnectionKinds.SqlServer, Server = "devbox", Database = "Scratch", Login = "me", RowVersion = 1 },
    };
    private bool _canAdd = true;
    private bool _down;
    private TaskCompletionSource _answer = new();

    public ConnectDialogOpensAtOnceTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _bridge.SetState(BridgeState.Open);
        _bridge.Hold = type => type == MessageTypes.ConnectionsListRequest ? _answer.Task : null;
        _bridge.RequestAnswer = (type, _) => _down ? throw new InvalidOperationException("Bridge is not open.")
            : type == MessageTypes.ConnectionsListRequest
                ? new ConnectionsListResponse { CanAddPersonal = _canAdd, Shared = _shared.ToArray(), Personal = _own.ToArray() }
                : null;
        As(canAdd: true);
        _team = new TeamConnections(_bridge);
        _sql.ActiveSession = _tab;
        Services.AddSingleton<ISqlConnectionService>(_sql);
        Services.AddSingleton<ITeamAccount>(_account);
        Services.AddSingleton<ITeamConnections>(_team);
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton<ISavedSqlConnectionStore>(new TeamSavedSqlConnectionStore(new SavedSqlConnectionStore(new InMemoryIndexedDbAdapter()), _account, _team));
        Services.AddSingleton<IConnectionManagerController>(_controller);
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
    }

    private static SharedConnectionSummaryDto Row(string id, string name, string server, string database) => new()
    {
        Id = id, Name = name, Kind = ConnectionKinds.SqlServer, Server = server, DefaultDatabase = database, Level = GrantLevels.Full,
    };

    private void As(bool canAdd)
    {
        _canAdd = canAdd;
        _account.As("dev", TeamPermissions.Work.Where(p => canAdd || p != TeamPermissions.ConnectionsPersonal).ToArray());
    }

    private static ConnectionBinding Own(string server = "devbox") => new()
    {
        Kind = DatabaseKind.SqlServer, Server = server, Database = "Scratch", WindowsAuth = false, Login = "me",
        SavedConnectionId = "p1", PersonalConnectionId = "p1", PersonalRowVersion = 1,
    };

    private async Task<IRenderedComponent<ConnectionManagerModal>> OpenAsync(ConnectionBinding? prefill = null, DatabaseKind? kind = null)
    {
        var cut = Render<ConnectionManagerModal>();
        _ = cut.InvokeAsync(() => { if (prefill != null) _controller.Open(_tab, prefill); else _controller.Open(kind); });
        await cut.InvokeAsync(() => { });
        cut.Find("[data-testid=connection-manager]");   // there at once, whatever the server does
        return cut;
    }

    /// <summary>The list was read before in this session; the server does not answer the next time.</summary>
    private async Task ReadBeforeAsync()
    {
        _answer.SetResult();
        await _team.RefreshAsync();
        _answer = new TaskCompletionSource();
    }

    private Task AnswerAsync(IRenderedComponent<ConnectionManagerModal> cut) => cut.InvokeAsync(() => _answer.SetResult());

    private static bool Shows(IRenderedComponent<IComponent> cut, string id) => cut.FindAll($"[data-testid={id}]").Count > 0;

    private static string Value(IRenderedComponent<IComponent> cut, string id) => cut.Find($"[data-testid={id}]").GetAttribute("value") ?? "";

    private static string? Message(IRenderedComponent<IComponent> cut) => cut.FindAll("[data-testid=conn-message]").FirstOrDefault()?.TextContent.Trim();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_dialog_opens_before_the_list_is_there_and_then_shows_it(bool canAdd)
    {
        As(canAdd);
        var cut = await OpenAsync();

        Assert.Equal("Reading your connections…", cut.Find("[role=status] [data-testid=conn-list-reading]").TextContent);
        Assert.False(Shows(cut, "conn-shared-empty") || Shows(cut, "conn-personal-empty"));   // nothing is said about a list nobody has
        Assert.Equal("Your connections appear in the list when the AKML server has answered." + (canAdd ? " You can add one now with Add connection." : ""),
            cut.Find("[data-testid=conn-no-form]").TextContent.Trim());
        Assert.Equal(canAdd, Shows(cut, "conn-new-btn"));
        Assert.True(cut.Find("[data-testid=conn-connect-btn]").HasAttribute("disabled"));
        Assert.Contains(JSInterop.Invocations["focusFirst"], i => Equals(i.Arguments[1], "#conn-no-form"));

        await AnswerAsync(cut);

        cut.WaitForElement("[data-testid=conn-shared-pane]");   // the first shared connection, as before (CN-14)
        Assert.Equal("Reports", cut.Find(".akml-connmgr-row.selected .akml-connmgr-row-name").TextContent);
        Assert.False(Shows(cut, "conn-list-reading"));
        cut.WaitForAssertion(() => Assert.Contains(JSInterop.Invocations["focusIfLost"], i => Equals(i.Arguments[1], "#conn-name, #conn-shared-database")));
    }

    [Fact]
    public async Task A_list_read_before_is_there_at_once_and_only_a_slow_answer_says_that_it_is_read_again()
    {
        await ReadBeforeAsync();
        var cut = await OpenAsync();

        Assert.True(Shows(cut, "conn-shared-pane"));
        Assert.True(Shows(cut, "conn-personal-p1"));
        Assert.False(Shows(cut, "conn-list-reading"));
        cut.WaitForAssertion(() => Assert.Equal("Reading the list again…", cut.Find("[data-testid=conn-list-reading]").TextContent), TimeSpan.FromSeconds(10));

        _shared.Add(Row("s3", "New one", "sql03", "Hr"));
        await AnswerAsync(cut);

        cut.WaitForElement("[data-testid=conn-shared-s3]");
        Assert.False(Shows(cut, "conn-list-reading"));
        Assert.Single(_sql.Listed);   // the same connection as before: its databases are not asked for twice
    }

    [Fact]
    public async Task A_shared_connection_taken_away_since_the_last_time_is_not_what_the_dialog_stays_on()
    {
        await ReadBeforeAsync();
        var cut = await OpenAsync(new ConnectionBinding { SharedConnectionId = "s1", Server = "sql01", Database = "Sales" });
        Assert.True(Shows(cut, "conn-shared-pane"));

        _shared.RemoveAt(0);
        await AnswerAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal(ConnectionManagerModal.SharedConnectionGoneText, Message(cut)));
        Assert.True(Shows(cut, "conn-no-form"));
        Assert.True(cut.Find("[data-testid=conn-connect-btn]").HasAttribute("disabled"));
    }

    [Fact]
    public async Task A_new_connection_started_while_the_list_is_read_stays()
    {
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-new-btn]").Click();
        cut.Find("[data-testid=conn-name-input]").Input("My new one");
        cut.Find("[data-testid=conn-server-input]").Input("farbox");

        await AnswerAsync(cut);

        cut.WaitForElement("[data-testid=conn-shared-s1]");
        Assert.Equal(("My new one", "farbox"), (Value(cut, "conn-name-input"), Value(cut, "conn-server-input")));
        Assert.Empty(cut.FindAll(".akml-connmgr-row.selected"));
    }

    [Fact]
    public async Task The_password_a_tab_needs_is_typed_while_the_list_is_read_and_the_form_is_still_that_connection()
    {
        var cut = await OpenAsync(Own());
        Assert.Equal(("devbox", "me"), (Value(cut, "conn-server-input"), Value(cut, "conn-login-input")));
        cut.Find("[data-testid=conn-password-input]").Input("typed");

        await AnswerAsync(cut);

        cut.WaitForElement("[data-testid=conn-personal-p1]");
        Assert.Equal("typed", Value(cut, "conn-password-input"));
        Assert.Equal("Laptop", Value(cut, "conn-name-input"));
        cut.Find("[data-testid=conn-connect-btn]").Click();
        cut.WaitForAssertion(() => Assert.Equal(("p1", "typed"), (_sql.Connected.Single().PersonalConnectionId, _sql.Connected.Single().Password)));
    }

    /// <summary>The form is a connection the account has, only the page does not know which row it is yet.</summary>
    [Theory]
    [InlineData("conn-save-btn", false)]
    [InlineData("conn-connect-btn", false)]
    [InlineData("conn-save-btn", true)]
    [InlineData("conn-connect-btn", true)]
    public async Task Save_and_Connect_wait_for_the_list_when_the_form_is_an_own_connection(string button, bool changedElsewhere)
    {
        var changes = Changes();
        var cut = await OpenAsync(Own());
        Assert.False(Shows(cut, "conn-not-saved-note"));   // it is saved
        cut.Find("[data-testid=conn-password-input]").Input("typed");

        cut.Find($"[data-testid={button}]").Click();
        cut.Find($"[data-testid={button}]").Click();
        cut.WaitForAssertion(() => Assert.Equal("Reading your connections…", Message(cut)));
        Assert.Empty(changes);
        Assert.Empty(_sql.Connected);

        if (changedElsewhere) _own[0] = new PersonalConnectionDto { Id = "p1", Name = "Laptop", Kind = ConnectionKinds.SqlServer, Server = "newbox", Database = "Scratch", Login = "me", RowVersion = 2 };
        await AnswerAsync(cut);

        if (changedElsewhere)
        {
            cut.WaitForAssertion(() => Assert.Equal("Laptop was changed. Pick it in the list to see it as it is now.", Message(cut)));
            Assert.Equal("typed", Value(cut, "conn-password-input"));
            Assert.Empty(changes);
            Assert.Empty(_sql.Connected);
        }
        else if (button == "conn-save-btn")
            cut.WaitForAssertion(() => Assert.Equal((PersonalConnectionActions.Update, "p1"), (Assert.Single(changes).Action, changes[0].Connection.Id)));
        else
            cut.WaitForAssertion(() => Assert.Equal(("p1", "typed"), (Assert.Single(_sql.Connected).PersonalConnectionId, _sql.Connected[0].Password)));
    }

    /// <summary>Opened from the toolbar on a tab that is on an own connection, in another database than the saved one.</summary>
    [Fact]
    public async Task Save_from_a_tab_on_an_own_connection_changes_that_connection_and_keeps_its_database()
    {
        var changes = Changes();
        _tab.Binding = Own();
        _tab.Binding.Database = "Elsewhere";
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-name-input]").Input("My laptop");
        cut.Find("[data-testid=conn-save-btn]").Click();
        await AnswerAsync(cut);

        cut.WaitForAssertion(() => Assert.Single(changes));
        Assert.Equal((PersonalConnectionActions.Update, "p1", "My laptop", "Scratch"),
            (changes[0].Action, changes[0].Connection.Id, changes[0].Connection.Name, changes[0].Connection.Database));
    }

    /// <summary>As with a list that is there: Save changes the connection, Connect goes to what was typed.</summary>
    [Theory]
    [InlineData("conn-save-btn")]
    [InlineData("conn-connect-btn")]
    public async Task Another_server_typed_before_the_list_is_there_is_a_change_to_the_own_connection(string button)
    {
        var changes = Changes();
        var cut = await OpenAsync(Own());
        cut.Find("[data-testid=conn-server-input]").Input("newbox");
        cut.Find("[data-testid=conn-password-input]").Input("typed");
        cut.Find($"[data-testid={button}]").Click();
        await AnswerAsync(cut);

        if (button == "conn-save-btn")
            cut.WaitForAssertion(() => Assert.Equal((PersonalConnectionActions.Update, "p1", "newbox"),
                (Assert.Single(changes).Action, changes[0].Connection.Id, changes[0].Connection.Server)));
        else
            cut.WaitForAssertion(() => Assert.Equal(((string?)null, "newbox"), (Assert.Single(_sql.Connected).PersonalConnectionId, _sql.Connected[0].Server)));
    }

    [Fact]
    public async Task Save_waits_for_the_list_that_Try_again_reads()
    {
        var changes = Changes();
        _down = true;
        var cut = await OpenAsync(Own());
        await AnswerAsync(cut);
        cut.WaitForAssertion(() => Assert.True(Shows(cut, "conn-list-failed")));

        _down = false;
        _answer = new TaskCompletionSource();
        cut.Find("[data-testid=conn-list-retry]").Click();
        cut.Find("[data-testid=conn-save-btn]").Click();
        cut.WaitForAssertion(() => Assert.Equal("Reading your connections…", Message(cut)));
        await AnswerAsync(cut);
        cut.WaitForAssertion(() => Assert.Equal((PersonalConnectionActions.Update, "p1"), (Assert.Single(changes).Action, changes[0].Connection.Id)));
    }

    private List<PersonalConnectionRequest> Changes()
    {
        var changes = new List<PersonalConnectionRequest>();
        var answer = _bridge.RequestAnswer!;
        _bridge.RequestAnswer = (type, request) =>
        {
            if (request is not PersonalConnectionRequest change) return answer(type, request);
            changes.Add(change);
            return new PersonalConnectionResponse { Ok = true, Connection = change.Connection };
        };
        return changes;
    }

    [Fact]
    public async Task Save_says_so_when_the_list_it_waits_for_cannot_be_read()
    {
        _down = true;
        var cut = await OpenAsync(Own());
        cut.Find("[data-testid=conn-password-input]").Input("typed");
        cut.Find("[data-testid=conn-save-btn]").Click();
        await AnswerAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal("Your connections could not be read. Try again.", Message(cut)));
        Assert.Null(cut.Find("[data-testid=conn-save-btn]").GetAttribute("aria-disabled"));
        Assert.DoesNotContain(_bridge.Requests, r => r.Type == MessageTypes.PersonalConnectionRequest);
    }

    [Fact]
    public async Task What_a_lost_line_said_about_the_databases_goes_when_the_server_is_back()
    {
        await ReadBeforeAsync();
        _down = true;
        _sql.ListAnswer = _ => Task.FromResult<(bool, IReadOnlyList<string>, string?)>((false, Array.Empty<string>(), "The connection was lost."));
        var cut = await OpenAsync();
        await AnswerAsync(cut);
        cut.WaitForAssertion(() => Assert.True(Shows(cut, "conn-list-failed")));
        Assert.Equal("The connection was lost.", Message(cut));

        _down = false;
        _sql.ListAnswer = _ => Task.FromResult<(bool, IReadOnlyList<string>, string?)>((true, new[] { "Archive", "Sales" }, null));
        await cut.InvokeAsync(() => _bridge.SetState(BridgeState.Open));

        cut.WaitForAssertion(() => Assert.Null(Message(cut)));
        Assert.Equal(2, cut.FindAll("[data-testid=conn-shared-database] option").Count);
    }

    [Fact]
    public async Task An_own_connection_changed_elsewhere_is_filled_in_as_it_is_now_when_nothing_was_typed()
    {
        await ReadBeforeAsync();
        var cut = await OpenAsync(Own());
        Assert.Equal("devbox", Value(cut, "conn-server-input"));
        Assert.Null(Message(cut));

        _own[0] = new PersonalConnectionDto { Id = "p1", Name = "Laptop", Kind = ConnectionKinds.SqlServer, Server = "newbox", Database = "Scratch", Login = "me", RowVersion = 2 };
        await AnswerAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal("Laptop was changed. Check it, then connect.", Message(cut)));
        Assert.Equal("newbox", Value(cut, "conn-server-input"));
    }

    [Fact]
    public async Task A_list_that_cannot_be_read_says_so_and_is_read_when_the_server_is_back()
    {
        _down = true;
        var cut = await OpenAsync();
        await AnswerAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal("Your connections could not be read.", cut.Find("[role=status] [data-testid=conn-list-failed]").TextContent));
        cut.Find("[data-testid=conn-list-retry]").Click();
        cut.WaitForElement("[data-testid=conn-list-retry]");
        Assert.True(Shows(cut, "conn-list-failed"));

        _down = false;
        await cut.InvokeAsync(() => _bridge.SetState(BridgeState.Open));

        cut.WaitForElement("[data-testid=conn-shared-pane]");
        Assert.False(Shows(cut, "conn-list-failed") || Shows(cut, "conn-list-retry"));
    }

    [Fact]
    public async Task A_list_that_cannot_be_read_again_leaves_the_rows_there_are()
    {
        await ReadBeforeAsync();
        _down = true;
        var cut = await OpenAsync();
        await AnswerAsync(cut);

        cut.WaitForAssertion(() => Assert.Equal("The list could not be read again. It may have changed.", cut.Find("[data-testid=conn-list-failed]").TextContent));
        Assert.True(Shows(cut, "conn-shared-s1"));
    }

    /// <summary>The answer comes after the dialog was closed, or after the session ended: nothing opens by itself.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_late_answer_opens_nothing(bool escape)
    {
        var cut = await OpenAsync();
        if (escape) cut.Find("[data-testid=conn-close-btn]").Click();
        else await cut.InvokeAsync(() => _bridge.SetState(BridgeState.SignInRequired));
        Assert.False(Shows(cut, "connection-manager"));

        await AnswerAsync(cut);
        await cut.InvokeAsync(() => { });

        Assert.False(Shows(cut, "connection-manager"));
    }

    [Fact]
    public async Task The_next_account_does_not_see_the_connections_of_the_one_before()
    {
        await ReadBeforeAsync();
        _bridge.SetState(BridgeState.SignInRequired);
        _bridge.SetState(BridgeState.Open);

        var cut = await OpenAsync();

        Assert.False(Shows(cut, "conn-shared-s1"));
        Assert.True(Shows(cut, "conn-list-reading"));
    }

    [Fact]
    public async Task The_kind_asked_for_is_the_kind_shown_when_the_list_is_there()
    {
        _sql.EngineSupportsPostgres = true;
        var cut = await OpenAsync(kind: DatabaseKind.PostgreSql);
        Assert.True(Shows(cut, "conn-no-form"));

        await AnswerAsync(cut);

        cut.WaitForElement("[data-testid=conn-pg-host]");
    }
}
