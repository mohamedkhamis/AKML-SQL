using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Shared.Admin;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 live QA cycle 2 (C1–C3, M7, M8, L8): the Users and Roles pages offer a delegated administrator only what the
/// engine would accept. Accounts and roles above them show a note instead of actions, roles and permissions they don't hold
/// can't be ticked, their own account keeps its roles, Reset password asks first and a role in use says who holds it.
/// </summary>
public sealed class AdminDelegationUiTests : AdminPageTestBase
{
    private static readonly string[] Helpdesk = { TeamPermissions.UsersManage, TeamPermissions.RunRead, TeamPermissions.AiUse };

    public AdminDelegationUiTests()
    {
        Ctx.Services.AddSingleton<AkmlSql.Web.Services.INotificationService>(new FakeNotificationService());
        Admin.Roles = new[]
        {
            new RoleDto { Id = BuiltInRoles.Administrator, Name = "Administrator", IsBuiltIn = true, Permissions = TeamPermissions.All.ToArray(), MemberCount = 1 },
            new RoleDto { Id = BuiltInRoles.Developer, Name = "Developer", IsBuiltIn = true, Permissions = TeamPermissions.Work.ToArray(), MemberCount = 1 },
            new RoleDto { Id = BuiltInRoles.Analyst, Name = "Analyst", IsBuiltIn = true, Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.AiUse }, MemberCount = 1 },
            new RoleDto { Id = "helpdesk", Name = "Helpdesk", Permissions = Helpdesk, MemberCount = 1 },
            new RoleDto { Id = "ops", Name = "Operators", Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.RunAdmin }, MemberCount = 0 },
        };
        Admin.Users.Add(new UserDto { Id = "owner", Username = "khamis", DisplayName = "Mohamed Khamis", RoleIds = new[] { BuiltInRoles.Administrator }, IsOwner = true, Status = UserStatuses.Active });
        Admin.Users.Add(new UserDto { Id = "dev", Username = "dana", DisplayName = "Dana", RoleIds = new[] { BuiltInRoles.Developer }, Status = UserStatuses.Active });
        Admin.Users.Add(new UserDto { Id = "ana", Username = "anna", DisplayName = "Anna", RoleIds = new[] { BuiltInRoles.Analyst }, Status = UserStatuses.Active });
        Admin.Users.Add(new UserDto { Id = "id-hal", Username = "hal", DisplayName = "Hal", RoleIds = new[] { "helpdesk" }, Status = UserStatuses.Active });
        Team.As("hal", Helpdesk);
    }

    [Fact]
    public void A_user_delegate_sees_notes_instead_of_actions_on_accounts_above_them()
    {
        var cut = Ctx.Render<AdminUsers>();

        var owner = cut.Find("[data-testid=admin-user-owner]");
        Assert.Equal("Only the owner can change this account.", cut.Find("[data-testid=admin-user-reach-owner]").TextContent);
        Assert.Empty(owner.QuerySelectorAll("button"));

        var dev = cut.Find("[data-testid=admin-user-dev]");
        Assert.Equal("Has permissions you don't have.", cut.Find("[data-testid=admin-user-reach-dev]").TextContent);
        Assert.Equal(DelegationTexts.AccountAbove("Dana"), cut.Find("[data-testid=admin-user-reach-dev]").GetAttribute("title"));
        Assert.Empty(dev.QuerySelectorAll("button"));

        // Anna holds only what Hal holds: every action is offered.
        foreach (var action in new[] { "edit", "disable", "reset", "require", "signout", "delete" })
            Assert.NotNull(cut.Find($"[data-testid=admin-user-{action}-ana]"));
    }

    [Fact]
    public void The_delegates_own_row_offers_only_edit()
    {
        var cut = Ctx.Render<AdminUsers>();

        var self = cut.Find("[data-testid=admin-user-id-hal]");
        Assert.Equal("This is your account.", cut.Find("[data-testid=admin-user-self-id-hal]").TextContent);
        Assert.Equal(new[] { "Edit…" }, self.QuerySelectorAll("button").Select(b => b.TextContent.Trim()));
    }

    /// <summary>Code review of PR #262: the engine refuses Enable and Unlock on an account above the delegate, so the page doesn't
    /// offer them; on an account within reach they stay.</summary>
    [Fact]
    public void Unlock_and_enable_are_offered_only_on_accounts_within_reach()
    {
        Admin.Users.Single(u => u.Id == "dev").LockedUntilUtc = DateTimeOffset.UtcNow.AddMinutes(10);
        Admin.Users.Single(u => u.Id == "owner").Status = UserStatuses.Disabled;
        var ana = Admin.Users.Single(u => u.Id == "ana");
        ana.LockedUntilUtc = DateTimeOffset.UtcNow.AddMinutes(10);
        ana.Status = UserStatuses.Disabled;
        var cut = Ctx.Render<AdminUsers>();

        Assert.Empty(cut.FindAll("[data-testid=admin-user-unlock-dev]"));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-enable-owner]"));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-edit-dev]"));
        Assert.NotNull(cut.Find("[data-testid=admin-user-unlock-ana]"));
        Assert.NotNull(cut.Find("[data-testid=admin-user-enable-ana]"));
    }

    [Fact]
    public void The_editor_offers_only_roles_the_delegate_holds_and_says_why()
    {
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-add]").Click();

        Assert.False(cut.Find("[data-testid=admin-user-role-analyst]").HasAttribute("disabled"));
        Assert.False(cut.Find("[data-testid=admin-user-role-helpdesk]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-testid=admin-user-role-administrator]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-testid=admin-user-role-developer]").HasAttribute("disabled"));
        Assert.Equal("Roles with permissions you don't have can't be given here.", cut.Find("[data-testid=admin-user-roles-note]").TextContent);
    }

    [Fact]
    public void In_their_own_account_the_roles_are_fixed()
    {
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-edit-id-hal]").Click();

        Assert.All(cut.FindAll("[data-testid^=admin-user-role-]"), box => Assert.True(box.HasAttribute("disabled")));
        Assert.Equal(DelegationTexts.OwnRoles, cut.Find("[data-testid=admin-user-roles-note]").TextContent);
    }

    [Fact]
    public void Reset_password_asks_first_and_a_cancel_sends_nothing()
    {
        Dialogs.ConfirmAnswer = _ => false;
        var cut = Ctx.Render<AdminUsers>();

        cut.Find("[data-testid=admin-user-reset-ana]").Click();

        var ask = Dialogs.Confirms.Last();
        Assert.Equal("Reset the password of anna?", ask.Title);
        Assert.Equal("admin-user-reset-confirm", ask.ConfirmTestId);
        Assert.True(ask.Destructive);
        Assert.DoesNotContain(Admin.UserRequests, r => r.Action == UserAdminActions.ResetPassword);
        Assert.Empty(cut.FindAll("[data-testid=admin-user-temp-password]"));
    }

    // --- Roles -------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_role_delegate_cannot_open_copy_or_delete_roles_above_them()
    {
        Team.As("rob", TeamPermissions.RolesManage, TeamPermissions.RunRead, TeamPermissions.AiUse);
        var page = Ctx.Render<AdminRoles>();
        page.WaitForElement("[data-testid=admin-roles]");

        var admin = page.Find($"[data-testid=admin-role-{BuiltInRoles.Administrator}]");
        Assert.Null(admin.QuerySelector("[data-testid=admin-role-copy]"));
        Assert.NotNull(admin.QuerySelector("[data-testid=admin-role-above]"));
        var ops = page.Find("[data-testid=admin-role-ops]");
        Assert.Null(ops.QuerySelector("[data-testid=admin-role-edit]"));
        Assert.Null(ops.QuerySelector("[data-testid=admin-role-delete]"));
        Assert.Equal(DelegationTexts.RoleAbove, ops.QuerySelector("[data-testid=admin-role-above]")!.GetAttribute("title"));
        Assert.NotNull(page.Find($"[data-testid=admin-role-{BuiltInRoles.Analyst}]").QuerySelector("[data-testid=admin-role-copy]"));
    }

    [Fact]
    public void The_role_editor_offers_only_permissions_the_delegate_holds()
    {
        Team.As("rob", TeamPermissions.RolesManage, TeamPermissions.RunRead);
        var page = Ctx.Render<AdminRoles>();
        page.WaitForElement("[data-testid=admin-roles]");
        page.Find("[data-testid=admin-role-add]").Click();

        Assert.False(page.Find("[data-testid='admin-role-permission-run.read']").HasAttribute("disabled"));
        Assert.True(page.Find("[data-testid='admin-role-permission-users.manage']").HasAttribute("disabled"));
        Assert.True(page.Find("[data-testid='admin-role-permission-run.admin']").HasAttribute("disabled"));
        Assert.Equal("Permissions you don't have can't be given to a role.", page.Find("[data-testid=admin-role-beyond-note]").TextContent);
    }

    [Fact]
    public void Deleting_a_role_in_use_says_who_holds_it_without_asking()
    {
        Team.As("khamis", TeamPermissions.All.ToArray());
        var page = Ctx.Render<AdminRoles>();
        page.WaitForElement("[data-testid=admin-roles]");
        var before = Dialogs.Confirms.Count;

        page.Find("[data-testid=admin-role-helpdesk] [data-testid=admin-role-delete]").Click();

        Assert.Equal("Helpdesk is held by 1 user. Take it away from them on the Users page, then delete it.",
            page.Find("[data-testid=admin-roles-message]").TextContent);
        Assert.Equal(before, Dialogs.Confirms.Count);
        Assert.DoesNotContain(Admin.RoleRequests, r => r.Action == RoleAdminActions.Delete);
    }

    [Fact]
    public void The_built_in_badge_sits_apart_from_the_name()
    {
        Team.As("khamis", TeamPermissions.All.ToArray());
        var page = Ctx.Render<AdminRoles>();
        page.WaitForElement("[data-testid=admin-roles]");

        // Review TV-badge and live QA cycle 2 (L8): a space separates the name from its badge.
        var cell = page.Find($"[data-testid=admin-role-{BuiltInRoles.Analyst}] td");
        Assert.Equal("Analyst Built in", System.Text.RegularExpressions.Regex.Replace(cell.TextContent, @"\s+", " ").Trim());
    }
}
