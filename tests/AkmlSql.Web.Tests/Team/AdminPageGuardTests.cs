using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Admin;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T048, contracts/web-ui.md §10): someone without a page's permission sees the refusal at any Administration
/// address and the page sends no request. Live QA 2026-12-02 (QA-03): the refusal names the permission the page needs,
/// keeps the Administration pages the user may open, and links to the Editor; a first sign-in that lands on such a page
/// opens the Editor instead and says why.
/// </summary>
public sealed class AdminPageGuardTests : AdminPageTestBase
{
    private readonly FakeNotificationService _notifications = new();

    public AdminPageGuardTests() => Ctx.Services.AddSingleton<INotificationService>(_notifications);

    [Theory]
    [InlineData(typeof(AdminUsers))]
    [InlineData(typeof(AdminActivity))]
    [InlineData(typeof(AdminSecurity))]
    [InlineData(typeof(AdminTeamMode))]
    [InlineData(typeof(AdminHome))]
    public void A_non_administrator_sees_the_refusal_and_nothing_is_sent(Type page)
    {
        Team.As("dev", TeamPermissions.RunRead, TeamPermissions.FoldersShare);

        var cut = Ctx.Render(builder => { builder.OpenComponent(0, page); builder.CloseComponent(); });

        Assert.Contains("permission", cut.Find("[data-testid=admin-not-available-reason] strong").ParentElement!.TextContent);
        Assert.Equal("editor", cut.Find("[data-testid=admin-not-available-editor]").GetAttribute("href"));
        Assert.Empty(cut.FindAll("[data-testid=admin-not-available-first]"));   // no Administration page to offer
        Assert.Empty(Admin.Calls);
    }

    [Fact]
    public void The_refusal_names_the_permission_the_page_needs()
    {
        Team.As("dev", TeamPermissions.RunRead);

        var cut = Ctx.Render<AdminUsers>();

        var reason = cut.Find("[data-testid=admin-not-available-reason]");
        Assert.Equal("Users needs the Manage users permission, which your account does not have.", reason.TextContent.Trim());
        Assert.Equal("Manage users", reason.QuerySelector("strong")!.TextContent);
        Assert.Equal("Users", cut.Find("h1").TextContent.Trim());
    }

    [Fact]
    public void A_delegate_refused_one_page_keeps_the_pages_they_may_open_and_a_link_to_the_first()
    {
        Team.As("reviewer", TeamPermissions.ActivityReview);

        var cut = Ctx.Render<AdminUsers>();

        Assert.Contains(TeamPermissions.Label(TeamPermissions.UsersManage), cut.Find("[data-testid=admin-not-available-reason]").TextContent);
        // The list itself is the layout's (AdminLayoutTests).
        Assert.Equal(new[] { "folders", "activity" }, AdminPages.AllowedFor(Team).Select(p => p.Id));
        var first = cut.Find("[data-testid=admin-not-available-first]");
        Assert.Equal("admin/folders", first.GetAttribute("href"));
        Assert.Equal("Open Shared folders", first.TextContent.Trim());
        Assert.Empty(Admin.Calls);
    }

    [Fact]
    public void A_page_any_administration_permission_opens_says_so()
    {
        var folders = AdminPages.Find("folders")!;

        Assert.Equal("any administration permission", AdminPages.PermissionText(folders));
        Team.As("dev", TeamPermissions.RunRead);
        var refused = Ctx.Render<AdminPage>(p => p.Add(x => x.PageId, "folders").Add(x => x.Title, "Shared folders"));
        Assert.Equal("Shared folders needs any administration permission, which your account does not have.",
            refused.Find("[data-testid=admin-not-available-reason]").TextContent.Trim());
        Assert.Equal("Manage shared connections and grants", AdminPages.PermissionText(AdminPages.Find("connections")!));
    }

    [Fact]
    public void Without_team_mode_every_administration_page_is_refused()
    {
        var cut = Ctx.Render<AdminUsers>();

        Assert.Contains("Team mode is off", cut.Find("[data-testid=admin-not-available-reason]").TextContent);
        Assert.Empty(Admin.Calls);
    }

    [Fact]
    public void A_first_sign_in_on_a_refused_page_opens_the_editor_and_says_why()
    {
        Team.As("ana", TeamPermissions.RunRead);
        Team.ShowFirstSignInNotice = true;

        Ctx.Render<AdminUsers>();

        Assert.EndsWith("/editor", Ctx.Services.GetRequiredService<NavigationManager>().Uri);
        var (text, kind) = Assert.Single(_notifications.Sent);
        Assert.Equal("Your account can't open Administration › Users, so the Editor opened instead.", text);
        Assert.Equal(NotificationKind.Info, kind);
        Assert.Empty(Admin.Calls);
    }

    [Fact]
    public void A_first_sign_in_on_an_allowed_page_stays()
    {
        Team.As("hr", TeamPermissions.UsersManage);
        Team.ShowFirstSignInNotice = true;

        var cut = Ctx.Render<AdminUsers>();

        Assert.NotNull(cut.Find("[data-testid=admin-page-users]"));
        Assert.DoesNotContain("/editor", Ctx.Services.GetRequiredService<NavigationManager>().Uri);
        Assert.Empty(_notifications.Sent);
    }

    [Fact]
    public void A_users_manager_sees_users_but_not_team_mode()
    {
        Team.As("hr", TeamPermissions.UsersManage);

        var users = Ctx.Render<AdminUsers>();
        Assert.NotNull(users.Find("[data-testid=admin-page-users]"));
        Assert.Contains(AdminPages.AllowedFor(Team), p => p.Id == "users");
        Assert.DoesNotContain(AdminPages.AllowedFor(Team), p => p.Id == "team-mode");

        var calls = Admin.Calls.Count;
        var teamMode = Ctx.Render<AdminTeamMode>();
        Assert.NotNull(teamMode.Find("[data-testid=admin-not-available]"));
        Assert.Contains("Manage Team mode policies", teamMode.Find("[data-testid=admin-not-available-reason]").TextContent);
        Assert.Equal(calls, Admin.Calls.Count);
    }

    [Fact]
    public void Admin_opens_the_first_allowed_page()
    {
        Team.As("hr", TeamPermissions.UsersManage);

        Ctx.Render<AdminHome>();

        Assert.EndsWith("/admin/users", Ctx.Services.GetRequiredService<NavigationManager>().Uri);
    }
}
