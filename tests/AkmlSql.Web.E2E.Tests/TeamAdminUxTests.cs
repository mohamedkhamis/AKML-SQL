using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.E2E.Tests.Harness;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Spec 048 live Playwright QA 2026-12-02 (specs/048-web-user-management/live-playwright-qa-2026-12-02.md), the UI items
/// in a real browser on an engine-served page. QA-01: at 375 and 768 px every row action of Users, Connections, Activity and
/// Backups is on screen and nothing scrolls sideways; at 1440 px they are still tables. QA-02: Add role, View role, Add
/// connection and Edit connection take focus on open, keep Tab inside both ways, close on Escape and hand focus back.
/// QA-03: a refused page names the permission and offers a way out; a first sign-in on such a page opens the Editor.
/// QA-04: Add user is form-sized at 1440 px and fits at 375 px. Needs Debug builds of AkmlSql.Web and AkmlSql.Engine.
/// </summary>
[Collection("Engine served web")]
public sealed class TeamAdminUxTests(ITestOutputHelper output)
{
    private const string Owner = "khamis";
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string Passphrase = "backup passphrase long enough";
    private const string Temporary = "Temporary7Harbor9";
    private const string UserPassword = "violet river lantern";

    private static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 60_000 };

    private static readonly string[] Pages = { "users", "connections", "activity", "backups" };

    [Fact]
    public async Task QA01_admin_tables_keep_every_row_action_on_screen_when_narrow_and_stay_tables_on_a_desktop()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using (var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword))
        {
            await admin.CreateUserAsync("dana.longusername.example", Temporary, BuiltInRoles.Developer);
            await CreateSharedAsync(admin, "Sales reporting (production)", "sql01.corp.example.com");
            var backup = await admin.SendAsync<BackupRequest, BackupResponse>(MessageTypes.BackupRequest, new BackupRequest { Action = BackupActions.BackupNow });
            Assert.True(backup.Ok, backup.Message);
        }

        await using var session = await EngineServedBrowser.OpenAsync(engine);
        await session.SignInAsync(Owner, OwnerPassword);
        await session.DismissFirstSignInNoticeAsync();
        var page = session.Page;

        foreach (var width in new[] { 375, 768 })
        {
            await page.SetViewportSizeAsync(width, 812);
            foreach (var id in Pages)
            {
                await OpenAdminAsync(session, id);
                var report = await page.EvaluateAsync<LayoutReport>(MeasureLayout);
                output.WriteLine($"{width}px {id}: table {report.TableWidth:0} px in main {report.MainWidth:0} px, " +
                                 $"main scrolls sideways {report.MainOverflow:0} px, {report.Actions} actions, first at x={report.FirstActionLeft:0}, rightmost ends at {report.RightmostActionRight:0}");
                Assert.True(report.Actions > 0, $"{id} has no row actions to check at {width}px.");
                Assert.True(report.MainOverflow <= 1, $"{id} scrolls sideways by {report.MainOverflow} px at {width}px.");
                Assert.True(report.FirstActionLeft >= 0 && report.RightmostActionRight <= width,
                    $"{id}: a row action is off-screen at {width}px (left {report.FirstActionLeft}, right {report.RightmostActionRight}).");
                Assert.Equal("block", report.TableDisplay);
                await ShootAsync(page, $"qa01-{id}-{width}");
                if (width == 375) await AssertNoAxeViolationsAsync(page, $"{id} at {width}px");
            }

            // Pointer and keyboard both reach a row action of a narrow card.
            await OpenAdminAsync(session, "users");
            var edit = page.Locator("[data-testid='admin-users'] tr").Filter(new() { HasText = "dana.longusername.example" }).GetByRole(AriaRole.Button, new() { Name = "Edit " });   // "Edit {person}"
            await edit.ClickAsync(new() { Trial = true });
            await edit.FocusAsync();
            await Assertions.Expect(edit).ToBeFocusedAsync();
            Assert.True(await edit.EvaluateAsync<bool>("e => { const r = e.getBoundingClientRect(); return r.left >= 0 && r.right <= window.innerWidth && r.height >= 32; }"),
                "The focused Edit button is not fully on screen, or smaller than a touch target.");
        }

        await page.SetViewportSizeAsync(1440, 960);
        foreach (var id in Pages)
        {
            await OpenAdminAsync(session, id);
            var report = await page.EvaluateAsync<LayoutReport>(MeasureLayout);
            output.WriteLine($"1440px {id}: display {report.TableDisplay}, table {report.TableWidth:0} px in main {report.MainWidth:0} px");
            Assert.Equal("table", report.TableDisplay);
            Assert.True(report.MainOverflow <= 1, $"{id} scrolls sideways at 1440px.");
            await ShootAsync(page, $"qa01-{id}-1440");
            await AssertNoAxeViolationsAsync(page, $"{id} at 1440px");
        }
    }

    /// <summary>The spec 047 gate (wcag2a, wcag2aa, best-practice) on an Administration page as laid out now.</summary>
    private async Task AssertNoAxeViolationsAsync(IPage page, string where)
    {
        // A dialog's scrim fades in; colours measured mid-fade are blends (white on #4076ed for the primary button), not the
        // theme's. Measure once every animation has finished.
        await page.WaitForFunctionAsync("() => document.getAnimations().every(a => a.playState !== 'running')");
        var result = await page.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = new() { "wcag2a", "wcag2aa", "best-practice" } } });
        output.WriteLine($"axe {where}: {result.Violations.Length} violation(s).");
        Assert.True(result.Violations.Length == 0,
            string.Join("\n", result.Violations.Select(v => $"{where}: {v.Id} {v.Help} {string.Join("; ", v.Nodes.Select(n => $"{n.Target} {{{n.Any?.FirstOrDefault()?.Message}}}"))}")));
    }

    /// <summary>With AKML_E2E_SCREENSHOT_ROOT set, a full-page capture for review; otherwise nothing.</summary>
    private static async Task ShootAsync(IPage page, string name)
    {
        var folder = ScreenshotOutput.Resolve(string.Empty, "team-admin-ux");
        if (folder.Length == 0) return;
        Directory.CreateDirectory(folder);
        await page.ScreenshotAsync(new() { Path = Path.Combine(folder, name + ".png"), FullPage = true });
    }

    [Theory]
    [InlineData(375)]
    [InlineData(1440)]
    public async Task QA02_role_and_connection_dialogs_hold_keyboard_focus_and_hand_it_back(int width)
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using (var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword))
            await CreateSharedAsync(admin, "Sales", "sql01");

        await using var session = await EngineServedBrowser.OpenAsync(engine);
        await session.SignInAsync(Owner, OwnerPassword);
        await session.DismissFirstSignInNoticeAsync();
        var page = session.Page;
        await page.SetViewportSizeAsync(width, width == 375 ? 812 : 960);

        await OpenAdminAsync(session, "roles");
        await CheckDialogAsync(page, page.GetByTestId("admin-role-add"), "admin-role-editor",
            first: page.GetByTestId("admin-role-name"), last: page.GetByTestId("admin-role-save"));
        await CheckDialogAsync(page, page.GetByTestId("admin-role-view").First, "admin-role-editor",
            first: page.GetByTestId("admin-role-cancel"), last: page.GetByTestId("admin-role-cancel"));

        await OpenAdminAsync(session, "connections");
        await CheckDialogAsync(page, page.GetByTestId("admin-connection-add"), "admin-connection-editor",
            first: page.GetByTestId("admin-connection-name"), last: page.GetByTestId("admin-connection-save"));
        await CheckDialogAsync(page, page.GetByTestId("admin-connection-edit"), "admin-connection-editor",
            first: page.GetByTestId("admin-connection-name"), last: page.GetByTestId("admin-connection-save"));
        await CheckDialogAsync(page, page.GetByTestId("admin-connection-access"), "admin-connection-grants",
            first: page.GetByTestId("admin-connection-grant-principal"), last: page.GetByTestId("admin-connection-grants-save"),
            start: page.GetByTestId("admin-connection-grants-cancel"));
        output.WriteLine($"{width}px: Add role, View role, Add connection, Edit connection and Who can use it hold focus and hand it back.");
    }

    [Fact]
    public async Task QA03_a_refused_page_names_the_permission_and_a_first_sign_in_there_opens_the_editor()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using (var admin = await TeamTestClient.SignInAsync(engine.Port, Owner, OwnerPassword))
        {
            var role = await admin.SendAsync<RoleAdminRequest, RoleAdminResponse>(MessageTypes.RoleAdminRequest, new RoleAdminRequest
            {
                Action = RoleAdminActions.Create,
                Role = new RoleDto { Name = "Audit reviewer", Permissions = new[] { TeamPermissions.ActivityReview, TeamPermissions.RunRead } },
            });
            Assert.True(role.Ok, role.Message ?? string.Join(" ", role.Problems));
            await admin.CreateUserAsync("rita", Temporary, role.Roles.Single().Id);
            await admin.CreateUserAsync("ana", Temporary, BuiltInRoles.Analyst);
        }

        // A new Analyst follows a Users link: after the password change, the Editor opens and says why.
        await using (var analyst = await EngineServedBrowser.OpenAsync(engine, "/admin/users"))
        {
            var page = analyst.Page;
            await analyst.SignInAsync("ana", Temporary);
            await ChangeTemporaryPasswordAsync(page);
            await Assertions.Expect(page.GetByTestId("toast-stack"))
                .ToContainTextAsync("Your account can't open Administration › Users, so the Editor opened instead.", new() { Timeout = 60_000 });
            Assert.Equal("/editor", new Uri(page.Url).AbsolutePath);
            await Assertions.Expect(page.GetByTestId("first-signin-ok")).ToBeFocusedAsync();
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(page.GetByTestId("first-signin-notice")).Not.ToBeVisibleAsync();
        }

        // A delegate with Activity only, at Users: the permission is named, the pages they may open stay, and the Editor is a link.
        await using (var reviewer = await EngineServedBrowser.OpenAsync(engine))
        {
            var page = reviewer.Page;
            await reviewer.SignInAsync("rita", Temporary);
            await ChangeTemporaryPasswordAsync(page);
            // Her first sign-in: the notice must be dismissed first, or the refused page would (rightly) open the Editor.
            await Assertions.Expect(page.GetByTestId("first-signin-ok")).ToBeFocusedAsync(new() { Timeout = 60_000 });
            await page.Keyboard.PressAsync("Enter");
            await Assertions.Expect(page.GetByTestId("first-signin-notice")).Not.ToBeVisibleAsync();
            await page.GotoAsync(reviewer.Origin + "/admin/users");
            await Assertions.Expect(page.GetByTestId("admin-not-available")).ToBeVisibleAsync(Slow);
            await Assertions.Expect(page.GetByTestId("admin-not-available-reason")).ToHaveTextAsync("Users needs the Manage users permission, which your account does not have.");
            await Assertions.Expect(page.GetByTestId("admin-nav-activity")).ToBeVisibleAsync();
            await Assertions.Expect(page.GetByTestId("admin-nav-users")).ToHaveCountAsync(0);
            await ShootAsync(page, "qa03-reviewer-users-refused-1440");
            await page.SetViewportSizeAsync(375, 812);
            await ShootAsync(page, "qa03-reviewer-users-refused-375");
            await page.GetByTestId("admin-not-available-editor").ClickAsync();
            await Assertions.Expect(page.GetByTestId("sql-editor")).ToBeVisibleAsync(Slow);
            Assert.Equal("/editor", new Uri(page.Url).AbsolutePath);
        }
    }

    [Fact]
    public async Task QA04_add_user_is_form_sized_on_a_desktop_and_fits_a_phone()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync(Owner, OwnerPassword, Passphrase, webRoot: bundle.Root);
        await using var session = await EngineServedBrowser.OpenAsync(engine);
        await session.SignInAsync(Owner, OwnerPassword);
        await session.DismissFirstSignInNoticeAsync();
        var page = session.Page;

        foreach (var (w, h, max) in new[] { (1440, 960, 520.0), (375, 812, 343.0) })
        {
            await page.SetViewportSizeAsync(w, h);
            await OpenAdminAsync(session, "users");
            await page.GetByTestId("admin-user-add").ClickAsync();
            var editor = page.GetByTestId("admin-user-editor");
            await Assertions.Expect(page.GetByTestId("admin-user-username")).ToBeFocusedAsync();
            var box = (await editor.BoundingBoxAsync())!;
            output.WriteLine($"{w}px: Add user is {box.Width:0} px wide at x={box.X:0}.");
            await ShootAsync(page, $"qa04-add-user-{w}");
            Assert.True(box.Width <= max + 0.5, $"Add user is {box.Width} px wide at {w}px.");
            Assert.True(box.X >= 0 && box.X + box.Width <= w);
            await page.Keyboard.PressAsync("Escape");
            await Assertions.Expect(editor).Not.ToBeVisibleAsync();
        }
    }

    /// <summary>
    /// Enter on the opener; the first control has focus; Shift+Tab wraps to the last, Tab back to the first; Escape closes and
    /// focus is back on the opener.
    /// </summary>
    /// <param name="start">Where focus lands on open when it is not the first field (the grants dialog starts on Cancel,
    /// review 2026-12-03); the wrap is then checked from <paramref name="first"/>.</param>
    private async Task CheckDialogAsync(IPage page, ILocator opener, string dialog, ILocator first, ILocator last, ILocator? start = null)
    {
        await opener.FocusAsync();
        await page.Keyboard.PressAsync("Enter");
        var panel = page.GetByTestId(dialog);
        await Assertions.Expect(panel).ToBeVisibleAsync(Slow);
        await Assertions.Expect(start ?? first).ToBeFocusedAsync();
        await Assertions.Expect(first).ToBeEnabledAsync();   // a grants dialog reads its list first (UI test 2026-12-29, AD-6)
        await Assertions.Expect(last).ToBeEnabledAsync();
        await AssertNoAxeViolationsAsync(page, $"{dialog} open at {page.ViewportSize?.Width}px");
        if (start != null) await first.FocusAsync();
        await page.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(last).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(first).ToBeFocusedAsync();
        // A full lap forward never leaves the dialog.
        for (var i = 0; i < 40; i++)
        {
            await page.Keyboard.PressAsync("Tab");
            Assert.True(await panel.EvaluateAsync<bool>("p => p.contains(document.activeElement)"), $"Tab left {dialog} after {i + 1} presses.");
        }
        await page.Keyboard.PressAsync("Escape");
        await Assertions.Expect(panel).Not.ToBeVisibleAsync();
        await Assertions.Expect(opener).ToBeFocusedAsync();
    }

    private static async Task OpenAdminAsync(EngineServedBrowser session, string id)
    {
        await session.Page.GotoAsync(session.Origin + "/admin/" + id);
        await Assertions.Expect(session.Page.GetByTestId("admin-page-" + id)).ToBeVisibleAsync(Slow);
        var table = id switch { "users" => "admin-users", "connections" => "admin-connections", "activity" => "admin-audit", "backups" => "admin-backup-list", _ => null };
        if (table != null) await Assertions.Expect(session.Page.Locator($"[data-testid='{table}'] tbody tr").First).ToBeVisibleAsync(Slow);
    }

    private static async Task ChangeTemporaryPasswordAsync(IPage page)
    {
        await Assertions.Expect(page.GetByTestId("password-change-page")).ToBeVisibleAsync(Slow);
        await page.GetByTestId("password-current").FillAsync(Temporary);
        await page.GetByTestId("password-new").FillAsync(UserPassword);
        await page.GetByTestId("password-confirm").FillAsync(UserPassword);
        await page.GetByTestId("password-submit").ClickAsync();
    }

    private static async Task CreateSharedAsync(TeamTestClient admin, string name, string server)
    {
        var reply = await admin.SendAsync<SharedConnectionAdminRequest, SharedConnectionAdminResponse>(MessageTypes.SharedConnectionAdminRequest,
            new SharedConnectionAdminRequest
            {
                Action = SharedConnectionAdminActions.Create,
                Connection = new SharedConnectionDto
                {
                    Name = name, Kind = ConnectionKinds.SqlServer, Server = server, DefaultDatabase = "Sales",
                    AllowedDatabases = new[] { "Sales", "SalesArchive" }, AuthMode = SharedConnectionAuthModes.Sql, Login = "reporting_reader",
                },
                NewPassword = "Shared-Password-7d1f",
            });
        Assert.True(reply.Ok, reply.Message ?? string.Join(" ", reply.Problems));
    }

    public sealed class LayoutReport
    {
        public double MainWidth { get; set; }
        public double MainOverflow { get; set; }
        public double TableWidth { get; set; }
        public string TableDisplay { get; set; } = string.Empty;
        public int Actions { get; set; }
        public double FirstActionLeft { get; set; }
        public double RightmostActionRight { get; set; }
    }

    // The page's own scroller is .akml-main; the window must not scroll sideways either.
    private const string MeasureLayout = """
        () => {
            const main = document.querySelector('.akml-main');
            const table = document.querySelector('.akml-admin-main table.akml-table');
            const actions = [...document.querySelectorAll('.akml-admin-main .akml-table-actions button, .akml-admin-main .akml-table-actions a')]
                .map(e => e.getBoundingClientRect()).filter(r => r.width > 0);
            return {
                mainWidth: main.clientWidth,
                mainOverflow: Math.max(main.scrollWidth - main.clientWidth, document.documentElement.scrollWidth - document.documentElement.clientWidth),
                tableWidth: table ? table.getBoundingClientRect().width : 0,
                tableDisplay: table ? getComputedStyle(table).display : '',
                actions: actions.length,
                firstActionLeft: actions.length ? Math.min(...actions.map(r => r.left)) : 0,
                rightmostActionRight: actions.length ? Math.max(...actions.map(r => r.right)) : 0,
            };
        }
        """;
}
