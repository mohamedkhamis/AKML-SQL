using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, ER-5: Administration › Users with hundreds of accounts. The list has pages of 50, every column sorts it, the
/// number of users found stands beside the box, and the page follows the person an action was for.
/// </summary>
public sealed class AdminUsersLongListTests : AdminPageTestBase
{
    private readonly BunitJSModuleInterop _ui;

    public AdminUsersLongListTests()
    {
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.Users.Clear();
        _ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
    }

    private static UserDto User(int n, string status = UserStatuses.Active, bool mustChange = false) => new()
    {
        Id = $"m{n:000}", Username = $"member{1000 - n}", DisplayName = $"Person {n:000}", Status = status, MustChangePassword = mustChange,
        RoleIds = new[] { n % 2 == 0 ? BuiltInRoles.Developer : BuiltInRoles.Analyst }, ActiveSessions = n % 3,
        LastSignInUtc = n % 10 == 0 ? null : new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddHours(n),
    };

    private IRenderedComponent<AdminUsers> Page(int users)
    {
        Admin.Users.AddRange(Enumerable.Range(1, users).Select(n => User(n)));
        return Ctx.Render<AdminUsers>();
    }

    private static string[] Rows(IRenderedComponent<AdminUsers> cut) =>
        cut.FindAll("[data-testid=admin-users] tbody tr").Select(r => r.GetAttribute("data-testid")!["admin-user-".Length..]).ToArray();

    private static string Text(IRenderedComponent<AdminUsers> cut, string id) => cut.Find($"[data-testid={id}]").TextContent.Trim();

    private static void Press(IRenderedComponent<AdminUsers> cut, string id) => cut.Find($"[data-testid={id}]").Click(new MouseEventArgs { Detail = 1 });

    [Fact]
    public void Fifty_users_or_fewer_have_no_pager()
    {
        var cut = Page(50);

        Assert.Equal(50, Rows(cut).Length);
        Assert.Empty(cut.FindAll(".akml-admin-pager"));
        Assert.Equal("50 users", Text(cut, "admin-users-count"));
    }

    [Fact]
    public void A_long_list_has_pages_above_and_below_the_table()
    {
        var cut = Page(120);

        Assert.Equal(50, Rows(cut).Length);
        Assert.Equal("120 users", Text(cut, "admin-users-count"));
        Assert.Equal(new[] { "Pages of users", "Pages of users, below the table" }, cut.FindAll(".akml-admin-pager").Select(p => p.GetAttribute("aria-label")));
        Assert.Equal("true", cut.Find("[data-testid=admin-users-top-previous]").GetAttribute("aria-disabled"));

        Press(cut, "admin-users-top-next");
        Assert.Equal("51–100 of 120", Text(cut, "admin-users-range"));
        Assert.Equal("m051", Rows(cut)[0]);

        Press(cut, "admin-users-last");
        Assert.Equal("101–120 of 120", Text(cut, "admin-users-range"));
        Press(cut, "admin-users-next");   // aria-disabled: nothing
        Assert.Equal(20, Rows(cut).Length);

        Press(cut, "admin-users-first");
        Assert.Equal("m001", Rows(cut)[0]);
    }

    [Fact]
    public void A_page_turned_from_below_is_shown_from_its_top()
    {
        var pages = Ctx.JSInterop.SetupModule("./js/akml-activity.js");
        pages.Mode = JSRuntimeMode.Loose;
        var cut = Page(120);

        Press(cut, "admin-users-top-next");
        Assert.Empty(pages.Invocations["showFromTop"]);
        Press(cut, "admin-users-next");

        Assert.Equal("[data-testid=admin-users-top-next]", Assert.Single(pages.Invocations["showFromTop"]).Arguments[1]);
    }

    [Fact]
    public void Enter_that_stays_down_turns_one_page()
    {
        var cut = Page(200);
        void Enter(bool repeat)
        {
            cut.Find("[data-testid=admin-users-top-next]").KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = repeat });
            cut.Find("[data-testid=admin-users-top-next]").Click(new MouseEventArgs { Detail = 0 });
        }

        Enter(false);
        Enter(true);
        Assert.Equal("51–100 of 200", Text(cut, "admin-users-range"));
        Enter(false);
        Assert.Equal("101–150 of 200", Text(cut, "admin-users-range"));
    }

    [Theory]
    [InlineData("name", "m001", "m120")]
    [InlineData("username", "m120", "m001")]
    [InlineData("roles", "m001", "m002")]       // Analyst before Developer
    [InlineData("signin", "m010", "m119")]      // never signed in stands before every time
    [InlineData("sessions", "m003", "m002")]
    public void Every_column_sorts_both_ways_and_equal_ones_stand_by_name(string column, string firstUp, string firstDown)
    {
        var cut = Page(120);
        if (column == "name") Press(cut, "admin-users-sort-status");

        Press(cut, "admin-users-top-next");
        Press(cut, $"admin-users-sort-{column}");
        Assert.Equal(firstUp, Rows(cut)[0]);
        Assert.Equal("1–50 of 120", Text(cut, "admin-users-range"));   // a new order begins at its start
        var header = cut.Find("th[aria-sort]");
        Assert.Equal("ascending", header.GetAttribute("aria-sort"));
        Assert.NotNull(header.QuerySelector($"[data-testid=admin-users-sort-{column}]"));

        Press(cut, $"admin-users-sort-{column}");
        Assert.Equal(firstDown, Rows(cut)[0]);
        Assert.Equal("descending", cut.Find("th[aria-sort]").GetAttribute("aria-sort"));

        cut.Find($"[data-testid=admin-users-sort-{column}]").Click(new MouseEventArgs { Detail = 2 });   // the rest of a double click
        Assert.Equal(firstDown, Rows(cut)[0]);
    }

    // The accounts that wait for their first sign-in or have a temporary password are one search or one press away.
    [Fact]
    public void Accounts_with_a_password_change_due_are_found_and_sorted_together()
    {
        Admin.Users.Add(User(901, mustChange: true));
        Admin.Users.Add(User(902, UserStatuses.Disabled));
        Admin.Users.Add(User(903, mustChange: true));
        var cut = Page(120);

        Press(cut, "admin-users-sort-status");
        Press(cut, "admin-users-sort-status");
        Assert.Equal(new[] { "m902", "m901", "m903" }, Rows(cut).Take(3));

        cut.Find("[data-testid=admin-user-search]").Input("password change");
        Assert.Equal(new[] { "m901", "m903" }, Rows(cut));
        Assert.Equal("2 of 123 users", Text(cut, "admin-users-count"));
    }

    [Fact]
    public void The_box_that_sorts_the_cards_follows_the_headers()
    {
        var cut = Page(120);
        Press(cut, "admin-users-sort-username");
        Assert.Equal("Username", cut.Find("[data-testid=admin-users-sort]").GetAttribute("value"));

        cut.Find("[data-testid=admin-users-sort]").Change("SignIn-down");
        Assert.Equal("m119", Rows(cut)[0]);
        Assert.Contains("Last sign-in (UTC), newest first", cut.Find("[data-testid=admin-users-sort] option[value=SignIn-down]").TextContent);
    }

    [Fact]
    public void Typing_starts_at_the_first_page_and_the_number_is_said_when_it_stops()
    {
        var cut = Page(120);
        Press(cut, "admin-users-last");

        cut.Find("[data-testid=admin-user-search]").Input("Person 0");

        Assert.Equal("1–50 of 99", Text(cut, "admin-users-range"));
        Assert.Equal("99 of 120 users", Text(cut, "admin-users-count"));
        Assert.Equal("120 users", Text(cut, "admin-users-count-said"));
        cut.WaitForAssertion(() => Assert.Equal("99 of 120 users", Text(cut, "admin-users-count-said")), TimeSpan.FromSeconds(5));

        cut.Find("[data-testid=admin-user-search]").Input("nobody");
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=admin-users-nomatch]")));
        Assert.Empty(cut.FindAll(".akml-admin-pager"));
    }

    [Fact]
    public void One_user_is_not_users()
    {
        Assert.Equal("1 user", Text(Page(1), "admin-users-count"));
    }

    [Fact]
    public void The_last_row_of_the_last_page_can_go()
    {
        var cut = Page(101);
        Press(cut, "admin-users-last");
        Assert.Equal(new[] { "m101" }, Rows(cut));

        Admin.Users.RemoveAll(u => u.Id == "m101");
        Press(cut, "admin-users-refresh");

        Assert.Equal("51–100 of 100", Text(cut, "admin-users-range"));
        Assert.Equal(50, Rows(cut).Length);
    }

    // AD-12: the keyboard stays with the person, also when the change takes the row to another page.
    [Fact]
    public void The_page_follows_the_person_an_action_moved()
    {
        var cut = Page(120);
        Press(cut, "admin-users-sort-status");
        Admin.UserAnswer = r =>
        {
            if (r.Action == UserAdminActions.Disable) Admin.Users.First(u => u.Id == r.UserId).Status = UserStatuses.Disabled;
            return null;
        };

        cut.Find("[data-testid=admin-user-disable-m002]").Click(new MouseEventArgs { Detail = 1 });

        cut.WaitForAssertion(() => Assert.Equal("101–120 of 120", Text(cut, "admin-users-range")));
        Assert.Equal("m002", Rows(cut)[^1]);
        cut.WaitForAssertion(() => Assert.Equal("[data-testid='admin-user-m002'] button", _ui.Invocations["focusIfLost"].Last().Arguments[1]));
    }

    [Fact]
    public void A_new_user_is_shown_on_the_page_they_are_on()
    {
        var cut = Page(120);
        cut.Find("[data-testid=admin-user-search]").Input("Person 001");
        cut.Find("[data-testid=admin-user-add]").Click();
        cut.Find("[data-testid=admin-user-username]").Input("zoe");
        cut.Find("[data-testid=admin-user-display]").Input("Zoe");
        cut.Find("[data-testid=admin-user-role-analyst]").Change(true);
        cut.Find("[data-testid=admin-user-save]").Click();

        cut.WaitForAssertion(() => Assert.Equal("101–121 of 121", Text(cut, "admin-users-range")));
        Assert.Contains("Zoe", cut.Find("[data-testid=admin-users] tbody tr:last-child").TextContent);
    }
}
