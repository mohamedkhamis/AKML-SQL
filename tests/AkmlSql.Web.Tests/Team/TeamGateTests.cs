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

    /// <summary>UI test 2026-12-29, RT-5: the first two seconds show "Connecting…" until there is an answer, and only until then.</summary>
    [Fact]
    public async Task Without_team_mode_a_new_attempt_does_not_take_the_open_workspace_away()
    {
        _page.Result = new PageEngineResult(PageEngineKind.Engine, new PageEngineInfo("localhost", 59416, "ws"));
        _bridge.SetState(BridgeState.Connecting);
        var cut = Render();
        cut.WaitForElement("[data-testid=team-connecting]");
        await cut.InvokeAsync(() => _bridge.SetState(BridgeState.Open));
        cut.WaitForElement("[data-testid=workspace-marker]");

        await cut.InvokeAsync(() => _bridge.SetState(BridgeState.Connecting));
        await cut.InvokeAsync(() => { });

        Assert.Single(cut.FindAll("[data-testid=workspace-marker]"));
        Assert.Empty(cut.FindAll("[data-testid=team-connecting]"));
    }

    // UI test 2026-12-29, SI-14: js/akml-ui.js finds the workspace by this class to know that somebody worked here. Without it
    // the sign-in page that comes in place of the work gives its password box the focus, and typed SQL becomes a sign-in.
    [Fact]
    public void The_workspace_has_the_class_that_the_sign_in_page_asks_about()
    {
        _team.As("alice");
        _team.IsTeamKnown = true;
        _bridge.SetState(BridgeState.Open);

        Assert.NotNull(Render().Find(".akml-team-workspace [data-testid=workspace-marker]"));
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
        // A role on the main element takes the landmark away: axe found no main and no heading here.
        Assert.False(cut.Find("main").HasAttribute("role"));
        Assert.Equal("status", cut.Find("main [data-testid=team-connecting]").GetAttribute("role"));
        Assert.Single(cut.FindAll("main h1"));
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
        Assert.Contains("Can't reach the AKML server. This page keeps trying by itself, and what you typed stays here.", page.TextContent);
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

    // UI test 2026-12-29, AD-2: an administrator asks for a new password while the person works. The change-password page covers the
    // window at once and says why; the workspace (pending grid edits, half-filled forms) is there again after the change.
    [Fact]
    public void A_password_change_that_becomes_due_covers_the_open_workspace_and_keeps_it()
    {
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var mounts = new MountCounter();
        _ctx.Services.AddSingleton(mounts);
        var cut = _ctx.Render<TeamGate>(p => p.Add(x => x.ConnectingWindow, TimeSpan.Zero).AddChildContent<StatefulWorkspace>());

        _team.Account!.MustChangePassword = true;
        _team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=password-due] [data-testid=password-change-page]")));
        Assert.Contains("An administrator asked you to choose a new password.", cut.Find("[data-testid=password-change-page]").TextContent);
        cut.WaitForAssertion(() => Assert.True(cut.Find("[data-testid=team-workspace]").HasAttribute("inert"), "nothing behind it can be used"));

        // A link drop meanwhile changes neither.
        _bridge.SetState(BridgeState.Reconnecting);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=team-reconnecting]")));
        Assert.NotNull(cut.Find("[data-testid=password-change-page]"));
        _bridge.SetState(BridgeState.Open);

        _team.Account.MustChangePassword = false;
        _team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=password-change-page]")));
        Assert.False(cut.Find("[data-testid=team-workspace]").HasAttribute("inert"));
        Assert.Equal(1, mounts.Count);
    }

    // AD-2 with CN-8: the server goes away under the change-password page. The reconnect state is above both, and the box with the
    // half-typed password is there again afterwards, with the focus (akml-ui.js keepFocusOverInert).
    [Fact]
    public void An_outage_under_the_password_cover_keeps_what_was_typed_there()
    {
        var ui = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        _team.Account!.MustChangePassword = true;
        _team.RaiseChanged();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find(".akml-password-due-host [data-testid=password-new]")));
        cut.WaitForAssertion(() => Assert.Equal(2, ui.Invocations["keepFocusOverInert"].Count));   // the workspace, and the page over it
        Assert.False(cut.Find(".akml-password-due-host").HasAttribute("inert"));
        cut.Find("[data-testid=password-new]").Input("quiet orange");

        _bridge.SetState(BridgeState.Reconnecting);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=team-reconnecting]")));
        Assert.True(cut.Find(".akml-password-due-host").HasAttribute("inert"), "its keys would go to a server that is not there");
        Assert.Null(cut.Find("[data-testid=team-reconnecting]").Closest("[inert]"));

        _bridge.SetState(BridgeState.Open);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=team-reconnecting]")));
        Assert.False(cut.Find(".akml-password-due-host").HasAttribute("inert"));
        Assert.Equal("quiet orange", cut.Find("[data-testid=password-new]").GetAttribute("value"));
    }

    // LE-6: the change-password page of a first sign-in has no workspace under it. The sign-in form stood in its place during an outage,
    // and what was typed was gone afterwards.
    [Fact]
    public void An_outage_under_the_change_password_page_of_a_first_sign_in_keeps_it_and_what_was_typed()
    {
        var ui = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        _team.As("newbie");
        _team.IsTeamKnown = true;
        _team.Account!.MustChangePassword = true;
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        cut.Find("[data-testid=password-new]").Input("quiet orange");
        cut.WaitForAssertion(() => Assert.Single(ui.Invocations["keepFocusOverInert"]));

        _bridge.SetState(BridgeState.Reconnecting);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=team-reconnecting]")));
        Assert.Contains("what you typed stays here", cut.Find("[data-testid=team-reconnecting]").TextContent);
        Assert.NotNull(cut.Find("[data-testid=password-change-page]").Closest("[inert]"));
        Assert.Null(cut.Find("[data-testid=team-reconnecting]").Closest("[inert]"));
        Assert.Empty(cut.FindAll("[data-testid=signin-unreachable]"));

        _bridge.SetState(BridgeState.Open);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=team-reconnecting]")));
        Assert.Null(cut.Find("[data-testid=password-change-page]").Closest("[inert]"));
        Assert.Equal("quiet orange", cut.Find("[data-testid=password-new]").GetAttribute("value"));

        // Changed: the workspace opens, and the next outage is the workspace's.
        _team.Account!.MustChangePassword = false;
        _team.RaiseChanged();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=workspace-marker]")));
        _bridge.SetState(BridgeState.Reconnecting);
        cut.WaitForAssertion(() => Assert.Contains("your work on it is kept", cut.Find("[data-testid=team-reconnecting]").TextContent));
    }

    [Fact]
    public void A_session_that_ended_during_that_outage_brings_the_sign_in_page()
    {
        _team.As("newbie");
        _team.IsTeamKnown = true;
        _team.Account!.MustChangePassword = true;
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        _bridge.SetState(BridgeState.Reconnecting);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=password-change-page]")));

        _bridge.SetState(BridgeState.SignInRequired);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-page]")));
        Assert.Empty(cut.FindAll("[data-testid=password-change-page]"));
        Assert.Empty(cut.FindAll("[data-testid=team-reconnecting]"));
    }

    // Back under the cover left the page, which then read its data while the engine refused everything; with pending edits it
    // opened a question that nobody could see, had the keyboard, and threw the edits away on Tab and Enter.
    [Fact]
    public async Task Under_the_cover_the_page_stays_and_asks_nothing()
    {
        var nav = _ctx.Services.GetRequiredService<NavigationManager>();
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        var asked = 0;
        using var page = nav.RegisterLocationChangingHandler(_ => { asked++; return ValueTask.CompletedTask; });
        await cut.InvokeAsync(() => nav.NavigateTo("snippets"));
        Assert.Equal(1, asked);
        var here = nav.Uri;

        _team.Account!.MustChangePassword = true;
        await cut.InvokeAsync(_team.RaiseChanged);
        await cut.InvokeAsync(() => nav.NavigateTo("history"));
        Assert.Equal(here, nav.Uri);
        Assert.Equal(1, asked);

        _team.Account.MustChangePassword = false;
        await cut.InvokeAsync(_team.RaiseChanged);
        await cut.InvokeAsync(() => nav.NavigateTo("history"));
        Assert.EndsWith("/history", nav.Uri);
        Assert.Equal(2, asked);
    }

    [Fact]
    public async Task The_reload_after_signing_out_on_the_cover_is_let_through()
    {
        var nav = _ctx.Services.GetRequiredService<NavigationManager>();
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        _team.Account!.MustChangePassword = true;
        await cut.InvokeAsync(_team.RaiseChanged);
        var asked = 0;
        using var page = nav.RegisterLocationChangingHandler(_ => { asked++; return ValueTask.CompletedTask; });

        await cut.InvokeAsync(() => nav.NavigateTo(nav.Uri, forceLoad: true));

        Assert.Equal(1, asked);
    }

    // SI-1 on the cover: the question about the edits came from the reload, over the sign-in page, when nothing kept them any more.
    [Fact]
    public void Signing_out_on_the_cover_asks_about_the_edits_first()
    {
        var edits = new UnappliedEdits();
        var count = 1;
        edits.Track(() => count);
        _ctx.Services.AddSingleton<IUnappliedEdits>(edits);
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        _team.Account!.MustChangePassword = true;
        _team.RaiseChanged();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=password-signout]")));

        cut.Find("[data-testid=password-signout]").Click();
        Assert.Equal("Discard 1 pending edit?", cut.Find("#password-due-question").TextContent);
        Assert.Empty(_team.SignOuts);
        cut.Find("[data-testid=password-due-stay]").Click();
        Assert.Empty(cut.FindAll("[data-testid=password-due-signout]"));
        cut.Find("[data-testid=password-signout]").Click();
        cut.Find("[data-testid=password-due-signout]").KeyDown("Escape");
        Assert.Empty(cut.FindAll("[data-testid=password-due-signout]"));
        Assert.Empty(_team.SignOuts);

        cut.Find("[data-testid=password-signout]").Click();
        cut.Find("[data-testid=password-due-discard]").Click();
        Assert.Single(_team.SignOuts);

        count = 0;
        cut.Find("[data-testid=password-signout]").Click();
        Assert.Equal(2, _team.SignOuts.Count);
    }

    // AD-35: a page under the cover has unsaved changes too, and the cover's own question names all of it.
    [Fact]
    public void Signing_out_on_the_cover_asks_about_the_unsaved_page_too()
    {
        var edits = new UnappliedEdits();
        edits.Track(() => 1);
        edits.Hold(this, "the security policy");
        _ctx.Services.AddSingleton<IUnappliedEdits>(edits);
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        _team.Account!.MustChangePassword = true;
        _team.RaiseChanged();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=password-signout]")));

        cut.Find("[data-testid=password-signout]").Click();

        Assert.Equal("Sign out without saving?", cut.Find("#password-due-question").TextContent);
        Assert.Equal(new[] { "1 pending edit in the results grid", "your changes to the security policy" },
            cut.FindAll("#password-due-lost li").Select(line => line.TextContent));
        Assert.Contains("Nothing of it is lost if you choose a new password.", cut.Find("#password-due-lost").TextContent, StringComparison.Ordinal);
        Assert.Equal("Sign out", cut.Find("[data-testid=password-due-discard]").TextContent);
        Assert.Empty(_team.SignOuts);
    }

    [Fact]
    public void A_session_ending_while_a_password_change_is_due_leaves_only_the_sign_in_page()
    {
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render();
        _team.Account!.MustChangePassword = true;
        _team.RaiseChanged();
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=password-due]")));

        _bridge.SetState(BridgeState.SignInRequired);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-page]")));
        Assert.Empty(cut.FindAll("[data-testid=password-due]"));
        Assert.Empty(cut.FindAll("[data-testid=workspace-marker]"));
    }

    // UI test 2026-12-29, CN-9: the cover's sentence changed with every attempt ("Reconnecting", "Can't reach … Try again when").
    [Fact]
    public void One_sentence_stands_for_the_whole_outage_with_the_next_try_and_a_button()
    {
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        var seen = new HashSet<string>();

        foreach (var state in new[] { BridgeState.Reconnecting, BridgeState.Connecting, BridgeState.Failed, BridgeState.Reconnecting, BridgeState.Disconnected })
        {
            _bridge.SetState(state);
            cut.WaitForAssertion(() => Assert.NotNull(cut.Find("#team-reconnecting-text")));
            seen.Add(cut.Find("#team-reconnecting-text").TextContent);
        }

        Assert.Equal("Can't reach the AKML server. This page keeps trying by itself, and your work on it is kept.", Assert.Single(seen));
        var cover = cut.Find("[data-testid=team-reconnecting]");
        Assert.Equal("dialog", cover.GetAttribute("role"));
        Assert.Equal("true", cover.GetAttribute("aria-modal"));
        Assert.NotNull(cover.QuerySelector("[data-testid=server-retry-now]"));
    }

    // CN-9: an attempt at another engine (Settings › Connections) that failed left nobody dialling, under a cover that says it keeps trying.
    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void A_lost_server_is_always_dialled_by_somebody(bool teamMode, int starts)
    {
        var auto = new FakeEngineAutoConnect();
        _ctx.Services.AddSingleton<IEngineAutoConnect>(auto);
        if (teamMode) _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        Render();

        _bridge.SetState(BridgeState.Failed);

        Assert.Equal(starts, auto.Starts);
    }

    // CN-9: adding an engine that does not answer covered the page with "Can't reach the AKML server", over the form in use.
    [Fact]
    public void An_attempt_at_another_engine_does_not_cover_the_page()
    {
        var store = new ConnectionStore(new InMemoryIndexedDbAdapter());
        store.AddAsync(new EngineConnection { Id = "own", Host = "localhost", Port = 47291 + 1 }).Wait();
        store.SetActiveIdAsync("own").Wait();
        var userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), store, new InMemoryWebCryptoWrapper());
        userData.InitializeAsync().Wait();
        _ctx.Services.AddSingleton<IBrowserUserData>(userData);
        _team.As("carl");
        _bridge.ConnectedEngine = new EngineConnection { Id = "own" };
        _bridge.SetState(BridgeState.Open);
        var cut = Render(window: TimeSpan.Zero);
        void NoCover()
        {
            cut.Render();
            Assert.NotNull(cut.Find("[data-testid=workspace-marker]"));
            Assert.Empty(cut.FindAll("[data-testid=team-reconnecting]"));
        }

        _bridge.ConnectedEngine = new EngineConnection { Id = "other" };
        _bridge.SetState(BridgeState.Connecting);
        NoCover();
        _bridge.SetState(BridgeState.Failed);
        NoCover();
        _bridge.ConnectedEngine = new EngineConnection { Id = "own" };
        _bridge.SetState(BridgeState.Connecting);   // on the way back
        NoCover();

        _bridge.SetState(BridgeState.Failed);       // and now its own server is out of reach as well
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=team-reconnecting]")));
        _bridge.SetState(BridgeState.Connecting);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=team-reconnecting]")));
    }

    // CN-8: the page's script keeps the place in the workspace; it is asked once for each time the workspace is shown.
    [Fact]
    public void The_workspace_is_watched_so_that_the_focus_comes_back_after_an_outage()
    {
        var ui = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        _team.As("carl");
        _bridge.SetState(BridgeState.Open);
        var cut = Render();
        _bridge.SetState(BridgeState.Reconnecting);
        _bridge.SetState(BridgeState.Open);
        Assert.Single(ui.Invocations["keepFocusOverInert"]);

        _bridge.SetState(BridgeState.SignInRequired);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-page]")));
        _bridge.SetState(BridgeState.Open);

        cut.WaitForAssertion(() => Assert.Equal(2, ui.Invocations["keepFocusOverInert"].Count));
    }

    // SI-16: on a slow link "Can't reach the AKML server" stood there for a moment after a correct sign-in.
    [Fact]
    public void While_the_first_attempt_runs_the_page_says_connecting_and_not_out_of_reach()
    {
        var auto = new FakeEngineAutoConnect();
        _ctx.Services.AddSingleton<IEngineAutoConnect>(auto);
        _team.IsTeamKnown = true;
        _bridge.SetState(BridgeState.Connecting);

        var cut = Render(window: TimeSpan.Zero);
        Assert.NotNull(cut.Find("[data-testid=team-connecting]"));

        _bridge.SetState(BridgeState.Failed);
        auto.Fail(EngineConnectFailureKind.Unreachable, DateTimeOffset.UtcNow.AddSeconds(2));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-unreachable]")));

        _bridge.SetState(BridgeState.Connecting);   // the next attempt does not take the page back to "Connecting"
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-unreachable]")));
    }

    [Fact]
    public void A_first_attempt_without_an_answer_for_long_says_out_of_reach()
    {
        _ctx.Services.AddSingleton<IEngineAutoConnect>(new FakeEngineAutoConnect());
        _team.IsTeamKnown = true;
        _bridge.SetState(BridgeState.Connecting);

        var cut = _ctx.Render<TeamGate>(p => p.Add(x => x.ConnectingWindow, TimeSpan.Zero).Add(x => x.FirstAnswerWindow, TimeSpan.FromMilliseconds(200)));

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-unreachable]")), TimeSpan.FromSeconds(3));
    }

    // SI-16: the same form, with what was typed in it, whether the server answers or not.
    [Fact]
    public void What_was_typed_on_the_sign_in_page_stays_through_an_outage()
    {
        _team.IsTeamKnown = true;
        _bridge.SetState(BridgeState.SignInRequired);
        var cut = Render(window: TimeSpan.Zero);
        cut.Find("[data-testid=signin-username]").Input("carl");
        cut.Find("[data-testid=signin-password]").Input("quiet orange lantern");

        foreach (var state in new[] { BridgeState.Reconnecting, BridgeState.Connecting, BridgeState.Failed, BridgeState.Reconnecting })
        {
            _bridge.SetState(state);
            cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-unreachable]")));
        }
        _bridge.SetState(BridgeState.SignInRequired);

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=signin-page]")));
        Assert.Equal("carl", cut.Find("[data-testid=signin-username]").GetAttribute("value"));
        Assert.Equal("quiet orange lantern", cut.Find("[data-testid=signin-password]").GetAttribute("value"));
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
        Assert.Contains(("Imported 5 items.", NotificationKind.Success), notes.Sent);
    }

    // UI test 2026-12-29, SI-4: after a failed import and "Don't import" the question opened again over the editor at the next link drop.
    [Fact]
    public void The_answered_question_does_not_open_again_on_this_page()
    {
        _ctx.Services.AddSingleton<ILegacyImport>(new OfferingImport());   // it still offers: the answer could not be saved
        _team.As("dana");
        _bridge.SetState(BridgeState.Open);
        var cut = Render();
        cut.WaitForAssertion(() => cut.Find("[data-testid=legacy-import-decline]").Click());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=legacy-import-dialog]")));

        _bridge.SetState(BridgeState.Reconnecting);
        _bridge.SetState(BridgeState.Open);
        _team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=workspace-marker]")));
        Assert.Empty(cut.FindAll("[data-testid=legacy-import-dialog]"));
    }

    // UI test 2026-12-29, SI-2: "Not now" was final, did not say so, and had the focus: an Enter meant for the notice before it
    // gave the open query tabs away.
    [Fact]
    public void The_question_says_that_no_is_final_and_no_button_has_the_focus()
    {
        var cut = Question(new LegacyImportOffer(0, 0, 1, 0));

        Assert.Equal(new[] { "Don't import", "Ask me later", "Import" }, cut.FindAll(".akml-dialog-footer button").Select(b => b.TextContent.Trim()));
        var text = cut.Find("[data-testid=legacy-import-once]").TextContent;
        Assert.Contains("After “Don't import” nobody is asked again in this browser", text);
        Assert.Contains("Ask me later", text);
        _ctx.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(cut.Find("[data-testid=legacy-import-dialog]"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Escape_and_Ask_me_later_decide_nothing_and_say_when_the_question_comes_back(bool escape)
    {
        var notes = new FakeNotificationService();
        var import = new OfferingImport();
        _ctx.Services.AddSingleton<INotificationService>(notes);
        _ctx.Services.AddSingleton<ILegacyImport>(import);
        _team.As("dana");
        _bridge.SetState(BridgeState.Open);
        var cut = Render();

        cut.WaitForAssertion(() => cut.Find("[data-testid=legacy-import-dialog]"));
        if (escape) cut.Find("[data-testid=legacy-import-dialog]").KeyDown("Escape"); else cut.Find("[data-testid=legacy-import-later]").Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=legacy-import-dialog]")));
        Assert.Equal(0, import.Declined);
        Assert.Equal("This browser asks again when this page is opened the next time.", Assert.Single(notes.Sent).Item1);

        _bridge.SetState(BridgeState.Reconnecting);
        _bridge.SetState(BridgeState.Open);
        Assert.Empty(cut.FindAll("[data-testid=legacy-import-dialog]"));   // not on this page
    }

    // SI-4: what was skipped is named, and the message stays until it is read.
    [Fact]
    public void A_skipped_item_is_named_in_a_message_that_stays()
    {
        var notes = new FakeNotificationService();
        _ctx.Services.AddSingleton<INotificationService>(notes);
        _ctx.Services.AddSingleton<ILegacyImport>(new OfferingImport { Result = new LegacyImportResult(4, 1) { SkippedItems = new[] { new LegacyImportSkip("snippet", "a/b", "not allowed") } } });
        _team.As("dana");
        _bridge.SetState(BridgeState.Open);
        var cut = Render();

        cut.WaitForAssertion(() => cut.Find("[data-testid=legacy-import-accept]").Click());

        cut.WaitForAssertion(() => Assert.Contains("a/b", Assert.Single(notes.Staying).Text));
        Assert.Equal(NotificationKind.Warning, notes.Staying[0].Kind);
    }

    private IRenderedComponent<LegacyImportDialog> Question(LegacyImportOffer offer)
    {
        _ctx.Services.AddSingleton<ILegacyImport>(new OfferingImport());
        return _ctx.Render<LegacyImportDialog>(p => p.Add(x => x.Offer, offer));
    }

    // UI test 2026-12-29, SI-4: with two tabs open both ask. The answer given in one closes the question in the other, once.
    [Theory]
    [InlineData(2, true)]
    [InlineData(0, false)]   // only the message about AI agents: there was no question
    public async Task The_question_closes_when_another_tab_has_answered_it(int snippets, bool says)
    {
        var import = new OfferingImport();
        _ctx.Services.AddSingleton<ILegacyImport>(import);
        var finished = new List<LegacyImportResult?>();
        var cut = _ctx.Render<LegacyImportDialog>(p => p.Add(x => x.Offer, new LegacyImportOffer(0, 0, snippets, 0) { AiAgents = 1 })
            .Add(x => x.OnFinished, (LegacyImportResult? r) => finished.Add(r)));
        cut.WaitForAssertion(() => Assert.NotNull(import.AnsweredElsewhereAsync));

        await import.AnsweredElsewhereAsync!();
        await import.AnsweredElsewhereAsync!();

        Assert.Equal(says, Assert.Single(finished)?.AnsweredElsewhere == true);
        Assert.Equal(0, import.Declined);
    }

    // UI test 2026-12-29, SI-10: "1 snippets" and "0 styles".
    [Fact]
    public void The_question_lists_only_what_there_is_and_counts_one_in_the_singular()
    {
        var cut = Question(new LegacyImportOffer(1, 0, 1, 0));

        Assert.Equal(new[] { "1 settings section", "1 snippet" }, cut.FindAll("[data-testid=legacy-import-items] li").Select(l => l.TextContent.Trim()));
        Assert.DoesNotContain("Passwords", cut.Markup);
        Assert.Empty(cut.FindAll("[data-testid=legacy-import-agents]"));
    }

    // UI test 2026-12-29, SI-2.
    [Fact]
    public void The_question_names_the_open_tabs_and_says_that_ai_agents_stay()
    {
        var cut = Question(new LegacyImportOffer(0, 0, 0, 2) { Tabs = new[] { "A1", "A2", "A3", "A4", "A5", "A6", "A7" }, AiAgents = 2 });

        Assert.Equal(new[] { "7 open query tabs with their text: A1, A2, A3, A4, A5 and 2 more", "2 saved connections" },
            cut.FindAll("[data-testid=legacy-import-items] li").Select(l => l.TextContent.Trim()));
        Assert.StartsWith("2 AI agents are not brought into your account", cut.Find("[data-testid=legacy-import-agents]").TextContent.Trim());
        Assert.Contains("Passwords are not imported.", cut.Markup);
    }

    [Fact]
    public void A_browser_that_holds_only_ai_agents_gets_a_message_with_one_button()
    {
        var cut = Question(new LegacyImportOffer(0, 0, 0, 0) { AiAgents = 1 });

        Assert.Equal("OK", cut.Find("[data-testid=legacy-import-decline]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid=legacy-import-later]"));
        Assert.Empty(cut.FindAll("[data-testid=legacy-import-once]"));
        Assert.Empty(cut.FindAll("[data-testid=legacy-import-accept]"));
        Assert.Contains("1 AI agent is not brought into your account", cut.Find("[data-testid=legacy-import-agents]").TextContent);
    }

    // UI test 2026-12-29, SI-22: a member's text was gone without a word when Team mode was turned off.
    // SI-23: on a server that is open to the network, a browser without Team mode has to pair with the PIN: said with it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_page_after_Team_mode_was_turned_off_says_where_the_open_tabs_are_once(bool wantsPin)
    {
        var db = new InMemoryIndexedDbAdapter();
        var store = new FakeConnectionStore();
        await store.AddAsync(new EngineConnection { Id = "e1", Host = "localhost", Port = 47291 + 1 });
        await store.SetActiveIdAsync("e1");
        var signedIn = new BrowserUserData(db, store, new InMemoryWebCryptoWrapper());
        await signedIn.InitializeAsync();
        await signedIn.SaveSignInAsync("e1", "u1", "dana", "token");
        await signedIn.InitializeAsync();
        await signedIn.RememberTeamModeAsync("e1", false);
        await signedIn.ClearSignInAsync("e1");
        var after = new BrowserUserData(db, store, new InMemoryWebCryptoWrapper());
        await after.InitializeAsync();
        var notes = new FakeNotificationService();
        _ctx.Services.AddSingleton<INotificationService>(notes);
        _ctx.Services.AddSingleton<IBrowserUserData>(after);
        _bridge.SetState(BridgeState.Connecting);

        var first = Render();
        Assert.Empty(notes.Staying);   // the server's answer decides which one it is
        _bridge.LastHandshake = new HandshakeResponse { Status = wantsPin ? HandshakeStatus.PinRequired : HandshakeStatus.Ok, TeamMode = TeamStates.Off };
        _bridge.SetState(wantsPin ? BridgeState.Failed : BridgeState.Open);
        var text = TeamGate.TeamModeEndedText + (wantsPin ? " " + TeamGate.PairAgainText : string.Empty);
        first.WaitForAssertion(() => Assert.Equal(text, Assert.Single(notes.Staying).Text));
        Render();

        Assert.Single(notes.Staying);
    }

    // UI test 2026-12-29, SI-23: the sign-in page turned into an empty editor with "Handshake failed" and no word about why.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sign_in_page_says_that_Team_mode_was_turned_off_under_it(bool wantsPin)
    {
        var notes = new FakeNotificationService();
        _ctx.Services.AddSingleton<INotificationService>(notes);
        _team.IsTeamKnown = true;
        _bridge.LastHandshake = new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _bridge.SetState(BridgeState.SignInRequired);
        var cut = Render();
        cut.Find("[data-testid=signin-page]");

        _team.IsTeamKnown = false;
        _bridge.LastHandshake = new HandshakeResponse { Status = wantsPin ? HandshakeStatus.PinRequired : HandshakeStatus.Ok, TeamMode = TeamStates.Off };
        _bridge.SetState(wantsPin ? BridgeState.Failed : BridgeState.Open);

        cut.WaitForAssertion(() => Assert.StartsWith("Team mode was turned off on this AKML server, so there is no sign-in any more.", Assert.Single(notes.Staying).Text));
        Assert.Equal(wantsPin, notes.Staying[0].Text.EndsWith(TeamGate.PairAgainText));
        Assert.NotNull(cut.Find("[data-testid=workspace-marker]"));
        _team.RaiseChanged();
        Assert.Single(notes.Staying);
    }

    // The same person, whose browser had signed in and out before: the page is loaded again on the way.
    [Fact]
    public async Task A_signed_out_browser_is_told_after_the_reload_that_there_is_no_sign_in_any_more()
    {
        var db = new InMemoryIndexedDbAdapter();
        var store = new FakeConnectionStore();
        await store.AddAsync(new EngineConnection { Id = "e1", Host = "localhost", Port = 47291 + 1 });
        await store.SetActiveIdAsync("e1");
        var signedOut = new BrowserUserData(db, store, new InMemoryWebCryptoWrapper());
        await signedOut.InitializeAsync();
        await signedOut.SaveSignInAsync("e1", "u1", "dana", "token");
        await signedOut.ClearSignInAsync("e1");
        await signedOut.InitializeAsync();
        Assert.Null(signedOut.UserDatabase);
        await signedOut.RememberTeamModeAsync("e1", false);
        var after = new BrowserUserData(db, store, new InMemoryWebCryptoWrapper());
        await after.InitializeAsync();
        var notes = new FakeNotificationService();
        _ctx.Services.AddSingleton<INotificationService>(notes);
        _ctx.Services.AddSingleton<IBrowserUserData>(after);
        _bridge.LastHandshake = new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.Off };
        _bridge.SetState(BridgeState.Open);

        var cut = Render();

        cut.WaitForAssertion(() => Assert.StartsWith("Team mode was turned off on this AKML server, so there is no sign-in any more.", Assert.Single(notes.Staying).Text));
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
        public LegacyImportResult Result { get; init; } = new(5, 0);
        public Task<LegacyImportResult> ImportAsync() => Task.FromResult(Result);
        public int Declined { get; private set; }
        public Task DeclineAsync() { Declined++; return Task.CompletedTask; }
        public Func<Task>? AnsweredElsewhereAsync { get; private set; }
        public Task<IAsyncDisposable?> WatchAnswerAsync(Func<Task> answered) { AnsweredElsewhereAsync = answered; return Task.FromResult<IAsyncDisposable?>(null); }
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

    // SI-23: the page's file still said Team mode after it was turned off, and the page stayed on a sign-in nobody could use.
    [Fact]
    public async Task The_engines_answer_counts_for_more_than_the_manifest()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var bridge = new FakeEngineBridge();
        var page = new FakePageEngine { Result = new PageEngineResult(PageEngineKind.Engine, new PageEngineInfo("sql-box", 59417, "wss")) { TeamMode = true } };
        var store = new FakeConnectionStore();
        var userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), store, new InMemoryWebCryptoWrapper());
        await userData.InitializeAsync();
        var team = new TeamAccount(bridge, userData, store, ctx.Services.GetRequiredService<NavigationManager>(), page);
        await team.InitializeAsync();
        Assert.True(team.IsTeamKnown);

        bridge.LastHandshake = new HandshakeResponse { Status = HandshakeStatus.PinRequired, TeamMode = TeamStates.Off };
        bridge.SetState(BridgeState.Failed);

        Assert.False(team.IsTeamKnown);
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
