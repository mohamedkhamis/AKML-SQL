using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T101, web-ui.md §10, FR-019–FR-021, FR-024): Administration › Roles. The editor groups the permissions as the
/// spec does and uses its words; the built-in roles are read-only with Copy; custom roles are added, changed, copied and
/// deleted; the note says the statement check is a safeguard and real permissions belong to each connection's SQL login.
/// </summary>
public sealed class AdminRolesPageTests : AdminPageTestBase
{
    public AdminRolesPageTests()
    {
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.Roles = new[]
        {
            new RoleDto { Id = BuiltInRoles.Administrator, Name = "Administrator", IsBuiltIn = true, Permissions = TeamPermissions.All.ToArray(), MemberCount = 1 },
            new RoleDto { Id = BuiltInRoles.Analyst, Name = "Analyst", IsBuiltIn = true, Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.AiUse }, MemberCount = 2 },
            new RoleDto { Id = "rep", Name = "Reporting", Permissions = new[] { TeamPermissions.RunRead }, RowVersion = 3, MemberCount = 0 },
        };
    }

    private IRenderedComponent<AdminRoles> Page()
    {
        var page = Ctx.Render<AdminRoles>();
        page.WaitForElement("[data-testid=admin-roles]");
        return page;
    }

    [Fact]
    public void The_note_says_the_check_is_a_safeguard_and_permissions_belong_to_the_sql_login()
    {
        var note = Page().Find("[data-testid=admin-roles-note]").TextContent;

        Assert.Contains("safeguard, not a security boundary", note);
        Assert.Contains("SQL login of each connection", note);
        Assert.Contains("read-only SQL logins", note);
    }

    [Fact]
    public void Built_in_roles_are_read_only_with_copy_and_custom_roles_can_be_edited_and_deleted()
    {
        var page = Page();

        var analyst = page.Find($"[data-testid=admin-role-{BuiltInRoles.Analyst}]");
        Assert.NotNull(analyst.QuerySelector("[data-testid=admin-role-builtin]"));
        Assert.NotNull(analyst.QuerySelector("[data-testid=admin-role-copy]"));
        Assert.NotNull(analyst.QuerySelector("[data-testid=admin-role-view]"));
        Assert.Null(analyst.QuerySelector("[data-testid=admin-role-edit]"));
        Assert.Null(analyst.QuerySelector("[data-testid=admin-role-delete]"));
        Assert.Contains("Run read statements, Use AI assistance", analyst.TextContent);
        Assert.Contains("All 15 permissions", page.Find($"[data-testid=admin-role-{BuiltInRoles.Administrator}]").TextContent);

        var custom = page.Find("[data-testid=admin-role-rep]");
        Assert.NotNull(custom.QuerySelector("[data-testid=admin-role-edit]"));
        Assert.NotNull(custom.QuerySelector("[data-testid=admin-role-delete]"));
    }

    [Fact]
    public void The_editor_groups_the_permissions_in_the_specs_words_and_a_built_in_role_opens_read_only()
    {
        var page = Page();
        page.Find($"[data-testid=admin-role-{BuiltInRoles.Analyst}] [data-testid=admin-role-view]").Click();

        var editor = page.WaitForElement("[data-testid=admin-role-editor]");
        Assert.Equal("Analyst", editor.QuerySelector("[data-testid=admin-role-name]")!.TextContent);
        Assert.Equal("Analyst (built-in)", editor.QuerySelector("#role-editor-title")!.TextContent);   // VA-4: as its pill spells it
        // UI test 2026-12-29 (AD-56): what the role has, as text with a check mark; disabled boxes looked the same ticked or empty.
        Assert.Empty(editor.QuerySelectorAll("input"));
        var work = editor.QuerySelector("[data-testid=admin-role-group-work]")!;
        Assert.Equal(new[] { "Run read statements", "Use AI assistance" }, work.QuerySelectorAll("li").Select(li => li.TextContent.Trim()));
        Assert.All(work.QuerySelectorAll("li"), li => Assert.NotNull(li.QuerySelector("svg")));
        Assert.NotNull(work.QuerySelector($"[data-testid='admin-role-permission-{TeamPermissions.RunRead}']"));
        var administration = editor.QuerySelector("[data-testid=admin-role-group-administration]")!;
        Assert.Contains("None", administration.TextContent);
        Assert.Empty(administration.QuerySelectorAll("li"));
        Assert.Null(editor.QuerySelector("[data-testid=admin-role-save]"));
    }

    [Fact]
    public void A_custom_role_shows_every_permission_as_a_box_in_the_two_groups()
    {
        var page = Page();
        page.Find("[data-testid=admin-role-rep] [data-testid=admin-role-edit]").Click();

        var editor = page.WaitForElement("[data-testid=admin-role-editor]");
        var administration = editor.QuerySelector("[data-testid=admin-role-group-administration]")!;
        var work = editor.QuerySelector("[data-testid=admin-role-group-work]")!;
        Assert.Equal("Administration", administration.QuerySelector("legend")!.TextContent);
        Assert.Equal(6, administration.QuerySelectorAll("input[type=checkbox]").Length);
        Assert.Equal(9, work.QuerySelectorAll("input[type=checkbox]").Length);
        Assert.Contains("Review the audit log, history and private saved queries", administration.TextContent);
        Assert.Contains("Edit data in the results grid", work.TextContent);
        Assert.True(editor.QuerySelector($"[data-testid='admin-role-permission-{TeamPermissions.RunRead}']")!.HasAttribute("checked"));
        Assert.All(editor.QuerySelectorAll("input"), i => Assert.False(i.HasAttribute("disabled")));
    }

    [Fact]
    public void A_custom_role_is_added_with_the_permissions_ticked()
    {
        var page = Page();
        page.Find("[data-testid=admin-role-add]").Click();

        page.WaitForElement("[data-testid=admin-role-name]").Input("Night shift");
        page.Find($"[data-testid='admin-role-permission-{TeamPermissions.RunRead}']").Change(true);
        page.Find($"[data-testid='admin-role-permission-{TeamPermissions.RunProcedures}']").Change(true);
        page.Find("[data-testid=admin-role-save]").Click();

        page.WaitForAssertion(() => Assert.Single(Admin.RoleRequests));
        var request = Admin.RoleRequests.Single();
        Assert.Equal(RoleAdminActions.Create, request.Action);
        Assert.Equal("Night shift", request.Role!.Name);
        Assert.Equal(new[] { TeamPermissions.RunRead, TeamPermissions.RunProcedures }, request.Role.Permissions);
        page.WaitForAssertion(() => Assert.Contains("Night shift", page.Find("[data-testid=admin-roles]").TextContent));
    }

    [Fact]
    public void Editing_sends_the_row_version_and_the_engines_problems_are_shown()
    {
        Admin.RoleAnswer = r => r.Action == RoleAdminActions.Update
            ? new RoleAdminResponse { Ok = false, Conflict = true, Problems = new[] { "Someone else changed this role. Close this and open it again to see the change." } }
            : null;
        var page = Page();
        page.Find("[data-testid=admin-role-rep] [data-testid=admin-role-edit]").Click();

        page.WaitForElement("[data-testid=admin-role-name]").Input("Reporting two");
        page.Find("[data-testid=admin-role-save]").Click();

        page.WaitForAssertion(() => Assert.Contains("Someone else changed this role", page.Find("[data-testid=admin-role-problems]").TextContent));
        var update = Admin.RoleRequests.Single();
        Assert.Equal(3, update.Role!.RowVersion);
        Assert.Equal("rep", update.RoleId);
    }

    [Fact]
    public void Copy_makes_a_custom_role_and_delete_asks_first_and_shows_a_refusal()
    {
        var page = Page();
        page.Find($"[data-testid=admin-role-{BuiltInRoles.Analyst}] [data-testid=admin-role-copy]").Click();
        page.WaitForAssertion(() => Assert.Equal(RoleAdminActions.Copy, Admin.RoleRequests.Last().Action));
        Assert.Equal(BuiltInRoles.Analyst, Admin.RoleRequests.Last().CopyFromRoleId);
        page.WaitForElement("[data-testid=admin-role-editor]");   // the copy opens for editing
        page.Find("[data-testid=admin-role-cancel]").Click();

        Admin.RoleAnswer = r => r.Action == RoleAdminActions.Delete ? new RoleAdminResponse { Ok = false, Message = "Remove it from 2 users first." } : null;
        Dialogs.ConfirmAnswer = _ => true;
        page.Find("[data-testid=admin-role-rep] [data-testid=admin-role-delete]").Click();

        page.WaitForAssertion(() => Assert.Equal("Remove it from 2 users first.", page.Find("[data-testid=admin-roles-message]").TextContent));
        Assert.Equal("admin-role-delete", Dialogs.Confirms.Last().DialogId);
        Assert.True(Dialogs.Confirms.Last().Destructive);
    }

    [Fact]
    public void Without_roles_manage_the_page_sends_nothing()
    {
        Team.As("una", TeamPermissions.UsersManage);

        var page = Ctx.Render<AdminRoles>();

        Assert.NotNull(page.Find("[data-testid=admin-not-available]"));
        Assert.DoesNotContain(Admin.Calls, c => c.StartsWith("RoleAdmin", StringComparison.Ordinal));
    }

    // UI review 2026-12-03, TA12: Delete asked "Delete the role Reporting?" and then passed on "Remove it from 1 user first."
    [Fact]
    public void A_role_in_use_says_so_instead_of_asking()
    {
        Admin.Roles = Admin.Roles.Append(new RoleDto { Id = "ops", Name = "Ops", Permissions = new[] { TeamPermissions.RunRead }, MemberCount = 1 }).ToArray();
        var page = Page();

        page.Find("[data-testid=admin-role-ops] [data-testid=admin-role-delete]").Click();

        Assert.Empty(Dialogs.Confirms);
        Assert.DoesNotContain(Admin.RoleRequests, r => r.Action == RoleAdminActions.Delete);
        Assert.Contains("Ops is held by 1 user", page.Find("[data-testid=admin-roles-message]").TextContent);
    }

    // UI review 2026-12-03, TA12: the row read "AdministratorBuilt in". TA4 / TV15 item 4: the actions cell was itself a flex
    // box, and the row Delete was the solid confirm style.
    [Fact]
    public void The_name_and_its_pill_are_apart_and_the_row_buttons_sit_in_a_box()
    {
        var page = Page();

        Assert.Contains("Administrator Built-in", page.Find($"[data-testid=admin-role-{BuiltInRoles.Administrator}]").TextContent);
        var delete = page.Find("[data-testid=admin-role-rep] [data-testid=admin-role-delete]");
        Assert.Equal("Edit…", page.Find("[data-testid=admin-role-rep] [data-testid=admin-role-edit]").TextContent);   // as on Users (VA-4)
        Assert.Contains("akml-admin-row-actions", delete.ParentElement!.ClassList);
        Assert.Contains("akml-btn--destructive", delete.ClassList);
    }

    // ── UI test 2026-12-29 ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The list as another administrator left it: new objects, as an answer of the engine has.</summary>
    private void Meanwhile(Func<RoleDto, RoleDto?> change) => Admin.Roles = Admin.Roles.Select(r => change(new RoleDto
    {
        Id = r.Id, Name = r.Name, Permissions = r.Permissions, IsBuiltIn = r.IsBuiltIn, RowVersion = r.RowVersion, MemberCount = r.MemberCount,
    })).OfType<RoleDto>().ToArray();

    private RoleAdminResponse? OnlyTheStoredVersion(RoleAdminRequest r) =>
        r.Action != RoleAdminActions.Update || r.Role!.RowVersion == Admin.Roles.Single(x => x.Id == r.RoleId).RowVersion ? null
            : new RoleAdminResponse { Ok = false, Conflict = true, Message = "Someone else changed this role.", Problems = new[] { "Someone else changed this role." } };

    private static void Press(IRenderedComponent<AdminRoles> page, string id, string button) =>
        page.Find($"[data-testid=admin-role-{id}] [data-testid=admin-role-{button}]").Click();

    [Fact]
    public void AD9_after_a_conflict_closing_and_opening_the_role_shows_the_change_and_saves()
    {
        Admin.RoleAnswer = OnlyTheStoredVersion;
        var page = Page();
        Press(page, "rep", "edit");
        Meanwhile(r => { if (r.Id == "rep") { r.Name = "Reporting (night)"; r.RowVersion = 4; } return r; });
        page.Find("[data-testid=admin-role-name]").Input("Mine");
        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForElement("[data-testid=admin-role-problems]");
        Assert.Equal("Mine", page.Find("[data-testid=admin-role-name]").GetAttribute("value"));   // the dialog keeps what was typed
        page.Find("[data-testid=admin-role-save]").Click();                                      // and does not store over the change
        page.WaitForAssertion(() => Assert.Equal(new[] { 3, 3 }, Admin.RoleRequests.Select(r => r.Role!.RowVersion)));

        page.Find("[data-testid=admin-role-cancel]").Click();
        Press(page, "rep", "edit");

        Assert.Equal("Reporting (night)", page.Find("[data-testid=admin-role-name]").GetAttribute("value"));
        page.Find("[data-testid=admin-role-name]").Input("Mine");
        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=admin-role-editor]")));
        Assert.Equal("Mine", Admin.Roles.Single(r => r.Id == "rep").Name);
    }

    [Theory]
    [InlineData("copy")]
    [InlineData("delete")]
    public void AD9_a_role_deleted_by_someone_else_leaves_the_list_and_is_named(string button)
    {
        var page = Page();
        Meanwhile(r => r.Id == "rep" ? null : r);
        Admin.RoleAnswer = _ => new RoleAdminResponse { Ok = false, Message = "This role no longer exists: it was deleted meanwhile." };

        Press(page, "rep", button);

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=admin-role-rep]")));
        const string says = "Reporting no longer exists: it was deleted meanwhile.";
        Assert.Equal(says, page.Find("[data-testid=admin-roles-message]").TextContent);
        Assert.Contains(Notes.Sent, n => n.Text == says && n.Kind == NotificationKind.Error);   // also seen from a row far down
        Assert.Empty(page.FindAll("[data-testid=admin-role-editor]"));
    }

    [Fact]
    public void AD9_who_holds_a_role_is_read_again_before_Delete_is_refused()
    {
        Meanwhile(r => { if (r.Id == "rep") r.MemberCount = 1; return r; });
        var page = Page();
        Meanwhile(r => { if (r.Id == "rep") r.MemberCount = 0; return r; });   // taken away from that user on another computer

        Press(page, "rep", "delete");

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=admin-role-rep]")));
        Assert.Single(Dialogs.Confirms);
        Assert.Empty(page.FindAll("[data-testid=admin-roles-message]"));
    }

    [Fact]
    public void AD9_a_role_given_to_someone_meanwhile_says_who_holds_it()
    {
        var page = Page();
        Meanwhile(r => { if (r.Id == "rep") r.MemberCount = 2; return r; });
        Admin.RoleAnswer = r => r.Action == RoleAdminActions.Delete ? new RoleAdminResponse { Ok = false, Message = "Remove it from 2 users first." } : null;

        Press(page, "rep", "delete");

        page.WaitForAssertion(() => Assert.StartsWith("Reporting is held by 2 users.", page.Find("[data-testid=admin-roles-message]").TextContent));
    }

    /// <summary>A list that is read again keeps the row's element, so the focus stays with its role; with the row gone it goes to
    /// the list itself, not to the button of the next role, and not to Add role, which the rest of the same key press opened.</summary>
    [Fact]
    public void AD12_the_focus_goes_to_the_list_when_the_row_is_gone_and_to_the_same_role_when_it_moved()
    {
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        Admin.Roles = Admin.Roles.Append(new RoleDto { Id = "ops", Name = "Ops", Permissions = new[] { TeamPermissions.RunRead }, RowVersion = 1 }).ToArray();
        var page = Page();

        Press(page, "ops", "edit");
        page.Find("[data-testid=admin-role-name]").Input("Zulu");
        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForAssertion(() => Assert.Equal("[data-testid='admin-role-ops'] button", ui.VerifyInvoke("focusIfLost").Arguments[1]));

        Press(page, "rep", "delete");
        page.WaitForAssertion(() => Assert.Equal("[data-testid='admin-roles']", ui.VerifyInvoke("focusIfLost", 2)[1].Arguments[1]));
        var list = page.Find("[data-testid=admin-roles]");
        Assert.Equal("-1", list.GetAttribute("tabindex"));
        Assert.Equal("admin-title", list.GetAttribute("aria-labelledby"));   // what is read out when it takes the focus
        Assert.Matches("<tr[^>]*@key=\"r\\.Id\"", File.ReadAllText(Path.Combine(AkmlSql.Web.Tests.Shell.IconSpriteCoverageTests.RepoRoot(), "src/AkmlSql.Web/Pages/Admin/AdminRoles.razor")));
    }

    [Fact]
    public void AD12_a_second_press_on_Delete_asks_once()
    {
        var dialogs = new DialogService();
        Ctx.Services.AddSingleton<IDialogService>(dialogs);
        var page = Page();

        Press(page, "rep", "delete");
        Press(page, "rep", "delete");
        dialogs.Complete(dialogs.Current!, false);

        Assert.Null(dialogs.Current);
        page.WaitForAssertion(() => Assert.Null(page.Find("[data-testid=admin-role-rep] [data-testid=admin-role-delete]").GetAttribute("aria-disabled")));
        Press(page, "rep", "delete");   // and after the answer it asks again
        page.WaitForAssertion(() => Assert.NotNull(dialogs.Current));
    }

    [Fact]
    public void The_question_about_a_role_goes_with_the_page_and_with_the_permission()
    {
        var dialogs = new DialogService();
        Ctx.Services.AddSingleton<IDialogService>(dialogs);
        var page = Page();
        Press(page, "rep", "delete");
        Assert.NotNull(dialogs.Current);

        Team.As("khamis", TeamPermissions.UsersManage);
        Team.RaiseChanged();

        page.WaitForAssertion(() => Assert.Null(dialogs.Current));
        Assert.DoesNotContain(Admin.RoleRequests, r => r.Action == RoleAdminActions.Delete);
    }

    [Fact]
    public void AD32_a_deleted_role_is_confirmed()
    {
        var page = Page();

        Press(page, "rep", "delete");

        page.WaitForAssertion(() => Assert.Contains(Notes.Sent, n => n.Text == "Deleted the role Reporting." && n.Kind == NotificationKind.Success));
    }

    [Fact]
    public void AD33_a_second_press_on_Copy_makes_no_second_role()
    {
        var page = Page();
        Admin.Gate = new TaskCompletionSource();
        Press(page, "rep", "copy");
        Assert.Equal("true", page.Find("[data-testid=admin-role-rep] [data-testid=admin-role-copy]").GetAttribute("aria-disabled"));
        Press(page, "rep", "copy");

        Admin.Gate.SetResult();

        page.WaitForElement("[data-testid=admin-role-editor]");
        Press(page, "rep", "copy");   // the repeats of a held Enter come before the dialog has the focus
        Assert.Single(Admin.RoleRequests);
        Assert.Equal("Copy of Reporting", page.Find("[data-testid=admin-role-name]").GetAttribute("value"));
    }

    /// <summary>A copy that is ready while another role is open does not take its place in the dialog.</summary>
    [Fact]
    public void AD33_a_copy_ready_while_another_role_is_open_leaves_the_dialog_alone()
    {
        var page = Page();
        Admin.Gate = new TaskCompletionSource();
        Press(page, BuiltInRoles.Analyst, "copy");
        Press(page, "rep", "edit");

        Admin.Gate.SetResult();

        page.WaitForAssertion(() => Assert.Contains(Notes.Sent, n => n.Text == "Made the role Copy of Analyst."));
        Assert.Contains("Edit Reporting", page.Find("#role-editor-title").TextContent);
        Assert.Equal("Reporting", page.Find("[data-testid=admin-role-name]").GetAttribute("value"));
    }

    [Fact]
    public async Task AD33_a_copy_ready_after_the_page_was_left_is_announced()
    {
        var page = Page();
        Admin.Gate = new TaskCompletionSource();
        Press(page, "rep", "copy");
        await Ctx.DisposeComponentsAsync();

        Admin.Gate.SetResult();

        for (var i = 0; i < 100 && Notes.Sent.Count == 0; i++) await Task.Delay(20);
        Assert.Equal("Made the role Copy of Reporting.", Assert.Single(Notes.Sent).Text);
    }

    /// <summary>A message above the list moved the rows between the two clicks of a double click, and the second one hit another role.</summary>
    [Fact]
    public void AD33_a_message_never_stands_above_the_rows()
    {
        Meanwhile(r => { if (r.Id == "rep") r.MemberCount = 1; return r; });
        var page = Page();

        Press(page, "rep", "delete");
        page.WaitForElement("[data-testid=admin-roles-message]");

        Assert.True(page.Markup.IndexOf("admin-roles-message\"", StringComparison.Ordinal) > page.Markup.IndexOf("</table>", StringComparison.Ordinal));
    }

    [Fact]
    public void AD30_what_the_rows_offer_follows_ones_own_permissions()
    {
        Team.As("rob", TeamPermissions.RolesManage, TeamPermissions.RunRead, TeamPermissions.AiUse);
        var page = Page();
        Assert.NotEmpty(page.FindAll($"[data-testid=admin-role-{BuiltInRoles.Analyst}] [data-testid=admin-role-copy]"));

        Team.As("rob", TeamPermissions.RolesManage, TeamPermissions.RunRead);
        Team.RaiseChanged();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll($"[data-testid=admin-role-{BuiltInRoles.Analyst}] [data-testid=admin-role-copy]")));
    }

    [Fact]
    public void AD29_the_editor_says_whom_Manage_users_reaches()
    {
        var page = Page();
        page.Find("[data-testid=admin-role-add]").Click();

        var box = page.Find($"[data-testid='admin-role-permission-{TeamPermissions.UsersManage}']");
        var hint = page.Find($"[id='{box.GetAttribute("aria-describedby")}']");
        Assert.Contains("whose permissions they have too", hint.TextContent);
        // RT-11: ticked alone, it changes nothing in the grid.
        Assert.Equal("Needs Run data-change statements too.", page.Find($"[data-testid='admin-role-reach-{TeamPermissions.GridEdit}']").TextContent);

        page.Find("[data-testid=admin-role-cancel]").Click();
        Press(page, BuiltInRoles.Administrator, "view");
        Assert.DoesNotContain("whose permissions they have too", page.Find("[data-testid=admin-role-editor]").TextContent);
    }

    // AD-30: the person holds "rep" and nothing else, or another role beside it.
    private IRenderedComponent<AdminRoles> OwnRole(params string[] alsoHolds)
    {
        Meanwhile(r => { if (r.Id == "rep") { r.Permissions = new[] { TeamPermissions.RolesManage, TeamPermissions.RunRead }; r.MemberCount = 1; } return r; });
        Team.As("rob", TeamPermissions.RolesManage, TeamPermissions.RunRead, TeamPermissions.AiUse);
        Team.Account!.RoleIds = alsoHolds.Prepend("rep").ToArray();
        var page = Page();
        Press(page, "rep", "edit");
        return page;
    }

    private static void Untick(IRenderedComponent<AdminRoles> page, string permission) =>
        page.Find($"[data-testid='admin-role-permission-{permission}']").Change(false);

    [Fact]
    public void AD30_taking_a_permission_away_from_oneself_asks_first()
    {
        var answers = new Queue<bool>(new[] { false, true });
        Dialogs.ConfirmAnswer = _ => answers.Dequeue();
        var page = OwnRole();
        Untick(page, TeamPermissions.RolesManage);

        page.Find("[data-testid=admin-role-save]").Click();

        var asked = Assert.Single(Dialogs.Confirms);
        Assert.Equal("admin-role-own", asked.DialogId);
        Assert.True(asked.Destructive);
        Assert.Equal(new[] { "Manage roles" }, asked.Details);
        Assert.Contains("this page", asked.Message);
        Assert.Empty(Admin.RoleRequests);
        Assert.Null(page.Find("[data-testid=admin-role-save]").GetAttribute("aria-disabled"));

        page.Find("[data-testid=admin-role-save]").Click();
        page.WaitForAssertion(() => Assert.Single(Admin.RoleRequests));
    }

    [Theory]
    [InlineData(TeamPermissions.RunRead, BuiltInRoles.Analyst, false)]   // Analyst has it too
    [InlineData(TeamPermissions.RunRead, null, true)]                    // it can't be given back by someone who does not have it
    [InlineData(null, null, false)]                                     // nothing taken away
    public void AD30_only_what_the_person_really_loses_is_asked_about(string? unticked, string? also, bool asks)
    {
        var page = OwnRole(also == null ? Array.Empty<string>() : new[] { also });
        if (unticked != null) Untick(page, unticked);

        page.Find("[data-testid=admin-role-save]").Click();

        page.WaitForAssertion(() => Assert.Single(Admin.RoleRequests));
        Assert.Equal(asks ? 1 : 0, Dialogs.Confirms.Count);
        if (asks) Assert.DoesNotContain("this page", Dialogs.Confirms[0].Message);
    }

    [Fact]
    public void AD30_the_question_goes_when_the_editor_goes()
    {
        var dialogs = new DialogService();
        Ctx.Services.AddSingleton<IDialogService>(dialogs);
        var page = OwnRole();
        Untick(page, TeamPermissions.RolesManage);
        page.Find("[data-testid=admin-role-save]").Click();
        Assert.Equal("admin-role-own", dialogs.Current?.Confirm?.DialogId);

        Team.As("rob", TeamPermissions.RunRead);   // someone else took the permission away
        Team.RaiseChanged();

        page.WaitForAssertion(() => Assert.Null(dialogs.Current));
        Assert.Empty(page.FindAll("[data-testid=admin-role-editor]"));
        Assert.Empty(Admin.RoleRequests);
    }

    /// <summary>CC-6: a colleague changed this same role since it was opened. The engine refuses the save by its version, so there is
    /// nothing to ask: what the question listed was not what would have been lost.</summary>
    [Fact]
    public void CC6_a_role_that_a_colleague_changed_is_refused_without_a_question()
    {
        var page = OwnRole();
        Meanwhile(r => { if (r.Id == "rep") { r.Permissions = new[] { TeamPermissions.RolesManage, TeamPermissions.AiUse }; r.RowVersion++; } return r; });
        Admin.RoleAnswer = OnlyTheStoredVersion;
        Untick(page, TeamPermissions.RolesManage);

        page.Find("[data-testid=admin-role-save]").Click();

        page.WaitForAssertion(() => Assert.Contains("Someone else changed this role.", page.Find("[data-testid=admin-role-problems]").TextContent));
        Assert.Empty(Dialogs.Confirms);
        Assert.Equal(new[] { TeamPermissions.RolesManage, TeamPermissions.AiUse }, Admin.Roles.Single(r => r.Id == "rep").Permissions);
    }

    /// <summary>CC-6: the colleague takes the person's other role while the question is open. What is lost has grown, so it is asked again.</summary>
    [Fact]
    public void CC6_what_a_colleague_changed_while_the_question_was_open_is_asked_about_too()
    {
        Admin.Roles = Admin.Roles.Append(new RoleDto { Id = "ops", Name = "Ops", Permissions = new[] { TeamPermissions.RunRead }, RowVersion = 1, MemberCount = 1 }).ToArray();
        var page = OwnRole("ops");
        Untick(page, TeamPermissions.RolesManage);
        Untick(page, TeamPermissions.RunRead);
        Dialogs.ConfirmAnswer = _ =>
        {
            Meanwhile(r => { if (r.Id == "ops") r.Permissions = Array.Empty<string>(); return r; });
            return Dialogs.Confirms.Count < 2;
        };

        page.Find("[data-testid=admin-role-save]").Click();

        page.WaitForAssertion(() => Assert.Equal(2, Dialogs.Confirms.Count));
        Assert.Equal(new[] { "Manage roles" }, Dialogs.Confirms[0].Details);
        Assert.Equal(new[] { "Manage roles", "Run read statements" }, Dialogs.Confirms[1].Details!.Order());
        Assert.Contains("changed", Dialogs.Confirms[1].Message);
        Assert.Empty(Admin.RoleRequests);
    }

    /// <summary>The list on screen may be older than a colleague's change to another role of the person: that role was still taken to
    /// give the permission, no question came and the person was shut out.</summary>
    [Fact]
    public void AD30_the_other_roles_are_read_again_before_it_is_decided_what_is_lost()
    {
        Admin.Roles = Admin.Roles.Append(new RoleDto { Id = "ops", Name = "Ops", Permissions = new[] { TeamPermissions.RolesManage }, RowVersion = 1, MemberCount = 1 }).ToArray();
        Dialogs.ConfirmAnswer = _ => false;
        var page = OwnRole("ops");
        Meanwhile(r => { if (r.Id == "ops") r.Permissions = Array.Empty<string>(); return r; });
        Untick(page, TeamPermissions.RolesManage);

        page.Find("[data-testid=admin-role-save]").Click();

        Assert.Equal(new[] { "Manage roles" }, Assert.Single(Dialogs.Confirms).Details);
        Assert.Empty(Admin.RoleRequests);
    }

    /// <summary>The same when the other role was taken from the account while the editor was open.</summary>
    [Fact]
    public void AD30_ones_own_roles_are_the_ones_held_now()
    {
        Admin.Roles = Admin.Roles.Append(new RoleDto { Id = "ops", Name = "Ops", Permissions = new[] { TeamPermissions.RolesManage }, RowVersion = 1, MemberCount = 1 }).ToArray();
        Dialogs.ConfirmAnswer = _ => false;
        var page = OwnRole("ops");
        Team.As("rob", TeamPermissions.RolesManage, TeamPermissions.RunRead);
        Team.Account!.RoleIds = new[] { "rep" };
        Team.RaiseChanged();
        Untick(page, TeamPermissions.RolesManage);

        page.Find("[data-testid=admin-role-save]").Click();

        Assert.Single(Dialogs.Confirms);
        Assert.Empty(Admin.RoleRequests);
    }

    [Fact]
    public void AD30_without_the_other_roles_nothing_is_saved()
    {
        var page = OwnRole();
        Untick(page, TeamPermissions.RolesManage);
        Admin.Unreachable = "Can't reach the AKML server.";

        page.Find("[data-testid=admin-role-save]").Click();

        Assert.Contains("Can't reach the AKML server.", page.Find("[data-testid=admin-role-problems]").TextContent);
        Assert.Empty(Dialogs.Confirms);
        Assert.Empty(Admin.RoleRequests);
        Assert.Null(page.Find("[data-testid=admin-role-save]").GetAttribute("aria-disabled"));
    }

    /// <summary>The second click of a double click comes while the roles are read. (That it stays on Save, and does not take the focus
    /// to the panel, is the shared rule of shell.css: ControlLegibilityTests.)</summary>
    [Fact]
    public void AD30_a_running_save_asks_once()
    {
        var page = OwnRole();
        Untick(page, TeamPermissions.RolesManage);
        Admin.Gate = new TaskCompletionSource();
        page.Find("[data-testid=admin-role-save]").Click();
        page.Find("[data-testid=admin-role-save]").Click();

        Assert.Equal("true", page.Find("[data-testid=admin-role-save]").GetAttribute("aria-disabled"));
        Admin.Gate.SetResult();
        page.WaitForAssertion(() => Assert.Single(Dialogs.Confirms));
    }

    /// <summary>The session ended while the roles were read: no question over the sign-in page.</summary>
    [Fact]
    public async Task AD30_no_question_comes_after_the_editor_is_gone()
    {
        var page = OwnRole();
        Untick(page, TeamPermissions.RolesManage);
        Admin.Gate = new TaskCompletionSource();
        page.Find("[data-testid=admin-role-save]").Click();
        await Ctx.DisposeComponentsAsync();

        Admin.Gate.SetResult();
        await Task.Delay(100);

        Assert.Empty(Dialogs.Confirms);
        Assert.Empty(Admin.RoleRequests);
    }

    /// <summary>The notice of a change to one's own roles: the rows show what a colleague made of them.</summary>
    [Fact]
    public void AD30_the_list_is_read_again_when_ones_own_roles_change()
    {
        var page = Page();
        Meanwhile(r => { if (r.Id == "rep") r.Name = "Reporting (night)"; return r; });
        Team.RaiseChanged();   // nothing about the account: the link, say
        Assert.DoesNotContain("night", page.Find("[data-testid=admin-role-rep]").TextContent);

        Team.As("khamis", TeamPermissions.All.ToArray());
        Team.RaiseChanged();

        page.WaitForAssertion(() => Assert.Contains("Reporting (night)", page.Find("[data-testid=admin-role-rep]").TextContent));
    }

    /// <summary>A copy or a question that is ready after the permission was taken away does not open over the refusal.</summary>
    [Theory]
    [InlineData("copy")]
    [InlineData("delete")]
    public async Task Nothing_opens_over_the_refusal_of_the_page(string button)
    {
        Meanwhile(r => { if (r.Id == "rep") r.MemberCount = 1; return r; });
        var page = Page();
        Meanwhile(r => { if (r.Id == "rep") r.MemberCount = 0; return r; });
        var gate = Admin.Gate = new TaskCompletionSource();
        Press(page, "rep", button);
        Team.As("khamis", TeamPermissions.UsersManage);
        Team.RaiseChanged();
        page.WaitForElement("[data-testid=admin-not-available]");

        Admin.Gate = null;
        await page.InvokeAsync(() => gate.SetResult());
        await Task.Delay(100);

        Assert.Empty(page.FindAll("[data-testid=admin-role-editor]"));
        Assert.Empty(Dialogs.Confirms);
        Assert.DoesNotContain(Admin.RoleRequests, r => r.Action == RoleAdminActions.Delete);
    }

    /// <summary>The second click of a double click, and an Enter that stays down, repeated the refusal: up to 19 messages.</summary>
    [Theory]
    [InlineData("copy")]
    [InlineData("delete")]
    public void AD33_a_double_click_or_a_held_Enter_is_refused_once(string button)
    {
        Meanwhile(r => { if (r.Id == "rep") r.MemberCount = 1; return r; });
        Admin.RoleAnswer = _ => new RoleAdminResponse { Ok = false, Message = "No." };
        var page = Page();
        void Click(long detail) => page.Find($"[data-testid=admin-role-rep] [data-testid=admin-role-{button}]").Click(new MouseEventArgs { Detail = detail });
        void Enter(bool repeat)
        {
            page.Find($"[data-testid=admin-role-rep] [data-testid=admin-role-{button}]").KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = repeat });
            Click(0);
        }

        Click(1);
        Click(2);
        Assert.Single(Notes.Sent);

        Enter(false);
        Enter(true);
        Enter(true);
        Assert.Equal(2, Notes.Sent.Count);
        Assert.All(Notes.Staying, n => Assert.Equal(NotificationKind.Error, n.Kind));
        Assert.Equal(2, Notes.Staying.Count);   // asked to stay: the same words again take the place of the first
    }
}
