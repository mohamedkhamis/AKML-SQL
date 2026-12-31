using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Admin;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 live QA cycle 2 (L1, L4, M10): the old Team settings address, the lockout hint on the sign-in page, and the
/// audit log's events in words.
/// </summary>
public sealed class LiveQaCycle2SmallFixesTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeTeamAccount _team = new();

    public LiveQaCycle2SmallFixesTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<ITeamAccount>(_team);
    }

    public void Dispose() => _ctx.Dispose();

    [Fact]
    public void The_lockout_hint_appears_after_three_failed_sign_ins_and_not_before()
    {
        _team.SignInAnswer = (_, _) => Task.FromResult(new SignInAttempt(false, "The username or password is not correct, or the account cannot sign in now."));
        var cut = _ctx.Render<SignIn>();

        for (var i = 1; i <= SignIn.LockoutHintAfter; i++)
        {
            cut.Find("[data-testid=signin-username]").Input("alice");
            cut.Find("[data-testid=signin-password]").Input("wrong " + i);
            cut.Find("form").Submit();
            var hints = cut.FindAll("[data-testid=signin-lockout-hint]").Count;
            Assert.Equal(i >= SignIn.LockoutHintAfter ? 1 : 0, hints);
        }
        Assert.Contains("ask an administrator to unlock it", cut.Find("[data-testid=signin-lockout-hint]").TextContent);
    }

    [Theory]
    [InlineData("statement.refused", "Statement refused")]
    [InlineData("grid.applied", "Grid edits applied")]
    [InlineData("sign_in", "Sign-in")]
    [InlineData("connection.grants_changed", "Connection access changed")]
    [InlineData("backup.passphrase_changed", "Backup passphrase changed")]
    [InlineData("backup.folder_changed", "Backup folder changed")]
    [InlineData("something.new", "something.new")]
    public void Audit_events_read_in_words_and_an_unknown_id_as_it_is(string id, string label)
    {
        Assert.Equal(label, AuditLabels.Event(id));
    }

    // UI test 2026-12-29, AD-21: a failed attempt read "Signed in".
    [Theory]
    [InlineData("sign_in", "succeeded", "Sign-in")]
    [InlineData("sign_in", "failed", "Sign-in failed")]
    [InlineData("sign_in", "refused", "Sign-in failed")]
    [InlineData("password.changed", "failed", "Password change failed")]
    [InlineData("team.enabled", "failed", "Turning on Team mode failed")]
    [InlineData("statement.run", "failed", "Statement run")]
    [InlineData("support.unlock", "failed", "support.unlock (failed)")]
    [InlineData("user.deleted", "refused", "User deleted (refused)")]
    [InlineData("grid.applied", "timed_out", "Grid edits applied (timed out)")]
    [InlineData("statement.refused", "refused", "Statement refused")]
    [InlineData("backup.failed", "failed", "Backup failed")]
    [InlineData("statement.run", "cancelled", "Statement run")]
    public void An_event_that_did_not_happen_does_not_read_as_if_it_did(string id, string outcome, string label)
    {
        Assert.Equal(label, AuditLabels.Event(id, outcome));
    }

    [Fact]
    public void Every_audit_event_appears_once_in_the_filter_groups()
    {
        var ids = AuditLabels.Groups.SelectMany(g => g.Events).Select(e => e.Id).ToArray();
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.Contains("statement.refused", ids);
        Assert.Equal("Timed out", AuditLabels.Outcome("timed_out"));
    }

    [Theory]
    [InlineData(true, "admin/team-mode")]
    [InlineData(false, "settings/account")]
    public void The_team_settings_address_goes_to_administration_once_team_mode_is_on(bool manager, string expected)
    {
        using var host = new AkmlSql.Web.Tests.Settings.SettingsPageHost();
        var team = new FakeTeamAccount().As("khamis", manager ? TeamPermissions.All.ToArray() : new[] { TeamPermissions.RunRead });
        host.Ctx.Services.AddSingleton<ITeamAccount>(team);
        host.Nav.NavigateTo("/settings/team");

        host.Ctx.Render<AkmlSql.Web.Pages.Settings>(p => p.Add(x => x.Section, "team"));

        Assert.EndsWith(expected, host.Nav.Uri);
    }
}
