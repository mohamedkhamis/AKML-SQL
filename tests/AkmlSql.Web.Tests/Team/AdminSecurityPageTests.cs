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

    // UI review 2026-12-03, TA15: the browser's own bubble stopped a wrong value next to a stale app message, and a value
    // that is not a whole number (1.5) was dropped without a word.
    [Fact]
    public void The_page_checks_the_fields_itself_and_names_a_value_that_is_not_a_whole_number()
    {
        var cut = Ctx.Render<AdminSecurity>();
        Assert.True(cut.Find("[data-testid=admin-policy]").HasAttribute("novalidate"));

        cut.Find("[data-testid=admin-policy-lockout-minutes]").Change("1.5");
        cut.Find("[data-testid=admin-policy-save]").Click();

        Assert.Contains("Lockout minutes must be a whole number between 1 and 1440.", cut.Find("[data-testid=admin-policy-problems]").TextContent);
        Assert.Equal("true", cut.Find("[data-testid=admin-policy-lockout-minutes]").GetAttribute("aria-invalid"));
        Assert.Equal("1.5", cut.Find("[data-testid=admin-policy-lockout-minutes]").GetAttribute("value"));
        Assert.Empty(Admin.PolicySets);
    }

    [Fact]
    public void A_change_clears_the_old_messages()
    {
        var cut = Ctx.Render<AdminSecurity>();
        cut.Find("[data-testid=admin-policy-min-length]").Change("6");
        cut.Find("[data-testid=admin-policy-save]").Click();
        Assert.NotEmpty(cut.FindAll("[data-testid=admin-policy-problems]"));

        cut.Find("[data-testid=admin-policy-min-length]").Change("12");

        Assert.Empty(cut.FindAll("[data-testid=admin-policy-problems]"));
        Assert.Null(cut.Find("[data-testid=admin-policy-min-length]").GetAttribute("aria-invalid"));
    }

    // UI review 2026-12-03, TV14: role="alert" on a ul took away its list role, so its items were outside a list.
    [Fact]
    public void The_problems_are_a_list_inside_the_alert()
    {
        var cut = Ctx.Render<AdminSecurity>();
        cut.Find("[data-testid=admin-policy-min-length]").Change("6");
        cut.Find("[data-testid=admin-policy-save]").Click();

        var alert = cut.Find("[data-testid=admin-policy-problems]");
        Assert.Equal("alert", alert.GetAttribute("role"));
        Assert.NotEqual("UL", alert.TagName);
        Assert.NotEmpty(alert.QuerySelectorAll("ul > li"));
    }
}
