using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T048, contracts/web-ui.md §10): Administration › Users — the table and its actions, the temporary password
/// shown once, the delete dialog's choices and the last-administrator refusal in place.
/// </summary>
public sealed class AdminUsersPageTests : AdminPageTestBase
{
    public AdminUsersPageTests()
    {
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.Users.Add(new UserDto { Id = "owner", Username = "khamis", DisplayName = "Mohamed Khamis", RoleIds = new[] { BuiltInRoles.Administrator }, IsOwner = true, Status = UserStatuses.Active, ActiveSessions = 1 });
        Admin.Users.Add(new UserDto { Id = "u2", Username = "dana", DisplayName = "Dana", RoleIds = new[] { BuiltInRoles.Developer }, Status = UserStatuses.Active });
    }

    [Fact]
    public void The_table_lists_each_user_with_roles_and_status()
    {
        var cut = Ctx.Render<AdminUsers>();

        var row = cut.Find("[data-testid=admin-user-u2]");
        Assert.Contains("Dana", row.TextContent);
        Assert.Contains("Developer", row.TextContent);
        Assert.Equal("Active", cut.Find("[data-testid=admin-user-status-u2]").TextContent.Trim());
        Assert.Contains("(owner)", cut.Find("[data-testid=admin-user-owner]").TextContent);
    }

    [Theory]
    [InlineData(12, 16)]
    [InlineData(128, 128)]
    public void Adding_a_user_shows_its_temporary_password_once_with_copy(int minimum, int expectedLength)
    {
        Team.Account!.PasswordMinLength = minimum;
        var cut = Ctx.Render<AdminUsers>();

        cut.Find("[data-testid=admin-user-add]").Click();
        cut.Find("[data-testid=admin-user-username]").Input("erin");
        cut.Find("[data-testid=admin-user-display]").Input("Erin");
        cut.Find("[data-testid=admin-user-role-developer]").Change(true);
        cut.Find("[data-testid=admin-user-save]").Click();

        var create = Admin.UserRequests.Single(r => r.Action == UserAdminActions.Create);
        Assert.Equal(expectedLength, create.TemporaryPassword!.Length);
        Assert.Equal(new[] { BuiltInRoles.Developer }, create.User!.RoleIds);
        cut.WaitForAssertion(() => Assert.Equal(create.TemporaryPassword, cut.Find("[data-testid=admin-user-temp-password]").TextContent.Trim()));
        Assert.NotNull(cut.Find("[data-testid=admin-user-temp-copy]"));

        cut.Find("[data-testid=admin-user-temp-done]").Click();
        Assert.Empty(cut.FindAll("[data-testid=admin-user-temp-password]"));
    }

    [Fact]
    public void A_reset_shows_the_new_temporary_password()
    {
        Team.Account!.PasswordMinLength = 24;
        var cut = Ctx.Render<AdminUsers>();

        cut.Find("[data-testid=admin-user-reset-u2]").Click();

        var reset = Admin.UserRequests.Single(r => r.Action == UserAdminActions.ResetPassword);
        Assert.Equal("u2", reset.UserId);
        Assert.Equal(24, reset.TemporaryPassword!.Length);
        cut.WaitForAssertion(() => Assert.Equal(reset.TemporaryPassword, cut.Find("[data-testid=admin-user-temp-password]").TextContent.Trim()));
    }

    [Fact]
    public void Disable_asks_first()
    {
        var cut = Ctx.Render<AdminUsers>();

        Dialogs.ConfirmAnswer = _ => false;
        cut.Find("[data-testid=admin-user-disable-u2]").Click();
        Assert.DoesNotContain(Admin.UserRequests, r => r.Action == UserAdminActions.Disable);

        Dialogs.ConfirmAnswer = _ => true;
        cut.Find("[data-testid=admin-user-disable-u2]").Click();
        Assert.Contains(Admin.UserRequests, r => r.Action == UserAdminActions.Disable && r.UserId == "u2");
    }

    [Fact]
    public void The_last_administrator_refusal_is_shown_in_place()
    {
        const string text = "This is the last active administrator. Give another active account the Administrator role first.";
        Admin.UserAnswer = r => r.Action == UserAdminActions.Disable ? new UserAdminResponse { Ok = false, Message = text } : null;
        var cut = Ctx.Render<AdminUsers>();

        // Live QA cycle 2 (C2): the owner's row offers nothing to another administrator, so the refusal is shown for Dana's.
        cut.Find("[data-testid=admin-user-disable-u2]").Click();

        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find("[data-testid=admin-users-message]").TextContent.Trim()));
    }

    [Fact]
    public void The_delete_dialog_offers_the_transfer_only_with_the_library()
    {
        var cut = Ctx.Render<AdminUsers>();

        cut.Find("[data-testid=admin-user-delete-u2]").Click();
        Assert.NotNull(cut.Find("[data-testid=admin-user-delete-dialog]"));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-transfer]"));

        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        var delete = Admin.UserRequests.Single(r => r.Action == UserAdminActions.Delete);
        Assert.True(delete.DeletePrivateQueries);
        Assert.Null(delete.TransferQueriesToUserId);
    }

    [Fact]
    public void With_the_library_the_delete_dialog_transfers_to_the_chosen_user()
    {
        Bridge.EngineCapabilities = new[] { "library.v1" };
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        cut.Find("[data-testid=admin-user-delete-transfer]").Change(true);
        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        Assert.Contains("Choose who receives", cut.Find("[data-testid=admin-user-delete-message]").TextContent);

        cut.Find("[data-testid=admin-user-delete-to]").Change("owner");
        cut.Find("[data-testid=admin-user-delete-confirm]").Click();

        var delete = Admin.UserRequests.Single(r => r.Action == UserAdminActions.Delete);
        Assert.False(delete.DeletePrivateQueries);
        Assert.Equal("owner", delete.TransferQueriesToUserId);
    }

    // UI review 2026-12-03, TA10: "Delete them" was chosen on open, so Delete… then Delete removed the private queries
    // without the administrator ever choosing it.
    [Fact]
    public void The_delete_dialog_chooses_nothing_for_the_private_queries()
    {
        Bridge.EngineCapabilities = new[] { "library.v1" };
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        Assert.False(cut.Find("[data-testid=admin-user-delete-transfer]").HasAttribute("checked"));
        Assert.False(cut.Find("[data-testid=admin-user-delete-queries]").HasAttribute("checked"));
        Assert.Contains("cannot be undone", cut.Find("[data-testid=admin-user-delete-dialog]").TextContent);

        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        Assert.Contains("Choose who receives", cut.Find("[data-testid=admin-user-delete-message]").TextContent);
        Assert.DoesNotContain(Admin.UserRequests, r => r.Action == UserAdminActions.Delete);

        cut.Find("[data-testid=admin-user-delete-queries]").Change(true);
        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        Assert.True(Admin.UserRequests.Single(r => r.Action == UserAdminActions.Delete).DeletePrivateQueries);
    }

    // UI review 2026-12-03, TA10: Delete was offered on the administrator's own row.
    [Fact]
    public void Delete_is_not_offered_on_your_own_row()
    {
        Team.Account!.UserId = "owner";
        var cut = Ctx.Render<AdminUsers>();

        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-owner]"));
        Assert.NotNull(cut.Find("[data-testid=admin-user-delete-u2]"));
    }

    // Review R08: the engine refuses to delete the owner, so another administrator is not offered it either.
    [Fact]
    public void Delete_is_not_offered_on_the_owners_row_to_another_administrator()
    {
        Admin.Users.Add(new UserDto { Id = "u3", Username = "sam", DisplayName = "Sam", RoleIds = new[] { BuiltInRoles.Administrator }, Status = UserStatuses.Active });
        Team.Account!.UserId = "u3";
        var cut = Ctx.Render<AdminUsers>();

        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-owner]"));
        Assert.NotNull(cut.Find("[data-testid=admin-user-delete-u2]"));
    }

    // Merged engine fix d1 (TeamUserDeletion.RecipientUnavailable): a recipient deleted since the list was read is refused,
    // and the list is read again so it leaves the select.
    [Fact]
    public void A_recipient_that_no_longer_exists_leaves_the_list_after_the_refusal()
    {
        const string text = "The account chosen to receive the private queries is no longer available. Choose another account, or delete the queries.";
        Bridge.EngineCapabilities = new[] { "library.v1" };
        Admin.Users.Add(new UserDto { Id = "u3", Username = "erin", DisplayName = "Erin", Status = UserStatuses.Active });
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();
        cut.Find("[data-testid=admin-user-delete-to]").Change("u3");
        Admin.UserAnswer = r =>
        {
            if (r.Action != UserAdminActions.Delete) return null;
            Admin.Users.RemoveAll(u => u.Id == "u3");   // deleted elsewhere meanwhile
            return new UserAdminResponse { Ok = false, Message = text };
        };

        cut.Find("[data-testid=admin-user-delete-confirm]").Click();

        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find("[data-testid=admin-user-delete-message]").TextContent.Trim()));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-to] option[value=u3]"));
        Assert.NotNull(cut.Find("[data-testid=admin-user-delete-dialog]"));
    }

    // UI review 2026-12-03, TA2/TV1: the dialog root also carried akml-dialog-body (flex: 1 1 auto) and grew to the window.
    // TV14: its list had no accessible name. TA3 (this dialog): no key handler, no focus move.
    [Fact]
    public void The_delete_dialog_is_a_dialog_with_a_body_a_footer_and_a_named_list()
    {
        Bridge.EngineCapabilities = new[] { "library.v1" };
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        var dialog = cut.Find("[data-testid=admin-user-delete-dialog]");
        Assert.DoesNotContain("akml-dialog-body", dialog.ClassList);
        Assert.NotNull(dialog.QuerySelector(":scope > .akml-dialog-body"));
        Assert.NotNull(dialog.QuerySelector(":scope > .akml-dialog-footer [data-testid=admin-user-delete-cancel]"));
        Assert.False(string.IsNullOrWhiteSpace(cut.Find("[data-testid=admin-user-delete-to]").GetAttribute("aria-label")));

        dialog.KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-dialog]"));
    }

    // UI review 2026-12-03, TA5: Reset password and Sign out everywhere acted on one click; two actions said nothing.
    [Fact]
    public void Reset_password_and_sign_out_everywhere_ask_first()
    {
        var cut = Ctx.Render<AdminUsers>();
        Dialogs.ConfirmAnswer = _ => false;

        cut.Find("[data-testid=admin-user-reset-u2]").Click();
        cut.Find("[data-testid=admin-user-signout-u2]").Click();

        Assert.DoesNotContain(Admin.UserRequests, r => r.Action is UserAdminActions.ResetPassword or UserAdminActions.SignOutEverywhere);
        Assert.Contains(Dialogs.Confirms, d => d.ConfirmTestId == "admin-user-reset-confirm" && d.Destructive);
        Assert.Contains(Dialogs.Confirms, d => d.ConfirmTestId == "admin-user-signout-confirm" && d.Destructive);
    }

    [Fact]
    public void Every_action_says_what_it_did()
    {
        var cut = Ctx.Render<AdminUsers>();

        cut.Find("[data-testid=admin-user-signout-u2]").Click();
        cut.WaitForAssertion(() => Assert.Contains(Notes.Sent, n => n.Text.Contains("Signed out dana everywhere") && n.Kind == NotificationKind.Success));

        cut.Find("[data-testid=admin-user-require-u2]").Click();
        cut.WaitForAssertion(() => Assert.Contains(Notes.Sent, n => n.Text.Contains("dana must change their password")));

        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        cut.Find("[data-testid=admin-user-save]").Click();
        cut.WaitForAssertion(() => Assert.Contains(Notes.Sent, n => n.Text == "Saved dana."));
    }

    // UI review 2026-12-03, TA4: no way to find a user; the list was in username order under a Name column.
    [Fact]
    public void The_list_is_in_name_order_and_the_box_finds_a_user()
    {
        Admin.Users.Add(new UserDto { Id = "u3", Username = "-minus", DisplayName = "Zed", Status = UserStatuses.Active });
        var cut = Ctx.Render<AdminUsers>();

        var rows = cut.FindAll("[data-testid=admin-users] tbody tr").Select(r => r.GetAttribute("data-testid")).ToArray();
        Assert.Equal(new[] { "admin-user-u2", "admin-user-owner", "admin-user-u3" }, rows);

        cut.Find("[data-testid=admin-user-search]").Input("DEVEL");
        Assert.Equal(new[] { "admin-user-u2" }, cut.FindAll("[data-testid=admin-users] tbody tr").Select(r => r.GetAttribute("data-testid")));

        cut.Find("[data-testid=admin-user-search]").Input("nobody");
        Assert.Empty(cut.FindAll("[data-testid=admin-users] tbody tr"));
        Assert.Contains("No user matches", cut.Find("[data-testid=admin-users-nomatch]").TextContent);
    }

    // UI review 2026-12-03, TA13: local time, month first ("12/03/2026 11:49") next to UTC year-first on Activity.
    [Fact]
    public void Times_are_utc_year_first_and_say_so()
    {
        Admin.Users[1].LastSignInUtc = new DateTimeOffset(2026, 12, 3, 9, 49, 20, TimeSpan.Zero);
        Admin.Users[1].LockedUntilUtc = new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero);
        var cut = Ctx.Render<AdminUsers>();

        Assert.Contains("Last sign-in (UTC)", cut.Find("[data-testid=admin-users] thead").TextContent);
        Assert.Contains("2026-12-03 09:49", cut.Find("[data-testid=admin-user-u2]").TextContent);
        Assert.Equal("Locked until 2026-12-03 10:15 UTC", cut.Find("[data-testid=admin-user-status-u2]").TextContent.Trim());
    }

    // UI review 2026-12-03, TA4/TV12: the actions cell was itself a flex box (its line stopped short of the row's) and the
    // table pushed the page sideways at 1024 px; the row Delete was the solid confirm style (TV15 item 4).
    [Fact]
    public void Row_actions_sit_in_a_box_inside_the_cell_and_the_table_scrolls_in_its_own_box()
    {
        var cut = Ctx.Render<AdminUsers>();

        Assert.NotNull(cut.Find(".akml-admin-table-wrap > [data-testid=admin-users]"));
        var delete = cut.Find("[data-testid=admin-user-delete-u2]");
        Assert.Equal("DIV", delete.ParentElement!.TagName);
        Assert.Contains("akml-admin-row-actions", delete.ParentElement.ClassList);
        Assert.DoesNotContain("akml-btn--danger", delete.ClassList);
    }
}
