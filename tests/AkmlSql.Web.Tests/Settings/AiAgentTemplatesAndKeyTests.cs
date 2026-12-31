using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Settings;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// 2026-12 (owner request) — Settings › AI assistance: Add starts from a template (Groq, OpenRouter… saved as the Custom
/// provider on their base URL), "custom" is a provider of its own, and Show puts the stored key on screen — in the details
/// (with Copy and Hide) and in the form, where a revealed key saved unchanged leaves the stored key exactly as it was.
/// Runs over the real vault (in-memory IndexedDB and Web Crypto), as <see cref="AiAssistanceSectionTests"/> does.
/// </summary>
public sealed class AiAgentTemplatesAndKeyTests : BunitContext
{
    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly AiKeyVault _vault;
    private readonly FakeNotificationService _notifications = new();

    public AiAgentTemplatesAndKeyTests()
    {
        _vault = new AiKeyVault(_db, new InMemoryWebCryptoWrapper());
        Services.AddSingleton<IAiKeyVault>(_vault);
        Services.AddSingleton<IAiPreference>(new AiPreference(_db));
        Services.AddSingleton<IAiFeatureSettings>(new Settings());
        Services.AddSingleton<IAiClientFactory>(new Client());
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(_notifications);
    }

    // Name, Model, Endpoint, [API key] — as the E2E suites and AiAssistanceSectionTests read them.
    private static string? Value(IRenderedComponent<AiAssistanceSection> cut, int index) =>
        cut.FindAll("form input.akml-input")[index].GetAttribute("value");

    private static void Submit(IRenderedComponent<AiAssistanceSection> cut) => cut.Find("form").Submit();

    private async Task<AiProviderConfig> SeedAsync(string provider, string model, string key, string? endpoint = null)
    {
        var agent = new AiProviderConfig
        {
            Id = Guid.NewGuid().ToString("N"),
            ProviderId = provider,
            DisplayName = provider,
            Model = model,
            Endpoint = endpoint,
            CreatedUtc = DateTime.UtcNow.ToString("O"),
        };
        await _vault.SaveAgentAsync(agent, key);
        return agent;
    }

    private async Task<string> CiphertextAsync(string agentId)
    {
        var raw = await _db.GetAsync(StoreNames.AiKeys, agentId);
        using var doc = JsonDocument.Parse(raw!);
        return doc.RootElement.GetProperty("Ciphertext").GetString()!;
    }

    // ── Templates ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_groq_template_fills_the_form_and_saves_a_custom_agent_named_groq()
    {
        var cut = Render<AiAssistanceSection>();
        Assert.Single(cut.FindAll("[data-testid='ai-agent-templates']"));

        cut.Find("[data-testid='ai-template-groq']").Click();

        Assert.Equal("true", cut.Find("[data-testid='ai-template-groq']").GetAttribute("aria-pressed"));
        Assert.Equal("custom", cut.Find("form select").GetAttribute("value"));
        Assert.Equal("llama-3.3-70b-versatile", Value(cut, 1));
        Assert.Equal("https://api.groq.com/openai/v1", Value(cut, 2));
        Assert.Equal("Groq", cut.FindAll("form input.akml-input")[0].GetAttribute("placeholder"));
        Assert.Equal("https://console.groq.com/keys", cut.Find("[data-testid='ai-agent-key-link']").GetAttribute("href"));

        Submit(cut);   // Groq refuses every request without a key, so the form does too
        cut.WaitForAssertion(() => Assert.Contains("API key is required.", cut.Find("[role=alert]").TextContent));

        cut.Find("form input[type=password]").Change("gsk-secret");
        Submit(cut);
        cut.WaitForState(() => cut.FindAll("[data-testid='ai-agent-form']").Count == 0);

        var saved = Assert.Single(await _vault.ListAsync());
        Assert.Equal("custom", saved.ProviderId);
        Assert.Equal("Groq", saved.DisplayName);
        Assert.Equal("https://api.groq.com/openai/v1", saved.Endpoint);
        Assert.Equal("llama-3.3-70b-versatile", saved.Model);
        using (var key = await _vault.UnwrapForCallAsync(saved.Id)) Assert.Equal("gsk-secret", key.Value);
        Assert.Contains("Groq", cut.Find($"[data-testid='ai-agent-item-{saved.Id}']").TextContent);
        Assert.Contains("Groq (OpenAI-compatible endpoint)", cut.Find("[data-testid='ai-agent-detail']").TextContent);
    }

    [Fact]
    public void Kimi_has_no_provider_in_the_browser_so_its_template_is_custom_on_the_moonshot_base()
    {
        var cut = Render<AiAssistanceSection>();

        cut.Find("[data-testid='ai-template-kimi']").Click();

        Assert.Equal("custom", cut.Find("form select").GetAttribute("value"));
        Assert.Equal("https://api.moonshot.ai/v1", Value(cut, 2));
        Assert.Equal("kimi-latest", Value(cut, 1));
    }

    [Fact]
    public void A_first_party_template_keeps_the_standard_endpoint()
    {
        var cut = Render<AiAssistanceSection>();

        cut.Find("[data-testid='ai-template-anthropic']").Click();

        Assert.Equal("anthropic", cut.Find("form select").GetAttribute("value"));
        Assert.Equal("claude-sonnet-4-6", Value(cut, 1));
        Assert.Empty(cut.FindAll("[data-testid='ai-agent-custom-hint']"));
    }

    [Fact]
    public async Task A_custom_endpoint_over_plain_http_to_another_computer_is_refused_on_save()
    {
        var cut = Render<AiAssistanceSection>();
        cut.Find("[data-testid='ai-template-custom']").Click();
        Assert.Single(cut.FindAll("[data-testid='ai-agent-custom-hint']"));
        cut.FindAll("form input.akml-input")[1].Change("my-model");
        cut.FindAll("form input.akml-input")[2].Change("http://10.0.0.5:8000/v1");

        Submit(cut);

        cut.WaitForAssertion(() => Assert.Contains("https://", cut.Find("[role=alert]").TextContent));
        Assert.Empty(await _vault.ListAsync());
    }

    [Fact]
    public async Task A_custom_endpoint_of_an_unknown_server_saves_without_a_key()
    {
        var cut = Render<AiAssistanceSection>();
        cut.Find("[data-testid='ai-template-local-openai']").Click();
        cut.FindAll("form input.akml-input")[1].Change("qwen2.5-coder");

        Submit(cut);
        cut.WaitForState(() => cut.FindAll("[data-testid='ai-agent-form']").Count == 0);

        var saved = Assert.Single(await _vault.ListAsync());
        Assert.Equal("custom", saved.ProviderId);
        Assert.Equal("http://localhost:8000/v1", saved.Endpoint);
        Assert.False(saved.HasKey);
        Assert.Contains("runs on your machine", cut.Find("[data-testid='ai-agent-detail']").TextContent);
    }

    // ── Show the key: details ───────────────────────────────────────────────────────

    [Fact]
    public async Task Show_in_the_details_reveals_the_stored_key_until_hide_or_another_agent()
    {
        var first = await SeedAsync("anthropic", "claude-sonnet-4-6", "sk-ant-secret");
        var second = await SeedAsync("gemini", "gemini-flash-latest", "gm-secret");
        var cut = Render<AiAssistanceSection>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='ai-agent-key-show']")));
        cut.Find($"[data-testid='ai-agent-item-{first.Id}']").Click();
        Assert.DoesNotContain("sk-ant-secret", cut.Markup);

        cut.Find("[data-testid='ai-agent-key-show']").Click();
        cut.WaitForAssertion(() => Assert.Equal("sk-ant-secret", cut.Find("[data-testid='ai-agent-key-value']").TextContent));

        cut.Find("[data-testid='ai-agent-key-hide']").Click();
        Assert.DoesNotContain("sk-ant-secret", cut.Markup);

        cut.Find("[data-testid='ai-agent-key-show']").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='ai-agent-key-value']")));
        cut.Find($"[data-testid='ai-agent-item-{second.Id}']").Click();
        Assert.DoesNotContain("sk-ant-secret", cut.Markup);
        Assert.DoesNotContain("gm-secret", cut.Markup);
    }

    [Fact]
    public async Task Copy_in_the_details_copies_the_shown_key()
    {
        await SeedAsync("anthropic", "claude-sonnet-4-6", "sk-ant-secret");
        var module = JSInterop.SetupModule("./js/akml-ui.js");
        module.Setup<bool>("copyText", "sk-ant-secret").SetResult(true);
        var cut = Render<AiAssistanceSection>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='ai-agent-key-show']")));

        cut.Find("[data-testid='ai-agent-key-show']").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='ai-agent-key-copy']")));
        cut.Find("[data-testid='ai-agent-key-copy']").Click();

        cut.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text == "Copied the key."));
    }

    // ── Show the key: the form ──────────────────────────────────────────────────────

    [Fact]
    public async Task Show_in_the_form_puts_the_stored_key_in_the_box_and_saving_it_unchanged_keeps_it_as_stored()
    {
        var agent = await SeedAsync("anthropic", "claude-sonnet-4-6", "sk-ant-secret");
        var before = await CiphertextAsync(agent.Id);
        var cut = Render<AiAssistanceSection>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='ai-agent-edit']")));
        cut.Find("[data-testid='ai-agent-edit']").Click();
        Assert.Equal(string.Empty, cut.Find("form input[type=password]").GetAttribute("value") ?? string.Empty);

        cut.Find("[data-testid='ai-agent-key-toggle']").Click();

        cut.WaitForAssertion(() => Assert.Equal("sk-ant-secret", cut.Find("form input[type=text][autocomplete=new-password]").GetAttribute("value")));
        Assert.Equal("true", cut.Find("[data-testid='ai-agent-key-toggle']").GetAttribute("aria-pressed"));
        Assert.Equal("Hide the key", cut.Find("[data-testid='ai-agent-key-toggle']").GetAttribute("aria-label"));

        cut.FindAll("form input.akml-input")[1].Change("claude-opus-4-8");
        Submit(cut);
        cut.WaitForState(() => cut.FindAll("[data-testid='ai-agent-form']").Count == 0);

        Assert.Equal(before, await CiphertextAsync(agent.Id));   // not re-wrapped
        using var key = await _vault.UnwrapForCallAsync(agent.Id);
        Assert.Equal("sk-ant-secret", key.Value);
        Assert.Equal("claude-opus-4-8", (await _vault.GetConfigAsync(agent.Id))!.Model);
    }

    [Fact]
    public async Task A_revealed_key_leaves_the_box_when_the_provider_changes()
    {
        await SeedAsync("anthropic", "claude-sonnet-4-6", "sk-ant-secret");
        var cut = Render<AiAssistanceSection>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='ai-agent-edit']")));
        cut.Find("[data-testid='ai-agent-edit']").Click();
        cut.Find("[data-testid='ai-agent-key-toggle']").Click();
        cut.WaitForAssertion(() => Assert.Contains("sk-ant-secret", cut.Markup));

        cut.Find("form select").Change("gemini");

        Assert.DoesNotContain("sk-ant-secret", cut.Markup);   // a key belongs to its provider
    }

    [Fact]
    public void The_key_toggle_masks_and_unmasks_a_typed_key()
    {
        var cut = Render<AiAssistanceSection>();
        cut.Find("form input[type=password]").Change("sk-typed");

        cut.Find("[data-testid='ai-agent-key-toggle']").Click();
        Assert.Equal("sk-typed", cut.Find("form input[type=text][autocomplete=new-password]").GetAttribute("value"));

        cut.Find("[data-testid='ai-agent-key-toggle']").Click();
        Assert.Single(cut.FindAll("form input[type=password]"));
        // No control but the key box itself has "API key" in its name: the E2E suites find the box by that label.
        Assert.DoesNotContain("API key", cut.Find("[data-testid='ai-agent-key-toggle']").GetAttribute("aria-label"));
    }

    // ── Fakes ───────────────────────────────────────────────────────────────────────

    private sealed class Settings : IAiFeatureSettings
    {
        public Task<AiFeatureSettings> GetAsync() => Task.FromResult(new AiFeatureSettings());
        public Task SetAsync(AiFeatureSettings settings) => Task.CompletedTask;
        public Task<AiPrivacyMode> ResolveModeAsync(string featureId) => Task.FromResult(AiPrivacyMode.FullSchema);
        public Task ResetAsync() => Task.CompletedTask;
        public Task ReloadAsync() => Task.CompletedTask;
    }

    private sealed class Client : IAiClientFactory
    {
        public Task<string> SendAsync(string providerId, AiChatRequest request, CancellationToken ct) => Task.FromResult(string.Empty);
#pragma warning disable CS1998
        public async IAsyncEnumerable<string> StreamAsync(string providerId, AiChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { yield break; }
#pragma warning restore CS1998
        public bool IsOriginAllowed(string providerId, string origin) => true;
        public bool IsBrowserDirectCapable(string providerId) => true;
    }
}
