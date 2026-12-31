using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Bridge;

/// <summary>
/// UI review 2026-12-03, PS13: removing the engine this page is using left "No connections yet" on screen while the
/// status bar said the engine was connected. The confirmation now says the page is using it, and the empty list says
/// the page is still connected to its engine. PS2/TH2: the active row's text follows the selection pair.
/// </summary>
public sealed class ConnectionPickerInUseTests : BunitContext
{
    private readonly FakeEngineBridge _bridge = new();
    private readonly IConnectionStore _store = new ConnectionStore(new InMemoryIndexedDbAdapter());
    private readonly FakeDialogService _dialogs = new();

    public ConnectionPickerInUseTests()
    {
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton(_store);
        Services.AddSingleton<IPairingTokenVault>(new FakePairingTokenVault());
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
    }

    private async Task<EngineConnection> AddAsync(string name, bool active)
    {
        var c = new EngineConnection { Name = name, Host = "localhost", Port = 47424, IsLocalhost = true };
        await _store.AddAsync(c);
        if (active) await _store.SetActiveIdAsync(c.Id);
        return c;
    }

    [Fact]
    public async Task Removing_the_engine_this_page_is_using_says_so()
    {
        var c = await AddAsync("This computer", active: true);
        _bridge.SetState(BridgeState.Open);
        _dialogs.ConfirmAnswer = _ => false;
        var cut = Render<ConnectionPickerComponent>();

        cut.WaitForAssertion(() => cut.Find($"[data-testid='engine-remove-{c.Id}']"));
        cut.Find($"[data-testid='engine-remove-{c.Id}']").Click();

        var request = Assert.Single(_dialogs.Confirms);
        Assert.NotNull(request.Details);
        Assert.Contains(request.Details!, d => d.Contains("This page is using this engine"));
    }

    [Fact]
    public async Task Removing_an_engine_the_page_is_not_using_does_not_say_so()
    {
        var c = await AddAsync("Spare", active: false);
        _bridge.SetState(BridgeState.Open);
        _dialogs.ConfirmAnswer = _ => false;
        var cut = Render<ConnectionPickerComponent>();

        cut.WaitForAssertion(() => cut.Find($"[data-testid='engine-remove-{c.Id}']"));
        cut.Find($"[data-testid='engine-remove-{c.Id}']").Click();

        var request = Assert.Single(_dialogs.Confirms);
        Assert.DoesNotContain(request.Details ?? System.Array.Empty<string>(), d => d.Contains("This page is using"));
    }

    // UI test 2026-12-29, CN-19: on the first load after the removal the page found its engine again, and the list stayed empty.
    [Fact]
    public async Task An_engine_recorded_while_the_list_is_shown_appears_in_it()
    {
        _bridge.SetState(BridgeState.Open);
        var cut = Render<ConnectionPickerComponent>();
        cut.WaitForAssertion(() => Assert.Contains("still connected", cut.Find(".akml-connections-empty").TextContent));

        var c = await AddAsync("This computer", active: true);

        cut.WaitForAssertion(() => cut.Find($"[data-testid='engine-remove-{c.Id}']"));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".akml-connections-row-active")));
    }

    // UI test 2026-12-29, CN-19: the pressed button leaves with its row (or with the form), and the keyboard was left on the page body.
    [Fact]
    public async Task The_keyboard_goes_to_Add_when_the_pressed_button_went_away()
    {
        var ui = JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var c = await AddAsync("Spare", active: false);
        _dialogs.ConfirmAnswer = _ => false;
        var cut = Render<ConnectionPickerComponent>();
        cut.WaitForAssertion(() => cut.Find($"[data-testid='engine-remove-{c.Id}']"));

        cut.Find($"[data-testid='engine-remove-{c.Id}']").Click();
        Assert.Empty(ui.Invocations["focusIfLost"]);

        _dialogs.ConfirmAnswer = _ => true;
        cut.Find($"[data-testid='engine-remove-{c.Id}']").Click();
        cut.WaitForAssertion(() => Assert.Single(ui.Invocations["focusIfLost"]));

        cut.Find("[data-testid='engine-add']").Click();
        cut.Find("[data-testid='engine-add-cancel']").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, ui.Invocations["focusIfLost"].Count));
    }

    // UI test 2026-12-29, ER-7 (R44): the sign-in was kept for the engine, and going back to that engine asked for the password.
    // A reload starts on that engine for good, so it is asked first: its sign-in can have ended (the account was disabled).
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    public async Task An_engine_this_browser_is_signed_in_to_is_opened_with_that_sign_in(bool signedIn, bool accepted, bool opened)
    {
        var db = new InMemoryIndexedDbAdapter();
        var crypto = new InMemoryWebCryptoWrapper();
        var userData = new BrowserUserData(db, _store, crypto);
        Services.AddSingleton<IBrowserUserData>(userData);
        var asked = new System.Collections.Generic.List<string?>();
        Services.AddSingleton<IKeptSignIn>(new KeptSignIn(userData, crypto,
            () => KeptSignInTests.Engine(token => { asked.Add(token); return accepted; }), new FakeDiagnosticsRingBuffer()));
        var own = await AddAsync("This computer", active: true);
        var team = await AddAsync("Team engine", active: false);
        await userData.InitializeAsync();
        await userData.SaveSignInAsync(team.Id, "u1", "dev", "token");
        if (!signedIn) await userData.ClearSignInAsync(team.Id);
        await db.SetTabSignedOutAsync(true);   // from the last sign-out in this tab; a start with it ignores the kept sign-in
        _bridge.Answer = (_, _) => new() { Status = AkmlSql.Core.Ipc.Messages.HandshakeStatus.SignInRequired };
        var nav = Services.GetRequiredService<BunitNavigationManager>();
        var cut = Render<ConnectionPickerComponent>();
        cut.WaitForAssertion(() => cut.Find($"[data-testid='engine-connect-{team.Id}']"));

        cut.Find($"[data-testid='engine-connect-{team.Id}']").Click();

        cut.WaitForAssertion(() => Assert.True(nav.History.Any(h => h.Options.ForceLoad) || _bridge.Handshakes.Count == 1));
        Assert.Equal(opened, nav.History.Any(h => h.Options.ForceLoad));
        Assert.Equal(opened ? team.Id : own.Id, await _store.GetActiveIdAsync());
        Assert.Equal(!opened, await db.IsTabSignedOutAsync());
        Assert.Equal(signedIn ? new[] { "token" } : System.Array.Empty<string>(), asked);
        Assert.Equal(opened ? 0 : 1, _bridge.Handshakes.Count);   // the page's own bridge goes only to the sign-in page
    }

    /// <summary>RT-30: the browser asked about unsaved work when the page was already set to the other engine. After "Stay" the list and the
    /// next start were on that engine.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unsaved_work_is_asked_about_before_the_page_goes_to_the_other_engine(bool goesOn)
    {
        var userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), _store, new InMemoryWebCryptoWrapper());
        Services.AddSingleton<IBrowserUserData>(userData);
        var kept = new SlowKeptSignIn();
        kept.Answer.SetResult(true);
        Services.AddSingleton<IKeptSignIn>(kept);
        var edits = new UnappliedEdits();
        edits.Hold(this, "the AI agent");
        Services.AddSingleton<IUnappliedEdits>(edits);
        _dialogs.ConfirmAnswer = _ => goesOn;
        var own = await AddAsync("This computer", active: true);
        var team = await AddAsync("Team engine", active: false);
        _bridge.SetState(BridgeState.Open);
        var nav = Services.GetRequiredService<BunitNavigationManager>();
        var cut = Render<ConnectionPickerComponent>();
        cut.WaitForAssertion(() => cut.Find($"[data-testid='engine-connect-{team.Id}']"));

        cut.Find($"[data-testid='engine-connect-{team.Id}']").Click();

        cut.WaitForAssertion(() => Assert.DoesNotContain("Connecting to", cut.Markup));
        Assert.Contains("the AI agent", Assert.Single(_dialogs.Confirms).Message);
        Assert.Equal(goesOn, nav.History.Any(h => h.Options.ForceLoad));
        Assert.Equal(goesOn, edits.IsLeaving);   // nothing asks a second time
        Assert.Equal(goesOn ? team.Id : own.Id, await _store.GetActiveIdAsync());
    }

    [Fact]
    public async Task A_second_press_while_the_engine_is_asked_does_nothing_and_an_engine_that_is_away_leaves_the_page_where_it_is()
    {
        var userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), _store, new InMemoryWebCryptoWrapper());
        Services.AddSingleton<IBrowserUserData>(userData);
        var kept = new SlowKeptSignIn();
        Services.AddSingleton<IKeptSignIn>(kept);
        var own = await AddAsync("This computer", active: true);
        var team = await AddAsync("Team engine", active: false);
        _bridge.SetState(BridgeState.Open);
        var cut = Render<ConnectionPickerComponent>();
        cut.WaitForAssertion(() => cut.Find($"[data-testid='engine-connect-{team.Id}']"));

        cut.Find($"[data-testid='engine-connect-{team.Id}']").Click();
        cut.WaitForAssertion(() => Assert.Contains("Connecting to", cut.Markup));
        cut.Find($"[data-testid='engine-connect-{team.Id}']").Click();
        Assert.Equal(1, kept.Asked);

        kept.Answer.SetException(new Microsoft.JSInterop.JSException("WebSocket did not open"));
        cut.WaitForAssertion(() => cut.Find(".akml-connections-diagnosis"));
        Assert.Empty(_bridge.Handshakes);
        Assert.Equal(BridgeState.Open, _bridge.State);
        Assert.Equal(own.Id, await _store.GetActiveIdAsync());
    }

    private sealed class SlowKeptSignIn : IKeptSignIn
    {
        public int Asked { get; private set; }
        public TaskCompletionSource<bool> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<bool> IsAcceptedAsync(EngineConnection engine, string? bearerToken, System.Threading.CancellationToken ct)
        {
            Asked++;
            return Answer.Task.WaitAsync(ct);
        }
    }

    [Fact]
    public void An_empty_list_while_the_engine_is_connected_says_the_page_still_uses_it()
    {
        _bridge.SetState(BridgeState.Open);
        var cut = Render<ConnectionPickerComponent>();

        var empty = cut.Find(".akml-connections-empty");
        Assert.DoesNotContain("No connections yet", empty.TextContent);
        Assert.Contains("still connected", empty.TextContent);
    }

    [Fact]
    public void An_empty_list_without_an_engine_keeps_the_first_run_text()
    {
        var cut = Render<ConnectionPickerComponent>();

        Assert.Contains("No connections yet", cut.Find(".akml-connections-empty").TextContent);
    }

    [Fact]
    public void The_active_row_sets_its_text_from_the_selection_pair_in_high_contrast()
    {
        var cut = Render<ConnectionPickerComponent>();
        var css = string.Join("\n", cut.FindAll("style").Select(s => s.TextContent));

        Assert.Contains("[data-akml-theme=\"high-contrast\"] .akml-connections-row-active", css);
        Assert.Contains("--akml-text-onaccent", css[css.IndexOf("[data-akml-theme=\"high-contrast\"] .akml-connections-row-active")..]);
    }
}
