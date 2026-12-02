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
/// Spec 048 live QA 2026-12-02 (QA-02): every Administration dialog behaves like Add user — on open it stashes the opener,
/// traps Tab and moves focus to its first field (Cancel for a delete); Escape closes it; closing hands focus back. The
/// browser half (real focus, both Tab directions) is in the E2E suite; this checks each dialog asks for it.
/// </summary>
public sealed class AdminDialogFocusTests : AdminPageTestBase
{
    public AdminDialogFocusTests()
    {
        Ctx.Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.Users.Add(new UserDto { Id = "owner", Username = "khamis", DisplayName = "Mohamed Khamis", RoleIds = new[] { BuiltInRoles.Administrator }, IsOwner = true, Status = UserStatuses.Active });
        Admin.Users.Add(new UserDto { Id = "u2", Username = "dana", DisplayName = "Dana", RoleIds = new[] { BuiltInRoles.Developer }, Status = UserStatuses.Active });
        Admin.SharedConnections.Add(new SharedConnectionDto
        {
            Id = "c1", Name = "Sales", Kind = ConnectionKinds.SqlServer, Server = "sql01", DefaultDatabase = "Sales",
            AuthMode = SharedConnectionAuthModes.Sql, Login = "reporting", HasPassword = true, RowVersion = 1,
        });
    }

    public static TheoryData<Type, string, string, string> Dialogs => new()
    {
        // page, opener, dialog, the field focused on open
        { typeof(AdminRoles), "[data-testid=admin-role-add]", "admin-role-editor", "[data-testid=admin-role-name]:not([disabled])" },
        { typeof(AdminRoles), "[data-testid=admin-role-view]", "admin-role-editor", "[data-testid=admin-role-name]:not([disabled])" },
        { typeof(AdminConnections), "[data-testid=admin-connection-add]", "admin-connection-editor", "[data-testid=admin-connection-name]" },
        { typeof(AdminConnections), "[data-testid=admin-connection-edit]", "admin-connection-editor", "[data-testid=admin-connection-name]" },
        { typeof(AdminConnections), "[data-testid=admin-connection-access]", "admin-connection-grants", "[data-testid=admin-connection-grant-principal]" },
        { typeof(AdminUsers), "[data-testid=admin-user-add]", "admin-user-editor", "[data-testid=admin-user-username]" },
        { typeof(AdminUsers), "[data-testid=admin-user-delete-u2]", "admin-user-delete-dialog", "[data-testid=admin-user-delete-cancel]" },
    };

    [Theory]
    [MemberData(nameof(Dialogs))]
    public void A_dialog_takes_focus_traps_tab_closes_on_escape_and_hands_focus_back(Type page, string opener, string dialog, string focus)
    {
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        ui.Setup<bool>("stashFocus", _ => true).SetResult(true);
        var cut = Ctx.Render(builder => { builder.OpenComponent(0, page); builder.CloseComponent(); });
        cut.WaitForElement(opener).Click();
        var panel = cut.WaitForElement($"[data-testid={dialog}]");

        Assert.Equal("dialog", panel.GetAttribute("role"));
        Assert.Equal("true", panel.GetAttribute("aria-modal"));
        Assert.NotNull(cut.Find($"#{panel.GetAttribute("aria-labelledby")}"));
        cut.WaitForAssertion(() =>
        {
            Assert.Single(ui.Invocations["stashFocus"]);
            Assert.Single(ui.Invocations["trapTab"]);
            Assert.Equal(focus, Assert.Single(ui.Invocations["focusFirst"]).Arguments[1]);
        });

        cut.Find($"[data-testid={dialog}]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll($"[data-testid={dialog}]")));
        cut.WaitForAssertion(() => Assert.Single(ui.Invocations["restoreFocus"]));
    }

    [Fact]
    public void Add_user_is_form_sized()
    {
        var cut = Ctx.Render<AdminUsers>();
        cut.Find("[data-testid=admin-user-add]").Click();

        var panel = cut.Find("[data-testid=admin-user-editor]");
        Assert.Contains("akml-user-editor", panel.ClassList);
        // The panel is not also the dialog body (whose flex-grow spread it across the window); its fields are inside one.
        Assert.DoesNotContain("akml-dialog-body", panel.ClassList);
        Assert.NotNull(panel.QuerySelector(".akml-dialog-body [data-testid=admin-user-username]"));
        Assert.NotNull(panel.QuerySelector(".akml-dialog-footer [data-testid=admin-user-save]"));
    }

    [Fact]
    public void Every_table_row_names_its_columns_for_the_narrow_layout()
    {
        var cut = Ctx.Render<AdminUsers>();

        var table = cut.Find("[data-testid=admin-users]");
        Assert.Contains("akml-table--stack", table.ClassList);
        var row = cut.Find("[data-testid=admin-user-u2]");
        var cells = row.QuerySelectorAll("td");
        Assert.All(cells.Take(cells.Length - 1), td => Assert.False(string.IsNullOrEmpty(td.GetAttribute("data-label"))));
        Assert.Contains("akml-table-actions", cells.Last().ClassList);
        Assert.NotNull(cells.Last().QuerySelector("[data-testid=admin-user-edit-u2]"));
    }
}
