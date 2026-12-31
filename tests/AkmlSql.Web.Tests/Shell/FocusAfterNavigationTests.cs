using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Settings;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// UI test 2026-12-29, PO-4 and PO-5: when what had the keyboard focus leaves the page, the page's title takes it. What
/// "leaves" means is asked in the browser (<c>akml-ui.focus.test.mjs</c>); here: when it is asked.
/// </summary>
public sealed class FocusAfterNavigationTests : BunitContext
{
    private readonly BunitJSModuleInterop _ui;

    public FocusAfterNavigationTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ui = JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
    }

    private int Asked => _ui.Invocations["focusPageTitleIfLost"].Count;

    [Fact]
    public void Another_page_asks_once_and_the_first_one_or_a_change_inside_a_page_does_not()
    {
        var cut = Render<FocusAfterNavigation>(p => p.Add(x => x.Page, typeof(AkmlSql.Web.Pages.History)));
        Assert.Equal(0, Asked);

        cut.Render(p => p.Add(x => x.Page, typeof(AkmlSql.Web.Pages.Settings)));
        cut.WaitForAssertion(() => Assert.Equal(1, Asked));

        cut.Render(p => p.Add(x => x.Page, typeof(AkmlSql.Web.Pages.Settings)));   // /settings/general to /settings/editor
        Assert.Equal(1, Asked);

        cut.Render(p => p.Add(x => x.Page, typeof(AkmlSql.Web.Pages.History)));
        cut.WaitForAssertion(() => Assert.Equal(2, Asked));
    }

    [Theory]
    [InlineData(typeof(AkmlSql.Web.Pages.SignInRoute))]
    [InlineData(typeof(AkmlSql.Web.Pages.Admin.AdminHome))]
    public void An_address_that_only_sends_on_is_not_the_first_page(Type route)
    {
        var cut = Render<FocusAfterNavigation>(p => p.Add(x => x.Page, route));
        cut.Render(p => p.Add(x => x.Page, typeof(AkmlSql.Web.Pages.History)));
        Assert.Equal(0, Asked);

        cut.Render(p => p.Add(x => x.Page, route));
        Assert.Equal(0, Asked);
        cut.Render(p => p.Add(x => x.Page, typeof(AkmlSql.Web.Pages.Settings)));
        cut.WaitForAssertion(() => Assert.Equal(1, Asked));
    }

    [Fact]
    public void The_app_has_it_beside_the_router_view()
    {
        // The full name: "<Shared.FocusAfterNavigation" compiles too, as an unknown HTML element that does nothing.
        var app = File.ReadAllText(Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web", "App.razor"));
        Assert.Contains("<AkmlSql.Web.Shared.FocusAfterNavigation Page=\"@routeData.PageType\" />", app);
    }

    [Fact]
    public void The_settings_title_is_asked_to_take_the_focus_only_when_AI_is_taken_away()
    {
        using var host = new SettingsPageHost();
        var ui = host.Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        int Titles() => ui.Invocations["focusPageTitleIfLost"].Count;
        var team = new FakeTeamAccount().As("ana", TeamPermissions.RunRead, TeamPermissions.AiUse);
        host.Ctx.Services.AddSingleton<ITeamAccount>(team);
        var page = host.Open("settings/ai-assistance");
        page.WaitForAssertion(() => page.Find("[data-testid=ai-agents]"));

        team.RaiseChanged();
        Assert.Equal(0, Titles());

        void Allow(params string[] permissions) { team.Account!.Permissions = permissions; team.RaiseChanged(); }
        Allow(TeamPermissions.RunRead);
        page.WaitForAssertion(() => Assert.Equal(1, Titles()));
        page.Find("[data-testid=ai-not-permitted]");

        Allow(TeamPermissions.RunRead);
        Allow(TeamPermissions.RunRead, TeamPermissions.AiUse);
        page.WaitForAssertion(() => page.Find("[data-testid=ai-agents]"));
        Assert.Equal(1, Titles());
    }
}
