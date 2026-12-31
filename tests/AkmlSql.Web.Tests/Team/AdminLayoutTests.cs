using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Admin;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, AD-54: the list of Administration pages belongs to a layout every page shares, so a link that was
/// pressed is still there, and still focused, on the page it opened.
/// </summary>
public sealed class AdminLayoutTests : AdminPageTestBase
{
    private NavigationManager Nav => Ctx.Services.GetRequiredService<NavigationManager>();

    private static RenderFragment Page(string text) => builder => builder.AddContent(0, text);

    [Fact]
    public void Every_administration_page_uses_the_layout_with_the_list()
    {
        var pages = typeof(AdminUsers).Assembly.GetTypes()
            .Where(t => t.GetCustomAttributes(typeof(RouteAttribute), false).Cast<RouteAttribute>().Any(r => r.Template.StartsWith("/admin", StringComparison.Ordinal)))
            .ToList();

        Assert.Equal(AdminPages.All.Count + 1, pages.Count);   // and the bare /admin
        Assert.All(pages, p => Assert.Equal(typeof(AdminLayout), p.GetCustomAttributes(typeof(LayoutAttribute), true).Cast<LayoutAttribute>().Single().LayoutType));
        Assert.Equal(typeof(MainLayout), typeof(AdminLayout).GetCustomAttributes(typeof(LayoutAttribute), true).Cast<LayoutAttribute>().Single().LayoutType);
    }

    [Fact]
    public void The_pressed_link_stays_when_the_page_changes_and_becomes_the_current_one()
    {
        Team.As("owner", TeamPermissions.All.ToArray());
        Nav.NavigateTo("admin/users");
        var cut = Ctx.Render<AdminLayout>(p => p.Add(l => l.Body, Page("users")));
        var nav = cut.FindComponent<AdminNav>().Instance;
        Assert.Equal("admin-nav-users", cut.Find("[aria-current=page]").GetAttribute("data-testid"));

        Nav.NavigateTo("admin/security?from=menu");
        cut.Render(p => p.Add(l => l.Body, Page("security")));

        Assert.Same(nav, cut.FindComponent<AdminNav>().Instance);
        Assert.Equal("admin-nav-security", cut.Find("[aria-current=page]").GetAttribute("data-testid"));
        Assert.Contains("security", cut.Markup);
    }

    /// <summary>"Open Connections" on a refused page goes with that page: the title of the new one takes the focus. A reload, and
    /// an account that changes on the same page, leave it alone.</summary>
    [Fact]
    public void A_link_that_went_with_its_page_gives_the_focus_to_the_new_title()
    {
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        Team.As("keeper", TeamPermissions.ConnectionsManage);
        Nav.NavigateTo("admin/users");
        var cut = Ctx.Render<AdminLayout>(p => p.Add(l => l.Body, Page("refused")));
        Team.RaiseChanged();
        cut.Render(p => p.Add(l => l.Body, Page("refused")));
        Assert.Empty(ui.Invocations["focusIfLost"]);

        Nav.NavigateTo("admin/connections");
        cut.Render(p => p.Add(l => l.Body, Page("connections")));

        cut.WaitForAssertion(() => Assert.Equal("#admin-title", Assert.Single(ui.Invocations["focusIfLost"]).Arguments[1]));
    }

    [Fact]
    public void The_list_follows_the_permissions_and_goes_when_there_is_none()
    {
        Team.As("ana", TeamPermissions.RunRead);
        Nav.NavigateTo("admin/connections");
        var cut = Ctx.Render<AdminLayout>(p => p.Add(l => l.Body, Page("connections")));
        Assert.Empty(cut.FindAll(".akml-admin-nav"));
        Assert.NotNull(cut.Find(".akml-admin--alone"));

        Team.As("ana", TeamPermissions.ConnectionsManage);
        Team.RaiseChanged();

        cut.WaitForElement("[data-testid=admin-nav-connections][aria-current=page]");
        Assert.NotNull(cut.Find("[data-testid=admin-nav-folders]"));
        Assert.Empty(cut.FindAll("[data-testid=admin-nav-users]"));
        Assert.Empty(cut.FindAll(".akml-admin--alone"));
    }
}
