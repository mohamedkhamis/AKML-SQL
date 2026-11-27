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
/// Spec 048 (T048, contracts/web-ui.md §10): a non-administrator at any Administration address sees "This page is for
/// administrators." and the page sends no request.
/// </summary>
public sealed class AdminPageGuardTests : AdminPageTestBase
{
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

        Assert.Equal("This page is for administrators.", cut.Find("[data-testid=admin-not-available] p").TextContent.Trim());
        Assert.Empty(Admin.Calls);
    }

    [Fact]
    public void Without_team_mode_every_administration_page_is_refused()
    {
        var cut = Ctx.Render<AdminUsers>();

        Assert.NotNull(cut.Find("[data-testid=admin-not-available]"));
        Assert.Empty(Admin.Calls);
    }

    [Fact]
    public void A_users_manager_sees_users_but_not_team_mode()
    {
        Team.As("hr", TeamPermissions.UsersManage);

        var users = Ctx.Render<AdminUsers>();
        Assert.NotNull(users.Find("[data-testid=admin-page-users]"));
        Assert.NotNull(users.Find("[data-testid=admin-nav-users]"));
        Assert.Empty(users.FindAll("[data-testid=admin-nav-team-mode]"));

        var calls = Admin.Calls.Count;
        var teamMode = Ctx.Render<AdminTeamMode>();
        Assert.NotNull(teamMode.Find("[data-testid=admin-not-available]"));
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
