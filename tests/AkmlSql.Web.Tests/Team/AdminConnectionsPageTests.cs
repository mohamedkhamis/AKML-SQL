using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Shared.Admin;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T119, T130, web-ui.md §10, FR-027–FR-029, research R12): Administration › Connections. The list; the editor whose
/// password box says "Stored. Leave empty to keep it." and sends no password when left empty; Test with the R12 warning when
/// the login can change data; the grants editor, which saves roles and users with their levels. Without connections.manage
/// the page sends nothing.
/// </summary>
public sealed class AdminConnectionsPageTests : AdminPageTestBase
{
    public AdminConnectionsPageTests()
    {
        Ctx.Services.AddSingleton<AkmlSql.Web.Services.INotificationService>(new FakeNotificationService());
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.SharedConnections.Add(new SharedConnectionDto
        {
            Id = "c1", Name = "Sales (prod)", Kind = ConnectionKinds.SqlServer, Server = "sql01", DefaultDatabase = "Sales",
            AllowedDatabases = new[] { "Sales", "SalesArchive" }, AuthMode = SharedConnectionAuthModes.Sql, Login = "reporting",
            HasPassword = true, RowVersion = 2,
        });
        Admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "u-ana", Username = "ana", DisplayName = "Ana" } };
    }

    private IRenderedComponent<AdminConnections> Page()
    {
        var page = Ctx.Render<AdminConnections>();
        page.WaitForElement("[data-testid=admin-connections]");
        return page;
    }

    [Fact]
    public void The_list_shows_each_connection_without_its_password()
    {
        var row = Page().Find("[data-testid=admin-connection-c1]").TextContent;

        Assert.Contains("Sales (prod)", row);
        Assert.Contains("Sales, SalesArchive", row);
        Assert.Contains("reporting · password stored", row);
    }

    [Fact]
    public void Without_connections_manage_the_page_sends_nothing()
    {
        Team.As("ana", TeamPermissions.RunRead);

        var page = Ctx.Render<AdminConnections>();

        Assert.DoesNotContain(Admin.Calls, c => c.StartsWith("SharedConnectionAdmin", StringComparison.Ordinal));
        page.WaitForElement("[data-testid=admin-not-available]");
    }

    [Fact]
    public void An_edit_says_the_password_is_stored_and_sends_none_when_it_is_left_empty()
    {
        var page = Page();
        page.Find("[data-testid=admin-connection-edit]").Click();

        Assert.Equal(ConnectionEditor.StoredPasswordText, page.Find("[data-testid=admin-connection-password]").GetAttribute("placeholder"));
        Assert.Equal(ConnectionEditor.StoredPasswordText, page.Find("[data-testid=admin-connection-password-stored]").TextContent.Trim());
        page.Find("[data-testid=admin-connection-database]").Input("SalesArchive");
        page.Find("form").Submit();

        page.WaitForAssertion(() => Assert.Contains(Admin.ConnectionRequests, r => r.Action == SharedConnectionAdminActions.Update));
        var update = Admin.ConnectionRequests.Single(r => r.Action == SharedConnectionAdminActions.Update);
        Assert.Null(update.NewPassword);
        Assert.Equal(("c1", "SalesArchive", 2), (update.ConnectionId, update.Connection!.DefaultDatabase, update.Connection.RowVersion));
    }

    [Fact]
    public void A_new_connection_sends_its_password_once_and_opens_who_can_use_it()
    {
        var page = Page();
        page.Find("[data-testid=admin-connection-add]").Click();
        page.Find("[data-testid=admin-connection-name]").Input("Warehouse");
        page.Find("[data-testid=admin-connection-server]").Input("pg01");
        page.Find("[data-testid=admin-connection-kind]").Change(ConnectionKinds.PostgreSql);
        page.Find("[data-testid=admin-connection-database]").Input("dw");
        page.Find("[data-testid=admin-connection-login]").Input("dw_reader");
        page.Find("[data-testid=admin-connection-password]").Input("Warehouse-Pass-1");
        page.Find("form").Submit();

        page.WaitForElement("[data-testid=admin-connection-grants]");
        var create = Admin.ConnectionRequests.Single(r => r.Action == SharedConnectionAdminActions.Create);
        Assert.Equal("Warehouse-Pass-1", create.NewPassword);
        Assert.Equal((ConnectionKinds.PostgreSql, "pg01", SharedConnectionAuthModes.Sql), (create.Connection!.Kind, create.Connection.Server, create.Connection.AuthMode));
    }

    [Fact]
    public void The_engine_account_is_a_choice_of_its_own_and_hides_the_login()
    {
        var page = Page();
        page.Find("[data-testid=admin-connection-add]").Click();

        page.Find("[data-testid=admin-connection-auth-engine]").Change(true);

        Assert.Empty(page.FindAll("[data-testid=admin-connection-password]"));
        Assert.Empty(page.FindAll("[data-testid=admin-connection-login]"));
        page.Find("[data-testid=admin-connection-engine-hint]");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Test_shows_the_result_and_warns_when_the_login_can_change_data(bool canWrite)
    {
        Admin.TestAnswer = new ConnectionTestDto { Ok = true, Message = "SQL Server 16.0", LoginCanWrite = canWrite };
        var page = Page();
        page.Find("[data-testid=admin-connection-edit]").Click();

        page.Find("[data-testid=admin-connection-test]").Click();

        page.WaitForAssertion(() => Assert.Contains("Connection test succeeded", page.Find("[data-testid=admin-connection-test-result]").TextContent));
        Assert.Equal(canWrite ? 1 : 0, page.FindAll("[data-testid=admin-connection-canwrite]").Count);
        var test = Admin.ConnectionRequests.Single(r => r.Action == SharedConnectionAdminActions.Test);
        Assert.Null(test.NewPassword);   // the stored password is used; the browser never has it
    }

    [Theory]
    [InlineData(true, LoginWriteScopes.Database, "admin-connection-canwrite", "This login can change data in Sales.")]
    [InlineData(true, LoginWriteScopes.Objects, "admin-connection-canwrite", "This login can change data in some tables or views of Sales")]
    [InlineData(false, null, "admin-connection-readonly-login", "This login has no permission to insert, update, delete or alter in Sales.")]
    [InlineData(null, null, "admin-connection-canwrite-unknown", "Couldn't tell whether this login can change data in Sales.")]
    public void Test_says_what_it_found_about_the_login_including_object_grants_and_unknown(bool? canWrite, string? scope, string testId, string text)
    {
        // Live QA 2026-12-02 (QA-05): a login writing to one table read as "can't write"; and an unknown answer said nothing.
        Admin.TestAnswer = new ConnectionTestDto { Ok = true, Message = "SQL Server 16.0", LoginCanWrite = canWrite, LoginWriteScope = scope };
        var page = Page();
        page.Find("[data-testid=admin-connection-edit]").Click();

        page.Find("[data-testid=admin-connection-test]").Click();

        page.WaitForAssertion(() => Assert.Contains(text, page.Find($"[data-testid={testId}]").TextContent));
        var notes = new[] { "admin-connection-canwrite", "admin-connection-readonly-login", "admin-connection-canwrite-unknown" };
        Assert.All(notes.Where(n => n != testId), n => Assert.Empty(page.FindAll($"[data-testid={n}]")));
    }

    [Fact]
    public void A_postgresql_test_says_how_read_only_sessions_are_kept()
    {
        Admin.TestAnswer = new ConnectionTestDto { Ok = true, Message = "PostgreSQL 18.0", LoginCanWrite = null };
        var page = Page();
        page.Find("[data-testid=admin-connection-add]").Click();
        page.Find("[data-testid=admin-connection-kind]").Change(ConnectionKinds.PostgreSql);
        page.Find("[data-testid=admin-connection-server]").Input("pg01");
        page.Find("[data-testid=admin-connection-login]").Input("dw_reader");
        page.Find("[data-testid=admin-connection-password]").Input("Warehouse-Pass-1");

        page.Find("[data-testid=admin-connection-test]").Click();

        page.WaitForAssertion(() => Assert.Contains("open read only", page.Find("[data-testid=admin-connection-canwrite-unknown]").TextContent));
    }

    [Fact]
    public void The_grants_editor_saves_roles_and_users_with_their_levels()
    {
        Admin.SharedGrants["c1"] = new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Level = GrantLevels.Read } };
        var page = Page();
        page.Find("[data-testid=admin-connection-access]").Click();
        page.WaitForElement("[data-testid=admin-connection-grant-role-analyst]");

        page.Find("[data-testid=admin-connection-grant-principal]").Change("user:u-ana");
        page.Find("[data-testid=admin-connection-grant-add]").Click();
        page.FindAll("[data-testid=admin-connection-grant-level]")[1].Change(GrantLevels.ReadWrite);
        page.Find("[data-testid=admin-connection-grants-save]").Click();

        page.WaitForAssertion(() => Assert.Contains(Admin.ConnectionRequests, r => r.Action == SharedConnectionAdminActions.SetGrants));
        var grants = Admin.ConnectionRequests.Single(r => r.Action == SharedConnectionAdminActions.SetGrants).Grants;
        Assert.Equal(new[] { ("role", BuiltInRoles.Analyst, GrantLevels.Read), ("user", "u-ana", GrantLevels.ReadWrite) },
            grants.Select(g => (g.PrincipalType, g.PrincipalId, g.Level)).ToArray());
    }

    [Fact]
    public void Deleting_a_connection_asks_first()
    {
        Dialogs.ConfirmAnswer = _ => true;
        var page = Page();

        page.Find("[data-testid=admin-connection-delete]").Click();

        page.WaitForAssertion(() => Assert.Contains(Admin.ConnectionRequests, r => r.Action == SharedConnectionAdminActions.Delete));
        Assert.Contains("Everyone using it is disconnected now", Assert.Single(Dialogs.Confirms).Message);
    }

    // UI review 2026-12-03, TA4 / TV15 item 4: the actions cell was itself a flex box, and the row Delete was the solid
    // confirm style the stylesheet keeps for confirmation buttons.
    [Fact]
    public void The_row_buttons_sit_in_a_box_and_delete_is_the_quiet_destructive_style()
    {
        var delete = Page().Find("[data-testid=admin-connection-c1] [data-testid=admin-connection-delete]");

        Assert.Contains("akml-admin-row-actions", delete.ParentElement!.ClassList);
        Assert.Contains("akml-btn--destructive", delete.ClassList);
        Assert.DoesNotContain("akml-btn--danger", delete.ClassList);
    }
}
