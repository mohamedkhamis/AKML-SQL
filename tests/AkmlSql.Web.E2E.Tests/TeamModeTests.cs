using System.Diagnostics;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;
using BrowserSession = AkmlSql.Web.E2E.Tests.EngineServedBrowser;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Spec 048 (T050, quickstart V1–V11): Team mode in a real browser against a sandbox engine that also serves the page (the
/// Service hosting, so the page's engine is its own origin). Data is seeded through <see cref="TeamTestClient"/>; the support
/// tool runs against the sandbox config. Needs Debug builds of AkmlSql.Web and AkmlSql.Engine.
/// </summary>
[Collection("Engine served web")]
public sealed class TeamModeTests(ITestOutputHelper output)
{
    private const string Owner = "khamis";
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long enough";
    private const string Temporary = "Temporary7Harbor9";
    private const string AnaPassword = "violet river lantern";   // contains neither "ana" nor "ben"

    private static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 60_000 };

    // --- V1: never on ------------------------------------------------------------------------------------

    [Fact]
    public async Task V1_never_on_the_workspace_is_as_before_and_settings_offers_the_turn_on_form()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartAsync(webRoot: bundle.Root);
        await using var session = await BrowserSession.OpenAsync(engine);

        await Assertions.Expect(session.Page.GetByTestId("status-pill")).ToContainTextAsync("Live", new() { Timeout = 60_000 });
        await session.Page.GotoAsync(session.Origin + "/settings/team");
        await Assertions.Expect(session.Page.GetByTestId("team-enable-form")).ToBeVisibleAsync(Slow);
        Assert.Equal(0, await session.Page.GetByTestId("signin-page").CountAsync());
    }

    [Fact]
    public async Task V1_a_remote_browser_is_told_where_to_turn_team_mode_on()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartAsync(webRoot: bundle.Root, remote: true);
        await using var session = await BrowserSession.OpenAsync(engine, "/settings/team");

        await Assertions.Expect(session.Page.GetByTestId("team-enable-unavailable")).ToBeVisibleAsync(Slow);
        Assert.Equal(0, await session.Page.GetByTestId("team-enable-form").CountAsync());
    }

    // --- V2: turning on --------------------------------------------------------------------------------

    [Fact]
    public async Task V2_turning_on_signs_the_enabler_in_as_the_owner_and_sends_the_other_browser_to_sign_in()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartAsync(webRoot: bundle.Root);
        await using var other = await BrowserSession.OpenAsync(engine);
        await Assertions.Expect(other.Page.GetByTestId("status-pill")).ToContainTextAsync("Live", new() { Timeout = 60_000 });
        await using var enabler = await BrowserSession.OpenAsync(engine, "/settings/team");

        var page = enabler.Page;
        var clock = Stopwatch.StartNew();
        await TurnOnAsync(page);

        await Assertions.Expect(page.GetByTestId("status-account")).ToContainTextAsync("Mohamed Khamis", new() { Timeout = 60_000 });
        await Assertions.Expect(other.Page.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(other.Page.GetByTestId("signin-reason")).ToContainTextAsync("Team mode was turned on");
        output.WriteLine($"SC-001: turned on and signed in as the owner in {clock.Elapsed.TotalSeconds:0.0} s.");
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        await admin.CreateUserAsync("ana", Temporary, BuiltInRoles.Analyst);
        await other.SignInAsync("ana", Temporary);
        await Assertions.Expect(other.Page.GetByTestId("password-change-page")).ToBeVisibleAsync(Slow);
        output.WriteLine($"SC-001: enable click, account creation and the other browser's first sign-in in {clock.Elapsed.TotalSeconds:0.0} s (two local contexts; physical LAN check is V24).");
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(5));
    }

    /// <summary>
    /// UI test 2026-12-29, SI-2: the queries that were open when Team mode is turned on are offered with their text. After Import
    /// the query is open in the owner's own tabs, also after a reload, and the question does not come back.
    /// </summary>
    [Fact]
    public async Task V2_a_query_typed_before_team_mode_is_offered_and_open_after_the_import()
    {
        const string typed = "SELECT 'typed before Team mode' AS Kept;";
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartAsync(webRoot: bundle.Root);
        await using var session = await BrowserSession.OpenAsync(engine);
        var page = session.Page;
        await session.TypeInEditorAsync(typed);
        await session.WaitForSavedTabAsync("typed before Team mode");

        await page.GotoAsync(session.Origin + "/settings/team");
        await TurnOnAsync(page);
        await Assertions.Expect(page.GetByTestId("status-account")).ToContainTextAsync("Mohamed Khamis", new() { Timeout = 60_000 });
        await session.DismissFirstSignInNoticeAsync();

        var question = page.GetByTestId("legacy-import-dialog");
        await Assertions.Expect(question).ToBeVisibleAsync(Slow);
        await Assertions.Expect(question).ToContainTextAsync("1 open query tab with its text: SQLQuery1");
        await page.GetByTestId("legacy-import-accept").ClickAsync();
        await Assertions.Expect(question).ToHaveCountAsync(0, new() { Timeout = 60_000 });

        var editor = page.Locator("[data-testid='sql-editor'] .cm-content");
        for (var visit = 0; visit < 2; visit++)   // the second visit is a reload: the tab was saved in the owner's own records
        {
            await page.GotoAsync(session.Origin + "/");
            var tab = page.GetByTestId("doc-tab").Filter(new() { HasText = "SQLQuery" });
            await Assertions.Expect(tab.First).ToBeVisibleAsync(Slow);
            for (var i = 0; i < await tab.CountAsync() && !(await editor.InnerTextAsync()).Contains(typed, StringComparison.Ordinal); i++)
            {
                await tab.Nth(i).ClickAsync();
                await Task.Delay(300);
            }
            await Assertions.Expect(editor).ToContainTextAsync(typed);
            await session.WaitForSavedTabAsync("typed before Team mode");
        }
        await Assertions.Expect(question).ToHaveCountAsync(0);
    }

    private static async Task TurnOnAsync(IPage page)
    {
        await Assertions.Expect(page.GetByTestId("team-enable-form")).ToBeVisibleAsync(Slow);
        await page.GetByTestId("team-owner-username").FillAsync(Owner);
        await page.GetByTestId("team-owner-display").FillAsync("Mohamed Khamis");
        await page.GetByTestId("team-owner-password").FillAsync(OwnerPassword);
        await page.GetByTestId("team-owner-password-confirm").FillAsync(OwnerPassword);
        await page.GetByTestId("team-passphrase").FillAsync(Passphrase);
        await page.GetByTestId("team-passphrase-confirm").FillAsync(Passphrase);
        await page.GetByTestId("team-enable").ClickAsync();
    }

    // --- V3: signed out --------------------------------------------------------------------------------

    [Fact]
    public async Task V3_signed_out_every_address_shows_only_the_sign_in_page()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var session = await BrowserSession.OpenAsync(engine);

        foreach (var address in new[] { "/", "/settings", "/history", "/admin" })
        {
            await session.Page.GotoAsync(session.Origin + address);
            await Assertions.Expect(session.Page.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);
            Assert.Equal(0, await session.Page.Locator("nav.akml-nav").CountAsync());
            Assert.Equal(0, await session.Page.GetByTestId("sql-editor").CountAsync());
            Assert.Equal(0, await session.Page.GetByTestId("status-pill").CountAsync());
            Assert.Equal("Sign in — AKML SQL", await session.Page.TitleAsync());
        }
    }

    // --- V4, V5: a new user, the policy, lockout --------------------------------------------------------

    [Fact]
    public async Task V4_a_new_user_must_change_the_temporary_password_then_sees_the_first_sign_in_notice()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        string? sharedId = null;
        await using (var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword))
        {
            await admin.CreateUserAsync("ana", Temporary, BuiltInRoles.Analyst);
            if (PgWebSession.Configured() is { } pg)
            {
                var created = await admin.SendAsync<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
                    new() { Action = SharedConnectionAdminActions.Create, NewPassword = pg.Password,
                        Connection = new() { Name = "First query", Kind = ConnectionKinds.PostgreSql, Server = pg.Host, Port = pg.Port,
                            DefaultDatabase = "postgres", Login = pg.User, AuthMode = SharedConnectionAuthModes.Sql } });
                Assert.True(created.Ok, created.Message); sharedId = Assert.Single(created.Connections).Id;
                Assert.True((await admin.SendAsync<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
                    new() { Action = SharedConnectionAdminActions.SetGrants, ConnectionId = sharedId,
                        Grants = new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Level = GrantLevels.Read } } })).Ok);
            }
        }
        await using var session = await BrowserSession.OpenAsync(engine, "/signin");
        var signInForm = session.Page.GetByTestId("signin-page").Locator("form");
        await Assertions.Expect(signInForm).ToBeVisibleAsync(Slow);
        var signInWidth = (await signInForm.BoundingBoxAsync())!.Width;

        var clock = Stopwatch.StartNew();
        await session.SignInAsync("ana", Temporary);
        var page = session.Page;
        await Assertions.Expect(page.GetByTestId("password-change-page")).ToBeVisibleAsync(Slow);
        var changeForm = page.GetByTestId("password-change-page").Locator("form");
        Assert.Equal(signInWidth, (await changeForm.BoundingBoxAsync())!.Width);

        await ChangePasswordAsync(page, Temporary, "short");
        await Assertions.Expect(page.GetByTestId("password-problems")).ToContainTextAsync("Use at least 12 characters.");
        await ChangePasswordAsync(page, Temporary, "ana ana ana ana ana");
        await Assertions.Expect(page.GetByTestId("password-problems")).ToContainTextAsync("Don't include your username.");
        await ChangePasswordAsync(page, Temporary, "unbelievable");
        await Assertions.Expect(page.GetByTestId("password-problems")).ToContainTextAsync("This password is too common.");

        await ChangePasswordAsync(page, Temporary, AnaPassword);
        await Assertions.Expect(page.GetByTestId("first-signin-notice")).ToBeVisibleAsync(Slow);
        await page.GetByTestId("first-signin-ok").ClickAsync();
        await Assertions.Expect(page.GetByTestId("status-account")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(page.GetByTestId("sql-editor")).ToBeVisibleAsync(Slow);
        Assert.Equal(0, await page.GetByTestId("signin-page").CountAsync());
        output.WriteLine($"SC-002: first sign-in and password change in {clock.Elapsed.TotalSeconds:0.0} s.");
        if (sharedId != null)
        {
            await page.GetByTestId("status-connection").ClickAsync();
            await page.GetByTestId($"conn-shared-{sharedId}").ClickAsync();
            await page.GetByTestId("conn-connect-btn").ClickAsync();
            await Assertions.Expect(page.GetByTestId("connection-manager")).Not.ToBeVisibleAsync(Slow);
            await session.TypeInEditorAsync("SELECT 1 AS first_query;");
            await page.GetByTestId("execute-button").ClickAsync();
            await Assertions.Expect(page.Locator("[data-testid='results-pane'] [data-testid='results-cell-0-0']")).ToHaveTextAsync("1", new() { Timeout = 60_000 });
            output.WriteLine($"SC-002: first sign-in, password-policy attempts, connection and first query in {clock.Elapsed.TotalSeconds:0.0} s.");
            Assert.True(clock.Elapsed < TimeSpan.FromMinutes(2));
        }
    }

    [Fact]
    public async Task V5_five_wrong_passwords_lock_without_saying_why_and_an_administrator_unlocks()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        var ana = await admin.CreateUserAsync("ana", Temporary, BuiltInRoles.Analyst);
        await using var session = await BrowserSession.OpenAsync(engine);

        for (var i = 0; i < 5; i++)
        {
            await session.TrySignInAsync("ana", "wrong password " + i);
            await Assertions.Expect(session.Page.GetByTestId("signin-error"))
                .ToHaveTextAsync("The username or password is not correct, or the account cannot sign in now.", new() { Timeout = 30_000 });
        }
        await session.TrySignInAsync("ana", Temporary);
        await Assertions.Expect(session.Page.GetByTestId("signin-error"))
            .ToHaveTextAsync("The username or password is not correct, or the account cannot sign in now.", new() { Timeout = 30_000 });
        Assert.NotNull((await admin.UsersAsync(new UserAdminRequest { Action = UserAdminActions.Get, UserId = ana.Id })).Users.Single().LockedUntilUtc);

        Assert.True((await admin.UsersAsync(new UserAdminRequest { Action = UserAdminActions.Unlock, UserId = ana.Id })).Ok);
        await session.SignInAsync("ana", Temporary);
        await Assertions.Expect(session.Page.GetByTestId("password-change-page")).ToBeVisibleAsync(Slow);
    }

    // --- V6, V7: sessions ended by an administrator ------------------------------------------------------

    [Fact]
    public async Task V6_disabling_a_signed_in_user_shows_their_browser_the_sign_in_page_within_5_seconds()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        var ana = await ReadyUserAsync(admin, engine, "ana");
        await using var session = await BrowserSession.OpenAsync(engine);
        await session.SignInAsync("ana", AnaPassword);
        await Assertions.Expect(session.Page.GetByTestId("status-account")).ToBeVisibleAsync(Slow);

        var clock = Stopwatch.StartNew();
        Assert.True((await admin.UsersAsync(new UserAdminRequest { Action = UserAdminActions.Disable, UserId = ana.Id })).Ok);

        await Assertions.Expect(session.Page.GetByTestId("signin-page")).ToBeVisibleAsync(new() { Timeout = 5_000 });
        output.WriteLine($"SC-005: the disabled user's browser showed the sign-in page {clock.ElapsedMilliseconds} ms after the disable.");
    }

    [Fact]
    public async Task V7_sign_out_everywhere_and_the_tabs_and_unsaved_text_come_back_after_signing_in()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        var ana = await ReadyUserAsync(admin, engine, "ana");
        await using var session = await BrowserSession.OpenAsync(engine);
        await session.SignInAsync("ana", AnaPassword);
        await Assertions.Expect(session.Page.GetByTestId("sql-editor")).ToBeVisibleAsync(Slow);
        await session.TypeInEditorAsync("SELECT 'ana unsaved text 048';");
        await session.WaitForSavedTabAsync("ana unsaved text 048");

        Assert.True((await admin.UsersAsync(new UserAdminRequest { Action = UserAdminActions.SignOutEverywhere, UserId = ana.Id })).Ok);
        await Assertions.Expect(session.Page.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);

        await session.SignInAsync("ana", AnaPassword);
        await Assertions.Expect(session.Page.Locator("[data-testid='sql-editor'] .cm-content")).ToContainTextAsync("ana unsaved text 048", new() { Timeout = 60_000 });
    }

    // --- V8: one browser, two users ------------------------------------------------------------------------

    [Fact]
    public async Task V8_another_user_on_the_same_browser_sees_none_of_the_first_users_work_and_removing_data_deletes_it()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        await ReadyUserAsync(admin, engine, "ana");
        await ReadyUserAsync(admin, engine, "ben");
        await using var session = await BrowserSession.OpenAsync(engine);

        await session.SignInAsync("ana", AnaPassword);
        await Assertions.Expect(session.Page.GetByTestId("sql-editor")).ToBeVisibleAsync(Slow);
        await session.TypeInEditorAsync("SELECT 'only for ana 048';");
        await session.WaitForSavedTabAsync("only for ana 048");
        var anaDatabase = await session.UserDatabaseAsync();
        Assert.StartsWith("AkmlSqlWeb.u.", anaDatabase);
        await session.SignOutAsync();

        await session.SignInAsync("ben", AnaPassword);
        await Assertions.Expect(session.Page.GetByTestId("sql-editor")).ToBeVisibleAsync(Slow);
        Assert.DoesNotContain("only for ana 048", await session.Page.Locator("[data-testid='sql-editor'] .cm-content").InnerTextAsync());
        Assert.NotEqual(anaDatabase, await session.UserDatabaseAsync());
        await session.SignOutAsync();

        await session.SignInAsync("ana", AnaPassword);
        await Assertions.Expect(session.Page.GetByTestId("status-account")).ToBeVisibleAsync(Slow);
        await session.Page.GetByTestId("status-account").ClickAsync();
        await session.Page.GetByTestId("account-menu-signout-remove").ClickAsync();
        await session.Page.GetByTestId("account-remove-confirm").ClickAsync();
        await Assertions.Expect(session.Page.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);
        Assert.DoesNotContain(anaDatabase, await session.DatabasesAsync());
    }

    [Theory]
    [InlineData("ana")]
    [InlineData("ben")]
    public async Task Signing_out_one_tab_keeps_it_signed_out_across_reload_and_preserves_the_newer_session(string secondUser)
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        await ReadyUserAsync(admin, engine, "ana");
        if (secondUser != "ana") await ReadyUserAsync(admin, engine, secondUser);
        await using var ana = await BrowserSession.OpenAsync(engine);
        await Assertions.Expect(ana.Page.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);
        var second = await ana.Page.Context.NewPageAsync();
        await second.GotoAsync(ana.Origin);
        await Assertions.Expect(second.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);

        const string reserve = """
            async name => (await import('./js/akml-indexeddb.js')).compareExchange('teamAuth', 'test:contention', null, name)
            """;
        var writes = await Task.WhenAll(ana.Page.EvaluateAsync<bool>(reserve, "ana"), second.EvaluateAsync<bool>(reserve, "ben"));
        Assert.Single(writes, won => won);

        var accountTimeout = new LocatorAssertionsToHaveAttributeOptions { Timeout = 60_000 };
        // Typed first: a tab with an empty password follows the sign-in of the other one (UI test 2026-12-29, CD-2).
        await second.GetByTestId("signin-username").FillAsync(secondUser);
        await second.GetByTestId("signin-password").FillAsync(AnaPassword);
        await ana.SignInAsync("ana", AnaPassword);
        await Assertions.Expect(ana.Page.GetByTestId("status-account")).ToHaveAttributeAsync("title", "Signed in as ana", accountTimeout);
        await Assertions.Expect(second.GetByTestId("signin-elsewhere")).ToHaveTextAsync("Another tab of this browser is signed in as ana.", new() { Timeout = 15_000 });
        await second.GetByTestId("signin-submit").ClickAsync();
        await Assertions.Expect(second.GetByTestId("status-account")).ToHaveAttributeAsync("title", "Signed in as " + secondUser, accountTimeout);
        await ana.SignOutAsync();
        await ana.Page.ReloadAsync();
        await Assertions.Expect(ana.Page.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);
        Assert.Null(await ana.UserDatabaseAsync());
        Assert.True(await second.EvaluateAsync<bool>("""
            async username => {
                const db = await import('./js/akml-indexeddb.js');
                const engine = await db.get('connections', '_active');
                const record = JSON.parse(await db.get('teamAuth', 'engine:' + engine));
                return !db.isTabSignedOut() && record.username === username && !!record.wrappedToken;
            }
            """, secondUser), "The second tab must retain its own remembered sign-in.");
        await second.ReloadAsync();
        await Assertions.Expect(second.GetByTestId("status-account")).ToHaveAttributeAsync("title", "Signed in as " + secondUser, accountTimeout);
        await ana.SignInAsync("ana", AnaPassword);
        await Assertions.Expect(ana.Page.GetByTestId("status-account")).ToHaveAttributeAsync("title", "Signed in as ana", accountTimeout);
    }

    // --- V9: the last administrator --------------------------------------------------------------------------

    [Fact]
    public async Task V9_the_only_administrator_cannot_be_disabled_with_the_reason_shown()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var session = await BrowserSession.OpenAsync(engine);
        await session.SignInAsync(Owner, OwnerPassword);
        // The owner's first sign-in in a browser (Team mode was turned on by the support tool) shows the one-time notice.
        await session.DismissFirstSignInNoticeAsync();
        await Assertions.Expect(session.Page.GetByTestId("nav-admin")).ToBeVisibleAsync(Slow);

        await session.Page.GetByTestId("nav-admin").ClickAsync();
        await Assertions.Expect(session.Page.GetByTestId("admin-users")).ToBeVisibleAsync(Slow);

        // The only administrator is the person at the page. Their own row offers neither, and their roles are kept, with the reason.
        await Assertions.Expect(session.Page.GetByTestId("admin-user-self-owner")).ToHaveTextAsync("This is your account.");
        await Assertions.Expect(session.Page.GetByTestId("admin-user-disable-owner")).ToHaveCountAsync(0);
        await Assertions.Expect(session.Page.GetByTestId("admin-user-delete-owner")).ToHaveCountAsync(0);
        await session.Page.GetByTestId("admin-user-edit-owner").ClickAsync();
        await Assertions.Expect(session.Page.GetByTestId("admin-user-role-administrator")).ToBeDisabledAsync();
        await Assertions.Expect(session.Page.GetByTestId("admin-user-roles-note")).ToHaveTextAsync("You can't change your own roles. Ask another administrator.");

        // The engine refuses it whatever the page offers.
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword);
        foreach (var action in new[] { UserAdminActions.Disable, UserAdminActions.Delete })
        {
            var reply = await admin.UsersAsync(new UserAdminRequest { Action = action, UserId = "owner" });
            Assert.False(reply.Ok);
            Assert.Contains($"You can't {action} your own account.", string.Join(" ", reply.Problems.Append(reply.Message)));
        }
        Assert.Equal(UserStatuses.Active, (await admin.UsersAsync(new UserAdminRequest { Action = UserAdminActions.Get, UserId = "owner" })).Users.Single().Status);
    }

    // --- V10: the support tool -------------------------------------------------------------------------------

    [Fact]
    public async Task An_administrator_can_manage_users_by_keyboard_with_a_long_password_policy()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var session = await BrowserSession.OpenAsync(engine, "/signin");
        await session.SignInAsync(Owner, OwnerPassword);
        await session.DismissFirstSignInNoticeAsync();
        var page = session.Page;
        await Assertions.Expect(page.GetByTestId("sql-editor")).ToBeVisibleAsync(Slow);
        Assert.Equal("/editor", new Uri(page.Url).AbsolutePath);
        await page.GotoAsync(session.Origin + "/admin/security");
        await page.GetByTestId("admin-policy-min-length").FillAsync("24");
        await page.GetByTestId("admin-policy-save").ClickAsync();
        await Assertions.Expect(page.GetByTestId("admin-policy-saved")).ToBeVisibleAsync();
        await page.GotoAsync(session.Origin + "/admin/users");
        var add = page.GetByTestId("admin-user-add");
        var name = page.GetByTestId("admin-user-username");
        var save = page.GetByTestId("admin-user-save");
        await add.PressAsync("Enter");
        await Assertions.Expect(name).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(save).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(name).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(add).ToBeFocusedAsync();
        await add.PressAsync("Enter");
        await name.FillAsync("erin");
        await page.GetByTestId("admin-user-role-analyst").CheckAsync();
        await save.PressAsync("Enter");
        var password = page.GetByTestId("admin-user-temp-password");
        await Assertions.Expect(password).ToBeVisibleAsync();
        var original = await password.InnerTextAsync();
        Assert.Equal(24, original.Length);
        await page.GetByTestId("admin-user-temp-done").ClickAsync();
        await page.GetByRole(AriaRole.Row).Filter(new() { HasTextString = "erin" }).GetByRole(AriaRole.Button, new() { Name = "Reset password" }).ClickAsync();
        await page.GetByTestId("admin-user-reset-confirm").ClickAsync();
        await Assertions.Expect(password).ToBeVisibleAsync();
        var reset = await password.InnerTextAsync();
        Assert.True(reset.Length == 24 && reset != original);
    }

    [Fact]
    public async Task V10_the_support_tool_resets_unlocks_and_turns_team_mode_off_while_the_engine_runs()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);

        var reset = await engine.RunTeamToolAsync(null, "reset-password", "--user", Owner);
        Assert.Equal(0, reset.ExitCode);
        var temporary = reset.Output.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith("Temporary password: ", StringComparison.Ordinal))["Temporary password: ".Length..];

        await using var session = await BrowserSession.OpenAsync(engine);
        await session.SignInAsync(Owner, temporary);
        await Assertions.Expect(session.Page.GetByTestId("password-change-page")).ToBeVisibleAsync(Slow);

        Assert.Equal(0, (await engine.RunTeamToolAsync(null, "unlock", "--user", Owner)).ExitCode);

        var off = await engine.RunTeamToolAsync(null, "off", "--yes");
        Assert.Equal(0, off.ExitCode);
        // The running engine applies it within 5 s (its poll): the browser goes back to the single-user workspace.
        await Assertions.Expect(session.Page.GetByTestId("status-pill")).ToContainTextAsync("Live", new() { Timeout = 60_000 });
        Assert.Equal(0, await session.Page.GetByTestId("status-account").CountAsync());
    }

    // --- V11: restart ------------------------------------------------------------------------------------------

    [Fact]
    public async Task V11_a_signed_in_user_stays_signed_in_across_an_engine_restart()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using (var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword))
            await ReadyUserAsync(admin, engine, "ana");
        await using var session = await BrowserSession.OpenAsync(engine);
        await session.SignInAsync("ana", AnaPassword);
        await Assertions.Expect(session.Page.GetByTestId("status-account")).ToBeVisibleAsync(Slow);

        await engine.RestartAsync();
        await session.Page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });

        await Assertions.Expect(session.Page.GetByTestId("status-account")).ToContainTextAsync("ana", new() { Timeout = 60_000 });
        Assert.Equal(0, await session.Page.GetByTestId("signin-page").CountAsync());
    }

    // --- helpers -------------------------------------------------------------------------------------------------

    /// <summary>A user who has already chosen <see cref="AnaPassword"/> (no change due), through the account's own change.</summary>
    private static async Task<UserDto> ReadyUserAsync(TeamTestClient admin, SandboxEngine engine, string username)
    {
        var user = await admin.CreateUserAsync(username, Temporary, BuiltInRoles.Developer);
        await using var self = await TeamTestClient.SignInAsync(engine.Port, username, Temporary);
        var changed = await self.SendAsync<PasswordChangeRequest, PasswordChangeResponse>(AkmlSql.Core.Ipc.MessageTypes.PasswordChangeRequest,
            new PasswordChangeRequest { CurrentPassword = Temporary, NewPassword = AnaPassword });
        Assert.True(changed.Ok, string.Join(" ", changed.Problems));
        // The first sign-in happened through the client, so the browser shows no first-sign-in notice.
        return user;
    }

    private static async Task ChangePasswordAsync(IPage page, string current, string next)
    {
        await page.GetByTestId("password-current").FillAsync(current);
        await page.GetByTestId("password-new").FillAsync(next);
        await page.GetByTestId("password-confirm").FillAsync(next);
        await page.GetByTestId("password-submit").ClickAsync();
    }
}
