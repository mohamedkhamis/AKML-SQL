using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Admin;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T048, contracts/web-ui.md §10): Administration › Users — the table and its actions, the temporary password
/// shown once, the delete dialog's choices and the last-administrator refusal in place.
/// </summary>
public sealed class AdminUsersPageTests : AdminPageTestBase
{
    public AdminUsersPageTests()
    {
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.Users.Add(new UserDto { Id = "owner", Username = "khamis", DisplayName = "Mohamed Khamis", RoleIds = new[] { BuiltInRoles.Administrator }, IsOwner = true, Status = UserStatuses.Active, ActiveSessions = 1 });
        Admin.Users.Add(new UserDto { Id = "u2", Username = "dana", DisplayName = "Dana", RoleIds = new[] { BuiltInRoles.Developer }, Status = UserStatuses.Active });
    }

    [Fact]
    public void The_table_lists_each_user_with_roles_and_status()
    {
        var cut = Ctx.Render<AdminUsers>();

        var row = cut.Find("[data-testid=admin-user-u2]");
        Assert.Contains("Dana", row.TextContent);
        Assert.Contains("Developer", row.TextContent);
        Assert.Equal("Active", cut.Find("[data-testid=admin-user-status-u2]").TextContent.Trim());
        Assert.Contains("(owner)", cut.Find("[data-testid=admin-user-owner]").TextContent);
    }

    [Theory]
    [InlineData(12, 16)]
    [InlineData(128, 128)]
    public void Adding_a_user_shows_its_temporary_password_once_with_copy(int minimum, int expectedLength)
    {
        Team.Account!.PasswordMinLength = minimum;
        var cut = Ctx.Render<AdminUsers>();

        cut.Find("[data-testid=admin-user-add]").Click();
        cut.Find("[data-testid=admin-user-username]").Input("erin");
        cut.Find("[data-testid=admin-user-display]").Input("Erin");
        cut.Find("[data-testid=admin-user-role-developer]").Change(true);
        cut.Find("[data-testid=admin-user-save]").Click();

        var create = Admin.UserRequests.Single(r => r.Action == UserAdminActions.Create);
        Assert.Equal(expectedLength, create.TemporaryPassword!.Length);
        Assert.Equal(new[] { BuiltInRoles.Developer }, create.User!.RoleIds);
        cut.WaitForAssertion(() => Assert.Equal(create.TemporaryPassword, cut.Find("[data-testid=admin-user-temp-password]").TextContent.Trim()));
        Assert.NotNull(cut.Find("[data-testid=admin-user-temp-copy]"));

        cut.Find("[data-testid=admin-user-temp-done]").Click();
        Assert.Empty(cut.FindAll("[data-testid=admin-user-temp-password]"));
    }

    [Fact]
    public void A_reset_shows_the_new_temporary_password()
    {
        Team.Account!.PasswordMinLength = 24;
        var cut = Ctx.Render<AdminUsers>();

        cut.Find("[data-testid=admin-user-reset-u2]").Click();

        var reset = Admin.UserRequests.Single(r => r.Action == UserAdminActions.ResetPassword);
        Assert.Equal("u2", reset.UserId);
        Assert.Equal(24, reset.TemporaryPassword!.Length);
        cut.WaitForAssertion(() => Assert.Equal(reset.TemporaryPassword, cut.Find("[data-testid=admin-user-temp-password]").TextContent.Trim()));
    }

    [Fact]
    public void Disable_asks_first()
    {
        var cut = Ctx.Render<AdminUsers>();

        Dialogs.ConfirmAnswer = _ => false;
        cut.Find("[data-testid=admin-user-disable-u2]").Click();
        Assert.DoesNotContain(Admin.UserRequests, r => r.Action == UserAdminActions.Disable);

        Dialogs.ConfirmAnswer = _ => true;
        cut.Find("[data-testid=admin-user-disable-u2]").Click();
        Assert.Contains(Admin.UserRequests, r => r.Action == UserAdminActions.Disable && r.UserId == "u2");
    }

    [Fact]
    public void The_last_administrator_refusal_is_shown_in_place()
    {
        const string text = "This is the last active administrator. Give another active account the Administrator role first.";
        Admin.UserAnswer = r => r.Action == UserAdminActions.Disable ? new UserAdminResponse { Ok = false, Message = text } : null;
        var cut = Ctx.Render<AdminUsers>();

        // Live QA cycle 2 (C2): the owner's row offers nothing to another administrator, so the refusal is shown for Dana's.
        cut.Find("[data-testid=admin-user-disable-u2]").Click();

        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find("[data-testid=admin-users-message]").TextContent.Trim()));
    }

    [Fact]
    public void The_delete_dialog_offers_the_transfer_only_with_the_library()
    {
        var cut = Ctx.Render<AdminUsers>();

        cut.Find("[data-testid=admin-user-delete-u2]").Click();
        Assert.NotNull(cut.Find("[data-testid=admin-user-delete-dialog]"));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-transfer]"));

        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        var delete = Admin.UserRequests.Single(r => r.Action == UserAdminActions.Delete);
        Assert.True(delete.DeletePrivateQueries);
        Assert.Null(delete.TransferQueriesToUserId);
    }

    [Fact]
    public void With_the_library_the_delete_dialog_transfers_to_the_chosen_user()
    {
        Bridge.EngineCapabilities = new[] { "library.v1" };
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        cut.Find("[data-testid=admin-user-delete-transfer]").Change(true);
        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        Assert.Contains("Choose who receives", cut.Find("[data-testid=admin-user-delete-message]").TextContent);

        cut.Find("[data-testid=admin-user-delete-to]").Change("owner");
        cut.Find("[data-testid=admin-user-delete-confirm]").Click();

        var delete = Admin.UserRequests.Single(r => r.Action == UserAdminActions.Delete);
        Assert.False(delete.DeletePrivateQueries);
        Assert.Equal("owner", delete.TransferQueriesToUserId);
    }

    // UI review 2026-12-03, TA10: "Delete them" was chosen on open, so Delete… then Delete removed the private queries
    // without the administrator ever choosing it.
    [Fact]
    public void The_delete_dialog_chooses_nothing_for_the_private_queries()
    {
        Bridge.EngineCapabilities = new[] { "library.v1" };
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        Assert.False(cut.Find("[data-testid=admin-user-delete-transfer]").HasAttribute("checked"));
        Assert.False(cut.Find("[data-testid=admin-user-delete-queries]").HasAttribute("checked"));
        Assert.Contains("cannot be undone", cut.Find("[data-testid=admin-user-delete-dialog]").TextContent);

        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        Assert.Contains("Choose who receives", cut.Find("[data-testid=admin-user-delete-message]").TextContent);
        Assert.DoesNotContain(Admin.UserRequests, r => r.Action == UserAdminActions.Delete);

        cut.Find("[data-testid=admin-user-delete-queries]").Change(true);
        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        Assert.True(Admin.UserRequests.Single(r => r.Action == UserAdminActions.Delete).DeletePrivateQueries);
    }

    // UI review 2026-12-03, TA10: Delete was offered on the administrator's own row.
    [Fact]
    public void Delete_is_not_offered_on_your_own_row()
    {
        Team.Account!.UserId = "owner";
        var cut = Ctx.Render<AdminUsers>();

        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-owner]"));
        Assert.NotNull(cut.Find("[data-testid=admin-user-delete-u2]"));
    }

    // Review R08: the engine refuses to delete the owner, so another administrator is not offered it either.
    [Fact]
    public void Delete_is_not_offered_on_the_owners_row_to_another_administrator()
    {
        Admin.Users.Add(new UserDto { Id = "u3", Username = "sam", DisplayName = "Sam", RoleIds = new[] { BuiltInRoles.Administrator }, Status = UserStatuses.Active });
        Team.Account!.UserId = "u3";
        var cut = Ctx.Render<AdminUsers>();

        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-owner]"));
        Assert.NotNull(cut.Find("[data-testid=admin-user-delete-u2]"));
    }

    // Merged engine fix d1 (TeamUserDeletion.RecipientUnavailable): a recipient deleted since the list was read is refused,
    // and the list is read again so it leaves the select.
    [Fact]
    public void A_recipient_that_no_longer_exists_leaves_the_list_after_the_refusal()
    {
        const string text = "The account chosen to receive the private queries is no longer available. Choose another account, or delete the queries.";
        Bridge.EngineCapabilities = new[] { "library.v1" };
        Admin.Users.Add(new UserDto { Id = "u3", Username = "erin", DisplayName = "Erin", Status = UserStatuses.Active });
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();
        cut.Find("[data-testid=admin-user-delete-to]").Change("u3");
        Admin.UserAnswer = r =>
        {
            if (r.Action != UserAdminActions.Delete) return null;
            Admin.Users.RemoveAll(u => u.Id == "u3");   // deleted elsewhere meanwhile
            return new UserAdminResponse { Ok = false, Message = text };
        };

        cut.Find("[data-testid=admin-user-delete-confirm]").Click();

        cut.WaitForAssertion(() => Assert.Equal(text, cut.Find("[data-testid=admin-user-delete-message]").TextContent.Trim()));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-to] option[value=u3]"));
        Assert.NotNull(cut.Find("[data-testid=admin-user-delete-dialog]"));
    }

    // UI test 2026-12-29, AD-13: the dialog spoke of the account, its history and the private queries only.
    [Fact]
    public void The_delete_dialog_says_everything_that_is_erased_and_handed_over()
    {
        Bridge.EngineCapabilities = new[] { "library.v1" };
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        // All of it is the dialog's description: a screen reader starts on Cancel, below the text.
        var text = cut.Find("#" + cut.Find("[data-testid=admin-user-delete-dialog]").GetAttribute("aria-describedby")).TextContent;
        Assert.Contains("This cannot be undone.", text);
        Assert.Contains("Their snippets, format styles, settings and personal connections are erased.", text);
        Assert.Contains("Shared folders they own become yours.", text);
        Assert.Contains("\"dana (deleted account)\"", text);
        Assert.DoesNotContain("private saved queries", text);   // the choice below is about them
    }

    [Fact]
    public void Without_the_library_the_delete_dialog_says_nothing_of_folders()
    {
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        Assert.DoesNotContain("folders", cut.Find("[data-testid=admin-user-delete-dialog]").TextContent);
    }

    private void Add(string username)
    {
        // The engine's list has the new account from then on.
        Admin.UserAnswer = r =>
        {
            if (r.Action != UserAdminActions.Create) return null;
            var made = new UserDto { Id = "id-" + r.User!.Username, Username = r.User.Username, DisplayName = r.User.DisplayName, RoleIds = r.User.RoleIds, Status = UserStatuses.Active };
            Admin.Users.Add(made);
            return new UserAdminResponse { Ok = true, Users = new[] { made } };
        };
        _cut!.Find("[data-testid=admin-user-add]").Click();
        _cut.Find("[data-testid=admin-user-username]").Input(username);
        _cut.Find("[data-testid=admin-user-role-developer]").Change(true);
        _cut.Find("[data-testid=admin-user-save]").Click();
        _cut.WaitForAssertion(() => Assert.Empty(_cut.FindAll("[data-testid=admin-user-editor]")));
    }

    private IRenderedComponent<AdminUsers>? _cut;

    private string[] Passwords() => _cut!.FindAll("[data-testid=admin-user-temp-password]").Select(p => p.TextContent.Trim()).ToArray();

    private string[] Given(string action) => Admin.UserRequests.Where(r => r.Action == action).Select(r => r.TemporaryPassword!).ToArray();

    // UI test 2026-12-29, AD-28: the second user's password replaced the first one's, which was "shown only now".
    [Fact]
    public void Every_temporary_password_stays_until_its_own_Done()
    {
        _cut = Ctx.Render<AdminUsers>();
        Add("erin");
        Add("finn");

        var given = Given(UserAdminActions.Create);
        Assert.Equal(given, Passwords());
        var copies = _cut.FindAll("[data-testid=admin-user-temp-copy]").Select(b => b.GetAttribute("aria-label")).ToArray();
        Assert.Equal(new[] { "Copy the temporary password of erin", "Copy the temporary password of finn" }, copies);

        _cut.FindAll("[data-testid=admin-user-temp-done]")[0].Click();

        Assert.Equal(new[] { given[1] }, Passwords());
        Assert.Contains("finn", _cut.Find("[data-testid=admin-user-temp]").TextContent);
    }

    // The next line moves up under the pointer, and takes the focus: the rest of the same press closed it too, unread.
    [Theory]
    [InlineData(true)]    // the second click of a double click
    [InlineData(false)]   // an Enter that stays down
    public void One_press_of_Done_closes_one_password(bool mouse)
    {
        _cut = Ctx.Render<AdminUsers>();
        Add("erin");
        Add("finn");
        Add("gwen");
        var given = Given(UserAdminActions.Create);

        void Done(int count)
        {
            var button = _cut!.Find("[data-testid=admin-user-temp-done]");
            if (!mouse) button.KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = count > 1 });
            _cut.Find("[data-testid=admin-user-temp-done]").Click(new MouseEventArgs { Detail = mouse ? count : 0 });
        }
        Done(1);
        Done(2);

        Assert.Equal(given[1..], Passwords());

        Done(1);   // a press of its own
        Assert.Equal(given[2..], Passwords());
    }

    // UI test 2026-12-29 (final check): Disable takes the place of Enable, and a double click on Enable asked to disable again.
    [Theory]
    [InlineData("enable", "disable")]
    [InlineData("disable", "signout")]
    [InlineData("disable", "delete")]
    [InlineData("disable", "reset")]
    [InlineData("disable", "require")]
    [InlineData("disable", "edit")]
    public void The_rest_of_a_double_click_presses_no_other_button_of_the_list(string first, string then)
    {
        if (first == "enable") Admin.Users[1].Status = UserStatuses.Disabled;
        _cut = Ctx.Render<AdminUsers>();
        _cut.Find($"[data-testid=admin-user-{first}-u2]").Click(new MouseEventArgs { Detail = 1 });
        Admin.Users[1].Status = UserStatuses.Active;
        _cut.Find("[data-testid=admin-users-refresh]").Click();
        var asked = Dialogs.Confirms.Count;

        _cut.WaitForElement($"[data-testid=admin-user-{then}-u2]").Click(new MouseEventArgs { Detail = 2 });

        Assert.Equal(asked, Dialogs.Confirms.Count);
        Assert.Empty(_cut.FindAll("[data-testid=admin-user-delete-dialog], [data-testid=admin-user-editor]"));
    }

    [Fact]
    public void An_account_that_a_colleague_deleted_is_named()
    {
        _cut = Ctx.Render<AdminUsers>();
        Admin.UserAnswer = r => r.Action == UserAdminActions.SignOutEverywhere ? new UserAdminResponse { Ok = false, Message = "The account is deleted." } : null;
        Admin.Users.RemoveAll(u => u.Username == "dana");

        _cut.Find("[data-testid=admin-user-signout-u2]").Click();

        const string said = "dana no longer exists: it was deleted meanwhile.";
        _cut.WaitForAssertion(() => Assert.Equal(said, _cut.Find("[data-testid=admin-users-message]").TextContent.Trim()));
        Assert.Contains((said, NotificationKind.Error), Notes.Sent);
        Assert.Empty(_cut.FindAll("[data-testid=admin-user-u2]"));
    }

    [Fact]
    public void Copied_is_said_beside_the_password_that_was_copied()
    {
        Ctx.JSInterop.SetupModule("./js/akml-ui.js").Setup<bool>("copyText", _ => true).SetResult(true);
        _cut = Ctx.Render<AdminUsers>();
        Add("erin");
        Add("finn");

        _cut.FindAll("[data-testid=admin-user-temp-copy]")[1].Click();

        Assert.Equal(new[] { false, true }, _cut.FindAll("[data-testid=admin-user-temp]").Select(t => t.TextContent.Contains("Copied.")).ToArray());
    }

    // UI test 2026-12-29, CC-7: leaving the page dropped the passwords without a word.
    [Fact]
    public async Task Leaving_with_a_password_that_was_not_copied_asks_first_and_naming_the_person()
    {
        Ctx.JSInterop.SetupModule("./js/akml-ui.js").Setup<bool>("copyText", _ => true).SetResult(true);
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        _cut = Ctx.Render<AdminUsers>();
        await _cut.InvokeAsync(() => nav.NavigateTo("admin/roles"));
        await _cut.InvokeAsync(() => nav.NavigateTo("admin/users"));
        Assert.Empty(Dialogs.Confirms);   // nothing shown, nothing asked
        Add("erin");
        Add("finn");
        var here = nav.Uri;

        Dialogs.ConfirmAnswer = _ => false;
        await _cut.InvokeAsync(() => nav.NavigateTo("admin/roles"));
        Assert.Equal(here, nav.Uri);
        Assert.Contains("The temporary passwords of erin and finn are shown only on the Users page.", Assert.Single(Dialogs.Confirms).Message);
        Assert.Equal(2, Passwords().Length);

        _cut.FindAll("[data-testid=admin-user-temp-copy]")[0].Click();
        await _cut.InvokeAsync(() => nav.NavigateTo("admin/roles"));
        Assert.Contains("The temporary password of finn is shown only on the Users page.", Dialogs.Confirms.Last().Message);
        Dialogs.ConfirmAnswer = _ => true;
        await _cut.InvokeAsync(() => nav.NavigateTo("admin/roles"));
        Assert.EndsWith("admin/roles", nav.Uri);
        Assert.Equal(3, Dialogs.Confirms.Count);
    }

    [Theory]
    [InlineData("admin-user-temp-copy")]
    [InlineData("admin-user-temp-done")]
    public async Task Leaving_asks_nothing_once_the_password_was_copied_or_closed(string button)
    {
        Ctx.JSInterop.SetupModule("./js/akml-ui.js").Setup<bool>("copyText", _ => true).SetResult(true);
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        _cut = Ctx.Render<AdminUsers>();
        _cut.Find("[data-testid=admin-user-reset-u2]").Click();
        _cut.WaitForAssertion(() => Assert.Single(Passwords()));
        Assert.True(_cut.HasComponent<UnsavedLock>());
        var asked = Dialogs.Confirms.Count;

        _cut.Find($"[data-testid={button}]").Click();
        await _cut.InvokeAsync(() => nav.NavigateTo("admin/roles"));

        Assert.False(_cut.HasComponent<UnsavedLock>());   // nor does the browser ask about a reload
        Assert.Equal(asked, Dialogs.Confirms.Count);
        Assert.EndsWith("admin/roles", nav.Uri);
    }

    /// <summary>The password is on its way, seen by nobody yet, and works already: a link pressed now lost it.</summary>
    [Fact]
    public async Task Leaving_while_a_reset_runs_asks_too()
    {
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        _cut = Ctx.Render<AdminUsers>();
        Admin.Gate = new TaskCompletionSource();
        var reset = _cut.Find("[data-testid=admin-user-reset-u2]").ClickAsync(new());
        var here = nav.Uri;
        Dialogs.ConfirmAnswer = _ => false;
        await _cut.WaitForAssertionAsync(() => Assert.True(_cut.HasComponent<UnsavedLock>()));
        await _cut.InvokeAsync(() => nav.NavigateTo("admin/roles"));
        Assert.Equal((here, "admin-user-temp-leave"), (nav.Uri, Dialogs.Confirms.Last().DialogId));
        Admin.Gate.SetResult();
        await reset.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Single(Passwords());
    }

    /// <summary>The account is read before the reset is sent (its password policy): a link pressed in that time asked nothing, and
    /// the password was reset unseen.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Leaving_right_after_the_reset_was_confirmed_asks_and_a_page_that_is_gone_resets_nothing(bool leaves)
    {
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        _cut = Ctx.Render<AdminUsers>();
        var here = nav.Uri;
        var refreshed = new TaskCompletionSource();
        Team.Refreshed = refreshed.Task;
        var reset = _cut.Find("[data-testid=admin-user-reset-u2]").ClickAsync(new());
        Dialogs.ConfirmAnswer = _ => leaves;

        await _cut.InvokeAsync(() => nav.NavigateTo("admin/roles"));

        Assert.Equal("admin-user-temp-leave", Dialogs.Confirms.Last().DialogId);
        Assert.Equal(leaves, here != nav.Uri);
        if (leaves) await Ctx.DisposeComponentsAsync();
        refreshed.SetResult();
        await reset.WaitAsync(TimeSpan.FromSeconds(10));
        if (leaves) Assert.Empty(Given(UserAdminActions.ResetPassword));
        else Assert.Equal(Given(UserAdminActions.ResetPassword), Passwords());
    }

    /// <summary>The answer moved the focus out of the question about leaving: Escape and Tab then worked behind it.</summary>
    [Fact]
    public void A_new_password_takes_the_focus_only_where_no_dialog_is_open()
    {
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        int Focused() => Ctx.JSInterop.Invocations.Count(i => i.Identifier == "Blazor._internal.domWrapper.focus");
        _cut = Ctx.Render<AdminUsers>();
        var before = Focused();

        _cut.Find("[data-testid=admin-user-reset-u2]").Click();

        _cut.WaitForAssertion(() => Assert.Single(ui.Invocations["focusUnlessDialog"]));
        Assert.Equal(before, Focused());
    }

    /// <summary>As long as the save runs Cancel and Escape do nothing; Back left the page, and the user was added with a password
    /// nobody had seen.</summary>
    [Fact]
    public async Task Back_does_not_leave_while_a_user_is_being_added()
    {
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        _cut = Ctx.Render<AdminUsers>();
        var here = nav.Uri;
        _cut.Find("[data-testid=admin-user-add]").Click();
        _cut.Find("[data-testid=admin-user-username]").Input("erin");
        _cut.Find("[data-testid=admin-user-role-developer]").Change(true);
        Admin.Gate = new TaskCompletionSource();
        var save = _cut.Find(".akml-user-editor-form").SubmitAsync();
        await _cut.WaitForAssertionAsync(() => Assert.Equal("true", _cut.Find("[data-testid=admin-user-save]").GetAttribute("aria-disabled")));

        await _cut.InvokeAsync(() => nav.NavigateTo("admin/roles"));

        Assert.Equal(here, nav.Uri);
        Assert.Empty(Dialogs.Confirms);
        Admin.Gate.SetResult();
        await save.WaitAsync(TimeSpan.FromSeconds(10));
        _cut.WaitForAssertion(() => Assert.Equal(Given(UserAdminActions.Create), Passwords()));
    }

    [Fact]
    public void The_question_about_a_password_goes_with_the_page()
    {
        var dialogs = new DialogService();
        Ctx.Services.AddSingleton<IDialogService>(dialogs);
        var page = Ctx.Render<TemporaryPasswordLock>(p => p.Add(x => x.Usernames, new[] { "erin" }));
        _ = page.InvokeAsync(() => Ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("editor"));
        page.WaitForAssertion(() => Assert.Equal("admin-user-temp-leave", dialogs.Current?.Confirm?.DialogId));
        page.Instance.Dispose();
        Assert.Null(dialogs.Current);
    }

    [Fact]
    public void A_second_reset_replaces_the_password_that_no_longer_works()
    {
        _cut = Ctx.Render<AdminUsers>();
        _cut.Find("[data-testid=admin-user-reset-u2]").Click();
        _cut.WaitForAssertion(() => Assert.Single(Passwords()));

        _cut.Find("[data-testid=admin-user-reset-u2]").Click();

        _cut.WaitForAssertion(() => Assert.Equal(2, Given(UserAdminActions.ResetPassword).Length));
        _cut.WaitForAssertion(() => Assert.Equal(new[] { Given(UserAdminActions.ResetPassword)[1] }, Passwords()));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // by a colleague, seen at the next read of the list
    public void The_password_of_a_deleted_account_goes_with_it(bool here)
    {
        _cut = Ctx.Render<AdminUsers>();
        Add("erin");
        Add("finn");
        Admin.Users.RemoveAll(u => u.Username == "finn");

        if (here)
        {
            _cut.Find("[data-testid=admin-user-delete-id-finn]").Click();
            _cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        }
        else _cut.Find("[data-testid=admin-users-refresh]").Click();

        _cut.WaitForAssertion(() => Assert.Equal(new[] { Given(UserAdminActions.Create)[0] }, Passwords()));
    }

    [Fact]
    public void The_password_panel_follows_a_new_username()
    {
        _cut = Ctx.Render<AdminUsers>();
        Add("erin");
        Admin.Users[^1].Username = "erin.new";

        _cut.Find("[data-testid=admin-users-refresh]").Click();

        _cut.WaitForAssertion(() => Assert.Contains("Temporary password for erin.new", _cut.Find("[data-testid=admin-user-temp]").TextContent));
    }

    // AD-28 (finding 89): with a text in the box the person just added was not in the list.
    [Theory]
    [InlineData("dana", "")]
    [InlineData("eri", "eri")]
    public void A_search_that_would_hide_the_new_user_is_cleared(string typed, string left)
    {
        _cut = Ctx.Render<AdminUsers>();
        _cut.Find("[data-testid=admin-user-search]").Input(typed);

        Add("erin");

        _cut.WaitForAssertion(() => Assert.NotNull(_cut.Find("[data-testid=admin-user-id-erin]")));
        Assert.Equal(left, _cut.Find("[data-testid=admin-user-search]").GetAttribute("value") ?? string.Empty);
    }

    // UI test 2026-12-29, AD-34, the same in the delete dialog: Delete without a choice left the focus on Delete.
    [Fact]
    public void A_missing_choice_takes_the_focus_and_its_message_goes_with_the_choice()
    {
        Bridge.EngineCapabilities = new[] { "library.v1" };
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        int Calls(string f) => ui.Invocations.Count(i => i.Identifier == f);
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        cut.WaitForAssertion(() => Assert.Equal(1, Calls("focusFirst")));
        Assert.Null(cut.Find("[data-testid=admin-user-delete-to]").GetAttribute("aria-invalid"));

        cut.Find("[data-testid=admin-user-delete-transfer]").Change(true);
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-message]"));
        cut.Find("[data-testid=admin-user-delete-confirm]").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, Calls("focusFirstInvalid")));
        var list = cut.Find("[data-testid=admin-user-delete-to]");
        Assert.Equal("true", list.GetAttribute("aria-invalid"));
        Assert.Equal(cut.Find("[data-testid=admin-user-delete-message]").Id, list.GetAttribute("aria-describedby"));

        list.Change("owner");
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-message]"));
        Assert.Null(cut.Find("[data-testid=admin-user-delete-to]").GetAttribute("aria-invalid"));
    }

    // UI test 2026-12-29, AD-31: a disabled account looked like the others, and the list was in username order under names.
    [Fact]
    public void The_list_of_recipients_is_in_name_order_with_the_disabled_accounts_apart()
    {
        Bridge.EngineCapabilities = new[] { "library.v1" };
        Admin.Users.Insert(0, new UserDto { Id = "u3", Username = "aaron", DisplayName = "Zed", Status = UserStatuses.Active });
        Admin.Users.Insert(0, new UserDto { Id = "u4", Username = "abel", DisplayName = "Bea", Status = UserStatuses.Disabled });
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        var list = cut.Find("[data-testid=admin-user-delete-to]");
        Assert.Equal(new[] { "", "owner", "u3", "u4" }, list.QuerySelectorAll("option").Select(o => o.GetAttribute("value")));
        var apart = Assert.Single(list.QuerySelectorAll("optgroup"));
        Assert.Equal("Disabled accounts", apart.GetAttribute("label"));
        Assert.Equal("u4", Assert.Single(apart.QuerySelectorAll("option")).GetAttribute("value"));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-to-disabled]"));

        list.Change("u4");
        var note = cut.Find("[data-testid=admin-user-delete-to-disabled]");
        Assert.Contains("can't open the queries until", note.TextContent);
        Assert.Equal(note.Id, cut.Find("[data-testid=admin-user-delete-to]").GetAttribute("aria-describedby"));

        cut.Find("[data-testid=admin-user-delete-queries]").Change(true);
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-to-disabled]"));
    }

    // UI review 2026-12-03, TA2/TV1: the dialog root also carried akml-dialog-body (flex: 1 1 auto) and grew to the window.
    // TV14: its list had no accessible name. TA3 (this dialog): no key handler, no focus move.
    [Fact]
    public void The_delete_dialog_is_a_dialog_with_a_body_a_footer_and_a_named_list()
    {
        Bridge.EngineCapabilities = new[] { "library.v1" };
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-delete-u2]").Click();

        var dialog = cut.Find("[data-testid=admin-user-delete-dialog]");
        Assert.DoesNotContain("akml-dialog-body", dialog.ClassList);
        Assert.NotNull(dialog.QuerySelector(":scope > .akml-dialog-body"));
        Assert.NotNull(dialog.QuerySelector(":scope > .akml-dialog-footer [data-testid=admin-user-delete-cancel]"));
        Assert.False(string.IsNullOrWhiteSpace(cut.Find("[data-testid=admin-user-delete-to]").GetAttribute("aria-label")));

        dialog.KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.Empty(cut.FindAll("[data-testid=admin-user-delete-dialog]"));
    }

    // UI review 2026-12-03, TA5: Reset password and Sign out everywhere acted on one click; two actions said nothing.
    [Fact]
    public void Reset_password_and_sign_out_everywhere_ask_first()
    {
        var cut = Ctx.Render<AdminUsers>();
        Dialogs.ConfirmAnswer = _ => false;

        cut.Find("[data-testid=admin-user-reset-u2]").Click();
        cut.Find("[data-testid=admin-user-signout-u2]").Click();

        Assert.DoesNotContain(Admin.UserRequests, r => r.Action is UserAdminActions.ResetPassword or UserAdminActions.SignOutEverywhere);
        Assert.Contains(Dialogs.Confirms, d => d.ConfirmTestId == "admin-user-reset-confirm" && d.Destructive);
        Assert.Contains(Dialogs.Confirms, d => d.ConfirmTestId == "admin-user-signout-confirm" && d.Destructive);
    }

    [Fact]
    public void Every_action_says_what_it_did()
    {
        var cut = Ctx.Render<AdminUsers>();

        cut.Find("[data-testid=admin-user-signout-u2]").Click();
        cut.WaitForAssertion(() => Assert.Contains(Notes.Sent, n => n.Text.Contains("Signed out dana everywhere") && n.Kind == NotificationKind.Success));

        cut.Find("[data-testid=admin-user-require-u2]").Click();
        cut.WaitForAssertion(() => Assert.Contains(Notes.Sent, n => n.Text.Contains("dana must change their password")));

        cut.Find("[data-testid=admin-user-edit-u2]").Click();
        cut.Find("[data-testid=admin-user-save]").Click();
        cut.WaitForAssertion(() => Assert.Contains(Notes.Sent, n => n.Text == "Saved dana."));
    }

    // UI test 2026-12-29, AD-2: it stops the work of someone who is signed in at once, without a question, and the page said
    // "at the next sign-in".
    [Theory]
    [InlineData(2, "dana must change their password now, before they can go on working.")]
    [InlineData(0, "dana must change their password at the next sign-in.")]
    public void Require_password_change_asks_first_and_says_when_it_applies(int sessions, string said)
    {
        Admin.Users[1].ActiveSessions = sessions;
        var cut = Ctx.Render<AdminUsers>();

        Dialogs.ConfirmAnswer = _ => false;
        cut.Find("[data-testid=admin-user-require-u2]").Click();
        Assert.DoesNotContain(Admin.UserRequests, r => r.Action == UserAdminActions.RequirePasswordChange);
        Assert.Contains("before they can go on working", Dialogs.Confirms.Single().Message);

        Dialogs.ConfirmAnswer = _ => true;
        cut.Find("[data-testid=admin-user-require-u2]").Click();
        cut.WaitForAssertion(() => Assert.Contains((said, NotificationKind.Success), Notes.Sent));
    }

    // UI review 2026-12-03, TA4: no way to find a user; the list was in username order under a Name column.
    [Fact]
    public void The_list_is_in_name_order_and_the_box_finds_a_user()
    {
        Admin.Users.Add(new UserDto { Id = "u3", Username = "-minus", DisplayName = "Zed", Status = UserStatuses.Active });
        var cut = Ctx.Render<AdminUsers>();

        var rows = cut.FindAll("[data-testid=admin-users] tbody tr").Select(r => r.GetAttribute("data-testid")).ToArray();
        Assert.Equal(new[] { "admin-user-u2", "admin-user-owner", "admin-user-u3" }, rows);

        cut.Find("[data-testid=admin-user-search]").Input("DEVEL");
        Assert.Equal(new[] { "admin-user-u2" }, cut.FindAll("[data-testid=admin-users] tbody tr").Select(r => r.GetAttribute("data-testid")));

        cut.Find("[data-testid=admin-user-search]").Input("nobody");
        Assert.Empty(cut.FindAll("[data-testid=admin-users] tbody tr"));
        Assert.Contains("No user matches", cut.Find("[data-testid=admin-users-nomatch]").TextContent);
    }

    // UI test 2026-12-29, AD-37: "member00 / 36". The width is admin.css's; a longer name goes to the next line after a separator.
    [Theory]
    [InlineData("member0036", "member0036")]
    [InlineData("dana.long_user-name@example.com", "dana.|long_|user-|name@|example.|com")]
    [InlineData("a..b.", "a..|b.")]
    public void A_username_breaks_after_its_separators(string username, string lines)
    {
        Admin.Users[1].Username = username;
        Admin.Users[1].DisplayName = username;   // an account that was given no name shows its username there too
        var cut = Ctx.Render<AdminUsers>();

        var cell = cut.Find("[data-testid=admin-user-u2] td[data-label=Username]");
        Assert.Contains("akml-admin-username", cell.ClassList);
        Assert.Equal(lines, cell.InnerHtml.Trim().Replace("<wbr>", "|"));
        Assert.Equal(username, cell.TextContent);
        var name = cut.Find("[data-testid=admin-user-u2] td[data-label=Name]");
        Assert.Contains("akml-admin-person", name.ClassList);
        Assert.Equal(lines, name.QuerySelector("span")!.InnerHtml.Trim().Replace("<wbr>", "|"));
        Assert.Equal(username, name.TextContent);
    }

    // UI review 2026-12-03, TA13: local time, month first ("12/03/2026 11:49") next to UTC year-first on Activity.
    [Fact]
    public void Times_are_utc_year_first_and_say_so()
    {
        Admin.Users[1].LastSignInUtc = new DateTimeOffset(2026, 12, 3, 9, 49, 20, TimeSpan.Zero);
        Admin.Users[1].LockedUntilUtc = new DateTimeOffset(2026, 12, 3, 10, 15, 0, TimeSpan.Zero);
        var cut = Ctx.Render<AdminUsers>();

        Assert.Contains("Last sign-in (UTC)", cut.Find("[data-testid=admin-users] thead").TextContent);
        Assert.Contains("2026-12-03 09:49", cut.Find("[data-testid=admin-user-u2]").TextContent);
        Assert.Equal("Locked until 2026-12-03 10:15 UTC", cut.Find("[data-testid=admin-user-status-u2]").TextContent.Trim());
    }

    // UI review 2026-12-03, TA4/TV12: the actions cell was itself a flex box (its line stopped short of the row's) and the
    // table pushed the page sideways at 1024 px; the row Delete was the solid confirm style (TV15 item 4).
    [Fact]
    public void Row_actions_sit_in_a_box_inside_the_cell_and_the_table_scrolls_in_its_own_box()
    {
        var cut = Ctx.Render<AdminUsers>();

        Assert.NotNull(cut.Find(".akml-admin-table-wrap > [data-testid=admin-users]"));
        var delete = cut.Find("[data-testid=admin-user-delete-u2]");
        Assert.Equal("DIV", delete.ParentElement!.TagName);
        Assert.Contains("akml-admin-row-actions", delete.ParentElement.ClassList);
        Assert.DoesNotContain("akml-btn--danger", delete.ClassList);
    }
}
