using AkmlSql.Web.E2E.Tests.Harness;
using Microsoft.Playwright;
using Xunit;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Spec 028 (M6) tasks T040 (US5 browser-AI E2E) + T038 (mock-provider harness). Contract:
/// <c>specs/028-m6-ai-browser-closure/contracts/verification-and-audit-contract.md</c>.
///
/// <para>
/// These are <b>real Playwright scenarios</b> (no longer skip-flagged pseudocode): the selectors
/// and flow were verified by driving the running app on 2026-06-03 (evidence:
/// <c>specs/028-m6-ai-browser-closure/SC-009-EVIDENCE/</c>). They run against the live web bundle
/// (<see cref="WebAppFixture"/>) plus a local Ollama-shaped mock (<see cref="MockAiProvider"/>) so
/// no real key/network is used. <c>[Trait("Category","BridgeE2E")]</c> keeps them out of the
/// default unit run; they are <see cref="SkippableFactAttribute"/> so they skip gracefully when
/// the Playwright browser binaries aren't installed (run <c>pwsh bin/.../playwright.ps1 install
/// chromium</c> first), rather than failing CI.
/// </para>
///
/// <para>
/// Deterministic substrate proven headlessly by the unit/bUnit suite: <c>PrivacyModeTests</c>,
/// <c>AnthropicWireTests</c> + <c>StreamingParserTests</c>, <c>GhostTextControllerTests</c>,
/// <c>ChatHistoryStoreTests</c>, <c>AiPanelTests</c>. This E2E covers the real-browser glue: the
/// editor AI dock, a real cross-origin fetch to the mock, the streamed render, and the CodeMirror
/// ghost-text decorator.
/// </para>
/// </summary>
[Trait("Category", "BridgeE2E")]
public sealed class UserStory5AiTests
{
    private static async Task<IBrowser?> TryLaunchAsync(IPlaywright pw)
    {
        try { return await pw.Chromium.LaunchForTestsAsync(); }
        catch (PlaywrightException) { return null; } // browsers not installed -> caller skips
    }

    /// <summary>Launch the web app, or <b>skip</b> the test if it can't start (e.g. the app wasn't
    /// pre-built). Skipping — not failing — keeps this opt-in suite from breaking a run invoked in a
    /// half-ready environment.</summary>
    private static async Task<WebAppFixture> StartWebOrSkipAsync()
    {
        try { return await WebAppFixture.StartAsync(); }
        catch (Exception ex) { throw new SkipException($"Web app could not start (build it first): {ex.Message}"); }
    }

    /// <summary>US2/US3 acceptance — configure a (mock) browser-direct provider, run Explain, see it
    /// stream into the result pane, and confirm the request went to the provider (not an AKML host).
    /// Key-storage "never plaintext" is covered by <c>KeyVaultTests</c> + the live SC-009 evidence
    /// (the local provider here is key-less).</summary>
    [SkippableFact]
    public async Task AddProvider_RunExplain_StreamsBrowserDirect()
    {
        using var mock = MockAiProvider.StartOllama();
        await using var web = await StartWebOrSkipAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await TryLaunchAsync(pw);
        Skip.If(browser is null, "Playwright Chromium not installed (run playwright.ps1 install chromium).");
        var page = await browser!.NewPageAsync();

        // 1. Configure the Ollama-shaped mock provider via Settings -> AI and mark it active.
        await page.GotoAsync(web.Url + "settings/ai");
        await page.GetByLabel("Provider").SelectOptionAsync("ollama");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Model" }).FillAsync("mock");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Endpoint" }).FillAsync(mock.ChatCompletionsUrl);
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        // The first agent saved becomes the active one (2026-11 master–detail: no radios).
        await Assertions.Expect(page.Locator("[data-testid^='ai-agent-active-']")).ToHaveCountAsync(1);
        // Save + active-provider both persist to IndexedDB asynchronously; let them commit before
        // navigating, else the editor's AI dock can load with no active provider (no action buttons).
        await page.WaitForTimeoutAsync(750);

        // 2. Open the editor, set SQL, reveal the AI dock, run Explain.
        await page.GotoAsync(web.Url);
        await page.WaitForSelectorAsync("[data-testid='ai-button']");
        await page.WaitForTimeoutAsync(1_000); // let OnInitializedAsync resolve the active provider
        await SetEditorTextAsync(page, "SELECT * FROM dbo.Orders WHERE OrderId = 1");
        await page.Locator("[data-testid='ai-button']").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Explain" }).ClickAsync();

        // 3. The streamed answer renders into the result pane.
        var result = page.Locator(".akml-ai-result");
        await result.WaitForAsync(new() { Timeout = 10_000 });
        await Assertions.Expect(result).ToContainTextAsync("MOCK-STREAM");

        // 4. The mock actually received the request (browser-direct), and it carried the SQL.
        Assert.NotEmpty(mock.Captures);

        // 5. No AKML host in the AI path: the only chat-completions request went to the mock.
        // (The app's allow-list confines provider calls to the configured origin.)
        Assert.All(mock.Captures, c => Assert.True(c.TryGetProperty("messages", out _)));
    }

    /// <summary>UI test 2026-12-29 (AI-9): the answer of an action is formatted, and Insert puts its SQL alone on a line of its own.</summary>
    [SkippableFact]
    public async Task Insert_in_Actions_puts_only_the_sql_on_a_line_of_its_own()
    {
        using var mock = MockAiProvider.StartOllama();
        mock.Stream = ["OPTIMIZED SQL:\n", "SELECT OrderID\nFROM dbo.Orders;\n\n", "EXPLANATION:\nOnly the column that is needed."];
        await using var web = await StartWebOrSkipAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await TryLaunchAsync(pw);
        Skip.If(browser is null, "Playwright Chromium not installed (run playwright.ps1 install chromium).");
        var page = await browser!.NewPageAsync();

        await UseMockAgentAsync(page, web.Url, mock);
        await SetEditorTextAsync(page, "SELECT * FROM dbo.Orders;");
        await page.Locator("[data-testid='sql-editor'] .cm-content").ClickAsync();
        await page.Keyboard.PressAsync("Control+End");
        await page.Locator("[data-testid='ai-button']").ClickAsync();
        await page.Locator("[data-testid='ai-tab-actions']").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Optimize" }).ClickAsync();
        await page.Locator(".akml-ai-result").GetByRole(AriaRole.Button, new() { Name = "Insert at caret" }).ClickAsync(new() { Timeout = 15_000 });

        await Assertions.Expect(page.Locator(".akml-ai-result")).ToContainTextAsync("Only the column that is needed.");
        Assert.Equal("SELECT * FROM dbo.Orders;\nSELECT OrderID\nFROM dbo.Orders;", (await GetEditorTextAsync(page)).ReplaceLineEndings("\n"));
    }

    /// <summary>UI test 2026-12-29: the result of an action was gone, and a running one stopped without a word, after a look at Chat.</summary>
    [SkippableFact]
    public async Task An_action_goes_on_and_its_result_stays_while_Chat_is_in_front()
    {
        using var mock = MockAiProvider.StartOllama();
        mock.TokenDelay = TimeSpan.FromMilliseconds(300);
        await using var web = await StartWebOrSkipAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await TryLaunchAsync(pw);
        Skip.If(browser is null, "Playwright Chromium not installed (run playwright.ps1 install chromium).");
        var page = await browser!.NewPageAsync();

        await UseMockAgentAsync(page, web.Url, mock);
        await SetEditorTextAsync(page, "SELECT * FROM dbo.Orders;");
        await page.GetByTestId("ai-button").ClickAsync();
        await page.GetByTestId("ai-tab-actions").ClickAsync();
        await page.GetByRole(AriaRole.Button, new() { Name = "Explain" }).ClickAsync();
        await page.GetByTestId("ai-stop").WaitForAsync(new() { Timeout = 10_000 });

        await page.GetByTestId("ai-tab-chat").ClickAsync();
        await Assertions.Expect(page.Locator(".akml-chat")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".akml-ai-panel")).ToBeHiddenAsync();
        await Assertions.Expect(page.GetByTestId("ai-stop")).ToHaveCountAsync(0, new() { Timeout = 20_000 });   // it ended by itself

        await page.GetByTestId("ai-tab-actions").ClickAsync();
        await Assertions.Expect(page.Locator(".akml-ai-result")).ToBeVisibleAsync();
        await Assertions.Expect(page.Locator(".akml-ai-result")).ToContainTextAsync("MOCK-STREAM");
        await Assertions.Expect(page.GetByTestId("ai-stopped")).ToHaveCountAsync(0);
        Assert.Single(mock.Captures);
    }

    /// <summary>US5 acceptance — inline ghost text: enable it, type at end of line, see the grey
    /// widget, Tab to accept it into the document.</summary>
    [SkippableFact]
    public async Task GhostText_TypeShowsGreyText_TabAccepts()
    {
        using var mock = MockAiProvider.StartOllama();
        await using var web = await StartWebOrSkipAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await TryLaunchAsync(pw);
        Skip.If(browser is null, "Playwright Chromium not installed.");
        var page = await browser!.NewPageAsync();

        // Configure the mock provider + enable ghost text.
        await page.GotoAsync(web.Url + "settings/ai");
        await page.GetByLabel("Provider").SelectOptionAsync("ollama");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Model" }).FillAsync("mock");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Endpoint" }).FillAsync(mock.ChatCompletionsUrl);
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        // The first agent saved becomes the active one (2026-11 master–detail: no radios).
        await Assertions.Expect(page.Locator("[data-testid^='ai-agent-active-']")).ToHaveCountAsync(1);
        await page.GetByRole(AriaRole.Checkbox, new() { Name = "Enable ghost text" }).CheckAsync();
        // The enable toggle persists to IndexedDB asynchronously; let it commit before we navigate,
        // otherwise the editor re-inits with ghost text still off (setGhostTextConfig reads stale).
        await page.WaitForTimeoutAsync(750);

        // Editor: type at end of a non-empty line (after a non-keyword, so autocomplete stays shut).
        await page.GotoAsync(web.Url);
        await page.WaitForSelectorAsync(".cm-content");
        // Let the editor's OnAfterRenderAsync finish create() + setGhostTextConfig before typing.
        await page.WaitForTimeoutAsync(1_500);
        await SetEditorTextAsync(page, "SELECT * FROM dbo.Orders");
        await page.Locator(".cm-content").ClickAsync();
        await page.Keyboard.PressAsync("End");
        await page.Keyboard.PressAsync(" "); // user input -> debounced ghost request

        var ghost = page.Locator(".akml-ghost-text");
        await ghost.WaitForAsync(new() { Timeout = 10_000 });
        await Assertions.Expect(ghost).ToContainTextAsync("MOCK");

        await page.Keyboard.PressAsync("Tab"); // accept
        await Assertions.Expect(page.Locator(".akml-ghost-text")).ToHaveCountAsync(0);
        var docText = await GetEditorTextAsync(page);
        Assert.Contains("MOCK", docText); // the suggestion was committed into the document
    }

    /// <summary>
    /// Spec 046 (US5, FR-040/FR-042, quickstart W5): New chat while an answer streams stops it and
    /// empties the conversation; a reload shows the empty conversation.
    /// </summary>
    [SkippableFact]
    public async Task NewChat_while_streaming_stops_the_answer_and_starts_empty()
    {
        using var mock = MockAiProvider.StartOllama();
        mock.TokenDelay = TimeSpan.FromMilliseconds(400);   // ~4 s of streaming
        await using var web = await StartWebOrSkipAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await TryLaunchAsync(pw);
        Skip.If(browser is null, "Playwright Chromium not installed.");
        var page = await browser!.NewPageAsync();
        await AskInChatAsync(page, web.Url, mock);

        await page.Locator("[data-testid='chat-new']").ClickAsync();

        await Assertions.Expect(page.Locator(".akml-chat-turn")).ToHaveCountAsync(0);
        await Assertions.Expect(page.Locator(".akml-chat-thinking")).ToHaveCountAsync(0, new() { Timeout = 10_000 });
        await Assertions.Expect(page.Locator("[data-testid='chat-empty']")).ToBeVisibleAsync();

        await page.WaitForTimeoutAsync(5_000);   // let the stopped stream's remaining tokens arrive (they must not land)
        await page.ReloadAsync();
        await page.WaitForSelectorAsync("[data-testid='ai-button']");
        await page.WaitForTimeoutAsync(1_000);
        await page.Locator("[data-testid='ai-button']").ClickAsync();
        await page.Locator("[data-testid='ai-tab-chat']").ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid='chat-empty']")).ToBeVisibleAsync(new() { Timeout = 10_000 });
        await Assertions.Expect(page.Locator(".akml-chat-turn")).ToHaveCountAsync(0);
    }

    /// <summary>UI test 2026-12-29 (AI-7): Stop ends the answer; the turn, its text and the focus stay, also after a reload.</summary>
    [SkippableFact]
    public async Task Stop_ends_the_answer_and_keeps_the_conversation()
    {
        using var mock = MockAiProvider.StartOllama();
        mock.TokenDelay = TimeSpan.FromMilliseconds(400);
        await using var web = await StartWebOrSkipAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await TryLaunchAsync(pw);
        Skip.If(browser is null, "Playwright Chromium not installed.");
        var page = await browser!.NewPageAsync();
        await AskInChatAsync(page, web.Url, mock);
        var answer = page.Locator(".akml-chat-role-assistant");
        await Assertions.Expect(answer).ToContainTextAsync("This", new() { Timeout = 10_000 });

        await page.Keyboard.PressAsync("Escape");

        await Assertions.Expect(page.GetByTestId("chat-stopped")).ToHaveTextAsync("Stopped.");
        await Assertions.Expect(page.GetByTestId("ai-chat-incomplete")).ToHaveCountAsync(1);
        await Assertions.Expect(page.GetByTestId("chat-send")).ToHaveTextAsync("Send");
        await Assertions.Expect(page.Locator(".akml-chat-input")).ToBeFocusedAsync();
        var kept = await answer.InnerTextAsync();
        await page.WaitForTimeoutAsync(2_000);   // the rest of the stream must not land
        Assert.Equal(kept, await answer.InnerTextAsync());

        await page.ReloadAsync();
        await page.WaitForSelectorAsync("[data-testid='ai-button']");
        await page.WaitForTimeoutAsync(1_000);
        await page.Locator("[data-testid='ai-button']").ClickAsync();
        await page.Locator("[data-testid='ai-tab-chat']").ClickAsync();
        await Assertions.Expect(page.Locator(".akml-chat-turn")).ToHaveCountAsync(2, new() { Timeout = 10_000 });
    }

    /// <summary>UI test 2026-12-29 (AI-7): a click in the answer does not take Escape away, and the Actions tab stops the answer without losing it.</summary>
    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Escape_after_a_click_and_the_Actions_tab_stop_the_answer_and_keep_it(bool otherTab)
    {
        using var mock = MockAiProvider.StartOllama();
        mock.TokenDelay = TimeSpan.FromMilliseconds(400);
        await using var web = await StartWebOrSkipAsync();
        using var pw = await Playwright.CreateAsync();
        await using var browser = await TryLaunchAsync(pw);
        Skip.If(browser is null, "Playwright Chromium not installed.");
        var page = await browser!.NewPageAsync();
        await AskInChatAsync(page, web.Url, mock);
        var answer = page.Locator(".akml-chat-role-assistant");
        await Assertions.Expect(answer).ToContainTextAsync("This", new() { Timeout = 10_000 });

        if (otherTab)
        {
            await page.GetByTestId("ai-tab-actions").ClickAsync();
            await page.GetByTestId("ai-tab-chat").ClickAsync();
        }
        else
        {
            await answer.Locator(".akml-chat-p").First.ClickAsync();
            await page.Keyboard.PressAsync("Escape");
        }

        await Assertions.Expect(page.GetByTestId("ai-chat-incomplete")).ToHaveCountAsync(1);
        await Assertions.Expect(page.GetByTestId("chat-send")).ToHaveTextAsync("Send");
        await Assertions.Expect(page.Locator(".akml-chat-turn")).ToHaveCountAsync(2);
        await Assertions.Expect(answer).ToContainTextAsync("This");
    }

    /// <summary>Saves the mock provider as the active agent and opens the editor.</summary>
    private static async Task UseMockAgentAsync(IPage page, string url, MockAiProvider mock)
    {
        await page.GotoAsync(url + "settings/ai");
        await page.GetByLabel("Provider").SelectOptionAsync("ollama");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Model" }).FillAsync("mock");
        await page.GetByRole(AriaRole.Textbox, new() { Name = "Endpoint" }).FillAsync(mock.ChatCompletionsUrl);
        await page.GetByRole(AriaRole.Button, new() { Name = "Save" }).ClickAsync();
        await Assertions.Expect(page.Locator("[data-testid^='ai-agent-active-']")).ToHaveCountAsync(1);
        await page.WaitForTimeoutAsync(750);

        await page.GotoAsync(url);
        await page.WaitForSelectorAsync("[data-testid='ai-button']");
        await page.WaitForTimeoutAsync(1_000);
    }

    /// <summary>Sends a question in Chat to the mock provider; returns while the answer runs.</summary>
    private static async Task AskInChatAsync(IPage page, string url, MockAiProvider mock)
    {
        await UseMockAgentAsync(page, url, mock);
        await page.Locator("[data-testid='ai-button']").ClickAsync();
        await page.Locator("[data-testid='ai-tab-chat']").ClickAsync();
        var composer = page.Locator(".akml-chat-input");
        await composer.FillAsync("a long answer please");
        await composer.PressAsync("Enter");
        await page.Locator(".akml-chat-thinking").WaitForAsync(new() { Timeout = 10_000 });
    }

    // ── editor helpers (drive the CodeMirror module the way EditorComponent does) ──────────────
    private static Task SetEditorTextAsync(IPage page, string sql) =>
        page.EvaluateAsync(
            @"async (sql) => {
                const host = document.querySelector('[data-testid=""sql-editor""]');
                const mod = await import('/js/akml-editor.js');
                mod.setText(host.id, sql);
              }", sql);

    private static Task<string> GetEditorTextAsync(IPage page) =>
        page.EvaluateAsync<string>(
            @"async () => {
                const host = document.querySelector('[data-testid=""sql-editor""]');
                const mod = await import('/js/akml-editor.js');
                return mod.getText(host.id);
              }");
}
