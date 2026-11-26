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

/// <summary>Spec 048 (T048): Administration › Security — the policy and its ranges.</summary>
public sealed class AdminSecurityPageTests : AdminPageTestBase
{
    public AdminSecurityPageTests() => Team.As("khamis", TeamPermissions.All.ToArray());

    [Fact]
    public void Each_field_shows_its_range_and_a_value_out_of_range_is_refused_here()
    {
        var cut = Ctx.Render<AdminSecurity>();

        var min = cut.Find("[data-testid=admin-policy-min-length]");
        Assert.Equal("8", min.GetAttribute("min"));
        Assert.Equal("128", min.GetAttribute("max"));

        min.Change("6");
        cut.Find("[data-testid=admin-policy-save]").Click();

        Assert.Contains("Minimum password length must be between 8 and 128.", cut.Find("[data-testid=admin-policy-problems]").TextContent);
        Assert.Empty(Admin.PolicySets);
    }

    [Fact]
    public void A_valid_change_is_saved()
    {
        var cut = Ctx.Render<AdminSecurity>();

        cut.Find("[data-testid=admin-policy-idle-minutes]").Change("60");
        cut.Find("[data-testid=admin-policy-save]").Click();

        Assert.Equal(60, Assert.Single(Admin.PolicySets).IdleMinutes);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=admin-policy-saved]")));
    }

    [Fact]
    public void The_engines_conflict_is_shown()
    {
        Admin.PolicyAnswer = p => new TeamPolicyResponse { Ok = false, Conflict = true, Problems = new[] { "Someone else changed the policy. Reload it and try again." }, Policy = p };
        var cut = Ctx.Render<AdminSecurity>();

        cut.Find("[data-testid=admin-policy-save]").Click();

        Assert.Contains("Someone else changed the policy.", cut.Find("[data-testid=admin-policy-problems]").TextContent);
    }
}
