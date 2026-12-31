using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using AkmlSql.Web.Shared.Settings;
using Bunit;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test 2026-12-29 (CA-2): the windows of one browser share these records. A Settings page saved the whole copy it had read when it
/// opened, so any control used on an older page took back what another window had chosen since, "Fully local" too. Each control now
/// changes its own value in what is stored, and the page shows the rest as it is stored. A second store over the same database stands
/// for the other window.
/// </summary>
public sealed class SettingsOtherWindowTests : IDisposable
{
    private readonly SettingsPageHost _host = new();
    private readonly AiFeatureSettingsStore _ai;
    private readonly EditorSettingsStore _editor;
    private readonly ExecutionSettingsStore _queries;
    private readonly AnalysisSettingsStore _analysis;

    public SettingsOtherWindowTests()
    {
        _ai = new(_host.Stores.Db);
        _editor = new(_host.Stores.Db);
        _queries = new(_host.Stores.Db);
        _analysis = new(_host.Stores.Db);
    }

    public void Dispose() => _host.Dispose();

    private async Task<AiFeatureSettings> StoredAiAsync()
    {
        await _ai.ReloadAsync();
        return await _ai.GetAsync();
    }

    private async Task AgentAsync(string id, string provider, bool on = true, string? key = "test-key") =>
        await _host.Stores.Vault.SaveAgentAsync(new AiProviderConfig { Id = id, ProviderId = provider, DisplayName = id, Model = "m", Enabled = on }, key);

    [Theory]
    [InlineData("feature")]
    [InlineData("ghost")]
    [InlineData("delay")]
    [InlineData("rate")]
    public async Task A_control_of_an_older_AI_page_keeps_what_another_window_chose(string control)
    {
        await AgentAsync("cloud", "anthropic");
        await _host.Stores.Preference.SetActiveAsync("cloud");
        var cut = _host.Open("settings/ai-assistance").FindComponent<AiAssistanceSection>();
        Assert.Single(cut.FindAll("[data-testid=ai-agent-active-cloud]"));
        await new AiPreference(_host.Stores.Db).SetActiveAsync(string.Empty);
        await _ai.SetAsync(new AiFeatureSettings
        {
            GlobalDefaultMode = AiPrivacyMode.FullyLocal,
            FeatureModeOverrides = { ["fix"] = AiPrivacyMode.NoSchema },
        });

        switch (control)
        {
            case "feature": cut.Find("select[aria-label='Chat privacy mode']").Change("SchemaNamesOnly"); break;
            case "ghost": cut.Find("[data-setting=ai-ghost-text] input[type=checkbox]").Change(true); break;
            case "delay": cut.Find("#setting-ai-ghost-delay-control").Change("700"); break;
            case "rate": cut.Find("#setting-ai-ghost-rate-control").Change("3"); break;
        }

        var stored = await StoredAiAsync();
        Assert.Equal(AiPrivacyMode.FullyLocal, stored.GlobalDefaultMode);
        Assert.Equal(AiPrivacyMode.NoSchema, stored.FeatureModeOverrides["fix"]);
        switch (control)
        {
            case "feature": Assert.Equal(AiPrivacyMode.SchemaNamesOnly, stored.FeatureModeOverrides["chat"]); break;
            case "ghost": Assert.True(stored.GhostTextEnabled); break;
            case "delay": Assert.Equal(700, stored.GhostTextDelayMs); break;
            case "rate": Assert.Equal(3, stored.GhostTextMaxRequestsPer3s); break;
        }
        cut.WaitForAssertion(() => Assert.Contains("Fully local is on", cut.Markup));   // the page shows it
        Assert.Empty(cut.FindAll("[data-testid=ai-agent-active-cloud]"));
    }

    [Fact]
    public async Task The_global_mode_keeps_the_choices_of_another_window_and_looks_at_the_agent_that_is_active_now()
    {
        await AgentAsync("local", "ollama", key: null);
        await AgentAsync("cloud", "anthropic");
        await _host.Stores.Preference.SetActiveAsync("local");
        var cut = _host.Open("settings/ai-assistance").FindComponent<AiAssistanceSection>();
        await _ai.SetAsync(new AiFeatureSettings { FeatureModeOverrides = { ["ghosttext"] = AiPrivacyMode.FullyLocal } });
        await new AiPreference(_host.Stores.Db).SetActiveAsync("cloud");

        cut.Find("[data-setting=ai-privacy] select").Change("FullyLocal");

        var stored = await StoredAiAsync();
        Assert.Equal(AiPrivacyMode.FullyLocal, stored.GlobalDefaultMode);
        Assert.Equal(AiPrivacyMode.FullyLocal, stored.FeatureModeOverrides["ghosttext"]);
        Assert.Equal(string.Empty, await _host.Stores.Preference.GetActiveAsync());   // Fully local leaves no cloud agent active
    }

    [Fact]
    public async Task An_agent_turned_off_in_another_window_is_not_made_active()
    {
        await AgentAsync("local", "ollama", key: null);
        await AgentAsync("cloud", "anthropic");
        await _host.Stores.Preference.SetActiveAsync("local");
        var cut = _host.Open("settings/ai-assistance").FindComponent<AiAssistanceSection>();
        cut.Find("[data-testid=ai-agent-item-cloud]").Click();
        await AgentAsync("cloud", "anthropic", on: false, key: null);

        cut.Find("[data-testid=ai-agent-set-active]").Click();

        Assert.Equal("local", await _host.Stores.Preference.GetActiveAsync());
        Assert.Contains(_host.Notifications.Sent, n => n.Text.Contains("is turned off"));
    }

    [Fact]
    public async Task Deleting_an_agent_leaves_the_one_active_that_another_window_chose()
    {
        await AgentAsync("a", "ollama", key: null);
        await AgentAsync("b", "anthropic");
        await AgentAsync("c", "ollama", key: null);
        await _host.Stores.Preference.SetActiveAsync("a");
        var cut = _host.Open("settings/ai-assistance").FindComponent<AiAssistanceSection>();
        cut.Find("[data-testid=ai-agent-item-a]").Click();
        await new AiPreference(_host.Stores.Db).SetActiveAsync("c");

        cut.Find("[data-testid=ai-agent-delete]").Click();

        Assert.Equal("c", await _host.Stores.Preference.GetActiveAsync());
    }

    [Fact]
    public async Task The_editor_section_keeps_what_another_window_chose_and_shows_it()
    {
        var cut = _host.Open("settings/editor");
        await _editor.SetAsync(new EditorSettings { FontSize = 21, WordWrap = true });

        cut.Find("#setting-editor-tab-size-control").Change("8");

        var stored = await new EditorSettingsStore(_host.Stores.Db).GetAsync();
        Assert.Equal((21, true, 8), (stored.FontSize, stored.WordWrap, stored.TabSize));
        cut.WaitForAssertion(() => Assert.Equal("21", cut.Find("#setting-editor-font-size-control").GetAttribute("value")));
    }

    [Fact]
    public async Task The_queries_section_keeps_what_another_window_chose_and_shows_it()
    {
        var cut = _host.Open("settings/queries");
        await _queries.SetAsync(new ExecutionSettings { MaxRows = 777, RetainLineBreaksOnCopy = true });

        cut.Find("#setting-queries-timeout-control").Change("45");

        var stored = await new ExecutionSettingsStore(_host.Stores.Db).GetAsync();
        Assert.Equal((777, 45, true), (stored.MaxRows, stored.CommandTimeoutSeconds, stored.RetainLineBreaksOnCopy));
        cut.WaitForAssertion(() => Assert.Equal("777", cut.Find("#setting-queries-max-rows-control").GetAttribute("value")));
    }

    [Fact]
    public async Task The_code_analysis_section_keeps_what_another_window_chose()
    {
        var cut = _host.Open("settings/code-analysis");
        await _analysis.SetAsync(new WebAnalysisSettings { AdvisoryDisplay = WebAnalysisSettings.Underline, RuleOverrides = new() { ["PE001"] = "off" } });

        cut.Find("#setting-analysis-reanalyse-after-format-control").Change(false);

        var stored = await new AnalysisSettingsStore(_host.Stores.Db).GetAsync();
        Assert.Equal((false, WebAnalysisSettings.Underline, "off"), (stored.AutoAnalyseOnFormat, stored.AdvisoryDisplay, stored.RuleOverrides["PE001"]));
    }

    [Fact]
    public async Task The_exported_file_and_an_import_that_names_one_setting_start_from_what_is_stored()
    {
        _ = await _host.Stores.Portability.ExportAsync(DateTimeOffset.UtcNow);   // this window has read them all
        await _queries.SetAsync(new ExecutionSettings { MaxRows = 777 });
        await _ai.SetAsync(new AiFeatureSettings { GlobalDefaultMode = AiPrivacyMode.FullyLocal });

        var file = await _host.Stores.Portability.ExportAsync(DateTimeOffset.UtcNow);
        Assert.Contains("777", file);
        Assert.Contains("fullyLocal", file);

        await _queries.SetAsync(new ExecutionSettings { MaxRows = 888 });
        await _ai.SetAsync(new AiFeatureSettings { GlobalDefaultMode = AiPrivacyMode.NoSchema });
        await _host.Stores.Portability.ImportAsync("""
            { "format": "akmlsql-web-settings", "version": 1, "sections": { "queries": { "commandTimeoutSeconds": 45 }, "aiAssistance": { "ghostText": { "enabled": true } } } }
            """);

        var queries = await new ExecutionSettingsStore(_host.Stores.Db).GetAsync();
        Assert.Equal((888, 45), (queries.MaxRows, queries.CommandTimeoutSeconds));
        var ai = await StoredAiAsync();
        Assert.Equal((AiPrivacyMode.NoSchema, true), (ai.GlobalDefaultMode, ai.GhostTextEnabled));
    }

    [Fact]
    public async Task Two_quick_changes_in_one_window_both_stay()
    {
        var answer = new TaskCompletionSource();
        _host.Stores.Db.Slow["current"] = answer.Task;
        IAiFeatureSettings here = _host.Stores.Features;

        var first = here.UpdateAsync(s => s.GhostTextEnabled = true);
        var second = here.UpdateAsync(s => s.GlobalDefaultMode = AiPrivacyMode.FullyLocal);
        answer.SetResult();
        await Task.WhenAll(first, second);

        var stored = await StoredAiAsync();
        Assert.Equal((true, AiPrivacyMode.FullyLocal), (stored.GhostTextEnabled, stored.GlobalDefaultMode));
    }
}
