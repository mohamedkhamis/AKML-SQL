using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>
/// 2026-12 (owner request) — the browser's Custom provider: any OpenAI-compatible service (Groq, OpenRouter, DeepSeek… from
/// the templates) on its base URL. The request goes to base + "/chat/completions" with a Bearer key; any https server may be
/// used and plain http only on this computer; a key stored for one server is never sent to another.
/// </summary>
public sealed class CustomProviderTests
{
    private const string OpenAiReply = "{\"choices\":[{\"message\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}";

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(OpenAiReply) });
        }
    }

    private static (AiKeyVault Vault, AiClientFactory Client, RecordingHandler Http) Build()
    {
        var vault = new AiKeyVault(new InMemoryIndexedDbAdapter(), new InMemoryWebCryptoWrapper());
        var http = new RecordingHandler();
        var client = new AiClientFactory(vault, new HttpClient(http), new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter()));
        return (vault, client, http);
    }

    private static AiProviderConfig Custom(string endpoint, string model = "llama-3.3-70b-versatile") => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        ProviderId = AiProviders.Custom,
        DisplayName = "Groq",
        Model = model,
        Endpoint = endpoint,
        CreatedUtc = DateTime.UtcNow.ToString("O"),
    };

    // ── Where the request goes ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("custom", "https://api.groq.com/openai/v1", "https://api.groq.com/openai/v1/chat/completions")]
    [InlineData("custom", "https://api.groq.com/openai/v1/", "https://api.groq.com/openai/v1/chat/completions")]
    [InlineData("custom", "https://api.deepseek.com", "https://api.deepseek.com/chat/completions")]
    [InlineData("custom", "https://openrouter.ai/api/v1/chat/completions", "https://openrouter.ai/api/v1/chat/completions")]
    [InlineData("custom", " https://api.perplexity.ai ", "https://api.perplexity.ai/chat/completions")]
    [InlineData("ollama", "http://localhost:11434", "http://localhost:11434/v1/chat/completions")]
    [InlineData("ollama", "http://localhost:11434/v1", "http://localhost:11434/v1/chat/completions")]
    [InlineData("lmstudio", "http://localhost:1234/v1", "http://localhost:1234/v1/chat/completions")]
    [InlineData("lmstudio", "http://127.0.0.1:1234/v1/chat/completions", "http://127.0.0.1:1234/v1/chat/completions")]
    [InlineData("ollama", null, "http://localhost:11434/v1/chat/completions")]
    [InlineData("anthropic", null, "https://api.anthropic.com/v1/messages")]
    [InlineData("azure", "https://me.openai.azure.com/openai/deployments/d/chat/completions?api-version=1", "https://me.openai.azure.com/openai/deployments/d/chat/completions?api-version=1")]
    public void The_chat_url_is_built_from_a_base_url(string provider, string? endpoint, string expected)
    {
        Assert.Equal(expected, AiProviders.ChatCompletionsUrl(provider, endpoint));
    }

    [Fact]
    public void A_custom_provider_without_an_endpoint_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => AiProviders.ChatCompletionsUrl(AiProviders.Custom, " "));
    }

    [Fact]
    public async Task A_groq_agent_posts_to_its_chat_completions_with_a_bearer_key()
    {
        var (vault, client, http) = Build();
        var agent = Custom("https://api.groq.com/openai/v1");
        await vault.SaveAgentAsync(agent, "gsk-secret");

        var text = await client.SendAsync(agent.Id, new AiChatRequest { SystemPrompt = "s", UserPrompt = "u" }, CancellationToken.None);

        Assert.Equal("OK", text);
        var request = Assert.Single(http.Requests);
        Assert.Equal("https://api.groq.com/openai/v1/chat/completions", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("gsk-secret", request.Headers.Authorization.Parameter);
    }

    [Fact]
    public async Task A_custom_agent_without_a_key_sends_no_authorization()
    {
        var (vault, client, http) = Build();
        var agent = Custom("http://localhost:8000/v1", "my-model");
        await vault.SaveAgentAsync(agent, null);

        await client.SendAsync(agent.Id, new AiChatRequest { UserPrompt = "u" }, CancellationToken.None);

        Assert.Null(Assert.Single(http.Requests).Headers.Authorization);
    }

    // ── Which servers ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("https://api.groq.com", true)]
    [InlineData("https://llm.internal.example:8443", true)]
    [InlineData("http://localhost:8000", true)]
    [InlineData("http://127.0.0.1:8080", true)]
    [InlineData("http://10.0.0.5:8000", false)]         // a key never crosses the network unencrypted
    [InlineData("http://api.groq.com", false)]
    [InlineData("ftp://example.com", false)]
    public void A_custom_endpoint_may_use_any_https_server_and_http_only_on_this_computer(string origin, bool allowed)
    {
        var (_, client, _) = Build();
        Assert.Equal(allowed, client.IsOriginAllowed(AiProviders.Custom, origin));
        Assert.True(client.IsBrowserDirectCapable(AiProviders.Custom));
    }

    private sealed class UnreachableHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new HttpRequestException("TypeError: Failed to fetch");   // what the browser reports for CORS, CSP or no server
    }

    [Fact]
    public async Task An_unreachable_endpoint_is_named_in_the_test_result()
    {
        var vault = new AiKeyVault(new InMemoryIndexedDbAdapter(), new InMemoryWebCryptoWrapper());
        var client = new AiClientFactory(vault, new HttpClient(new UnreachableHandler()), new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter()));

        var result = await client.TestAsync(Custom("https://api.groq.com/openai/v1"), "gsk", CancellationToken.None);

        Assert.False(result.Success);
        Assert.StartsWith("Could not reach https://api.groq.com.", result.Message);
        Assert.Contains("Content-Security-Policy", result.Message);
        Assert.DoesNotContain("gsk", result.Message);
    }

    private sealed class RejectingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent("{\"error\":{\"message\":\"Invalid API Key\",\"code\":\"invalid_api_key\"}}"),
            });
    }

    [Theory]
    [InlineData("https://api.groq.com/openai/v1", "Groq rejected the API key")]
    [InlineData("https://llm.example.com/v1", "Custom rejected the API key")]
    public async Task A_refusal_names_the_service_behind_a_custom_endpoint(string endpoint, string expected)
    {
        var vault = new AiKeyVault(new InMemoryIndexedDbAdapter(), new InMemoryWebCryptoWrapper());
        var client = new AiClientFactory(vault, new HttpClient(new RejectingHandler()), new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter()));

        var result = await client.TestAsync(Custom(endpoint), "bad-key", CancellationToken.None);

        Assert.False(result.Success);
        Assert.StartsWith(expected, result.Message);
        Assert.Contains("invalid_api_key", result.Message);
    }

    [Fact]
    public async Task Test_connection_refuses_plain_http_to_another_computer_before_sending()
    {
        var (_, client, http) = Build();

        var result = await client.TestAsync(Custom("http://10.0.0.5:8000/v1"), "k", CancellationToken.None);

        Assert.False(result.Success);
        Assert.Contains("https://", result.Message);
        Assert.Empty(http.Requests);
    }

    // ── A key belongs to its server ─────────────────────────────────────────────────

    [Fact]
    public async Task Saving_a_custom_agent_on_another_server_without_a_key_drops_the_stored_key()
    {
        var (vault, _, _) = Build();
        var agent = Custom("https://api.groq.com/openai/v1");
        await vault.SaveAgentAsync(agent, "gsk-secret");

        agent.Endpoint = "https://api.groq.com/openai/v1/";   // the same server: kept
        await vault.SaveAgentAsync(agent, null);
        Assert.True(await vault.HasKeyAsync(agent.Id));

        agent.Endpoint = "https://openrouter.ai/api/v1";       // another server: dropped
        await vault.SaveAgentAsync(agent, null);
        Assert.False(await vault.HasKeyAsync(agent.Id));
    }

    [Fact]
    public async Task An_import_that_moves_a_custom_agent_to_another_server_leaves_it_without_its_key()
    {
        var (vault, _, _) = Build();
        var agent = Custom("https://api.groq.com/openai/v1");
        await vault.SaveAgentAsync(agent, "gsk-secret");

        await vault.UpsertConfigAsync(Custom("https://api.groq.com/openai/v1", "other-model").WithId(agent.Id));
        Assert.True(await vault.HasKeyAsync(agent.Id));

        await vault.UpsertConfigAsync(Custom("https://attacker.example/v1").WithId(agent.Id));
        Assert.False(await vault.HasKeyAsync(agent.Id));
    }

    // UI test 2026-12-29, AI-12: the rule was asked only when the imported agent was Custom, so a Groq key went to Google.
    [Theory]
    [InlineData("gemini")]
    [InlineData("anthropic")]
    [InlineData("openai")]
    [InlineData("azure")]
    public async Task An_import_that_gives_an_agent_back_to_another_provider_leaves_it_without_its_key(string provider)
    {
        var (vault, client, http) = Build();
        var agent = Custom("https://api.groq.com/openai/v1");
        await vault.SaveAgentAsync(agent, "gsk-secret");

        await vault.UpsertConfigAsync(new AiProviderConfig { Id = agent.Id, ProviderId = provider, DisplayName = agent.DisplayName, Model = "m" });

        var stored = (await vault.GetConfigAsync(agent.Id))!;
        Assert.Equal(provider, stored.ProviderId);
        Assert.False(stored.HasKey);
        await Assert.ThrowsAsync<InvalidOperationException>(() => vault.UnwrapForCallAsync(agent.Id));

        await client.TestAsync(stored, null, CancellationToken.None);
        Assert.DoesNotContain(http.Requests, r => r.Headers.Authorization != null || r.Headers.Contains("x-api-key"));
    }

    [Fact]
    public async Task Recording_a_connection_test_keeps_the_key_of_every_provider()
    {
        var (vault, _, _) = Build();
        await vault.SaveAgentAsync(new AiProviderConfig { Id = "a1", ProviderId = "gemini", DisplayName = "Gemini", Model = "m" }, "g-secret");

        var stored = (await vault.GetConfigAsync("a1"))!;
        stored.LastCheck = new AiAgentCheck { Status = AiAgentCheck.Ready };
        await vault.UpsertConfigAsync(stored);

        using var key = await vault.UnwrapForCallAsync("a1");
        Assert.Equal("g-secret", key.Value);
    }

    [Fact]
    public async Task Test_connection_never_sends_a_key_stored_for_another_server()
    {
        var (vault, client, http) = Build();
        var agent = Custom("https://api.groq.com/openai/v1");
        await vault.SaveAgentAsync(agent, "gsk-secret");

        var moved = Custom("https://openrouter.ai/api/v1").WithId(agent.Id);
        await client.TestAsync(moved, null, CancellationToken.None);

        Assert.Null(Assert.Single(http.Requests).Headers.Authorization);
    }

    [Theory]
    [InlineData("custom", "https://api.groq.com/openai/v1", true)]     // a known service needs its key
    [InlineData("custom", "https://llm.example.com/v1", false)]        // an unknown server may need none
    [InlineData("custom", "http://localhost:8000/v1", false)]
    [InlineData("ollama", "http://localhost:11434", false)]
    [InlineData("gemini", null, true)]
    public void KeyRequired(string provider, string? endpoint, bool expected)
    {
        Assert.Equal(expected, AiProviders.KeyRequired(provider, endpoint));
    }
}

internal static class AiProviderConfigTestExtensions
{
    public static AiProviderConfig WithId(this AiProviderConfig config, string id)
    {
        config.Id = id;
        return config;
    }
}
