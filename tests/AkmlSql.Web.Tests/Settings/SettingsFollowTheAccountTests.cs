using AkmlSql.Web.Services;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test 2026-12-29, ST-1: an open Settings page shows the settings taken over from the account, and its next save keeps
/// them; what is restored or imported there is told to the synchronization.
/// </summary>
public sealed class SettingsFollowTheAccountTests : IDisposable
{
    private sealed class Sync : IPreferencesSync
    {
        public List<string> Restored { get; } = new();
        public List<string> Imported { get; } = new();
        public string? Error => null;
        public Task StartAsync() => Task.CompletedTask;
        public Task PushAsync() => Task.CompletedTask;
        public Task DefaultsRestoredAsync(IEnumerable<string> sections) { Restored.Add(string.Join(',', sections)); return Task.CompletedTask; }
        public Task SettingsImportedAsync(string json) { Imported.Add(json); return Task.CompletedTask; }
    }

    private readonly SettingsPageHost _host = new();
    private readonly Sync _sync = new();

    public SettingsFollowTheAccountTests() => _host.Ctx.Services.AddSingleton<IPreferencesSync>(_sync);

    public void Dispose() => _host.Dispose();

    [Fact]
    public async Task The_queries_section_shows_what_another_browser_changed_and_its_next_save_keeps_it()
    {
        var cut = _host.Open("settings/queries");
        await _host.Stores.Queries.SetAsync(new() { MaxRows = 777 });
        cut.WaitForAssertion(() => Assert.Equal("777", cut.Find("#setting-queries-max-rows-control").GetAttribute("value")));

        cut.Find("#setting-queries-timeout-control").Change("45");

        var saved = await new ExecutionSettingsStore(_host.Stores.Db).GetAsync();
        Assert.Equal((777, 45), (saved.MaxRows, saved.CommandTimeoutSeconds));
    }

    [Fact]
    public async Task The_code_analysis_section_shows_what_another_browser_changed_and_its_next_save_keeps_it()
    {
        var cut = _host.Open("settings/code-analysis");
        await _host.Stores.Analysis.SetAsync(new() { AdvisoryDisplay = WebAnalysisSettings.Underline, RuleOverrides = new() { ["PE001"] = "off" } });
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find($"#setting-analysis-advisory-display-control option[value={WebAnalysisSettings.Underline}]").GetAttribute("selected")));

        cut.Find("#setting-analysis-reanalyse-after-format-control").Change(false);

        var saved = await new AnalysisSettingsStore(_host.Stores.Db).GetAsync();
        Assert.False(saved.AutoAnalyseOnFormat);
        Assert.Equal(WebAnalysisSettings.Underline, saved.AdvisoryDisplay); Assert.Equal("off", saved.RuleOverrides["PE001"]);
    }

    // The page hears of a take-over when the browser's database has it, a moment after the store does.
    [Theory]
    [InlineData("queries", "executionSettings", "#setting-queries-timeout-control", "45")]
    [InlineData("editor", "editorSettings", "#setting-editor-tab-size-control", "8")]
    [InlineData("code-analysis", "current", "#setting-analysis-reanalyse-after-format-control", false)]
    public async Task A_change_made_before_the_page_shows_what_was_taken_over_keeps_it(string section, string record, string control, object value)
    {
        var cut = _host.Open("settings/" + section);
        var stored = new TaskCompletionSource();
        _host.Stores.Db.Slow[record] = stored.Task;
        var taken = section switch
        {
            "queries" => _host.Stores.Queries.SetAsync(new() { MaxRows = 777 }),
            "editor" => _host.Stores.Editor.SetAsync(new() { FontSize = 21 }),
            _ => _host.Stores.Analysis.SetAsync(new() { RuleOverrides = new() { ["PE001"] = "off" } }),
        };

        if (value is bool on) cut.Find(control).Change(on); else cut.Find(control).Change((string)value);

        stored.SetResult(); await taken;
        Assert.Equal(777, section == "queries" ? (await _host.Stores.Queries.GetAsync()).MaxRows : 777);
        Assert.Equal(21, section == "editor" ? (await _host.Stores.Editor.GetAsync()).FontSize : 21);
        Assert.Equal("off", section == "code-analysis" ? (await _host.Stores.Analysis.GetAsync()).RuleOverrides.GetValueOrDefault("PE001") : "off");
    }

    [Theory]
    [InlineData("queries", "#setting-queries-max-rows-control", "1000", "777", "25000")]
    [InlineData("editor", "#setting-editor-font-size-control", "13", "21", "18")]
    [InlineData("editor", "#setting-editor-tab-size-control", "4", "2", "8")]
    public async Task A_number_box_keeps_its_value_until_it_is_left(string section, string control, string before, string taken, string typed)
    {
        var cut = _host.Open("settings/" + section);
        string Shown() => cut.Find(control).GetAttribute("value")!;
        async Task TakeAsync(string v)
        {
            if (section == "queries") await _host.Stores.Queries.SetAsync(new() { MaxRows = int.Parse(v), ShowColumnTypes = true });
            else await _host.Stores.Editor.SetAsync(control.Contains("font") ? new() { FontSize = int.Parse(v), WordWrap = true } : new() { TabSize = int.Parse(v), WordWrap = true });
        }
        var other = section == "queries" ? "#setting-queries-show-column-types-control" : "#setting-editor-word-wrap-control";

        cut.Find(control).Focus();
        await TakeAsync(taken);
        cut.WaitForAssertion(() => Assert.True(cut.Find(other).HasAttribute("checked")));
        Assert.Equal(before, Shown());

        cut.Find(control).Change(typed);
        cut.WaitForAssertion(() => Assert.Equal(typed, Shown()));   // saved with Enter: the box still has the focus
        cut.Find(control).Input("6");
        await TakeAsync(taken);
        cut.WaitForAssertion(() => Assert.True(cut.Find(other).HasAttribute("checked")));
        Assert.Equal(typed, Shown());
        cut.Find(control).Blur();
        cut.WaitForAssertion(() => Assert.Equal(taken, Shown()));
    }

    [Fact]
    public async Task A_record_read_while_a_newer_one_is_saved_does_not_come_back()
    {
        var db = _host.Stores.Db;
        await _host.Stores.Queries.SetAsync(new() { MaxRows = 10 }); await _host.Stores.Editor.SetAsync(new() { FontSize = 10 }); await _host.Stores.Analysis.SetAsync(new() { Enabled = false });
        await _host.Stores.Queries.ReloadAsync(); await _host.Stores.Editor.ReloadAsync(); await _host.Stores.Analysis.ReloadAsync();
        var answer = new TaskCompletionSource();
        foreach (var key in new[] { "executionSettings", "editorSettings", "current" }) db.Slow[key] = answer.Task;
        var reads = new Task[] { _host.Stores.Queries.GetAsync(), _host.Stores.Editor.GetAsync(), _host.Stores.Analysis.GetAsync() };
        await _host.Stores.Queries.SetAsync(new() { MaxRows = 20 }); await _host.Stores.Editor.SetAsync(new() { FontSize = 20 }); await _host.Stores.Analysis.SetAsync(new() { Enabled = true });
        answer.SetResult(); await Task.WhenAll(reads);
        Assert.Equal(20, (await _host.Stores.Queries.GetAsync()).MaxRows); Assert.Equal(20, (await _host.Stores.Editor.GetAsync()).FontSize); Assert.True((await _host.Stores.Analysis.GetAsync()).Enabled);
    }

    [Fact]
    public void Restored_and_imported_settings_are_told_to_the_synchronization()
    {
        var cut = _host.Open("settings/queries");
        cut.Find("[data-testid=settings-restore-all]").Click();
        cut.WaitForAssertion(() => Assert.Equal("general,editor,format,queries,codeAnalysis,aiAssistance,layout", Assert.Single(_sync.Restored)));

        const string file = """{"format":"akmlsql-web-settings","version":1,"sections":{"queries":{"maxRows":1000}}}""";
        cut.FindComponents<InputFile>()[0].UploadFiles(InputFileContent.CreateFromText(file, "settings.json"));
        cut.WaitForAssertion(() => Assert.Equal(file, Assert.Single(_sync.Imported)));
        cut.FindComponents<InputFile>()[0].UploadFiles(InputFileContent.CreateFromText("{}", "settings.json"));
        cut.WaitForAssertion(() => Assert.Contains(_host.Notifications.Sent, n => n.Kind == NotificationKind.Error));
        Assert.Single(_sync.Imported);
    }

    [Fact]
    public void Restoring_one_section_names_that_section()
    {
        var cut = _host.Open("settings/queries");
        cut.Find("[data-testid=settings-restore-queries]").Click();
        cut.WaitForAssertion(() => Assert.Equal("queries", Assert.Single(_sync.Restored)));
    }
}
