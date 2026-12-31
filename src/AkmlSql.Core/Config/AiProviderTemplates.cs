#nullable enable
using System;
using System.Collections.Generic;

namespace AkmlSql.Core.Config
{
    /// <summary>
    /// A ready-made starting point for an AI agent: a well-known AI service with its endpoint, a
    /// model to start from and the page where its API keys are made. Picking one fills the agent
    /// form in SSMS (Add AI agent) and in the browser (Settings › AI assistance). The agent then
    /// saves the usual provider, endpoint and model, so nothing new is stored and a build without
    /// templates reads the agent unchanged. A service that speaks the OpenAI chat-completions API
    /// (Groq, OpenRouter, DeepSeek…) is saved as the <see cref="AiProviderIds.Custom"/> provider
    /// with its endpoint.
    /// </summary>
    public sealed class AiProviderTemplate
    {
        internal AiProviderTemplate(string id, string name, string group, string providerId, string endpoint,
            string model, string keyUrl, string description)
        {
            Id = id;
            Name = name;
            Group = group;
            ProviderId = providerId;
            Endpoint = endpoint;
            Model = model;
            KeyUrl = keyUrl;
            Description = description;
        }

        /// <summary>Stable lowercase id ("groq").</summary>
        public string Id { get; }

        /// <summary>The service's name as users know it ("Groq"); also the suggested agent name.</summary>
        public string Name { get; }

        /// <summary>One of <see cref="AiProviderTemplates.GroupCloud"/>, <see cref="AiProviderTemplates.GroupCompatible"/>,
        /// <see cref="AiProviderTemplates.GroupLocal"/>, <see cref="AiProviderTemplates.GroupOther"/>.</summary>
        public string Group { get; }

        /// <summary>The canonical provider the agent uses (<see cref="AiProviderIds"/>).</summary>
        public string ProviderId { get; }

        /// <summary>
        /// The service's base URL: the OpenAI-compatible base for the cloud services
        /// ("https://api.groq.com/openai/v1"), the server's own address for Ollama and LM Studio.
        /// Empty when the user supplies it (Azure, Custom) or the provider has none (Anthropic).
        /// </summary>
        public string Endpoint { get; }

        /// <summary>A model to start from; empty when it depends on the user (Azure deployments, local servers).</summary>
        public string Model { get; }

        /// <summary>Where the user creates an API key; empty for a service that needs none.</summary>
        public string KeyUrl { get; }

        /// <summary>One line about the service, for tooltips.</summary>
        public string Description { get; }

        /// <summary>True when requests are refused without an API key.</summary>
        public bool NeedsKey => KeyUrl.Length > 0;

        /// <summary>True for a server on the user's own computer.</summary>
        public bool IsLocal => Group == AiProviderTemplates.GroupLocal;

        /// <summary>
        /// The provider and endpoint to save for this template in an edition that supports
        /// <paramref name="supportsProvider"/>. A first-party cloud provider keeps its standard
        /// endpoint (the box stays empty); a provider the edition lacks (Kimi in the browser)
        /// becomes <see cref="AiProviderIds.Custom"/> on the template's OpenAI-compatible base.
        /// </summary>
        public (string ProviderId, string Endpoint) Resolve(Func<string, bool> supportsProvider)
        {
            if (supportsProvider == null) throw new ArgumentNullException(nameof(supportsProvider));
            if (supportsProvider(ProviderId))
                return (ProviderId, AiProviderTemplates.UsesStandardEndpoint(ProviderId) ? string.Empty : Endpoint);
            return (AiProviderIds.Custom, Endpoint);
        }

        public override string ToString() => Name;
    }

    /// <summary>The template catalog shared by the SSMS agent dialog and the browser's agent form.</summary>
    public static class AiProviderTemplates
    {
        public const string GroupCloud = "Cloud providers";
        public const string GroupCompatible = "OpenAI-compatible services";
        public const string GroupLocal = "On this computer";
        public const string GroupOther = "Other";

        /// <summary>The templates, grouped, in display order. Every cloud endpoint here accepts calls from a browser (CORS checked 2026-12-06).</summary>
        public static IReadOnlyList<AiProviderTemplate> All { get; } = new[]
        {
            // Cloud providers with their own provider id.
            new AiProviderTemplate("anthropic", "Anthropic (Claude)", GroupCloud, AiProviderIds.Anthropic, "",
                AiModelFamily.DefaultModelFor(AiProviderIds.Anthropic) ?? "", "https://console.anthropic.com/settings/keys",
                "Claude models from Anthropic."),
            new AiProviderTemplate("openai", "OpenAI", GroupCloud, AiProviderIds.OpenAI, "https://api.openai.com/v1",
                AiModelFamily.DefaultModelFor(AiProviderIds.OpenAI) ?? "", "https://platform.openai.com/api-keys",
                "GPT models from OpenAI."),
            new AiProviderTemplate("gemini", "Google Gemini", GroupCloud, AiProviderIds.Gemini,
                "https://generativelanguage.googleapis.com/v1beta/openai",
                AiModelFamily.DefaultModelFor(AiProviderIds.Gemini) ?? "", "https://aistudio.google.com/app/apikey",
                "Gemini models from Google AI Studio."),
            new AiProviderTemplate("azure", "Azure OpenAI", GroupCloud, AiProviderIds.Azure, "",
                "", "https://portal.azure.com",
                "Your own Azure OpenAI resource: its endpoint, a deployment name as the model, and its key."),
            new AiProviderTemplate("kimi", "Kimi (Moonshot)", GroupCloud, AiProviderIds.Kimi, "https://api.moonshot.ai/v1",
                AiModelFamily.DefaultModelFor(AiProviderIds.Kimi) ?? "", "https://platform.moonshot.ai/console/api-keys",
                "Kimi models from Moonshot AI."),

            // Services that speak the OpenAI chat-completions API: saved as Custom with their base URL.
            new AiProviderTemplate("groq", "Groq", GroupCompatible, AiProviderIds.Custom, "https://api.groq.com/openai/v1",
                "llama-3.3-70b-versatile", "https://console.groq.com/keys",
                "Very fast open models (Llama, Qwen, GPT-OSS) with a free tier."),
            new AiProviderTemplate("openrouter", "OpenRouter", GroupCompatible, AiProviderIds.Custom, "https://openrouter.ai/api/v1",
                "openrouter/auto", "https://openrouter.ai/settings/keys",
                "One key for hundreds of models from many providers."),
            new AiProviderTemplate("deepseek", "DeepSeek", GroupCompatible, AiProviderIds.Custom, "https://api.deepseek.com",
                "deepseek-chat", "https://platform.deepseek.com/api_keys",
                "DeepSeek chat and reasoning models."),
            new AiProviderTemplate("mistral", "Mistral AI", GroupCompatible, AiProviderIds.Custom, "https://api.mistral.ai/v1",
                "mistral-large-latest", "https://console.mistral.ai/api-keys",
                "Mistral and Codestral models."),
            new AiProviderTemplate("xai", "xAI (Grok)", GroupCompatible, AiProviderIds.Custom, "https://api.x.ai/v1",
                "grok-4", "https://console.x.ai",
                "Grok models from xAI."),
            new AiProviderTemplate("together", "Together AI", GroupCompatible, AiProviderIds.Custom, "https://api.together.xyz/v1",
                "meta-llama/Llama-3.3-70B-Instruct-Turbo", "https://api.together.ai/settings/api-keys",
                "Hosted open models (Llama, Qwen, DeepSeek)."),
            new AiProviderTemplate("fireworks", "Fireworks AI", GroupCompatible, AiProviderIds.Custom, "https://api.fireworks.ai/inference/v1",
                "accounts/fireworks/models/llama-v3p3-70b-instruct", "https://fireworks.ai/account/api-keys",
                "Hosted open models with fast inference."),
            new AiProviderTemplate("cerebras", "Cerebras", GroupCompatible, AiProviderIds.Custom, "https://api.cerebras.ai/v1",
                "llama-3.3-70b", "https://cloud.cerebras.ai",
                "Very fast inference of open models."),
            new AiProviderTemplate("perplexity", "Perplexity", GroupCompatible, AiProviderIds.Custom, "https://api.perplexity.ai",
                "sonar", "https://www.perplexity.ai/account/api/keys",
                "Sonar models that can search the web."),
            new AiProviderTemplate("qwen", "Qwen (Alibaba Cloud)", GroupCompatible, AiProviderIds.Custom,
                "https://dashscope-intl.aliyuncs.com/compatible-mode/v1",
                "qwen-plus", "https://modelstudio.console.alibabacloud.com",
                "Qwen models from Alibaba Cloud Model Studio."),

            // Servers on the user's computer.
            new AiProviderTemplate("ollama", "Ollama", GroupLocal, AiProviderIds.Ollama, "http://localhost:11434",
                "llama3.1:8b", "",
                "Open models on this computer through Ollama. Nothing leaves the machine."),
            new AiProviderTemplate("lmstudio", "LM Studio", GroupLocal, AiProviderIds.LmStudio, "http://localhost:1234/v1",
                "", "",
                "The model loaded in LM Studio on this computer. Nothing leaves the machine."),
            new AiProviderTemplate("local-openai", "Local server (vLLM, llama.cpp)", GroupLocal, AiProviderIds.Custom, "http://localhost:8000/v1",
                "", "",
                "Any OpenAI-compatible server on this computer, such as vLLM, llama.cpp or LocalAI."),

            // Anything else that speaks the OpenAI API.
            new AiProviderTemplate("custom", "Custom (OpenAI-compatible)", GroupOther, AiProviderIds.Custom, "",
                "", "",
                "Any service with an OpenAI-compatible chat-completions endpoint: enter its base URL and model."),
        };

        /// <summary>The groups in display order.</summary>
        public static IReadOnlyList<string> Groups { get; } = new[] { GroupCloud, GroupCompatible, GroupLocal, GroupOther };

        /// <summary>The template with <paramref name="id"/>, or null.</summary>
        public static AiProviderTemplate? Find(string? id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (var t in All)
            {
                if (string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase)) return t;
            }
            return null;
        }

        /// <summary>
        /// The template a saved agent looks like it came from: by the endpoint's host for a cloud
        /// service ("api.groq.com" is Groq whatever the provider says), else by the provider —
        /// a custom endpoint nobody knows is <c>custom</c>. Null when the provider is empty or unknown.
        /// </summary>
        public static AiProviderTemplate? Match(string? providerId, string? endpoint)
        {
            var host = HostOf(endpoint);
            if (host != null && !IsLoopbackHost(host))
            {
                foreach (var t in All)
                {
                    var templateHost = HostOf(t.Endpoint);
                    if (templateHost != null && !IsLoopbackHost(templateHost)
                        && string.Equals(templateHost, host, StringComparison.OrdinalIgnoreCase))
                    {
                        return t;
                    }
                }
            }

            var provider = AiProviderIds.Normalize(providerId);
            if (provider.Length == 0) return null;
            if (provider == AiProviderIds.Custom) return Find("custom");
            foreach (var t in All)
            {
                if (t.ProviderId == provider) return t;
            }
            return null;
        }

        /// <summary>
        /// The name to show for an agent's provider: for a custom endpoint of a known service, that
        /// service's name ("Groq"); otherwise <paramref name="providerLabel"/> (the edition's own label).
        /// </summary>
        public static string Label(string? providerId, string? endpoint, string providerLabel)
        {
            var provider = AiProviderIds.Normalize(providerId);
            if (provider != AiProviderIds.Custom) return providerLabel;
            var t = Match(provider, endpoint);
            // A custom agent matches the "custom" template unless its host is a known service's.
            return t != null && t.Id != "custom" && !t.IsLocal ? t.Name : providerLabel;
        }

        /// <summary>
        /// What a message calls the service an agent talks to: a known service's or a provider's own
        /// name ("Groq", "Kimi (Moonshot)"); for a custom endpoint nobody knows, the agent's name, else
        /// the server ("localhost:8000") — never the id "custom" (UI test 2026-12-29, SS-8).
        /// </summary>
        public static string ServiceName(string? providerId, string? endpoint, string? agentName = null)
        {
            var provider = AiProviderIds.Normalize(providerId);
            var display = AiProviderIds.DisplayName(provider);
            var label = Label(provider, endpoint, display);
            if (provider != AiProviderIds.Custom || label != display) return label;
            if (!string.IsNullOrWhiteSpace(agentName)) return agentName!.Trim();
            return Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri) && uri.Authority.Length > 0 ? uri.Authority : display;
        }

        /// <summary>The first-party cloud providers whose endpoint box stays empty (their standard endpoint is used).</summary>
        internal static bool UsesStandardEndpoint(string providerId) =>
            providerId == AiProviderIds.Anthropic || providerId == AiProviderIds.OpenAI ||
            providerId == AiProviderIds.Gemini || providerId == AiProviderIds.Kimi;

        /// <summary>
        /// True when two endpoints name the same server (scheme, host and port; case-insensitive).
        /// Two empty endpoints are the same (the provider's standard one); text that is not a URL
        /// compares as typed. A custom endpoint's API key belongs to its server: a key made for
        /// Groq is not kept when the endpoint moves to another host.
        /// </summary>
        public static bool SameServer(string? a, string? b) =>
            string.Equals(ServerOf(a), ServerOf(b), StringComparison.OrdinalIgnoreCase);

        private static string ServerOf(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return string.Empty;
            var text = url!.Trim();
            return Uri.TryCreate(text, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) : text;
        }

        /// <summary>The host of an absolute http(s) URL, or null.</summary>
        public static string? HostOf(string? url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            if (!Uri.TryCreate(url!.Trim(), UriKind.Absolute, out var uri)) return null;
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
            return uri.Host;
        }

        /// <summary>True for localhost and the loopback addresses.</summary>
        public static bool IsLoopbackHost(string? host)
        {
            if (string.IsNullOrEmpty(host)) return false;
            var h = host!.Trim('[', ']');
            if (string.Equals(h, "localhost", StringComparison.OrdinalIgnoreCase)) return true;
            return System.Net.IPAddress.TryParse(h, out var ip) && System.Net.IPAddress.IsLoopback(ip);
        }
    }
}
