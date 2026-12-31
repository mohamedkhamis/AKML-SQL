using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29: Administration › Users while other people work too. What is typed survives a render (AD-4), a conflict
/// leads to the current values (AD-9), the keyboard stays with the person it was on (AD-12), a role is never shown as its id
/// (AD-14), the list can be read again and searched by status (AD-15), and every row button names its person (AD-27).
/// </summary>
public sealed class AdminUsersColleagueTests : AdminPageTestBase
{
    private readonly BunitJSModuleInterop _ui;

    public AdminUsersColleagueTests()
    {
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.Users.Add(User("u2", "dana", "Dana", 4));
        Admin.Users.Add(User("u3", "erin", "Erin", 7));
        Ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
    }

    private static UserDto User(string id, string name, string display, int version, params string[] roles) => new()
    {
        Id = id, Username = name, DisplayName = display, RowVersion = version, Status = UserStatuses.Active,
        RoleIds = roles.Length == 0 ? new[] { BuiltInRoles.Developer } : roles,
    };

    private IRenderedComponent<AdminUsers> Page() => Ctx.Render<AdminUsers>();

    private static string? Value(IRenderedComponent<AdminUsers> cut, string testId) => cut.Find($"[data-testid={testId}]").GetAttribute("value");

    private UserAdminRequest[] Sent(string action) => Admin.UserRequests.Where(r => r.Action == action).ToArray();

    /// <summary>Stores <paramref name="stored"/> as a colleague would; a save that names an older version is a conflict.</summary>
    private void ColleagueSaves(UserDto stored)
    {
        Admin.Users[Admin.Users.FindIndex(u => u.Id == stored.Id)] = stored;
        Admin.UserAnswer = r =>
        {
            if (r.Action != UserAdminActions.Update) return null;
            var now = Admin.Users.First(u => u.Id == r.UserId);
            return r.User!.RowVersion == now.RowVersion ? null : new UserAdminResponse { Ok = false, Conflict = true, Users = new[] { now } };
        };
    }

    // AD-4: every render of the page copied the stored values over what was typed, and Save then stored nothing and said "Saved".
    [Fact]
    public void What_was_typed_in_the_edit_dialog_survives_a_change_of_the_connection_or_the_permissions()
    {
        var cut = Page();
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        cut.Find("[data-testid=admin-user-username]").Input("dana.typed");
        cut.Find("[data-testid=admin-user-display]").Input("Dana Typed");
        cut.Find("[data-testid=admin-user-email]").Input("dana@example.com");
        cut.Find("[data-testid=admin-user-role-developer]").Change(false);
        cut.Find("[data-testid=admin-user-role-analyst]").Change(true);

        cut.InvokeAsync(() => Team.RaiseChanged());

        Assert.Equal("Dana Typed", Value(cut, "admin-user-display"));
        Assert.False(cut.Find("[data-testid=admin-user-role-developer]").HasAttribute("checked"));
        cut.Find("[data-testid=admin-user-save]").Click();
        var sent = Assert.Single(Sent(UserAdminActions.Update)).User!;
        Assert.Equal(("dana.typed", "Dana Typed", "dana@example.com", 4), (sent.Username, sent.DisplayName, sent.Email, sent.RowVersion));
        Assert.Equal(new[] { BuiltInRoles.Analyst }, sent.RoleIds);
    }

    // AD-9: "Close this and open it again to see the change." showed the old values again, and every save was the same conflict.
    [Fact]
    public void After_a_conflict_opening_the_user_again_shows_the_current_values_and_saves()
    {
        var cut = Page();
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        var changed = User("u2", "dana", "Dana", 5);
        changed.Email = "colleague@example.com";
        ColleagueSaves(changed);
        cut.Find("[data-testid=admin-user-display]").Input("Mine");

        cut.Find("[data-testid=admin-user-save]").Click();

        cut.WaitForAssertion(() => Assert.Contains("Someone else changed this account.", cut.Find("[data-testid=admin-user-problems]").TextContent));
        Assert.Equal("Mine", Value(cut, "admin-user-display"));   // what was typed can still be read
        // Never the newer version with the older values: that would undo the colleague's change without a word.
        cut.Find("[data-testid=admin-user-save]").Click();
        Assert.All(Sent(UserAdminActions.Update), r => Assert.Equal(4, r.User!.RowVersion));

        cut.Find("[data-testid=admin-user-cancel]").Click();
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        Assert.Equal("colleague@example.com", Value(cut, "admin-user-email"));
        cut.Find("[data-testid=admin-user-display]").Input("Mine");
        cut.Find("[data-testid=admin-user-save]").Click();
        cut.WaitForAssertion(() => Assert.Contains(("Saved dana.", NotificationKind.Success), Notes.Sent));
        Assert.Equal((5, "colleague@example.com"), (Sent(UserAdminActions.Update)[^1].User!.RowVersion, Sent(UserAdminActions.Update)[^1].User!.Email));
    }

    /// <summary>UI test 2026-12-29, RT-21: Edit pressed again while the list was still on its way started from the version before one's own save, and
    /// that save was "someone else".</summary>
    [Fact]
    public async Task A_second_edit_before_the_list_is_read_again_starts_from_the_saved_version()
    {
        var cut = Page();
        Admin.UserAnswer = r => r.Action == UserAdminActions.Update
            ? new UserAdminResponse { Ok = true, Users = new[] { User("u2", "dana", r.User!.DisplayName, r.User.RowVersion + 1) } } : null;
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        cut.Find("[data-testid=admin-user-display]").Input("Dana One");
        var save = Admin.Gate = new TaskCompletionSource();
        var saving = cut.Find("[data-testid=admin-user-save]").ClickAsync(new());
        var list = Admin.Gate = new TaskCompletionSource();
        await cut.InvokeAsync(save.SetResult);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=admin-user-save]")));

        cut.Find("[data-testid=admin-user-edit-u2]").Click();

        Assert.Equal("Dana One", Value(cut, "admin-user-display"));
        cut.Find("[data-testid=admin-user-display]").Input("Dana Two");
        var again = cut.Find("[data-testid=admin-user-save]").ClickAsync(new());
        Assert.Equal(new[] { 4, 5 }, Sent(UserAdminActions.Update).Select(r => r.User!.RowVersion));
        Admin.Gate = null;
        await cut.InvokeAsync(list.SetResult);
        await Task.WhenAll(saving, again).WaitAsync(TimeSpan.FromSeconds(10));
    }

    // AD-9, with one administrator: the new user chose their own password, which raises the version and changes nothing here.
    [Fact]
    public void A_change_that_touches_nothing_in_the_form_is_not_a_conflict_for_the_administrator()
    {
        var cut = Page();
        ColleagueSaves(User("u2", "dana", "Dana", 5));
        var answer = Admin.UserAnswer!;
        var versions = new List<int>();
        Admin.UserAnswer = r => { if (r.User != null) versions.Add(r.User.RowVersion); return answer(r); };
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        cut.Find("[data-testid=admin-user-display]").Input("Dana New");

        cut.Find("[data-testid=admin-user-save]").Click();

        cut.WaitForAssertion(() => Assert.Contains(("Saved dana.", NotificationKind.Success), Notes.Sent));
        Assert.Equal(new[] { 4, 5 }, versions);
        Assert.Equal("Dana New", Sent(UserAdminActions.Update)[^1].User!.DisplayName);
    }

    [Fact]
    public void A_user_deleted_by_a_colleague_leaves_the_list_and_the_focus_goes_to_the_search_box()
    {
        var cut = Page();
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        Admin.Users.RemoveAt(0);
        Admin.UserAnswer = r => r.Action == UserAdminActions.Update ? new UserAdminResponse { Ok = false, Message = "The account does not exist." } : null;
        cut.Find("[data-testid=admin-user-save]").Click();
        cut.WaitForAssertion(() => Assert.Contains("The account does not exist.", cut.Find("[data-testid=admin-user-problems]").TextContent));

        cut.Find("[data-testid=admin-user-cancel]").Click();

        Assert.Empty(cut.FindAll("[data-testid=admin-user-u2]"));
        cut.WaitForAssertion(() => Assert.Equal("[data-testid='admin-user-search']", _ui.Invocations["focusIfLost"][^1].Arguments[1]));
    }

    // AD-12: rows had no key, so the row that had the focus was reused for the next person.
    [Fact]
    public void A_row_stays_the_same_element_when_the_list_changes_around_it()
    {
        var cut = Page();
        // The roles' list is a component inside the row: with Dana's row reused for Erin, it was Dana's.
        var erin = cut.FindComponents<NameList>()[1].Instance;
        Admin.Users.RemoveAt(0);

        cut.Find("[data-testid=admin-users-refresh]").Click();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=admin-users] tbody tr")));
        Assert.Same(erin, Assert.Single(cut.FindComponents<NameList>()).Instance);
    }

    [Fact]
    public void After_a_deletion_the_focus_goes_to_the_search_box()
    {
        var cut = Page();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();
        Admin.UserAnswer = r =>
        {
            if (r.Action != UserAdminActions.Delete) return null;
            Admin.Users.RemoveAt(0);
            return new UserAdminResponse { Ok = true };
        };

        cut.Find("[data-testid=admin-user-delete-confirm]").Click();

        cut.WaitForAssertion(() => Assert.Equal("[data-testid='admin-user-search']", _ui.Invocations["focusIfLost"][^1].Arguments[1]));
    }

    [Fact]
    public void After_a_rename_the_focus_stays_with_the_same_person()
    {
        var cut = Page();
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        cut.Find("[data-testid=admin-user-display]").Input("Zed");
        Admin.UserAnswer = r => { if (r.Action == UserAdminActions.Update) Admin.Users[0].DisplayName = r.User!.DisplayName; return null; };

        cut.Find("[data-testid=admin-user-save]").Click();

        cut.WaitForAssertion(() => Assert.Contains("admin-user-u2'", (string)_ui.Invocations["focusIfLost"][^1].Arguments[1]!));
    }

    // AD-12: the refusal stood at the top of the page only, thousands of pixels above the row.
    [Fact]
    public void A_refused_action_is_said_in_a_notification_too_and_announced_once()
    {
        const string text = "The account does not exist.";
        var cut = Page();
        Admin.UserAnswer = r => r.Action == UserAdminActions.RequirePasswordChange ? new UserAdminResponse { Ok = false, Message = text } : null;

        cut.Find("[data-testid=admin-user-require-u2]").Click();

        cut.WaitForAssertion(() => Assert.Contains((text, NotificationKind.Error), Notes.Sent));
        var message = cut.Find("[data-testid=admin-users-message]");
        Assert.Equal(text, message.TextContent.Trim());
        Assert.False(message.HasAttribute("role"));   // the notification is the live region
    }

    [Fact]
    public void A_second_press_while_an_action_runs_sends_nothing_and_keeps_the_button()
    {
        Admin.Users[0].Status = UserStatuses.Disabled;
        var cut = Page();
        Admin.Gate = new TaskCompletionSource();

        cut.Find("[data-testid=admin-user-enable-u2]").Click();
        var button = cut.Find("[data-testid=admin-user-enable-u2]");
        Assert.Equal("true", button.GetAttribute("aria-disabled"));
        Assert.False(button.HasAttribute("disabled"));
        Assert.Null(cut.Find("[data-testid=admin-user-disable-u3]").GetAttribute("aria-disabled"));
        button.Click();
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();
        cut.Find("[data-testid=admin-user-require-u2]").Click();

        Assert.Single(Sent(UserAdminActions.Enable));
        Assert.Empty(cut.FindAll("[role=dialog]"));
        Assert.Empty(Dialogs.Confirms);
        Admin.Gate.SetResult();
        Admin.Gate = null;
        cut.WaitForAssertion(() => Assert.Null(cut.Find("[data-testid=admin-user-edit-u2]").GetAttribute("aria-disabled")));
    }

    // AD-14
    [Fact]
    public void A_role_made_meanwhile_is_shown_by_its_name_and_offered_in_the_dialog()
    {
        var cut = Page();
        Admin.Roles = Admin.Roles.Append(new RoleDto { Id = "a5269dbac50b44a78c425db88c80fc3a", Name = "Report reader" }).ToArray();
        Admin.Users[0].RoleIds = new[] { "a5269dbac50b44a78c425db88c80fc3a" };

        cut.Find("[data-testid=admin-users-refresh]").Click();

        cut.WaitForAssertion(() => Assert.Contains("Report reader", cut.Find("[data-testid=admin-user-u2]").TextContent));
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        Assert.True(cut.Find("[data-testid=admin-user-role-a5269dbac50b44a78c425db88c80fc3a]").HasAttribute("checked"));
    }

    [Fact]
    public void A_role_the_page_cannot_name_is_an_unknown_role_and_is_kept_when_the_user_is_saved()
    {
        Admin.Users[0].RoleIds = new[] { BuiltInRoles.Developer, "a5269dbac50b44a78c425db88c80fc3a" };
        var cut = Page();

        var row = cut.Find("[data-testid=admin-user-u2]").TextContent;
        Assert.Contains("Unknown role", row);
        Assert.DoesNotContain("a5269dbac50b44a78c425db88c80fc3a", row);

        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        Assert.Contains("Unknown role", cut.Find("[data-testid=admin-user-roles]").TextContent);
        cut.Find("[data-testid=admin-user-save]").Click();
        Assert.Equal(2, Assert.Single(Sent(UserAdminActions.Update)).User!.RoleIds.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_ticked_role_that_was_deleted_meanwhile_is_named_and_taken_out(bool held)
    {
        Admin.Roles = Admin.Roles.Append(new RoleDto { Id = "temp", Name = "Interns" }).ToArray();
        if (held) Admin.Users[0].RoleIds = new[] { BuiltInRoles.Developer, "temp" };
        var cut = Page();
        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        if (!held) cut.Find("[data-testid=admin-user-role-temp]").Change(true);
        Admin.Roles = Admin.Roles.Where(r => r.Id != "temp").ToArray();
        Admin.UserAnswer = r => r.Action == UserAdminActions.Update && r.User!.RoleIds.Contains("temp")
            ? new UserAdminResponse { Ok = false, Message = "One of the roles does not exist." } : null;

        cut.Find("[data-testid=admin-user-save]").Click();

        cut.WaitForAssertion(() => Assert.Contains("“Interns” was deleted meanwhile and is no longer ticked.", cut.Find("[data-testid=admin-user-problems]").TextContent));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-role-temp]"));   // nor as an "Unknown role"
        cut.Find("[data-testid=admin-user-save]").Click();
        Assert.Equal(new[] { BuiltInRoles.Developer }, Sent(UserAdminActions.Update)[^1].User!.RoleIds);
    }

    // AD-15
    [Fact]
    public void Refresh_reads_the_list_again_and_keeps_the_search()
    {
        var cut = Page();
        cut.Find("[data-testid=admin-user-search]").Input("dana");
        Assert.Empty(cut.FindAll("[data-testid=admin-user-unlock-u2]"));
        Admin.Users[0].LockedUntilUtc = new DateTimeOffset(2026, 12, 30, 10, 15, 0, TimeSpan.Zero);
        Admin.Gate = new TaskCompletionSource();

        cut.Find("[data-testid=admin-users-refresh]").Click();
        Assert.Equal("true", cut.Find("[data-testid=admin-users-refresh]").GetAttribute("aria-disabled"));
        cut.Find("[data-testid=admin-users-refresh]").Click();
        Admin.Gate.SetResult();
        Admin.Gate = null;

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=admin-user-unlock-u2]")));
        Assert.Single(cut.FindAll("[data-testid=admin-users] tbody tr"));
        Assert.Equal(2, Sent(UserAdminActions.List).Length);
        Assert.Null(cut.Find("[data-testid=admin-users-refresh]").GetAttribute("aria-disabled"));
    }

    [Theory]
    [InlineData("locked", "u2")]
    [InlineData("Disabled", "u3")]
    [InlineData("password change due", "u4")]
    [InlineData("active", "u4")]
    [InlineData("ive", "")]          // inside a status word: not what "Olive" or "ive" is typed for
    public void The_box_finds_users_by_their_status(string typed, string found)
    {
        Admin.Users[0].LockedUntilUtc = new DateTimeOffset(2026, 12, 30, 10, 15, 0, TimeSpan.Zero);
        Admin.Users[1].Status = UserStatuses.Disabled;
        Admin.Users.Add(User("u4", "finn", "Finn", 1));
        Admin.Users[2].MustChangePassword = true;
        var cut = Page();

        cut.Find("[data-testid=admin-user-search]").Input(typed);

        Assert.Equal(found.Length == 0 ? Array.Empty<string>() : new[] { "admin-user-" + found },
            cut.FindAll("[data-testid=admin-users] tbody tr").Select(r => r.GetAttribute("data-testid")!));
    }

    // AD-27
    [Fact]
    public void Every_row_button_names_its_person()
    {
        Admin.Users[0].LockedUntilUtc = new DateTimeOffset(2026, 12, 30, 10, 15, 0, TimeSpan.Zero);
        Admin.Users[1].Status = UserStatuses.Disabled;
        var cut = Page();

        string?[] Names(string id) => cut.FindAll($"[data-testid=admin-user-{id}] button").Select(b => b.GetAttribute("aria-label")).ToArray();
        Assert.Equal(new[] { "Edit Dana", "Disable Dana", "Unlock Dana", "Reset password of Dana", "Require password change for Dana", "Sign out everywhere: Dana", "Delete Dana" }, Names("u2"));
        Assert.Contains("Enable Erin", Names("u3"));
    }

    [Fact]
    public void Two_people_with_one_name_are_told_apart_by_the_username()
    {
        Admin.Users.Add(User("u4", "dana2", "dana", 1));
        var cut = Page();

        Assert.Equal("Delete Dana (dana)", cut.Find("[data-testid=admin-user-delete-u2]").GetAttribute("aria-label"));
        Assert.Equal("Delete dana (dana2)", cut.Find("[data-testid=admin-user-delete-u4]").GetAttribute("aria-label"));
        Assert.Equal("Delete Erin", cut.Find("[data-testid=admin-user-delete-u3]").GetAttribute("aria-label"));
    }
}
