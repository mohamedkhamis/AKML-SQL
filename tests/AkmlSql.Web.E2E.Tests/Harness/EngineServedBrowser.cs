using Microsoft.Playwright;
using Xunit;

namespace AkmlSql.Web.E2E.Tests;

/// <summary>
/// Spec 048 (T050, T077): one browser context on the engine-served page, with the Team mode steps the browser tests share —
/// sign in and out, type into the editor once it is live, dismiss the first sign-in notice, wait for a tab record.
/// </summary>
internal sealed class EngineServedBrowser : IAsyncDisposable
{
    private static readonly LocatorAssertionsToBeVisibleOptions Slow = new() { Timeout = 60_000 };

    private IPlaywright _playwright = null!;
    private IBrowser _browser = null!;
    private IBrowserContext _context = null!;

    public IPage Page { get; private set; } = null!;

    public string Origin { get; private set; } = string.Empty;

    public static async Task<EngineServedBrowser> OpenAsync(SandboxEngine engine, string path = "/")
    {
        var session = new EngineServedBrowser { Origin = $"http://127.0.0.1:{engine.Port}" };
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
