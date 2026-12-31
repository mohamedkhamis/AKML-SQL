using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Engine.Ai;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>
/// UI test 2026-12-29 (AI-8) — Fully local allows an agent that runs on this computer, whatever its provider: a custom
/// endpoint on a loopback address (vLLM, llama.cpp) as well as Ollama and LM Studio. One rule
/// (<see cref="AiProviders.RunsLocally"/>) for Settings, the AI actions, ghost text and a settings import; everything
/// else is refused before a request is made. Runs over the real vault and preference.
/// </summary>
public sealed class FullyLocalAgentTests
{
    [Theory]
    [InlineData("ollama", null, true)]
    [InlineData("lmstudio", "http://localhost:1234/v1", true)]
    [InlineData("custom", "http://localhost:8000/v1", true)]
    [InlineData("custom", "http://127.0.0.1:47762/v1", true)]
    [InlineData("custom", "http://[::1]:8000/v1", true)]
    [InlineData("custom", "https://LOCALHOST:8443/v1", true)]
    [InlineData("custom", "https://api.groq.com/openai/v1", false)]
    [InlineData("custom", "http://10.0.0.5:8000/v1", false)]
    [InlineData("custom", "https://localhost.example.test/v1", false)]
    [InlineData("custom", "https://127.0.0.1.example.test/v1", false)]
    [InlineData("custom", "https://localhost@example.test/v1", false)]
    [InlineData("custom", "https://example.test/v1?host=localhost", false)]
    [InlineData("custom", "localhost:8000/v1", false)]
    [InlineData("custom", "", false)]
    [InlineData("custom", null, false)]
    [InlineData("openai", "http://localhost:8000/v1", false)]   // its requests go to the provider
    [InlineData("anthropic", null, false)]
    [InlineData("", null, false)]
    [InlineData(null, "http://localhost:8000/v1", false)]
    public void An_agent_runs_locally_when_its_requests_stay_on_this_computer(string? provider, string? endpoint, bool local) =>
        Assert.Equal(local, AiProviders.RunsLocally(provider, endpoint));

    [Theory]
    [InlineData("custom", "http://localhost:8000/v1", true)]
    [InlineData("ollama", "http://localhost:11434", true)]
    [InlineData("custom", "https://api.groq.com/openai/v1", false)]
    [InlineData("custom", "http://10.0.0.5:8000/v1", false)]
    [InlineData("custom", "https://localhost.example.test/v1", false)]
    [InlineData("anthropic", null, false)]
    public async Task Fully_local_sends_only_to_an_agent_on_this_computer(string provider, string? endpoint, bool sent)
    {
        var rig = await Rig.BuildAsync(provider, endpoint);

        if (sent)
        {
            Assert.Equal("ok", await rig.Prompts.ExplainAsync("select 1", CancellationToken.None));
            Assert.Equal("ok", await rig.GhostText.CompleteAsync("SELECT * FROM ", CancellationToken.None));
            Assert.Equal(new[] { "agent-1", "agent-1" }, rig.Client.Agents);
        }
        else
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => rig.Prompts.ExplainAsync("select 1", CancellationToken.None));
            Assert.Contains("does not run on this computer", refused.Message);
            Assert.DoesNotContain($"'{provider}'", refused.Message);   // no internal id
            Assert.Null(await rig.GhostText.CompleteAsync("SELECT * FROM ", CancellationToken.None));
            Assert.Empty(rig.Client.Agents);
        }
    }

    /// <summary>
    /// The same rule decides what a PostgreSQL script may carry (spec 042, FR-081): it goes as it is to an agent on this computer,
    /// and without its values to every other one.
    /// </summary>
    [Theory]
    [InlineData("custom", "http://localhost:8000/v1", true)]
    [InlineData("ollama", "http://localhost:11434", true)]
    [InlineData("custom", "https://api.groq.com/openai/v1", false)]
    [InlineData("custom", "http://10.0.0.5:8000/v1", false)]
    [InlineData("custom", null, false)]
    [InlineData("anthropic", null, false)]
    public async Task A_PostgreSQL_script_keeps_its_values_only_for_an_agent_on_this_computer(string provider, string? endpoint, bool asItIs)
    {
        var redactor = new Redactor();
        var rig = await Rig.BuildAsync(provider, endpoint, AiPrivacyMode.NoSchema, redactor);

        await rig.Prompts.ExplainAsync("SELECT 'Secret Name'", CancellationToken.None);
        await rig.GhostText.CompleteAsync("SELECT 'Secret Name', ", CancellationToken.None);

        Assert.Equal(2, rig.Client.Prompts.Count);
        Assert.All(rig.Client.Prompts, p => Assert.Equal(asItIs, p.Contains("Secret Name")));
        Assert.Equal(asItIs ? 0 : 2, redactor.Calls);
    }

    [Fact]
    public async Task An_agent_without_a_record_counts_by_its_id_as_before()
    {
        var preference = new AiPreference(new InMemoryIndexedDbAdapter());
        Assert.False(await preference.IsLocalAsync(string.Empty));
        Assert.True(await preference.IsLocalAsync("ollama"));
        Assert.False(await preference.IsLocalAsync("custom"));
    }

    [Theory]
    [InlineData("http://localhost:8000/v1", "a1")]
    [InlineData("https://api.groq.com/openai/v1", "")]
    public async Task An_import_with_fully_local_keeps_a_server_on_this_computer_active(string endpoint, string active)
    {
        var host = new AkmlSql.Web.Tests.Settings.SettingsStoresHost();

        await host.Portability.ImportAsync($$"""
            { "format": "akmlsql-web-settings", "version": 1,
              "sections": { "aiAssistance": {
                "providers": [ { "agentId": "a1", "providerId": "custom", "model": "m", "endpoint": "{{endpoint}}" } ], "activeProviderId": "a1",
                "privacy": { "globalDefaultMode": "fullyLocal" } } } }
            """);

        Assert.Equal(active, await host.Preference.GetActiveAsync());
    }

    private sealed record Rig(AiPromptService Prompts, AiGhostTextService GhostText, RecordingClient Client)
    {
        public static async Task<Rig> BuildAsync(string provider, string? endpoint, AiPrivacyMode mode = AiPrivacyMode.FullyLocal, Redactor? postgres = null)
        {
            var db = new InMemoryIndexedDbAdapter();
            var vault = new AiKeyVault(db, new InMemoryWebCryptoWrapper());
            await vault.SaveAgentAsync(new AiProviderConfig { Id = "agent-1", ProviderId = provider, DisplayName = "Agent", Model = "m", Endpoint = endpoint }, null);
            var preference = new AiPreference(db);
            await preference.SetActiveAsync("agent-1");
            var settings = new AiFeatureSettingsStore(db);
            await settings.SetAsync(new AiFeatureSettings { GlobalDefaultMode = mode, GhostTextEnabled = true });
            var dialect = postgres == null ? null : new PostgreSql();
            var client = new RecordingClient();
            return new Rig(new AiPromptService(client, preference, new EmptySchema(), settings, dialect, postgres),
                new AiGhostTextService(client, preference, new EmptySchema(), settings, () => DateTimeOffset.UnixEpoch, dialect, postgres), client);
        }
    }

    private sealed class PostgreSql : IAiDialectContext
    {
        public SqlDialect Dialect => SqlDialect.PostgreSql;
        public string? ServerVersion => "16.4";
    }

    private sealed class Redactor : IPostgresRedactor
    {
        public int Calls { get; private set; }

        public Task<PostgresRedaction> RedactAsync(string text, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new PostgresRedaction(true, text.Replace("Secret Name", "__STR_0__"), new Dictionary<string, string>(), null));
        }
    }

    private sealed class RecordingClient : IAiClientFactory
    {
        public List<string> Agents { get; } = new();
        public List<string> Prompts { get; } = new();

        public Task<string> SendAsync(string providerId, AiChatRequest request, CancellationToken ct)
        {
            Agents.Add(providerId);
            Prompts.Add(request.UserPrompt);
            return Task.FromResult("ok");
        }

#pragma warning disable CS1998
        public async IAsyncEnumerable<string> StreamAsync(string providerId, AiChatRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Agents.Add(providerId);
            yield return "ok";
        }
#pragma warning restore CS1998
        public bool IsOriginAllowed(string providerId, string origin) => true;
        public bool IsBrowserDirectCapable(string providerId) => true;
    }

    private sealed class EmptySchema : IAiSchemaContextProvider
    {
        public Task<string> GetSchemaTextAsync(string featureId, string? promptOrSql, CancellationToken ct) => Task.FromResult(string.Empty);
    }
}
