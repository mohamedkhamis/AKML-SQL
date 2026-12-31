using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T047, contracts/web-ui.md §1): the sign-in page and the change-password page.
/// </summary>
public sealed class SignInPageTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeEngineBridge _bridge = new();
    private readonly FakeEngineAutoConnect _auto = new();

    public SignInPageTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<ITeamAccount>(_team);
        _ctx.Services.AddSingleton<IEngineBridge>(_bridge);
        _ctx.Services.AddSingleton<IEngineAutoConnect>(_auto);
    }

    public void Dispose() => _ctx.Dispose();

    // bUnit writes an element's reference id only in the render that captured it, so take it from the first render.
    private static string RefOf(AngleSharp.Dom.IElement element)
    {
        var id = element.GetAttribute("blazor:elementReference");
        Assert.False(string.IsNullOrEmpty(id), "the element has no captured reference");
        return id!;
    }

    private string? LastFocused() =>
        _ctx.JSInterop.Invocations["Blazor._internal.domWrapper.focus"].LastOrDefault().Arguments is { Count: > 0 } args
            && args[0] is Microsoft.AspNetCore.Components.ElementReference r ? r.Id : null;

    /// <summary>The box the page gives the focus to when it opens (SI-14: akml-ui.js focusAfterWork).</summary>
    private string? OpensOn() =>
        Assert.Single(_ctx.JSInterop.Invocations["focusAfterWork"]).Arguments[1] is Microsoft.AspNetCore.Components.ElementReference r ? r.Id : null;

    [Fact]
    public void Submit_signs_in_with_what_was_typed()
    {
        var cut = _ctx.Render<SignIn>();

        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("violet tangerine harbor");
        cut.Find("form").Submit();

        Assert.Equal(new[] { ("alice", "violet tangerine harbor") }, _team.SignIns);
    }

    [Fact]
    public void While_waiting_the_button_reads_signing_in_and_takes_no_second_press()
    {
        var pending = new TaskCompletionSource<SignInAttempt>();
        _team.SignInAnswer = (_, _) => pending.Task;
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("secret phrase");

        cut.Find("form").Submit();

        var button = cut.Find("[data-testid=signin-submit]");
        Assert.Equal("Signing in…", button.TextContent.Trim());
        // SI-16 (UI test 2026-12-29): a disabled button would drop its focus.
        Assert.Equal("true", button.GetAttribute("aria-disabled"));
        Assert.False(button.HasAttribute("disabled"));
        cut.Find("form").Submit();
        Assert.Single(_team.SignIns);

        pending.SetResult(new SignInAttempt(false, "The username or password is not correct, or the account cannot sign in now."));
        cut.WaitForAssertion(() => Assert.Equal("Sign in", cut.Find("[data-testid=signin-submit]").TextContent.Trim()));
    }

    [Fact]
    public void A_failure_is_an_alert_and_clears_the_password()
    {
        _team.SignInAnswer = (_, _) => Task.FromResult(new SignInAttempt(false, "The username or password is not correct, or the account cannot sign in now."));
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("wrong");

        cut.Find("form").Submit();

        var error = cut.Find("[data-testid=signin-error]");
        Assert.Equal("alert", error.GetAttribute("role"));
        Assert.Equal("The username or password is not correct, or the account cannot sign in now.", error.TextContent.Trim());
        Assert.Equal(string.Empty, cut.Find("[data-testid=signin-password]").GetAttribute("value") ?? string.Empty);
    }

    [Fact]
    public void An_empty_form_says_what_is_missing_without_asking_the_engine()
    {
        var cut = _ctx.Render<SignIn>();
        var (usernameRef, passwordRef) = (RefOf(cut.Find("[data-testid=signin-username]")), RefOf(cut.Find("[data-testid=signin-password]")));

        cut.Find("form").Submit();

        // The focus goes to the first box that is missing something, as in the other forms.
        cut.WaitForAssertion(() => Assert.Equal(usernameRef, LastFocused()));
        Assert.Equal("Enter your username and password.", cut.Find("[data-testid=signin-error]").TextContent.Trim());
        Assert.Empty(_team.SignIns);
        Assert.Equal("true", cut.Find("[data-testid=signin-username]").GetAttribute("aria-invalid"));
        Assert.Equal("true", cut.Find("[data-testid=signin-password]").GetAttribute("aria-invalid"));

        cut.Find("[data-testid=signin-password]").Input("violet");
        cut.Find("form").Submit();
        Assert.Equal("true", cut.Find("[data-testid=signin-username]").GetAttribute("aria-invalid"));
        Assert.Null(cut.Find("[data-testid=signin-password]").GetAttribute("aria-invalid"));   // only what is missing

        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("");
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Equal(passwordRef, LastFocused()));
    }

    // UI test 2026-12-29, SI-14: with the username filled in, "Enter your username and password." asks for what is there.
    [Theory]
    [InlineData("alice", "", "Enter your password.", "signin-password")]
    [InlineData("", "violet tangerine", "Enter your username.", "signin-username")]
    [InlineData(" ", "", "Enter your username and password.", "signin-username")]
    public void An_empty_box_is_named_marked_and_focused(string username, string password, string error, string box)
    {
        var cut = _ctx.Render<SignIn>();
        var expected = RefOf(cut.Find($"[data-testid={box}]"));
        cut.Find("[data-testid=signin-username]").Input(username);
        cut.Find("[data-testid=signin-password]").Input(password);

        cut.Find("form").Submit();

        Assert.Equal(error, cut.Find("[data-testid=signin-error]").TextContent.Trim());
        var marked = cut.Find($"[data-testid={box}]");
        Assert.Equal("true", marked.GetAttribute("aria-invalid"));
        Assert.Contains("signin-error", marked.GetAttribute("aria-describedby"));
        cut.WaitForAssertion(() => Assert.Equal(expected, LastFocused()));
        Assert.Empty(_team.SignIns);
    }

    // SI-14: the username of the session that ended is there, and the password is asked for.
    [Fact]
    public void The_last_username_is_filled_in_and_the_password_has_the_focus()
    {
        _team.LastUsername = "alice";

        var cut = _ctx.Render<SignIn>();

        Assert.Equal("alice", cut.Find("[data-testid=signin-username]").GetAttribute("value"));
        Assert.Equal(RefOf(cut.Find("[data-testid=signin-password]")), OpensOn());

        // Emptied for somebody else, it is not filled in again.
        cut.Find("[data-testid=signin-username]").Input("");
        cut.Render();
        Assert.True(string.IsNullOrEmpty(cut.Find("[data-testid=signin-username]").GetAttribute("value")));
    }

    // SI-14: a session that ends while SQL is typed sent the rest of the SQL into the box that took the focus, also after a pause.
    // On the sign-in page and where a new password is asked for in place of the workspace, akml-ui.js (focusAfterWork) decides
    // who has the focus, and the page says how to start when the form itself has it.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void In_place_of_a_workspace_that_was_in_use_the_page_says_how_to_start(bool changePassword, bool afterWork)
    {
        _team.As("alice");
        _ctx.JSInterop.SetupModule("./js/akml-ui.js").Setup<bool>("cameAfterWork").SetResult(afterWork);

        IRenderedComponent<Microsoft.AspNetCore.Components.IComponent> cut =
            changePassword ? _ctx.Render<ChangePassword>() : _ctx.Render<SignIn>();

        var form = cut.Find("form");
        Assert.Equal("-1", form.GetAttribute("tabindex"));
        Assert.Single(_ctx.JSInterop.Invocations["focusAfterWork"]);
        Assert.Null(LastFocused());
        var hint = changePassword ? "password-keys-hint" : "signin-keys-hint";
        Assert.Equal(afterWork ? 1 : 0, cut.FindAll($"[data-testid={hint}]").Count);
        Assert.Equal(afterWork ? hint : null, form.GetAttribute("aria-describedby"));
        if (afterWork) Assert.Equal(hint, cut.Find($"[data-testid={hint}]").Id);
    }

    // SI-18: with Enter held down the refusal was replaced by "Enter your password." before it could be read.
    [Fact]
    public void Enter_held_down_sends_the_sign_in_once()
    {
        _ctx.Render<SignIn>();

        Assert.Single(_ctx.JSInterop.Invocations["holdEnterRepeats"]);
    }

    [Fact]
    public void In_settings_the_current_password_takes_the_focus_at_once()
    {
        _team.As("alice");

        var cut = _ctx.Render<ChangePassword>(p => p.Add(x => x.Embedded, true));

        Assert.Empty(_ctx.JSInterop.Invocations["focusAfterWork"]);
        // A click between the boxes must not leave the form, where Escape works (SI-19).
        Assert.Equal("-1", cut.Find("form").GetAttribute("tabindex"));
        Assert.Equal(RefOf(cut.Find("[data-testid=password-current]")), LastFocused());
    }

    [Fact]
    public void An_ended_sessions_reason_is_shown()
    {
        _team.SignInReason = "Your session has ended because an administrator ended it. Sign in again.";

        var cut = _ctx.Render<SignIn>();

        Assert.Equal(_team.SignInReason, cut.Find("[data-testid=signin-reason]").TextContent.Trim());
        Assert.NotNull(cut.Find("[data-testid=signin-help]"));
    }

    // UI test 2026-12-29, SI-16: what was typed is not lost when the server goes away, and the page says that it keeps trying.
    [Fact]
    public void Out_of_reach_the_boxes_can_be_filled_in_and_only_sign_in_waits()
    {
        _auto.Fail(EngineConnectFailureKind.Unreachable, DateTimeOffset.UtcNow.AddSeconds(30));
        var cut = _ctx.Render<SignIn>(p => p.Add(x => x.Unreachable, true));

        Assert.Contains("Can't reach the AKML server. This page keeps trying by itself, and what you typed stays here.",
            cut.Find("[data-testid=signin-unreachable]").TextContent);
        Assert.Matches(@"^Next try in \d+ s\.$", cut.Find("[data-testid=server-retry-when]").TextContent);
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("violet tangerine harbor");
        Assert.Equal("true", cut.Find("[data-testid=signin-submit]").GetAttribute("aria-disabled"));

        cut.Find("form").Submit();
        Assert.Empty(_team.SignIns);

        cut.Render(p => p.Add(x => x.Unreachable, false));
        Assert.Empty(cut.FindAll("[data-testid=server-retry-now]"));
        cut.Find("form").Submit();
        Assert.Equal(new[] { ("alice", "violet tangerine harbor") }, _team.SignIns);
    }

    // SI-14 and SI-16 together: the focus is placed once, on a page that opened without the server too, and stays when it answers.
    [Fact]
    public void The_box_has_the_focus_although_the_server_is_out_of_reach()
    {
        _team.LastUsername = "alice";
        var cut = _ctx.Render<SignIn>(p => p.Add(x => x.Unreachable, true));
        var password = RefOf(cut.Find("[data-testid=signin-password]"));
        cut.WaitForAssertion(() => Assert.Equal(password, OpensOn()));

        cut.Render(p => p.Add(x => x.Unreachable, false));

        Assert.Equal(password, OpensOn());   // asked for once
        Assert.Equal("alice", cut.Find("[data-testid=signin-username]").GetAttribute("value"));
    }

    // UI test 2026-12-29, CD-1: Try now goes with the outage, and the focus went with it.
    [Theory]
    [InlineData("alice", null, "signin-password")]
    [InlineData(null, null, "signin-username")]
    [InlineData("alice", "signin-username", "signin-username")]
    [InlineData(null, "signin-password", "signin-password")]
    public void When_the_server_is_back_the_box_has_the_focus_again(string? remembered, string? had, string expected)
    {
        _team.LastUsername = remembered;
        _ctx.JSInterop.SetupModule("./js/akml-ui.js").Setup<bool>("cameAfterWork").SetResult(false);
        var cut = _ctx.Render<SignIn>();
        if (had != null) cut.Find($"[data-testid={had}]").Focus();
        cut.Render(p => p.Add(x => x.Unreachable, true));
        Assert.Empty(_ctx.JSInterop.Invocations["focusIfLost"]);

        cut.Render(p => p.Add(x => x.Unreachable, false));

        cut.WaitForAssertion(() => Assert.Equal($"[data-testid={expected}]", Assert.Single(_ctx.JSInterop.Invocations["focusIfLost"]).Arguments[1]));
    }

    // CD-2: a second tab stood on its sign-in page after the same person had signed in in the first one.
    [Theory]
    [InlineData("alice", "alice")]
    [InlineData(null, "alice")]
    [InlineData(" Alice ", "alice")]
    public async Task A_sign_in_in_another_tab_is_this_tabs_too(string? here, string there)
    {
        _team.LastUsername = here;
        var cut = _ctx.Render<SignIn>();
        Assert.Equal(0, _team.Continued);

        _team.Elsewhere = there;
        await _team.LookAgainAsync!();
        await _team.LookAgainAsync!();   // said twice: the page loads once

        Assert.Equal(1, _team.Continued);
        Assert.Equal("true", cut.Find("[data-testid=signin-submit]").GetAttribute("aria-disabled"));
    }

    [Fact]
    public void A_sign_in_that_came_before_the_page_is_followed_as_it_opens_or_when_the_server_is_back()
    {
        _team.Elsewhere = "alice";
        var cut = _ctx.Render<SignIn>(p => p.Add(x => x.Unreachable, true));
        Assert.Equal(0, _team.Continued);

        cut.Render(p => p.Add(x => x.Unreachable, false));
        cut.WaitForAssertion(() => Assert.Equal(1, _team.Continued));
    }

    [Theory]
    [InlineData("alice", "typed", "alice")]   // the password is half typed
    [InlineData("alice", "", "bob")]          // this tab is somebody else's
    [InlineData("al", "", "alice")]           // a name is being typed
    public async Task What_is_typed_or_another_person_waits_for_the_user(string username, string password, string there)
    {
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input(username);
        cut.Find("[data-testid=signin-password]").Input(password);

        _team.Elsewhere = there;
        await cut.InvokeAsync(_team.LookAgainAsync!);

        Assert.Equal(0, _team.Continued);
        Assert.Equal(username, cut.Find("[data-testid=signin-username]").GetAttribute("value"));
        Assert.Equal($"Another tab of this browser is signed in as {there}.", cut.Find("[role=status] [data-testid=signin-elsewhere]").TextContent.Trim());
        Assert.Equal("Continue as " + there, cut.Find("[data-testid=signin-elsewhere-continue]").TextContent.Trim());
        cut.Find("[data-testid=signin-elsewhere-continue]").Click();
        Assert.Equal(1, _team.Continued);
    }

    [Fact]
    public async Task The_offer_goes_when_the_other_tab_signs_out_again()
    {
        _team.LastUsername = "alice";
        var cut = _ctx.Render<SignIn>();
        _team.Elsewhere = "bob";
        await cut.InvokeAsync(_team.LookAgainAsync!);
        Assert.NotEmpty(cut.FindAll("[data-testid=signin-elsewhere]"));

        // Pressed before this tab heard of it, or the browser refuses. The boxes marked before have nothing to do with that.
        cut.Find("[data-testid=signin-username]").Input("");
        cut.Find("form").Submit();
        Assert.NotEmpty(cut.FindAll("[aria-invalid]"));
        cut.Find("[data-testid=signin-username]").Input("alice");
        _team.ContinueFails = true;
        cut.Find("[data-testid=signin-elsewhere-continue]").Click();
        Assert.Null(cut.Find("[data-testid=signin-submit]").GetAttribute("aria-disabled"));
        Assert.Equal("This tab could not take over the sign-in of the other tab. Sign in here.", cut.Find("[role=alert]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[aria-invalid]"));
        _team.ContinueFails = false;
        await cut.InvokeAsync(_team.LookAgainAsync!);
        _team.Elsewhere = null;
        cut.Find("[data-testid=signin-elsewhere-continue]").Click();
        Assert.Empty(cut.FindAll("[data-testid=signin-elsewhere]"));
        Assert.Null(cut.Find("[data-testid=signin-submit]").GetAttribute("aria-disabled"));
        Assert.Equal(0, _team.Continued);

        _team.Elsewhere = "bob";
        await cut.InvokeAsync(_team.LookAgainAsync!);
        _team.Elsewhere = null;
        await cut.InvokeAsync(_team.LookAgainAsync!);
        Assert.Empty(cut.FindAll("[data-testid=signin-elsewhere-continue]"));
    }

    // CD-2: "Continue as …" had the focus when the other tab signed out, and what was typed next was lost.
    [Theory]
    [InlineData("alice", null, "signin-password")]
    [InlineData("", null, "signin-username")]
    [InlineData("alice", "signin-username", "signin-username")]
    [InlineData("alice", "signin-password", "signin-password")]
    public async Task When_the_offer_goes_the_box_has_the_focus_again(string username, string? had, string expected)
    {
        _ctx.JSInterop.SetupModule("./js/akml-ui.js").Setup<bool>("cameAfterWork").SetResult(false);
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input(username);
        cut.Find("[data-testid=signin-password]").Input("typed");
        if (had != null) cut.Find($"[data-testid={had}]").Focus();
        _team.Elsewhere = "bob";
        await cut.InvokeAsync(_team.LookAgainAsync!);
        _team.Elsewhere = "carol";
        await cut.InvokeAsync(_team.LookAgainAsync!);
        Assert.Empty(_ctx.JSInterop.Invocations["focusIfLost"]);   // the button is still there

        _team.Elsewhere = null;
        await cut.InvokeAsync(_team.LookAgainAsync!);
        cut.Render();

        Assert.Equal($"[data-testid={expected}]", Assert.Single(_ctx.JSInterop.Invocations["focusIfLost"]).Arguments[1]);
        Assert.Equal("typed", cut.Find("[data-testid=signin-password]").GetAttribute("value"));
    }

    // CD-2: the look after a refusal is the page's own affair; when it failed, the whole app said that it had crashed.
    [Fact]
    public void A_refusal_is_shown_also_when_the_other_tabs_cannot_be_looked_at()
    {
        var cut = _ctx.Render<SignIn>();
        _team.SignInAnswer = (_, _) => Task.FromResult(new SignInAttempt(false, "No."));
        _team.LookFails = true;
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("wrong");

        cut.Find("form").Submit();

        Assert.Equal("No.", cut.Find("[data-testid=signin-error]").TextContent.Trim());
        Assert.Null(cut.Find("[data-testid=signin-submit]").GetAttribute("aria-disabled"));
    }

    // While Sign in runs nobody else decides; a refusal then looks again.
    [Fact]
    public async Task A_sign_in_elsewhere_does_not_cut_off_the_one_that_runs_here()
    {
        var pending = new TaskCompletionSource<SignInAttempt>();
        _team.SignInAnswer = (_, _) => pending.Task;
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("wrong");
        cut.Find("form").Submit();

        _team.Elsewhere = "bob";
        await cut.InvokeAsync(_team.LookAgainAsync!);
        Assert.Empty(cut.FindAll("[data-testid=signin-elsewhere]"));

        pending.SetResult(new SignInAttempt(false, "No."));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=signin-elsewhere]")));
        Assert.Equal("No.", cut.Find("[data-testid=signin-error]").TextContent.Trim());
    }

    [Fact]
    public void Without_an_answer_the_password_stays_and_nothing_counts_as_a_failed_attempt()
    {
        _team.SignInAnswer = (_, _) => Task.FromResult(new SignInAttempt(false, TeamAccount.NoAnswerMessage, NothingRefused: true));
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("violet tangerine harbor");

        for (var i = 0; i < SignIn.LockoutHintAfter; i++) cut.Find("form").Submit();

        Assert.Equal(TeamAccount.NoAnswerMessage, cut.Find("[data-testid=signin-error]").TextContent.Trim());
        Assert.Equal("violet tangerine harbor", cut.Find("[data-testid=signin-password]").GetAttribute("value"));
        Assert.Empty(cut.FindAll("[data-testid=signin-lockout-hint]"));
        // SI-16: nobody looked at the password, so it is not called wrong.
        Assert.Null(cut.Find("[data-testid=signin-password]").GetAttribute("aria-invalid"));
        Assert.Null(cut.Find("[data-testid=signin-password]").GetAttribute("aria-describedby"));
    }

    // UI test 2026-12-29, FS-1: on a shared computer the person must know that the data is still there.
    [Fact]
    public void Data_that_could_not_be_removed_is_named_with_a_way_to_try_again()
    {
        _team.Unremoved = new UnremovedData("AkmlSqlWeb.u.0123456789abcdef", "ليلى");
        var cut = _ctx.Render<SignIn>();

        var notice = cut.Find("[data-testid=signin-unremoved]");
        Assert.Contains("may still be here", notice.TextContent);
        Assert.Equal("ليلى", notice.QuerySelector("bdi")!.TextContent);
        Assert.Equal("status", notice.ParentElement!.GetAttribute("role"));

        cut.Find("[data-testid=signin-unremoved-retry]").Click();
        Assert.StartsWith("Not removed yet.", cut.Find("[data-testid=signin-unremoved]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=signin-removed]"));

        _team.RemovalWorks = true;
        cut.Find("[data-testid=signin-unremoved-retry]").Click();
        Assert.Equal("The data of ليلى is removed from this browser.", cut.Find("[data-testid=signin-removed]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid=signin-unremoved]"));
        Assert.Empty(cut.FindAll("[data-testid=signin-unremoved-retry]"));
        Assert.Equal(2, _team.Removals);
    }

    [Fact]
    public void Data_whose_owner_signed_in_again_is_neither_offered_nor_called_removed()
    {
        _team.Unremoved = new UnremovedData("AkmlSqlWeb.u.0123456789abcdef", null);
        var cut = _ctx.Render<SignIn>();
        Assert.Contains("The data of an account", cut.Find("[data-testid=signin-unremoved]").TextContent);

        _team.OnRemoval = () => _team.Unremoved = null;
        cut.Find("[data-testid=signin-unremoved-retry]").Click();

        Assert.Empty(cut.FindAll("[data-testid=signin-unremoved], [data-testid=signin-removed], [data-testid=signin-unremoved-retry]"));
    }

    // The sign-in removes what was still to go, also one that fails afterwards; one that could not remove it leaves the notice as it is.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_notice_about_the_data_is_true_after_a_sign_in_that_failed(bool removed)
    {
        _team.Unremoved = new UnremovedData("AkmlSqlWeb.u.0123456789abcdef", "ana");
        _team.SignInAnswer = (_, _) =>
        {
            if (removed) _team.Unremoved = null;
            return Task.FromResult(new SignInAttempt(false, removed ? TeamAccount.StorageFullMessage : TeamAccount.DataHeldMessage, NothingRefused: true));
        };
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("ana");
        cut.Find("[data-testid=signin-password]").Input("violet tangerine harbor");

        cut.Find("form").Submit();

        Assert.Equal(removed ? 0 : 1, cut.FindAll("[data-testid=signin-unremoved]").Count);
        Assert.Equal(removed ? TeamAccount.StorageFullMessage : TeamAccount.DataHeldMessage, cut.Find("[data-testid=signin-error]").TextContent.Trim());
    }

    // FS-1: the server closes the link of the session that is ended again, and the page has the next one a second later.
    [Fact]
    public void The_link_that_goes_during_a_sign_in_is_not_called_an_outage()
    {
        var pending = new TaskCompletionSource<SignInAttempt>();
        _team.SignInAnswer = (_, _) => pending.Task;
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("violet tangerine harbor");
        cut.Find("form").Submit();

        cut.Render(p => p.Add(s => s.Unreachable, true));
        Assert.NotEmpty(cut.FindAll("[data-testid=signin-page]"));

        pending.SetResult(new SignInAttempt(false, TeamAccount.StorageFullMessage, NothingRefused: true));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=signin-unreachable]")));   // still down now: said
        Assert.Equal(TeamAccount.StorageFullMessage, cut.Find("[data-testid=signin-error]").TextContent.Trim());
        Assert.Equal("violet tangerine harbor", cut.Find("[data-testid=signin-password]").GetAttribute("value"));
    }

    [Fact]
    public void While_the_sign_out_goes_on_the_page_says_so_and_signs_nobody_in()
    {
        _team.IsLeaving = true;
        _team.Unremoved = new UnremovedData("AkmlSqlWeb.u.0123456789abcdef", "dev");
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("dev");
        cut.Find("[data-testid=signin-password]").Input("violet tangerine harbor");

        cut.Find("form").Submit();

        Assert.Empty(_team.SignIns);
        Assert.Equal("Signing out…", cut.Find("[data-testid=signin-submit]").TextContent.Trim());
        Assert.Equal("true", cut.Find("[data-testid=signin-submit]").GetAttribute("aria-disabled"));
        Assert.Empty(cut.FindAll("[data-testid=signin-unremoved]"));   // it is just being removed
    }

    // UI review 2026-12-03, R41 (merged web fix e1): a page that cannot keep a sign-in (insecure context) says so and
    // offers no form that cannot work.
    [Fact]
    public void Where_the_page_cannot_sign_in_it_says_so_and_the_form_is_disabled()
    {
        _team.CanSignInHere = false;

        var cut = _ctx.Render<SignIn>();

        Assert.Contains("your sign-in", cut.Find("[data-testid=secure-context-notice]").TextContent);
        Assert.True(cut.Find("[data-testid=signin-username]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-testid=signin-password]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-testid=signin-submit]").HasAttribute("disabled"));

        cut.Find("form").Submit();
        Assert.Empty(_team.SignIns);
    }

    [Fact]
    public void Where_the_page_can_sign_in_there_is_no_secure_context_notice()
    {
        var cut = _ctx.Render<SignIn>();

        Assert.Empty(cut.FindAll("[data-testid=secure-context-notice]"));
        Assert.False(cut.Find("[data-testid=signin-username]").HasAttribute("disabled"));
    }

    // UI review 2026-12-03, TM7 / TV10: the username has focus on load; after a refusal focus is in the emptied password
    // box, which is marked invalid and points at the error.
    [Fact]
    public void The_username_has_focus_on_load()
    {
        var cut = _ctx.Render<SignIn>();

        Assert.Equal(RefOf(cut.Find("[data-testid=signin-username]")), OpensOn());
    }

    [Fact]
    public void After_a_refusal_focus_is_in_the_password_box_and_it_points_at_the_error()
    {
        _team.SignInAnswer = (_, _) => Task.FromResult(new SignInAttempt(false, "The username or password is not correct, or the account cannot sign in now."));
        var cut = _ctx.Render<SignIn>();
        var passwordRef = RefOf(cut.Find("[data-testid=signin-password]"));
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("wrong");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(passwordRef, LastFocused()));
        var password = cut.Find("[data-testid=signin-password]");
        Assert.Equal("true", password.GetAttribute("aria-invalid"));
        Assert.Equal(cut.Find("[data-testid=signin-error]").Id, password.GetAttribute("aria-describedby"));
    }

    [Fact]
    public void While_waiting_the_fields_keep_focus_they_are_read_only_not_disabled()
    {
        var pending = new TaskCompletionSource<SignInAttempt>();
        _team.SignInAnswer = (_, _) => pending.Task;
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("secret phrase");

        cut.Find("form").Submit();

        var password = cut.Find("[data-testid=signin-password]");
        Assert.False(password.HasAttribute("disabled"), "a disabled box drops focus to the page body");
        Assert.True(password.HasAttribute("readonly"));
        pending.SetResult(new SignInAttempt(true, null));
    }

    // --- change password ---------------------------------------------------------------------------------

    // UI review 2026-12-03, TM7: the current password has focus on the page; after a refusal focus goes to the box the
    // refusal is about (the new password for policy problems, the current password otherwise).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    // UI test 2026-12-29, SI-19: in Settings too, where the form is shown only after a click on Change password…
    public void The_current_password_has_focus_when_the_form_opens(bool embedded)
    {
        _team.As("alice");
        var cut = _ctx.Render<ChangePassword>(p => p.Add(x => x.Embedded, embedded));
        Assert.Equal(RefOf(cut.Find("[data-testid=password-current]")), embedded ? LastFocused() : OpensOn());
    }

    [Fact]
    public void A_policy_refusal_puts_focus_in_the_new_password()
    {
        _team.As("alice");
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Problems = new[] { "This password is too common. Choose another one." } };
        var cut = _ctx.Render<ChangePassword>();
        var newRef = RefOf(cut.Find("[data-testid=password-new]"));
        cut.Find("[data-testid=password-current]").Input("old phrase here");
        cut.Find("[data-testid=password-new]").Input("unbelievable");
        cut.Find("[data-testid=password-confirm]").Input("unbelievable");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(newRef, LastFocused()));
        Assert.False(cut.Find("[data-testid=password-new]").HasAttribute("disabled"));
    }

    /// <summary>The form with everything typed; <paramref name="confirm"/> defaults to the new password.</summary>
    private IRenderedComponent<ChangePassword> TypedChange(string current, string next, string? confirm = null)
    {
        if (_team.Account == null) _team.As("alice");
        var cut = _ctx.Render<ChangePassword>();
        cut.Find("[data-testid=password-current]").Input(current);
        cut.Find("[data-testid=password-new]").Input(next);
        cut.Find("[data-testid=password-confirm]").Input(confirm ?? next);
        return cut;
    }

    /// <summary>The messages the box points at (aria-describedby), or null when it is not marked as wrong.</summary>
    private static string[]? ProblemsOf(IRenderedComponent<ChangePassword> cut, string box)
    {
        var input = cut.Find($"[data-testid={box}]");
        if (input.GetAttribute("aria-invalid") != "true") return null;
        return input.GetAttribute("aria-describedby")!.Split(' ').Select(id => cut.Find("#" + id).TextContent.Trim()).ToArray();
    }

    // UI test 2026-12-29, SI-5: the engine puts this refusal in Problems as well, so the page looked for the fault in the new
    // password: the focus went there and what was typed next damaged it.
    [Fact]
    public void A_wrong_current_password_puts_focus_in_the_current_password_and_marks_only_that_box()
    {
        const string wrong = "The current password is not correct.";
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Message = wrong, Problems = new[] { wrong }, CurrentPasswordRefused = true };
        _team.As("alice");
        var cut = _ctx.Render<ChangePassword>();
        var currentRef = RefOf(cut.Find("[data-testid=password-current]"));
        cut.Find("[data-testid=password-current]").Input("wrong");
        cut.Find("[data-testid=password-new]").Input("a long new passphrase");
        cut.Find("[data-testid=password-confirm]").Input("a long new passphrase");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(currentRef, LastFocused()));
        Assert.Equal(new[] { wrong }, ProblemsOf(cut, "password-current"));
        Assert.Null(ProblemsOf(cut, "password-new"));

        // What is typed next answers the message.
        cut.Find("[data-testid=password-current]").Input("wrong2");
        Assert.Empty(cut.FindAll("[data-testid=password-problems]"));
        Assert.Null(ProblemsOf(cut, "password-current"));
    }

    // SI-5: five times Enter with the first box empty locked a new account.
    [Fact]
    public void An_empty_current_password_is_asked_for_here_and_is_not_an_attempt()
    {
        _team.As("alice");
        var cut = _ctx.Render<ChangePassword>();
        var currentRef = RefOf(cut.Find("[data-testid=password-current]"));
        cut.Find("[data-testid=password-new]").Input("a long new passphrase");
        cut.Find("[data-testid=password-confirm]").Input("a long new passphrase");

        for (var i = 0; i < 5; i++) cut.Find("form").Submit();

        Assert.Empty(_team.PasswordChanges);
        Assert.Equal("Enter your current password.", cut.Find("[data-testid=password-problems]").TextContent.Trim());
        Assert.Equal(new[] { "Enter your current password." }, ProblemsOf(cut, "password-current"));
        cut.WaitForAssertion(() => Assert.True(_ctx.JSInterop.Invocations["Blazor._internal.domWrapper.focus"].Count > 1));
        Assert.Equal(currentRef, LastFocused());
    }

    // SI-20: everything the page can tell is said at once, by the box it is about.
    [Fact]
    public void Each_problem_the_page_can_see_is_listed_and_marks_its_box()
    {
        var cut = TypedChange("old phrase here", "abc", "abd");

        cut.Find("form").Submit();

        Assert.Empty(_team.PasswordChanges);
        Assert.Equal(new[] { "Use at least 12 characters." }, ProblemsOf(cut, "password-new"));
        Assert.Equal(new[] { "The new passwords don't match." }, ProblemsOf(cut, "password-confirm"));
        Assert.Null(ProblemsOf(cut, "password-current"));
    }

    [Fact]
    public void A_new_password_the_engine_refuses_marks_the_new_password()
    {
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Problems = new[] { "This password is too common. Choose another one." } };
        var cut = TypedChange("old phrase here", "unbelievable");

        cut.Find("form").Submit();

        Assert.Equal(new[] { "This password is too common. Choose another one." }, ProblemsOf(cut, "password-new"));
        Assert.Null(ProblemsOf(cut, "password-current"));
    }

    [Fact]
    public void A_server_out_of_reach_blames_no_box()
    {
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Message = "Can't reach the AKML server." };
        var cut = TypedChange("old phrase here", "a long new passphrase");

        cut.Find("form").Submit();

        Assert.Equal("Can't reach the AKML server.", cut.Find("[data-testid=password-problems]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[aria-invalid=true]"));
    }

    // UI test 2026-12-29, FS-2.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void After_a_lost_answer_the_old_password_is_typed_again_unless_the_change_is_due(bool due)
    {
        _team.As("ana").Account!.MustChangePassword = due;
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Message = LostAnswer.OfOwnPassword };
        var cut = TypedChange("old phrase here", "a long new passphrase");

        cut.Find("form").Submit();

        Assert.Equal(LostAnswer.OfOwnPassword, cut.Find("[data-testid=password-problems]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[aria-invalid=true]"));
        Assert.Equal(due ? "old phrase here" : "", cut.Find("[data-testid=password-current]").GetAttribute("value"));
        Assert.Equal("a long new passphrase", cut.Find("[data-testid=password-new]").GetAttribute("value"));
    }

    [Fact]
    public void The_sentence_about_the_lost_answer_stays_until_a_password_is_taken()
    {
        _team.LostPasswordChange = LostPasswordChange.Unknown;
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, CurrentPasswordRefused = true, Problems = new[] { "The current password is not correct.", LostAnswer.OwnPasswordBefore } };
        var cut = TypedChange("", "a long new passphrase");
        string Said() => string.Join(" ", cut.FindAll("[data-testid=password-problems] li").Select(e => e.TextContent));

        cut.Find("form").Submit();
        Assert.Equal("Enter your current password. " + LostAnswer.OwnPasswordBefore, Said());

        cut.Find("[data-testid=password-current]").Input("old phrase here");
        Assert.Equal(LostAnswer.OwnPasswordBefore, Said());
        cut.Find("form").Submit();
        Assert.Equal("The current password is not correct. " + LostAnswer.OwnPasswordBefore, Said());
        Assert.Equal(new[] { "The current password is not correct." }, ProblemsOf(cut, "password-current"));
    }

    [Fact]
    public void A_due_change_that_is_not_made_yet_is_said_once_and_does_not_take_the_focus_again()
    {
        _team.As("ana").Account!.MustChangePassword = true;
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Message = LostAnswer.OfOwnPassword };
        var cut = TypedChange("old phrase here", "a long new passphrase");
        cut.Find("form").Submit();

        _team.RaiseChanged();         // the server is back and has not said anything about it
        Assert.Equal(LostAnswer.OfOwnPassword, cut.Find("[data-testid=password-problems]").TextContent.Trim());

        _team.LostPasswordChange = LostPasswordChange.StillDue;
        _team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.Equal(ChangePassword.NotYetText, cut.Find("[data-testid=password-problems]").TextContent.Trim()));
        Assert.DoesNotContain("not changed", ChangePassword.NotYetText);   // it can still be made
        Assert.Equal("old phrase here", cut.Find("[data-testid=password-current]").GetAttribute("value"));

        cut.Find("[data-testid=password-current]").Input("");
        cut.Find("form").Submit();
        _team.RaiseChanged();         // any other news about the account
        cut.WaitForAssertion(() => Assert.Equal("Enter your current password.", cut.Find("[data-testid=password-problems]").TextContent.Trim()));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public async Task A_due_change_that_was_made_is_said_when_the_page_goes(bool made, bool saidNotYet, bool pressedAgain)
    {
        var notes = new NotificationService();
        _ctx.Services.AddSingleton<INotificationService>(notes);
        _team.As("ana").Account!.MustChangePassword = true;
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Message = LostAnswer.OfOwnPassword };
        var cut = TypedChange("old phrase here", "a long new passphrase");
        cut.Find("form").Submit();
        if (saidNotYet)
        {
            _team.LostPasswordChange = LostPasswordChange.StillDue;
            _team.RaiseChanged();
        }
        if (made) _team.LostPasswordChange = LostPasswordChange.Made;
        if (pressedAgain)
        {
            _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = true };
            cut.Find("form").Submit();
        }

        await _ctx.DisposeComponentsAsync();   // the gate shows the workspace, or the person signed out

        Assert.Equal(made ? new[] { ChangePassword.ChangedAfterAllText } : Array.Empty<string>(), notes.Visible.Select(n => n.Text));
    }

    [Fact]
    public async Task A_second_press_that_makes_the_change_itself_says_nothing_about_an_earlier_one()
    {
        var notes = new NotificationService();
        _ctx.Services.AddSingleton<INotificationService>(notes);
        _team.As("ana").Account!.MustChangePassword = true;
        _team.LostPasswordChange = LostPasswordChange.StillDue;
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Message = LostAnswer.OfOwnPassword };
        var cut = TypedChange("old phrase here", "a long new passphrase");
        cut.Find("form").Submit();
        _team.PasswordAnswer = () => { _team.LostPasswordChange = LostPasswordChange.None; return new PasswordChangeResponse { Ok = true }; };
        cut.Find("form").Submit();

        await _ctx.DisposeComponentsAsync();

        Assert.Empty(notes.Visible);
    }

    // SI-20 (what was left of TV14): role="alert" on the list itself takes its list role away (axe listitem, aria-allowed-role).
    [Fact]
    public void The_problems_are_a_list_inside_the_alert()
    {
        var cut = TypedChange("old phrase here", "abc", "abd");

        cut.Find("form").Submit();

        var alert = cut.Find("[data-testid=password-problems]");
        Assert.Equal("DIV", alert.TagName);
        Assert.Equal("alert", alert.GetAttribute("role"));
        Assert.Equal(2, alert.QuerySelector("ul:not([role])")!.QuerySelectorAll("li").Length);
    }

    [Fact]
    public void While_the_change_runs_the_buttons_keep_their_focus_and_a_second_press_does_nothing()
    {
        var pending = new TaskCompletionSource<PasswordChangeResponse>();
        _team.PasswordAnswerAsync = () => pending.Task;
        var cut = TypedChange("old phrase here", "a long new passphrase");

        cut.Find("form").Submit();
        cut.Find("form").Submit();
        cut.Find("[data-testid=password-signout]").Click();

        Assert.Single(_team.PasswordChanges);
        Assert.Empty(_team.SignOuts);
        foreach (var id in new[] { "password-submit", "password-signout" })
        {
            Assert.False(cut.Find($"[data-testid={id}]").HasAttribute("disabled"), "a disabled button drops focus to the page body");
            Assert.Equal("true", cut.Find($"[data-testid={id}]").GetAttribute("aria-disabled"));
        }
        pending.SetResult(new PasswordChangeResponse { Ok = true });
    }

    // --- seeing what was typed (UI test 2026-12-29, SI-18) -------------------------------------------------

    [Fact]
    public void Show_password_shows_what_was_typed_on_the_sign_in_page()
    {
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-password]").Input("maple river ");
        Assert.Equal("password", cut.Find("[data-testid=signin-password]").GetAttribute("type"));

        cut.Find("[data-testid=signin-show-password]").Change(true);

        var box = cut.Find("[data-testid=signin-password]");
        Assert.Equal("text", box.GetAttribute("type"));
        Assert.Equal("maple river ", box.GetAttribute("value"));
        // A browser that checks spelling online would send the shown password there.
        Assert.Equal("false", box.GetAttribute("spellcheck"));

        cut.Find("[data-testid=signin-show-password]").Change(false);
        Assert.Equal("password", cut.Find("[data-testid=signin-password]").GetAttribute("type"));
    }

    [Fact]
    public void Show_passwords_shows_all_three_on_the_change_password_page()
    {
        var cut = TypedChange("old phrase here", "a long new passphrase");
        var boxes = new[] { "password-current", "password-new", "password-confirm" };
        Assert.All(boxes, id => Assert.Equal("password", cut.Find($"[data-testid={id}]").GetAttribute("type")));

        cut.Find("[data-testid=password-show]").Change(true);

        Assert.All(boxes, id => Assert.Equal("text", cut.Find($"[data-testid={id}]").GetAttribute("type")));
        Assert.All(boxes, id => Assert.Equal("false", cut.Find($"[data-testid={id}]").GetAttribute("spellcheck")));
    }

    [Theory]
    [InlineData("maple river ", true)]
    [InlineData(" maple river", true)]
    [InlineData("maple river\u00A0", true)]
    [InlineData("maple river", false)]
    public void A_refused_password_with_a_space_around_it_is_pointed_out_on_the_sign_in_page(string password, bool hint)
    {
        _team.SignInAnswer = (_, _) => Task.FromResult(new SignInAttempt(false, "The username or password is not correct, or the account cannot sign in now."));
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input(password);
        Assert.Empty(cut.FindAll("[data-testid=signin-space-hint]"));

        cut.Find("form").Submit();

        Assert.Equal(password, Assert.Single(_team.SignIns).Password);   // sent as typed: a space can belong to a password
        Assert.Equal(hint ? 1 : 0, cut.FindAll("[data-testid=signin-space-hint]").Count);
        if (!hint) return;
        Assert.Contains("space", cut.Find("[data-testid=signin-space-hint]").TextContent);
        Assert.Contains(cut.Find("[data-testid=signin-space-hint]").Id!, cut.Find("[data-testid=signin-password]").GetAttribute("aria-describedby")!.Split(' '));
    }

    [Fact]
    public void A_refused_current_password_with_a_space_around_it_is_pointed_out()
    {
        const string wrong = "The current password is not correct.";
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Message = wrong, Problems = new[] { wrong }, CurrentPasswordRefused = true };
        var cut = TypedChange("temporary maple ", "a long new passphrase");

        cut.Find("form").Submit();

        Assert.Equal(2, ProblemsOf(cut, "password-current")!.Length);
        Assert.Contains("space", ProblemsOf(cut, "password-current")![1]);
    }

    // Without a username in the form a password manager cannot tell which account the new password belongs to.
    [Fact]
    public void The_change_password_form_names_its_account_for_a_password_manager()
    {
        var cut = TypedChange("a", "b");

        var name = cut.Find("form input[autocomplete=username]");
        Assert.Equal("alice", name.GetAttribute("value"));
        Assert.True(name.HasAttribute("hidden"));
        Assert.True(name.HasAttribute("readonly"));
    }

    // UI review 2026-12-03, TV9 / R51: a rule says whether it is met with a mark and words, not by colour alone; the form
    // embedded in Settings has an accessible name of its own.
    [Fact]
    public void Each_rule_carries_its_state_as_a_mark_with_a_name()
    {
        _team.As("alice");
        var cut = _ctx.Render<ChangePassword>();
        cut.Find("[data-testid=password-new]").Input("a long new passphrase");

        var items = cut.Find("[data-testid=password-rules]").QuerySelectorAll("li");
        var marks = items.Select(li => li.QuerySelector("svg[role=img]")?.GetAttribute("aria-label")).ToList();
        Assert.Equal(new[] { "Met", "Met", "Not met" }, marks);
    }

    [Fact]
    public void The_embedded_form_is_named_without_a_dangling_reference()
    {
        _team.As("alice");
        var cut = _ctx.Render<ChangePassword>(p => p.Add(x => x.Embedded, true));

        var form = cut.Find("form");
        Assert.Null(form.GetAttribute("aria-labelledby"));
        Assert.Equal("Change password", form.GetAttribute("aria-label"));
    }

    [Fact]
    public void The_rules_follow_what_is_typed()
    {
        _team.As("alice");
        var cut = _ctx.Render<ChangePassword>();
        var rules = () => cut.Find("[data-testid=password-rules]").QuerySelectorAll("li").Select(li => (li.TextContent.Trim(), li.ClassName)).ToList();

        Assert.Contains(rules(), r => r.Item1 == "At least 12 characters" && r.Item2 == "akml-rule-open");
        Assert.Contains(rules(), r => r.Item1 == "Both new passwords match" && r.Item2 == "akml-rule-open");
        // UI test 2026-12-29, CD-6: nothing is typed, so no rule is met yet.
        Assert.Contains(rules(), r => r.Item1 == "Not your username" && r.Item2 == "akml-rule-open");
        Assert.All(cut.FindAll("[data-testid=password-rules] svg[role=img]"), m => Assert.Equal("Not met", m.GetAttribute("aria-label")));

        cut.Find("[data-testid=password-new]").Input("a long new passphrase");
        cut.Find("[data-testid=password-confirm]").Input("a long new passphrase");

        Assert.All(rules(), r => Assert.Equal("akml-rule-met", r.Item2));

        cut.Find("[data-testid=password-new]").Input("alice and more text");
        Assert.Contains(rules(), r => r.Item1 == "Not your username" && r.Item2 == "akml-rule-open");
    }

    [Fact]
    public void The_engines_problems_are_listed()
    {
        _team.As("alice");
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Problems = new[] { "This password is too common. Choose another one." } };
        var cut = _ctx.Render<ChangePassword>();
        cut.Find("[data-testid=password-current]").Input("old phrase here");
        cut.Find("[data-testid=password-new]").Input("unbelievable");
        cut.Find("[data-testid=password-confirm]").Input("unbelievable");

        cut.Find("form").Submit();

        Assert.Equal("This password is too common. Choose another one.", cut.Find("[data-testid=password-problems]").TextContent.Trim());
        Assert.Equal(new[] { ("old phrase here", "unbelievable") }, _team.PasswordChanges);
    }

    [Fact]
    public void Mismatched_passwords_are_refused_here()
    {
        _team.As("alice");
        var cut = _ctx.Render<ChangePassword>();
        cut.Find("[data-testid=password-new]").Input("one long phrase");
        cut.Find("[data-testid=password-confirm]").Input("another long phrase");

        cut.Find("form").Submit();

        Assert.Contains("The new passwords don't match.", cut.Find("[data-testid=password-problems]").TextContent);
        Assert.Empty(_team.PasswordChanges);
    }

    [Fact]
    public void Sign_out_from_the_change_password_page()
    {
        _team.As("alice");
        var cut = _ctx.Render<ChangePassword>();

        cut.Find("[data-testid=password-signout]").Click();

        Assert.Single(_team.SignOuts);
    }
}
