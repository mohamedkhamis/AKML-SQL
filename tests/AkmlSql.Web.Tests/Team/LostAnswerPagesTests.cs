using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, CC-1 and CC-2, on the Administration pages with the real client: the engine makes a change, the connection
/// breaks before the answer, and comes back. The page says what may have happened, shows what did when the connection is back, and a
/// second press says what is true.
/// </summary>
public sealed class LostAnswerPagesTests : AdminPageTestBase
{
    private const string Lost = "The connection was lost before the AKML server answered.";

    /// <summary>What happens to the next change: the engine makes it, or never gets it. Null: all is well.</summary>
    private bool? _cutAfterMaking;
    private readonly List<object> _asked = new();

    public LostAnswerPagesTests()
    {
        Ctx.JSInterop.SetupModule("./js/akml-ui.js").Mode = JSRuntimeMode.Loose;
        Ctx.Services.AddSingleton<ITeamAdminClient>(new TeamAdminClient(Bridge));
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.Users.Add(new() { Id = "u2", Username = "dana", DisplayName = "Dana", RowVersion = 4, Status = UserStatuses.Active, RoleIds = new[] { BuiltInRoles.Developer } });
        Admin.UserAnswer = StoreUser;
        Admin.Roles = Admin.Roles.Append(new RoleDto { Id = "support", Name = "Support", Permissions = new[] { TeamPermissions.AiUse }, RowVersion = 2 }).ToArray();
        Admin.RoleAnswer = StoreRole;
        Admin.SharedConnections.Add(new()
        {
            Id = "c1", Name = "Sales", Server = "sql01", DefaultDatabase = "Sales", AuthMode = SharedConnectionAuthModes.Sql, Login = "reporting", HasPassword = true, RowVersion = 2,
        });
        Admin.PolicyAnswer = StorePolicy;
        Admin.Status = new() { Ok = true, State = TeamStates.On, Supported = true };
        Bridge.SetState(BridgeState.Open);
        Bridge.RequestAnswer = Answer;
    }

    private object? Answer(int type, object request)
    {
        if (Bridge.State != BridgeState.Open) throw new EngineLinkLostException("Bridge is not open.");
        _asked.Add(request);
        var reads = request is UserAdminRequest { Action: UserAdminActions.List } or RoleAdminRequest { Action: RoleAdminActions.List } or TeamStatusRequest
            or TeamPolicyRequest { Action: "get" } or SharedConnectionAdminRequest { Action: SharedConnectionAdminActions.List or SharedConnectionAdminActions.Get }
            or BackupRequest { Action: BackupActions.List or BackupActions.Status } or DirectoryRequest;
        if (reads || _cutAfterMaking is not { } made) return Make(request);
        if (made) Make(request);
        _cutAfterMaking = null;
        Bridge.SetState(BridgeState.Reconnecting);
        throw new EngineLinkLostException("Bridge disconnected.", sent: true);
    }

    private object Make(object request) => request switch
    {
        UserAdminRequest r => Admin.UsersAsync(r).Result,
        RoleAdminRequest { Action: RoleAdminActions.List } => Admin.RolesAsync().Result,
        RoleAdminRequest r => Admin.RoleActionAsync(r).Result,
        SharedConnectionAdminRequest { Action: SharedConnectionAdminActions.Test } r when r.Connection!.RowVersion != Admin.SharedConnections.Single(c => c.Id == r.ConnectionId).RowVersion =>
            new SharedConnectionAdminResponse { Ok = false, Conflict = true, Problems = new[] { "Someone else changed this connection. Reload it and try again." } },
        SharedConnectionAdminRequest r => Admin.ConnectionsAsync(r).Result,
        TeamPolicyRequest { Action: "get" } => Admin.GetPolicyAsync().Result,
        TeamPolicyRequest r => Admin.SetPolicyAsync(r.Policy!).Result,
        TeamStatusRequest => Admin.TeamStatusAsync().Result,
        TeamDisableRequest r => Admin.DisableTeamAsync(r.Confirm).Result,
        BackupRequest r => Admin.BackupsAsync(r).Result,
        _ => throw new ArgumentException(request.GetType().Name),
    };

    private UserAdminResponse? StoreUser(UserAdminRequest r)
    {
        var at = Admin.Users.FindIndex(u => u.Id == r.UserId);
        switch (r.Action)
        {
            case UserAdminActions.Create when Admin.Users.Any(u => u.Username == r.User!.Username):
                return new() { Ok = false, Problems = new[] { AccountFieldTexts.UsernameTaken } };
            case UserAdminActions.Create or UserAdminActions.List: return null;
            case UserAdminActions.Delete when at >= 0: Admin.Users.RemoveAt(at); return new() { Ok = true };
        }
        if (at < 0) return new() { Ok = false, Message = "The user was not found." };
        var now = Admin.Users[at];
        if (r.Action == UserAdminActions.Update && r.User!.RowVersion != now.RowVersion) return new() { Ok = false, Conflict = true, Users = new[] { now } };
        now = Admin.Users[at] = new()
        {
            Id = now.Id, Username = r.User?.Username ?? now.Username, DisplayName = r.User?.DisplayName ?? now.DisplayName, Email = r.User == null ? now.Email : r.User.Email,
            RoleIds = r.User?.RoleIds ?? now.RoleIds, RowVersion = now.RowVersion + 1,
            Status = r.Action == UserAdminActions.Disable ? UserStatuses.Disabled : now.Status, MustChangePassword = r.Action == UserAdminActions.ResetPassword,
        };
        return new() { Ok = true, Users = new[] { now } };
    }

    /// <summary>A new object, as an answer of the engine has: the one an open dialog holds keeps its version.</summary>
    private RoleAdminResponse? StoreRole(RoleAdminRequest r)
    {
        if (r.Action == RoleAdminActions.Create && Admin.Roles.Any(x => x.Name == r.Role!.Name)) return new() { Ok = false, Problems = new[] { RoleNameTexts.Taken } };
        if (r.Action != RoleAdminActions.Update) return null;
        var at = Array.FindIndex(Admin.Roles, x => x.Id == r.RoleId);
        if (Admin.Roles[at].RowVersion != r.Role!.RowVersion)
            return new() { Ok = false, Conflict = true, Problems = new[] { "Someone else changed this role. Close this and open it again to see the change." } };
        var now = new RoleDto { Id = r.RoleId!, Name = r.Role.Name, Permissions = r.Role.Permissions, RowVersion = r.Role.RowVersion + 1 };
        Admin.Roles = Admin.Roles.Select((x, i) => i == at ? now : x).ToArray();
        return new() { Ok = true, Roles = new[] { now } };
    }

    private TeamPolicyResponse StorePolicy(TeamPolicyDto p)
    {
        if (p.RowVersion != Admin.Policy.RowVersion) return new() { Ok = false, Conflict = true, Policy = Admin.Policy };
        p.RowVersion++;
        return new() { Ok = true, Policy = Admin.Policy = p };
    }

    private Task Back<T>(IRenderedComponent<T> page) where T : IComponent => page.InvokeAsync(() => Bridge.SetState(BridgeState.Open));

    private static string Text<T>(IRenderedComponent<T> page, string testId) where T : IComponent => page.Find($"[data-testid={testId}]").TextContent.Trim();

    // ── the lists read again by themselves (CC-1) ────────────────────────────────────────────────────────

    [Fact]
    public async Task A_page_that_opened_during_an_outage_reads_its_list_when_the_server_is_back()
    {
        Bridge.SetState(BridgeState.Reconnecting);
        var page = Ctx.Render<AdminUsers>();
        Assert.Equal("Can't reach the AKML server.", Text(page, "admin-users-error"));

        await Back(page);

        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=admin-user-u2]")));
        Assert.Empty(page.FindAll("[data-testid=admin-users-error]"));

        // It was read: another drop does not take away what was typed.
        page.Find("[data-testid=admin-user-search]").Input("dan");
        _asked.Clear();
        await page.InvokeAsync(() => Bridge.SetState(BridgeState.Reconnecting));
        await Back(page);
        Assert.Empty(_asked);
    }

    // ── Users ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task An_action_on_a_user_without_an_answer_is_shown_as_it_is_when_the_connection_is_back()
    {
        var page = Ctx.Render<AdminUsers>();
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-user-disable-u2]").Click();

        page.WaitForAssertion(() => Assert.Equal($"{Lost} The account may have been disabled: see its status in the list.", Text(page, "admin-users-message")));
        await Back(page);
        page.WaitForAssertion(() => Assert.Equal("Disabled", Text(page, "admin-user-status-u2")));
        Assert.Contains("may have been disabled", Text(page, "admin-users-message"));   // what was said is not taken away unread
        Assert.NotNull(page.Find("[data-testid=admin-user-enable-u2]"));
    }

    // The old password had stopped working, the page said "Can't reach the AKML server.", and kept the password of the reset before.
    [Fact]
    public async Task A_reset_without_an_answer_leaves_no_password_that_may_be_dead()
    {
        var page = Ctx.Render<AdminUsers>();
        page.Find("[data-testid=admin-user-reset-u2]").Click();
        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-testid=admin-user-temp]")));
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-user-reset-u2]").Click();

        page.WaitForAssertion(() => Assert.Equal($"{Lost} The password may have been reset, and the old one may no longer work. Reset it again to get a temporary password.", Text(page, "admin-users-message")));
        Assert.Empty(page.FindAll("[data-testid=admin-user-temp]"));

        await Back(page);
        page.Find("[data-testid=admin-user-reset-u2]").Click();
        page.WaitForAssertion(() => Assert.Equal(Admin.UserRequests.Last(r => r.Action == UserAdminActions.ResetPassword).TemporaryPassword, Text(page, "admin-user-temp-password")));
        Assert.Empty(page.FindAll("[data-testid=admin-users-message]"));
    }

    [Fact]
    public async Task A_user_who_may_have_been_added_is_found_in_the_list()
    {
        var page = Ctx.Render<AdminUsers>();
        page.Find("[data-testid=admin-user-add]").Click();
        page.Find("[data-testid=admin-user-username]").Input("erin");
        page.Find("[data-testid=admin-user-role-developer]").Change(true);
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-user-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("The user may have been added.", Text(page, "admin-user-problems")));
        Assert.Empty(page.FindAll("[data-testid=admin-user-temp]"));

        await Back(page);
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=admin-user-new-erin]")));   // behind the dialog, which stays
        page.Find("[data-testid=admin-user-save]").Click();
        page.WaitForAssertion(() => Assert.Equal(AccountFieldTexts.UsernameTaken, Text(page, "admin-user-username-error")));
        Assert.Contains("may have been added by the save that got no answer", Text(page, "admin-user-problems"));
    }

    [Fact]
    public async Task A_second_save_of_a_user_that_was_stored_is_no_conflict_with_oneself()
    {
        var page = Ctx.Render<AdminUsers>();
        page.Find("[data-testid=admin-user-edit-u2]").Click();
        page.Find("[data-testid=admin-user-display]").Input("Dana D.");
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-user-save]").Click();
        page.WaitForAssertion(() => Assert.Equal($"{Lost} The changes may have been saved. Save again to be sure.", Text(page, "admin-user-problems")));

        await Back(page);
        page.Find("[data-testid=admin-user-save]").Click();
        page.WaitForAssertion(() => Assert.Contains(("Saved dana.", NotificationKind.Success), Notes.Sent));
        Assert.Empty(page.FindAll("[data-testid=admin-user-save]"));
    }

    /// <summary>One more correction before the second save: what is stored is then neither what the dialog opened with nor what is
    /// asked for now, and the person's own change was blamed on "someone else". A colleague's change after it still is one.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_user_corrected_again_after_a_save_without_an_answer_is_saved_unless_a_colleague_changed_it(bool colleague)
    {
        UserDto Stored() => Admin.Users.Single(x => x.Id == "u2");
        var page = Ctx.Render<AdminUsers>();
        page.Find("[data-testid=admin-user-edit-u2]").Click();
        page.Find("[data-testid=admin-user-display]").Input("Dana D.");
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-user-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("may have been saved", Text(page, "admin-user-problems")));
        if (colleague) StoreUser(new() { Action = UserAdminActions.Update, UserId = "u2", User = new() { Username = "dana", DisplayName = "Dana by Ana", RoleIds = Stored().RoleIds, RowVersion = 5 } });

        await Back(page);
        page.Find("[data-testid=admin-user-email]").Input("dana@example.com");
        page.Find("[data-testid=admin-user-save]").Click();

        if (colleague)
        {
            page.WaitForAssertion(() => Assert.StartsWith("Someone else changed this account.", Text(page, "admin-user-problems")));
            Assert.Equal(("Dana by Ana", null), (Stored().DisplayName, Stored().Email));
            return;
        }
        page.WaitForAssertion(() => Assert.Contains(("Saved dana.", NotificationKind.Success), Notes.Sent));
        Assert.Equal(("Dana D.", "dana@example.com"), (Stored().DisplayName, Stored().Email));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_delete_dialog_goes_when_the_account_is_gone_and_says_when_it_is_not(bool made)
    {
        var page = Ctx.Render<AdminUsers>();
        page.Find("[data-testid=admin-user-delete-u2]").Click();
        _cutAfterMaking = made;
        page.Find("[data-testid=admin-user-delete-confirm]").Click();
        page.WaitForAssertion(() => Assert.Equal($"{Lost} The account may have been deleted: see whether it is still in the list.", Text(page, "admin-user-delete-message")));

        await Back(page);

        if (made)
        {
            page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=admin-user-delete-dialog]")));
            Assert.Contains(("dana no longer exists: it was deleted meanwhile.", NotificationKind.Info), Notes.Sent);
        }
        else page.WaitForAssertion(() => Assert.Equal("dana is still there. Press Delete again to delete the account.", Text(page, "admin-user-delete-message")));
    }

    // ── Roles ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_second_save_of_a_role_that_was_stored_is_no_conflict_with_oneself()
    {
        var page = Ctx.Render<AdminRoles>();
        page.Find("[data-testid=admin-role-support] [data-testid=admin-role-edit]").Click();
        page.Find("[data-testid=admin-role-name]").Input("Help desk");
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("The changes may have been saved.", Text(page, "admin-role-problems")));

        await Back(page);
        page.WaitForAssertion(() => Assert.Contains("Help desk", Text(page, "admin-role-support")));
        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=admin-role-editor]")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_role_corrected_again_after_a_save_without_an_answer_is_saved_unless_a_colleague_changed_it(bool colleague)
    {
        RoleDto Stored() => Admin.Roles.Single(x => x.Id == "support");
        var page = Ctx.Render<AdminRoles>();
        page.Find("[data-testid=admin-role-support] [data-testid=admin-role-edit]").Click();
        page.Find("[data-testid=admin-role-name]").Input("Help desk");
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("The changes may have been saved.", Text(page, "admin-role-problems")));
        if (colleague) StoreRole(new() { Action = RoleAdminActions.Update, RoleId = "support", Role = new() { Name = "Night desk", Permissions = Stored().Permissions, RowVersion = 3 } });

        await Back(page);
        page.Find($"[data-testid='admin-role-permission-{TeamPermissions.RunRead}']").Change(true);
        page.Find("[data-testid=admin-role-save]").Click();

        if (colleague)
        {
            page.WaitForAssertion(() => Assert.StartsWith("Someone else changed this role.", Text(page, "admin-role-problems")));
            Assert.Equal("Night desk", Stored().Name);
            return;
        }
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=admin-role-editor]")));
        Assert.Equal("Help desk", Stored().Name);
        Assert.Contains(TeamPermissions.RunRead, Stored().Permissions);
    }

    /// <summary>The question about one's own role stays when the version in the way is one's own: it names what is taken now.</summary>
    [Fact]
    public async Task An_own_role_corrected_after_a_save_without_an_answer_still_asks_what_is_taken_away()
    {
        Admin.Roles.Single(r => r.Id == "support").Permissions = new[] { TeamPermissions.RolesManage, TeamPermissions.AiUse, TeamPermissions.RunRead };
        Team.Account!.RoleIds = new[] { "support" };
        var page = Ctx.Render<AdminRoles>();
        page.Find("[data-testid=admin-role-support] [data-testid=admin-role-edit]").Click();
        page.Find($"[data-testid='admin-role-permission-{TeamPermissions.AiUse}']").Change(false);
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("The changes may have been saved.", Text(page, "admin-role-problems")));
        Assert.Equal(new[] { TeamPermissions.Label(TeamPermissions.AiUse) }, Assert.Single(Dialogs.Confirms).Details);

        await Back(page);
        page.Find($"[data-testid='admin-role-permission-{TeamPermissions.RunRead}']").Change(false);
        page.Find("[data-testid=admin-role-save]").Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=admin-role-editor]")));
        Assert.Equal(2, Dialogs.Confirms.Count);
        Assert.Equal(new[] { TeamPermissions.Label(TeamPermissions.RunRead) }, Dialogs.Confirms[1].Details);
        Assert.Equal(new[] { TeamPermissions.RolesManage }, Admin.Roles.Single(r => r.Id == "support").Permissions);
    }

    [Fact]
    public async Task A_role_that_may_have_been_added_is_named_when_it_is_added_again()
    {
        var page = Ctx.Render<AdminRoles>();
        page.Find("[data-testid=admin-role-add]").Click();
        page.Find("[data-testid=admin-role-name]").Input("Night shift");
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("The role may have been added", Text(page, "admin-role-problems")));

        await Back(page);
        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("may have been added by the save that got no answer", Text(page, "admin-role-problems")));
    }

    // ── Connections ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_deleted_connection_leaves_the_list_and_the_message_stays()
    {
        var page = Ctx.Render<AdminConnections>();
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-connection-c1] [data-testid=admin-connection-delete]").Click();
        page.WaitForAssertion(() => Assert.Contains("The connection may have been deleted", Text(page, "admin-connections-message")));
        Assert.Equal("Can't reach the AKML server.", Text(page, "admin-connections-error"));

        await Back(page);
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=admin-connection-c1]")));
        Assert.Empty(page.FindAll("[data-testid=admin-connections-error]"));
        Assert.Contains("may have been deleted", Text(page, "admin-connections-message"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("a new password")]
    public async Task A_second_save_of_a_connection_that_was_stored_is_no_conflict_with_oneself(string? password)
    {
        var page = Ctx.Render<AdminConnections>();
        page.Find("[data-testid=admin-connection-c1] [data-testid=admin-connection-edit]").Click();
        page.Find("[data-testid=admin-connection-name]").Input("Sales 2");
        if (password != null) page.Find("[data-testid=admin-connection-password]").Input(password);
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-connection-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("The changes may have been saved.", Text(page, "admin-connection-problems")));

        await Back(page);
        page.Find("[data-testid=admin-connection-save]").Click();

        page.WaitForAssertion(() => Assert.Contains(("Saved the connection Sales 2.", NotificationKind.Success), Notes.Sent));
        Assert.Empty(page.FindAll("[data-testid=admin-connection-editor]"));
        // Whether the first password was stored cannot be read back, so it is set once more; without one there is nothing to send again.
        var stored = Admin.ConnectionRequests.Where(r => r.Action == SharedConnectionAdminActions.Update).ToArray();
        Assert.Equal(password == null ? (2, 3) : (3, 4), (stored.Length, Admin.SharedConnections.Single().RowVersion));
        Assert.All(stored, r => Assert.Equal(password, r.NewPassword));
    }

    /// <summary>One more correction before the second save. A new password typed the first time and left out the second: nobody can
    /// see which one is stored, so that stays a conflict.</summary>
    [Theory]
    [InlineData(null, false, "Sales")]
    [InlineData("a new password", false, "Sales")]
    [InlineData("a new password", true, "Sales")]
    [InlineData("a new password", true, "Sales 2")]
    public async Task A_connection_corrected_again_after_a_save_without_an_answer_goes_on_from_ones_own_change(string? password, bool leftOut, string name)
    {
        var page = Ctx.Render<AdminConnections>();
        page.Find("[data-testid=admin-connection-c1] [data-testid=admin-connection-edit]").Click();
        page.Find("[data-testid=admin-connection-name]").Input("Sales 2");
        if (password != null) page.Find("[data-testid=admin-connection-password]").Input(password);
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-connection-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("The changes may have been saved.", Text(page, "admin-connection-problems")));

        await Back(page);
        page.Find("[data-testid=admin-connection-name]").Input(name);
        if (leftOut) page.Find("[data-testid=admin-connection-password]").Input("");
        page.Find("[data-testid=admin-connection-save]").Click();

        if (leftOut)
        {
            page.WaitForAssertion(() => Assert.Contains("was changed after you opened it", Text(page, "admin-connection-problems")));
            Assert.Equal("Sales 2", Admin.SharedConnections.Single().Name);
            return;
        }
        page.WaitForAssertion(() => Assert.Contains(("Saved the connection Sales.", NotificationKind.Success), Notes.Sent));
        Assert.Equal(("Sales", 4), (Admin.SharedConnections.Single().Name, Admin.SharedConnections.Single().RowVersion));
    }

    [Fact]
    public async Task A_test_after_a_save_without_an_answer_goes_on_from_ones_own_change_too()
    {
        var page = Ctx.Render<AdminConnections>();
        page.Find("[data-testid=admin-connection-c1] [data-testid=admin-connection-edit]").Click();
        page.Find("[data-testid=admin-connection-name]").Input("Sales 2");
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-connection-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("The changes may have been saved.", Text(page, "admin-connection-problems")));

        await Back(page);
        page.Find("[data-testid=admin-connection-test]").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=admin-connection-test-result]")));
        Assert.Empty(page.FindAll("[data-testid=admin-connection-problems]"));
    }

    /// <summary>The same values and a new password after a colleague's change: that password may be the colleague's, so it is a conflict.</summary>
    [Fact]
    public void A_new_password_over_a_change_that_was_not_ones_own_is_still_a_conflict()
    {
        var page = Ctx.Render<AdminConnections>();
        page.Find("[data-testid=admin-connection-c1] [data-testid=admin-connection-edit]").Click();
        page.Find("[data-testid=admin-connection-password]").Input("mine");
        Admin.SharedConnections[0].RowVersion = 9;   // the form shares the object with the fake: its version is what the editor holds
        var opened = Admin.SharedConnections[0];
        Admin.SharedConnections[0] = new() { Id = "c1", Name = "Sales", Server = "sql01", DefaultDatabase = "Sales", AuthMode = opened.AuthMode, Login = "reporting", HasPassword = true, RowVersion = 10 };

        page.Find("[data-testid=admin-connection-save]").Click();

        page.WaitForAssertion(() => Assert.Contains("was changed after you opened it", Text(page, "admin-connection-problems")));
        Assert.Equal(10, Admin.SharedConnections[0].RowVersion);
    }

    // ── Security ─────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_policy_says_by_itself_what_became_of_the_save(bool made)
    {
        var page = Ctx.Render<AdminSecurity>();
        page.Find("[data-testid=admin-policy-idle-minutes]").Input("61");
        _cutAfterMaking = made;
        page.Find("[data-testid=admin-policy-save]").Click();
        page.WaitForAssertion(() => Assert.Equal($"{Lost} The policy may have been saved. Save again to be sure.", Text(page, "admin-policy-problems")));

        await Back(page);

        if (made)
        {
            page.WaitForAssertion(() => Assert.StartsWith("Saved.", Text(page, "admin-policy-saved")));
            Assert.Empty(page.FindAll("[data-testid=admin-policy-problems]"));
        }
        else page.WaitForAssertion(() => Assert.Equal("The policy was not saved, because the connection was lost. Your changes are still in the fields: save again.", Text(page, "admin-policy-problems")));
        Assert.Equal("61", page.Find("[data-testid=admin-policy-idle-minutes]").GetAttribute("value"));

        if (made) return;
        page.Find("[data-testid=admin-policy-save]").Click();
        Assert.Equal(61, Admin.Policy.IdleMinutes);
        page.WaitForAssertion(() => Assert.StartsWith("Saved.", Text(page, "admin-policy-saved")));
    }

    [Fact]
    public async Task A_policy_that_a_colleague_changed_during_the_outage_is_not_called_saved_or_unsaved()
    {
        var page = Ctx.Render<AdminSecurity>();
        page.Find("[data-testid=admin-policy-idle-minutes]").Input("61");
        _cutAfterMaking = true;
        page.Find("[data-testid=admin-policy-save]").Click();
        Admin.Policy = new() { RowVersion = 9, IdleMinutes = 45 };

        await Back(page);

        page.WaitForAssertion(() => Assert.Contains("nobody can tell whether your change was saved before that", Text(page, "admin-policy-problems")));
        Assert.Contains("Idle minutes before sign-out is now 45. You typed 61.", Text(page, "admin-policy-problems"));
    }

    // ── Team mode, Backups ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Team_mode_that_was_not_turned_off_says_so()
    {
        Team.CanManageTeamHere = true;
        var page = Ctx.Render<AdminTeamMode>();
        page.Find("[data-testid=admin-team-disable-confirm]").Input(TeamDisableRequest.ConfirmText);
        _cutAfterMaking = false;
        page.Find("[data-testid=admin-team-disable]").Click();
        page.WaitForAssertion(() => Assert.Contains("Team mode may be off already.", Text(page, "admin-team-disable-message")));

        await Back(page);
        page.WaitForAssertion(() => Assert.Equal("Team mode is still on. Turn it off again if you want to.", Text(page, "admin-team-disable-message")));
    }

    [Theory]
    [InlineData(true, "Backup made.")]
    [InlineData(false, Lost + " Refresh to see whether the backup was made.")]
    public async Task A_backup_without_an_answer_is_looked_for(bool made, string said)
    {
        var files = new List<BackupFileDto> { new() { Name = "a.akmlbackup", SizeBytes = 5 } };
        Admin.BackupAnswer = r =>
        {
            if (r.Action == BackupActions.BackupNow) files.Insert(0, new() { Name = "b.akmlbackup", SizeBytes = 5 });
            return new() { Ok = true, Status = new() { HasPassphrase = true, Folder = @"D:\Backups" }, Backups = files.ToArray() };
        };
        var page = Ctx.Render<AdminBackups>();
        _cutAfterMaking = made;
        page.Find("[data-testid=admin-backup-now]").Click();
        page.WaitForAssertion(() => Assert.Contains("Refresh to see whether the backup was made.", Text(page, "admin-backup-message")));

        await Back(page);
        page.WaitForAssertion(() => Assert.Equal(said, Text(page, "admin-backup-message")));
        Assert.Equal(made, page.Markup.Contains("b.akmlbackup"));
    }

    [Theory]
    [InlineData(true, "Backup folder saved.")]
    [InlineData(false, "The backup folder was not changed, because the connection was lost. Save it again.")]
    public async Task A_folder_without_an_answer_is_looked_up(bool made, string said)
    {
        var folder = @"D:\Backups";
        Admin.BackupAnswer = r =>
        {
            if (r.Action == BackupActions.SetFolder) folder = r.Folder!;
            return new() { Ok = true, Status = new() { HasPassphrase = true, Folder = folder } };
        };
        var page = Ctx.Render<AdminBackups>();
        page.Find("[data-testid=admin-backup-folder]").Input(@"E:\New");
        _cutAfterMaking = made;
        page.Find("[data-testid=admin-backup-folder-save]").Click();
        await Back(page);

        page.WaitForAssertion(() => Assert.Equal(said, Text(page, "admin-backup-folder-message")));
        Assert.Equal(@"E:\New", page.Find("[data-testid=admin-backup-folder]").GetAttribute("value"));
    }
}
