using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Settings;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, LN-1: a connection of the person's own whose save or delete got no answer may have been saved or deleted. The dialog says
/// so, the list is read again when the connection is back, and the next Save goes on with the connection the first one made: there
/// were two of them.
/// </summary>
public sealed class OwnConnectionLostAnswerTests : BunitContext
{
    private readonly FakeEngineBridge _bridge = new();
    private readonly FakeTeamAccount _account = new();
    private readonly ConnectionManagerController _controller = new();
    private readonly FakeNotificationService _notes = new();
    private readonly TeamConnections _team;
    private readonly TeamSavedSqlConnectionStore _store;

    // The server.
    private readonly List<PersonalConnectionDto> _saved = new();
    private int _lose;
    private bool _reaches = true;
    private bool _down;
    private int _ids;

    public OwnConnectionLostAnswerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _bridge.SetState(BridgeState.Open);
        _bridge.RequestAnswer = Answer;
        _account.As("dev", TeamPermissions.Work.ToArray());
        _team = new TeamConnections(_bridge);
        _store = new TeamSavedSqlConnectionStore(new SavedSqlConnectionStore(new InMemoryIndexedDbAdapter()), _account, _team);
        Services.AddSingleton<ISqlConnectionService>(new FakeSaveConnectionService { ActiveSession = new SqlSessionState("tab-1") });
        Services.AddSingleton<ITeamAccount>(_account);
        Services.AddSingleton<ITeamConnections>(_team);
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton<ISavedSqlConnectionStore>(_store);
        Services.AddSingleton<IConnectionManagerController>(_controller);
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(_notes);
    }

    private object? Answer(int type, object request)
    {
        if (_down) throw new InvalidOperationException("Bridge is not open.");
        if (type == MessageTypes.ConnectionsListRequest)
            return new ConnectionsListResponse { CanAddPersonal = true, Personal = _saved.Select(Copy).ToArray() };
        if (request is not PersonalConnectionRequest change) return null;
        var lost = _lose > 0 && _lose-- > 0;
        var reply = !lost || _reaches ? Change(change) : null;
        if (!lost) return reply;
        _down = true;
        _bridge.SetState(BridgeState.Reconnecting);
        throw new EngineLinkLostException("Bridge disconnected.", sent: true);
    }

    private PersonalConnectionResponse Change(PersonalConnectionRequest request)
    {
        var stored = _saved.FirstOrDefault(c => c.Id == request.Connection.Id);
        switch (request.Action)
        {
            case PersonalConnectionActions.Add:
                stored = Copy(request.Connection);
                (stored.Id, stored.RowVersion) = ("p" + ++_ids, 1);
                _saved.Add(stored);
                return new PersonalConnectionResponse { Ok = true, Connection = Copy(stored) };
            case PersonalConnectionActions.Update when stored == null:
                return new PersonalConnectionResponse { Problems = new[] { "The connection was not found." } };
            case PersonalConnectionActions.Update when stored.RowVersion != request.Connection.RowVersion:
                return new PersonalConnectionResponse { Problems = new[] { "Someone else changed this connection. Reload it and try again." } };
            case PersonalConnectionActions.Update:
                _saved.Remove(stored);
                stored = Copy(request.Connection);
                stored.RowVersion++;
                _saved.Add(stored);
                return new PersonalConnectionResponse { Ok = true, Connection = Copy(stored) };
            default:
                _saved.RemoveAll(c => c.Id == request.Connection.Id);
                return new PersonalConnectionResponse { Ok = true };
        }
    }

    private static PersonalConnectionDto Copy(PersonalConnectionDto c) => new()
    {
        Id = c.Id, Name = c.Name, Kind = c.Kind, Server = c.Server, Port = c.Port, Database = c.Database, WindowsAuth = c.WindowsAuth, Login = c.Login,
        Options = c.Options, RowVersion = c.RowVersion, HasRememberedPassword = c.HasRememberedPassword,
    };

    private void Back()
    {
        _down = false;
        _bridge.SetState(BridgeState.Open);
    }

    private static SavedSqlConnection Typed(string name = "Laptop") =>
        new() { Name = name, Server = "localhost", Database = "", WindowsAuth = false, Login = "sa" };

    // ── the store ───────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Adding_again_after_a_lost_answer_makes_one_connection(bool reached)
    {
        await _store.AddAsync(Typed());   // there before: a second one like it is wanted
        await _store.ListAsync();
        (_lose, _reaches) = (1, reached);

        var lost = await Assert.ThrowsAsync<UnsettledChangeException>(() => _store.AddAsync(Typed()));
        Assert.Equal("The connection was lost before the AKML server answered. The connection may have been saved. Save again to be sure; there will not be two.", lost.Message);

        // Pressed while the server cannot be reached: nothing is sent, and the message is as true as before.
        var still = await Assert.ThrowsAsync<UnsettledChangeException>(() => _store.AddAsync(Typed()));
        Assert.Equal(lost.Message, still.Message);

        _down = false;   // the next press comes before the page has read the list
        var row = Typed();
        await _store.AddAsync(row);

        Assert.Equal(2, _saved.Count);
        Assert.Equal((_saved[^1].Id, _saved[^1].RowVersion), (row.Id, row.RowVersion));
        Assert.Equal(reached, (await lost.Settled).Made);
    }

    [Fact]
    public async Task Another_connection_added_after_a_lost_one_is_another()
    {
        _lose = 1;
        await Assert.ThrowsAsync<UnsettledChangeException>(() => _store.AddAsync(Typed()));
        Back();

        await _store.AddAsync(Typed("Desktop"));

        Assert.Equal(new[] { "Laptop", "Desktop" }, _saved.Select(c => c.Name));
    }

    /// <summary>It is one's own change, not one of another window.</summary>
    [Fact]
    public async Task Changing_again_after_a_lost_answer_is_no_conflict()
    {
        var row = Typed();
        await _store.AddAsync(row);
        row.Name = "Laptop 2";
        _lose = 1;
        await Assert.ThrowsAsync<UnsettledChangeException>(() => _store.UpdateAsync(row));
        _down = false;
        row.Name = "Laptop 3";

        await _store.UpdateAsync(row);

        Assert.Equal(("Laptop 3", 3), (_saved.Single().Name, _saved.Single().RowVersion));
    }

    [Fact]
    public async Task A_change_of_somebody_else_after_a_lost_answer_is_still_a_conflict()
    {
        var row = Typed();
        await _store.AddAsync(row);
        (_lose, _reaches) = (1, false);
        await Assert.ThrowsAsync<UnsettledChangeException>(() => _store.UpdateAsync(row));
        _saved.Single().Name = "Theirs";
        _saved.Single().RowVersion++;
        _down = false;

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => _store.UpdateAsync(row));

        Assert.StartsWith("Someone else changed", refused.Message);
    }

    // ── the dialog ──────────────────────────────────────────────────────────────────────────────────────────

    private static string? Message(IRenderedComponent<IComponent> cut) => cut.FindAll("[data-testid=conn-message]").FirstOrDefault()?.TextContent.Trim();

    private async Task<IRenderedComponent<ConnectionManagerModal>> OpenAsync()
    {
        var cut = Render<ConnectionManagerModal>();
        await cut.InvokeAsync(() => _controller.Open());
        cut.WaitForElement("[data-testid=connection-manager]");
        return cut;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_form_goes_on_with_the_connection_a_lost_save_made(bool reached)
    {
        var cut = await OpenAsync();
        cut.Find("#conn-name").Input("Laptop");
        (_lose, _reaches) = (1, reached);

        cut.Find("[data-testid=conn-save-btn]").Click();
        cut.WaitForAssertion(() => Assert.StartsWith(LostAnswer.Text, Message(cut)));
        await cut.InvokeAsync(Back);

        cut.WaitForAssertion(() => Assert.Equal(reached ? "Saved." : "The connection was lost before this was saved. Save it again.", Message(cut)));
        cut.WaitForAssertion(() => Assert.Equal(reached ? 1 : 0, cut.FindAll(".akml-connmgr-row.selected").Count));
        cut.Find("[data-testid=conn-save-btn]").Click();
        cut.WaitForAssertion(() => Assert.Equal("Saved.", Message(cut)));
        Assert.Single(_saved);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_delete_is_settled_when_the_connection_is_back(bool reached)
    {
        await _store.AddAsync(Typed());
        var cut = await OpenAsync();
        cut.Find("[data-testid=conn-personal-p1]").Click();
        (_lose, _reaches) = (1, reached);

        cut.Find("[data-testid=conn-delete-btn]").Click();
        cut.WaitForAssertion(() => Assert.Equal(LostAnswer.OfOwnConnection(PersonalConnectionActions.Remove), Message(cut)));
        await cut.InvokeAsync(Back);

        cut.WaitForAssertion(() => Assert.Equal(reached ? "Deleted." : "The connection was lost before it was deleted. Delete it again.", Message(cut)));
        cut.WaitForAssertion(() => Assert.Equal(reached ? 0 : 1, cut.FindAll("[data-testid=conn-personal-p1]").Count));
    }

    /// <summary>The dialog was closed: the result is still said.</summary>
    [Fact]
    public async Task What_became_of_a_lost_save_is_said_after_the_dialog_was_closed()
    {
        var cut = await OpenAsync();
        cut.Find("#conn-name").Input("Laptop");
        _lose = 1;
        cut.Find("[data-testid=conn-save-btn]").Click();
        cut.WaitForAssertion(() => Assert.StartsWith(LostAnswer.Text, Message(cut)));
        cut.Find("[data-testid=connection-manager]").KeyDown("Escape");

        await cut.InvokeAsync(Back);

        cut.WaitForAssertion(() => Assert.Equal(("Saved the connection “Laptop”.", NotificationKind.Success), _notes.Sent.Single()));
    }

    // ── Settings › Connections ──────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_in_Settings_is_settled_too(bool reached)
    {
        await _store.AddAsync(Typed());
        using var host = new SettingsPageHost();
        host.Ctx.Services.AddSingleton<ITeamAccount>(_account);
        host.Ctx.Services.AddSingleton<ITeamConnections>(_team);
        host.Ctx.Services.AddSingleton<ISavedSqlConnectionStore>(_store);
        host.Bridge.SetState(BridgeState.Open);
        var cut = host.Open("settings/connections");
        cut.WaitForElement("[data-testid=saved-connection-p1]");
        (_lose, _reaches) = (1, reached);

        cut.Find("[data-testid=saved-connection-delete-p1]").Click();
        cut.WaitForAssertion(() => Assert.Equal("“Laptop”: " + LostAnswer.OfOwnConnection(PersonalConnectionActions.Remove), host.Notifications.Staying.Single().Text));
        await cut.InvokeAsync(Back);

        cut.WaitForAssertion(() => Assert.Equal(reached ? "Deleted the saved connection “Laptop”."
            : "“Laptop” was not deleted, because the connection was lost first. Delete it again.", host.Notifications.Sent[^1].Text));
        Assert.Empty(host.Notifications.Staying);   // the first message is over
        cut.WaitForAssertion(() => Assert.Equal(reached ? 0 : 1, cut.FindAll("[data-testid=saved-connection-p1]").Count));
        if (reached) return;

        // The review: the red words stood beside "Deleted …" when the second try had worked.
        var failed = host.Notifications.Sent[^1];
        host.Notifications.Staying.Add(failed);   // an error stays until it is dismissed
        cut.WaitForAssertion(() => Assert.Null(cut.Find("[data-testid=saved-connection-delete-p1]").GetAttribute("aria-disabled")));
        cut.Find("[data-testid=saved-connection-delete-p1]").Click();
        cut.WaitForAssertion(() => Assert.Equal("Deleted the saved connection “Laptop”.", host.Notifications.Sent[^1].Text));
        Assert.Empty(host.Notifications.Staying);
    }
}
