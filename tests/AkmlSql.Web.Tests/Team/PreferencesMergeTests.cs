using System.Text.Json;
using System.Text.Json.Nodes;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Text;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Settings;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, ST-1: a browser saves only the settings that were changed in it. A page left open used to send its
/// whole copy, so changing one setting there put back older values of everything another browser had saved since.
/// </summary>
public sealed class PreferencesMergeTests
{
    /// <summary>The account on an engine that merges, as <c>PreferenceStore</c> does.</summary>
    private sealed class Account
    {
        public ManualPreferenceTime Clock { get; } = new();
        public string? Json { get; set; }
        public DateTimeOffset? Stamp { get; set; }
        public bool Reachable { get; set; } = true;
        public bool Saves { get; set; } = true;
        /// <summary>Runs while a save is on its way.</summary>
        public Func<Task>? DuringSave { get; set; }
        public JsonNode Sections => JsonNode.Parse(Json!)!["sections"]!;

        public PreferencesResponse Answer(PreferencesRequest request)
        {
            if (!Reachable) return new() { Ok = false };
            if (request.Action == "set")
            {
                DuringSave?.Invoke().GetAwaiter().GetResult(); DuringSave = null;
                if (!Saves) return new() { Ok = false, Json = Json, UpdatedUtc = Stamp };
                if (request.Patch != null && Json != null)
                {
                    var document = (JsonObject)JsonNode.Parse(Json)!;
                    JsonMergePatch.Apply((JsonObject)document["sections"]!, (JsonObject)JsonNode.Parse(request.Patch)!);
                    Json = document.ToJsonString();
                }
                else Json = request.Json;
                Stamp = Stamp >= Clock.GetUtcNow() ? Stamp.Value.AddTicks(1) : Clock.GetUtcNow();
            }
            return new() { Ok = true, Json = Json, UpdatedUtc = Stamp };
        }
    }

    /// <summary>One browser: its stores stay when the page is opened again.</summary>
    private sealed class Browser(Account account) : IDisposable
    {
        public SettingsStoresHost Host { get; } = new();
        public FakeTeamAdminClient Admin { get; } = new();
        public PreferencesSync Sync { get; private set; } = null!;
        public Account Account => account;
        public List<PreferencesRequest> Saves => Admin.PreferenceRequests.Where(r => r.Action == "set").ToList();

        public async Task OpenAsync()
        {
            Admin.PreferenceAnswer = account.Answer;
            Sync = Page(Host);
            await Sync.StartAsync();
        }

        /// <summary>The same browser's stores behind another page (a reload, or a second tab).</summary>
        public PreferencesSync Page(SettingsStoresHost host) =>
            new(Admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, account.Clock);

        public async Task ReloadAsync()
        {
            Sync.Dispose();
            await Host.Editor.ReloadAsync(); await Host.Queries.ReloadAsync(); await Host.Analysis.ReloadAsync();
            await OpenAsync();
        }

        public async Task ChangeQueriesAsync(Action<ExecutionSettings> change)
        {
            var s = await Host.Queries.GetAsync();
            var next = new ExecutionSettings { MaxRows = s.MaxRows, CommandTimeoutSeconds = s.CommandTimeoutSeconds, ShowColumnTypes = s.ShowColumnTypes, RetainLineBreaksOnCopy = s.RetainLineBreaksOnCopy };
            change(next); await Host.Queries.SetAsync(next);
        }

        public async Task ChangeEditorAsync(Action<EditorSettings> change)
        {
            var s = await Host.Editor.GetAsync();
            var next = new EditorSettings { FontSize = s.FontSize, WordWrap = s.WordWrap, TabSize = s.TabSize, FontFamily = s.FontFamily };
            change(next); await Host.Editor.SetAsync(next);
        }

        public async Task ChangeRulesAsync(Action<Dictionary<string, string>> change)
        {
            var s = await Host.Analysis.GetAsync(); change(s.RuleOverrides); await Host.Analysis.SetAsync(s);
        }

        public void Dispose() => Sync?.Dispose();
    }

    private static async Task<Browser> OpenAsync(Account account)
    {
        var browser = new Browser(account); await browser.OpenAsync(); return browser;
    }

    private static void Quiet(Account account) => account.Clock.Advance(TimeSpan.FromSeconds(5));

    /// <summary>Goes on until the answer that was held back is dealt with and what was changed meanwhile is saved too.</summary>
    private static void SecondSave(Browser browser) =>
        Assert.True(SpinWait.SpinUntil(() => { Thread.Sleep(5); Quiet(browser.Account); return browser.Saves.Count == 2 && browser.Sync.Error == null; }, 5000));

    private static void SamePatch(string expected, PreferencesRequest request) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(request.Patch!)), $"expected {expected}, got {request.Patch}");

    /// <summary>An account that already has a document, as after the first change ever made in it.</summary>
    private static async Task<Account> AccountWithSettingsAsync()
    {
        var account = new Account();
        using var first = await OpenAsync(account);
        await first.Host.Theme.SetAsync(ThemeMode.Light); Quiet(account);
        Assert.NotNull(account.Json);
        return account;
    }

    /// <summary>CA-2: a control changes one value in what is stored; the other window's change is not sent as this one's.</summary>
    [Fact]
    public async Task Only_the_setting_changed_here_is_sent_when_another_window_of_the_browser_changed_others()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account);
        var otherWindow = new SettingsStoresHost(a.Host.Db);   // it was closed before it sent anything
        await otherWindow.Queries.SetAsync(new ExecutionSettings { MaxRows = 777, ShowColumnTypes = true });
        await otherWindow.Editor.SetAsync(new EditorSettings { FontSize = 21 });
        await otherWindow.Analysis.SetAsync(new WebAnalysisSettings { RuleOverrides = new() { ["PE001"] = "off" } });

        await ((IExecutionSettingsStore)a.Host.Queries).UpdateAsync(s => s.CommandTimeoutSeconds = 45);
        await ((IEditorSettingsStore)a.Host.Editor).UpdateAsync(s => s.WordWrap = true);
        await ((IAnalysisSettingsStore)a.Host.Analysis).UpdateAsync(s => s.AutoAnalyseOnFormat = false);
        var (queries, editor) = (await a.Host.Queries.GetAsync(), await a.Host.Editor.GetAsync());
        Assert.Equal((777, 45, 21, true), (queries.MaxRows, queries.CommandTimeoutSeconds, editor.FontSize, editor.WordWrap));
        Quiet(account);

        SamePatch("""{"queries":{"commandTimeoutSeconds":45},"editor":{"wordWrap":true},"codeAnalysis":{"autoAnalyseOnFormat":false}}""", Assert.Single(a.Saves));
    }

    [Fact]
    public async Task A_change_in_a_second_browser_keeps_what_the_first_one_saved()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await a.ChangeQueriesAsync(s => s.MaxRows = 777); Quiet(account);

        await b.ChangeEditorAsync(s => s.WordWrap = true); Quiet(account);

        SamePatch("""{"editor":{"wordWrap":true}}""", Assert.Single(b.Saves));
        using var fresh = await OpenAsync(account);
        Assert.Equal(777, (await fresh.Host.Queries.GetAsync()).MaxRows);
        Assert.True((await fresh.Host.Editor.GetAsync()).WordWrap);

        // The page that saved shows the account's settings now, and taking them is not a change of its own.
        Assert.Equal(777, (await b.Host.Queries.GetAsync()).MaxRows);
        Quiet(account); Assert.Single(b.Saves);
        await b.ChangeQueriesAsync(s => s.CommandTimeoutSeconds = 45); Quiet(account);
        SamePatch("""{"queries":{"commandTimeoutSeconds":45}}""", b.Saves[1]);
        Assert.Equal(777, (int)account.Sections["queries"]!["maxRows"]!);
    }

    [Fact]
    public async Task Two_settings_of_one_section_changed_in_two_browsers_are_both_kept_and_the_last_change_of_one_setting_wins()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await a.ChangeEditorAsync(s => { s.FontSize = 21; s.TabSize = 2; }); Quiet(account);
        await b.ChangeEditorAsync(s => { s.WordWrap = true; s.TabSize = 8; }); Quiet(account);
        var editor = account.Sections["editor"]!;
        Assert.Equal(21, (int)editor["fontSize"]!); Assert.True((bool)editor["wordWrap"]!); Assert.Equal(8, (int)editor["tabSize"]!);
    }

    [Fact]
    public async Task A_rule_brought_back_in_one_browser_leaves_the_rules_another_one_changed()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account);
        await a.ChangeRulesAsync(r => { r["PE001"] = "off"; r["BP001"] = "error"; }); Quiet(account);
        using var b = await OpenAsync(account);
        await a.ChangeRulesAsync(r => r["ST001"] = "off"); Quiet(account);

        await b.ChangeRulesAsync(r => r.Remove("PE001")); Quiet(account);

        SamePatch("""{"codeAnalysis":{"ruleOverrides":{"PE001":null}}}""", Assert.Single(b.Saves));
        Assert.Equal(new[] { "BP001", "ST001" }, account.Sections["codeAnalysis"]!["ruleOverrides"]!.AsObject().Select(p => p.Key).Order());
        Assert.Equal(new[] { "BP001", "ST001" }, (await b.Host.Analysis.GetAsync()).RuleOverrides.Keys.Order());
    }

    [Fact]
    public async Task A_change_left_unsent_by_a_reload_joins_what_another_browser_saved_since()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await b.ChangeQueriesAsync(s => s.CommandTimeoutSeconds = 45);
        b.Sync.Dispose();
        await a.ChangeQueriesAsync(s => s.MaxRows = 777); Quiet(account);

        await b.ReloadAsync();

        SamePatch("""{"queries":{"commandTimeoutSeconds":45}}""", Assert.Single(b.Saves));
        Assert.Equal(777, (int)account.Sections["queries"]!["maxRows"]!); Assert.Equal(45, (int)account.Sections["queries"]!["commandTimeoutSeconds"]!);
        var here = await b.Host.Queries.GetAsync();
        Assert.Equal((777, 45), (here.MaxRows, here.CommandTimeoutSeconds));
        await b.ReloadAsync(); Quiet(account);
        Assert.Single(b.Saves);
    }

    [Fact]
    public async Task A_change_made_while_the_first_read_failed_is_sent_alone()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account);
        await a.ChangeQueriesAsync(s => s.MaxRows = 777); Quiet(account);
        account.Reachable = false;
        using var b = await OpenAsync(account);
        await b.ChangeEditorAsync(s => s.WordWrap = true); Quiet(account);
        Assert.NotNull(b.Sync.Error);
        account.Reachable = true; account.Clock.Advance(TimeSpan.FromMinutes(2));

        SamePatch("""{"editor":{"wordWrap":true}}""", Assert.Single(b.Saves));
        Assert.Null(b.Sync.Error);
        Assert.Equal(777, (await b.Host.Queries.GetAsync()).MaxRows);
        Assert.Equal(777, (int)account.Sections["queries"]!["maxRows"]!); Assert.True((bool)account.Sections["editor"]!["wordWrap"]!);
    }

    [Fact]
    public async Task A_change_taken_back_after_a_failed_save_is_sent_as_it_is_now()
    {
        var account = await AccountWithSettingsAsync();
        using var b = await OpenAsync(account);
        account.Saves = false;
        await b.ChangeEditorAsync(s => { s.FontSize = 22; s.WordWrap = true; }); Quiet(account);
        await b.ChangeEditorAsync(s => s.FontSize = 13);
        account.Saves = true; account.Clock.Advance(TimeSpan.FromMinutes(2));
        SamePatch("""{"editor":{"fontSize":13,"wordWrap":true}}""", b.Saves[^1]);
        Assert.Null(b.Sync.Error);
    }

    // The page may go while the save is on its way, or between it and the change made meanwhile: both are still owed.
    [Fact]
    public async Task A_save_on_its_way_and_a_change_made_meanwhile_are_both_kept_for_the_next_page()
    {
        var account = await AccountWithSettingsAsync();
        using var b = await OpenAsync(account);
        await b.ChangeEditorAsync(s => { s.WordWrap = true; s.FontSize = 22; });
        string? owed = null;
        account.DuringSave = async () =>
        {
            await b.ChangeEditorAsync(s => s.FontSize = 13);   // back to what it was before the save
            owed = await b.Host.Db.GetAsync(StoreNames.AnalysisSettings, "team-settings-owed");
        };
        account.Clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse("""{"wordWrap":true,"fontSize":13}"""), JsonNode.Parse(owed!)!["patch"]!["editor"]), owed);
        Assert.Equal(13, (await b.Host.Editor.GetAsync()).FontSize);
        Quiet(account);
        SamePatch("""{"editor":{"fontSize":13}}""", b.Saves[1]);
        Assert.Null(await b.Host.Db.GetAsync(StoreNames.AnalysisSettings, "team-settings-owed"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Restore_all_in_a_page_that_is_behind_restores_every_setting_of_the_account(bool leftByAReload)
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await a.ChangeQueriesAsync(s => s.MaxRows = 777); await a.ChangeRulesAsync(r => r["PE001"] = "off"); Quiet(account);

        await b.Host.Portability.RestoreAllAsync();
        await b.Sync.DefaultsRestoredAsync(b.Host.Sections.Select(s => s.ExportKey));
        if (leftByAReload) await b.ReloadAsync();
        Quiet(account);

        Assert.Equal(1000, (int)account.Sections["queries"]!["maxRows"]!);
        Assert.Empty(account.Sections["codeAnalysis"]!["ruleOverrides"]!.AsObject());
        Assert.Equal("system", (string)account.Sections["general"]!["theme"]!);
        Assert.Equal(PreferencesSync.Sections, account.Sections.AsObject().Select(p => p.Key));
        Assert.Equal(1000, (await b.Host.Queries.GetAsync()).MaxRows);
        Assert.Empty((await b.Host.Analysis.GetAsync()).RuleOverrides);
    }

    [Fact]
    public async Task Restore_defaults_of_one_section_leaves_the_other_sections_of_the_account()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await a.ChangeQueriesAsync(s => s.MaxRows = 777); await a.ChangeEditorAsync(s => s.FontSize = 21); Quiet(account);
        await b.Host.Section("queries").ResetAsync();
        await b.Sync.DefaultsRestoredAsync(new[] { "queries" }); Quiet(account);
        Assert.Equal(1000, (int)account.Sections["queries"]!["maxRows"]!);
        Assert.Equal(21, (int)account.Sections["editor"]!["fontSize"]!);
        Assert.Equal(21, (await b.Host.Editor.GetAsync()).FontSize);
    }

    [Fact]
    public async Task An_imported_file_is_a_change_of_every_setting_it_names_and_of_no_other()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await a.ChangeQueriesAsync(s => { s.MaxRows = 777; s.CommandTimeoutSeconds = 99; }); await a.ChangeRulesAsync(r => r["PE001"] = "off"); Quiet(account);

        // The row limit is the one this page still shows; the style is one it does not have.
        const string file = """{"format":"akmlsql-web-settings","version":1,"sections":{"queries":{"maxRows":1000,"unknown":1},"format":{"activeStyleId":"gone"},"codeAnalysis":{"ruleOverrides":{"BP001":"error"}},"layout":{"navVisible":true}}}""";
        Assert.True((await b.Host.Portability.ImportAsync(file)).Ok);
        await b.Sync.SettingsImportedAsync(file); Quiet(account);

        SamePatch("""{"queries":{"maxRows":1000},"codeAnalysis":{"ruleOverrides":{"BP001":"error","PE001":null}}}""", Assert.Single(b.Saves));
        Assert.Equal(1000, (int)account.Sections["queries"]!["maxRows"]!); Assert.Equal(99, (int)account.Sections["queries"]!["commandTimeoutSeconds"]!);
        Assert.Equal(new[] { "BP001" }, (await b.Host.Analysis.GetAsync()).RuleOverrides.Keys);
        Assert.Equal(99, (await b.Host.Queries.GetAsync()).CommandTimeoutSeconds);
    }

    // An import skips a section with a value of the wrong kind as a whole, and takes the nearest value for one out of range.
    [Fact]
    public async Task A_section_the_import_skipped_changes_nothing_in_the_account()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await a.ChangeQueriesAsync(s => { s.MaxRows = 777; s.CommandTimeoutSeconds = 77; }); await a.ChangeRulesAsync(r => r["PE001"] = "off"); await a.ChangeEditorAsync(s => s.TabSize = 2); Quiet(account);

        const string file = """{"format":"akmlsql-web-settings","version":1,"sections":{"general":{"theme":"purple"},"queries":{"maxRows":"many","commandTimeoutSeconds":20},"editor":{"fontSize":99,"tabSize":4},"codeAnalysis":{"enabled":1,"ruleOverrides":{}}}}""";
        Assert.True((await b.Host.Portability.ImportAsync(file)).Ok);
        await b.Sync.SettingsImportedAsync(file); Quiet(account);

        SamePatch($$$"""{"editor":{"fontSize":{{{EditorSettings.MaxFontSize}}},"tabSize":4}}""", Assert.Single(b.Saves));
        var here = await b.Host.Queries.GetAsync();
        Assert.Equal((777, 77), (here.MaxRows, here.CommandTimeoutSeconds));
        Assert.Equal(777, (int)account.Sections["queries"]!["maxRows"]!); Assert.Equal(77, (int)account.Sections["queries"]!["commandTimeoutSeconds"]!);
        Assert.Equal("off", (string)account.Sections["codeAnalysis"]!["ruleOverrides"]!["PE001"]!);
    }

    // A browser from before the patches: it holds the stamp of its last save and, for an unsent change, a mark with a stamp only.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_unsent_change_marked_by_the_version_before_is_sent_unless_the_account_moved(bool moved)
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        b.Sync.Dispose();
        await b.ChangeQueriesAsync(s => s.CommandTimeoutSeconds = 45);
        await b.Host.Db.SetAsync(StoreNames.AnalysisSettings, "team-settings-owed", JsonSerializer.Serialize(account.Stamp));
        if (moved) { await a.ChangeQueriesAsync(s => s.MaxRows = 777); Quiet(account); }

        await b.ReloadAsync(); Quiet(account);

        Assert.Equal(moved ? 777 : 1000, (int)account.Sections["queries"]!["maxRows"]!);
        Assert.Equal(moved ? 30 : 45, (int)account.Sections["queries"]!["commandTimeoutSeconds"]!);
        Assert.Equal(moved ? 30 : 45, (await b.Host.Queries.GetAsync()).CommandTimeoutSeconds);
        Assert.Null(await b.Host.Db.GetAsync(StoreNames.AnalysisSettings, "team-settings-owed"));
    }

    [Fact]
    public async Task What_this_browser_cannot_show_is_not_its_change()
    {
        var account = await AccountWithSettingsAsync();
        var document = (JsonObject)JsonNode.Parse(account.Json!)!;
        document["sections"]!["format"]!["activeStyleId"] = "engine:Khamis private";
        document["sections"]!["editor"]!["fontSize"] = 99;
        document["sections"]!["editor"]!["later"] = "kept";
        account.Json = document.ToJsonString();
        using var b = await OpenAsync(account);
        await b.ChangeEditorAsync(s => s.WordWrap = true); Quiet(account);
        SamePatch("""{"editor":{"wordWrap":true}}""", Assert.Single(b.Saves));
        Assert.Equal("engine:Khamis private", (string)account.Sections["format"]!["activeStyleId"]!);
        Assert.Equal("kept", (string)account.Sections["editor"]!["later"]!);
    }

    [Fact]
    public async Task Taking_the_accounts_settings_keeps_the_toolbars_limits_of_this_session()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        b.Host.Queries.SessionOverride = new() { MaxRows = 5 };
        await a.ChangeQueriesAsync(s => s.ShowColumnTypes = true); Quiet(account);
        await b.Host.Theme.SetAsync(ThemeMode.Dark); Quiet(account);
        Assert.True((await b.Host.Queries.GetAsync()).ShowColumnTypes);
        Assert.Equal(5, b.Host.Queries.SessionOverride?.MaxRows);
    }

    // Opening Settings reads again what another tab of this browser saved: that is the other tab's change, sent by it.
    [Fact]
    public async Task What_another_tab_saved_is_not_sent_again_by_this_one()
    {
        var account = await AccountWithSettingsAsync();
        using var other = await OpenAsync(account); using var tab1 = await OpenAsync(account);
        await tab1.ChangeQueriesAsync(s => s.MaxRows = 777); Quiet(account);
        await other.ChangeQueriesAsync(s => s.MaxRows = 500); Quiet(account);
        using var tab2 = await OpenAsync(account);   // stands for a tab of the first browser that was opened before 777
        await tab2.Host.Db.SetAsync(StoreNames.AnalysisSettings, "executionSettings", JsonSerializer.Serialize(new ExecutionSettings { MaxRows = 777 }));
        await tab2.Host.Queries.ReloadAsync();
        await tab2.ChangeQueriesAsync(s => s.CommandTimeoutSeconds = 45); Quiet(account);
        SamePatch("""{"queries":{"commandTimeoutSeconds":45}}""", Assert.Single(tab2.Saves));
        Assert.Equal(500, (await tab2.Host.Queries.GetAsync()).MaxRows);
    }

    // A tab closed within the two quiet seconds cannot send its change, and the tab left open sends its own one later.
    [Fact]
    public async Task What_a_closed_tab_left_unsent_goes_with_the_next_save_of_the_tab_left_open()
    {
        const string left = """{"patch":{"editor":{"fontSize":21},"codeAnalysis":{"ruleOverrides":{"BP001":"error"}}},"replacesRules":true}""";
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await a.ChangeRulesAsync(r => r["PE001"] = "off"); Quiet(account);
        await b.Host.Db.SetAsync(StoreNames.AnalysisSettings, "team-settings-owed", left);

        account.Saves = false;
        await b.ChangeEditorAsync(s => s.WordWrap = true); Quiet(account);
        SamePatch("""{"editor":{"fontSize":21,"wordWrap":true},"codeAnalysis":{"ruleOverrides":{"BP001":"error","PE001":null}}}""", Assert.Single(b.Saves));
        account.Saves = true; account.Clock.Advance(TimeSpan.FromMinutes(2));

        SamePatch(b.Saves[0].Patch!, b.Saves[1]);
        var editor = account.Sections["editor"]!;
        Assert.Equal((21, true), ((int)editor["fontSize"]!, (bool)editor["wordWrap"]!));
        Assert.Equal(new[] { "BP001" }, account.Sections["codeAnalysis"]!["ruleOverrides"]!.AsObject().Select(p => p.Key));
        Assert.Equal(21, (await b.Host.Editor.GetAsync()).FontSize);
        Assert.Null(await b.Host.Db.GetAsync(StoreNames.AnalysisSettings, "team-settings-owed"));

        // Changed here since: the later value wins.
        await b.Host.Db.SetAsync(StoreNames.AnalysisSettings, "team-settings-owed", left);
        await b.ChangeEditorAsync(s => s.FontSize = 15); Quiet(account);
        Assert.Equal(15, (int)account.Sections["editor"]!["fontSize"]!);
        Assert.Equal(2, b.Saves.Count(s => !s.Patch!.Contains("15")));
    }

    [Fact]
    public async Task The_first_document_of_an_account_holds_what_a_closed_tab_left_unsent()
    {
        var account = new Account();
        using var b = await OpenAsync(account);
        await b.Host.Db.SetAsync(StoreNames.AnalysisSettings, "team-settings-owed", """{"patch":{"editor":{"fontSize":21}},"replacesRules":false}""");
        await b.ChangeQueriesAsync(s => s.MaxRows = 777); Quiet(account);
        Assert.Equal(21, (int)account.Sections["editor"]!["fontSize"]!); Assert.Equal(777, (int)account.Sections["queries"]!["maxRows"]!);
    }

    // The database of a browser answers later, and the person goes on meanwhile.
    [Fact]
    public async Task A_change_made_while_the_accounts_settings_are_taken_over_is_kept_and_sent()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await a.ChangeEditorAsync(s => { s.WordWrap = true; s.TabSize = 2; }); await a.ChangeQueriesAsync(s => { s.MaxRows = 777; s.CommandTimeoutSeconds = 77; }); Quiet(account);
        var stored = new TaskCompletionSource();
        b.Host.Db.Slow["editorSettings"] = stored.Task;

        await b.Host.Theme.SetAsync(ThemeMode.Dark); Quiet(account);
        Assert.True((await b.Host.Editor.GetAsync()).WordWrap);   // being taken over
        await b.ChangeEditorAsync(s => { s.FontSize = 21; s.TabSize = 8; });
        await b.ChangeQueriesAsync(s => s.CommandTimeoutSeconds = 88);
        Assert.Contains("88", await b.Host.Db.GetAsync(StoreNames.AnalysisSettings, "team-settings-owed"));
        stored.SetResult(); SecondSave(b);

        SamePatch("""{"editor":{"fontSize":21,"tabSize":8},"queries":{"commandTimeoutSeconds":88}}""", b.Saves[1]);
        var here = await b.Host.Queries.GetAsync();
        Assert.Equal((777, 88), (here.MaxRows, here.CommandTimeoutSeconds));
        Assert.Equal(777, (int)account.Sections["queries"]!["maxRows"]!); Assert.True((bool)account.Sections["editor"]!["wordWrap"]!);
        Quiet(account); Assert.Equal(2, b.Saves.Count);
    }

    // The store has the new value at once and says so when the database has it: the take-over can come in between.
    [Fact]
    public async Task A_change_still_being_stored_when_the_take_over_begins_is_kept_and_sent()
    {
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        await a.ChangeQueriesAsync(s => s.MaxRows = 777); Quiet(account);
        var stored = new TaskCompletionSource();
        await b.Host.Theme.SetAsync(ThemeMode.Dark);
        b.Host.Db.Slow["executionSettings"] = stored.Task;
        var change = b.ChangeQueriesAsync(s => s.CommandTimeoutSeconds = 88);
        Quiet(account);
        stored.SetResult(); await change; SecondSave(b);
        SamePatch("""{"queries":{"commandTimeoutSeconds":88}}""", b.Saves[1]);
        var here = await b.Host.Queries.GetAsync();
        Assert.Equal((777, 88), (here.MaxRows, here.CommandTimeoutSeconds));
        Assert.Equal(777, (int)account.Sections["queries"]!["maxRows"]!); Assert.Equal(88, (int)account.Sections["queries"]!["commandTimeoutSeconds"]!);
    }

    // Looking a style up asks the engine: the longest part of a take-over on a slow link.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_changed_while_the_accounts_style_is_looked_up_is_kept_and_sent(bool anotherStyle)
    {
        const string shared = "user.shared";
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        foreach (var browser in new[] { a, b }) await browser.Host.Profiles.SaveAsync(shared, new() { Metadata = new() { Name = "Shared" } });
        await a.Host.Profiles.SetActiveIdAsync(shared); await a.ChangeQueriesAsync(s => s.MaxRows = 777); Quiet(account);
        var found = new TaskCompletionSource();
        b.Host.Db.Slow[shared] = found.Task;

        await b.Host.Theme.SetAsync(ThemeMode.Dark); Quiet(account);
        Assert.Equal(777, (await b.Host.Queries.GetAsync()).MaxRows);   // nothing else waits for the style
        await b.ChangeQueriesAsync(s => s.CommandTimeoutSeconds = 88);
        if (anotherStyle) await b.Host.Profiles.SetActiveIdAsync("builtin.ansi");
        found.SetResult(); SecondSave(b);

        var style = anotherStyle ? "builtin.ansi" : shared;
        Assert.Equal(style, await b.Host.Profiles.GetActiveIdAsync());
        Assert.Equal(style, (string)account.Sections["format"]!["activeStyleId"]!);
        Assert.Equal(88, (int)account.Sections["queries"]!["commandTimeoutSeconds"]!);
        Assert.Equal(anotherStyle, b.Saves[1].Patch!.Contains("activeStyleId"));   // the style taken over is no change of this page
        Assert.Equal(2, b.Saves.Count);
    }

    [Fact]
    public async Task A_save_that_worked_is_no_failure_when_the_answer_cannot_be_taken_over()
    {
        const string shared = "user.shared";
        var account = await AccountWithSettingsAsync();
        using var a = await OpenAsync(account); using var b = await OpenAsync(account);
        foreach (var browser in new[] { a, b }) await browser.Host.Profiles.SaveAsync(shared, new() { Metadata = new() { Name = "Shared" } });
        await a.Host.Profiles.SetActiveIdAsync(shared); Quiet(account);
        account.Saves = false;
        await b.Host.Theme.SetAsync(ThemeMode.Dark); Quiet(account);
        Assert.NotNull(b.Sync.Error);
        account.Saves = true; b.Host.Db.Slow[shared] = Task.FromException(new InvalidOperationException("the link was cut"));
        account.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(b.Sync.Error);

        await b.Host.Theme.SetAsync(ThemeMode.Light); Quiet(account);
        Assert.Equal(shared, await b.Host.Profiles.GetActiveIdAsync());
    }

    // Two tabs of one browser share the mark: closed together, neither one's change is lost.
    [Fact]
    public async Task What_another_tab_still_owes_stays_in_the_mark()
    {
        var account = await AccountWithSettingsAsync();
        using var b = await OpenAsync(account);
        await b.Host.Db.SetAsync(StoreNames.AnalysisSettings, "team-settings-owed", """{"patch":{"editor":{"wordWrap":true,"tabSize":2}},"replacesRules":false}""");
        await b.ChangeEditorAsync(s => s.FontSize = 20); await b.ChangeEditorAsync(s => s.TabSize = 8);

        await b.ReloadAsync(); Quiet(account);

        SamePatch("""{"editor":{"wordWrap":true,"tabSize":8,"fontSize":20}}""", Assert.Single(b.Saves));
        Assert.Null(await b.Host.Db.GetAsync(StoreNames.AnalysisSettings, "team-settings-owed"));

        // What another tab changed while a save was on its way stays owed after it.
        const string other = """{"patch":{"editor":{"wordWrap":false}},"replacesRules":false}""";
        await b.Host.Theme.SetAsync(ThemeMode.Dark);
        account.DuringSave = () => b.Host.Db.SetAsync(StoreNames.AnalysisSettings, "team-settings-owed", other);
        Quiet(account);
        Assert.Equal(other, await b.Host.Db.GetAsync(StoreNames.AnalysisSettings, "team-settings-owed"));
    }

    [Fact]
    public async Task A_save_that_changes_nothing_is_not_sent()
    {
        var account = await AccountWithSettingsAsync();
        using var b = await OpenAsync(account);
        await b.ChangeEditorAsync(_ => { }); Quiet(account); await b.Sync.PushAsync();
        Assert.Empty(b.Saves);
    }

    [Fact]
    public async Task The_first_save_of_an_account_stores_the_whole_document()
    {
        var account = new Account();
        using var b = await OpenAsync(account);
        await b.ChangeEditorAsync(s => s.FontSize = 18); Quiet(account);
        Assert.Equal(PreferencesSync.Sections, account.Sections.AsObject().Select(p => p.Key));
    }
}
