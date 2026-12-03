using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T047, contracts/web-ui.md §1): each row of the gate's table. With Team mode on and no valid session only the
/// sign-in page renders — the workspace (header, editor, status bar) does not exist on the page; a password change that is
/// due shows the change-password page only; Team mode known but no engine shows the sign-in page saying the server is out
/// of reach; without Team mode the workspace is as before.
/// </summary>
public sealed class TeamGateTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeEngineBridge _bridge = new();
    private readonly FakePageEngine _page = new();

    public TeamGateTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<ITeamAccount>(_team);
        _ctx.Services.AddSingleton<IEngineBridge>(_bridge);
        _ctx.Services.AddSingleton<IPageEngine>(_page);
    }

    public void Dispose() => _ctx.Dispose();

    private IRenderedComponent<TeamGate> Render(TimeSpan? window = null) =>
        _ctx.Render<TeamGate>(p => p
            .Add(x => x.ConnectingWindow, window ?? TimeSpan.FromMinutes(5))
            .AddChildContent("<div data-testid=\"workspace-marker\">workspace</div>"));

    [Fact]
    public void Without_team_mode_the_workspace_renders_as_before()
    {
        _bridge.SetState(BridgeState.Open);

        var cut = Render();

        Assert.NotNull(cut.Find("[data-testid=workspace-marker]"));
        Assert.Empty(cut.FindAll("[data-testid=signin-page]"));
    }

    [Fact]
    public void Team_mode_on_without_a_session_shows_only_the_sign_in_page()
    {
        _team.IsTeamKnown = true;
        _bridge.SetState(BridgeState.SignInRequired);

        var cut = Render();

        Assert.NotNull(cut.Find("[data-testid=signin-page]"));
        Assert.Empty(cut.FindAll("[data-testid=workspace-marker]"));
    }

    [Fact]
    public void While_the_engine_has_not_answered_and_team_mode_is_known_the_connecting_panel_shows()
    {
        _team.IsTeamKnown = true;
        _bridge.SetState(BridgeState.Connecting);

        var cut = Render();

        Assert.Equal("Connecting to the AKML server…", cut.Find("[data-testid=team-connecting]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid=workspace-marker]"));
    }

    [Fact]
    public void A_known_page_engine_also_waits_on_the_connecting_panel()
    {
        _page.Result = new PageEngineResult(PageEngineKind.Engine, new PageEngineInfo("localhost", 59416, "ws"));
        _bridge.SetState(BridgeState.Connecting);

        var cut = Render();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=team-connecting]")));
    }

    [Fact]
    public void Team_mode_known_and_no_engine_after_the_wait_shows_the_server_out_of_reach()
    {
        _team.IsTeamKnown = true;
        _bridge.SetState(BridgeState.Failed);

        var cut = Render(window: TimeSpan.Zero);

        var page = cut.Find("[data-testid=signin-unreachable]");
        Assert.Contains("Can't reach the AKML server. Try again when it's available.", page.TextContent);
        Assert.Empty(cut.FindAll("[data-testid=workspace-marker]"));
    }

    [Fact]
    public void No_team_mode_and_no_engine_keeps_the_workspace()
    {
        _bridge.SetState(BridgeState.Failed);

        var cut = Render(window: TimeSpan.Zero);

        Assert.NotNull(cut.Find("[data-testid=workspace-marker]"));
    }

    [Fact]
    public void A_password_change_that_is_due_shows_only_the_change_password_page()
    {
        _team.As("alice");
        _team.Account!.MustChangePassword = true;
        _bridge.SetState(BridgeState.Open);

        var cut = Render();

        Assert.NotNull(cut.Find("[data-testid=password-change-page]"));
        Assert.Empty(cut.FindAll("[data-testid=workspace-marker]"));
    }

    [Fact]
    public void The_first_sign_in_shows_the_workspace_with_the_one_time_notice()
    {
        _team.As("bob");
        _team.ShowFirstSignInNotice = true;
        _bridge.SetState(BridgeState.Open);

        var cut = Render();

        Assert.NotNull(cut.Find("[data-testid=workspace-marker]"));
        Assert.Contains("Administrators can view your query history and your private saved queries.",
            cut.Find("[data-testid=first-signin-notice]").TextContent);

        cut.Find("[data-testid=first-signin-ok]").Click();

        Assert.Equal(1, _team.NoticeDismissed);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=first-signin-notice]")));
    }

    [Fact]
    public void A_session_ending_while_open_swaps_the_workspace_for_the_sign_in_page()
    {
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render();
        Assert.NotNull(cut.Find("[data-testid=workspace-marker]"));

        _bridge.SetState(BridgeState.SignInRequired);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-page]")));
        Assert.Empty(cut.FindAll("[data-testid=workspace-marker]"));
    }

    // UI review 2026-12-03, R17: a link drop after the workspace was open keeps it mounted (pending grid edits and other
    // component state survive) and covers it, inert, with the reconnect state; the end of the session still swaps it.
    [Theory]
    [InlineData(BridgeState.Reconnecting)]
    [InlineData(BridgeState.Connecting)]
    [InlineData(BridgeState.Failed)]
    [InlineData(BridgeState.Disconnected)]
    public void A_link_drop_after_open_keeps_the_workspace_mounted_under_the_reconnect_state(BridgeState drop)
    {
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var mounts = new MountCounter();
        _ctx.Services.AddSingleton(mounts);
        var cut = _ctx.Render<TeamGate>(p => p
            .Add(x => x.ConnectingWindow, TimeSpan.Zero)
            .AddChildContent<StatefulWorkspace>());
        Assert.Equal(1, mounts.Count);

        _bridge.SetState(drop);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=team-reconnecting]")));
        Assert.NotNull(cut.Find("[data-testid=workspace-marker]"));
        Assert.Equal(1, mounts.Count);
        Assert.True(cut.Find("[data-testid=team-workspace]").HasAttribute("inert"), "nothing behind the reconnect state is reachable");
        Assert.Empty(cut.FindAll("[data-testid=signin-unreachable]"));

        _bridge.SetState(BridgeState.Open);

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=team-reconnecting]")));
        Assert.False(cut.Find("[data-testid=team-workspace]").HasAttribute("inert"));
        Assert.Equal(1, mounts.Count);
    }

    [Fact]
    public void A_session_ending_during_a_link_drop_still_swaps_the_workspace_for_the_sign_in_page()
    {
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        _bridge.SetState(BridgeState.Reconnecting);

        _bridge.SetState(BridgeState.SignInRequired);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-page]")));
        Assert.Empty(cut.FindAll("[data-testid=workspace-marker]"));
    }

    // UI review 2026-12-03, R46: until the page-engine probe answers, the gate shows Connecting (bounded by the window),
    // not the workspace that the probe's answer would then replace.
    [Fact]
    public void Before_the_page_engine_answers_the_workspace_is_not_painted()
    {
        var probe = new PendingPageEngine();
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.Services.AddSingleton<ITeamAccount>(_team);
        ctx.Services.AddSingleton<IEngineBridge>(_bridge);
        ctx.Services.AddSingleton<IPageEngine>(probe);
        _bridge.SetState(BridgeState.Connecting);

        var cut = ctx.Render<TeamGate>(p => p
            .Add(x => x.ConnectingWindow, TimeSpan.FromMinutes(5))
            .AddChildContent("<div data-testid=\"workspace-marker\">workspace</div>"));

        Assert.NotNull(cut.Find("[data-testid=team-connecting]"));
        Assert.Empty(cut.FindAll("[data-testid=workspace-marker]"));

        probe.Answer.SetResult(new PageEngineResult(PageEngineKind.Static));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=workspace-marker]")));
    }

    // UI review 2026-12-03, R48: the import result is a notification, not a paragraph in the app grid's flow.
    [Fact]
    public void The_import_result_is_a_notification_not_a_row_under_the_status_bar()
    {
        var notes = new FakeNotificationService();
        _ctx.Services.AddSingleton<INotificationService>(notes);
        _ctx.Services.AddSingleton<ILegacyImport>(new OfferingImport());
        _team.As("dana");
        _bridge.SetState(BridgeState.Open);
        var cut = Render();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=legacy-import-dialog]")));

        cut.Find("[data-testid=legacy-import-accept]").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=legacy-import-dialog]")));
        Assert.Empty(cut.FindAll("[data-testid=legacy-import-result]"));
        Assert.Contains(("Imported 5 items; 0 skipped.", NotificationKind.Success), notes.Sent);
    }

    internal sealed class MountCounter { public int Count; }

    /// <summary>Stands for the workspace: counts how often it is created, i.e. how often its state would be lost.</summary>
    internal sealed class StatefulWorkspace : ComponentBase
    {
        [Inject] public MountCounter Mounts { get; set; } = default!;

        protected override void OnInitialized() => Mounts.Count++;

        protected override void BuildRenderTree(Microsoft.AspNetCore.Components.Rendering.RenderTreeBuilder builder)
        {
            builder.OpenElement(0, "div");
            builder.AddAttribute(1, "data-testid", "workspace-marker");
            builder.CloseElement();
        }
    }

    private sealed class PendingPageEngine : IPageEngine
    {
        public TaskCompletionSource<PageEngineResult> Answer { get; } = new();
        public PageEngineInfo? PairingPrefill { get; set; }
        public Task<PageEngineResult> GetAsync(CancellationToken ct = default) => Answer.Task;
    }

    private sealed class OfferingImport : ILegacyImport
    {
        public Task<LegacyImportOffer?> PrepareAsync() => Task.FromResult<LegacyImportOffer?>(new LegacyImportOffer(2, 1, 2, 0));
        public Task<LegacyImportResult> ImportAsync() => Task.FromResult(new LegacyImportResult(5, 0));
        public Task DeclineAsync() => Task.CompletedTask;
    }

    // --- the real account service over a page manifest -------------------------------------------------

    [Fact]
    public async Task A_manifest_saying_team_mode_with_an_unreachable_engine_shows_the_server_out_of_reach_without_a_record()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var bridge = new FakeEngineBridge();
        var page = new FakePageEngine { Result = new PageEngineResult(PageEngineKind.Engine, new PageEngineInfo("sql-box", 59417, "wss")) { TeamMode = true } };
        var store = new FakeConnectionStore();
        var userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), store, new InMemoryWebCryptoWrapper());
        await userData.InitializeAsync();
        ctx.Services.AddSingleton<ITeamAccount>(sp => new TeamAccount(bridge, userData, store, sp.GetRequiredService<NavigationManager>(), page));
        ctx.Services.AddSingleton<IEngineBridge>(bridge);
        ctx.Services.AddSingleton<IPageEngine>(page);
        var team = ctx.Services.GetRequiredService<ITeamAccount>();
        await team.InitializeAsync();
        bridge.SetState(BridgeState.Failed);

        var cut = ctx.Render<TeamGate>(p => p.Add(x => x.ConnectingWindow, TimeSpan.Zero).AddChildContent("<div data-testid=\"workspace-marker\"></div>"));

        Assert.True(team.IsTeamKnown);
        Assert.NotNull(cut.Find("[data-testid=signin-unreachable]"));
    }

    [Fact]
    public async Task A_manifest_without_team_mode_keeps_the_workspace()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var bridge = new FakeEngineBridge();
        var page = new FakePageEngine { Result = new PageEngineResult(PageEngineKind.Engine, new PageEngineInfo("sql-box", 59417, "wss")) };
        var store = new FakeConnectionStore();
        var userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), store, new InMemoryWebCryptoWrapper());
        await userData.InitializeAsync();
        ctx.Services.AddSingleton<ITeamAccount>(sp => new TeamAccount(bridge, userData, store, sp.GetRequiredService<NavigationManager>(), page));
        ctx.Services.AddSingleton<IEngineBridge>(bridge);
        ctx.Services.AddSingleton<IPageEngine>(page);
        var team = ctx.Services.GetRequiredService<ITeamAccount>();
        await team.InitializeAsync();
        bridge.SetState(BridgeState.Failed);

        var cut = ctx.Render<TeamGate>(p => p.Add(x => x.ConnectingWindow, TimeSpan.Zero).AddChildContent("<div data-testid=\"workspace-marker\"></div>"));

        Assert.False(team.IsTeamKnown);
        Assert.NotNull(cut.Find("[data-testid=workspace-marker]"));
    }
}
