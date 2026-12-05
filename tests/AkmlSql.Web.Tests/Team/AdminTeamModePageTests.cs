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
        Assert.True(cut.Find("[data-testid=admin-team-disable]").HasAttribute("disabled"));

        cut.Find("[data-testid=admin-team-disable-confirm]").Input("turn off");
        Assert.True(cut.Find("[data-testid=admin-team-disable]").HasAttribute("disabled"));

        cut.Find("[data-testid=admin-team-disable-confirm]").Input("TURN OFF");
        Assert.False(cut.Find("[data-testid=admin-team-disable]").HasAttribute("disabled"));
        cut.Find("[data-testid=admin-team-disable]").Click();

        Assert.Equal(new[] { "TURN OFF" }, Admin.Disables);
        Assert.Single(Team.SignOuts);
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
