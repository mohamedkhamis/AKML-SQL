using System.Diagnostics;
using System.Text.Json;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Web.E2E.Tests.Harness;
using Deque.AxeCore.Commons;
using Deque.AxeCore.Playwright;
using Microsoft.Playwright;
using MessagePack;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Web.E2E.Tests;

[Collection("Engine served web")]
public sealed class TeamSyncTests(ITestOutputHelper output)
{
    private const string OwnerPassword = "owner violet harbor lamp", Temporary = "temporary violet lantern", Password = "member river lantern 048";
    [Fact]
    public async Task V23_settings_styles_and_snippets_follow_the_user_and_published_content_is_readable_by_another_user()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync("khamis", OwnerPassword, "backup passphrase long enough", webRoot: bundle.Root);
        await using var owner = await TeamTestClient.SignInAsync(engine.Port, "khamis", OwnerPassword);
        await owner.CreateUserAsync("ana", Temporary, BuiltInRoles.Developer);
        await using (var first = await TeamTestClient.SignInAsync(engine.Port, "ana", Temporary))
            Assert.True((await first.SendAsync<PasswordChangeRequest,PasswordChangeResponse>(MessageTypes.PasswordChangeRequest,
                new() { CurrentPassword = Temporary, NewPassword = Password })).Ok);
        await using var ana = await TeamTestClient.SignInAsync(engine.Port, "ana", Password);
        await using var a = await EngineServedBrowser.OpenAsync(engine);
        await a.SignInAsync("ana", Password); await a.DismissFirstSignInNoticeAsync();
        await a.Page.GotoAsync(a.Origin + "/settings/general");
        await a.Page.Locator("#setting-theme-control").SelectOptionAsync("Dark");
        await Assertions.Expect(a.Page.Locator("html")).ToHaveAttributeAsync("data-akml-theme", "dark");
        await a.Page.GotoAsync(a.Origin + "/settings/editor");
        await a.Page.Locator("#setting-editor-font-size-control").FillAsync("21");
        await a.Page.Locator("#setting-editor-font-size-control").PressAsync("Tab");
        var saved = false; var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < TimeSpan.FromSeconds(15))
        {
            var prefs = await ana.SendAsync<PreferencesRequest,PreferencesResponse>(MessageTypes.PreferencesRequest, new());
            if (prefs.Json != null)
            {
                using var document = JsonDocument.Parse(prefs.Json);
                var sections = document.RootElement.GetProperty("sections");
                if (sections.GetProperty("editor").GetProperty("fontSize").GetInt32() == 21 &&
                    sections.GetProperty("general").GetProperty("theme").GetString() == "dark") { saved = true; break; }
            }
            await Task.Delay(100);
        }
        Assert.True(saved, "The theme and editor preferences were not pushed after the two-second quiet period.");
        await a.Page.GotoAsync(a.Origin + "/styles");
        await a.Page.GetByTestId("style-new").ClickAsync();
        await a.Page.GetByTestId("dialog-input").FillAsync("Ana private 048");
        await a.Page.GetByTestId("dialog-confirm").ClickAsync();
        await Assertions.Expect(a.Page.GetByTestId("style-name")).ToHaveTextAsync("Ana private 048");
        await a.Page.GotoAsync(a.Origin + "/snippets");
        await a.Page.GetByTestId("snippet-new").ClickAsync();
        await a.Page.Locator("#akml-snippet-shortcode").FillAsync("ana048");
        await a.Page.Locator("#akml-snippet-title").FillAsync("Ana private snippet 048");
        await a.Page.Locator("#akml-snippet-body").FillAsync("SELECT 'ana 048';");
        await a.Page.GetByTestId("snippet-save").ClickAsync();
        await Assertions.Expect(a.Page.GetByTestId("snippet-status")).ToContainTextAsync("Saved 'ana048'.");
        var snippet = "{\"metadata\":{\"id\":\"ana-private-048\",\"shortcode\":\"ana048\",\"name\":\"Ana private snippet 048\",\"dialect\":\"sqlserver\"},\"body\":[\"SELECT 'ana 048';\"]}";
        await using var b = await EngineServedBrowser.OpenAsync(engine, "/settings/editor");
        var watch = Stopwatch.StartNew();
        var authenticated = new TaskCompletionSource<TimeSpan>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.Page.WebSocket += (_, socket) => socket.FrameReceived += (_, frame) =>
        {
            if (frame.Binary == null) return;
            var message = MessagePackSerializer.Deserialize<RpcMessage>(frame.Binary);
            if (message.MessageType == MessageTypes.HandshakeResponse &&
                MessagePackSerializer.Deserialize<HandshakeResponse>(message.Payload) is { Account: not null, TeamMode: TeamStates.On })
                authenticated.TrySetResult(watch.Elapsed);
        };
        await b.SignInAsync("ana", Password);
        var signedInAt = await authenticated.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await Assertions.Expect(b.Page.Locator("#setting-editor-font-size-control")).ToHaveValueAsync("21", new() { Timeout = 5000 });
        await Assertions.Expect(b.Page.Locator("html")).ToHaveAttributeAsync("data-akml-theme", "dark");
        watch.Stop();
        var syncElapsed = watch.Elapsed - signedInAt;
        output.WriteLine($"SC-011 authenticated handshake to synchronized theme and editor value: {syncElapsed.TotalMilliseconds:0} ms; submission including page reload: {watch.ElapsedMilliseconds} ms.");
        Assert.True(syncElapsed < TimeSpan.FromSeconds(5));
        if (InstalledTestRoot.Current != null)
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Installed sign-in to synchronized settings took {watch.Elapsed.TotalSeconds:0.000} s.");
        await b.DismissFirstSignInNoticeAsync();
        Assert.Contains((await ana.SendAsync<ProfileListRequest,ProfileListResponse>(MessageTypes.ProfileList, new())).Profiles, p => p.Name == "Ana private 048");
        await b.Page.GotoAsync(b.Origin + "/styles");
        await Assertions.Expect(b.Page.GetByText("Ana private 048", new() { Exact = true }).First).ToBeVisibleAsync(new() { Timeout = 60000 });
        await b.Page.GotoAsync(b.Origin + "/snippets");
        await Assertions.Expect(b.Page.GetByText("Ana private snippet 048", new() { Exact = true }).First).ToBeVisibleAsync(new() { Timeout = 60000 });
        var profile = new FormattingProfile(); profile.Metadata.Name = "Team style 048";
        Assert.True((await owner.SendAsync<ProfileSaveRequest,ProfileSaveResponse>(MessageTypes.ProfileSave,
            new() { Name = profile.Metadata.Name, ProfileJson = ProfileSerializer.Serialize(profile) })).Success);
        Assert.True((await owner.SendAsync<TeamContentRequest,TeamContentResponse>(MessageTypes.TeamContentRequest,
            new() { Action = TeamContentActions.PublishStyle, Name = profile.Metadata.Name })).Ok);
        Assert.True((await owner.SendAsync<SnippetSaveRequest,SnippetSaveResponse>(MessageTypes.SnippetSave,
            new() { SnippetJson = snippet.Replace("ana-private-048", "team-source-048").Replace("Ana private snippet 048", "Team snippet 048").Replace("ana048", "team048") })).Success);
        Assert.True((await owner.SendAsync<TeamContentRequest,TeamContentResponse>(MessageTypes.TeamContentRequest,
            new() { Action = TeamContentActions.PublishSnippet, Name = "team-source-048" })).Ok);
        await b.Page.ReloadAsync();
        await b.Page.GetByText("Team snippet 048", new() { Exact = true }).First.ClickAsync();
        await Assertions.Expect(b.Page.Locator("#akml-snippet-body")).ToHaveValueAsync("SELECT 'ana 048';");
        await Assertions.Expect(b.Page.Locator("#akml-snippet-body")).ToBeDisabledAsync();
        Assert.Equal(0, await b.Page.GetByTestId("snippet-unpublish").CountAsync());
        await b.Page.GotoAsync(b.Origin + "/styles");
        await b.Page.Locator("[data-testid=style-row][data-style='Team style 048']").ClickAsync();
        await Assertions.Expect(b.Page.GetByTestId("style-save")).ToBeDisabledAsync();
        await b.Page.GetByTestId("style-set-active").ClickAsync();
        Assert.Equal(0, await b.Page.GetByTestId("style-unpublish").CountAsync());
        await b.Page.GotoAsync(b.Origin + "/");
        await b.TypeInEditorAsync("");
        await b.Page.Keyboard.TypeAsync("team048", new() { Delay = 60 });
        await Assertions.Expect(b.Page.Locator(".cm-tooltip-autocomplete li[aria-selected] .cm-completionLabel"))
            .ToHaveTextAsync("team048", new() { Timeout = 15000 });
        await b.Page.WaitForTimeoutAsync(500); // CodeMirror's settled-list interaction delay.
        await b.Page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(b.Page.Locator(".cm-content")).ToContainTextAsync("SELECT 'ana 048';");
        await b.Page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
        foreach (var theme in new[] { "light", "dark", "high-contrast" })
        {
            await b.Page.GotoAsync(b.Origin + "/snippets");
            await b.Page.GetByText("Team snippet 048", new() { Exact = true }).First.ClickAsync();
            await ApplyThemeAsync(b.Page, theme); await ScanAsync(b.Page, theme, "Team snippets");
            await b.Page.GotoAsync(b.Origin + "/styles");
            await b.Page.Locator("[data-testid=style-row][data-style='Team style 048']").ClickAsync();
            await ApplyThemeAsync(b.Page, theme); await ScanAsync(b.Page, theme, "Team styles");
        }
        output.WriteLine("V23: private styles/snippets across two browser contexts and published team content passed.");
    }

    // UI test 2026-12-29, ST-1: a page left open saves only the setting changed in it.
    [Fact]
    public async Task A_setting_changed_in_a_second_browser_keeps_what_the_first_one_saved()
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync("khamis", OwnerPassword, "backup passphrase long enough", webRoot: bundle.Root);
        await using var account = await TeamTestClient.SignInAsync(engine.Port, "khamis", OwnerPassword);
        await using var a = await EngineServedBrowser.OpenAsync(engine, "/settings/queries");
        await a.SignInAsync("khamis", OwnerPassword); await a.DismissFirstSignInNoticeAsync();
        await using var b = await EngineServedBrowser.OpenAsync(engine, "/settings/queries");
        await b.SignInAsync("khamis", OwnerPassword); await b.DismissFirstSignInNoticeAsync();
        await Assertions.Expect(b.Page.Locator("#setting-queries-max-rows-control")).ToHaveValueAsync("1000", new() { Timeout = 60000 });

        await a.Page.Locator("#setting-queries-max-rows-control").FillAsync("777");
        await a.Page.Locator("#setting-queries-max-rows-control").PressAsync("Tab");
        await WaitForQueriesAsync(account, 777, 30);
        await b.Page.Locator("#setting-queries-timeout-control").FillAsync("45");
        await b.Page.Locator("#setting-queries-timeout-control").PressAsync("Tab");

        await WaitForQueriesAsync(account, 777, 45);
        await Assertions.Expect(b.Page.Locator("#setting-queries-max-rows-control")).ToHaveValueAsync("777");
    }

    private static async Task WaitForQueriesAsync(TeamTestClient account, int maxRows, int timeout)
    {
        var deadline = Stopwatch.StartNew(); string? json = null;
        while (deadline.Elapsed < TimeSpan.FromSeconds(15))
        {
            json = (await account.SendAsync<PreferencesRequest,PreferencesResponse>(MessageTypes.PreferencesRequest, new())).Json;
            if (json != null)
            {
                using var document = JsonDocument.Parse(json);
                var queries = document.RootElement.GetProperty("sections").GetProperty("queries");
                if (queries.GetProperty("maxRows").GetInt32() == maxRows && queries.GetProperty("commandTimeoutSeconds").GetInt32() == timeout) return;
            }
            await Task.Delay(100);
        }
        Assert.Fail($"The account never held {maxRows} rows and {timeout} seconds: {json}");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Legacy_data_is_offered_once_with_keyboard_access_and_originals_preserved(bool accept)
    {
        using var bundle = new EngineServedBundle();
        await using var engine = await SandboxEngine.StartTeamAsync("khamis", OwnerPassword, "backup passphrase long enough", webRoot: bundle.Root);
        await using var browser = await EngineServedBrowser.OpenAsync(engine);
        var page = browser.Page;
        var profile = new FormattingProfile(); profile.Metadata.Name = "Legacy browser style";
        var source = new[] {
            new[] { "themePreference", "current", "{\"Mode\":2}" },
            new[] { "profiles", "legacy-style", JsonSerializer.Serialize(new { Id = "legacy-style", Name = "Legacy browser style", Origin = 1, Profile = profile }) },
            new[] { "profiles", "_active", "legacy-style" },
            new[] { "snippets", "legacy-snippet", "{\"Metadata\":{\"Id\":\"legacy-snippet\",\"Shortcode\":\"legacy048\",\"Title\":\"Legacy browser snippet\"},\"Body\":[\"SELECT 48;\"]}" },
            new[] { "savedSqlConnections", "legacy-connection", "{\"Id\":\"legacy-connection\",\"Name\":\"Legacy browser connection\",\"Server\":\"sql01\",\"WindowsAuth\":false,\"Login\":\"ana\"}" } };
        await page.EvaluateAsync("async rows => { const db = await import('./js/akml-indexeddb.js'); for (const [store,key,value] of rows) await db.set(store,key,value); }", source);
        await browser.SignInAsync("khamis", OwnerPassword); await browser.DismissFirstSignInNoticeAsync();
        await Assertions.Expect(page.GetByTestId("legacy-import-dialog")).ToBeVisibleAsync();
        await Assertions.Expect(page.GetByTestId("legacy-import-dialog")).ToContainTextAsync("1 style");
        await Assertions.Expect(page.GetByTestId("legacy-import-dialog")).ToContainTextAsync("1 snippet");
        await Assertions.Expect(page.GetByTestId("legacy-import-dialog")).ToContainTextAsync("1 saved connection");
        // UI test 2026-12-29, SI-2: the dialog itself has the focus, so an Enter meant for the notice before it answers nothing.
        await Assertions.Expect(page.GetByTestId("legacy-import-dialog")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Shift+Tab");
        await Assertions.Expect(page.GetByTestId("legacy-import-accept")).ToBeFocusedAsync();
        await page.Keyboard.PressAsync("Tab");
        await Assertions.Expect(page.GetByTestId("legacy-import-decline")).ToBeFocusedAsync();
        if (accept)
        {
            await page.EmulateMediaAsync(new() { ReducedMotion = ReducedMotion.Reduce });
            foreach (var theme in new[] { "light", "dark", "high-contrast" })
            { await ApplyThemeAsync(page, theme); await ScanAsync(page, theme, "Legacy import"); }
            await page.GetByTestId("legacy-import-accept").ClickAsync();
            // UI review 2026-12-03, R48: the result is a notification, not a row under the status bar.
            await Assertions.Expect(page.GetByTestId("toast").Filter(new() { HasText = "Imported 5 items." })).ToBeVisibleAsync();
            await page.GotoAsync(browser.Origin + "/styles");
            await Assertions.Expect(page.Locator("[data-testid=style-row][data-style='Legacy browser style']")).ToBeVisibleAsync(new() { Timeout = 60000 });
            await page.GotoAsync(browser.Origin + "/snippets");
            await Assertions.Expect(page.GetByText("Legacy browser snippet", new() { Exact = true })).ToBeVisibleAsync(new() { Timeout = 60000 });
        }
        else
        {
            await page.Keyboard.PressAsync("Escape");   // Ask me later: the question comes back with the page
            await Assertions.Expect(page.GetByTestId("legacy-import-dialog")).ToHaveCountAsync(0);
            await page.ReloadAsync();
            await page.GetByTestId("legacy-import-decline").ClickAsync(new() { Timeout = 60000 });
        }
        await Assertions.Expect(page.GetByTestId("legacy-import-dialog")).ToHaveCountAsync(0);
        await page.ReloadAsync();
        await Assertions.Expect(page.GetByTestId("status-account")).ToBeVisibleAsync(new() { Timeout = 60000 });
        await Assertions.Expect(page.GetByTestId("legacy-import-dialog")).ToHaveCountAsync(0);
        var originals = await page.EvaluateAsync<string[][]>("async rows => { const db = await import('./js/akml-indexeddb.js'); const result = []; for (const [store,key] of rows) { const item = (await db.listGlobal(store)).find(r => r.key === key); result.push([store,key,item?.value]); } return result; }", source);
        Assert.Equal(source.SelectMany(r => r), originals.SelectMany(r => r));
        var decision = await page.EvaluateAsync<string>("async () => JSON.parse(await (await import('./js/akml-indexeddb.js')).get('teamAuth','legacyImport')).decision");
        Assert.Equal(accept ? "imported" : "declined", decision);
        output.WriteLine($"V23 legacy {(accept ? "import" : "decline")}: choice persisted, original records unchanged.");
    }

    private static async Task ApplyThemeAsync(IPage page, string theme)
    {
        await page.EvaluateAsync("async mode => (await import('./js/akml-theme.js')).apply(mode)", theme);
        await page.WaitForFunctionAsync("() => document.getElementById('akml-theme-css').sheet != null");
    }

    private async Task ScanAsync(IPage page, string theme, string surface)
    {
        var result = await page.RunAxe(new AxeRunOptions { RunOnly = new RunOnlyOptions { Type = "tag", Values = new() { "wcag2a", "wcag2aa", "best-practice" } } });
        output.WriteLine($"{theme}, {surface}: {result.Violations.Length} axe violations.");
        Assert.True(result.Violations.Length == 0, string.Join("\n", result.Violations.Select(v => $"{theme}, {surface}: {v.Id} {v.Help} {string.Join(" ; ", v.Nodes.Select(n => $"{n.Target}: {n.Any?.FirstOrDefault()?.Message}"))}")));
    }
}
