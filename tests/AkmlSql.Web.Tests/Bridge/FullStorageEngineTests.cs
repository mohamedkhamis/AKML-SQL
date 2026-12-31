using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Settings;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Bridge;

/// <summary>
/// UI test 2026-12-29, CA-4: the engines of Settings › Connections in a browser that stores nothing more. Connect and Pair showed the
/// browser's own words ("QuotaExceededError: …", "AbortError: …"), Connect although the page was connected, and Re-pair had deleted the
/// old pairing by then. A browser refuses at once, or when the write is to be completed.
/// </summary>
public sealed class FullStorageEngineTests : BunitContext
{
    private const string Quota = "QuotaExceededError: The current transaction exceeded its quota limitations.";
    private const string Aborted = "AbortError: The write was not stored.";

    private readonly RecordingIndexedDbAdapter _db = new();
    private readonly NotificationService _notes = new();
    private readonly FakeEngineBridge _bridge = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly PairingTokenVault _vault;
    private readonly ConnectionStore _store;

    public FullStorageEngineTests()
    {
        JSInterop.SetupModule("./js/akml-ui.js").Mode = JSRuntimeMode.Loose;
        _vault = new PairingTokenVault(_db, new InMemoryWebCryptoWrapper());
        _store = new ConnectionStore(_db, null, new SettingsStorage(_db, _notes));
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton<IConnectionStore>(_store);
        Services.AddSingleton<IPairingTokenVault>(_vault);
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<INotificationService>(_notes);
    }

    private async Task TwoEnginesAsync()
    {
        await _store.AddAsync(new EngineConnection { Id = "first", Name = "First", Host = "localhost", Port = 47291 });
        await _vault.StoreAsync("second", "old-token", DateTimeOffset.UtcNow.AddDays(60));
        await _store.AddAsync(new EngineConnection { Id = "second", Name = "Second", Host = "sql-box", Port = 47291, IsLocalhost = false, BearerTokenWrappedRef = "second" });
        await _store.SetActiveIdAsync("first");
        _bridge.SetState(BridgeState.Open);
    }

    [Theory]
    [InlineData(Quota)]
    [InlineData(Aborted)]
    public async Task Connect_to_another_engine_works_for_this_visit(string refusal)
    {
        await TwoEnginesAsync();
        var cut = Render<ConnectionPickerComponent>();
        _db.Refusal = refusal;

        cut.WaitForElement("[data-testid=engine-connect-second]").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=engine-connected-second]")));
        Assert.DoesNotContain("Error:", cut.Markup);
        Assert.Empty(cut.FindAll("[role=alert]"));
        Assert.Equal(refusal == Quota ? SettingsStorage.FullText : SettingsStorage.OtherText, Assert.Single(_notes.Visible).Text);
        Assert.Equal("first", await new ConnectionStore(_db).GetActiveIdAsync());   // the next visit
    }

    [Theory]
    [InlineData(Quota, "This browser's storage is full, so “Third” was not saved.")]
    [InlineData(Aborted, "This browser could not store “Third”. Try again.")]
    public async Task Pair_says_that_the_engine_was_not_saved(string refusal, string said)
    {
        await TwoEnginesAsync();
        var cut = Render<ConnectionPickerComponent>();
        cut.Find("[data-testid=engine-add]").Click();
        cut.Find("[data-testid=engine-add-name]").Change("Third");
        cut.Find("[data-testid=engine-add-host]").Input("localhost");
        cut.Find("[data-testid=engine-add-port]").Change("48000");
        _db.Refusal = refusal;

        cut.Find("[data-testid=engine-add-pair]").Click();

        cut.WaitForAssertion(() => Assert.Equal(said, cut.Find("[data-testid=engine-add-error]").TextContent.Trim()));
    }

    [Theory]
    [InlineData(Quota)]
    [InlineData(Aborted)]
    public async Task A_new_pairing_that_cannot_be_stored_leaves_the_old_one(string refusal)
    {
        await TwoEnginesAsync();
        _bridge.Answer = (_, _) => new() { Status = HandshakeStatus.Ok, NewBearerToken = "new-token" };
        _dialogs.PromptAnswer = _ => "123456";
        var cut = Render<ConnectionPickerComponent>();
        _db.Refusal = refusal;
        _db.RefusesDeletes = false;   // a full browser still deletes

        cut.WaitForElement("[data-testid=engine-repair-second]").Click();

        cut.WaitForAssertion(() => Assert.Contains("the pairing with this engine", cut.Find("[role=alert]").TextContent));
        Assert.DoesNotContain("Error:", cut.Markup);
        Assert.Equal("old-token", await _vault.RetrieveAsync("second"));
    }

    [Fact]
    public async Task An_engine_removed_in_another_window_is_not_dialled()
    {
        await TwoEnginesAsync();
        var cut = Render<ConnectionPickerComponent>();
        var button = cut.WaitForElement("[data-testid=engine-connect-second]");
        await new ConnectionStore(_db).RemoveAsync("second");

        button.Click();

        cut.WaitForAssertion(() => Assert.Contains("“Second” was removed in another window.", cut.Find("[role=alert]").TextContent));
        Assert.Empty(cut.FindAll("[data-testid=engine-connect-second]"));
        Assert.Empty(_bridge.Handshakes);
        Assert.Equal("first", await _store.GetActiveIdAsync());
    }

    /// <summary>The page is connected: "No engine answered" was said of an engine whose record could not be stored.</summary>
    [Fact]
    public async Task The_engine_on_this_computer_is_used_although_its_record_cannot_be_stored()
    {
        _db.Refusal = Quota;
        await using var auto = new EngineAutoConnect(_bridge, _store, _vault, new FakeDiagnosticsRingBuffer());

        var result = await auto.PairLocalEngineAsync();

        Assert.True(result.Ok);
        Assert.Single(_bridge.Handshakes);
    }
}
