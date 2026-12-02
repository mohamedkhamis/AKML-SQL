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
}
