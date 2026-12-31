using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Admin;
using AkmlSql.Web.Shared.Library;
using AkmlSql.Web.Tests.Library;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (contracts/web-ui.md, header: "dialogs use the existing focus stack"; review 2026-12-03 TA3, TV3, R18). The Team
/// dialogs — role editor, connection editor, who can use a connection, user editor, who has access to a folder, the
/// first-sign-in notice — take the keyboard when they open (the opener is remembered, Tab is kept inside, focus starts in the
/// dialog), close on Escape and give focus back. A control that is pressed never loses focus to the page behind: the button
/// of a running save is not disabled, and after Add or Remove in a grants list focus goes to a control that is still there.
/// Before, the role and connection dialogs and the notice did none of it, and a save by mouse dropped focus to the page.
/// </summary>
public sealed class TeamDialogKeyboardTests : AdminPageTestBase
{
    private readonly BunitJSModuleInterop _ui;
    private readonly DialogAdminClient _held;
    private readonly DialogLibrary _library = new();

    public TeamDialogKeyboardTests()
    {
        _ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
        _ui.Setup<bool>("stashFocus", _ => true).SetResult(true);
        _held = new DialogAdminClient(Admin);
        Ctx.Services.AddSingleton<ITeamAdminClient>(_held);
        Ctx.Services.AddSingleton<ILibraryService>(_library);
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "u-ana", Username = "ana", DisplayName = "Ana" } };
        Admin.SharedGrants["c1"] = new[]
        {
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Level = GrantLevels.Read },
            new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Developer, Level = GrantLevels.Read },
        };
        _library.Inner.Grants = new[]
        {
            new FolderGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Access = FolderAccessLevels.View },
            new FolderGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Developer, Access = FolderAccessLevels.View },
        };
    }

    private static readonly SharedConnectionDto Sales = new()
    {
        Id = "c1", Name = "Sales", Kind = ConnectionKinds.SqlServer, Server = "sql01", DefaultDatabase = "Sales",
        AuthMode = SharedConnectionAuthModes.Sql, Login = "reporting", HasPassword = true, RowVersion = 2,
    };

    private static readonly RoleDto BuiltIn = new() { Id = BuiltInRoles.Analyst, Name = "Analyst", IsBuiltIn = true, Permissions = new[] { TeamPermissions.RunRead } };

    private IRenderedComponent<RoleEditor> Role(RoleDto? role = null, Action? cancelled = null) =>
        Ctx.Render<RoleEditor>(p => p.Add(x => x.Role, role).Add(x => x.OnCancel, () => cancelled?.Invoke()));

    private IRenderedComponent<ConnectionEditor> Connection(SharedConnectionDto? connection = null, Action? cancelled = null) =>
        Ctx.Render<ConnectionEditor>(p => p.Add(x => x.Connection, connection).Add(x => x.OnCancel, () => cancelled?.Invoke()));

    private IRenderedComponent<ConnectionGrantsEditor> ConnectionGrants(Action? cancelled = null) =>
        Ctx.Render<ConnectionGrantsEditor>(p => p.Add(x => x.Connection, Sales).Add(x => x.OnCancel, () => cancelled?.Invoke()));

    private IRenderedComponent<UserEditorDialog> User(Action? cancelled = null) =>
        Ctx.Render<UserEditorDialog>(p => p.Add(x => x.Roles, Admin.Roles).Add(x => x.OnCancel, () => cancelled?.Invoke()));

    private IRenderedComponent<FolderGrantsEditor> FolderGrants(Action? cancelled = null) =>
        Ctx.Render<FolderGrantsEditor>(p => p
            .Add(x => x.Folder, new FolderDto { Id = "shared", Name = "Reports", Kind = FolderKinds.Shared })
            .Add(x => x.OnCancel, () => cancelled?.Invoke()));

    /// <summary>The panel can hold focus itself, the opener was stashed against the dialog's own class, Tab is trapped, and focus went to <paramref name="focused"/>.</summary>
    private void AssertTookTheKeyboard<T>(IRenderedComponent<T> cut, string dialog, string selector, string focused) where T : IComponent
    {
        var panel = cut.Find($"[data-testid={dialog}]");
        Assert.Equal("dialog", panel.GetAttribute("role"));
        Assert.Equal("true", panel.GetAttribute("aria-modal"));
        Assert.Equal("-1", panel.GetAttribute("tabindex"));
        Assert.Contains(selector.TrimStart('.'), panel.ClassList);
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(selector, _ui.VerifyInvoke("stashFocus").Arguments[0]);
            _ui.VerifyInvoke("trapTab");
            Ctx.JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(cut.Find($"[data-testid={focused}]"));
        });
    }

    private static void PressEscape<T>(IRenderedComponent<T> cut, string dialog) where T : IComponent =>
        cut.Find($"[data-testid={dialog}]").KeyDown(new KeyboardEventArgs { Key = "Escape" });

    private async Task AssertClosingGivesFocusBackAsync()
    {
        Assert.Empty(_ui.Invocations["restoreFocus"]);
        await Ctx.DisposeComponentsAsync();
        _ui.VerifyInvoke("restoreFocus");
    }

    // ── Role editor ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_role_editor_takes_focus_in_its_name_closes_on_Escape_and_gives_focus_back()
    {
        var cancelled = 0;
        var cut = Role(cancelled: () => cancelled++);

        AssertTookTheKeyboard(cut, "admin-role-editor", ".akml-role-editor", "admin-role-name");

        PressEscape(cut, "admin-role-editor");
        Assert.Equal(1, cancelled);
        await AssertClosingGivesFocusBackAsync();
    }

    [Fact]
    public void A_built_in_role_has_every_box_disabled_so_focus_starts_on_Close()
    {
        var cut = Role(BuiltIn);

        AssertTookTheKeyboard(cut, "admin-role-editor", ".akml-role-editor", "admin-role-cancel");
    }

    [Fact]
    public void The_role_save_button_keeps_focus_while_the_save_runs()
    {
        var cut = Role();
        cut.Find("[data-testid=admin-role-name]").Input("Reporting");
        _held.Gate = new TaskCompletionSource();

        cut.Find("[data-testid=admin-role-save]").Click();

        AssertBusyButKeepsFocus(cut, "admin-role-save");
        cut.Find("[data-testid=admin-role-save]").Click();   // a second press while it runs sends nothing more
        _held.Gate.SetResult();
        cut.WaitForAssertion(() => Assert.Single(Admin.RoleRequests));
    }

    /// <summary>UI test 2026-12-29 (AD-34): an empty or taken name was only reported below the permissions, and the focus stayed on
    /// the button. It is said by the box, which is marked and takes the focus.</summary>
    [Theory]
    [InlineData("  ", "Enter a name for the role.", 0)]
    [InlineData("developer", RoleNameTexts.Taken, 1)]
    public void A_refused_role_name_is_said_by_its_box_which_takes_the_focus(string name, string says, int asked)
    {
        Admin.RoleAnswer = _ => new RoleAdminResponse { Ok = false, Message = RoleNameTexts.Taken, Problems = new[] { RoleNameTexts.Taken } };
        var cut = Role();
        cut.Find("[data-testid=admin-role-name]").Input(name);

        cut.Find("[data-testid=admin-role-save]").Click();

        var error = cut.WaitForElement("[data-testid=admin-role-name-error]");
        Assert.Equal(says, error.TextContent);
        Assert.Equal("alert", error.GetAttribute("role"));
        var box = cut.Find("[data-testid=admin-role-name]");
        Assert.Equal("true", box.GetAttribute("aria-invalid"));
        Assert.Equal(error.Id, box.GetAttribute("aria-describedby"));
        Assert.Empty(cut.FindAll("[data-testid=admin-role-problems]"));
        Assert.Equal(asked, Admin.RoleRequests.Count);
        cut.WaitForAssertion(() => _ui.VerifyInvoke("focusFirstInvalid"));

        box.Input("Night shift");
        Assert.Empty(cut.FindAll("[data-testid=admin-role-name-error]"));
        Assert.Null(cut.Find("[data-testid=admin-role-name]").GetAttribute("aria-invalid"));
    }

    // ── Connection editor ───────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_connection_editor_takes_focus_in_its_name_closes_on_Escape_and_gives_focus_back()
    {
        var cancelled = 0;
        var cut = Connection(cancelled: () => cancelled++);

        AssertTookTheKeyboard(cut, "admin-connection-editor", ".akml-conn-editor", "admin-connection-name");

        PressEscape(cut, "admin-connection-editor");
        Assert.Equal(1, cancelled);
        await AssertClosingGivesFocusBackAsync();
    }

    [Theory]
    [InlineData("admin-connection-test")]
    [InlineData("admin-connection-save")]
    public void The_connection_editors_Test_and_Save_keep_focus_while_they_run(string button)
    {
        Admin.SharedConnections.Add(Sales);
        var cut = Connection(Sales);
        _held.Gate = new TaskCompletionSource();

        cut.Find($"[data-testid={button}]").Click();

        AssertBusyButKeepsFocus(cut, button);
        _held.Gate.SetResult();
    }

    /// <summary>R52: the fields scroll under a fixed footer, so a refusal that lands at the end of the fields is scrolled into
    /// view instead of waiting below the fold.</summary>
    [Theory]
    [InlineData("role")]
    [InlineData("connection")]
    [InlineData("user")]
    public void A_refused_save_brings_the_problems_into_view(string which)
    {
        Admin.RoleAnswer = _ => new RoleAdminResponse { Ok = false, Problems = new[] { "Unknown permission: x." } };
        Admin.UserAnswer = _ => new UserAdminResponse { Ok = false, Problems = new[] { "That username is taken." } };
        AngleSharp.Dom.IElement problems;
        switch (which)
        {
            case "role":
            {
                var cut = Role();
                cut.Find("[data-testid=admin-role-name]").Input("Reporting");
                cut.Find("form").Submit();
                problems = cut.WaitForElement("[data-testid=admin-role-problems]");
                break;
            }
            case "connection":
            {
                _held.ConnectionAnswer = _ => new SharedConnectionAdminResponse { Ok = false, Problems = new[] { "Not possible now." } };
                var cut = Connection(Sales);
                cut.Find("form").Submit();
                problems = cut.WaitForElement("[data-testid=admin-connection-problems]");
                break;
            }
            default:
            {
                // Not about one field: those stand by their box, which takes the focus (UI test 2026-12-29, AD-34).
                Admin.UserAnswer = _ => new UserAdminResponse { Ok = false, Problems = new[] { "One of the roles does not exist." } };
                var cut = User();
                cut.Find("[data-testid=admin-user-username]").Input("dana");
                cut.Find("[data-testid=admin-user-role-developer]").Change(true);
                cut.Find("form").Submit();
                problems = cut.WaitForElement("[data-testid=admin-user-problems]");
                break;
            }
        }

        Assert.NotNull(problems);
        _ui.VerifyInvoke("scrollToElement").Arguments[0].ShouldBeElementReferenceTo(problems);
    }

    // ── Who can use a connection ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_connection_grants_editor_takes_focus_on_Cancel_closes_on_Escape_and_gives_focus_back()
    {
        var cancelled = 0;
        var cut = ConnectionGrants(() => cancelled++);

        AssertTookTheKeyboard(cut, "admin-connection-grants", ".akml-conn-grants", "admin-connection-grants-cancel");

        PressEscape(cut, "admin-connection-grants");
        Assert.Equal(1, cancelled);
        await AssertClosingGivesFocusBackAsync();
    }

    [Fact]
    public void Adding_a_connection_grant_moves_focus_to_the_picker_because_Add_turns_disabled()
    {
        var cut = ConnectionGrants();
        cut.WaitForElement("[data-testid=admin-connection-grant-role-analyst]");

        cut.Find("[data-testid=admin-connection-grant-principal]").Change("user:u-ana");
        cut.Find("[data-testid=admin-connection-grant-add]").Click();

        Assert.True(cut.Find("[data-testid=admin-connection-grant-add]").HasAttribute("disabled"));
        var picker = cut.Find("[data-testid=admin-connection-grant-principal]");
        cut.WaitForAssertion(() => Assert.Equal(picker.Id, _ui.VerifyInvoke("focusById").Arguments[0]));
        Assert.False(string.IsNullOrEmpty(picker.Id));
    }

    [Fact]
    public void Removing_a_connection_grant_moves_focus_to_the_row_that_takes_its_place_and_to_the_picker_after_the_last()
    {
        var cut = ConnectionGrants();
        cut.WaitForElement("[data-testid=admin-connection-grant-role-analyst]");

        cut.FindAll("[data-testid=admin-connection-grant-remove]")[0].Click();

        var left = Assert.Single(cut.FindAll("[data-testid=admin-connection-grant-remove]"));
        cut.WaitForAssertion(() => Assert.Equal(left.Id, _ui.VerifyInvoke("focusById").Arguments[0]));
        Assert.False(string.IsNullOrEmpty(left.Id));

        cut.Find("[data-testid=admin-connection-grant-remove]").Click();

        cut.WaitForAssertion(() => Assert.Equal(cut.Find("[data-testid=admin-connection-grant-principal]").Id, _ui.VerifyInvoke("focusById", 2).Last().Arguments[0]));
    }

    // UI test 2026-12-29 (final check): the next row moves up under the pointer, and its button takes the focus.
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void One_press_of_Remove_removes_one_row(bool connection, bool mouse)
    {
        var name = connection ? "[data-testid=admin-connection-grant-remove]" : "[data-testid=folder-grant-remove]";
        IRenderedComponent<IComponent> cut = connection ? ConnectionGrants() : FolderGrants();
        cut.WaitForElement(name);
        var rows = cut.FindAll(name).Count;
        Assert.True(rows > 1);

        for (var count = 1; count <= 2; count++)
        {
            if (!mouse) cut.Find(name).KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = count > 1 });
            cut.Find(name).Click(new MouseEventArgs { Detail = mouse ? count : 0 });
        }

        Assert.Equal(rows - 1, cut.FindAll(name).Count);
    }

    [Fact]
    public void The_connection_grants_Save_keeps_focus_while_it_runs()
    {
        var cut = ConnectionGrants();
        cut.WaitForElement("[data-testid=admin-connection-grant-role-analyst]");
        _held.Gate = new TaskCompletionSource();

        cut.Find("[data-testid=admin-connection-grants-save]").Click();

        AssertBusyButKeepsFocus(cut, "admin-connection-grants-save");
        _held.Gate.SetResult();
    }

    // ── User editor ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_user_editor_takes_focus_in_the_username_closes_on_Escape_and_gives_focus_back()
    {
        var cancelled = 0;
        var cut = User(() => cancelled++);

        AssertTookTheKeyboard(cut, "admin-user-editor", ".akml-user-editor", "admin-user-username");

        PressEscape(cut, "admin-user-editor");
        Assert.Equal(1, cancelled);
        await AssertClosingGivesFocusBackAsync();
    }

    [Fact]
    public void The_user_save_button_keeps_focus_while_the_save_runs()
    {
        var cut = User();
        cut.Find("[data-testid=admin-user-username]").Input("erin");
        cut.Find("[data-testid=admin-user-role-developer]").Change(true);
        _held.Gate = new TaskCompletionSource();

        cut.Find("[data-testid=admin-user-save]").Click();

        AssertBusyButKeepsFocus(cut, "admin-user-save");
        _held.Gate.SetResult();
        cut.WaitForAssertion(() => Assert.Single(Admin.UserRequests));
    }

    // ── Who has access to a folder ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_folder_grants_editor_still_starts_on_Cancel_and_its_panel_can_hold_focus()
    {
        var cancelled = 0;
        var cut = FolderGrants(() => cancelled++);

        // Its own class, not ".akml-dialog": the opener of a dialog opened from another dialog is stashed too.
        AssertTookTheKeyboard(cut, "folder-grants-editor", ".akml-folder-grants", "folder-grants-cancel");

        PressEscape(cut, "folder-grants-editor");
        Assert.Equal(1, cancelled);
        await AssertClosingGivesFocusBackAsync();
    }

    [Fact]
    public void Adding_and_removing_a_folder_grant_keep_focus_in_the_dialog()
    {
        var cut = FolderGrants();
        cut.WaitForElement("[data-testid=folder-grant-role-analyst]");

        cut.Find("[data-testid=folder-grant-principal]").Change("user:u-ana");
        cut.Find("[data-testid=folder-grant-add]").Click();

        var picker = cut.Find("[data-testid=folder-grant-principal]");
        Assert.False(string.IsNullOrEmpty(picker.Id));
        cut.WaitForAssertion(() => Assert.Equal(picker.Id, _ui.VerifyInvoke("focusById").Arguments[0]));

        cut.FindAll("[data-testid=folder-grant-remove]")[2].Click();   // the last row: the one before it takes focus

        var last = cut.FindAll("[data-testid=folder-grant-remove]")[1];
        Assert.False(string.IsNullOrEmpty(last.Id));
        cut.WaitForAssertion(() => Assert.Equal(last.Id, _ui.VerifyInvoke("focusById", 2).Last().Arguments[0]));
    }

    [Fact]
    public void The_folder_grants_Save_keeps_focus_while_it_runs()
    {
        var cut = FolderGrants();
        cut.WaitForElement("[data-testid=folder-grant-role-analyst]");
        _library.Gate = new TaskCompletionSource();

        cut.Find("[data-testid=folder-grants-save]").Click();

        AssertBusyButKeepsFocus(cut, "folder-grants-save");
        _library.Gate.SetResult();
    }

    // ── First-sign-in notice ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_first_sign_in_notice_takes_focus_on_OK_and_Escape_closes_it_as_OK_does()
    {
        var cut = Ctx.Render<FirstSignInNotice>();

        AssertTookTheKeyboard(cut, "first-signin-notice", ".akml-first-signin", "first-signin-ok");

        PressEscape(cut, "first-signin-notice");
        Assert.Equal(1, Team.NoticeDismissed);
        await AssertClosingGivesFocusBackAsync();
    }

    /// <summary>A disabled button drops focus to the page; a busy one says so to assistive technology and stays focusable.</summary>
    private static void AssertBusyButKeepsFocus<T>(IRenderedComponent<T> cut, string button) where T : IComponent =>
        cut.WaitForAssertion(() =>
        {
            var pressed = cut.Find($"[data-testid={button}]");
            Assert.Equal("true", pressed.GetAttribute("aria-disabled"));
            Assert.False(pressed.HasAttribute("disabled"));
        });
}
