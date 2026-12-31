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

/// <summary>Spec 048 (T048): Administration › Team mode — turning off needs TURN OFF and a browser on the server.</summary>
public sealed class AdminTeamModePageTests : AdminPageTestBase
{
    public AdminTeamModePageTests()
    {
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.Status = new TeamStatusResponse { Ok = true, State = TeamStates.On, OwnerUsername = "khamis", Supported = true };
    }

    [Fact]
    public void Turning_off_needs_the_typed_confirmation()
    {
        Team.CanManageTeamHere = true;
        var cut = Ctx.Render<AdminTeamMode>();

        Assert.Contains("Running statements get 30 seconds to finish.", cut.Find("[data-testid=admin-team-consequences]").TextContent);
        // UI test 2026-12-29, SI-22: the open tabs of every person are out of reach too.
        Assert.Contains("Open query tabs and AI agents stay in each person's browser", cut.Find("[data-testid=admin-team-consequences]").TextContent);
        Assert.True(cut.Find("[data-testid=admin-team-disable]").HasAttribute("disabled"));

        cut.Find("[data-testid=admin-team-disable-confirm]").Input("turn off");
        Assert.True(cut.Find("[data-testid=admin-team-disable]").HasAttribute("disabled"));

        cut.Find("[data-testid=admin-team-disable-confirm]").Input("TURN OFF");
        Assert.False(cut.Find("[data-testid=admin-team-disable]").HasAttribute("disabled"));
        cut.Find("[data-testid=admin-team-disable]").Click();

        Assert.Equal(new[] { "TURN OFF" }, Admin.Disables);
        Assert.Single(Team.SignOuts);
    }

    // UI test 2026-12-29, SI-11: the page the turn-on ends on offered nothing but turning Team mode off again.
    [Fact]
    public void Right_after_the_turn_on_it_says_what_comes_next_and_where()
    {
        Admin.Users.Add(new UserDto { Id = "owner", Username = "khamis", IsOwner = true });
        Admin.Users.Add(new UserDto { Id = "gone", Username = "gone", Status = UserStatuses.Deleted });
        var cut = Ctx.Render<AdminTeamMode>();

        Assert.Equal("Team mode is on, and nobody else can sign in yet.", cut.Find("[data-testid=admin-team-next-text]").TextContent);
        Assert.Equal("admin/users", cut.Find("[data-testid=admin-team-next-users]").GetAttribute("href"));
        Assert.Equal("admin/connections", cut.Find("[data-testid=admin-team-next-connections]").GetAttribute("href"));
        var page = cut.Markup;
        Assert.True(page.IndexOf("admin-team-next-heading", StringComparison.Ordinal) < page.IndexOf("admin-team-disable-heading", StringComparison.Ordinal));
    }

    [Fact]
    public void What_is_done_already_is_no_next_step()
    {
        Admin.Users.Add(new UserDto { Id = "owner", Username = "khamis", IsOwner = true });
        Admin.Users.Add(new UserDto { Id = "dina", Username = "dina" });
        var cut = Ctx.Render<AdminTeamMode>();
        Assert.Equal("Team mode is on, and no database connection is shared yet.", cut.Find("[data-testid=admin-team-next-text]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=admin-team-next-users]"));

        Admin.SharedConnections.Add(new SharedConnectionDto { Id = "c1", Name = "Northwind" });
        Assert.Empty(Ctx.Render<AdminTeamMode>().FindAll("[data-testid=admin-team-next]"));
    }

    [Fact]
    public void Somebody_who_may_not_manage_users_or_connections_is_not_sent_there()
    {
        Team.As("keeper", TeamPermissions.TeamManage);

        var cut = Ctx.Render<AdminTeamMode>();

        Assert.Empty(cut.FindAll("[data-testid=admin-team-next]"));
        Assert.Empty(Admin.UserRequests);
        Assert.Empty(Admin.ConnectionRequests);
    }

    [Fact]
    public void Turning_off_is_disabled_away_from_the_server()
    {
        Team.CanManageTeamHere = false;
        var cut = Ctx.Render<AdminTeamMode>();

        Assert.NotNull(cut.Find("[data-testid=admin-team-disable-unavailable]"));
        Assert.True(cut.Find("[data-testid=admin-team-disable-confirm]").HasAttribute("disabled"));
        Assert.True(cut.Find("[data-testid=admin-team-disable]").HasAttribute("disabled"));
    }

    [Fact]
    public void An_engine_refusal_is_shown()
    {
        Team.CanManageTeamHere = true;
        Admin.DisableAnswer = new TeamDisableResponse { Ok = false, Message = "Turn Team mode on or off from a browser on the AKML server." };
        var cut = Ctx.Render<AdminTeamMode>();
        cut.Find("[data-testid=admin-team-disable-confirm]").Input("TURN OFF");

        cut.Find("[data-testid=admin-team-disable]").Click();

        Assert.Equal(Admin.DisableAnswer.Message, cut.Find("[data-testid=admin-team-disable-message]").TextContent.Trim());
        Assert.Empty(Team.SignOuts);
    }
}
