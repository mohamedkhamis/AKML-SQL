using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Shared.Admin;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Review 2026-12-03 (TA15; spec 048 data-model §1.3 for the username rule): what the Add user and Edit user form says when
/// something is wrong. The username, the email and the roles are checked in the form before anything is sent, and each
/// message sits by its own box (the box is marked invalid and described by the message), so "Use 3 to 64 characters…" no
/// longer stands in a list under Roles without saying it is about the username. The form validates in one way: the browser's
/// own bubbles are off, and a bad email is refused with the app's words. A message goes when its box is edited, and what the
/// server said about the last save goes when anything is edited, so no old message stays beside a new one.
/// UI test 2026-12-29 (AD-34): the messages are announced, the focus goes to the first wrong field, and what the server says
/// about one field stands by that field.
/// </summary>
public sealed class UserEditorFeedbackTests : AdminPageTestBase
{
    private readonly BunitJSModuleInterop _ui;

    public UserEditorFeedbackTests()
    {
        Team.As("khamis", TeamPermissions.All.ToArray());
        _ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
    }

    private int Calls(string function) => _ui.Invocations.Count(i => i.Identifier == function);

    private void RefusesCreate(params string[] problems) =>
        Admin.UserAnswer = r => r.Action == UserAdminActions.Create ? new UserAdminResponse { Ok = false, Problems = problems, Message = problems[0] } : null;

    private static void FillIn(IRenderedComponent<UserEditorDialog> cut)
    {
        cut.Find("[data-testid=admin-user-username]").Input("dana");
        cut.Find("[data-testid=admin-user-role-developer]").Change(true);
    }

    [Fact]
    public void Wrong_fields_are_announced_and_the_first_one_takes_the_focus()
    {
        _ui.Setup<bool>("focusFirstInvalid", _ => true).SetResult(true);
        var cut = Editor();
        cut.Find("[data-testid=admin-user-email]").Input("notanemail");
        Assert.Equal(0, Calls("focusFirstInvalid"));

        Save(cut);

        foreach (var id in new[] { "admin-user-username-error", "admin-user-email-error", "admin-user-roles-error" })
            Assert.Equal("alert", cut.Find($"[data-testid={id}]").GetAttribute("role"));
        cut.WaitForAssertion(() => Assert.Equal(1, Calls("focusFirstInvalid")));
        Assert.Equal(0, Calls("focusFirst"));

        Save(cut);   // the same mistake again: the focus goes there again
        cut.WaitForAssertion(() => Assert.Equal(2, Calls("focusFirstInvalid")));
    }

    [Fact]
    public void When_only_a_role_is_missing_the_focus_goes_to_the_roles()
    {
        var cut = Editor();
        cut.Find("[data-testid=admin-user-username]").Input("dana");

        Save(cut);

        cut.WaitForAssertion(() => Assert.Equal(1, Calls("focusFirst")));
        // Said before the boxes, where the focus goes: below a long list of roles it would be out of sight.
        var roles = cut.Find("[data-testid=admin-user-roles]");
        Assert.Equal("admin-user-roles-error", roles.QuerySelector("p, label")!.Id);
    }

    [Theory]
    [InlineData(AccountFieldTexts.UsernameTaken, "admin-user-username")]
    [InlineData(AccountFieldTexts.DisplayNameRule, "admin-user-display")]
    [InlineData(AccountFieldTexts.EmailRule, "admin-user-email")]
    public void What_the_server_says_about_a_field_stands_by_it_and_the_field_takes_the_focus(string problem, string box)
    {
        RefusesCreate(problem);
        var cut = Editor();
        FillIn(cut);

        Save(cut);

        cut.WaitForAssertion(() => AssertMarked(cut, box, box + "-error", problem));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-problems]"));
        cut.WaitForAssertion(() => Assert.Equal(1, Calls("focusFirstInvalid")));

        cut.Find($"[data-testid={box}]").Input("something.else@example.com");
        Assert.Empty(cut.FindAll($"[data-testid={box}-error]"));
    }

    [Fact]
    public void What_the_server_says_about_no_field_in_particular_stays_in_the_list()
    {
        RefusesCreate(AccountFieldTexts.UsernameTaken, "Something else is wrong.");
        var cut = Editor();
        FillIn(cut);

        Save(cut);

        cut.WaitForAssertion(() => Assert.Equal("Something else is wrong.", cut.Find("[data-testid=admin-user-problems]").TextContent.Trim()));
        Assert.Equal(AccountFieldTexts.UsernameTaken, cut.Find("[data-testid=admin-user-username-error]").TextContent.Trim());
        Assert.Equal(0, Calls("scrollToElement"));   // the focus brings the field into view

        RefusesCreate("Something else is wrong.");
        Save(cut);

        cut.WaitForAssertion(() => Assert.Equal(1, Calls("scrollToElement")));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-username-error]"));
    }

    // AD-34: the refusal came while the person was typing the email, the caret went to Username, and the rest of the address
    // was typed there, which also took the message away. The caret is moved only while it still is where Save was pressed.
    [Theory]
    [InlineData("typed", 0)]
    [InlineData("moved", 0)]
    [InlineData("waited", 1)]
    public void A_refusal_does_not_take_the_caret_from_someone_who_went_on_in_the_form(string meanwhile, int moves)
    {
        _ui.Setup<bool>("focusFirstInvalid", _ => true).SetResult(true);
        RefusesCreate(AccountFieldTexts.UsernameTaken);
        var cut = Editor();
        FillIn(cut);
        cut.Find("[data-testid=admin-user-save]").TriggerEvent("onfocusin", new FocusEventArgs());   // the press itself
        Admin.Gate = new TaskCompletionSource();
        Save(cut);
        if (meanwhile == "typed") cut.Find("[data-testid=admin-user-email]").Input("some");
        if (meanwhile == "moved") cut.Find("[data-testid=admin-user-email]").TriggerEvent("onfocusin", new FocusEventArgs());

        Admin.Gate.SetResult();

        cut.WaitForAssertion(() => AssertMarked(cut, "admin-user-username", "admin-user-username-error", AccountFieldTexts.UsernameTaken));
        Assert.Equal(moves, Calls("focusFirstInvalid"));

        Admin.Gate = null;
        Save(cut);   // pressed again and refused again: now nobody is typing
        cut.WaitForAssertion(() => Assert.Equal(moves + 1, Calls("focusFirstInvalid")));
    }

    [Fact]
    public void The_username_rule_says_which_letters()
    {
        Assert.Contains("letters A to Z", UserEditorDialog.UsernameRule);
        Assert.False(UserEditorDialog.IsUsername("محمد"));
    }

    private IRenderedComponent<UserEditorDialog> Editor() => Ctx.Render<UserEditorDialog>(p => p.Add(x => x.Roles, Admin.Roles));

    private static void Save(IRenderedComponent<UserEditorDialog> cut) => cut.Find("[data-testid=admin-user-save]").Click();

    private static void AssertMarked(IRenderedComponent<UserEditorDialog> cut, string box, string message, string text)
    {
        var error = cut.Find($"[data-testid={message}]");
        Assert.Equal(text, error.TextContent.Trim());
        Assert.Contains("akml-field-error", error.ClassList);
        var input = cut.Find($"[data-testid={box}]");
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Equal(error.Id, input.GetAttribute("aria-describedby"));
        Assert.False(string.IsNullOrEmpty(error.Id));
    }

    [Fact]
    public void An_empty_form_is_not_sent_and_each_message_sits_by_its_own_box()
    {
        var cut = Editor();

        Save(cut);

        Assert.Empty(Admin.UserRequests);
        AssertMarked(cut, "admin-user-username", "admin-user-username-error", UserEditorDialog.UsernameRule);
        Assert.Equal(UserEditorDialog.RoleRule, cut.Find("[data-testid=admin-user-roles-error]").TextContent.Trim());
        Assert.Equal("admin-user-roles-error", cut.Find("[data-testid=admin-user-roles]").GetAttribute("aria-describedby"));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-problems]"));
        Assert.Empty(cut.FindAll("[data-testid=admin-user-email-error]"));   // the email is optional
        // The message is beside the box it is about, not in the label that names the box.
        var field = cut.Find("[data-testid=admin-user-username]").ParentElement!;
        Assert.Same(field, cut.Find("[data-testid=admin-user-username-error]").ParentElement);
        Assert.Equal("Username", cut.Find($"label[for={cut.Find("[data-testid=admin-user-username]").Id}]").TextContent.Trim());
    }

    [Theory]
    [InlineData("ab")]
    [InlineData("has space")]
    [InlineData("naïve")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123x")]
    public void A_username_the_server_would_refuse_is_refused_in_the_form(string username)
    {
        var cut = Editor();
        cut.Find("[data-testid=admin-user-username]").Input(username);
        cut.Find("[data-testid=admin-user-role-developer]").Change(true);

        Save(cut);

        Assert.Empty(Admin.UserRequests);
        AssertMarked(cut, "admin-user-username", "admin-user-username-error", UserEditorDialog.UsernameRule);
    }

    [Theory]
    [InlineData("erin")]
    [InlineData("Erin.O_Brien-2@corp")]
    public void A_username_the_server_accepts_is_sent(string username)
    {
        Assert.True(UserEditorDialog.IsUsername(username));
        var cut = Editor();
        cut.Find("[data-testid=admin-user-username]").Input(username);
        cut.Find("[data-testid=admin-user-role-developer]").Change(true);

        Save(cut);

        Assert.Equal(username, Assert.Single(Admin.UserRequests).User!.Username);
    }

    [Fact]
    public void A_bad_email_is_refused_with_the_apps_words_not_the_browsers_bubble()
    {
        var cut = Editor();
        Assert.True(cut.Find("form").HasAttribute("novalidate"));
        cut.Find("[data-testid=admin-user-username]").Input("erin");
        cut.Find("[data-testid=admin-user-role-developer]").Change(true);
        cut.Find("[data-testid=admin-user-email]").Input("notanemail");

        Save(cut);

        Assert.Empty(Admin.UserRequests);
        AssertMarked(cut, "admin-user-email", "admin-user-email-error", UserEditorDialog.EmailRule);
        Assert.Empty(cut.FindAll("[data-testid=admin-user-username-error]"));

        cut.Find("[data-testid=admin-user-email]").Input("erin@example.com");

        Assert.Empty(cut.FindAll("[data-testid=admin-user-email-error]"));   // gone as soon as the box is edited
        Assert.Null(cut.Find("[data-testid=admin-user-email]").GetAttribute("aria-invalid"));
        Save(cut);
        Assert.Equal("erin@example.com", Assert.Single(Admin.UserRequests).User!.Email);
    }

    [Fact]
    public void What_the_server_said_about_the_last_save_goes_when_the_form_is_edited()
    {
        RefusesCreate("Something else is wrong.");
        var cut = Editor();
        FillIn(cut);
        Save(cut);
        cut.WaitForAssertion(() => Assert.Contains("Something else is wrong.", cut.Find("[data-testid=admin-user-problems]").TextContent));

        cut.Find("[data-testid=admin-user-email]").Input("notanemail");

        Assert.Empty(cut.FindAll("[data-testid=admin-user-problems]"));

        Save(cut);

        // The old answer is not shown beside the new message.
        Assert.Empty(cut.FindAll("[data-testid=admin-user-problems]"));
        Assert.Equal(UserEditorDialog.EmailRule, cut.Find("[data-testid=admin-user-email-error]").TextContent.Trim());
    }

    [Fact]
    public void The_boxes_stop_at_the_lengths_the_server_accepts()
    {
        var cut = Editor();

        Assert.Equal("64", cut.Find("[data-testid=admin-user-username]").GetAttribute("maxlength"));
        Assert.Equal("100", cut.Find("[data-testid=admin-user-display]").GetAttribute("maxlength"));
        Assert.Equal("254", cut.Find("[data-testid=admin-user-email]").GetAttribute("maxlength"));
    }
}
