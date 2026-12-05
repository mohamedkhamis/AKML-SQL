using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using Bunit;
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
        Ctx.Services.AddSingleton<AkmlSql.Web.Services.INotificationService>(new FakeNotificationService());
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
        var administration = editor.QuerySelector("[data-testid=admin-role-group-administration]")!;
        var work = editor.QuerySelector("[data-testid=admin-role-group-work]")!;
        Assert.Equal("Administration", administration.QuerySelector("legend")!.TextContent);
        Assert.Equal(6, administration.QuerySelectorAll("input[type=checkbox]").Length);
        Assert.Equal(9, work.QuerySelectorAll("input[type=checkbox]").Length);
        Assert.Contains("Review the audit log, history and private saved queries", administration.TextContent);
        Assert.Contains("Edit data in the results grid", work.TextContent);
        Assert.True(editor.QuerySelector($"[data-testid='admin-role-permission-{TeamPermissions.RunRead}']")!.HasAttribute("checked"));
        Assert.All(editor.QuerySelectorAll("input"), i => Assert.True(i.HasAttribute("disabled")));
        Assert.Null(editor.QuerySelector("[data-testid=admin-role-save]"));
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
            ? new RoleAdminResponse { Ok = false, Conflict = true, Problems = new[] { "Someone else changed this role. Reload it and try again." } }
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

        Assert.Contains("Administrator Built in", page.Find($"[data-testid=admin-role-{BuiltInRoles.Administrator}]").TextContent);
        var delete = page.Find("[data-testid=admin-role-rep] [data-testid=admin-role-delete]");
        Assert.Contains("akml-admin-row-actions", delete.ParentElement!.ClassList);
        Assert.Contains("akml-btn--destructive", delete.ClassList);
    }
}
