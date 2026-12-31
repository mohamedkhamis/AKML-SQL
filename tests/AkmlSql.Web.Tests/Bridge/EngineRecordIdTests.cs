using System;
using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Bridge;

/// <summary>
/// UI test 2026-12-29, SI-3: an account's data in this browser is kept under the engine record's id. Removing the engine in
/// Settings and signing in again made a record with another id, and every unsaved query tab was out of reach.
/// </summary>
public sealed class EngineRecordIdTests : BunitContext
{
    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly FakeEngineBridge _bridge = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakePageEngine _page = new();
    private readonly ConnectionStore _store;
    private readonly BrowserUserData _userData;

    public EngineRecordIdTests()
    {
        _store = new ConnectionStore(_db);
        _userData = new BrowserUserData(_db, _store, new InMemoryWebCryptoWrapper());
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton<IConnectionStore>(_store);
        Services.AddSingleton<IPairingTokenVault>(new FakePairingTokenVault());
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Services.AddSingleton<IPageEngine>(_page);
        Services.AddSingleton<IBrowserUserData>(_userData);
        JSInterop.SetupModule("./js/akml-ui.js").Mode = JSRuntimeMode.Loose;   // CN-19: the focus after a row or the form is gone
    }

    private Task AddAsync(string id, string host, int port = 47424) => _store.AddAsync(new EngineConnection { Id = id, Name = host, Host = host, Port = port });

    [Fact]
    public async Task A_removed_engine_gets_its_id_back_by_any_name_of_this_computer()
    {
        await AddAsync("first", "localhost");
        await _store.RemoveAsync("first");

        Assert.Empty(await _store.ListAsync());
        Assert.Equal("first", await _store.IdForAddressAsync("LOCALHOST", 47424));
        Assert.Equal("first", await _store.IdForAddressAsync("127.0.0.1", 47424));
        Assert.NotEqual("first", await _store.IdForAddressAsync("localhost", 47425));
        Assert.NotEqual("first", await _store.IdForAddressAsync("sql-box", 47424));
    }

    [Fact]
    public async Task An_id_a_record_has_now_is_not_given_to_a_second_one()
    {
        await AddAsync("first", "localhost");
        await _store.RemoveAsync("first");
        await AddAsync("first", "localhost");

        Assert.NotEqual("first", await _store.IdForAddressAsync("127.0.0.1", 47424));
    }

    [Fact]
    public async Task The_page_finds_its_own_engine_again_under_the_same_id()
    {
        _page.Result = new(PageEngineKind.Engine, new("localhost", 47424, "ws"));
        await AddAsync("first", "localhost");
        await _store.RemoveAsync("first");

        await using var auto = new EngineAutoConnect(_bridge, _store, new FakePairingTokenVault(), new FakeDiagnosticsRingBuffer(), _page, _userData);
        await auto.StartAsync();

        Assert.Equal("first", Assert.Single(await _store.ListAsync()).Id);
        Assert.Equal("first", await _store.GetActiveIdAsync());
    }

    [Fact]
    public async Task Adding_a_removed_engine_by_hand_gives_it_the_same_id_and_a_listed_one_keeps_its_one_record()
    {
        await AddAsync("first", "127.0.0.1");
        await _store.RemoveAsync("first");

        Pair("127.0.0.1", 47424, name: "Again");
        Assert.Equal(("first", "Again"), await OnlyRecordAsync());

        Pair("127.0.0.1", 47424, name: "");
        Assert.Equal(("first", "Again"), await OnlyRecordAsync());
    }

    private async Task<(string Id, string Name)> OnlyRecordAsync()
    {
        var record = Assert.Single(await _store.ListAsync());
        return (record.Id, record.Name);
    }

    private void Pair(string host, int port, string name)
    {
        var cut = Render<ConnectionPickerComponent>();
        cut.FindAll("button").First(b => b.TextContent.Trim() == "Add").Click();
        cut.Find("[data-testid=engine-add-name]").Change(name);
        cut.Find("[data-testid=engine-add-host]").Input(host);
        cut.Find("[data-testid=engine-add-port]").Change(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        cut.Find("[data-testid=engine-add-pair]").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=engine-add-pair]")));
    }

    /// <summary>The dialog says what becomes of the person's tabs; the token goes, so a reload asks for the sign-in.</summary>
    [Fact]
    public async Task Removing_a_team_engine_keeps_the_accounts_data_and_forgets_its_sign_in()
    {
        await AddAsync("first", "localhost");
        await _store.SetActiveIdAsync("first");
        await _userData.InitializeAsync();
        await _userData.SaveSignInAsync("first", "u1", "ana", "token-1");
        _page.Result = new(PageEngineKind.Engine, new("localhost", 47424, "ws"));
        _bridge.SetState(BridgeState.Open);
        var cut = Render<ConnectionPickerComponent>();
        cut.WaitForAssertion(() => cut.Find("[data-testid=engine-remove-first]"));

        cut.Find("[data-testid=engine-remove-first]").Click();

        var details = Assert.Single(_dialogs.Confirms).Details!;
        Assert.Contains(details, d => d.EndsWith("the page finds this engine again by itself.", StringComparison.Ordinal));
        Assert.Contains(details, d => d.StartsWith("You sign in again to use it. The query tabs", StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=engine-remove-first]")));
        var record = await _userData.GetRecordAsync("first");
        Assert.Null(record!.WrappedToken);
        Assert.Equal("u1", record.UserId);
    }

    [Fact]
    public async Task An_engine_nobody_signed_in_to_says_nothing_about_accounts()
    {
        await AddAsync("first", "localhost");
        _dialogs.ConfirmAnswer = _ => false;
        var cut = Render<ConnectionPickerComponent>();
        cut.WaitForAssertion(() => cut.Find("[data-testid=engine-remove-first]"));

        cut.Find("[data-testid=engine-remove-first]").Click();

        Assert.Null(Assert.Single(_dialogs.Confirms).Details);
        Assert.Single(await _store.ListAsync());
    }
}
