using System;
using AkmlSql.Core.Config;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 028 (M6) — shared provider-locality helper. Centralised so the fully-local
/// privacy guard (FR-004/FR-012) is enforced identically everywhere (prompt service,
/// chat panel, settings picker) rather than each surface re-deciding what "local" means.
/// 2026-12: also the provider facts the agent form, the vault and the client share — which
/// providers the browser offers, where a chat request goes, and when a stored key still applies.
/// </summary>
internal static class AiProviders
{
    public const string Custom = "custom";

    /// <summary>True for providers that run on the user's machine and need no cloud egress.</summary>
    public static bool IsLocal(string? providerId) =>
        providerId is "ollama" or "lmstudio";

    /// <summary>
    /// True when an agent's requests stay on this computer: Ollama, LM Studio, or a custom endpoint on a loopback address
    /// (vLLM, llama.cpp). What Settings calls "runs on your machine" is what Fully local allows (UI test 2026-12-29, AI-8).
    /// </summary>
    public static bool RunsLocally(string? providerId, string? endpoint) =>
        IsLocal(providerId)
        || (providerId == Custom && AiProviderTemplates.IsLoopbackHost(AiProviderTemplates.HostOf(endpoint)));

    /// <summary>The provider ids the browser edition offers (Kimi is reached as a custom endpoint here).</summary>
    public static bool IsSupported(string? providerId) =>
        providerId is "openai" or "anthropic" or "gemini" or "azure" or "ollama" or "lmstudio" or Custom;

    /// <summary>
    /// True when a request is refused without an API key: every cloud provider, and a custom
    /// endpoint of a known service (Groq, OpenRouter…). A custom endpoint nobody knows may need none.
    /// </summary>
    public static bool KeyRequired(string? providerId, string? endpoint)
    {
        if (string.IsNullOrEmpty(providerId) || IsLocal(providerId)) return false;
        if (providerId != Custom) return true;
        var template = AiProviderTemplates.Match(providerId, endpoint);
        return template is { NeedsKey: true };
    }

    /// <summary>
    /// Whether a key stored for one provider and endpoint still belongs to another: a key belongs
    /// to its provider, and for a custom endpoint to its server too — a key made for Groq is never
    /// sent to another host because the endpoint was edited or a settings file was imported.
    /// </summary>
    public static bool KeyFollows(string? fromProvider, string? fromEndpoint, string? toProvider, string? toEndpoint)
    {
        if (!string.Equals(fromProvider, toProvider, StringComparison.Ordinal)) return false;
        return toProvider != Custom || AiProviderTemplates.SameServer(fromEndpoint, toEndpoint);
    }

    /// <summary>
    /// The URL a chat request is posted to. An empty endpoint is the provider's standard one. For a
    /// custom endpoint, Ollama and LM Studio the endpoint is a base URL, as the desktop edition and the
    /// OpenAI SDKs read it: "https://api.groq.com/openai/v1" posts to ".../chat/completions", and a bare
    /// "http://localhost:11434" to ".../v1/chat/completions". A URL that already ends in
    /// "/chat/completions" is used as typed. Other providers' endpoints are used as typed.
    /// </summary>
    /// <exception cref="InvalidOperationException">The provider has no standard endpoint and none was given.</exception>
    /// <exception cref="UriFormatException">The endpoint is not a URL.</exception>
    public static string ChatCompletionsUrl(string providerId, string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return providerId switch
            {
                "openai" => "https://api.openai.com/v1/chat/completions",
                "anthropic" => "https://api.anthropic.com/v1/messages",
                "gemini" => "https://generativelanguage.googleapis.com/v1beta/openai/chat/completions",
                "ollama" => "http://localhost:11434/v1/chat/completions",
                "lmstudio" => "http://localhost:1234/v1/chat/completions",
                _ => throw new InvalidOperationException($"Provider '{providerId}' requires an explicit endpoint."),
            };
        }

        var url = endpoint.Trim();
        if (providerId is not (Custom or "ollama" or "lmstudio")) return url;

        var uri = new Uri(url, UriKind.Absolute);
        if (!string.IsNullOrEmpty(uri.Query)) return url;
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) return url;

        var root = url.TrimEnd('/');
        if (path.Length == 0 && (providerId is "ollama" or "lmstudio")) root += "/v1";
        return root + "/chat/completions";
    }

    /// <summary>
    /// The origins a custom endpoint may use from the browser: any https server, and plain http only
    /// on this computer — an API key never crosses the network unencrypted.
    /// </summary>
    public static bool IsCustomOriginAllowed(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == Uri.UriSchemeHttps) return true;
        return uri.Scheme == Uri.UriSchemeHttp && AiProviderTemplates.IsLoopbackHost(uri.Host);
    }
}
