using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Settings;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Settings;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T047, contracts/web-ui.md §2–§4): the account menu, Settings › Account and Settings › Team mode, the
/// Administration place in the navigation, and the Connections section with Team mode on.
/// </summary>
public sealed class AccountUiTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeTeamAdminClient _admin = new();
    private readonly FakeDialogService _dialogs = new() { ConfirmAnswer = _ => true };
    private readonly FakeNotificationService _notifications = new();
    private readonly BrowserUserData _userData = new(new InMemoryIndexedDbAdapter(), new FakeConnectionStore(), new InMemoryWebCryptoWrapper());

    public AccountUiTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<ITeamAccount>(_team);
        _ctx.Services.AddSingleton<ITeamAdminClient>(_admin);
        _ctx.Services.AddSingleton<IDialogService>(_dialogs);
        _ctx.Services.AddSingleton<INotificationService>(_notifications);
        _ctx.Services.AddSingleton<IBrowserUserData>(_userData);
    }

    public void Dispose() => _ctx.Dispose();

    // UI test 2026-12-29, AD-36: the page kept the name of before until it was opened again.
    [Fact]
    public void Settings_account_follows_a_new_name_while_it_is_open()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountSection>();

        _team.Account!.DisplayName = "Alice Renamed";
        _team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.Equal("Alice Renamed", cut.Find("[data-testid=account-display-name]").TextContent));
    }

    // --- account menu ------------------------------------------------------------------------------------

    [Fact]
    public void The_account_menu_shows_the_name_and_its_three_items()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();

        Assert.Equal("ALICE", cut.Find("[data-testid=status-account]").TextContent.Trim());
        cut.Find("[data-testid=status-account]").Click();

        Assert.NotNull(cut.Find("[data-testid=account-menu]"));
        Assert.Equal("Account settings", cut.Find("[data-testid=account-menu-settings]").TextContent.Trim());
        Assert.Equal("Sign out", cut.Find("[data-testid=account-menu-signout]").TextContent.Trim());
        Assert.Equal("Sign out and remove this browser's data", cut.Find("[data-testid=account-menu-signout-remove]").TextContent.Trim());
    }

    // UI test 2026-12-29, GR-14: on a narrow window the button stands at the left, and the menu ran out of the window there.
    [Fact]
    public void An_opened_account_menu_is_moved_into_the_window()
    {
        _team.As("alice");
        var ui = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var cut = _ctx.Render<AccountMenu>();

        cut.Find("[data-testid=status-account]").Click();

        cut.WaitForAssertion(() =>
        {
            var call = ui.VerifyInvoke("keepInWindow");
            Assert.Equal(RefOf(cut.Find("[data-testid=account-menu]")), Assert.IsType<ElementReference>(call.Arguments[0]).Id);
        });
    }

    [Fact]
    public void Without_team_mode_there_is_no_account_segment()
    {
        var cut = _ctx.Render<AccountMenu>();

        Assert.Empty(cut.FindAll("[data-testid=status-account]"));
    }

    [Fact]
    public void Account_settings_opens_settings_account()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        cut.Find("[data-testid=status-account]").Click();

        cut.Find("[data-testid=account-menu-settings]").Click();

        Assert.EndsWith("/settings/account", _ctx.Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public void Sign_out_signs_out_and_remove_data_asks_first()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        cut.Find("[data-testid=status-account]").Click();
        cut.Find("[data-testid=account-menu-signout]").Click();
        Assert.Equal((false, false), Assert.Single(_team.SignOuts));

        _dialogs.ConfirmAnswer = _ => false;
        cut.Find("[data-testid=status-account]").Click();
        cut.Find("[data-testid=account-menu-signout-remove]").Click();
        Assert.Single(_dialogs.Confirms);
        Assert.Single(_team.SignOuts);

        _dialogs.ConfirmAnswer = _ => true;
        cut.Find("[data-testid=status-account]").Click();
        cut.Find("[data-testid=account-menu-signout-remove]").Click();
        Assert.Equal((false, true), _team.SignOuts.Last());
    }

    // UI test 2026-12-29, SI-8: the question said nothing of the AI agents, their keys and the unsaved SQL it deletes.
    [Fact]
    public void Remove_data_names_what_is_deleted_for_good_and_what_stays()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        cut.Find("[data-testid=status-account]").Click();
        cut.Find("[data-testid=account-menu-signout-remove]").Click();

        var question = Assert.Single(_dialogs.Confirms).Message;
        var (gone, stays) = (question[..question.IndexOf("deleted for good", StringComparison.Ordinal)], question[question.IndexOf("deleted for good", StringComparison.Ordinal)..]);
        Assert.Contains("SQL you have not saved", gone);
        Assert.Contains("AI agents with their API keys", gone);
        Assert.Contains("AI settings, such as privacy", gone);
        Assert.Contains("AI chats", gone);
        Assert.Contains("saved queries, history, snippets, styles and saved connections stay on the AKML server", stays);
    }

    /// <summary>UI test 2026-12-29, CN-11: asked before the sign-out, while there is still a page to save the queries on.</summary>
    [Fact]
    public void Sign_out_asks_first_while_the_browser_cannot_keep_the_queries()
    {
        _team.As("alice");
        _ctx.Services.AddSingleton<IEditorSessionStore>(new FullStore());
        _dialogs.ConfirmAnswer = _ => false;
        var cut = _ctx.Render<AccountMenu>();
        cut.Find("[data-testid=status-account]").Click();
        cut.Find("[data-testid=account-menu-signout]").Click();
        Assert.Contains("not saved", Assert.Single(_dialogs.Confirms).Message);
        Assert.Empty(_team.SignOuts);

        _dialogs.ConfirmAnswer = _ => true;
        cut.Find("[data-testid=status-account]").Click();
        cut.Find("[data-testid=account-menu-signout]").Click();
        Assert.Single(_team.SignOuts);
    }

    private sealed class FullStore : IEditorSessionStore
    {
        public EditorStoreFailure Failure => EditorStoreFailure.StorageFull;
        public Task SaveAsync(EditorSessionRecord record) => Task.CompletedTask;
        public Task FlushAsync() => Task.CompletedTask;
        public Task<EditorSessionRecord?> RestoreAsync() => Task.FromResult<EditorSessionRecord?>(null);
        public Task ClearAsync() => Task.CompletedTask;
    }

    // UI review 2026-12-03, TM3 / TV11 / R49 / R19: the account menu is the shared ContextMenu (scrim for an outside click,
    // Escape, arrow keys, focus in and back, high-contrast item colours from .akml-menu-item).
    [Fact]
    public void The_account_menu_is_the_shared_keyboard_menu()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();

        cut.Find("[data-testid=status-account]").Click();

        var menu = cut.Find("[data-testid=account-menu]");
        Assert.Equal("menu", menu.GetAttribute("role"));
        Assert.Equal("Account", menu.GetAttribute("aria-label"));
        Assert.Contains("akml-menu", menu.ClassList);
        Assert.All(cut.FindAll("[role=menuitem]"), item => Assert.Contains("akml-menu-item", item.ClassList));
        Assert.NotNull(cut.Find(".akml-menu-scrim"));
        Assert.Equal("true", cut.Find("[data-testid=status-account]").GetAttribute("aria-expanded"));
        _ctx.JSInterop.VerifyFocusAsyncInvoke();
    }

    [Fact]
    public void Escape_closes_the_account_menu_and_hands_focus_back()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        var buttonRef = cut.Find("[data-testid=status-account]").GetAttribute("blazor:elementReference");
        cut.Find("[data-testid=status-account]").Click();

        // Escape on the button (the TM3 / TV11 case: focus had not moved into the menu) closes it too.
        cut.Find("[data-testid=status-account]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });

        Assert.Empty(cut.FindAll("[data-testid=account-menu]"));
        Assert.Equal("false", cut.Find("[data-testid=status-account]").GetAttribute("aria-expanded"));
        var focused = _ctx.JSInterop.Invocations["Blazor._internal.domWrapper.focus"].Last().Arguments[0];
        Assert.False(string.IsNullOrEmpty(buttonRef));
        Assert.Equal(buttonRef, ((ElementReference)focused!).Id);
    }

    [Fact]
    public void Arrow_keys_move_between_the_account_menu_items()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        cut.Find("[data-testid=status-account]").Click();

        cut.Find("[data-testid=account-menu-settings]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowDown" });

        Assert.Equal("0", cut.Find("[data-testid=account-menu-signout]").GetAttribute("tabindex"));
        Assert.Equal("-1", cut.Find("[data-testid=account-menu-settings]").GetAttribute("tabindex"));
    }

    private static Microsoft.AspNetCore.Components.Web.KeyboardEventArgs Key(string key, bool repeat = false, bool shift = false) =>
        new() { Key = key, Repeat = repeat, ShiftKey = shift };

    // UI test 2026-12-29, SI-17: Tab left the menu open with the focus on the page body, where Escape did not reach it.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Tab_closes_the_account_menu_and_hands_focus_back(bool shift)
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        var button = RefOf(cut.Find("[data-testid=status-account]"));
        cut.Find("[data-testid=status-account]").Click();

        cut.Find("[data-testid=account-menu-settings]").KeyDown(Key("Tab", shift: shift));

        Assert.Empty(cut.FindAll("[data-testid=account-menu]"));
        Assert.Equal(button, LastFocused());
    }

    // SI-17, as LQ-4 for the other menus: the browser's click for Enter is cancelled (trapMenuKeys), so the menu acts on the key,
    // and the repeats of an Enter that is held after it opened the menu do not run its first item.
    [Theory]
    [InlineData("Enter")]
    [InlineData(" ")]
    public void The_key_runs_the_item_but_its_repeats_do_not(string key)
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        cut.Find("[data-testid=status-account]").Click();

        cut.Find("[data-testid=account-menu-settings]").KeyDown(Key(key, repeat: true));
        Assert.NotNull(cut.Find("[data-testid=account-menu]"));

        cut.Find("[data-testid=account-menu-settings]").KeyDown(Key(key));
        Assert.EndsWith("/settings/account", _ctx.Services.GetRequiredService<NavigationManager>().Uri);
        Assert.Empty(cut.FindAll("[data-testid=account-menu]"));
    }

    // UI test 2026-12-29, CD-3: a press on the menu's edge took the focus from the items, and Escape went nowhere.
    [Fact]
    public void A_press_on_the_menus_edge_or_beside_it_leaves_the_focus_on_the_item()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        cut.Find("[data-testid=status-account]").Click();

        foreach (var place in new[] { "[data-testid=account-menu]", ".akml-menu-scrim" })
            Assert.True(cut.Find(place).HasAttribute("blazor:onmousedown:preventdefault"), place);
    }

    [Fact]
    public void A_click_elsewhere_closes_the_account_menu()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        cut.Find("[data-testid=status-account]").Click();

        cut.Find(".akml-menu-scrim").Click();

        Assert.Empty(cut.FindAll("[data-testid=account-menu]"));
    }

    [Fact]
    public void Going_to_another_page_closes_the_account_menu()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountMenu>();
        cut.Find("[data-testid=status-account]").Click();

        _ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("history");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=account-menu]")));
    }

    // --- Settings › Account -------------------------------------------------------------------------------

    [Fact]
    public void The_account_section_lists_the_sessions_marks_this_one_and_ends_the_others()
    {
        _team.As("alice");
        _admin.Sessions = new[]
        {
            new SessionDto
            {
                Id = "s1", BrowserLabel = "Edge", IsCurrent = true,
                SignedInUtc = new DateTimeOffset(2026, 12, 3, 21, 5, 0, TimeSpan.Zero), LastActiveUtc = new DateTimeOffset(2026, 12, 4, 9, 30, 0, TimeSpan.Zero),
            },
            new SessionDto { Id = "s2", BrowserLabel = "Firefox" },
            new SessionDto { Id = "s3", BrowserLabel = "Safari" },
        };
        var cut = _ctx.Render<AccountSection>();

        Assert.Equal("alice", cut.Find("[data-testid=account-username]").TextContent.Trim());
        Assert.Contains("(This session)", cut.Find("[data-testid=account-session-s1]").TextContent);
        // UI test 2026-12-29 (VA-3): year first, in local time.
        Assert.Equal(LocalTime.Stamp(new DateTimeOffset(2026, 12, 3, 21, 5, 0, TimeSpan.Zero)), cut.FindAll("[data-testid=account-session-s1] td")[2].TextContent);
        Assert.Equal(LocalTime.Stamp(new DateTimeOffset(2026, 12, 4, 9, 30, 0, TimeSpan.Zero)), cut.FindAll("[data-testid=account-session-s1] td")[3].TextContent);
        Assert.Empty(cut.FindAll("[data-testid=account-session-end-s1]"));

        cut.Find("[data-testid=account-session-end-s2]").Click();
        Assert.Equal(new[] { "s2" }, _admin.EndedSessions.Last().Ids);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=account-session-s2]")));

        cut.Find("[data-testid=account-signout-others]").Click();
        Assert.Equal(new[] { "s3" }, _admin.EndedSessions.Last().Ids);
    }

    private static readonly DateTimeOffset SignedIn = new(2026, 12, 3, 21, 5, 0, TimeSpan.Zero);

    private IRenderedComponent<AccountSection> SessionsOf(params string[] others)
    {
        _team.As("alice");
        _admin.Sessions = new[] { new SessionDto { Id = "s1", BrowserLabel = "Edge on Windows", IsCurrent = true } }
            .Concat(others.Select((o, i) => new SessionDto { Id = $"s{i + 2}", BrowserLabel = o, SourceAddress = $"10.0.0.{i + 2}", SignedInUtc = SignedIn }))
            .ToArray();
        return _ctx.Render<AccountSection>();
    }

    // UI test 2026-12-29, SI-6: every button was just "End", and it ended the session without a question or a word after it.
    [Fact]
    public void Ending_a_session_says_which_asks_first_and_confirms_it()
    {
        var cut = SessionsOf("Firefox on Linux", "Safari on macOS");
        var end = cut.Find("[data-testid=account-session-end-s2]");
        Assert.Equal($"End the session on Firefox on Linux, signed in {LocalTime.Stamp(SignedIn)}", end.GetAttribute("aria-label"));

        _dialogs.ConfirmAnswer = _ => false;
        end.Click();
        var question = Assert.Single(_dialogs.Confirms);
        Assert.Contains("Firefox on Linux", question.Message);
        Assert.Contains("10.0.0.2", question.Message);
        Assert.Contains(LocalTime.Stamp(SignedIn), question.Message);
        Assert.True(question.Destructive);
        Assert.Empty(_admin.EndedSessions);

        _dialogs.ConfirmAnswer = _ => true;
        cut.Find("[data-testid=account-session-end-s2]").Click();
        Assert.Equal(new[] { "s2" }, Assert.Single(_admin.EndedSessions).Ids);
        Assert.Equal(("Ended the session on Firefox on Linux.", NotificationKind.Success), Assert.Single(_notifications.Sent));
    }

    [Fact]
    public void A_session_that_ended_meanwhile_is_not_reported_as_ended_here()
    {
        var cut = SessionsOf("Firefox on Linux");
        _dialogs.ConfirmAnswer = _ => { _admin.Sessions = _admin.Sessions[..1]; return true; };

        cut.Find("[data-testid=account-session-end-s2]").Click();

        Assert.Equal(("The session on Firefox on Linux had already ended.", NotificationKind.Info), Assert.Single(_notifications.Sent));
        Assert.Empty(cut.FindAll("[data-testid=account-session-s2]"));
    }

    // The list may be old when the button is pressed: a session that started since is another one "everywhere else".
    [Fact]
    public void Sign_out_everywhere_else_asks_first_and_ends_the_sessions_there_are_now()
    {
        var cut = SessionsOf("Firefox on Linux", "Safari on macOS");
        _dialogs.ConfirmAnswer = _ => false;
        cut.Find("[data-testid=account-signout-others]").Click();
        Assert.Contains("2 other sessions", Assert.Single(_dialogs.Confirms).Message);
        Assert.Empty(_admin.EndedSessions);

        _dialogs.ConfirmAnswer = _ =>
        {
            _admin.Sessions = _admin.Sessions.Append(new SessionDto { Id = "s4", BrowserLabel = "Chrome on Windows" }).ToArray();
            return true;
        };
        cut.Find("[data-testid=account-signout-others]").Click();

        Assert.Equal(new[] { "s2", "s3", "s4" }, Assert.Single(_admin.EndedSessions).Ids);
        Assert.Equal(("Ended 3 other sessions.", NotificationKind.Success), Assert.Single(_notifications.Sent));
        Assert.Empty(cut.FindAll("[data-testid=account-signout-others]"));
    }

    [Fact]
    public void A_second_press_while_a_session_ends_does_nothing()
    {
        var cut = SessionsOf("Firefox on Linux", "Safari on macOS");
        _admin.Gate = new TaskCompletionSource();
        cut.Find("[data-testid=account-session-end-s2]").Click();

        Assert.Equal("true", cut.Find("[data-testid=account-session-end-s3]").GetAttribute("aria-disabled"));
        cut.Find("[data-testid=account-session-end-s3]").Click();
        cut.Find("[data-testid=account-signout-others]").Click();
        Assert.Single(_dialogs.Confirms);

        _admin.Gate.SetResult();
        cut.WaitForAssertion(() => Assert.Null(cut.Find("[data-testid=account-session-end-s3]").GetAttribute("aria-disabled")));
        Assert.Single(_admin.EndedSessions);
    }

    [Fact]
    public void A_list_that_cannot_be_read_again_stays_under_the_message()
    {
        var cut = SessionsOf("Firefox on Linux");
        _admin.Unreachable = "Can't reach the AKML server.";

        cut.Find("[data-testid=account-session-end-s2]").Click();

        Assert.Equal("Can't reach the AKML server.", cut.Find("[data-testid=account-sessions-message]").TextContent);
        Assert.NotNull(cut.Find("[data-testid=account-session-s2]"));
        Assert.Empty(_notifications.Sent);

        _admin.Unreachable = null;
        cut.Find("[data-testid=account-sessions-retry]").Click();
        Assert.Empty(cut.FindAll("[data-testid=account-sessions-message]"));
    }

    [Fact]
    public void The_account_section_opens_the_password_change()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountSection>();

        cut.Find("[data-testid=account-change-password]").Click();

        Assert.NotNull(cut.Find("[data-testid=account-password-form]"));
    }

    private string? LastFocused() =>
        _ctx.JSInterop.Invocations["Blazor._internal.domWrapper.focus"].LastOrDefault().Arguments is { Count: > 0 } args
            && args[0] is ElementReference r ? r.Id : null;

    private static string? RefOf(AngleSharp.Dom.IElement element) => element.GetAttribute("blazor:elementReference");

    private IRenderedComponent<AccountSection> OpenPasswordChange()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountSection>();
        cut.Find("[data-testid=account-change-password]").Click();
        return cut;
    }

    // SI-19: the second press of a double click landed on the form that had just opened, and took the focus to the page body.
    [Fact]
    public void The_second_press_of_a_double_click_on_change_password_is_held()
    {
        OpenPasswordChange();

        Assert.Single(_ctx.JSInterop.Invocations["holdSecondPress"]);
    }

    private static void TypePasswords(IRenderedComponent<AccountSection> cut)
    {
        cut.Find("[data-testid=password-current]").Input("old phrase here");
        cut.Find("[data-testid=password-new]").Input("a long new passphrase");
        cut.Find("[data-testid=password-confirm]").Input("a long new passphrase");
    }

    // UI test 2026-12-29, CA-6: a word in the search box of Settings dropped the passwords that were typed, without a question.
    [Fact]
    public void Typed_passwords_keep_the_section_while_the_settings_are_searched()
    {
        _team.As("alice");
        var holds = new AkmlSql.Web.Services.Settings.SettingsHolds();
        var cut = _ctx.Render<AccountSection>(p => p.AddCascadingValue(holds));
        cut.Find("[data-testid=account-change-password]").Click();
        Assert.Empty(holds.Ids);   // nothing is lost with an empty form
        cut.Find("[data-testid=password-show]").Input(true);
        Assert.Empty(holds.Ids);   // nor by "Show passwords" alone

        TypePasswords(cut);
        Assert.Equal("account", Assert.Single(holds.Ids));

        cut.Find("[data-testid=password-cancel]").Click();
        Assert.Empty(holds.Ids);
        cut.Find("[data-testid=account-change-password]").Click();
        Assert.Empty(holds.Ids);
    }

    // UI test 2026-12-29, SI-19: the form could not be left without changing the password.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cancel_and_Escape_close_the_password_change_and_give_the_focus_back(bool byEscape)
    {
        var cut = OpenPasswordChange();
        TypePasswords(cut);

        if (byEscape) cut.Find("[data-testid=password-new]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        else cut.Find("[data-testid=password-cancel]").Click();

        Assert.Empty(cut.FindAll("[data-testid=account-password-form]"));
        Assert.Equal(RefOf(cut.Find("[data-testid=account-change-password]")), LastFocused());
        Assert.Empty(cut.FindAll("[data-testid=password-changed]"));
        Assert.Empty(_team.PasswordChanges);

        // Opened again it is empty.
        cut.Find("[data-testid=account-change-password]").Click();
        Assert.True(string.IsNullOrEmpty(cut.Find("[data-testid=password-new]").GetAttribute("value")));
    }

    // SI-19 and SI-7: after the change the empty form stayed open with two rules "Not met", the focus on the page body, above a
    // list that still had the sessions the change had just ended.
    [Fact]
    public void After_the_change_the_form_closes_the_message_stays_and_the_sessions_are_read_again()
    {
        var cut = OpenPasswordChange();
        _admin.Sessions = new[] { new SessionDto { Id = "s1", IsCurrent = true } };
        var reads = _admin.Calls.Count(c => c == "SessionList");
        TypePasswords(cut);

        cut.Find("[data-testid=account-password-form] form").Submit();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=account-password-form]")));
        Assert.Equal("Your password was changed. Any other sessions were signed out.", cut.Find("[data-testid=password-changed]").TextContent.Trim());
        var button = cut.Find("[data-testid=account-change-password]");
        Assert.Equal(cut.Find("[data-testid=password-changed]").Id, button.GetAttribute("aria-describedby"));
        cut.WaitForAssertion(() => Assert.Equal(RefOf(button), LastFocused()));
        Assert.Equal(reads + 1, _admin.Calls.Count(c => c == "SessionList"));
        Assert.NotNull(cut.Find("[data-testid=account-session-s1]"));

        // The next change starts without the last one's message.
        button.Click();
        Assert.Empty(cut.FindAll("[data-testid=password-changed]"));
    }

    [Fact]
    public void Cancel_waits_for_a_change_that_is_under_way()
    {
        var pending = new TaskCompletionSource<PasswordChangeResponse>();
        _team.PasswordAnswerAsync = () => pending.Task;
        var cut = OpenPasswordChange();
        TypePasswords(cut);
        cut.Find("[data-testid=account-password-form] form").Submit();

        cut.Find("[data-testid=password-cancel]").Click();
        cut.Find("[data-testid=password-new]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });
        Assert.NotNull(cut.Find("[data-testid=account-password-form]"));

        pending.SetResult(new PasswordChangeResponse { Ok = true });
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=password-changed]")));
    }

    // --- Settings › Team mode ----------------------------------------------------------------------------

    // UI test 2026-12-29, SI-20: the list is inside the alert, or it is no list to a screen reader.
    [Fact]
    public void The_team_mode_problems_are_a_list_inside_the_alert()
    {
        _team.CanManageTeamHere = true;
        var cut = _ctx.Render<TeamModeSection>();
        cut.Find("[data-testid=team-owner-password]").Input("one phrase");
        cut.Find("[data-testid=team-passphrase]").Input("other phrase");

        cut.Find("[data-testid=team-enable-form]").Submit();

        var alert = cut.Find("[data-testid=team-enable-problems]");
        Assert.Equal("DIV", alert.TagName);
        Assert.Equal("alert", alert.GetAttribute("role"));
        Assert.Equal(4, alert.QuerySelector("ul:not([role])")!.QuerySelectorAll("li").Length);   // no username, a short password, two confirmations
    }

    [Fact]
    public void On_the_server_the_team_section_has_the_turn_on_form_with_the_grace_warning()
    {
        _team.CanManageTeamHere = true;
        var cut = _ctx.Render<TeamModeSection>();

        Assert.NotNull(cut.Find("[data-testid=team-enable-form]"));
        Assert.Contains("Running statements get 30 seconds to finish.", cut.Find("[data-testid=team-enable-warning]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=team-enable-unavailable]"));

        cut.Find("[data-testid=team-owner-username]").Input("khamis");
        cut.Find("[data-testid=team-owner-display]").Input("Mohamed Khamis");
        cut.Find("[data-testid=team-owner-password]").Input("owner violet harbor");
        cut.Find("[data-testid=team-owner-password-confirm]").Input("owner violet harbor");
        cut.Find("[data-testid=team-passphrase]").Input("backup passphrase long");
        cut.Find("[data-testid=team-passphrase-confirm]").Input("backup passphrase long");
        cut.Find("[data-testid=team-enable-form]").Submit();

        var sent = Assert.Single(_team.Enables);
        Assert.Equal("khamis", sent.OwnerUsername);
        Assert.Equal("backup passphrase long", sent.BackupPassphrase);
    }

    // UI test 2026-12-29, SI-2: open tabs and AI agents were gone after turning Team mode on, and nothing had said so.
    [Fact]
    public async Task The_turn_on_form_says_what_the_browser_asks_and_what_stays_behind()
    {
        _team.CanManageTeamHere = true;
        var text = _ctx.Render<TeamModeSection>().Find("[data-testid=team-enable-stays]").TextContent;
        Assert.Contains("asks whether to bring its open query tabs", text);
        Assert.Contains("AI agents are not brought along", text);

        await _userData.SaveLegacyImportAsync(new LegacyImportRecord { Decision = LegacyImportRecord.Declined, UserId = "u" });

        text = _ctx.Render<TeamModeSection>().Find("[data-testid=team-enable-stays]").TextContent;
        Assert.Contains("is not asked again", text);
        Assert.Contains("Save a query you need to a file first.", text);
    }

    // SI-2: after an import that stopped half way the form said that nothing is asked again, and then the question came back.
    [Fact]
    public async Task The_turn_on_form_says_that_a_half_import_goes_on()
    {
        _team.CanManageTeamHere = true;
        await _userData.SaveLegacyImportAsync(new LegacyImportRecord { Decision = LegacyImportRecord.InProgress, UserId = "u", UserDb = "AkmlSqlWeb.u.0123456789abcdef" });

        var text = _ctx.Render<TeamModeSection>().Find("[data-testid=team-enable-stays]").TextContent;

        Assert.Contains("stopped half way", text);
        Assert.Contains("goes on when that person signs in here again", text);
        Assert.DoesNotContain("is not asked again", text);
    }

    // UI test 2026-12-29, SI-9: before the server had said which form it is, the first-time form stood there and could be sent.
    [Fact]
    public void Until_the_server_said_which_form_it_is_there_is_none()
    {
        _team.CanManageTeamHere = true;
        _admin.Status = new TeamStatusResponse { Ok = false };
        var cut = _ctx.Render<TeamModeSection>();

        Assert.Empty(cut.FindAll("[data-testid=team-enable-form]"));
        Assert.Equal("alert", cut.Find("[data-testid=team-section-error]").GetAttribute("role"));

        _admin.Status = new TeamStatusResponse { Ok = true, State = TeamStates.Off, OwnerUsername = "khamis", Supported = true };
        cut.Find("[data-testid=team-section-retry]").Click();

        cut.WaitForAssertion(() => Assert.Contains("Owner password (khamis)", cut.Find("[data-testid=team-enable-form]").TextContent));
        Assert.Empty(cut.FindAll("[data-testid=team-passphrase]"));
    }

    // SI-9: a server that never answers left "Loading…" there for good.
    [Fact]
    public async Task A_server_that_does_not_answer_gives_an_error_and_a_retry()
    {
        _team.CanManageTeamHere = true;
        var never = _admin.Gate = new TaskCompletionSource();
        var cut = _ctx.Render<TeamModeSection>(p => p.Add(x => x.AnswerWindow, TimeSpan.FromMilliseconds(50)));

        cut.WaitForAssertion(() => Assert.Equal("The state of Team mode could not be read.", cut.Find("[data-testid=team-section-error]").TextContent), TimeSpan.FromSeconds(10));

        // A late answer is no longer waited for: the person asks again.
        never.SetResult();
        _admin.Gate = null;
        await cut.InvokeAsync(() => cut.Find("[data-testid=team-section-retry]").Click());
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid=team-enable-form]")), TimeSpan.FromSeconds(10));
    }

    // SI-9: the username is the other half of this message.
    [Fact]
    public void Another_username_answers_that_the_password_holds_the_username()
    {
        _team.CanManageTeamHere = true;
        var cut = _ctx.Render<TeamModeSection>();
        cut.Find("[data-testid=team-owner-username]").Input("khamis");
        cut.Find("[data-testid=team-owner-password]").Input("khamis1");
        cut.Find("[data-testid=team-owner-password-confirm]").Input("other");
        cut.Find("[data-testid=team-enable-form]").Submit();
        Assert.Equal("Use at least 12 characters. Don't include your username.", cut.Find("[data-testid=team-problem-password]").TextContent);

        cut.Find("[data-testid=team-owner-username]").Input("olivia");

        Assert.Equal("Use at least 12 characters.", cut.Find("[data-testid=team-problem-password]").TextContent);
    }

    [Fact]
    public void Elsewhere_the_team_section_says_where_to_turn_it_on()
    {
        _team.CanManageTeamHere = false;
        var cut = _ctx.Render<TeamModeSection>();

        Assert.Equal("Turn on Team mode from a browser on the AKML server itself, or with the support tool.",
            cut.Find("[data-testid=team-enable-unavailable]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid=team-enable-form]"));
    }

    [Fact]
    public void Turning_on_again_needs_only_the_owner_password()
    {
        _team.CanManageTeamHere = true;
        _admin.Status = new TeamStatusResponse { Ok = true, State = TeamStates.Off, OwnerUsername = "khamis", Supported = true };
        var cut = _ctx.Render<TeamModeSection>();

        Assert.Empty(cut.FindAll("[data-testid=team-passphrase]"));
        cut.Find("[data-testid=team-owner-password]").Input("owner violet harbor");
        cut.Find("[data-testid=team-enable-form]").Submit();

        var sent = Assert.Single(_team.Enables);
        Assert.Null(sent.OwnerUsername);
        Assert.Null(sent.BackupPassphrase);
    }

    // UI test 2026-12-29, SI-9 and SI-20: one press names every problem with its box, in a list that stays a list, and the first
    // of the boxes gets the focus.
    [Fact]
    public void Mismatched_confirmations_are_refused_here_with_everything_else_that_is_wrong()
    {
        _team.CanManageTeamHere = true;
        var ui = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var cut = _ctx.Render<TeamModeSection>();
        cut.Find("[data-testid=team-owner-username]").Input("my boss");
        cut.Find("[data-testid=team-owner-password]").Input("one phrase");
        cut.Find("[data-testid=team-owner-password-confirm]").Input("other phrase");
        cut.Find("[data-testid=team-passphrase]").Input("abc");

        cut.Find("[data-testid=team-enable-form]").Submit();

        Assert.Empty(_team.Enables);
        var alert = cut.Find("[data-testid=team-enable-problems]");
        Assert.Equal("alert", alert.GetAttribute("role"));
        Assert.Equal(new[]
        {
            "Owner username: " + AccountFieldTexts.UsernameRule,
            "Password: Use at least 12 characters.", "The passwords don't match.",
            "Backup passphrase: Use a passphrase of at least 12 characters.", "The passphrases don't match.",
        }, alert.QuerySelectorAll("ul > li").Select(li => li.TextContent));
        foreach (var box in new[] { "team-owner-username", "team-owner-password", "team-owner-password-confirm", "team-passphrase", "team-passphrase-confirm" })
        {
            var input = cut.Find($"[data-testid={box}]");
            Assert.Equal("true", input.GetAttribute("aria-invalid"));
            Assert.All(input.GetAttribute("aria-describedby")!.Split(' '), id => Assert.NotNull(cut.Find("#" + id)));
        }
        // On screen each stands at its box; the list is there for a screen reader only.
        Assert.Contains("akml-visually-hidden", alert.ClassName);
        Assert.Equal("Use at least 12 characters.", cut.Find("[data-testid=team-problem-password]").TextContent);
        Assert.True(cut.Find("[data-testid=team-username-rule]").HasAttribute("hidden"));   // the same words, now as the problem
        Assert.Null(cut.Find("[data-testid=team-owner-display]").GetAttribute("aria-invalid"));
        Assert.Single(ui.Invocations["focusFirstInvalid"]);

        // Typing in a box answers what was said about it.
        cut.Find("[data-testid=team-owner-password-confirm]").Input("one phrase");
        Assert.Null(cut.Find("[data-testid=team-owner-password-confirm]").GetAttribute("aria-invalid"));
        Assert.DoesNotContain("The passwords don't match.", cut.Find("[data-testid=team-enable-problems]").TextContent);
    }

    [Fact]
    public void What_the_engine_refuses_marks_its_box_too()
    {
        _team.CanManageTeamHere = true;
        _team.EnableAnswer = () => new TeamEnableResponse
        {
            Ok = false, Problems = new[] { "This password is too common. Choose another one.", "Something about no box." }, ProblemFields = new[] { TeamEnableFields.Password, "" },
        };
        var cut = _ctx.Render<TeamModeSection>();

        cut.Find("[data-testid=team-enable-form]").Submit();
        Assert.Empty(_team.Enables);   // an empty password never leaves the page
        Assert.Equal("Use at least 12 characters.", cut.Find("[data-testid=team-problem-password]").TextContent);

        cut.Find("[data-testid=team-owner-password]").Input("short");
        cut.Find("[data-testid=team-owner-password-confirm]").Input("short");
        cut.Find("[data-testid=team-enable-form]").Submit();   // no mismatch, which only the page sees: the engine names it all

        Assert.Single(_team.Enables);
        Assert.Equal(new[] { "Password: This password is too common. Choose another one.", "Something about no box." },
            cut.Find("[data-testid=team-enable-problems]").QuerySelectorAll("li").Select(li => li.TextContent));
        Assert.Equal("true", cut.Find("[data-testid=team-owner-password]").GetAttribute("aria-invalid"));
        Assert.Null(cut.Find("[data-testid=team-passphrase]").GetAttribute("aria-invalid"));
        Assert.Contains("too common", cut.Find("[data-testid=team-problem-password]").TextContent);
        Assert.DoesNotContain("akml-visually-hidden", cut.Find("[data-testid=team-enable-problems]").ClassName);   // one is about no box
    }

    [Fact]
    public void The_rules_of_the_turn_on_form_stand_beside_the_boxes_and_follow_the_typing()
    {
        _team.CanManageTeamHere = true;
        var cut = _ctx.Render<TeamModeSection>();
        IEnumerable<string> Open(string rules) => cut.Find($"[data-testid={rules}]").QuerySelectorAll("li.akml-rule-open").Select(li => li.TextContent.Trim());

        Assert.Equal(new[] { "At least 12 characters", "Not the username", "Both passwords match" }, Open("team-password-rules"));
        Assert.Equal(new[] { "At least 12 characters", "Both passphrases match" }, Open("team-passphrase-rules"));
        Assert.StartsWith("Use 3 to 64 characters", cut.Find("[data-testid=team-username-rule]").TextContent);

        cut.Find("[data-testid=team-owner-username]").Input("khamis");
        cut.Find("[data-testid=team-owner-password]").Input("khamis violet harbor");
        cut.Find("[data-testid=team-owner-password-confirm]").Input("khamis violet harbor");
        Assert.Equal(new[] { "Not the username" }, Open("team-password-rules"));
    }

    // An empty or a repeated wrong password would count towards the lock of the owner's account.
    [Fact]
    public void Turning_on_again_never_sends_an_empty_password_and_empties_a_wrong_one()
    {
        _team.CanManageTeamHere = true;
        _admin.Status = new TeamStatusResponse { Ok = true, State = TeamStates.Off, OwnerUsername = "khamis", Supported = true };
        _team.EnableAnswer = () => new TeamEnableResponse { Ok = false, Problems = new[] { "The owner password is not correct." }, ProblemFields = new[] { TeamEnableFields.Password } };
        var cut = _ctx.Render<TeamModeSection>();

        cut.Find("[data-testid=team-enable-form]").Submit();
        Assert.Empty(_team.Enables);
        Assert.Equal("Enter the owner's password.", cut.Find("[data-testid=team-enable-problems]").TextContent.Trim());

        cut.Find("[data-testid=team-owner-password]").Input("wrong violet harbor");
        cut.Find("[data-testid=team-enable-form]").Submit();
        Assert.Equal("The owner password is not correct.", cut.Find("[data-testid=team-enable-problems]").TextContent.Trim());
        Assert.True(string.IsNullOrEmpty(cut.Find("[data-testid=team-owner-password]").GetAttribute("value")));
        cut.Find("[data-testid=team-enable-form]").Submit();
        Assert.Single(_team.Enables);
    }

    [Fact]
    public void The_turn_on_button_takes_no_second_press_and_keeps_its_focus()
    {
        _team.CanManageTeamHere = true;
        _admin.Status = new TeamStatusResponse { Ok = true, State = TeamStates.Off, OwnerUsername = "khamis", Supported = true };
        var cut = _ctx.Render<TeamModeSection>();
        cut.Find("[data-testid=team-owner-password]").Input("owner violet harbor");

        cut.Find("[data-testid=team-enable-form]").Submit();
        var button = cut.Find("[data-testid=team-enable]");
        Assert.Equal("true", button.GetAttribute("aria-disabled"));   // turned on: the page is about to reload
        Assert.False(button.HasAttribute("disabled"));
        cut.Find("[data-testid=team-enable-form]").Submit();

        Assert.Single(_team.Enables);
    }

    // UI test 2026-12-29: on a slow link the address of this section showed General, and stayed there when the server answered.
    [Fact]
    public void The_address_of_the_Team_section_opens_it_once_the_server_has_answered()
    {
        using var host = new Settings.SettingsPageHost();
        var team = new FakeTeamAccount { IsSupported = false, CanManageTeamHere = true };
        host.Ctx.Services.AddSingleton<ITeamAccount>(team);
        host.Ctx.Services.AddSingleton<ITeamAdminClient>(_admin);
        host.Ctx.Services.AddSingleton<IBrowserUserData>(_userData);
        var cut = host.Open("settings/team");
        Assert.NotNull(cut.Find("[data-testid=settings-section-general]"));

        team.IsSupported = true;
        team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("[data-testid=settings-section-team]")));
        Assert.NotNull(cut.Find("[data-testid=settings-nav-team]"));
    }

    // --- navigation ---------------------------------------------------------------------------------------

    [Fact]
    public void The_administration_place_shows_only_for_an_administrator_permission()
    {
        _team.As("dev", TeamPermissions.RunRead, TeamPermissions.FoldersShare);
        var cut = _ctx.Render<NavMenu>();
        Assert.Empty(cut.FindAll("[data-testid=nav-admin]"));

        _team.As("admin", TeamPermissions.UsersManage);
        _team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.Equal("Administration", cut.Find("[data-testid=nav-admin]").TextContent.Trim()));
    }

    // --- Connections ---------------------------------------------------------------------------------------

    [Fact]
    public void The_connections_section_hides_paired_browsers_with_team_mode_on()
    {
        using var host = new SettingsPageHost();
        var team = new FakeTeamAccount().As("khamis", TeamPermissions.All.ToArray());
        host.Ctx.Services.AddSingleton<ITeamAccount>(team);
        host.Ctx.Services.AddSingleton<ITeamAdminClient>(new FakeTeamAdminClient());

        var cut = host.Open("settings/connections");

        Assert.Empty(cut.FindAll("[data-testid=paired-browsers]"));
        Assert.NotNull(cut.Find("[data-testid=settings-nav-account]"));
    }

    [Fact]
    public void Without_team_mode_settings_lists_team_mode_and_not_account()
    {
        using var host = new SettingsPageHost();
        host.Ctx.Services.AddSingleton<ITeamAccount>(new FakeTeamAccount { IsSupported = true });
        host.Ctx.Services.AddSingleton<ITeamAdminClient>(new FakeTeamAdminClient());
        host.Ctx.Services.AddSingleton<IBrowserUserData>(_userData);

        var cut = host.Open("settings/team");

        Assert.NotNull(cut.Find("[data-testid=settings-nav-team]"));
        Assert.NotNull(cut.Find("[data-testid=team-section]"));
        Assert.Empty(cut.FindAll("[data-testid=settings-nav-account]"));
    }

    [Fact]
    public void An_engine_without_team_mode_lists_neither_team_section()
    {
        using var host = new SettingsPageHost();
        host.Ctx.Services.AddSingleton<ITeamAccount>(new FakeTeamAccount { IsSupported = false });

        var cut = host.Open("settings/team");

        Assert.Empty(cut.FindAll("[data-testid=settings-nav-team]"));
        Assert.Empty(cut.FindAll("[data-testid=settings-nav-account]"));
        Assert.NotNull(cut.Find("[data-testid=settings-section-general]"));
    }
}
