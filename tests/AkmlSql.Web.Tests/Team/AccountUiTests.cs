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
    private readonly FakeDialogService _dialogs = new();

    public AccountUiTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<ITeamAccount>(_team);
        _ctx.Services.AddSingleton<ITeamAdminClient>(_admin);
        _ctx.Services.AddSingleton<IDialogService>(_dialogs);
    }

    public void Dispose() => _ctx.Dispose();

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
            new SessionDto { Id = "s1", BrowserLabel = "Edge", IsCurrent = true },
            new SessionDto { Id = "s2", BrowserLabel = "Firefox" },
            new SessionDto { Id = "s3", BrowserLabel = "Safari" },
        };
        var cut = _ctx.Render<AccountSection>();

        Assert.Equal("alice", cut.Find("[data-testid=account-username]").TextContent.Trim());
        Assert.Contains("(This session)", cut.Find("[data-testid=account-session-s1]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=account-session-end-s1]"));

        cut.Find("[data-testid=account-session-end-s2]").Click();
        Assert.Equal(new[] { "s2" }, _admin.EndedSessions.Last().Ids);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=account-session-s2]")));

        cut.Find("[data-testid=account-signout-others]").Click();
        Assert.Equal(new[] { "s3" }, _admin.EndedSessions.Last().Ids);
    }

    [Fact]
    public void The_account_section_opens_the_password_change()
    {
        _team.As("alice");
        var cut = _ctx.Render<AccountSection>();

        cut.Find("[data-testid=account-change-password]").Click();

        Assert.NotNull(cut.Find("[data-testid=account-password-form]"));
    }

    // --- Settings › Team mode ----------------------------------------------------------------------------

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

    [Fact]
    public void Mismatched_confirmations_are_refused_here()
    {
        _team.CanManageTeamHere = true;
        var cut = _ctx.Render<TeamModeSection>();
        cut.Find("[data-testid=team-owner-password]").Input("one phrase");
        cut.Find("[data-testid=team-owner-password-confirm]").Input("other phrase");

        cut.Find("[data-testid=team-enable-form]").Submit();

        Assert.Contains("The passwords don't match.", cut.Find("[data-testid=team-enable-problems]").TextContent);
        Assert.Empty(_team.Enables);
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
