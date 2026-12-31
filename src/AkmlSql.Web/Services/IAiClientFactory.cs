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
        : base($"{AiAgentState.Service(providerId, null)} can't be asked at {attemptedOrigin} from the browser, so nothing was sent. " +
               "Check the endpoint in Settings › AI assistance.")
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
        : base($"{AiAgentState.Service(providerId, null)} can't be used directly from the browser — its API doesn't permit " +
               "cross-origin browser calls (CORS). Use the desktop edition, or point it at an " +
               "OpenAI-compatible endpoint (e.g. a local proxy).")
    {
        ProviderId = providerId;
    }
}

/// <summary>
/// UI test 2026-12-29 (AI-14): the agent's service needs an API key and this browser has none (an imported settings file never holds
/// keys). Nothing is sent: the service would only answer that the key is wrong.
/// </summary>
public sealed class AiAgentNeedsKeyException(string agentName)
    : Exception($"{agentName} has no API key in this browser. Enter the key in Settings › AI assistance, or choose another agent.");

/// <summary>
/// No agent is active any more, or the active one was deleted or turned off, in another tab of this browser. Nothing is sent, and asking again
/// changes nothing (UI test 2026-12-29, AI-8).
/// </summary>
public sealed class AiAgentGoneException(string message) : InvalidOperationException(message);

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

        using var response = await FetchAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
        var respBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw ProviderFailure(provider, config.Endpoint, req, response, respBody);
        }

        return (await ReadAnswerAsync(provider, respBody, ct).ConfigureAwait(false)).Text;
    }

    /// <summary>
    /// The answer in a whole reply. A server that always streams sends events here too, as it does in Chat, where they are read (UI test
    /// 2026-12-29, AI-5).
    /// </summary>
    /// <exception cref="AiStreamException">The body is an error, is no answer, or broke off.</exception>
    private static async Task<AiAnswer> ReadAnswerAsync(string provider, string body, CancellationToken ct)
    {
        var anthropic = IsAnthropic(provider);
        if (!AiErrorText.IsEventLine(body.TrimStart())) return anthropic ? AnthropicWire.ReadAnswer(body) : OpenAiWire.ReadAnswer(body);

        using var reader = new System.IO.StreamReader(new System.IO.MemoryStream(Encoding.UTF8.GetBytes(body)));
        var text = new StringBuilder();
        await foreach (var token in (anthropic ? AnthropicWire.ParseSse(reader, ct) : OpenAiWire.ParseSse(reader, ct)).ConfigureAwait(false)) text.Append(token);
        return new AiAnswer(text.ToString(), CutShort: CutShortEvent.IsMatch(body));
    }

    private static readonly System.Text.RegularExpressions.Regex CutShortEvent =
        new("\"(?:finish_reason\"\\s*:\\s*\"length|stop_reason\"\\s*:\\s*\"max_tokens)\"", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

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
        using var response = await FetchAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw ProviderFailure(provider, config.Endpoint, req, response, errBody);
        }

        using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new System.IO.StreamReader(stream);

        var tokens = IsAnthropic(provider)
            ? AnthropicWire.ParseSse(reader, ct)
            : OpenAiWire.ParseSse(reader, ct);

        var hasText = false;
        await foreach (var token in tokens.ConfigureAwait(false))
        {
            hasText |= !string.IsNullOrWhiteSpace(token);
            yield return token;
        }
        // UI test 2026-12-29 (AI-6): a finished answer with nothing in it looked as if nothing had been sent.
        if (!hasText) throw new AiStreamException(AiStreamFailure.Empty);
    }

    /// <summary>
    /// UI test 2026-12-29 (AI-6): HttpClient reports its own time limit as a cancellation, which every caller reads as "the user
    /// stopped it". Only a cancelled <paramref name="ct"/> is that; the limit is a failure to tell the user about.
    /// </summary>
    private async Task<HttpResponseMessage> FetchAsync(HttpRequestMessage req, HttpCompletionOption completion, CancellationToken ct)
    {
        try
        {
            return await _http.SendAsync(req, completion, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AiStreamException(AiStreamFailure.TimedOut, waited: _http.Timeout);
        }
    }

    /// <summary>
    /// Review WEB-21: an HTTP failure as a message a user can act on — status and the provider's short error code — and never
    /// the body, which can echo the prompt, the schema or a key (it used to be appended to the exception message, shown in
    /// the chat and persisted with the diagnostics).
    /// </summary>
    /// <param name="endpoint">The agent's endpoint: a custom one of a known service names that service ("Groq rejected the API key").</param>
    private HttpRequestException ProviderFailure(string providerId, string? endpoint, HttpRequestMessage request, HttpResponseMessage response, string? body)
    {
        var code = AiErrorText.ExtractCode(body);
        var service = AkmlSql.Core.Config.AiProviderTemplates.Label(providerId, endpoint, AkmlSql.Core.Config.AiProviderIds.DisplayName(providerId));
        var keySent = request.Headers.Authorization != null || request.Headers.Contains("x-api-key");
        var message = AiErrorText.ForStatus(providerId, response.StatusCode, code, service, keySent);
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
        if (string.IsNullOrEmpty(agentId)) throw new AiAgentGoneException("No AI agent is active. Choose one in Settings › AI assistance.");
        var config = await _vault.GetConfigAsync(agentId).ConfigureAwait(false);
        var providerId = config?.ProviderId ?? agentId;
        if (!IsBrowserDirectCapable(providerId))
        {
            _diagnostics.Log(DiagnosticLevel.Error, "ai",
                $"Refused AI call: '{providerId}' is not reachable browser-direct (CORS).");
            throw new ProviderNotBrowserDirectException(providerId);
        }

        if (config == null)
            throw new AiAgentGoneException("The active AI agent is no longer in this browser. Choose another one in Settings › AI assistance.");

        // UI test 2026-12-29, CA-1: turned off in another window of the browser. Test connection does not come through here.
        if (!config.Enabled)
            throw new AiAgentGoneException($"{AiAgentState.Name(config)} is turned off. Turn it on in Settings › AI assistance, or choose another agent.");

        if (AiAgentState.NeedsKey(config))
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "ai", $"Refused AI call: the '{providerId}' agent has no API key in this browser.");
            throw new AiAgentNeedsKeyException(AiAgentState.Name(config));
        }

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
                return new AiConnectionTestResult(false, ProviderFailure(providerId, config.Endpoint, req, response, body).Message, 0);

            // UI test 2026-12-29 (AI-5): any page answers 200, so the reply is read the way a real call reads it.
            var answer = await ReadAnswerAsync(providerId, body, timeout.Token).ConfigureAwait(false);
            // The few tokens asked for may all go into a model's reasoning: no text then says nothing about the service.
            if (string.IsNullOrWhiteSpace(answer.Text) && !answer.CutShort) throw new AiStreamException(AiStreamFailure.Empty);

            var latency = (int)Math.Max(1, sw.ElapsedMilliseconds);
            return new AiConnectionTestResult(true,
                $"Connected — {config.Model.Trim()} answered in {latency.ToString(System.Globalization.CultureInfo.InvariantCulture)} ms.", latency);
        }
        catch (AiStreamException ex)
        {
            var where = ExtractOrigin(endpointUrl!);
            _diagnostics.Log(DiagnosticLevel.Warn, "ai", $"Test connection to '{providerId}' got no AI answer from {where}: {ex.Failure} {ex.Code}");
            return new AiConnectionTestResult(false, ex.Failure switch
            {
                AiStreamFailure.Empty => $"{where} sent an empty answer. Try again, or check the model.",
                AiStreamFailure.ProviderError => $"{where} answered with an error{(ex.Code != null ? $" ({ex.Code})" : string.Empty)}. Check the endpoint and the model.",
                AiStreamFailure.Truncated or AiStreamFailure.Malformed => $"{where} started an answer that broke off. Try again, or check the service.",
                _ => $"{where} replied, but not with an AI answer. Check the endpoint"
                     + (providerId == AiProviders.Custom ? ": it is the service's OpenAI-compatible base URL, which often ends in /v1." : "."),
            }, 0);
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

/// <summary>A buffered reply, read in the provider's own shape.</summary>
/// <param name="Text">The answer; empty when it has none.</param>
/// <param name="CutShort">The token limit ended the answer, so a missing text does not mean the model had nothing to say.</param>
internal readonly record struct AiAnswer(string Text, bool CutShort)
{
    /// <summary>
    /// UI test 2026-12-29 (AI-5): what is not an answer is refused. The body used to be returned as the text, so a proxy's login
    /// page passed the connection test and could reach the editor as a suggestion. The body is never quoted (review WEB-21).
    /// </summary>
    /// <param name="shape">Reads the provider's reply object; null when it is something else.</param>
    /// <exception cref="AiStreamException">The body is an error, or not an answer.</exception>
    public static AiAnswer Read(string body, Func<JsonElement, AiAnswer?> shape)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                    throw new AiStreamException(AiStreamFailure.ProviderError, AiErrorText.ExtractCode(body));
                if (shape(root) is { } answer) return answer;
            }
        }
        catch (JsonException) { }
        throw new AiStreamException(AiStreamFailure.NotAnAnswer);
    }

    /// <summary>A content value: plain text, or a list of parts whose text parts are joined.</summary>
    public static string TextOf(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String) return content.GetString()!;
        if (content.ValueKind != JsonValueKind.Array) return string.Empty;
        var sb = new StringBuilder();
        foreach (var part in content.EnumerateArray())
        {
            if (IsText(part, "type", "text") && part.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                sb.Append(text.GetString());
        }
        return sb.ToString();
    }

    /// <summary>True when <paramref name="element"/> is an object whose <paramref name="name"/> is the string <paramref name="value"/>.</summary>
    public static bool IsText(JsonElement element, string name, string value) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var v)
        && v.ValueKind == JsonValueKind.String && v.ValueEquals(value);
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

    public static string ExtractText(string responseBody) => ReadAnswer(responseBody).Text;

    /// <summary>Reads <c>{ choices: [{ message: { content: "..." }, finish_reason }] }</c>.</summary>
    /// <exception cref="AiStreamException">The body is an error, or not a chat completion.</exception>
    public static AiAnswer ReadAnswer(string responseBody) => AiAnswer.Read(responseBody, root =>
    {
        if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
            return null;
        var choice = choices[0];
        var cutShort = AiAnswer.IsText(choice, "finish_reason", "length");
        if (choice.ValueKind != JsonValueKind.Object || !choice.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object)
            return cutShort ? new AiAnswer(string.Empty, true) : null;   // some services leave an empty message out
        return new AiAnswer(message.TryGetProperty("content", out var content) ? AiAnswer.TextOf(content) : string.Empty, cutShort);
    });

    /// <summary>
    /// Parse OpenAI SSE: <c>data: {json}</c> lines, <c>delta.content</c> tokens, <c>data: [DONE]</c>. Review WEB-18: the answer
    /// is complete only when the provider says so — <c>[DONE]</c>, or a choice with a <c>finish_reason</c> — so an error event,
    /// a chunk that is not JSON, or a connection that ends first raises <see cref="AiStreamException"/> instead of passing
    /// for a finished answer. The text already yielded stays with the caller. A server that knows no streaming sends the whole answer
    /// as one JSON object instead: that is an answer too, as Test connection says (UI test 2026-12-29, AI-5).
    /// </summary>
    public static async IAsyncEnumerable<string> ParseSse(
        System.IO.StreamReader reader, [EnumeratorCancellation] CancellationToken ct)
    {
        string? line;
        var finished = false;
        var sawEvent = false;
        var whole = new StringBuilder();
        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) != null)
        {
            sawEvent |= AiErrorText.IsEventLine(line);
            if (!sawEvent && whole.Length < MaxWholeReply) whole.Append(line).Append('\n');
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
                if (root.ValueKind != JsonValueKind.Object) continue;
                if (root.TryGetProperty("error", out var error) && error.ValueKind != JsonValueKind.Null)
                {
                    isError = true;
                    errorCode = AiErrorText.ExtractCode(data);
                }
                else if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array
                         && choices.GetArrayLength() > 0 && choices[0] is { ValueKind: JsonValueKind.Object } choice)
                {
                    if (choice.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object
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
        if (finished) yield break;
        if (sawEvent) throw new AiStreamException(AiStreamFailure.Truncated);
        yield return WholeAnswer(whole.ToString());
    }

    /// <summary>The longest reply without events that is kept to look for an answer in it.</summary>
    private const int MaxWholeReply = 2_000_000;

    private static string WholeAnswer(string body)
    {
        try { return ReadAnswer(body).Text; }
        catch (AiStreamException) { throw new AiStreamException(AiStreamFailure.NotAnAnswer); }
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

    public static string ExtractText(string responseBody) => ReadAnswer(responseBody).Text;

    /// <summary>Reads <c>{ content: [ { type: "text", text: "..." }, ... ], stop_reason }</c>.</summary>
    /// <exception cref="AiStreamException">The body is an error, or not a message.</exception>
    public static AiAnswer ReadAnswer(string responseBody) => AiAnswer.Read(responseBody, root =>
        root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array
            ? new AiAnswer(AiAnswer.TextOf(content), AiAnswer.IsText(root, "stop_reason", "max_tokens"))
            : null);

    /// <summary>
    /// Parse Anthropic SSE: <c>content_block_delta</c>/<c>text_delta</c> tokens; stop on <c>message_stop</c>. Review WEB-18: an
    /// <c>error</c> event (overloaded, rate limit…), data that is not JSON, or a stream that ends without <c>message_stop</c>
    /// raises <see cref="AiStreamException"/>; <c>ping</c> and the other bookkeeping events are skipped as before.
    /// </summary>
    public static async IAsyncEnumerable<string> ParseSse(
        System.IO.StreamReader reader, [EnumeratorCancellation] CancellationToken ct)
    {
        string? line;
        var sawEvent = false;
        while ((line = await reader.ReadLineAsync(ct).ConfigureAwait(false)) != null)
        {
            sawEvent |= AiErrorText.IsEventLine(line);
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
        throw new AiStreamException(sawEvent ? AiStreamFailure.Truncated : AiStreamFailure.NotAnAnswer);
    }
}
