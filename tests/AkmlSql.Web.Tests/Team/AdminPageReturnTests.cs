using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, LE-2: a permission is taken away while something is open on an Administration page, and given back. The page
/// comes back as if it had just been opened: no dialog, question or list opens by itself, and no confirmation is still typed.
/// </summary>
public sealed class AdminPageReturnTests : AdminPageTestBase
{
    private const string Password = "[data-testid=admin-user-temp-password]";

    private readonly DialogService _dialogs = new();

    public AdminPageReturnTests()
    {
        Ctx.Services.AddSingleton<IDialogService>(_dialogs);
        Admin.Users.Add(new UserDto { Id = "u1", Username = "sara", DisplayName = "Sara", RoleIds = new[] { BuiltInRoles.Analyst }, Status = UserStatuses.Active });
        Admin.AuditAnswer = _ => new AuditSearchResponse { Total = 1, Entries = new[] { new AuditEntryDto { Id = 7, Event = "signin.ok", Username = "sara", Outcome = "ok" } } };
        Admin.Status = new TeamStatusResponse { Ok = true, State = TeamStates.On, OwnerUsername = "sara" };
        Team.CanManageTeamHere = true;
        Give();
    }

    private void Give()
    {
        Team.As("owner", TeamPermissions.All.ToArray());
        Team.RaiseChanged();
    }

    private IRenderedComponent<T> Page<T>(string content) where T : IComponent
    {
        var cut = Ctx.Render<T>();
        cut.WaitForElement(content);
        return cut;
    }

    private void Take(IRenderedComponent<IComponent> cut)
    {
        Team.As("owner", TeamPermissions.RunRead);
        Team.RaiseChanged();
        cut.WaitForElement("[data-testid=admin-not-available]");
    }

    private void TakeAndGive(IRenderedComponent<IComponent> cut, string content)
    {
        Take(cut);
        Give();
        cut.WaitForElement(content);
    }

    [Theory]
    [InlineData("admin-user-add", "admin-user-editor")]
    [InlineData("admin-user-edit-u1", "admin-user-editor")]
    [InlineData("admin-user-delete-u1", "admin-user-delete-dialog")]
    public void Users_a_dialog_does_not_come_back(string button, string dialog)
    {
        var cut = Page<AdminUsers>("[data-testid=admin-user-u1]");
        cut.Find($"[data-testid={button}]").Click();
        cut.WaitForElement($"[data-testid={dialog}]");

        TakeAndGive(cut, "[data-testid=admin-user-u1]");

        Assert.Empty(cut.FindAll($"[data-testid={dialog}]"));
    }

    [Theory]
    [InlineData("admin-user-disable-u1")]
    [InlineData("admin-user-require-u1")]
    [InlineData("admin-user-signout-u1")]
    [InlineData("admin-user-reset-u1")]
    public void Users_a_question_goes_with_the_permission_and_with_the_page(string button)
    {
        var cut = Page<AdminUsers>("[data-testid=admin-user-u1]");
        cut.Find($"[data-testid={button}]").Click();
        Assert.NotNull(_dialogs.Current);

        Take(cut);

        cut.WaitForAssertion(() => Assert.Null(_dialogs.Current));
        Give();
        cut.WaitForElement("[data-testid=admin-user-u1]");
        Assert.Null(_dialogs.Current);

        cut.Find($"[data-testid={button}]").Click();   // and it can be asked again
        Assert.NotNull(_dialogs.Current);
        cut.Instance.DisposeAsync().AsTask().Wait();   // the session ended: the sign-in page takes the place of the app, not of its dialogs
        Assert.Null(_dialogs.Current);
        Assert.DoesNotContain(Admin.UserRequests, r => r.Action != UserAdminActions.List);
    }

    /// <summary>LE-2: the question stood over the refusal, and could be confirmed when the permission was back.</summary>
    [Fact]
    public void Connections_the_question_goes_with_the_permission_and_with_the_page()
    {
        Admin.SharedConnections.Add(new SharedConnectionDto { Id = "c1", Name = "Sales", Kind = ConnectionKinds.SqlServer, Server = "sql01" });
        var cut = Page<AdminConnections>("[data-testid=admin-connection-c1]");
        cut.Find("[data-testid=admin-connection-delete]").Click();
        Assert.NotNull(_dialogs.Current);

        Take(cut);

        cut.WaitForAssertion(() => Assert.Null(_dialogs.Current));
        Give();
        cut.WaitForElement("[data-testid=admin-connection-c1]");
        Assert.Null(_dialogs.Current);

        cut.Find("[data-testid=admin-connection-delete]").Click();   // and it can be asked again
        Assert.NotNull(_dialogs.Current);
        cut.Instance.DisposeAsync().AsTask().Wait();
        Assert.Null(_dialogs.Current);
        Assert.DoesNotContain(Admin.ConnectionRequests, r => r.Action == SharedConnectionAdminActions.Delete);
    }

    [Fact]
    public void Connections_a_question_of_another_page_stays()
    {
        var cut = Page<AdminConnections>("[data-testid=admin-connection-add]");
        _ = _dialogs.ConfirmAsync(new DialogRequest { Title = "Another" });

        Take(cut);

        Assert.Equal("Another", _dialogs.Current?.Confirm?.Title);
    }

    [Fact]
    public void Users_a_question_of_another_page_stays()
    {
        var cut = Page<AdminUsers>("[data-testid=admin-user-u1]");
        _ = _dialogs.ConfirmAsync(new DialogRequest { Title = "Another" });

        Take(cut);

        Assert.Equal("Another", _dialogs.Current?.Confirm?.Title);
    }

    [Fact]
    public void Users_a_temporary_password_shown_only_once_is_still_there()
    {
        var cut = Page<AdminUsers>("[data-testid=admin-user-u1]");
        cut.Find("[data-testid=admin-user-reset-u1]").Click();
        _dialogs.Complete(_dialogs.Current!, true);
        var password = cut.WaitForElement(Password).TextContent;

        TakeAndGive(cut, "[data-testid=admin-user-u1]");

        Assert.Equal(password, cut.Find(Password).TextContent);
    }

    [Fact]
    public void Roles_neither_the_editor_nor_the_question_comes_back()
    {
        var cut = Page<AdminRoles>("[data-testid=admin-role-add]");
        cut.Find("[data-testid=admin-role-add]").Click();
        cut.WaitForElement("[data-testid=admin-role-editor]");

        TakeAndGive(cut, "[data-testid=admin-role-add]");

        Assert.Empty(cut.FindAll("[data-testid=admin-role-editor]"));
        Assert.Null(_dialogs.Current);
    }

    [Fact]
    public void Team_mode_the_typed_confirmation_is_gone()
    {
        var cut = Page<AdminTeamMode>("[data-testid=admin-team-state]");
        cut.Find("[data-testid=admin-team-disable-confirm]").Input(TeamDisableRequest.ConfirmText);
        Assert.False(cut.Find("[data-testid=admin-team-disable]").HasAttribute("disabled"));

        TakeAndGive(cut, "[data-testid=admin-team-state]");

        Assert.Equal(string.Empty, cut.Find("[data-testid=admin-team-disable-confirm]").GetAttribute("value") ?? string.Empty);
        Assert.True(cut.Find("[data-testid=admin-team-disable]").HasAttribute("disabled"));
    }

    [Fact]
    public void Activity_the_list_of_events_is_closed()
    {
        var cut = Page<AdminActivity>("[data-testid=audit-row-7]");
        cut.Find("[data-testid=audit-events]").Click();
        Assert.True(cut.Find("[data-testid=audit-events-picker]").HasAttribute("open"));

        TakeAndGive(cut, "[data-testid=audit-row-7]");

        Assert.False(cut.Find("[data-testid=audit-events-picker]").HasAttribute("open"));
    }

    [Fact]
    public void Security_shows_the_stored_policy_and_not_what_was_typed()
    {
        var cut = Page<AdminSecurity>("[data-testid=admin-policy]");
        var stored = cut.Find("[data-testid=admin-policy-min-length]").GetAttribute("value");
        cut.Find("[data-testid=admin-policy-min-length]").Input("99");

        TakeAndGive(cut, "[data-testid=admin-policy]");

        cut.WaitForAssertion(() => Assert.Equal(stored, cut.Find("[data-testid=admin-policy-min-length]").GetAttribute("value")));
    }
}
