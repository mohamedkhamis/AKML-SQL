using System;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>UI test 2026-12-29 (AI-11): Chat and Actions name a provider as Settings does, "OpenAI", never by its internal id.</summary>
public sealed class AiProviderNameTests : BunitContext
{
    [Theory]
    [InlineData("openai", "OpenAI can't be used directly from the browser")]
    [InlineData("azure", "Azure OpenAI can't be used directly from the browser")]
    public void The_refusal_and_the_notice_in_Actions_use_the_name(string id, string expected)
    {
        var ex = new ProviderNotBrowserDirectException(id);
        Assert.StartsWith(expected, ex.Message);
        Assert.Equal(id, ex.ProviderId);

        var client = new Refusing();
        Services.AddSingleton<IAiPromptService>(new NoPrompts());
        Services.AddSingleton<IAiClientFactory>(client);
        Services.AddSingleton<IAiPreference>(new FakeAiPreference(id));
        Services.AddSingleton<IAiFeatureSettings>(new FakeAiFeatureSettings());
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Assert.StartsWith(expected, Render<AiPanel>().Find("[data-testid=ai-empty]").TextContent.Trim());
    }

    [Fact]
    public async Task A_refused_endpoint_is_said_without_the_id()
    {
        var vault = new FakeAiKeyVault();
        vault.Configs.Add(new AiProviderConfig { Id = "0123456789abcdef0123456789abcdef", ProviderId = "lmstudio", Model = "m", Endpoint = "http://10.0.0.5:1234/v1", Enabled = true });
        var client = new AiClientFactory(vault, new System.Net.Http.HttpClient(), new FakeDiagnosticsRingBuffer());

        var endpoint = await Assert.ThrowsAsync<UnauthorizedOriginException>(() =>
            client.SendAsync("0123456789abcdef0123456789abcdef", new AiChatRequest { UserPrompt = "q" }, CancellationToken.None));
        Assert.Contains("LM Studio", endpoint.Message);
        Assert.Contains("http://10.0.0.5:1234", endpoint.Message);
        Assert.DoesNotContain("lmstudio", endpoint.Message);
    }

    private sealed class Refusing : IAiClientFactory
    {
        public Task<string> SendAsync(string id, AiChatRequest request, CancellationToken ct) => throw new NotSupportedException();
        public System.Collections.Generic.IAsyncEnumerable<string> StreamAsync(string id, AiChatRequest request, CancellationToken ct) => throw new NotSupportedException();
        public bool IsOriginAllowed(string id, string origin) => true;
        public bool IsBrowserDirectCapable(string id) => false;
    }

    private sealed class NoPrompts : IAiPromptService
    {
        public Task<string> ExplainAsync(string s, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> FixAsync(string s, string e, int n, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> OptimizeAsync(string s, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> TextToSqlAsync(string s, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> IndexAnalysisAsync(string s, CancellationToken ct) => throw new NotSupportedException();
        public System.Collections.Generic.IAsyncEnumerable<string> ExplainStreamAsync(string s, CancellationToken ct) => throw new NotSupportedException();
        public System.Collections.Generic.IAsyncEnumerable<string> FixStreamAsync(string s, string e, int n, CancellationToken ct) => throw new NotSupportedException();
        public System.Collections.Generic.IAsyncEnumerable<string> OptimizeStreamAsync(string s, CancellationToken ct) => throw new NotSupportedException();
        public System.Collections.Generic.IAsyncEnumerable<string> TextToSqlStreamAsync(string s, CancellationToken ct) => throw new NotSupportedException();
        public System.Collections.Generic.IAsyncEnumerable<string> IndexAnalysisStreamAsync(string s, CancellationToken ct) => throw new NotSupportedException();
    }
}
