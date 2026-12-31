using System.Text.Json;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// Spec 041 (T135, research R48, R49, FR-059, SC-013) — Export writes the data-model §1.5 envelope with no
/// secret in it; Import applies only the sections present, counts what it did not understand, never brings a key,
/// and re-applies the fully-local guard.
/// </summary>
public sealed class SettingsPortabilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 10, 9, 14, 30, 0, TimeSpan.Zero);

    [Fact]
    public async Task The_export_is_the_envelope_of_data_model_1_5()
    {
        var host = new SettingsStoresHost();
        await host.SeedEverythingAsync();

        using var doc = JsonDocument.Parse(await host.Portability.ExportAsync(Now));
        var root = doc.RootElement;

        Assert.Equal("akmlsql-web-settings", root.GetProperty("format").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("2026-10-09T14:30:00Z", root.GetProperty("exportedAt").GetString());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("appVersion").GetString()));
        var sections = root.GetProperty("sections");
        Assert.Equal(new[] { "general", "editor", "format", "queries", "codeAnalysis", "aiAssistance", "layout" },
            sections.EnumerateObject().Select(p => p.Name));

        Assert.Equal("dark", sections.GetProperty("general").GetProperty("theme").GetString());
        Assert.Equal(18, sections.GetProperty("editor").GetProperty("fontSize").GetInt32());
        Assert.Equal("builtin.ansi", sections.GetProperty("format").GetProperty("activeStyleId").GetString());
        Assert.Equal(500, sections.GetProperty("queries").GetProperty("maxRows").GetInt32());
        Assert.True(sections.GetProperty("queries").GetProperty("showColumnTypes").GetBoolean());
        var analysis = sections.GetProperty("codeAnalysis");
        Assert.False(analysis.GetProperty("enabled").GetBoolean());
        Assert.Equal("off", analysis.GetProperty("ruleOverrides").GetProperty("PE001").GetString());
        Assert.False(analysis.GetProperty("problemsFilter").GetProperty("showInfo").GetBoolean());
        var ai = sections.GetProperty("aiAssistance");
        Assert.Equal(3, ai.GetProperty("providers").GetArrayLength());
        Assert.Equal("anthropic", ai.GetProperty("activeProviderId").GetString());
        Assert.Equal("schemaNamesOnly", ai.GetProperty("privacy").GetProperty("globalDefaultMode").GetString());
        Assert.True(ai.GetProperty("ghostText").GetProperty("enabled").GetBoolean());
        Assert.False(sections.GetProperty("layout").GetProperty("schemaVisible").GetBoolean());
        Assert.Equal(420, sections.GetProperty("layout").GetProperty("aiWidth").GetInt32());
    }

    [Fact]
    public async Task The_export_holds_no_secret_and_no_key_material()
    {
        var host = new SettingsStoresHost();
        await host.SeedEverythingAsync();

        var json = await host.Portability.ExportAsync(Now);

        foreach (var secret in new[] { SettingsStoresHost.OpenAiKey, SettingsStoresHost.AnthropicKey, SettingsStoresHost.PairingToken })
            Assert.DoesNotContain(secret, json);
        // No key-material or connection field names (as JSON property names) …
        foreach (var field in new[] { "ciphertext", "iv", "aad", "hasKey", "bearerTokenWrappedRef", "password", "login", "token" })
            Assert.DoesNotContain($"\"{field}\"", json, StringComparison.OrdinalIgnoreCase);
        // … and none of the connections, schema cache, snippets, chat or document seeded beside the preferences.
        foreach (var data in new[] { "prod-sql", "report_user", "Office engine", "10.0.0.5", "SELECT * FROM", "SELECT 1", "hello" })
            Assert.DoesNotContain(data, json, StringComparison.Ordinal);
        // The wrapped ciphertext itself is not there either.
        foreach (var (_, record) in await host.Db.ListAsync(StoreNames.AiKeys))
        {
            if (!record.StartsWith('{')) continue;
            using var r = JsonDocument.Parse(record);
            var cipher = r.RootElement.GetProperty("Ciphertext").GetString();
            if (!string.IsNullOrEmpty(cipher)) Assert.DoesNotContain(cipher, json);
        }
    }

    [Fact]
    public void The_file_is_named_after_the_day()
    {
        Assert.Equal("akmlsql-web-settings-20261009.json", new SettingsStoresHost().Portability.ExportFileName(Now));
    }

    [Fact]
    public async Task Import_applies_only_the_sections_present()
    {
        var host = new SettingsStoresHost();
        await host.SeedEverythingAsync();

        var result = await host.Portability.ImportAsync("""
            { "format": "akmlsql-web-settings", "version": 1,
              "sections": { "editor": { "fontSize": 22, "wordWrap": false, "tabSize": 8 } } }
            """);

        Assert.True(result.Ok);
        Assert.Equal(1, result.SectionsApplied);
        Assert.Equal(0, result.Skipped);
        var editor = await new EditorSettingsStore(host.Db).GetAsync();
        Assert.Equal(22, editor.FontSize);
        Assert.Equal(8, editor.TabSize);
        Assert.Equal(500, (await new ExecutionSettingsStore(host.Db).GetAsync()).MaxRows);   // absent → unchanged
        Assert.Equal("Imported 1 section.", result.Summary);
    }

    // Spec 043 (T062, FR-017): the editor font travels with the editor section; an export from before it keeps the font.
    [Fact]
    public async Task The_editor_font_is_exported_by_name_and_imported_back()
    {
        var host = new SettingsStoresHost();
        await new EditorSettingsStore(host.Db).SetAsync(new EditorSettings { FontFamily = EditorFontFamily.CascadiaMono });

        using (var doc = JsonDocument.Parse(await host.Portability.ExportAsync(Now)))
        {
            Assert.Equal("cascadiaMono", doc.RootElement.GetProperty("sections").GetProperty("editor").GetProperty("fontFamily").GetString());
        }

        var result = await host.Portability.ImportAsync("""
            { "format": "akmlsql-web-settings", "version": 1,
              "sections": { "editor": { "fontFamily": "consolas" } } }
            """);
        Assert.True(result.Ok);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(EditorFontFamily.Consolas, (await new EditorSettingsStore(host.Db).GetAsync()).FontFamily);

        await host.Portability.ImportAsync("""
            { "format": "akmlsql-web-settings", "version": 1,
              "sections": { "editor": { "fontSize": 16 } } }
            """);
        var after = await new EditorSettingsStore(host.Db).GetAsync();
        Assert.Equal(EditorFontFamily.Consolas, after.FontFamily);   // absent → unchanged
        Assert.Equal(16, after.FontSize);
    }

    [Fact]
    public async Task Unknown_properties_nested_ones_too_and_unknown_sections_are_counted()
    {
        var host = new SettingsStoresHost();

        var result = await host.Portability.ImportAsync("""
            { "format": "akmlsql-web-settings", "version": 3,
              "sections": {
                "editor": { "fontSize": 14, "minimap": true },
                "codeAnalysis": { "enabled": true, "problemsFilter": { "showInfo": true, "showHints": false } },
                "aiAssistance": { "providers": [ { "providerId": "openai", "model": "gpt-5", "temperature": 0.2 } ] },
                "grid": { "maxColumnPx": 480, "zebra": true }
              } }
            """);

        Assert.True(result.Ok);                 // a newer version is accepted
        Assert.Equal(3, result.SectionsApplied);
        Assert.Equal(5, result.Skipped);         // minimap, showHints, temperature, and grid's two settings
        Assert.Equal("Imported 3 sections. 5 settings skipped.", result.Summary);
    }

    [Fact]
    public async Task Imported_providers_need_a_key_and_an_existing_key_is_kept()
    {
        var host = new SettingsStoresHost();
        await host.Vault.SetKeyAsync("openai", new AiProviderConfig { DisplayName = "OpenAI", Model = "gpt-4o" }, "sk-existing");

        await host.Portability.ImportAsync("""
            { "format": "akmlsql-web-settings", "version": 1,
              "sections": { "aiAssistance": {
                "providers": [ { "providerId": "openai", "displayName": "OpenAI", "model": "gpt-5" },
                               { "providerId": "anthropic", "displayName": "Claude", "model": "claude-opus-5-5", "hasKey": true } ],
                "activeProviderId": "anthropic" } } }
            """);

        Assert.True(await host.Vault.HasKeyAsync("openai"));
        Assert.Equal("gpt-5", (await host.Vault.GetConfigAsync("openai"))!.Model);
        Assert.False(await host.Vault.HasKeyAsync("anthropic"));
        Assert.Equal("anthropic", await host.Preference.GetActiveAsync());
    }

    // UI test 2026-12-29, AI-12.
    [Fact]
    public async Task Importing_an_older_file_removes_the_key_of_another_service_and_says_so()
    {
        var host = new SettingsStoresHost();
        await host.Vault.SaveAgentAsync(new AiProviderConfig { Id = "a1", ProviderId = "gemini", DisplayName = "My agent", Model = "gemini-2.5-pro" }, "google-key");
        var older = await host.Portability.ExportAsync(Now);
        await host.Vault.SaveAgentAsync(new AiProviderConfig { Id = "a1", ProviderId = "custom", DisplayName = "My agent", Model = "llama", Endpoint = "https://api.groq.com/openai/v1" }, "groq-key");

        var result = await host.Portability.ImportAsync(older);

        Assert.True(result.Ok);
        Assert.Equal("gemini", (await host.Vault.GetConfigAsync("a1"))!.ProviderId);
        Assert.False(await host.Vault.HasKeyAsync("a1"));
        Assert.Equal("The stored key of “My agent” belongs to Groq and was removed. Edit the agent and enter a key for Gemini.", Assert.Single(result.Notes));
        Assert.DoesNotContain("groq-key", result.Notes[0]);
        Assert.Empty((await host.Portability.ImportAsync(older)).Notes);   // no key left to remove
    }

    [Theory]
    [InlineData("custom", "http://localhost:9000/v1", "The stored key of “My agent” belongs to localhost:8000 and was removed. If localhost:9000 needs a key, edit the agent and enter it.")]
    [InlineData("ollama", "http://localhost:11434", "The stored key of “My agent” belongs to localhost:8000 and was removed.")]
    public async Task The_note_about_a_removed_key_fits_a_service_that_may_need_none(string provider, string endpoint, string expected)
    {
        var host = new SettingsStoresHost();
        await host.Vault.SaveAgentAsync(Agent("a1", "My agent"), "local-key");

        var result = await host.Portability.ImportAsync($$"""
            { "format": "akmlsql-web-settings", "version": 1, "sections": { "aiAssistance": { "providers": [
              { "agentId": "a1", "providerId": "{{provider}}", "displayName": "My agent", "model": "m", "endpoint": "{{endpoint}}" } ] } } }
            """);

        Assert.Equal(expected, Assert.Single(result.Notes));
    }

    // UI test 2026-12-29, AI-15.
    [Fact]
    public async Task An_import_stops_at_the_agent_limit_and_names_the_agents_left_out()
    {
        var host = new SettingsStoresHost();
        await host.Vault.SaveAgentAsync(Agent("mine-1", "Mine 1"), null);
        await host.Vault.SaveAgentAsync(Agent("mine-2", "Mine 2"), null);
        await host.Preference.SetActiveAsync("mine-1");
        var source = new SettingsStoresHost();
        // One agent the browser has already: an update takes no place.
        for (int i = 1; i <= 19; i++) await source.Vault.SaveAgentAsync(Agent($"new-{i:00}", $"New {i:00}"), null);
        await source.Vault.SaveAgentAsync(Agent("mine-2", "Zz renamed"), null);
        await source.Preference.SetActiveAsync("new-19");

        var result = await host.Portability.ImportAsync(await source.Portability.ExportAsync(Now));

        var agents = await host.Vault.ListAsync();
        Assert.Equal(20, agents.Count);
        Assert.Contains(agents, a => a.DisplayName == "Mine 1");
        Assert.Contains(agents, a => a.DisplayName == "Zz renamed");
        Assert.Contains(agents, a => a.DisplayName == "New 18");
        Assert.DoesNotContain(agents, a => a.DisplayName == "New 19");
        Assert.Equal("mine-1", await host.Preference.GetActiveAsync());   // the file's active agent was left out
        Assert.Equal("Imported 7 sections.", result.Summary);
        Assert.Equal("1 AI agent was left out, because the list holds at most 20: “New 19”. To add it, delete agents that are not in this file and import it again.",
            Assert.Single(result.Notes));

        // The advice works: "Mine 1" is the one agent the file does not have.
        await host.Vault.RemoveAsync("mine-1");
        Assert.Empty((await host.Portability.ImportAsync(await source.Portability.ExportAsync(Now))).Notes);
        Assert.Contains(await host.Vault.ListAsync(), a => a.DisplayName == "New 19");
    }

    // "Delete agents and import the file again" went in a circle here: the import brought back the ones just deleted.
    [Fact]
    public async Task A_file_with_more_agents_than_the_list_holds_is_not_to_be_imported_again()
    {
        var host = new SettingsStoresHost();
        var file = JsonSerializer.Serialize(new { format = "akmlsql-web-settings", version = 1, sections = new { aiAssistance = new {
            providers = Enumerable.Range(1, 22).Select(i => new { agentId = $"n{i:00}", providerId = "ollama", displayName = $"New {i:00}", model = "m" }) } } });

        var note = Assert.Single((await host.Portability.ImportAsync(file)).Notes);

        Assert.Equal("2 AI agents were left out, because the list holds at most 20: “New 21”, “New 22”. This file has more agents than that. To use one of them, delete another agent and add it by hand.", note);
    }

    // UI test 2026-12-29, AI-16: a file that sets another address took the key part of the stored one away without a word.
    [Fact]
    public async Task An_import_that_replaces_an_address_with_a_key_part_says_so()
    {
        var host = new SettingsStoresHost();
        var agent = Agent("a1", "Local");
        await host.Vault.SaveAgentAsync(agent, null);
        var older = await host.Portability.ExportAsync(Now);
        agent.Endpoint = "http://localhost:8000/v2?api_key=TOPSECRET";
        await host.Vault.SaveAgentAsync(agent, null);

        var note = Assert.Single((await host.Portability.ImportAsync(older)).Notes);

        Assert.Equal("http://localhost:8000/v1", (await host.Vault.GetConfigAsync("a1"))!.Endpoint);
        Assert.Equal("The address of “Local” now comes from the file. The part of the old address that can hold a key (after “?” or before “@”) was removed. If the service needs it, edit the agent and enter the full address.", note);
        Assert.Empty((await host.Portability.ImportAsync(older)).Notes);   // nothing left to remove
    }

    [Theory]
    [InlineData("https://llm.example.com/k/4f9a8b7c6d5e4f3a2b1c/v1", true)]
    [InlineData("https://llm.example.com/sk-Ab12Cd34Ef56Gh78Ij90/v1", true)]
    [InlineData("https://llm.example.com/0f8fad5b-d9cb-469f-a165-70867728950e/v1", true)]
    [InlineData("https://me.openai.azure.com/openai/deployments/gpt-4o-mini-2024-07-18/chat/completions", false)]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai", false)]
    public async Task A_path_that_may_hold_a_key_is_named_after_the_export(string endpoint, bool told)
    {
        // It cannot be left out: the same place holds an account or a project that the address needs.
        var host = new SettingsStoresHost();
        var agent = Agent("a1", "Local");
        agent.Endpoint = endpoint;
        await host.Vault.SaveAgentAsync(agent, null);

        var notes = await host.Portability.DescribeExportAsync();

        Assert.Equal(told ? new[] { "The address of “Local” is in the file as you typed it, with a long code in its path. If that code is a key, remove it from the file before you share it." } : Array.Empty<string>(), notes);
    }

    [Fact]
    public async Task Arabic_names_are_isolated_in_the_note()
    {
        var host = new SettingsStoresHost();
        var agent = Agent("a1", "مساعد");
        agent.Endpoint += "?key=1";
        await host.Vault.SaveAgentAsync(agent, null);

        Assert.StartsWith("The address of “\u2068مساعد\u2069” is in the file", Assert.Single(await host.Portability.DescribeExportAsync()));
    }

    private static AiProviderConfig Agent(string id, string name) =>
        new() { Id = id, ProviderId = "custom", DisplayName = name, Model = "m", Endpoint = "http://localhost:8000/v1" };

    // UI test 2026-12-29, AI-16.
    [Theory]
    [InlineData("http://127.0.0.1:48581/v1?api_key=TOPSECRET", "http://127.0.0.1:48581/v1")]
    [InlineData("https://user:TOPSECRET@llm.example.com/v1", "https://llm.example.com/v1")]
    [InlineData("https://TOPSECRET@llm.example.com:8443", "https://llm.example.com:8443")]
    [InlineData("https://user:TOP@SECRET@llm.example.com/v1/chat?TOPSECRET#TOPSECRET", "https://llm.example.com/v1/chat")]
    [InlineData("https://llm.example.com/v1#key=TOPSECRET", "https://llm.example.com/v1")]
    [InlineData("llm.example.com/v1?key=TOPSECRET", "llm.example.com/v1")]                 // not a URL: still no key in the file
    [InlineData("/v1?key=TOPSECRET", "/v1")]
    [InlineData("https://me.openai.azure.com/openai/deployments/d/chat/completions?api-version=2024-10-21&api-key=TOPSECRET",
        "https://me.openai.azure.com/openai/deployments/d/chat/completions?api-version=2024-10-21")]   // Azure needs its API version
    public async Task The_export_leaves_out_the_part_of_an_address_that_can_hold_a_key(string endpoint, string exported)
    {
        var host = new SettingsStoresHost();
        var agent = Agent("a1", "Local");
        agent.Endpoint = endpoint;
        await host.Vault.SaveAgentAsync(agent, "real-key");

        var json = await host.Portability.ExportAsync(Now);

        Assert.DoesNotContain("SECRET", json);
        using (var doc = JsonDocument.Parse(json))
            Assert.Equal(exported, doc.RootElement.GetProperty("sections").GetProperty("aiAssistance").GetProperty("providers")[0].GetProperty("endpoint").GetString());
        var note = Assert.Single(await host.Portability.DescribeExportAsync());
        Assert.StartsWith("The address of “Local” is in the file without the part that can hold a key", note);
        Assert.DoesNotContain("SECRET", note);

        // Back into the same browser: the full address and the key stay, as a stored key does.
        await host.Portability.ImportAsync(json);
        Assert.Equal(endpoint, (await host.Vault.GetConfigAsync("a1"))!.Endpoint);
        Assert.True(await host.Vault.HasKeyAsync("a1"));

        // Another browser gets the address without that part.
        var other = new SettingsStoresHost();
        await other.Portability.ImportAsync(json);
        Assert.Equal(exported, (await other.Vault.GetConfigAsync("a1"))!.Endpoint);
    }

    [Theory]
    [InlineData("https://api.groq.com/openai/v1")]
    [InlineData("http://localhost:11434/")]
    [InlineData("https://llm.example.com/v1/@team/chat")]
    [InlineData("https://me.openai.azure.com/openai/deployments/d/chat/completions?api-version=2024-10-21")]
    public async Task An_address_without_a_secret_part_is_exported_as_typed(string endpoint)
    {
        var host = new SettingsStoresHost();
        var agent = Agent("a1", "Local");
        agent.Endpoint = endpoint;
        await host.Vault.SaveAgentAsync(agent, null);

        using var doc = JsonDocument.Parse(await host.Portability.ExportAsync(Now));

        Assert.Equal(endpoint, doc.RootElement.GetProperty("sections").GetProperty("aiAssistance").GetProperty("providers")[0].GetProperty("endpoint").GetString());
        Assert.Empty(await host.Portability.DescribeExportAsync());
    }

    [Fact]
    public async Task An_active_provider_that_does_not_exist_is_not_applied()
    {
        var host = new SettingsStoresHost();
        await host.Preference.SetActiveAsync("openai");

        var result = await host.Portability.ImportAsync("""
            { "format": "akmlsql-web-settings", "version": 1,
              "sections": { "aiAssistance": { "providers": [], "activeProviderId": "gemini" } } }
            """);

        Assert.Equal("openai", await host.Preference.GetActiveAsync());
        Assert.Equal(1, result.Skipped);
    }

    [Fact]
    public async Task Fully_local_never_leaves_a_cloud_provider_active_after_an_import()
    {
        var host = new SettingsStoresHost();

        await host.Portability.ImportAsync("""
            { "format": "akmlsql-web-settings", "version": 1,
              "sections": { "aiAssistance": {
                "providers": [ { "providerId": "openai", "model": "gpt-5" } ], "activeProviderId": "openai",
                "privacy": { "globalDefaultMode": "fullyLocal" } } } }
            """);

        Assert.Equal(string.Empty, await host.Preference.GetActiveAsync());
    }

    [Theory]
    [InlineData("{ \"format\": \"something-else\", \"version\": 1, \"sections\": {} }")]
    [InlineData("{ \"version\": 1 }")]
    [InlineData("[1, 2, 3]")]
    [InlineData("not json")]
    public async Task A_file_that_is_not_a_settings_export_is_refused_and_changes_nothing(string json)
    {
        var host = new SettingsStoresHost();

        var result = await host.Portability.ImportAsync(json);

        Assert.False(result.Ok);
        Assert.False(string.IsNullOrEmpty(result.Error));
        Assert.Equal(0, host.Db.ChangeCount);
    }

    [Fact]
    public async Task An_export_imports_back_to_the_same_settings()
    {
        var source = new SettingsStoresHost();
        await source.SeedEverythingAsync();
        var json = await source.Portability.ExportAsync(Now);

        var target = new SettingsStoresHost();
        var result = await target.Portability.ImportAsync(json);

        Assert.True(result.Ok);
        Assert.Equal(7, result.SectionsApplied);
        Assert.Equal(0, result.Skipped);
        Assert.Equal(json.Replace(Now.ToString("O"), ""), (await target.Portability.ExportAsync(Now)).Replace(Now.ToString("O"), ""));
    }
}
