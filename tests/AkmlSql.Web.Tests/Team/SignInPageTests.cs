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

    // --- change password ---------------------------------------------------------------------------------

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
