using System;
using System.Linq;
using AkmlSql.Core.Config;
using Xunit;

namespace AkmlSql.Core.Tests.Config
{
    /// <summary>
    /// 2026-12 (owner request) — the AI agent templates shared by the SSMS agent dialog and the
    /// browser's agent form: Groq, OpenRouter, DeepSeek… saved as the Custom provider on their
    /// OpenAI-compatible base URL, recognised again by host when an agent is listed.
    /// </summary>
    public class AiProviderTemplatesTests
    {
        [Fact]
        public void Every_template_has_a_unique_id_a_canonical_provider_and_a_known_group()
        {
            var all = AiProviderTemplates.All;
            Assert.Equal(all.Count, all.Select(t => t.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.All(all, t =>
            {
                Assert.Contains(t.ProviderId, AiProviderIds.CanonicalIds);
                Assert.Contains(t.Group, AiProviderTemplates.Groups);
                Assert.False(string.IsNullOrWhiteSpace(t.Name));
                Assert.True(t.Name.Length <= 37, $"{t.Id}: the name must leave room for a number within 40 characters");
                Assert.False(string.IsNullOrWhiteSpace(t.Description));
            });
        }

        [Fact]
        public void Every_compatible_service_is_custom_on_an_https_base_with_a_key_page_and_a_model()
        {
            var services = AiProviderTemplates.All.Where(t => t.Group == AiProviderTemplates.GroupCompatible).ToList();
            Assert.Contains(services, t => t.Id == "groq");
            Assert.Contains(services, t => t.Id == "openrouter");
            Assert.All(services, t =>
            {
                Assert.Equal(AiProviderIds.Custom, t.ProviderId);
                Assert.StartsWith("https://", t.Endpoint, StringComparison.Ordinal);
                Assert.True(Uri.IsWellFormedUriString(t.Endpoint, UriKind.Absolute), t.Endpoint);
                Assert.False(t.Endpoint.EndsWith("/", StringComparison.Ordinal), $"{t.Id}: a base URL, no trailing slash");
                Assert.True(t.NeedsKey);
                Assert.StartsWith("https://", t.KeyUrl, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(t.Model));
            });
        }

        [Fact]
        public void Groq_is_the_custom_provider_on_its_openai_compatible_base()
        {
            var groq = AiProviderTemplates.Find("groq")!;

            Assert.Equal("Groq", groq.Name);
            Assert.Equal("https://api.groq.com/openai/v1", groq.Endpoint);
            Assert.Equal((AiProviderIds.Custom, "https://api.groq.com/openai/v1"), groq.Resolve(_ => true));
        }

        [Fact]
        public void A_first_party_cloud_provider_keeps_its_standard_endpoint_and_a_missing_one_becomes_custom()
        {
            var kimi = AiProviderTemplates.Find("kimi")!;

            // SSMS has the Kimi provider: its standard endpoint, the box stays empty.
            Assert.Equal((AiProviderIds.Kimi, ""), kimi.Resolve(_ => true));
            // The browser has no Kimi provider: the OpenAI-compatible base on the Custom provider.
            Assert.Equal((AiProviderIds.Custom, "https://api.moonshot.ai/v1"), kimi.Resolve(id => id != AiProviderIds.Kimi));
            Assert.Equal((AiProviderIds.Ollama, "http://localhost:11434"), AiProviderTemplates.Find("ollama")!.Resolve(_ => true));
            Assert.Equal((AiProviderIds.Anthropic, ""), AiProviderTemplates.Find("anthropic")!.Resolve(_ => true));
        }

        [Theory]
        [InlineData("custom", "https://api.groq.com/openai/v1", "groq")]
        [InlineData("custom", "https://API.GROQ.COM/openai/v1/chat/completions", "groq")]
        [InlineData("custom", "https://openrouter.ai/api/v1", "openrouter")]
        [InlineData("custom", "https://api.moonshot.ai/v1", "kimi")]
        [InlineData("custom", "https://llm.example.com/v1", "custom")]
        [InlineData("custom", "http://localhost:8000/v1", "custom")]   // loopback servers are never matched by host
        [InlineData("custom", "", "custom")]
        [InlineData("anthropic", "", "anthropic")]
        [InlineData("ollama", "http://localhost:11434", "ollama")]
        [InlineData("AzureOpenAI", "https://me.openai.azure.com/", "azure")]
        public void Match_finds_the_template_by_host_then_by_provider(string provider, string endpoint, string expected)
        {
            Assert.Equal(expected, AiProviderTemplates.Match(provider, endpoint)?.Id);
        }

        [Fact]
        public void Match_is_null_without_a_provider()
        {
            Assert.Null(AiProviderTemplates.Match("", "https://example.com"));
            Assert.Null(AiProviderTemplates.Match(null, null));
        }

        [Theory]
        [InlineData("custom", "https://api.groq.com/openai/v1", "Groq")]
        [InlineData("custom", "https://api.deepseek.com", "DeepSeek")]
        [InlineData("custom", "https://llm.example.com/v1", "Custom")]
        [InlineData("custom", "http://localhost:8000/v1", "Custom")]
        [InlineData("openai", "https://api.groq.com/openai/v1", "OpenAI")]   // only a custom endpoint takes the service's name
        public void Label_names_the_service_behind_a_custom_endpoint(string provider, string endpoint, string expected)
        {
            var providerLabel = provider == "custom" ? "Custom" : "OpenAI";
            Assert.Equal(expected, AiProviderTemplates.Label(provider, endpoint, providerLabel));
        }

        /// <summary>UI test 2026-12-29, SS-8: messages never call a service "custom".</summary>
        [Theory]
        [InlineData("custom", "https://api.groq.com/openai/v1", "My agent", "Groq")]
        [InlineData("custom", "https://llm.example.com/v1", " My agent ", "My agent")]
        [InlineData("custom", "http://localhost:8000/v1", "", "localhost:8000")]
        [InlineData("custom", "https://llm.example.com/v1", null, "llm.example.com")]
        [InlineData("custom", "", null, "Custom")]
        [InlineData("Kimi (Moonshot)", null, "My agent", "Kimi (Moonshot)")]
        [InlineData("", "", null, "")]
        public void ServiceName_is_what_a_person_calls_the_service(string provider, string? endpoint, string? agentName, string expected)
        {
            Assert.Equal(expected, AiProviderTemplates.ServiceName(provider, endpoint, agentName));
        }

        [Theory]
        [InlineData("https://api.groq.com/openai/v1", "https://api.groq.com/other", true)]
        [InlineData("https://api.groq.com/openai/v1", "HTTPS://API.GROQ.COM", true)]
        [InlineData("https://api.groq.com/openai/v1", "https://openrouter.ai/api/v1", false)]
        [InlineData("http://localhost:8000/v1", "http://localhost:8001/v1", false)]
        [InlineData("", "", true)]
        [InlineData("", "https://api.groq.com", false)]
        public void SameServer_compares_scheme_host_and_port(string a, string b, bool expected)
        {
            Assert.Equal(expected, AiProviderTemplates.SameServer(a, b));
        }

        [Theory]
        [InlineData("localhost", true)]
        [InlineData("127.0.0.1", true)]
        [InlineData("[::1]", true)]
        [InlineData("10.0.0.5", false)]
        [InlineData("api.groq.com", false)]
        [InlineData("", false)]
        public void IsLoopbackHost(string host, bool expected)
        {
            Assert.Equal(expected, AiProviderTemplates.IsLoopbackHost(host));
        }
    }
}
