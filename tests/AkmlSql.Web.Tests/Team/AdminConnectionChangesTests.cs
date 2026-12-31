using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Admin;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, Administration › Connections. AD-10: a way on after another administrator changed or deleted the connection.
/// AD-17: the editor says whom a change cuts off. AD-38: a test result belongs to the values that were tested. AD-46: a deletion is
/// confirmed, and the focus does not land on another Delete. AD-55: a wrong field is marked and carries its message.
/// </summary>
public sealed class AdminConnectionChangesTests : AdminPageTestBase
{
    private readonly BunitJSModuleInterop _ui;
    private readonly DialogAdminClient _held;

    public AdminConnectionChangesTests()
    {
        _ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
        _held = new DialogAdminClient(Admin);
        Ctx.Services.AddSingleton<ITeamAdminClient>(_held);
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.SharedConnections.AddRange(new[] { Stored("c1", "Archive"), Stored("c2", "Sales"), Stored("c3", "Warehouse") });
    }

    private static SharedConnectionDto Stored(string id, string name, string server = "sql01", int version = 2) => new()
    {
        Id = id, Name = name, Kind = ConnectionKinds.SqlServer, Server = server, DefaultDatabase = "Sales",
        AuthMode = SharedConnectionAuthModes.Sql, Login = "reporting", HasPassword = true, RowVersion = version,
    };

    private static string T(string testId) => $"[data-testid={testId}]";

    private IRenderedComponent<AdminConnections> Page()
    {
        var page = Ctx.Render<AdminConnections>();
        page.WaitForElement(T("admin-connection-c1"));
        return page;
    }

    private static void Press(IRenderedComponent<AdminConnections> page, string id, string button) =>
        page.Find($"{T("admin-connection-" + id)} {T("admin-connection-" + button)}").Click();

    private static string? Value(IRenderedComponent<AdminConnections> page, string field) =>
        page.Find(T("admin-connection-" + field)).GetAttribute("value");

    private int Sent(string action) => Admin.ConnectionRequests.Count(r => r.Action == action);

    private void ChangedElsewhere(string id, string name, string server) =>
        Admin.SharedConnections[Admin.SharedConnections.FindIndex(c => c.Id == id)] = Stored(id, name, server, version: 3);

    private void DeletedElsewhere(string id)
    {
        Admin.SharedConnections.RemoveAll(c => c.Id == id);
        Admin.DeletedConnections.Add(id);
    }

    // ── VA-4 ─────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_row_and_the_editor_use_the_words_of_the_other_pages()
    {
        var engine = Stored("c4", "Reports");
        (engine.AuthMode, engine.Login, engine.HasPassword) = (SharedConnectionAuthModes.EngineWindows, null, false);
        Admin.SharedConnections.Add(engine);
        var page = Page();

        Assert.Equal("Edit…", page.Find($"{T("admin-connection-c1")} {T("admin-connection-edit")}").TextContent);
        Assert.Equal("Delete…", page.Find($"{T("admin-connection-c1")} {T("admin-connection-delete")}").TextContent);
        Assert.Contains("The AKML server's Windows account", page.Find(T("admin-connection-c4")).TextContent);
        Press(page, "c4", "edit");
        Assert.Contains("The AKML server's Windows account", page.Find(T("admin-connection-auth")).TextContent);
        Assert.DoesNotContain("This server", page.Markup);
    }

    // ── AD-10 ────────────────────────────────────────────────────────────────────────────────────────────

    private IRenderedComponent<AdminConnections> Conflict()
    {
        var page = Page();
        ChangedElsewhere("c2", "Sales", "sql99");
        Press(page, "c2", "edit");
        page.Find(T("admin-connection-name")).Input("Sales (mine)");
        page.Find("form").Submit();
        page.WaitForAssertion(() => Assert.Contains("nothing was saved", page.Find(T("admin-connection-problems")).TextContent));
        return page;
    }

    [Fact]
    public void After_a_conflict_the_current_version_can_be_loaded_and_changed()
    {
        var page = Conflict();
        Assert.Equal("Sales (mine)", Value(page, "name"));   // what was typed stays until the user says so

        page.Find(T("admin-connection-reload")).Click();

        page.WaitForAssertion(() => Assert.Equal("sql99", Value(page, "server")));
        Assert.Equal("Sales", Value(page, "name"));
        Assert.Empty(page.FindAll(T("admin-connection-problems")));
        Assert.Contains("current version", page.Find(T("admin-connection-reloaded")).TextContent);
        page.Find(T("admin-connection-name")).Input("Sales (mine)");
        page.Find("form").Submit();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-editor"))));
        var stored = Admin.SharedConnections.Single(c => c.Id == "c2");
        Assert.Equal(("Sales (mine)", "sql99"), (stored.Name, stored.Server));
    }

    [Fact]
    public void After_a_conflict_Cancel_and_Edit_open_the_current_values()
    {
        var page = Conflict();

        page.Find(T("admin-connection-cancel")).Click();
        Press(page, "c2", "edit");

        Assert.Equal("sql99", Value(page, "server"));
        page.Find("form").Submit();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-editor"))));
    }

    [Fact]
    public void A_current_version_that_cannot_be_read_says_so_and_keeps_the_way_to_it()
    {
        var page = Conflict();
        Admin.Unreachable = "Can't reach the AKML server.";

        page.Find(T("admin-connection-reload")).Click();

        page.WaitForAssertion(() => Assert.Contains("Can't reach the AKML server.", page.Find(T("admin-connection-problems")).TextContent));
        Assert.Equal("Sales (mine)", Value(page, "name"));
        page.Find(T("admin-connection-reload"));
    }

    [Fact]
    public void Saving_a_connection_deleted_elsewhere_closes_the_editor_and_says_so()
    {
        var page = Page();
        Press(page, "c2", "edit");
        DeletedElsewhere("c2");

        page.Find("form").Submit();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-editor"))));
        Assert.Empty(page.FindAll(T("admin-connection-c2")));
        var said = Assert.Single(Notes.Staying).Text;
        Assert.Contains("Sales", said);
        Assert.Contains("deleted", said);
        Assert.Contains("not saved", said);
    }

    [Fact]
    public void Who_can_use_a_connection_deleted_elsewhere_does_not_stay_open()
    {
        var page = Page();
        DeletedElsewhere("c2");

        Press(page, "c2", "access");

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-c2"))));
        Assert.Empty(page.FindAll(T("admin-connection-grants")));
        Assert.Contains("deleted", Assert.Single(Notes.Staying).Text);
    }

    [Fact]
    public void Deleting_a_connection_deleted_elsewhere_takes_its_row_away_and_says_so()
    {
        var page = Page();
        DeletedElsewhere("c2");

        Press(page, "c2", "delete");

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-c2"))));
        Assert.Equal("The connection Sales had already been deleted.", Assert.Single(Notes.Sent).Text);
        Assert.Empty(page.FindAll(T("admin-connections-message")));
    }

    [Fact]
    public void A_saved_connection_can_be_edited_again_also_when_the_list_was_not_read_again()
    {
        var page = Page();
        _held.ConnectionAnswer = r => r.Action == SharedConnectionAdminActions.List ? FakeTeamAdminClient.ConnectionRefused("Can't reach the AKML server.") : null;
        foreach (var name in new[] { "Sales 2", "Sales 3" })
        {
            Press(page, "c2", "edit");
            Type(page, "name", name);
            page.Find("form").Submit();
            page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-editor"))));
        }

        Assert.Equal("Sales 3", Admin.SharedConnections.Single(c => c.Id == "c2").Name);
        page.Find(T("admin-connections-error"));
    }

    [Theory]
    [InlineData("edit", "editor")]
    [InlineData("access", "grants")]
    public void A_dialog_goes_with_the_page_when_the_permission_is_taken_away_and_stays_closed(string button, string dialog)
    {
        var page = Page();
        Press(page, "c2", button);
        page.Find(T("admin-connection-" + dialog));

        Team.As("khamis", TeamPermissions.RunRead);
        Team.RaiseChanged();

        page.WaitForElement(T("admin-not-available"));
        Assert.Empty(page.FindAll("[role=dialog]"));
        var opened = _ui.Invocations["stashFocus"].Count;

        Team.As("khamis", TeamPermissions.All.ToArray());   // given back: the page opens, not the dialog of before
        Team.RaiseChanged();

        page.WaitForElement(T("admin-connection-c2"));
        Assert.Empty(page.FindAll("[role=dialog]"));
        Assert.Equal(opened, _ui.Invocations["stashFocus"].Count);   // and not for a moment either
    }

    [Fact]
    public void Test_on_a_form_that_is_out_of_date_offers_the_current_version()
    {
        var page = Page();
        ChangedElsewhere("c2", "Sales", "sql99");
        Press(page, "c2", "edit");
        _held.ConnectionAnswer = r => r.Action == SharedConnectionAdminActions.Test
            ? FakeTeamAdminClient.ConnectionRefused("Someone else changed this connection. Reload it and try again.", conflict: true) : null;

        page.Find(T("admin-connection-test")).Click();

        page.WaitForAssertion(() => Assert.Contains("was changed after you opened it, so it was not tested", page.Find(T("admin-connection-problems")).TextContent));
        Assert.Empty(page.FindAll(T("admin-connection-test-result")));
        page.Find(T("admin-connection-reload")).Click();
        page.WaitForAssertion(() => Assert.Equal("sql99", Value(page, "server")));
        Assert.Single(page.FindAll(T("admin-connection-reloaded")));

        // Changed once more: the form does not say that it is the current version and that it is not.
        page.Find(T("admin-connection-test")).Click();
        page.WaitForElement(T("admin-connection-reload"));
        Assert.Empty(page.FindAll(T("admin-connection-reloaded")));
    }

    [Fact]
    public void Test_of_a_connection_deleted_elsewhere_closes_the_editor_and_says_so()
    {
        var page = Page();
        Press(page, "c2", "edit");
        DeletedElsewhere("c2");

        page.Find(T("admin-connection-test")).Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-editor"))));
        Assert.Empty(page.FindAll(T("admin-connection-c2")));
        Assert.Contains("deleted", Assert.Single(Notes.Staying).Text);
    }

    /// <summary>It was in the scrolled part, above the Name box that takes the focus, and out of sight in a long form.</summary>
    [Fact]
    public void What_happened_to_the_form_is_said_outside_the_scrolled_part()
    {
        var page = Conflict();

        page.Find(T("admin-connection-reload")).Click();

        Assert.Null(page.WaitForElement(T("admin-connection-reloaded")).Closest(".akml-dialog-body"));
    }

    // ── a new connection ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Its dialog came when the list had been read again, on a slow link in place of another one opened meanwhile.</summary>
    [Fact]
    public void Who_can_use_a_new_connection_opens_with_the_answer_and_replaces_no_other_dialog()
    {
        var page = Page();
        page.Find(T("admin-connection-add")).Click();
        foreach (var (field, value) in new[] { ("name", "Reports"), ("server", "sql01"), ("database", "Sales"), ("login", "reporting"), ("password", "a password") })
            Type(page, field, value);
        var list = new TaskCompletionSource();
        _held.HoldList = list;
        page.Find("form").Submit();

        page.WaitForAssertion(() => Assert.Contains("Reports", page.Find("#conn-grants-title").TextContent));
        Assert.Empty(page.FindAll(T("admin-connection-editor")));
        page.Find(T("admin-connection-grants-cancel")).Click();
        Press(page, "c2", "access");
        _held.HoldList = null;
        list.SetResult();

        page.WaitForAssertion(() => Assert.Equal(2, Sent(SharedConnectionAdminActions.List)));
        page.InvokeAsync(() => { });
        Assert.Contains("Sales", page.Find("#conn-grants-title").TextContent);
    }

    // ── AD-46 ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_deletion_shows_that_it_runs_takes_one_press_and_is_confirmed()
    {
        var page = Page();
        _held.Gate = new TaskCompletionSource();

        Press(page, "c2", "delete");

        page.WaitForAssertion(() => Assert.Contains("Deleting", page.Find($"{T("admin-connection-c2")} {T("admin-connection-delete")}").TextContent));
        Assert.Equal("true", page.Find($"{T("admin-connection-c2")} {T("admin-connection-delete")}").GetAttribute("aria-disabled"));
        Press(page, "c2", "delete");
        Press(page, "c2", "edit");
        Press(page, "c2", "access");
        Assert.Single(Dialogs.Confirms);
        Assert.Empty(page.FindAll("[role=dialog]"));
        Assert.Empty(Notes.Sent);

        _held.Gate.SetResult();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-c2"))));
        page.WaitForAssertion(() => Assert.Equal(("Deleted the connection Sales.", NotificationKind.Success), Assert.Single(Notes.Sent)));
        Assert.Equal(1, Sent(SharedConnectionAdminActions.Delete));
    }

    [Theory]
    [InlineData("c2", "c3")]   // the row that takes its place
    [InlineData("c3", "c2")]   // after the last one, the row before it
    public void After_a_deletion_the_focus_goes_to_the_next_rows_first_button(string deleted, string next)
    {
        var page = Page();

        Press(page, deleted, "delete");

        page.WaitForAssertion(() => Assert.Equal($"[data-testid='admin-connection-{next}'] button", _ui.VerifyInvoke("focusIfLost").Arguments[1]));
        Assert.Equal("admin-connection-edit", page.Find($"{T("admin-connection-" + next)} button").GetAttribute("data-testid"));
    }

    [Fact]
    public void After_the_last_connection_is_deleted_the_focus_goes_to_Add_connection()
    {
        Admin.SharedConnections.RemoveRange(1, 2);
        var page = Page();

        Press(page, "c1", "delete");

        page.WaitForElement(T("admin-connections-empty"));
        page.WaitForAssertion(() => Assert.Equal("[data-testid='admin-connection-add']", _ui.VerifyInvoke("focusIfLost").Arguments[1]));
    }

    [Fact]
    public void A_refused_deletion_keeps_the_row_and_its_reason_stays_on_screen()
    {
        _held.ConnectionAnswer = r => r.Action == SharedConnectionAdminActions.Delete ? FakeTeamAdminClient.ConnectionRefused("Not now.") : null;
        var page = Page();

        Press(page, "c2", "delete");

        page.WaitForAssertion(() => Assert.Contains("Not now.", page.Find(T("admin-connections-message")).TextContent));
        page.Find(T("admin-connection-c2"));
        Assert.Equal(("Not now.", NotificationKind.Error), Assert.Single(Notes.Sent));
    }

    // ── AD-38 ────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, object> TestedFields => new()
    {
        { "server", "sql02" }, { "port", "1444" }, { "database", "Other" }, { "login", "someone" }, { "password", "another password" }, { "trust", true },
    };

    private IRenderedComponent<AdminConnections> Editing(string id = "c2")
    {
        var page = Page();
        Press(page, id, "edit");
        return page;
    }

    private static void Type(IRenderedComponent<AdminConnections> page, string field, object value)
    {
        var box = page.Find(T("admin-connection-" + field));
        if (value is bool) box.Change(value); else box.Input(value);
    }

    [Theory]
    [MemberData(nameof(TestedFields))]
    public void A_test_result_goes_when_something_it_tested_changes(string field, object value)
    {
        var page = Editing();
        page.Find(T("admin-connection-test")).Click();
        page.WaitForElement(T("admin-connection-test-result"));
        page.Find(T("admin-connection-readonly-login"));

        Type(page, "name", "Another name");                    // the name and the list of databases are not part of the test
        Type(page, "allowed", "Sales, Other");
        page.Find(T("admin-connection-test-result"));
        Type(page, field, value);

        Assert.Empty(page.FindAll(T("admin-connection-test-result")));
        Assert.Empty(page.FindAll(T("admin-connection-readonly-login")));
    }

    [Fact]
    public async Task A_running_test_says_so_and_is_dropped_when_the_form_changes()
    {
        var page = Editing();
        _held.Gate = new TaskCompletionSource();
        var first = _held.Gate;

        page.Find(T("admin-connection-test")).Click();

        page.WaitForAssertion(() => Assert.Contains("Testing the connection…", page.Find(T("admin-connection-testing")).TextContent));
        Assert.Equal("true", page.Find(T("admin-connection-test")).GetAttribute("aria-disabled"));
        Type(page, "server", "sql02");
        Type(page, "password", "typed again");
        Assert.Empty(page.FindAll(T("admin-connection-testing")));
        Assert.Null(page.Find(T("admin-connection-test")).GetAttribute("aria-disabled"));

        _held.Gate = null;
        Admin.TestAnswer = new ConnectionTestDto { Ok = false, Message = "The second answer." };
        page.Find(T("admin-connection-test")).Click();
        page.WaitForAssertion(() => Assert.Contains("The second answer.", page.Find(T("admin-connection-test-result")).TextContent));
        await page.InvokeAsync(first.SetResult);   // the first answer, late
        await page.InvokeAsync(() => { });

        Assert.Equal(2, Sent(SharedConnectionAdminActions.Test));
        Assert.Contains("The second answer.", page.Find(T("admin-connection-test-result")).TextContent);
    }

    [Theory]
    [InlineData("name", "Sales 2", true)]        // renamed: the login is still the one that was tested
    [InlineData("database", "Other", false)]
    public void The_warning_about_the_login_is_shown_only_for_what_was_tested(string field, string value, bool shown)
    {
        Admin.TestAnswer = new ConnectionTestDto { Ok = true, Message = "SQL Server 16.0", LoginCanWrite = true };
        Admin.SharedGrants["c2"] = new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Level = GrantLevels.Read } };
        var page = Editing();
        page.Find(T("admin-connection-test")).Click();
        page.WaitForElement(T("admin-connection-test-result"));
        page.Find("form").Submit();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-editor"))));

        Press(page, "c2", "edit");
        Type(page, field, value);
        page.Find("form").Submit();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-editor"))));
        Press(page, "c2", "access");

        page.WaitForElement(T("admin-connection-grant-role-analyst"));
        Assert.Equal(shown ? 1 : 0, page.FindAll(T("admin-connection-grants-canwrite")).Count);
    }

    /// <summary>"Can't reach the AKML server." stayed below "Connection test succeeded".</summary>
    [Fact]
    public void The_next_try_takes_the_message_of_the_last_one_away()
    {
        var page = Editing();
        void Lost()
        {
            Admin.Unreachable = "Can't reach the AKML server.";
            page.Find("form").Submit();
            page.WaitForAssertion(() => Assert.Contains("Can't reach", page.Find(T("admin-connection-problems")).TextContent));
            Admin.Unreachable = null;
        }

        Lost();
        page.Find(T("admin-connection-test")).Click();
        page.WaitForElement(T("admin-connection-test-result"));
        Assert.Empty(page.FindAll(T("admin-connection-problems")));

        Lost();
        Type(page, "name", string.Empty);
        page.Find("form").Submit();
        AssertMarked(page, "name", "1 to 100 characters");
        Assert.Empty(page.FindAll(T("admin-connection-problems")));
    }

    [Fact]
    public void The_way_to_the_current_version_stays_until_it_is_loaded_or_saved()
    {
        var page = Conflict();

        Type(page, "name", string.Empty);
        page.Find("form").Submit();
        Assert.Contains("Load the current version", page.Find(T("admin-connection-problems")).TextContent);
        page.Find(T("admin-connection-test")).Click();
        page.WaitForElement(T("admin-connection-test-result"));

        Assert.Contains("Load the current version", page.Find(T("admin-connection-problems")).TextContent);
        page.Find(T("admin-connection-reload"));
    }

    // ── AD-55 ────────────────────────────────────────────────────────────────────────────────────────────

    private static void AssertMarked(IRenderedComponent<AdminConnections> page, string field, string text)
    {
        var box = page.Find(T("admin-connection-" + field));
        Assert.Equal("true", box.GetAttribute("aria-invalid"));
        var message = page.Find(T($"admin-connection-{field}-error"));
        Assert.Contains(text, message.TextContent);
        Assert.Contains(message.Id!, box.GetAttribute("aria-describedby")!.Split(' '));
        Assert.Null(message.Closest("label"));   // it would become part of the field's name
    }

    [Fact]
    public void An_empty_form_marks_each_missing_field_and_focuses_the_first()
    {
        var page = Page();
        page.Find(T("admin-connection-add")).Click();

        page.Find("form").Submit();

        AssertMarked(page, "name", "1 to 100 characters");
        AssertMarked(page, "server", "Enter the server.");
        AssertMarked(page, "database", "Enter the default database.");
        AssertMarked(page, "login", "Enter the login.");
        AssertMarked(page, "password", "Enter the password.");
        Assert.Null(page.Find(T("admin-connection-port")).GetAttribute("aria-invalid"));
        Assert.Equal("admin-connection-name-error", Assert.Single(page.FindAll("form [role=alert]")).GetAttribute("data-testid"));
        page.WaitForAssertion(() => _ui.VerifyInvoke("focusFirstInvalid"));
        Assert.Equal(0, Sent(SharedConnectionAdminActions.Create));

        Type(page, "name", "Reports");
        Assert.Empty(page.FindAll(T("admin-connection-name-error")));
        Assert.Null(page.Find(T("admin-connection-name")).GetAttribute("aria-invalid"));
        AssertMarked(page, "server", "Enter the server.");
    }

    [Fact]
    public void A_name_the_server_refuses_is_said_by_the_name()
    {
        _held.ConnectionAnswer = r => r.Action == SharedConnectionAdminActions.Update
            ? FakeTeamAdminClient.ConnectionRefused("A connection with this name already exists.") : null;
        var page = Editing();
        Type(page, "name", "Archive");

        page.Find("form").Submit();

        page.WaitForAssertion(() => AssertMarked(page, "name", "already exists"));
        Assert.Empty(page.FindAll(T("admin-connection-problems")));
        Type(page, "server", "sql01 ");
        AssertMarked(page, "name", "already exists");      // another field does not answer it
        Type(page, "name", "Archive 2");
        Assert.Empty(page.FindAll(T("admin-connection-name-error")));
    }

    [Fact]
    public void The_stored_password_is_asked_for_again_when_it_would_go_somewhere_else()
    {
        var page = Editing();
        Type(page, "server", "sql02");

        page.Find("form").Submit();

        AssertMarked(page, "password", "Enter the password again");
        Assert.Empty(page.FindAll(T("admin-connection-password-stored")));
        Assert.Equal(0, Sent(SharedConnectionAdminActions.Update));
        Type(page, "server", "SQL01");                      // the stored server again: the stored password is kept
        Assert.Empty(page.FindAll(T("admin-connection-password-error")));
        page.Find(T("admin-connection-password-stored"));
    }

    [Theory]
    [InlineData("Archive, Staging", true)]
    [InlineData("SALES, Staging", false)]                   // SQL Server's names, as the engine compares them
    public void A_default_database_outside_the_list_is_marked(string allowed, bool wrong)
    {
        var page = Editing();
        Type(page, "allowed", allowed);

        page.Find("form").Submit();

        if (wrong)
        {
            AssertMarked(page, "database", "must be one of");
            Type(page, "allowed", "Sales");
            Assert.Empty(page.FindAll(T("admin-connection-database-error")));
        }
        else page.WaitForAssertion(() => Assert.Equal(1, Sent(SharedConnectionAdminActions.Update)));
    }

    [Fact]
    public void Test_asks_only_for_what_it_needs()
    {
        var page = Page();
        page.Find(T("admin-connection-add")).Click();

        page.Find(T("admin-connection-test")).Click();

        AssertMarked(page, "server", "Enter the server.");
        Assert.Empty(page.FindAll(T("admin-connection-name-error")));
        Assert.Empty(page.FindAll(T("admin-connection-database-error")));
        Assert.Equal(0, Sent(SharedConnectionAdminActions.Test));
    }

    [Fact]
    public void What_is_typed_while_a_save_runs_is_not_taken()
    {
        var page = Editing();
        _held.Gate = new TaskCompletionSource();
        page.Find("form").Submit();
        page.WaitForAssertion(() => Assert.Contains("Saving…", page.Find(T("admin-connection-status")).TextContent));

        Type(page, "name", "Typed too late");

        Assert.Equal("Sales", Value(page, "name"));
        _held.Gate.SetResult();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(T("admin-connection-editor"))));
        Assert.Equal("Sales", Admin.SharedConnections.Single(c => c.Id == "c2").Name);
    }

    // ── AD-17 ────────────────────────────────────────────────────────────────────────────────────────────

    private string Disconnects(IRenderedComponent<AdminConnections> page) => page.Find(T("admin-connection-disconnects")).TextContent.Trim();

    [Theory]
    [InlineData("server", "sql02")]
    [InlineData("port", "1433")]
    [InlineData("login", "other")]
    [InlineData("password", "a new one")]
    public void A_change_that_cuts_people_off_says_so_before_it_is_saved(string field, string value)
    {
        var page = Editing();
        Assert.Equal(string.Empty, Disconnects(page));   // nothing changed yet: nobody would be disconnected

        page.Find(T("admin-connection-" + field)).Input(value);

        Assert.Equal(field == "password" ? ConnectionEditor.DisconnectsPasswordText : ConnectionEditor.DisconnectsEveryoneText, Disconnects(page));
        Assert.Equal("conn-editor-disconnects", page.Find(T("admin-connection-save")).GetAttribute("aria-describedby"));
        page.Find(T("admin-connection-" + field)).Input(field switch { "server" => "sql01", "login" => "reporting", _ => string.Empty });
        Assert.Equal(string.Empty, Disconnects(page));
        Assert.Null(page.Find(T("admin-connection-save")).GetAttribute("aria-describedby"));
    }

    [Fact]
    public void Another_way_to_sign_in_and_another_certificate_setting_cut_people_off_too()
    {
        var page = Editing();

        page.Find(T("admin-connection-auth-engine")).Change(true);
        Assert.Equal(ConnectionEditor.DisconnectsEveryoneText, Disconnects(page));
        page.Find(T("admin-connection-auth-sql")).Change(true);
        Assert.Equal(string.Empty, Disconnects(page));

        page.Find(T("admin-connection-trust")).Change(true);
        Assert.Equal(ConnectionEditor.DisconnectsEveryoneText, Disconnects(page));
    }

    /// <summary>TeamConnectionStrings.SqlServer trusts a server on the engine's own computer whatever the box says. Only the engine
    /// knows its machine name, so it says which servers those are.</summary>
    [Fact]
    public void The_certificate_setting_of_a_server_on_the_same_computer_cuts_nobody_off()
    {
        Admin.SharedConnections[1] = Stored("c2", "Sales", "KHAMIS-PC");
        Admin.SharedConnections[1].OnEngineComputer = true;
        var page = Editing();

        page.Find(T("admin-connection-trust")).Change(true);
        Assert.Equal(string.Empty, Disconnects(page));

        page.Find(T("admin-connection-server")).Input("sql02");
        Assert.Equal(ConnectionEditor.DisconnectsEveryoneText, Disconnects(page));
    }

    [Fact]
    public void A_new_name_or_default_database_cuts_nobody_off()
    {
        var page = Editing();

        page.Find(T("admin-connection-name")).Input("Sales 2027");
        page.Find(T("admin-connection-database")).Input("SalesArchive");

        Assert.Equal(string.Empty, Disconnects(page));
    }

    [Theory]
    [InlineData("", "Sales", true)]               // any database before, one now
    [InlineData("Sales, Stock", "Sales", true)]
    [InlineData("Sales, Stock", "stock, SALES", false)]
    [InlineData("Sales", "Sales, Stock", false)]
    [InlineData("Sales", "", false)]              // no limit any more
    public void Taking_a_database_away_cuts_off_the_people_who_use_it(string before, string after, bool said)
    {
        Admin.SharedConnections[1].AllowedDatabases = before.Split(", ", StringSplitOptions.RemoveEmptyEntries);
        var page = Editing();

        page.Find(T("admin-connection-allowed")).Input(after);

        Assert.Equal(said ? ConnectionEditor.DisconnectsDatabaseText : string.Empty, Disconnects(page));
    }

    [Theory]
    [InlineData("")]                                  // no mode stored: the driver's is prefer, as the form shows
    [InlineData("""{"sslMode":"verify-full"}""")]
    public void An_unchanged_PostgreSQL_connection_cuts_nobody_off_and_the_default_port_is_no_change(string options)
    {
        var c = Admin.SharedConnections[1];
        (c.Kind, c.Options) = (ConnectionKinds.PostgreSql, options);
        var page = Editing();
        Assert.Equal(string.Empty, Disconnects(page));

        page.Find(T("admin-connection-port")).Input("5432");
        Assert.Equal(string.Empty, Disconnects(page));

        page.Find(T("admin-connection-sslmode")).Change("disable");
        Assert.Equal(ConnectionEditor.DisconnectsEveryoneText, Disconnects(page));
    }

    [Fact]
    public void A_new_connection_cuts_nobody_off()
    {
        var page = Page();
        page.Find(T("admin-connection-add")).Click();

        page.Find(T("admin-connection-server")).Input("sql02");

        Assert.Equal(string.Empty, Disconnects(page));
    }
}
