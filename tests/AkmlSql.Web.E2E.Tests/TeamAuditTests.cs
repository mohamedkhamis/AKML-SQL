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

[Collection("Engine served web")]
public sealed class TeamAuditTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Paging_an_audit_search_stays_on_the_same_snapshot_until_filters_are_applied_again()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync("khamis", "owner violet harbor lamp", "backup passphrase long enough", webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, "khamis", "owner violet harbor lamp");
        async Task RecordExportAsync()
        {
            var response = await admin.SendAsync<AuditSearchRequest, AuditSearchResponse>(MessageTypes.AuditSearchRequest, new() { ForExport = true, Limit = 1 });
            Assert.Null(response.Message);
        }
        for (int i = 0; i < 101; i++) await RecordExportAsync();
        await using var browser = await EngineServedBrowser.OpenAsync(engine, "/admin/activity");
        await browser.SignInAsync("khamis", "owner violet harbor lamp");
        await browser.DismissFirstSignInNoticeAsync();
        var page = browser.Page;
        await page.GetByTestId("audit-events").ClickAsync(); await page.GetByTestId("audit-event-audit.exported").CheckAsync(); await page.GetByTestId("audit-events-done").ClickAsync();
        var apply = page.GetByTestId("audit-filter");
        await apply.ClickAsync();
        await Assertions.Expect(page.GetByText("1–100 of 101", new() { Exact = true })).ToBeVisibleAsync();
        var rows = page.Locator("tr[data-testid^='audit-row-']");
        var last = await rows.Last.GetAttributeAsync("data-testid");
        await RecordExportAsync();
        await page.GetByTestId("audit-next").ClickAsync();
        await Assertions.Expect(rows).ToHaveCountAsync(1);
        Assert.NotEqual(last, await rows.First.GetAttributeAsync("data-testid"));
        await page.GetByTestId("audit-previous").ClickAsync();
        await Assertions.Expect(rows.Last).ToHaveAttributeAsync("data-testid", last!);
        await apply.ClickAsync();
        await Assertions.Expect(page.GetByText("1–100 of 102", new() { Exact = true })).ToBeVisibleAsync();
    }

    [Fact]
    public async Task V22_audit_filters_detail_export_and_review_tabs_work_on_the_real_engine_in_three_themes()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync("khamis", "owner violet harbor lamp", "backup passphrase long enough", webRoot: bundle.Root);
        await using var admin = await TeamTestClient.SignInAsync(engine.Port, "khamis", "owner violet harbor lamp");
        var created = await admin.SendAsync<UserAdminRequest,UserAdminResponse>(MessageTypes.UserAdminRequest, new() { Action = UserAdminActions.Create,
            User = new() { Username = "ana", DisplayName = "Ana", RoleIds = new[] { BuiltInRoles.Analyst } }, TemporaryPassword = "temporary violet lantern" });
        Assert.True(created.Ok);
        var user = Assert.Single(created.Users);
        await using (var ana = await TeamTestClient.SignInAsync(engine.Port, "ana", "temporary violet lantern")) { }
        Assert.True((await admin.SendAsync<UserAdminRequest,UserAdminResponse>(MessageTypes.UserAdminRequest,
            new() { Action = UserAdminActions.Delete, UserId = user.Id, DeletePrivateQueries = true })).Ok);
        await using var browser = await EngineServedBrowser.OpenAsync(engine);
        await browser.Page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        await browser.SignInAsync("khamis", "owner violet harbor lamp");
        await browser.DismissFirstSignInNoticeAsync();
        var page = browser.Page;
        foreach (var theme in new[] { "Light", "Dark", "HighContrast" })
        {
            await ShellPolishTests.NavigateAsync(page, "settings/general");
            await page.Locator("#setting-theme-control").SelectOptionAsync(theme);
            await page.GotoAsync(browser.Origin + "/admin/activity");
            await Assertions.Expect(page.GetByTestId("admin-audit")).ToBeVisibleAsync(new() { Timeout = 60_000 });
            await page.GetByTestId("audit-events").ClickAsync(); await page.GetByTestId("audit-event-user.created").CheckAsync(); await page.GetByTestId("audit-events-done").ClickAsync();
            await page.GetByTestId("audit-from").FillAsync(DateTime.UtcNow.AddHours(-1).ToString("yyyy-MM-ddTHH:mm"));
            await page.GetByTestId("audit-filter").ClickAsync();
            await Assertions.Expect(page.GetByTestId("admin-audit")).ToContainTextAsync("User added");
            await page.Locator("[data-testid^=audit-detail-]").First.ClickAsync();
            await Assertions.Expect(page.Locator("[data-testid^=audit-detail-content-]")).ToContainTextAsync("ana");
            var axe = await page.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = new List<string> { "wcag2a", "wcag2aa", "best-practice" } } });
            output.WriteLine($"{theme}: Activity audit and detail, {axe.Violations.Length} axe violations.");
            Assert.Empty(axe.Violations);
            await page.GetByTestId("activity-tab-audit").FocusAsync();
            await page.Keyboard.PressAsync("ArrowRight");
            await Assertions.Expect(page.GetByTestId("activity-tab-history")).ToBeFocusedAsync();
            await ScanReviewAsync("History");
            await page.Keyboard.PressAsync("ArrowRight");
            await Assertions.Expect(page.GetByTestId("activity-tab-saved")).ToBeFocusedAsync();
            await ScanReviewAsync("Saved queries");

            async Task ScanReviewAsync(string tab)
            {
                var scan = await page.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = new List<string> { "wcag2a", "wcag2aa", "best-practice" } } });
                output.WriteLine($"{theme}: Activity {tab}, {scan.Violations.Length} axe violations.");
                Assert.Empty(scan.Violations);
            }
        }
        await page.GetByTestId("activity-tab-audit").ClickAsync();
        await page.GetByTestId("audit-events").ClickAsync(); await page.GetByTestId("audit-event-sign_in").CheckAsync(); await page.GetByTestId("audit-events-done").ClickAsync();
        await page.GetByTestId("audit-user").SelectOptionAsync(user.Id);
        await page.GetByTestId("audit-filter").ClickAsync();
        await Assertions.Expect(page.GetByTestId("admin-audit")).ToContainTextAsync("ana (deleted account)");
        var download = await page.RunAndWaitForDownloadAsync(() => page.GetByTestId("audit-export").ClickAsync());
        var csv = File.ReadAllText((await download.PathAsync())!);
        Assert.Contains("sign_in", csv);
        Assert.Contains("ana (deleted account)", csv);
        Assert.DoesNotContain("user.deleted", csv);
        Assert.DoesNotContain("temporary violet lantern", csv);
        await page.GetByTestId("activity-tab-history").ClickAsync();
        await Assertions.Expect(page.Locator("a[href='history?user=" + user.Id + "']")).ToContainTextAsync("ana (deleted account)");
        await page.Locator("a[href='history?user=" + user.Id + "']").ClickAsync();
        await Assertions.Expect(page.GetByTestId("history-review-banner")).ToContainTextAsync("ana (deleted account)");
        await page.GotoAsync(browser.Origin + "/admin/activity");
        await page.GetByTestId("activity-tab-saved").ClickAsync();
        await Assertions.Expect(page.Locator("a[href='saved-queries?review=" + user.Id + "']")).ToBeVisibleAsync();
        await page.Locator("a[href='saved-queries?review=" + user.Id + "']").ClickAsync();
        await Assertions.Expect(page.GetByTestId("library-review-banner")).ToContainTextAsync("ana (deleted account)");
        var audit = await admin.SendAsync<AuditSearchRequest,AuditSearchResponse>(MessageTypes.AuditSearchRequest, new());
        Assert.Single(audit.Entries.Where(e => e.Event == "audit.exported"));
        output.WriteLine("V22: real events, filter, details, CSV and deleted review links passed.");
    }
}
