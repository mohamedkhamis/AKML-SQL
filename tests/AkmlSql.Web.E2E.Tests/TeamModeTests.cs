using System.Diagnostics;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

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
        await Assertions.Expect(page.GetByTestId("team-enable-form")).ToBeVisibleAsync(Slow);
        await page.GetByTestId("team-owner-username").FillAsync(Owner);
        await page.GetByTestId("team-owner-display").FillAsync("Mohamed Khamis");
        await page.GetByTestId("team-owner-password").FillAsync(OwnerPassword);
        await page.GetByTestId("team-owner-password-confirm").FillAsync(OwnerPassword);
        await page.GetByTestId("team-passphrase").FillAsync(Passphrase);
        await page.GetByTestId("team-passphrase-confirm").FillAsync(Passphrase);
        var clock = Stopwatch.StartNew();
        await page.GetByTestId("team-enable").ClickAsync();

        await Assertions.Expect(page.GetByTestId("status-account")).ToContainTextAsync("Mohamed Khamis", new() { Timeout = 60_000 });
        await Assertions.Expect(other.Page.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);
        output.WriteLine($"SC-001: turned on and signed in as the owner in {clock.Elapsed.TotalSeconds:0.0} s.");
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
            Assert.Equal("AKML SQL — Sign in", await session.Page.TitleAsync());
        }
    }

    // --- V4, V5: a new user, the policy, lockout --------------------------------------------------------

    [Fact]
    public async Task V4_a_new_user_must_change_the_temporary_password_then_sees_the_first_sign_in_notice()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using (var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword))
            await admin.CreateUserAsync("ana", Temporary, BuiltInRoles.Analyst);
        await using var session = await BrowserSession.OpenAsync(engine);

        var clock = Stopwatch.StartNew();
        await session.SignInAsync("ana", Temporary);
        var page = session.Page;
        await Assertions.Expect(page.GetByTestId("password-change-page")).ToBeVisibleAsync(Slow);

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
        output.WriteLine($"SC-002: first sign-in and password change in {clock.Elapsed.TotalSeconds:0.0} s.");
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
        await session.Page.GetByTestId("admin-user-disable-owner").ClickAsync();
        await session.Page.GetByTestId("admin-user-disable-confirm").ClickAsync();

        await Assertions.Expect(session.Page.GetByTestId("admin-users-message"))
            .ToContainTextAsync("This is the last active administrator.", new() { Timeout = 30_000 });
    }

    // --- V10: the support tool -------------------------------------------------------------------------------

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

    /// <summary>One browser context on the engine-served page.</summary>
    private sealed class BrowserSession : IAsyncDisposable
    {
        private IPlaywright _playwright = null!;
        private IBrowser _browser = null!;
        private IBrowserContext _context = null!;

        public IPage Page { get; private set; } = null!;

        public string Origin { get; private set; } = string.Empty;

        public static async Task<BrowserSession> OpenAsync(SandboxEngine engine, string path = "/")
        {
            var session = new BrowserSession { Origin = $"http://127.0.0.1:{engine.Port}" };
            session._playwright = await Playwright.CreateAsync();
            session._browser = await session._playwright.Chromium.LaunchForTestsAsync();
            session._context = await session._browser.NewContextAsync();
            session.Page = await session._context.NewPageAsync();
            await session.Page.GotoAsync(session.Origin + path, new() { WaitUntil = WaitUntilState.NetworkIdle });
            return session;
        }

        public async Task TrySignInAsync(string username, string password)
        {
            await Assertions.Expect(Page.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);
            await Page.GetByTestId("signin-username").FillAsync(username);
            await Page.GetByTestId("signin-password").FillAsync(password);
            await Page.GetByTestId("signin-submit").ClickAsync();
        }

        /// <summary>Signs in; a success reloads the page (research R19).</summary>
        public async Task SignInAsync(string username, string password)
        {
            await TrySignInAsync(username, password);
            await Page.WaitForLoadStateAsync(LoadState.NetworkIdle);
            await Assertions.Expect(Page.GetByTestId("signin-page")).Not.ToBeVisibleAsync(Slow);
        }

        public async Task SignOutAsync()
        {
            await Page.GetByTestId("status-account").ClickAsync();
            await Page.GetByTestId("account-menu-signout").ClickAsync();
            await Assertions.Expect(Page.GetByTestId("signin-page")).ToBeVisibleAsync(Slow);
        }

        /// <summary>Types into the editor once it is live (the bridge open, the tab restored) and checks the text is there.</summary>
        public async Task TypeInEditorAsync(string text)
        {
            await Assertions.Expect(Page.GetByTestId("status-pill")).ToContainTextAsync("Live", new() { Timeout = 60_000 });
            var editor = Page.Locator("[data-testid='sql-editor'] .cm-content");
            await Assertions.Expect(editor).ToBeVisibleAsync(Slow);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await editor.ClickAsync();
                await Page.Keyboard.PressAsync("Control+A");
                await Page.Keyboard.InsertTextAsync(text);
                await Task.Delay(500);   // a tab restored a moment later would replace the text: look again after it
                if ((await editor.InnerTextAsync()).Contains(text, StringComparison.Ordinal)) return;
            }
            await Assertions.Expect(editor).ToContainTextAsync(text);
        }

        public async Task DismissFirstSignInNoticeAsync()
        {
            var ok = Page.GetByTestId("first-signin-ok");
            try
            {
                await ok.WaitForAsync(new() { State = WaitForSelectorState.Visible, Timeout = 10_000 });
                await ok.ClickAsync();
            }
            catch (TimeoutException)
            {
                // Not this user's first sign-in in a browser.
            }
        }

        /// <summary>Tab records are written after a short debounce: wait for the text to be stored, not for a guessed time.</summary>
        public async Task WaitForSavedTabAsync(string text)
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!await Page.EvaluateAsync<bool>(
                       "async t => { const db = await import('./js/akml-indexeddb.js'); return (await db.list('editorTabs')).some(r => r.key.startsWith('tab:') && r.value.includes(t)); }", text))
            {
                Assert.True(DateTime.UtcNow < deadline, "The tab was not saved.");
                await Task.Delay(100);
            }
        }

        public Task<string?> UserDatabaseAsync() =>
            Page.EvaluateAsync<string?>("async () => (await import('./js/akml-indexeddb.js')).selectedUserDatabase()");

        public async Task<string[]> DatabasesAsync() =>
            await Page.EvaluateAsync<string[]>("async () => (await indexedDB.databases()).map(d => d.name)");

        public async ValueTask DisposeAsync()
        {
            await _context.DisposeAsync();
            await _browser.DisposeAsync();
            _playwright.Dispose();
        }
    }
}
