using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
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
