using AkmlSql.Web.E2E.Tests.Harness;
using Microsoft.Playwright;
using Xunit;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// UI test 2026-12-29 (AI-4, AI-18) — the AI agent form under a real mouse. A press on Save first leaves the box that was typed in.
/// When that moves the button, the browser sees the press and the release on different elements and raises no click: the agent was
/// not saved and nothing said so. Only a browser lays the page out, so the component tests cannot see it.
///
/// <para>Needs Debug builds, as <see cref="AiChatComposerKeysTests"/> explains.</para>
/// </summary>
[Trait("Category", "BridgeE2E")]
public sealed class AiAgentFormPressTests
{
    private static async Task<IBrowser?> TryLaunchAsync(IPlaywright pw)
    {
        try { return await pw.Chromium.LaunchForTestsAsync(); }
        catch (PlaywrightException) { return null; }
    }

    private static async Task<WebAppFixture> StartWebOrSkipAsync()
    {
        try { return await WebAppFixture.StartAsync(); }
        catch (Exception ex) { throw new SkipException($"Web app could not start (build it first): {ex.Message}"); }
    }

    /// <summary>A tested agent, one value changed, then Save (once, or as a double click): it is saved, and once.</summary>
    [SkippableTheory]
    [InlineData("Model", 1)]
    [InlineData("Endpoint", 1)]
    [InlineData("Model", 2)]
    public async Task Save_works_at_the_first_press_after_a_tested_value_was_changed(string box, int clicks)
    {
        using var mock = MockAiProvider.StartOllama();
        await using var web = await StartWebOrSkipAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await TryLaunchAsync(pw);
        Skip.If(browser is null, "Playwright Chromium not installed (run playwright.ps1 install chromium).");
        var page = await browser!.NewPageAsync(new() { ViewportSize = new() { Width = 1440, Height = 900 } });
        await page.GotoAsync(web.Url + "settings/ai");
        await page.GetByLabel("Provider").SelectOptionAsync("custom");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Model" }).FillAsync("mock");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Endpoint" }).FillAsync(mock.BaseUrl + "/v1");
        await page.GetByTestId("ai-agent-form-test").ClickAsync();
        await Assertions.Expect(page.GetByTestId("ai-agent-form-test-result")).ToBeVisibleAsync();

        // Typed, not filled: Fill leaves the box and would hide what the press does.
        await page.GetByRole(AriaRole.Textbox, new() { Name = box }).ClickAsync();
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.TypeAsync("2");
        var save = page.GetByRole(AriaRole.Button, new() { Name = "Save", Exact = true });
        await save.ScrollIntoViewIfNeededAsync();
        var at = await save.BoundingBoxAsync();
        await page.Mouse.MoveAsync(at!.X + at.Width / 2, at.Y + at.Height / 2);
        for (var i = 1; i <= clicks; i++)
        {
            await page.Mouse.DownAsync(new() { ClickCount = i });
            await page.WaitForTimeoutAsync(100);   // as long as a finger takes; time for the page to answer to the box that was left
            await page.Mouse.UpAsync(new() { ClickCount = i });
            await page.WaitForTimeoutAsync(80);
        }

        await Assertions.Expect(page.GetByTestId("ai-agent-form")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator("[data-testid^='ai-agent-item-']")).ToHaveCountAsync(1);
        await Assertions.Expect(page.GetByTestId("ai-agent-detail")).ToContainTextAsync(box == "Model" ? "mock2" : "/v12");
    }
}
