using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Services;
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

    public SignInPageTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<ITeamAccount>(_team);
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
    public void While_waiting_the_button_reads_signing_in_and_is_disabled()
    {
        var pending = new TaskCompletionSource<SignInAttempt>();
        _team.SignInAnswer = (_, _) => pending.Task;
        var cut = _ctx.Render<SignIn>();
        cut.Find("[data-testid=signin-username]").Input("alice");
        cut.Find("[data-testid=signin-password]").Input("secret phrase");

        cut.Find("form").Submit();

        var button = cut.Find("[data-testid=signin-submit]");
        Assert.Equal("Signing in…", button.TextContent.Trim());
        Assert.True(button.HasAttribute("disabled"));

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

        cut.Find("form").Submit();

        Assert.Equal("Enter your username and password.", cut.Find("[data-testid=signin-error]").TextContent.Trim());
        Assert.Empty(_team.SignIns);
    }

    [Fact]
    public void An_ended_sessions_reason_is_shown()
    {
        _team.SignInReason = "Your session has ended because an administrator ended it. Sign in again.";

        var cut = _ctx.Render<SignIn>();

        Assert.Equal(_team.SignInReason, cut.Find("[data-testid=signin-reason]").TextContent.Trim());
        Assert.NotNull(cut.Find("[data-testid=signin-help]"));
    }

    [Fact]
    public void Out_of_reach_the_form_is_disabled()
    {
        var cut = _ctx.Render<SignIn>(p => p.Add(x => x.Unreachable, true));

        Assert.NotNull(cut.Find("[data-testid=signin-unreachable]"));
        Assert.True(cut.Find("[data-testid=signin-submit]").HasAttribute("disabled"));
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

        _ctx.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(cut.Find("[data-testid=signin-username]"));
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
    [Fact]
    public void The_change_password_page_focuses_the_current_password_on_load_but_settings_does_not()
    {
        _team.As("alice");
        var cut = _ctx.Render<ChangePassword>();
        _ctx.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(cut.Find("[data-testid=password-current]"));

        using var embeddedCtx = new BunitContext();
        embeddedCtx.JSInterop.Mode = JSRuntimeMode.Loose;
        embeddedCtx.Services.AddSingleton<ITeamAccount>(_team);
        embeddedCtx.Render<ChangePassword>(p => p.Add(x => x.Embedded, true));
        embeddedCtx.JSInterop.VerifyNotInvoke("Blazor._internal.domWrapper.focus");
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

    [Fact]
    public void A_refusal_without_policy_problems_puts_focus_in_the_current_password()
    {
        _team.As("alice");
        _team.PasswordAnswer = () => new PasswordChangeResponse { Ok = false, Message = "The current password is not correct." };
        var cut = _ctx.Render<ChangePassword>();
        var currentRef = RefOf(cut.Find("[data-testid=password-current]"));
        cut.Find("[data-testid=password-current]").Input("wrong");
        cut.Find("[data-testid=password-new]").Input("a long new passphrase");
        cut.Find("[data-testid=password-confirm]").Input("a long new passphrase");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(2, _ctx.JSInterop.VerifyFocusAsyncInvoke(2).Count));
        Assert.Equal(currentRef, LastFocused());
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
