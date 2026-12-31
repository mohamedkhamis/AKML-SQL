using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>Spec 048 (T048): Administration › Security — the policy and its ranges.</summary>
public sealed class AdminSecurityPageTests : AdminPageTestBase
{
    public AdminSecurityPageTests() => Team.As("khamis", TeamPermissions.All.ToArray());

    [Fact]
    public void Each_field_shows_its_range_and_a_value_out_of_range_is_refused_here()
    {
        var cut = Ctx.Render<AdminSecurity>();

        var min = cut.Find("[data-testid=admin-policy-min-length]");
        Assert.Equal("8", min.GetAttribute("min"));
        Assert.Equal("128", min.GetAttribute("max"));

        min.Input("6");
        cut.Find("[data-testid=admin-policy-save]").Click();

        Assert.Contains("Minimum password length must be between 8 and 128.", cut.Find("[data-testid=admin-policy-problems]").TextContent);
        Assert.Empty(Admin.PolicySets);
    }

    [Fact]
    public void A_valid_change_is_saved()
    {
        var cut = Ctx.Render<AdminSecurity>();

        cut.Find("[data-testid=admin-policy-idle-minutes]").Input("60");
        cut.Find("[data-testid=admin-policy-save]").Click();

        Assert.Equal(60, Assert.Single(Admin.PolicySets).IdleMinutes);
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=admin-policy-saved]")));
    }

    [Fact]
    public void The_engines_conflict_is_shown()
    {
        Admin.PolicyAnswer = p => new TeamPolicyResponse { Ok = false, Conflict = true, Problems = new[] { "Someone else changed the policy. Reload it and try again." }, Policy = p };
        var cut = Ctx.Render<AdminSecurity>();

        cut.Find("[data-testid=admin-policy-save]").Click();

        Assert.Contains("Someone else changed the policy.", cut.Find("[data-testid=admin-policy-problems]").TextContent);
    }

    // UI review 2026-12-03, TA15: the browser's own bubble stopped a wrong value next to a stale app message, and a value
    // that is not a whole number (1.5) was dropped without a word.
    [Fact]
    public void The_page_checks_the_fields_itself_and_names_a_value_that_is_not_a_whole_number()
    {
        var cut = Ctx.Render<AdminSecurity>();
        Assert.True(cut.Find("[data-testid=admin-policy]").HasAttribute("novalidate"));

        cut.Find("[data-testid=admin-policy-lockout-minutes]").Input("1.5");
        cut.Find("[data-testid=admin-policy-save]").Click();

        Assert.Contains("Lockout minutes must be a whole number between 1 and 1440.", cut.Find("[data-testid=admin-policy-problems]").TextContent);
        Assert.Equal("true", cut.Find("[data-testid=admin-policy-lockout-minutes]").GetAttribute("aria-invalid"));
        Assert.Equal("1.5", cut.Find("[data-testid=admin-policy-lockout-minutes]").GetAttribute("value"));
        Assert.Empty(Admin.PolicySets);
    }

    [Fact]
    public void A_change_clears_the_old_messages()
    {
        var cut = Ctx.Render<AdminSecurity>();
        cut.Find("[data-testid=admin-policy-min-length]").Input("6");
        cut.Find("[data-testid=admin-policy-save]").Click();
        Assert.NotEmpty(cut.FindAll("[data-testid=admin-policy-problems]"));

        cut.Find("[data-testid=admin-policy-min-length]").Input("12");

        Assert.Empty(cut.FindAll("[data-testid=admin-policy-problems]"));
        Assert.Null(cut.Find("[data-testid=admin-policy-min-length]").GetAttribute("aria-invalid"));
    }

    // UI review 2026-12-03, TV14: role="alert" on a ul took away its list role, so its items were outside a list.
    [Fact]
    public void The_problems_are_a_list_inside_the_alert()
    {
        var cut = Ctx.Render<AdminSecurity>();
        cut.Find("[data-testid=admin-policy-min-length]").Input("6");
        cut.Find("[data-testid=admin-policy-save]").Click();

        var alert = cut.Find("[data-testid=admin-policy-problems]");
        Assert.Equal("alert", alert.GetAttribute("role"));
        Assert.NotEqual("UL", alert.TagName);
        Assert.NotEmpty(alert.QuerySelectorAll("ul > li"));
    }

    // ── UI test 2026-12-29 ──────────────────────────────────────────────────────────────────────────────────────────────

    private static string Value(IRenderedComponent<AdminSecurity> cut, string field) =>
        cut.Find($"[data-testid=admin-policy-{field}]").GetAttribute("value") ?? string.Empty;

    private static void Type(IRenderedComponent<AdminSecurity> cut, string field, string value) =>
        cut.Find($"[data-testid=admin-policy-{field}]").Input(value);

    private static void Save(IRenderedComponent<AdminSecurity> cut) => cut.Find("[data-testid=admin-policy-save]").Click();

    /// <summary>The engine's rule: only the stored row version can be replaced, and each save raises it.</summary>
    private void AnswerAsTheEngine() => Admin.PolicyAnswer = sent =>
    {
        if (sent.RowVersion != Admin.Policy.RowVersion)
            return new TeamPolicyResponse { Ok = false, Conflict = true, Problems = new[] { "Someone else changed the policy." }, Policy = Copy(Admin.Policy) };
        Admin.Policy = Copy(sent, sent.RowVersion + 1);
        return new TeamPolicyResponse { Ok = true, Policy = Copy(Admin.Policy) };
    };

    private static TeamPolicyDto Copy(TeamPolicyDto p, int? version = null, int? threshold = null, int? minutes = null) => new()
    {
        PasswordMinLength = p.PasswordMinLength, LockoutThreshold = threshold ?? p.LockoutThreshold, LockoutMinutes = minutes ?? p.LockoutMinutes,
        IdleMinutes = p.IdleMinutes, MaxSessionHours = p.MaxSessionHours, AuditRetentionDays = p.AuditRetentionDays, RowVersion = version ?? p.RowVersion,
    };

    /// <summary>AD-1: the messages stood above Save and went when the pressed mouse took the focus out of the field, so the button
    /// moved away before the release. They go while typing now, and nothing above the button comes or goes.</summary>
    [Fact]
    public void AD1_nothing_that_comes_or_goes_stands_above_Save()
    {
        var cut = Ctx.Render<AdminSecurity>();
        int Before() => cut.Find("[data-testid=admin-policy]").QuerySelectorAll("*").ToList()
            .FindIndex(e => e.GetAttribute("data-testid") == "admin-policy-save");
        var place = Before();

        Type(cut, "lockout-threshold", "2");
        Save(cut);
        Assert.NotEmpty(cut.FindAll("[data-testid=admin-policy-problems]"));
        Assert.Equal(place, Before());

        Type(cut, "lockout-threshold", "4");
        Assert.Empty(cut.FindAll("[data-testid=admin-policy-problems]"));
        Save(cut);
        Assert.NotEmpty(cut.FindAll("[data-testid=admin-policy-saved]"));
        Assert.Equal(place, Before());
        Assert.Equal(4, Assert.Single(Admin.PolicySets).LockoutThreshold);
    }

    /// <summary>Correcting one of two wrong fields keeps what is said about the other.</summary>
    [Fact]
    public void Correcting_one_field_keeps_the_message_of_the_other()
    {
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "lockout-threshold", "2");
        Type(cut, "idle-minutes", "1");
        Save(cut);

        Type(cut, "lockout-threshold", "4");

        Assert.Equal("Idle minutes before sign-out must be between 5 and 1440.", cut.Find("[data-testid=admin-policy-problems]").TextContent.Trim());
        Assert.Equal("true", cut.Find("[data-testid=admin-policy-idle-minutes]").GetAttribute("aria-invalid"));
    }

    [Fact]
    public void AD11_a_conflict_keeps_what_was_typed_says_what_changed_and_the_next_save_stores_it()
    {
        AnswerAsTheEngine();
        var cut = Ctx.Render<AdminSecurity>();
        Admin.Policy = Copy(Admin.Policy, 2, minutes: 30);   // a colleague saved

        Type(cut, "lockout-threshold", "4");
        Type(cut, "min-length", "14");
        Save(cut);

        Assert.Equal("4", Value(cut, "lockout-threshold"));
        Assert.Equal("14", Value(cut, "min-length"));
        Assert.Equal("30", Value(cut, "lockout-minutes"));   // theirs, in a field not touched here
        var said = cut.Find("[data-testid=admin-policy-problems]").TextContent;
        Assert.Contains("Someone else changed the policy", said);
        Assert.Contains("Your changes are still in the fields", said);
        Assert.Contains("Lockout minutes is now 30.", said);
        Assert.Empty(cut.FindAll("[data-testid=admin-policy-saved]"));

        Save(cut);

        Assert.NotEmpty(cut.FindAll("[data-testid=admin-policy-saved]"));
        Assert.Equal(4, Admin.Policy.LockoutThreshold);
        Assert.Equal(14, Admin.Policy.PasswordMinLength);
        Assert.Equal(30, Admin.Policy.LockoutMinutes);
    }

    [Fact]
    public void AD11_a_field_both_changed_names_both_values()
    {
        AnswerAsTheEngine();
        var cut = Ctx.Render<AdminSecurity>();
        Admin.Policy = Copy(Admin.Policy, 2, threshold: 7);

        Type(cut, "lockout-threshold", "4");
        Save(cut);

        Assert.Contains("Failed sign-ins before lockout is now 7. You typed 4.", cut.Find("[data-testid=admin-policy-problems]").TextContent);
        Assert.Equal("4", Value(cut, "lockout-threshold"));
    }

    [Fact]
    public void AD11_without_a_change_of_ones_own_the_page_does_not_speak_of_one()
    {
        AnswerAsTheEngine();
        var cut = Ctx.Render<AdminSecurity>();
        Admin.Policy = Copy(Admin.Policy, 2, minutes: 30);

        Save(cut);

        var said = cut.Find("[data-testid=admin-policy-problems]").TextContent;
        Assert.Contains("Lockout minutes is now 30.", said);
        Assert.DoesNotContain("Your changes", said);
    }

    /// <summary>A save that changed nothing raised the version: there is nothing to tell, and the change is stored.</summary>
    [Fact]
    public void AD11_a_newer_version_with_the_same_values_is_not_a_conflict_for_the_reader()
    {
        AnswerAsTheEngine();
        var cut = Ctx.Render<AdminSecurity>();
        Admin.Policy = Copy(Admin.Policy, 2);

        Type(cut, "lockout-threshold", "4");
        Save(cut);

        Assert.NotEmpty(cut.FindAll("[data-testid=admin-policy-saved]"));
        Assert.Equal(4, Admin.Policy.LockoutThreshold);
    }

    /// <summary>The second click of a double click, or the repeats of a held Enter, came after the conflict and stored over the
    /// colleague's value before anyone could read about it.</summary>
    [Fact]
    public void AD11_the_rest_of_a_double_click_or_a_held_Enter_saves_nothing()
    {
        AnswerAsTheEngine();
        var cut = Ctx.Render<AdminSecurity>();
        Admin.Policy = Copy(Admin.Policy, 2, threshold: 7);
        Type(cut, "lockout-threshold", "4");
        var save = () => cut.Find("[data-testid=admin-policy-save]");

        save().Click(new MouseEventArgs { Detail = 1 });
        save().Click(new MouseEventArgs { Detail = 2 });
        cut.Find("[data-testid=admin-policy]").KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = true });
        save().Click(new MouseEventArgs { Detail = 0 });
        Assert.Single(Admin.PolicySets);
        Assert.Equal(7, Admin.Policy.LockoutThreshold);

        cut.Find("[data-testid=admin-policy]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        save().Click(new MouseEventArgs { Detail = 0 });
        Assert.Equal(4, Admin.Policy.LockoutThreshold);
    }

    /// <summary>The mark a held Enter left stayed until the next Enter, so Save pressed with Space (or by a screen reader, without
    /// any key) did nothing and said nothing.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AD11_after_a_held_Enter_the_next_press_of_Save_counts(bool withSpace)
    {
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "lockout-threshold", "2");
        foreach (var repeat in new[] { false, true })
        {
            cut.Find("[data-testid=admin-policy]").KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = repeat });
            cut.Find("[data-testid=admin-policy-save]").Click(new MouseEventArgs { Detail = 0 });
        }
        Assert.Empty(Admin.PolicySets);

        Type(cut, "lockout-threshold", "8");
        if (withSpace) cut.Find("[data-testid=admin-policy]").KeyDown(new KeyboardEventArgs { Key = " " });
        cut.Find("[data-testid=admin-policy-save]").Click(new MouseEventArgs { Detail = 0 });

        Assert.Equal(8, Assert.Single(Admin.PolicySets).LockoutThreshold);
        Assert.NotEmpty(cut.FindAll("[data-testid=admin-policy-saved]"));
    }

    /// <summary>A typed value that equals the stored one is no change of one's own: it came back as one when the colleague changed
    /// the field again, and was stored over the new value.</summary>
    [Theory]
    [InlineData("4", true)]     // a colleague saved the same number first
    [InlineData("05", false)]   // the stored number, written another way
    public void AD11_a_typed_value_equal_to_the_stored_one_does_not_come_back(string typed, bool colleagueFirst)
    {
        AnswerAsTheEngine();
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "lockout-threshold", typed);
        if (colleagueFirst)
        {
            Admin.Policy = Copy(Admin.Policy, 2, threshold: 4, minutes: 30);
            Save(cut);
            Assert.Contains("Failed sign-ins before lockout is now 4.", cut.Find("[data-testid=admin-policy-problems]").TextContent);
        }

        Admin.Policy = Copy(Admin.Policy, 9, threshold: 10);
        Type(cut, "min-length", "14");
        Save(cut);

        Assert.Equal("10", Value(cut, "lockout-threshold"));
        Assert.Contains("Failed sign-ins before lockout is now 10.", cut.Find("[data-testid=admin-policy-problems]").TextContent);
        Assert.DoesNotContain("You typed", cut.Find("[data-testid=admin-policy-problems]").TextContent);
        Save(cut);
        Assert.Equal(10, Admin.Policy.LockoutThreshold);
        Assert.Equal(14, Admin.Policy.PasswordMinLength);
    }

    /// <summary>The policy holds what was asked for: the answer to one's own save was lost, or a colleague saved the same. That
    /// "someone else changed the policy" is not known then, and nothing is left to save.</summary>
    [Fact]
    public void AD11_a_conflict_over_the_very_values_asked_for_is_none()
    {
        AnswerAsTheEngine();
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "lockout-threshold", "4");
        Admin.Policy = Copy(Admin.Policy, 2, threshold: 4);

        Save(cut);

        Assert.Empty(cut.FindAll("[data-testid=admin-policy-problems]"));
        Assert.Contains("already has these values", cut.Find("[data-testid=admin-policy-saved]").TextContent);
        Assert.Single(Admin.PolicySets);
    }

    [Theory]
    [InlineData("min-length", "14", "new passwords")]
    [InlineData("lockout-minutes", "20", "next failed sign-in")]
    [InlineData("idle-minutes", "60", "apply now")]
    [InlineData("session-hours", "4", "apply now")]
    [InlineData("retention-days", "90", "older than 90 days are deleted within a day")]
    public void AD16_Saved_says_when_the_change_applies(string field, string value, string says)
    {
        var cut = Ctx.Render<AdminSecurity>();

        Type(cut, field, value);
        Save(cut);

        var said = cut.Find("[data-testid=admin-policy-saved]").TextContent;
        Assert.StartsWith("Saved.", said.Trim());
        Assert.Contains(says, said);
        Assert.DoesNotContain("The policy applies to the next sign-in", said);
    }

    [Fact]
    public void AD16_only_a_shorter_limit_speaks_of_people_signed_out_and_the_field_says_so_before()
    {
        var cut = Ctx.Render<AdminSecurity>();
        Assert.Contains("signs out", cut.Find("#admin-policy-idle-minutes-range").TextContent);

        Type(cut, "idle-minutes", "240");
        Save(cut);
        Assert.DoesNotContain("signed out", cut.Find("[data-testid=admin-policy-saved]").TextContent);

        Type(cut, "idle-minutes", "30");
        Save(cut);
        Assert.Contains("signed out", cut.Find("[data-testid=admin-policy-saved]").TextContent);
    }

    [Fact]
    public void AD35_leaving_with_a_change_asks_first_and_Keep_editing_stays()
    {
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        var cut = Ctx.Render<AdminSecurity>();
        var here = nav.Uri;
        Dialogs.ConfirmAnswer = _ => false;

        Type(cut, "min-length", "14");
        nav.NavigateTo("/admin/roles");

        var question = Assert.Single(Dialogs.Confirms);
        Assert.Equal("Unsaved changes", question.Title);
        Assert.Equal(here, nav.Uri);
        Assert.Equal("14", Value(cut, "min-length"));

        Dialogs.ConfirmAnswer = _ => true;
        nav.NavigateTo("/admin/roles");
        Assert.EndsWith("/admin/roles", nav.Uri);
    }

    [Fact]
    public void AD35_nothing_is_asked_without_a_change_or_after_a_save()
    {
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "min-length", "14");
        Type(cut, "min-length", "12");   // as stored
        nav.NavigateTo("/admin/roles");
        Assert.Empty(Dialogs.Confirms);

        Type(cut, "min-length", "14");
        Save(cut);
        nav.NavigateTo("/admin/users");

        Assert.Empty(Dialogs.Confirms);
        Assert.EndsWith("/admin/users", nav.Uri);
    }

    /// <summary>Save, then a link at once on a slow link: the running save decides, not a question about values being saved.</summary>
    [Fact]
    public async Task AD35_a_link_pressed_during_a_save_waits_for_it()
    {
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "min-length", "14");
        Admin.Gate = new TaskCompletionSource();
        Save(cut);

        nav.NavigateTo("/admin/roles");
        Assert.Empty(Dialogs.Confirms);
        Assert.DoesNotContain("/admin/roles", nav.Uri);
        await cut.InvokeAsync(() => Admin.Gate.SetResult());

        // The page change makes no render of this page, so there is none to wait for.
        for (var i = 0; i < 250 && !nav.Uri.EndsWith("/admin/roles", StringComparison.Ordinal); i++) await Task.Delay(20);
        Assert.EndsWith("/admin/roles", nav.Uri);
        Assert.Empty(Dialogs.Confirms);
    }

    /// <summary>Signing out asks about the policy that is not saved: it takes the name from the page.</summary>
    [Fact]
    public void AD35_a_sign_out_hears_of_the_unsaved_policy()
    {
        var edits = new UnappliedEdits();
        Ctx.Services.AddSingleton<IUnappliedEdits>(edits);
        var cut = Ctx.Render<AdminSecurity>();
        Assert.Empty(edits.Unsaved);

        Type(cut, "min-length", "14");
        Assert.Equal("the security policy", Assert.Single(edits.Unsaved));

        cut.Find("[data-testid=admin-policy-save]").Click();
        cut.WaitForAssertion(() => Assert.Empty(edits.Unsaved));
    }

    /// <summary>Sign out ends the session and then reloads the page: a question came up for a second and stopped the reload.</summary>
    [Fact]
    public void AD35_the_reload_after_a_sign_out_is_not_held_up()
    {
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "min-length", "14");
        Assert.True(cut.HasComponent<Microsoft.AspNetCore.Components.Routing.NavigationLock>());

        nav.NavigateTo(nav.Uri, forceLoad: true);

        Assert.Empty(Dialogs.Confirms);
        Assert.False(cut.HasComponent<Microsoft.AspNetCore.Components.Routing.NavigationLock>());   // with it goes the browser's own prompt
    }

    /// <summary>The dialogs are outside the sign-in gate: the question of a page that is gone (the session ended) goes with it.</summary>
    [Fact]
    public async Task AD35_the_question_goes_with_the_page()
    {
        var dialogs = new DialogService();
        Ctx.Services.AddSingleton<IDialogService>(dialogs);
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "min-length", "14");
        nav.NavigateTo("/admin/roles");
        Assert.NotNull(dialogs.Current);

        await Ctx.DisposeComponentsAsync();

        Assert.Null(dialogs.Current);
    }

    /// <summary>The refusal takes the place of the fields, not of the page: a question about them has nothing left to ask.</summary>
    [Fact]
    public void AD35_the_question_goes_when_the_permission_is_taken_away()
    {
        var dialogs = new DialogService();
        Ctx.Services.AddSingleton<IDialogService>(dialogs);
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "min-length", "14");
        nav.NavigateTo("/admin/roles");
        Team.RaiseChanged();   // another change of the account leaves it
        Assert.NotNull(dialogs.Current);

        Team.As("khamis", TeamPermissions.UsersManage);
        Team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=admin-not-available]")));
        Assert.Null(dialogs.Current);
    }

    [Fact]
    public void AD34_a_refused_save_puts_the_focus_in_the_first_wrong_field_and_ties_the_message_to_it()
    {
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var cut = Ctx.Render<AdminSecurity>();

        Type(cut, "idle-minutes", "1");
        Save(cut);

        cut.WaitForAssertion(() => ui.VerifyInvoke("focusFirstInvalid"));
        Assert.Empty(ui.Invocations["scrollToElement"]);   // the focus brings the field into view
        cut.WaitForAssertion(() => ui.VerifyInvoke("showBesideFocus"));   // and the messages, on a phone too
        var ids = cut.Find("[data-testid=admin-policy-idle-minutes]").GetAttribute("aria-describedby")!.Split(' ');
        Assert.Contains("admin-policy-idle-minutes-range", ids);
        Assert.Contains(ids, id => cut.Find("#" + id).TextContent.Contains("must be between 5 and 1440", StringComparison.Ordinal));
    }

    /// <summary>In a low window the answer beside Save is longer than the room below it: it is scrolled into view.</summary>
    [Fact]
    public void The_answer_to_a_save_is_brought_into_view()
    {
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var cut = Ctx.Render<AdminSecurity>();

        Type(cut, "idle-minutes", "60");
        Save(cut);

        cut.WaitForAssertion(() => ui.VerifyInvoke("scrollToElement"));
        Assert.Empty(ui.Invocations["focusFirstInvalid"]);
    }

    [Fact]
    public async Task AD26_Save_keeps_the_focus_while_it_runs_and_a_second_press_sends_nothing()
    {
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "min-length", "14");
        Admin.Gate = new TaskCompletionSource();

        Save(cut);

        var save = cut.Find("[data-testid=admin-policy-save]");
        Assert.False(save.HasAttribute("disabled"));
        Assert.Equal("true", save.GetAttribute("aria-disabled"));
        Save(cut);
        Assert.Single(Admin.PolicySets);
        await cut.InvokeAsync(() => Admin.Gate.SetResult());
        cut.WaitForAssertion(() => Assert.Null(cut.Find("[data-testid=admin-policy-save]").GetAttribute("aria-disabled")));
    }

    /// <summary>What is typed while a save runs is not part of it, stays, and is not called saved.</summary>
    [Fact]
    public async Task A_value_typed_during_a_save_stays_unsaved()
    {
        AnswerAsTheEngine();
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "min-length", "14");
        Admin.Gate = new TaskCompletionSource();
        Save(cut);
        Type(cut, "min-length", "16");
        await cut.InvokeAsync(() => Admin.Gate.SetResult());

        cut.WaitForAssertion(() => Assert.Contains("not saved yet", cut.Find("[data-testid=admin-policy-saved]").TextContent));
        Assert.Equal("16", Value(cut, "min-length"));
        Assert.Equal(14, Admin.Policy.PasswordMinLength);
    }

    /// <summary>The old value typed back during a save is a change of the value being stored. It was lost: the field jumped to the
    /// stored value, and a link pressed meanwhile left without a question.</summary>
    [Fact]
    public async Task The_old_value_typed_back_during_a_save_stays_unsaved()
    {
        AnswerAsTheEngine();
        Dialogs.ConfirmAnswer = _ => false;
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        var cut = Ctx.Render<AdminSecurity>();
        var here = nav.Uri;
        Type(cut, "min-length", "14");
        Admin.Gate = new TaskCompletionSource();
        Save(cut);
        Type(cut, "min-length", "12");
        nav.NavigateTo("/admin/roles");
        Assert.Equal(here, nav.Uri);   // waits for the save
        await cut.InvokeAsync(() => Admin.Gate.SetResult());

        cut.WaitForAssertion(() => Assert.Contains("not saved yet", cut.Find("[data-testid=admin-policy-saved]").TextContent));
        Assert.Equal("12", Value(cut, "min-length"));
        Assert.Equal(14, Admin.Policy.PasswordMinLength);
        cut.WaitForAssertion(() => Assert.Single(Dialogs.Confirms));
        Assert.Equal(here, nav.Uri);
    }

    /// <summary>A refused save during which the old value was typed back leaves nothing to save and nothing to ask about.</summary>
    [Fact]
    public async Task The_old_value_typed_back_during_a_refused_save_is_no_change()
    {
        Admin.PolicyAnswer = _ => new TeamPolicyResponse { Ok = false, Problems = new[] { "Can't reach the AKML server." } };
        var nav = Ctx.Services.GetRequiredService<NavigationManager>();
        var cut = Ctx.Render<AdminSecurity>();
        Type(cut, "min-length", "14");
        Admin.Gate = new TaskCompletionSource();
        Save(cut);
        Type(cut, "min-length", "12");
        await cut.InvokeAsync(() => Admin.Gate.SetResult());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=admin-policy-problems]")));

        nav.NavigateTo("/admin/roles");

        Assert.Empty(Dialogs.Confirms);
        Assert.EndsWith("/admin/roles", nav.Uri);
    }

    /// <summary>The message of a conflict names what the field shows, also when that was typed during the save.</summary>
    [Fact]
    public async Task AD11_a_conflict_names_what_was_typed_last()
    {
        AnswerAsTheEngine();
        var cut = Ctx.Render<AdminSecurity>();
        Admin.Policy = Copy(Admin.Policy, 2, threshold: 7);
        Type(cut, "lockout-threshold", "4");
        Admin.Gate = new TaskCompletionSource();
        Save(cut);
        Type(cut, "lockout-threshold", "9");
        await cut.InvokeAsync(() => Admin.Gate.SetResult());

        cut.WaitForAssertion(() => Assert.Contains("is now 7. You typed 9.", cut.Find("[data-testid=admin-policy-problems]").TextContent));
        Assert.Equal("9", Value(cut, "lockout-threshold"));
    }
}
