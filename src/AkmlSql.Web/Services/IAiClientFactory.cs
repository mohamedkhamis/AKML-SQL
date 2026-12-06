using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M6 task T128; extended by spec 028 (M6) tasks T005/T014/T020.
/// Creates the per-provider request, enforces the origin allow-list, and talks to the
/// provider's REST endpoint directly from the browser (no AKML host in the path).
///
/// <para>
/// Each provider is described by a wire "profile" — a request-body shape, an auth scheme, and
/// an SSE delta parser. The OpenAI-compatible shape covers OpenAI / Azure / Gemini / Ollama /
/// LM Studio / custom endpoints; Anthropic uses its native Messages contract. Only providers whose
/// APIs permit cross-origin browser calls are reachable (verified by a live fetch test): Anthropic,
/// Gemini, Ollama, LM Studio, and a custom OpenAI-compatible endpoint whose server allows it (every
/// service in <see cref="AkmlSql.Core.Config.AiProviderTemplates"/> does, checked 2026-12-06).
/// OpenAI and Azure are CORS-blocked and are surfaced as not-available-browser-direct
/// (FR-013 / Reconciliation 3).
/// </para>
/// </summary>
public interface IAiClientFactory
{
    /// <summary>
    /// Buffered single-shot chat completion. Returns the model's full text. <paramref name="providerId"/>
    /// names the saved agent to use — its id, which for agents saved before 2026-11 is the provider id.
    /// </summary>
    Task<string> SendAsync(string providerId, AiChatRequest request, CancellationToken ct);

    /// <summary>Streamed chat completion with the saved agent <paramref name="providerId"/>. Yields text deltas as they arrive (typewriter).</summary>
    IAsyncEnumerable<string> StreamAsync(string providerId, AiChatRequest request, CancellationToken ct);

    /// <summary>True iff <paramref name="origin"/> is in the per-provider allow-list.</summary>
    bool IsOriginAllowed(string providerId, string origin);

    /// <summary>True iff the provider's API permits a browser-direct (cross-origin) call.</summary>
    bool IsBrowserDirectCapable(string providerId);
}

public sealed class AiChatRequest
{
    public string SystemPrompt { get; set; } = string.Empty;
    public string UserPrompt { get; set; } = string.Empty;
    public int? MaxTokens { get; set; }
    public double? Temperature { get; set; }

    /// <summary>
    /// Optional multi-turn history -- ordered oldest-first. When present the provider sees:
    /// <c>System -&gt; History[0..n] -&gt; UserPrompt</c>. Empty for single-shot calls.
    /// </summary>
    public AiChatMessage[] History { get; set; } = Array.Empty<AiChatMessage>();
}

public sealed class AiChatMessage
{
    public string Role { get; set; } = "user";   // "user" | "assistant"
    public string Content { get; set; } = string.Empty;
}

/// <summary>
/// 2026-11 master–detail redesign: Settings › AI assistance › Test connection. Sends one short
/// prompt with an agent's values as they are typed — nothing needs saving first — through the
/// same gates as a real call (browser-direct, origin allow-list).
/// </summary>
public interface IAiConnectionTester
{
    /// <param name="config">The agent as it stands in the editor (<see cref="AiProviderConfig.Id"/> may be a saved agent's).</param>
    /// <param name="apiKeyPlain">The key typed in the editor; empty to use the key stored with <see cref="AiProviderConfig.Id"/>.</param>
    Task<AiConnectionTestResult> TestAsync(AiProviderConfig config, string? apiKeyPlain, CancellationToken ct);
}

/// <summary>The outcome of a connection test, in words a user can act on. Never holds the key.</summary>
public sealed record AiConnectionTestResult(bool Success, string Message, int LatencyMs);

/// <summary>
/// Thrown when an AI call would target an origin not on the per-provider allow-list.
/// </summary>
public sealed class UnauthorizedOriginException : Exception
{
    public string ProviderId { get; }
    public string AttemptedOrigin { get; }

    public UnauthorizedOriginException(string providerId, string attemptedOrigin)
        : base($"AI provider '{providerId}' is not allowed to fetch '{attemptedOrigin}'. " +
               "The browser refuses the request before it hits the network.")
    {
        ProviderId = providerId;
        AttemptedOrigin = attemptedOrigin;
    }
}

/// <summary>
/// Thrown when a provider cannot be reached directly from the browser because its API does
/// not return CORS headers (OpenAI, Azure OpenAI). Surfaced as an explanatory notice — never
/// routed through any AKML host or engine relay (PRD §10).
/// </summary>
public sealed class ProviderNotBrowserDirectException : Exception
{
    public string ProviderId { get; }

    public ProviderNotBrowserDirectException(string providerId)
        : base($"'{providerId}' can't be used directly from the browser — its API doesn't permit " +
               "cross-origin browser calls (CORS). Use the desktop edition, or point it at an " +
               "OpenAI-compatible endpoint (e.g. a local proxy).")
    {
        ProviderId = providerId;
    }
}

internal sealed class AiClientFactory : IAiClientFactory, IAiConnectionTester
{
    /// <summary>
    /// Hard-coded origin allow-list. Patterns suffixed with <c>*</c> match by prefix (Azure,
    /// where the subdomain is user-supplied). A custom endpoint is the user's own choice of server,
    /// so it has no list: any https origin, and http on this computer only
    /// (<see cref="AiProviders.IsCustomOriginAllowed"/>).
    /// </summary>
    private static readonly Dictionary<string, string[]> AllowList = new(StringComparer.Ordinal)
    {
        ["openai"]   = new[] { "https://api.openai.com" },
        ["anthropic"] = new[] { "https://api.anthropic.com" },
        ["gemini"]   = new[] { "https://generativelanguage.googleapis.com" },
        ["azure"]    = new[] { "https://*.openai.azure.com" },
        ["ollama"]   = new[] { "http://localhost:11434", "http://127.0.0.1:11434" },
        ["lmstudio"] = new[] { "http://localhost:1234", "http://127.0.0.1:1234" },
    };

    /// <summary>
    /// Providers whose APIs permit a browser-direct (cross-origin) call — verified by a live
    /// cross-origin fetch test (research Decision 3). OpenAI and Azure are deliberately absent:
    /// they send no <c>Access-Control-Allow-Origin</c>, so a browser fetch can never reach them.
    /// </summary>
    private static readonly HashSet<string> BrowserDirect = new(StringComparer.Ordinal)
    {
        "anthropic", "gemini", "ollama", "lmstudio", AiProviders.Custom,
    };

    private readonly IAiKeyVault _vault;
    private readonly HttpClient _http;
    private readonly IDiagnosticsRingBuffer _diagnostics;
    private readonly ITeamAccount? _team;

    /// <param name="team">Spec 048 (FR-025): in Team mode a user without ai.use sends nothing to any provider; every call is
    /// refused here (<see cref="AiNotPermittedException"/>), whatever asked for it.</param>
    public AiClientFactory(IAiKeyVault vault, HttpClient http, IDiagnosticsRingBuffer diagnostics, ITeamAccount? team = null)
    {
        _team = team;
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _http = http ?? throw new ArgumentNullException(nameof(http));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
    }

    public bool IsBrowserDirectCapable(string providerId) => BrowserDirect.Contains(providerId);

    public bool IsOriginAllowed(string providerId, string origin)
    {
        if (providerId == AiProviders.Custom) return AiProviders.IsCustomOriginAllowed(origin);
        if (!AllowList.TryGetValue(providerId, out var allowed)) return false;
        foreach (var pattern in allowed)
        {
            if (pattern.Contains("*", StringComparison.Ordinal))
            {
                var prefix = pattern.Substring(0, pattern.IndexOf('*'));
                var suffix = pattern.Substring(pattern.IndexOf('*') + 1);
                if (origin.StartsWith(prefix, StringComparison.Ordinal) &&
                    origin.EndsWith(suffix, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            else if (string.Equals(origin, pattern, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public async Task<string> SendAsync(string providerId, AiChatRequest request, CancellationToken ct)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));

        var (config, endpointUrl) = await GateAsync(providerId).ConfigureAwait(false);
        var provider = config.ProviderId;
        using var req = await BuildRequestAsync(config, endpointUrl, request, stream: false, apiKeyPlain: null).ConfigureAwait(false);

        var response = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var respBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw ProviderFailure(provider, config.Endpoint, response, respBody);
        }

        return IsAnthropic(provider) ? AnthropicWire.ExtractText(respBody) : OpenAiWire.ExtractText(respBody);
    }

    public async IAsyncEnumerable<string> StreamAsync(
        string providerId, AiChatRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));

        var (config, endpointUrl) = await GateAsync(providerId).ConfigureAwait(false);
        var provider = config.ProviderId;
        using var req = await BuildRequestAsync(config, endpointUrl, request, stream: true, apiKeyPlain: null).ConfigureAwait(false);

        // ResponseHeadersRead is load-bearing: it lets SendAsync return before the body
        // completes so we can read the stream incrementally. On net10 browser response
        // streaming is on by default (no SetBrowserResponseStreamingEnabled call needed).
        using var response = await _http
            .SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw ProviderFailure(provider, config.Endpoint, response, errBody);
        }

        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new System.IO.StreamReader(stream);

        var tokens = IsAnthropic(provider)
            ? AnthropicWire.ParseSse(reader, ct)
            : OpenAiWire.ParseSse(reader, ct);

        await foreach (var token in tokens.ConfigureAwait(false))
        {
            yield return token;
        }
    }

    /// <summary>
    /// Review WEB-21: an HTTP failure as a message a user can act on — status and the provider's short error code — and never
    /// the body, which can echo the prompt, the schema or a key (it used to be appended to the exception message, shown in
    /// the chat and persisted with the diagnostics).
    /// </summary>
    /// <param name="endpoint">The agent's endpoint: a custom one of a known service names that service ("Groq rejected the API key").</param>
    private HttpRequestException ProviderFailure(string providerId, string? endpoint, HttpResponseMessage response, string? body)
    {
        var code = AiErrorText.ExtractCode(body);
        var service = AkmlSql.Core.Config.AiProviderTemplates.Label(providerId, endpoint, AkmlSql.Core.Config.AiProviderIds.DisplayName(providerId));
        var message = AiErrorText.ForStatus(providerId, response.StatusCode, code, service);
        _diagnostics.Log(DiagnosticLevel.Warn, "ai", message);
        return new HttpRequestException(message, inner: null, statusCode: response.StatusCode);
    }

    /// <summary>
    /// Browser-direct + origin gating shared by both call paths. <paramref name="agentId"/> names
    /// the saved agent; its provider decides the gates. An id that names no agent is read as a
    /// provider id, so a provider that is never browser-direct is refused as such either way.
    /// </summary>
    private async Task<(AiProviderConfig Config, string EndpointUrl)> GateAsync(string agentId)
    {
        AiPermission.Demand(_team);
        var config = await _vault.GetConfigAsync(agentId).ConfigureAwait(false);
        var providerId = config?.ProviderId ?? agentId;
        if (!IsBrowserDirectCapable(providerId))
        {
            _diagnostics.Log(DiagnosticLevel.Error, "ai",
                $"Refused AI call: '{providerId}' is not reachable browser-direct (CORS).");
            throw new ProviderNotBrowserDirectException(providerId);
        }

        if (config == null)
            throw new InvalidOperationException($"No AI agent stored as '{agentId}'.");

        return (config, GateEndpoint(config));
    }

    /// <summary>The origin allow-list, for a saved agent or one being tested.</summary>
    private string GateEndpoint(AiProviderConfig config)
    {
        var endpointUrl = ResolveEndpoint(config);
        var origin = ExtractOrigin(endpointUrl);
        if (!IsOriginAllowed(config.ProviderId, origin))
        {
            _diagnostics.Log(DiagnosticLevel.Error, "ai",
                $"Refused AI call: '{config.ProviderId}' attempted '{origin}', not on allow-list.");
            throw new UnauthorizedOriginException(config.ProviderId, origin);
        }
        return endpointUrl;
    }

    /// <param name="apiKeyPlain">A key typed for a test; null to use the key stored with the agent.</param>
    private async Task<HttpRequestMessage> BuildRequestAsync(
        AiProviderConfig config, string endpointUrl, AiChatRequest request, bool stream, string? apiKeyPlain)
    {
        var providerId = config.ProviderId;
        var body = IsAnthropic(providerId)
            ? AnthropicWire.BuildBody(config, request, stream)
            : OpenAiWire.BuildBody(config, request, stream);

        var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };

        if (!string.IsNullOrEmpty(apiKeyPlain))
        {
            ApplyAuth(providerId, req, apiKeyPlain);
        }
        else if (config.HasKey && !string.IsNullOrEmpty(config.Id))
        {
            // Local providers (Ollama / LM Studio) typically have no key (HasKey=false); skip auth
            // rather than calling UnwrapForCallAsync (which throws when there is no key).
            using var unwrapped = await _vault.UnwrapForCallAsync(config.Id).ConfigureAwait(false);
            ApplyAuth(providerId, req, unwrapped.Value);
        }

        return req;
    }

    private static void ApplyAuth(string providerId, HttpRequestMessage req, string key)
    {
        if (IsAnthropic(providerId)) AnthropicWire.ApplyAuth(req, key);
        else OpenAiWire.ApplyAuth(req, key);
    }

    /// <summary>
    /// Test connection: one short prompt with the values in the editor, through the same gates.
    /// Every failure becomes a sentence; the key never reaches the message or the diagnostics.
    /// </summary>
    public async Task<AiConnectionTestResult> TestAsync(AiProviderConfig config, string? apiKeyPlain, CancellationToken ct)
    {
        if (config == null) throw new ArgumentNullException(nameof(config));
        if (!AiPermission.Allows(_team)) return new AiConnectionTestResult(false, AiPermission.NotPermittedText, 0);
        var providerId = config.ProviderId ?? string.Empty;
        if (providerId.Length == 0) return new AiConnectionTestResult(false, "Choose a provider first.", 0);
        if (string.IsNullOrWhiteSpace(config.Model)) return new AiConnectionTestResult(false, "Enter a model first.", 0);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        string? endpointUrl = null;
        try
        {
            if (!IsBrowserDirectCapable(providerId)) throw new ProviderNotBrowserDirectException(providerId);
            endpointUrl = GateEndpoint(config);

            // A stored key is used only while it still belongs to this provider (and, for a custom endpoint, its server).
            var stored = string.IsNullOrEmpty(config.Id) ? null : await _vault.GetConfigAsync(config.Id).ConfigureAwait(false);
            var useStored = string.IsNullOrEmpty(apiKeyPlain) && stored is { HasKey: true }
                            && AiProviders.KeyFollows(stored.ProviderId, stored.Endpoint, providerId, config.Endpoint);
            var probe = new AiProviderConfig
            {
                Id = useStored ? config.Id : string.Empty,
                ProviderId = providerId,
                Model = config.Model.Trim(),
                Endpoint = config.Endpoint,
                HasKey = useStored,
            };
            var request = new AiChatRequest
            {
                SystemPrompt = "You are a connection check. Reply with the single word OK.",
                UserPrompt = "OK?",
                MaxTokens = 16,
            };
            using var req = await BuildRequestAsync(probe, endpointUrl, request, stream: false, apiKeyPlain).ConfigureAwait(false);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await _http.SendAsync(req, timeout.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            sw.Stop();
            if (!response.IsSuccessStatusCode)
                return new AiConnectionTestResult(false, ProviderFailure(providerId, config.Endpoint, response, body).Message, 0);

            var latency = (int)Math.Max(1, sw.ElapsedMilliseconds);
            return new AiConnectionTestResult(true,
                $"Connected — {config.Model.Trim()} answered in {latency.ToString(System.Globalization.CultureInfo.InvariantCulture)} ms.", latency);
        }
        catch (ProviderNotBrowserDirectException ex) { return new AiConnectionTestResult(false, ex.Message, 0); }
        catch (UnauthorizedOriginException)
        {
            return new AiConnectionTestResult(false, providerId == AiProviders.Custom
                ? "Use an https:// endpoint. A plain http:// endpoint works only for a server on this computer."
                : "The endpoint is not one this provider may use from the browser. Check the Endpoint.", 0);
        }
        catch (InvalidOperationException ex) { return new AiConnectionTestResult(false, ex.Message, 0); }
        catch (UriFormatException) { return new AiConnectionTestResult(false, "The endpoint is not a valid URL.", 0); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new AiConnectionTestResult(false, "The provider did not answer within 30 seconds.", 0);
        }
        catch (HttpRequestException)
        {
            // A browser fetch that never reached the server: wrong endpoint, the local server is
            // not running, the provider refused the cross-origin call, or this page's own
            // Content-Security-Policy refused it (an AKML SQL Web install older than the provider).
            // The message names the server tried, so a wrong endpoint shows at a glance.
            var where = endpointUrl != null ? AiClientFactory.ExtractOrigin(endpointUrl) : "the provider";
            _diagnostics.Log(DiagnosticLevel.Warn, "ai", $"Test connection to '{providerId}' could not reach {where}.");
            return new AiConnectionTestResult(false,
                $"Could not reach {where}. Check the endpoint and that the service is running (and, for a local server, that it allows this page's origin). " +
                "If the browser's console reports a Content-Security-Policy refusal, update AKML SQL Web: this install does not allow that server yet.", 0);
        }
    }

    private static bool IsAnthropic(string providerId) => string.Equals(providerId, "anthropic", StringComparison.Ordinal);

    private static string ResolveEndpoint(AiProviderConfig config) =>
        AiProviders.ChatCompletionsUrl(config.ProviderId, config.Endpoint);

    internal static string ExtractOrigin(string url)
    {
        var uri = new Uri(url);
        return $"{uri.Scheme}://{uri.Authority}";
    }
}

/// <summary>OpenAI-compatible wire (OpenAI / Azure / Gemini / Ollama / LM Studio / custom endpoints).</summary>
internal static class OpenAiWire
{
    public static object BuildBody(AiProviderConfig config, AiChatRequest request, bool stream)
    {
        var messages = new List<object>(2 + request.History.Length)
        {
            new { role = "system", content = request.SystemPrompt },
        };
        foreach (var m in request.History) messages.Add(new { role = m.Role, content = m.Content });
        messages.Add(new { role = "user", content = request.UserPrompt });

        // Build with a dictionary so unset optional numerics are OMITTED, not serialized as
        // explicit JSON null — Anthropic and several OpenAI-compatible local servers (Ollama,
        // llama.cpp, LM Studio) reject `"temperature":null` / `"max_tokens":null` with a 4xx.
        var body = new Dictionary<string, object?>
        {
            ["model"] = config.Model,
            ["messages"] = messages.ToArray(),
            ["stream"] = stream,
        };
        if (request.MaxTokens.HasValue) body["max_tokens"] = request.MaxTokens.Value;
        if (request.Temperature.HasValue) body["temperature"] = request.Temperature.Value;
        return body;
    }

    public static void ApplyAuth(HttpRequestMessage req, string apiKey)
    {
        if (!string.IsNullOrEmpty(apiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
    }

    public static string ExtractText(string responseBody)
    {
        // { choices: [{ message: { content: "..." } }] }
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            return doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? string.Empty;
        }
        catch (Exception)
        {
            return responseBody;
        }
    }

    /// <summary>
    /// Parse OpenAI SSE: <c>data: {json}</c> lines, <c>delta.content</c> tokens, <c>data: [DONE]</c>. Review WEB-18: the answer
    /// is complete only when the provider says so — <c>[DONE]</c>, or a choice with a <c>finish_reason</c> — so an error event,
    /// a chunk that is not JSON, or a connection that ends first raises <see cref="AiStreamException"/> instead of passing
    /// for a finished answer. The text already yielded stays with the caller.
    /// </summary>
    public static async IAsyncEnumerable<string> ParseSse(
        System.IO.StreamReader reader, [EnumeratorCancellation] CancellationToken ct)
    {
        string? line;
        var finished = false;
        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) != null)
        {
            if (line.Length == 0 || !line.StartsWith("data:", StringComparison.Ordinal)) continue;
            var data = line.Substring(5).Trim();
            if (data.Length == 0) continue;   // a keep-alive
            if (data == "[DONE]") yield break;

            string? token = null;
            string? errorCode = null;
            var isError = false;
            try
            {
                using var doc = JsonDocument.Parse(data);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out _))
                {
                    isError = true;
                    errorCode = AiErrorText.ExtractCode(data);
                }
                else if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
                {
                    var choice = choices[0];
                    if (choice.TryGetProperty("delta", out var delta)
                        && delta.TryGetProperty("content", out var content)
                        && content.ValueKind == JsonValueKind.String)
                    {
                        token = content.GetString();
                    }
                    if (choice.TryGetProperty("finish_reason", out var reason) && reason.ValueKind == JsonValueKind.String)
                        finished = true;
                }
            }
            catch (JsonException)
            {
                throw new AiStreamException(AiStreamFailure.Malformed);
            }

            if (isError) throw new AiStreamException(AiStreamFailure.ProviderError, errorCode);
            if (!string.IsNullOrEmpty(token)) yield return token!;
        }
        if (!finished) throw new AiStreamException(AiStreamFailure.Truncated);
    }
}

/// <summary>Anthropic native Messages wire (browser-direct via the dangerous-direct header).</summary>
internal static class AnthropicWire
{
    public static object BuildBody(AiProviderConfig config, AiChatRequest request, bool stream)
    {
        var messages = new List<object>(1 + request.History.Length);
        foreach (var m in request.History) messages.Add(new { role = m.Role, content = m.Content });
        messages.Add(new { role = "user", content = request.UserPrompt });

        // Dictionary so a null temperature is omitted (Anthropic rejects explicit null). system is
        // top-level; max_tokens is required.
        var body = new Dictionary<string, object?>
        {
            ["model"] = config.Model,
            ["system"] = request.SystemPrompt,
            ["messages"] = messages.ToArray(),
            ["max_tokens"] = request.MaxTokens ?? 4096,
            ["stream"] = stream,
        };
        if (request.Temperature.HasValue) body["temperature"] = request.Temperature.Value;
        return body;
    }

    public static void ApplyAuth(HttpRequestMessage req, string apiKey)
    {
        req.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        req.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
        // Opt in to browser-direct CORS (the official mechanism).
        req.Headers.TryAddWithoutValidation("anthropic-dangerous-direct-browser-access", "true");
    }

    public static string ExtractText(string responseBody)
    {
        // { content: [ { type: "text", text: "..." }, ... ] }
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
            {
                var sb = new StringBuilder();
                foreach (var block in content.EnumerateArray())
                {
                    if (block.TryGetProperty("type", out var t) && t.GetString() == "text"
                        && block.TryGetProperty("text", out var txt))
                    {
                        sb.Append(txt.GetString());
                    }
                }
                return sb.ToString();
            }
        }
        catch (Exception) { }
        return responseBody;
    }

    /// <summary>
    /// Parse Anthropic SSE: <c>content_block_delta</c>/<c>text_delta</c> tokens; stop on <c>message_stop</c>. Review WEB-18: an
    /// <c>error</c> event (overloaded, rate limit…), data that is not JSON, or a stream that ends without <c>message_stop</c>
    /// raises <see cref="AiStreamException"/>; <c>ping</c> and the other bookkeeping events are skipped as before.
    /// </summary>
    public static async IAsyncEnumerable<string> ParseSse(
        System.IO.StreamReader reader, [EnumeratorCancellation] CancellationToken ct)
    {
        string? line;
        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) != null)
        {
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue; // ignore the "event:" lines
            var data = line.Substring(5).Trim();
            if (data.Length == 0) continue;

            string? token = null;
            var stop = false;
            var isError = false;
            try
            {
                using var doc = JsonDocument.Parse(data);
                var type = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
                if (type == "message_stop")
                {
                    stop = true;
                }
                else if (type == "error")
                {
                    isError = true;
                }
                else if (type == "content_block_delta"
                    && doc.RootElement.TryGetProperty("delta", out var delta)
                    && delta.TryGetProperty("type", out var dt) && dt.GetString() == "text_delta"
                    && delta.TryGetProperty("text", out var txt))
                {
                    token = txt.GetString();
                }
            }
            catch (JsonException)
            {
                throw new AiStreamException(AiStreamFailure.Malformed);
            }

            if (isError) throw new AiStreamException(AiStreamFailure.ProviderError, AiErrorText.ExtractCode(data));
            if (stop) yield break;
            if (!string.IsNullOrEmpty(token)) yield return token!;
        }
        throw new AiStreamException(AiStreamFailure.Truncated);
    }
}
