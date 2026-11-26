using Microsoft.Playwright;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Spec 048 (T077, FR-033): the saved-queries library without Team mode. The owner — the only user — saves a query from the
/// editor, saves it back from the linked tab, and after the engine restarts finds it in Saved queries with both versions and
/// opens it again. Needs Debug builds of AkmlSql.Web and AkmlSql.Engine.
/// </summary>
[Collection("Engine served web")]
public sealed class SingleUserLibraryTests(ITestOutputHelper output)
{
    private static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 60_000 };

    [Fact]
    public async Task With_team_mode_never_on_the_owner_saves_opens_and_keeps_versions_across_an_engine_restart()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartAsync(webRoot: bundle.Root);
        await using var session = await EngineServedBrowser.OpenAsync(engine);
        var page = session.Page;

        await session.TypeInEditorAsync("SELECT 'owner one 048' AS v;");
        await Assertions.Expect(page.GetByTestId("nav-saved")).ToBeVisibleAsync(Slow);
        await page.Keyboard.PressAsync("Control+k");
        await page.Keyboard.PressAsync("Control+q");
        await Assertions.Expect(page.GetByTestId("library-save-dialog")).ToBeVisibleAsync(Slow);
        await page.GetByTestId("library-save-name").FillAsync("Owner report");
        await page.GetByTestId("library-save-confirm").ClickAsync();
        await Assertions.Expect(page.GetByTestId("doc-name")).ToHaveTextAsync("Owner report", new() { Timeout = 30_000 });
        await Assertions.Expect(page.GetByTestId("doc-library")).ToBeVisibleAsync();

        await session.TypeInEditorAsync("SELECT 'owner two 048' AS v;");
        await page.Keyboard.PressAsync("Control+s");
        await Assertions.Expect(page.GetByTestId("doc-modified")).ToHaveCountAsync(0, new() { Timeout = 30_000 });
        await Assertions.Expect(page.GetByTestId("status-notice")).ToContainTextAsync("(version 2)");

        await engine.RestartAsync();
        await page.ReloadAsync(new() { WaitUntil = WaitUntilState.NetworkIdle });
        await Assertions.Expect(page.GetByTestId("status-pill")).ToContainTextAsync("Live", new() { Timeout = 60_000 });

        await page.GetByTestId("nav-saved").ClickAsync();
        var row = page.Locator("[data-testid^='library-query-']").Filter(new() { HasTextString = "Owner report" });
        await Assertions.Expect(row).ToHaveCountAsync(1, new() { Timeout = 60_000 });
        await row.GetByTestId("library-versions").ClickAsync();
        await Assertions.Expect(page.GetByTestId("library-version-2")).ToBeVisibleAsync(Slow);
        await Assertions.Expect(page.GetByTestId("library-version-1")).ToBeVisibleAsync();
        await page.GetByTestId("library-versions-close").ClickAsync();

        await row.GetByTestId("library-open").ClickAsync();
        await Assertions.Expect(page.GetByTestId("doc-name")).ToHaveTextAsync("Owner report", new() { Timeout = 30_000 });
        await Assertions.Expect(page.Locator("[data-testid='sql-editor'] .cm-content")).ToContainTextAsync("owner two 048");
        output.WriteLine("Single user: save, save back, restart, versions and open passed with Team mode never on.");
    }
}
