using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>
/// UI test 2026-12-29 (AI-14, AI-8): when the active agent cannot answer, both tabs of the AI panel say which agent and why (no key in
/// this browser, turned off, Fully local), the picker offers only agents that can, and nothing is sent without the key a service needs.
/// Before, an imported Groq agent was asked without a key and Chat said "Groq rejected the API key"; after a switch to Fully local
/// Chat said that no agent was configured.
/// </summary>
public sealed class AiAgentAvailabilityTests : BunitContext
{
    private const string GroqUrl = "https://api.groq.com/openai/v1";

    private readonly FakeAiKeyVault _vault = new();
    private readonly FakeAiPreference _preference = new("");
    private readonly FakeAiFeatureSettings _settings = new();
    private readonly FakeAiClientFactory _client = new();

    public AiAgentAvailabilityTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IAiClientFactory>(_client);
        Services.AddSingleton<IAiPreference>(_preference);
        Services.AddSingleton<IAiFeatureSettings>(_settings);
        Services.AddSingleton<IChatHistoryStore>(new FakeChatHistoryStore());
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Services.AddSingleton<IAiKeyVault>(_vault);
        Services.AddSingleton<IAiPromptService>(new AiPromptService(_client, _preference, new StubSchema(), _settings));
    }

    private sealed class StubSchema : IAiSchemaContextProvider
    {
        public Task<string> GetSchemaTextAsync(string featureId, string? promptOrSql, CancellationToken ct) => Task.FromResult(string.Empty);
    }

    private static AiProviderConfig Agent(string id, string provider, string name, string model = "m", bool key = true, string? endpoint = null, bool on = true) =>
        new() { Id = id, ProviderId = provider, DisplayName = name, Model = model, HasKey = key, Endpoint = endpoint, Enabled = on };

    private void Have(string active, params AiProviderConfig[] agents)
    {
        _vault.Configs.AddRange(agents);
        _preference.SetActiveAsync(active);
    }

    private void FullyLocal() => _settings.SetAsync(new AiFeatureSettings { GlobalDefaultMode = AiPrivacyMode.FullyLocal });

    private (string Title, string Text) ChatGap()
    {
        var empty = Render<AiChatPanel>().Find("[data-testid=chat-no-agent]");
        return (empty.QuerySelector(".akml-empty-title")!.TextContent, empty.TextContent);
    }

    private (string Title, string Text) ActionsGap()
    {
        var empty = Render<AiPanel>().Find("[data-testid=ai-empty]");
        return (empty.QuerySelector(".akml-empty-title")!.TextContent, empty.TextContent);
    }

    private List<string> Options() => Render<AiAgentSelector>().FindAll("option").Select(o => o.TextContent.Trim()).ToList();

    // ── AI-14: an agent without its key ─────────────────────────────────────────────

    [Fact]
    public void An_active_agent_without_its_key_is_named_in_both_tabs()
    {
        Have("g", Agent("g", "custom", "My Groq", key: false, endpoint: GroqUrl));

        foreach (var (title, text) in new[] { ChatGap(), ActionsGap() })
        {
            Assert.Equal("My Groq has no API key", title);
            Assert.Contains("in this browser", text);
        }
    }

    [Fact]
    public void The_way_to_enter_the_key_is_a_link_to_the_agents()
    {
        Have("g", Agent("g", "custom", "My Groq", key: false, endpoint: GroqUrl));
        Assert.Equal("settings/ai-assistance", Render<AiChatPanel>().Find("[data-testid=chat-no-agent] a").GetAttribute("href"));
        Assert.Empty(Render<AiChatPanel>().FindAll("select"));   // no other agent to choose
    }

    [Fact]
    public async Task Another_agent_can_be_chosen_on_the_spot()
    {
        Have("g", Agent("g", "custom", "My Groq", key: false, endpoint: GroqUrl), Agent("o", "ollama", "Local", key: false));
        var cut = Render<AiChatPanel>();
        var select = cut.Find("[data-testid=chat-no-agent] select");
        Assert.Equal(new[] { AiAgentSelector.ChooseText, "Local · Ollama · m", AiAgentSelector.ManageText },
            cut.FindAll("option").Select(o => o.TextContent.Trim()));

        await select.ChangeAsync(new ChangeEventArgs { Value = "o" });

        Assert.Empty(cut.FindAll("[data-testid=chat-no-agent]"));
        Assert.Single(cut.FindAll("textarea"));
        Assert.Equal("o", await _preference.GetActiveAsync());
        Assert.DoesNotContain(AiAgentSelector.ChooseText, cut.FindAll("option").Select(o => o.TextContent.Trim()));
    }

    [Fact]
    public void A_known_service_without_its_key_is_not_offered_and_a_private_server_is()
    {
        Have("k", Agent("k", "gemini", "Work"), Agent("g", "custom", "Groq", key: false, endpoint: GroqUrl),
            Agent("v", "custom", "vLLM", key: false, endpoint: "http://localhost:8000/v1"));

        Assert.Equal(new[] { "Work · Gemini · m", "vLLM · Custom · m", AiAgentSelector.ManageText }, Options());
    }

    [Fact]
    public void The_picker_names_the_service_as_Settings_does()
    {
        Have("g", Agent("g", "custom", "Groq", "llama-3.3", endpoint: GroqUrl), Agent("h", "custom", "Fast one", "llama-3.3", endpoint: GroqUrl));

        Assert.Equal(new[] { "Groq · llama-3.3", "Fast one · Groq · llama-3.3", AiAgentSelector.ManageText }, Options());
    }

    [Fact]
    public void An_active_agent_that_is_turned_off_is_named()
    {
        Have("a", Agent("a", "gemini", "Work", on: false));
        Assert.Equal("Work is turned off", ChatGap().Title);
        Assert.Equal("Work is turned off", ActionsGap().Title);
    }

    /// <summary>CA-3: Chat offered it and refused only after Send; Actions said it beforehand.</summary>
    [Theory]
    [InlineData("openai", "OpenAI")]
    [InlineData("azure", "Azure OpenAI")]
    public async Task An_agent_that_only_the_desktop_edition_can_use_is_said_beforehand_in_both_tabs(string provider, string service)
    {
        _client.DesktopOnly.Add(provider);
        Have("a", Agent("a", provider, "Work"), Agent("b", provider, "Other", key: false), Agent("o", "ollama", "Local", key: false));

        Assert.Equal(ChatGap().Title, ActionsGap().Title);
        Assert.Equal("Work can't be used directly from the browser", ChatGap().Title);
        foreach (var text in new[] { ChatGap().Text, ActionsGap().Text })
        {
            Assert.Contains($"{service}'s API doesn't allow cross-origin calls. Use the desktop edition", text);
            Assert.Contains("Open Settings", text);
        }
        Assert.Equal(new[] { AiAgentSelector.ChooseText, "Local · Ollama · m", AiAgentSelector.ManageText }, Options());

        var chat = Render<AiChatPanel>();
        await chat.Find("[data-testid=chat-no-agent] select").ChangeAsync(new ChangeEventArgs { Value = "o" });
        Assert.Single(chat.FindAll("textarea"));
        Assert.Empty(_client.Requests);
    }

    [Fact]
    public void Agents_without_an_active_one_are_not_called_missing()
    {
        Have("", Agent("a", "gemini", "Work"));
        Assert.Equal("No AI agent is active", ChatGap().Title);
        Assert.Equal("No AI agent is active", ActionsGap().Title);
    }

    [Fact]
    public void An_agent_deleted_elsewhere_counts_as_none()
    {
        Have("gone");
        Assert.Equal("No AI agent configured", ChatGap().Title);
    }

    // ── AI-14: the client sends nothing without the key ─────────────────────────────

    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") });
        }
    }

    private static async Task<(AiClientFactory Client, CountingHandler Handler, AiProviderConfig Agent)> RealClientAsync(string endpoint)
    {
        var vault = new AiKeyVault(new InMemoryIndexedDbAdapter(), new InMemoryWebCryptoWrapper());
        var agent = Agent("g", "custom", "My Groq", key: false, endpoint: endpoint);
        await vault.UpsertConfigAsync(agent);   // as an import writes it
        var handler = new CountingHandler();
        return (new AiClientFactory(vault, new HttpClient(handler), new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter())), handler, agent);
    }

    [Fact]
    public async Task Nothing_is_sent_to_a_service_whose_key_is_missing()
    {
        var (client, handler, agent) = await RealClientAsync(GroqUrl);

        var streamed = await Assert.ThrowsAsync<AiAgentNeedsKeyException>(async () =>
        {
            await foreach (var _ in client.StreamAsync("g", new AiChatRequest { UserPrompt = "q" }, CancellationToken.None)) { }
        });
        var sent = await Assert.ThrowsAsync<AiAgentNeedsKeyException>(() => client.SendAsync("g", new AiChatRequest { UserPrompt = "q" }, CancellationToken.None));

        Assert.Equal("My Groq has no API key in this browser. Enter the key in Settings › AI assistance, or choose another agent.", streamed.Message);
        Assert.Equal(streamed.Message, sent.Message);
        Assert.Equal(0, handler.Calls);
        // Test connection does ask: it finds out whether the values work. No key was sent, so none was rejected.
        Assert.Equal("Groq needs an API key. Enter the key in Settings › AI assistance (HTTP 401).", (await client.TestAsync(agent, null, CancellationToken.None)).Message);
        Assert.StartsWith("Groq rejected the API key", (await client.TestAsync(agent, "gsk-bad", CancellationToken.None)).Message);
    }

    [Fact]
    public async Task A_private_server_is_asked_without_a_key()
    {
        var (client, handler, _) = await RealClientAsync("http://localhost:8000/v1");
        var refused = await Assert.ThrowsAsync<HttpRequestException>(() => client.SendAsync("g", new AiChatRequest { UserPrompt = "q" }, CancellationToken.None));
        Assert.Equal(1, handler.Calls);
        Assert.StartsWith("Custom needs an API key.", refused.Message);
    }

    [Fact]
    public void A_key_that_went_missing_meanwhile_is_said_without_a_Retry()
    {
        Have("a", Agent("a", "gemini", "Work"));
        _client.Throw = new AiAgentNeedsKeyException("Work");

        var chat = Render<AiChatPanel>();
        chat.Find("textarea").Input("hello");
        chat.Find("[data-testid=chat-send]").Click();
        chat.WaitForAssertion(() => Assert.Equal(_client.Throw!.Message, chat.Find("[data-testid=ai-chat-error]").TextContent));
        Assert.Empty(chat.FindAll("[data-testid=ai-chat-retry]"));
        Assert.Equal("hello", chat.Find("textarea").GetAttribute("value"));

        var actions = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "SELECT 1"));
        actions.FindAll("button").First(b => b.TextContent == "Explain").Click();
        actions.WaitForAssertion(() => Assert.Equal(_client.Throw!.Message, actions.Find("[data-testid=ai-error]").TextContent));
        Assert.Empty(actions.FindAll("[data-testid=ai-retry]"));
    }

    // ── Review of the fixes: another tab of the browser took the agent away ─────────

    [Theory]
    [InlineData("deleted", "No AI agent configured")]
    [InlineData("fully local", "Fully local is on")]
    [InlineData("key", "Work has no API key")]
    [InlineData("off", "Work is turned off")]
    public void An_agent_that_went_away_while_the_panel_was_open_is_said_as_when_it_opens(string how, string title)
    {
        Have("a", Agent("a", "gemini", "Work"));
        var chat = Render<AiChatPanel>();
        var actions = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "SELECT 1"));
        if (how == "deleted") _vault.Configs.Clear();
        if (how == "key") _vault.Configs[0] = Agent("a", "gemini", "Work", key: false);
        if (how == "off") _vault.Configs[0] = Agent("a", "gemini", "Work", on: false);
        if (how == "fully local") FullyLocal();
        if (how is "deleted" or "fully local") _preference.SetActiveAsync("");   // as Settings does

        chat.Find("textarea").Input("hello");
        chat.Find("[data-testid=chat-send]").Click();
        chat.WaitForAssertion(() => Assert.Equal(title, chat.Find("[data-testid=chat-no-agent] .akml-empty-title").TextContent));
        chat.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke().Arguments[0].ShouldBeElementReferenceTo(chat.Find("[data-testid=chat-no-agent]")));   // the box left

        actions.FindAll("button").First(b => b.TextContent == "Explain").Click();
        actions.WaitForAssertion(() => Assert.Equal(title, actions.Find("[data-testid=ai-empty] .akml-empty-title").TextContent));
        Assert.Empty(actions.FindAll("[data-testid=ai-retry]"));
        actions.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke(2)[1].Arguments[0].ShouldBeElementReferenceTo(actions.Find("[data-testid=ai-empty]")));
        Assert.Empty(_client.Requests);

        // The question waits for the way back from Settings.
        _vault.Configs.Clear();
        Have("o", Agent("o", "ollama", "Local", key: false));
        Assert.Equal("hello", Render<AiChatPanel>().Find("textarea").GetAttribute("value"));
    }

    [Fact]
    public async Task A_question_kept_for_the_way_back_and_then_deleted_stays_away()
    {
        var store = new ChatHistoryStore(new RecordingIndexedDbAdapter());
        Services.AddSingleton<IChatHistoryStore>(store);
        await store.SaveAsync(new ChatConversation { Id = "c" });
        Have("a", Agent("a", "gemini", "Work"), Agent("o", "ollama", "Local", key: false));
        var cut = Render<AiChatPanel>();
        cut.WaitForElement("textarea");
        _vault.Configs[0] = Agent("a", "gemini", "Work", on: false);
        await cut.InvokeAsync(() => { cut.Find("textarea").Input("hello"); cut.Find("[data-testid=chat-send]").Click(); });
        var select = cut.WaitForElement("[data-testid=chat-no-agent] select");
        Assert.Equal("hello", (await store.GetAsync())!.Draft);

        await cut.InvokeAsync(() => select.ChangeAsync(new ChangeEventArgs { Value = "o" }));
        cut.WaitForAssertion(() => Assert.Equal("hello", cut.Find("textarea").GetAttribute("value")));
        await cut.InvokeAsync(() => cut.Find("textarea").Input(""));
        await DisposeComponentsAsync();

        Assert.Null((await store.GetAsync())!.Draft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fully_local_turned_on_in_another_tab_counts_from_the_next_question(bool forChatAlone)
    {
        var browser = new RecordingIndexedDbAdapter();
        Services.AddSingleton<IAiFeatureSettings>(new AiFeatureSettingsStore(browser));
        Have("a", Agent("a", "gemini", "Work"));
        var cut = Render<AiChatPanel>();
        cut.WaitForElement("textarea");

        var changed = new AiFeatureSettings();
        if (forChatAlone) changed.FeatureModeOverrides["chat"] = AiPrivacyMode.FullyLocal;
        else changed.GlobalDefaultMode = AiPrivacyMode.FullyLocal;
        await new AiFeatureSettingsStore(browser).SetAsync(changed);

        await cut.InvokeAsync(() => { cut.Find("textarea").Input("hello"); cut.Find("[data-testid=chat-send]").Click(); });
        cut.WaitForAssertion(() => Assert.StartsWith("Chat is set to Fully local, but Work does not run", cut.Find("[data-testid=ai-chat-error]").TextContent));
        Assert.Empty(_client.Requests);
    }

    [Fact]
    public async Task The_client_never_blames_the_browser_when_there_is_no_agent()
    {
        var (client, handler, _) = await RealClientAsync(GroqUrl);
        var none = await Assert.ThrowsAsync<AiAgentGoneException>(() => client.SendAsync("", new AiChatRequest { UserPrompt = "q" }, CancellationToken.None));
        Assert.StartsWith("No AI agent is active.", none.Message);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void An_agent_that_went_away_at_the_last_moment_is_said_without_a_Retry()
    {
        Have("a", Agent("a", "gemini", "Work"));
        _client.Throw = new AiAgentGoneException("The active AI agent is no longer in this browser.");
        var chat = Render<AiChatPanel>();
        chat.Find("textarea").Input("hello");
        chat.Find("[data-testid=chat-send]").Click();
        chat.WaitForAssertion(() => Assert.Equal(_client.Throw!.Message, chat.Find("[data-testid=ai-chat-error]").TextContent));
        Assert.Empty(chat.FindAll("[data-testid=ai-chat-retry]"));

        var actions = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "SELECT 1"));
        actions.FindAll("button").First(b => b.TextContent == "Explain").Click();
        actions.WaitForAssertion(() => Assert.Equal(_client.Throw!.Message, actions.Find("[data-testid=ai-error]").TextContent));
        Assert.Empty(actions.FindAll("[data-testid=ai-retry]"));
    }

    [Fact]
    public void An_action_that_is_set_to_Fully_local_says_so_as_Chat_does()
    {
        var settings = new AiFeatureSettings();
        settings.FeatureModeOverrides["explain"] = AiPrivacyMode.FullyLocal;
        _settings.SetAsync(settings);
        Have("a", Agent("a", "gemini", "Work"));
        var cut = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "SELECT 1"));

        cut.FindAll("button").First(b => b.TextContent == "Explain").Click();
        cut.WaitForAssertion(() => Assert.Equal(
            "Explain is set to Fully local, but Work does not run on this computer. Choose an agent that does, or change the privacy mode in Settings › AI assistance.",
            cut.Find("[data-testid=ai-error]").TextContent));
        Assert.Empty(cut.FindAll("[data-testid=ai-retry]"));
        Assert.Empty(_client.Requests);

        cut.FindAll("button").First(b => b.TextContent == "Optimize").Click();   // the others are not
        cut.WaitForAssertion(() => Assert.Single(_client.Requests));
    }

    [Fact]
    public void The_picker_follows_an_agent_that_another_tab_made_active()
    {
        Have("a", Agent("a", "gemini", "Work"), Agent("o", "ollama", "Local", key: false));
        var cut = Render<AiChatPanel>();
        _preference.SetActiveAsync("o");
        cut.Find("textarea").Input("hello");
        cut.Find("[data-testid=chat-send]").Click();
        cut.WaitForAssertion(() => Assert.Contains("Local · Ollama · m", cut.Find(".akml-chat-role-assistant").TextContent));
        cut.WaitForAssertion(() => Assert.Equal("o", cut.Find("select").GetAttribute("value")));
    }

    // ── AI-8: Fully local as the reason ─────────────────────────────────────────────

    [Fact]
    public void Fully_local_is_the_reason_when_it_left_no_agent_active()
    {
        FullyLocal();
        Have("", Agent("a", "gemini", "Work"));   // Settings clears the active agent when the mode is chosen

        foreach (var (title, text) in new[] { ChatGap(), ActionsGap() })
        {
            Assert.Equal("Fully local is on", title);
            Assert.Contains("on this computer", text);
            Assert.Contains("privacy mode", text);
        }
    }

    [Fact]
    public void Under_Fully_local_only_local_agents_are_offered()
    {
        FullyLocal();
        Have("", Agent("a", "gemini", "Work"), Agent("o", "ollama", "Local", key: false),
            Agent("v", "custom", "vLLM", key: false, endpoint: "http://127.0.0.1:8000/v1"));

        var cut = Render<AiChatPanel>();
        Assert.Equal("Fully local is on", cut.Find("[data-testid=chat-no-agent] .akml-empty-title").TextContent);
        Assert.Equal(new[] { AiAgentSelector.ChooseText, "Local · Ollama · m", "vLLM · Custom · m", AiAgentSelector.ManageText },
            cut.FindAll("option").Select(o => o.TextContent.Trim()));
    }

    [Fact]
    public void Fully_local_is_not_blamed_when_it_changes_nothing()
    {
        FullyLocal();
        Have("");
        Assert.Equal("No AI agent configured", ChatGap().Title);

        _vault.Configs.Add(Agent("o", "ollama", "Local", key: false, on: false));
        Assert.Equal("Local is turned off", ChatGap().Title);
    }

    [Theory]
    [InlineData("gemini", null, false)]
    [InlineData("custom", GroqUrl, false)]
    [InlineData("custom", "http://127.0.0.1:8000/v1", true)]
    [InlineData("ollama", null, true)]
    public void Chat_under_Fully_local_asks_only_an_agent_on_this_computer(string provider, string? endpoint, bool asked)
    {
        var settings = new AiFeatureSettings();
        settings.FeatureModeOverrides["chat"] = AiPrivacyMode.FullyLocal;   // the mode of Chat alone leaves the agent active
        _settings.SetAsync(settings);
        Have("a", Agent("a", provider, "Work", endpoint: endpoint));
        var cut = Render<AiChatPanel>();

        cut.Find("textarea").Input("hello");
        cut.Find("[data-testid=chat-send]").Click();

        cut.WaitForAssertion(() => Assert.Equal(asked ? 1 : 0, _client.Requests.Count));
        if (asked) return;
        cut.WaitForAssertion(() => Assert.Equal(
            "Chat is set to Fully local, but Work does not run on this computer. Choose an agent that does, or change the privacy mode in Settings › AI assistance.",
            cut.Find("[data-testid=ai-chat-error]").TextContent));
    }
}
