using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Admin;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Review 2026-12-03 (TA2, TV1, TM2; TV13, R52; TV14) — the shape of the Team dialogs, which the shell's stylesheet relies on:
/// <list type="bullet">
/// <item><c>.akml-dialog</c> is the panel and <c>.akml-dialog-body</c> its scrolling part. Both classes on one element made
/// the panel a growing flex item of the scrim, so Add user, Edit user and the first-sign-in notice were as wide as the window.</item>
/// <item>The footer is a sibling of the scrolling body, never inside it, so Test, Cancel and Save stay in view while the
/// fields scroll (a 720 px high window). The submit button stays inside the form.</item>
/// <item>A list of problems is a real list inside an alert: <c>role="alert"</c> on the <c>ul</c> itself takes its list role
/// away (axe: listitem, aria-allowed-role).</item>
/// </list>
/// </summary>
public sealed class TeamDialogLayoutTests : AdminPageTestBase
{
    private readonly DialogAdminClient _admin;

    public TeamDialogLayoutTests()
    {
        _admin = new DialogAdminClient(Admin);
        Ctx.Services.AddSingleton<ITeamAdminClient>(_admin);
        Team.As("khamis", TeamPermissions.All.ToArray());
    }

    private static readonly SharedConnectionDto Sales = new()
    {
        Id = "c1", Name = "Sales", Kind = ConnectionKinds.SqlServer, Server = "sql01", DefaultDatabase = "Sales",
        AuthMode = SharedConnectionAuthModes.Sql, Login = "reporting", HasPassword = true, RowVersion = 2,
    };

    private IRenderedComponent<LegacyImportDialog> RenderLegacy()
    {
        Ctx.Services.AddSingleton<ILegacyImport>(new NoLegacyImport());
        return Ctx.Render<LegacyImportDialog>(p => p.Add(x => x.Offer, new LegacyImportOffer(1, 2, 3, 4)));
    }

    private sealed class NoLegacyImport : ILegacyImport
    {
        public Task<LegacyImportOffer?> PrepareAsync() => Task.FromResult<LegacyImportOffer?>(null);
        public Task<LegacyImportResult> ImportAsync() => Task.FromResult(new LegacyImportResult(0, 0));
        public Task DeclineAsync() => Task.CompletedTask;
    }

    private IElement Dialog(string which) => which switch
    {
        "role" => Ctx.Render<RoleEditor>().Find("[data-testid=admin-role-editor]"),
        "connection" => Ctx.Render<ConnectionEditor>().Find("[data-testid=admin-connection-editor]"),
        "grants" => Ctx.Render<ConnectionGrantsEditor>(p => p.Add(x => x.Connection, Sales)).Find("[data-testid=admin-connection-grants]"),
        "user" => Ctx.Render<UserEditorDialog>(p => p.Add(x => x.Roles, Admin.Roles)).Find("[data-testid=admin-user-editor]"),
        "notice" => Ctx.Render<FirstSignInNotice>().Find("[data-testid=first-signin-notice]"),
        "legacy" => RenderLegacy().Find("[data-testid=legacy-import-dialog]"),
        _ => throw new ArgumentOutOfRangeException(nameof(which)),
    };

    [Theory]
    [InlineData("role")]
    [InlineData("connection")]
    [InlineData("grants")]
    [InlineData("user")]
    [InlineData("notice")]
    [InlineData("legacy")]   // R50: same class pair, and its .akml-dialog-actions had no rule
    public void The_panel_is_a_dialog_with_a_header_a_scrolling_body_and_a_footer_beside_it(string which)
    {
        var dialog = Dialog(which);

        Assert.Contains("akml-dialog", dialog.ClassList);
        Assert.DoesNotContain("akml-dialog-body", dialog.ClassList);   // the pair made the panel as wide as the window
        Assert.Equal("akml-scrim", dialog.ParentElement!.ClassName);
        Assert.Equal("akml-dialog-header", dialog.FirstElementChild!.ClassName);
        var title = dialog.QuerySelector(".akml-dialog-header > h2.akml-dialog-title")!;
        Assert.Equal(dialog.GetAttribute("aria-labelledby"), title.Id);

        var body = Assert.Single(dialog.QuerySelectorAll(".akml-dialog-body"));
        var footer = Assert.Single(dialog.QuerySelectorAll(".akml-dialog-footer"));
        Assert.Null(footer.Closest(".akml-dialog-body"));              // inside the body it scrolls away with the fields
        Assert.Same(body.ParentElement, footer.ParentElement);
        Assert.NotEmpty(footer.QuerySelectorAll("button"));
    }

    [Theory]
    [InlineData("role")]
    [InlineData("connection")]
    [InlineData("user")]
    public void A_form_dialog_keeps_its_fields_and_its_submit_button_in_the_one_form(string which)
    {
        var dialog = Dialog(which);

        // bUnit wraps the elements it returns, so identity is compared through the DOM, not by reference.
        var form = Assert.Single(dialog.QuerySelectorAll("form"));
        Assert.Equal(dialog.GetAttribute("data-testid"), form.ParentElement!.GetAttribute("data-testid"));
        Assert.Single(dialog.QuerySelectorAll(":scope > form > .akml-dialog-body"));
        Assert.Single(dialog.QuerySelectorAll(":scope > form > .akml-dialog-footer button[type=submit]"));
    }

    [Fact]
    public void The_role_editors_problems_are_a_list_inside_an_alert()
    {
        Admin.RoleAnswer = _ => new RoleAdminResponse { Ok = false, Problems = new[] { "Unknown permission: x.", "Unknown permission: y." } };
        var cut = Ctx.Render<RoleEditor>();
        cut.Find("[data-testid=admin-role-name]").Input("Reporting");

        cut.Find("form").Submit();

        AssertProblemList(cut.WaitForElement("[data-testid=admin-role-problems]"), "Unknown permission: x.", "Unknown permission: y.");
    }

    [Fact]
    public void The_connection_editors_problems_are_a_list_inside_an_alert()
    {
        // What belongs to a field stands by it (UI test 2026-12-29, AD-55); the list holds the rest.
        _admin.ConnectionAnswer = _ => new SharedConnectionAdminResponse { Ok = false, Problems = new[] { "Invalid PostgreSQL connection options." } };
        var cut = Ctx.Render<ConnectionEditor>(p => p.Add(x => x.Connection, Sales));

        cut.Find("form").Submit();

        AssertProblemList(cut.WaitForElement("[data-testid=admin-connection-problems]"), "Invalid PostgreSQL connection options.");
    }

    [Fact]
    public void The_user_editors_problems_are_a_list_inside_an_alert()
    {
        Admin.UserAnswer = _ => new UserAdminResponse { Ok = false, Problems = new[] { "One of the roles does not exist." } };
        var cut = Ctx.Render<UserEditorDialog>(p => p.Add(x => x.Roles, Admin.Roles));
        cut.Find("[data-testid=admin-user-username]").Input("dana");
        cut.Find("[data-testid=admin-user-role-developer]").Change(true);

        cut.Find("form").Submit();

        AssertProblemList(cut.WaitForElement("[data-testid=admin-user-problems]"), "One of the roles does not exist.");
    }

    [Fact]
    public void The_connection_grants_problems_are_a_list_inside_an_alert()
    {
        _admin.ConnectionAnswer = r => r.Action == SharedConnectionAdminActions.SetGrants
            ? new SharedConnectionAdminResponse { Ok = false, Problems = new[] { "The connection no longer exists." } } : null;
        var cut = Ctx.Render<ConnectionGrantsEditor>(p => p.Add(x => x.Connection, Sales));

        cut.Find("[data-testid=admin-connection-grants-save]").Click();

        AssertProblemList(cut.WaitForElement("[data-testid=admin-connection-grants-problems]"), "The connection no longer exists.");
    }

    private static void AssertProblemList(IElement problems, params string[] expected)
    {
        Assert.Equal("alert", problems.GetAttribute("role"));
        Assert.Equal("DIV", problems.TagName);
        Assert.Contains("akml-field-error", problems.ClassList);
        var list = Assert.Single(problems.Children);
        Assert.Equal("UL", list.TagName);
        Assert.False(list.HasAttribute("role"));
        Assert.Equal(expected, list.Children.Select(li => { Assert.Equal("LI", li.TagName); return li.TextContent.Trim(); }));
    }
}
