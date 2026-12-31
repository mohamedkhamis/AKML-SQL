using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Engine.Ai;
using AkmlSql.Engine.Ai.Prompts;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 028 (M6) task T031 (US5). Direct-to-provider inline ghost-text completion. Reuses the
/// shared <see cref="GhostTextPrompt"/> (the engine path is unavailable — keys are
/// browser-side). Caches by prompt+prefix (FR-025), rate-limits requests (FR-027), counts
/// session requests (FR-028), and honours the active privacy mode incl. the fully-local guard
/// (FR-029/FR-004). Ghost text fails <b>silently</b> (returns null) — it must never throw into
/// the editor's typing path.
/// </summary>
public interface IAiGhostTextService
{
    /// <summary>
    /// Return an inline suggestion for the text before the cursor, or null when no suggestion
    /// should be shown (disabled, no/incapable provider, rate-limited, fully-local-violated, or
    /// the provider failed). Cache hits do not consume the rate limit.
    /// </summary>
    Task<string?> CompleteAsync(string precedingText, CancellationToken ct);

    /// <summary>Per-session count of provider requests issued (FR-028 usage counter).</summary>
    int SessionRequestCount { get; }
}

internal sealed class AiGhostTextService : IAiGhostTextService
{
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    private readonly IAiClientFactory _client;
    private readonly IAiPreference _preference;
    private readonly IAiSchemaContextProvider _schema;
    private readonly IAiFeatureSettings _settings;
    private readonly Func<DateTimeOffset> _clock;
    private readonly AiOutboundGate _gate;
    private readonly ITeamAccount? _team;

    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);
    private readonly Queue<DateTimeOffset> _recent = new();

    public AiGhostTextService(
        IAiClientFactory client, IAiPreference preference,
        IAiSchemaContextProvider schema, IAiFeatureSettings settings,
        IAiDialectContext? dialect = null, IPostgresRedactor? redactor = null, ITeamAccount? team = null)
        : this(client, preference, schema, settings, () => DateTimeOffset.UtcNow, dialect, redactor, team)
    {
    }

    internal AiGhostTextService(
        IAiClientFactory client, IAiPreference preference,
        IAiSchemaContextProvider schema, IAiFeatureSettings settings, Func<DateTimeOffset> clock,
        IAiDialectContext? dialect = null, IPostgresRedactor? redactor = null, ITeamAccount? team = null)
    {
        _team = team;
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _preference = preference ?? throw new ArgumentNullException(nameof(preference));
        _schema = schema ?? throw new ArgumentNullException(nameof(schema));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        // Spec 042 (FR-081): ghost text fails silently, so nobody can be asked. A script whose literals cannot be removed is
        // simply not sent; there is no consent dialog on a keystroke.
        _gate = new AiOutboundGate(dialect, redactor, dialogs: null);
    }

    public int SessionRequestCount { get; private set; }

    public async Task<string?> CompleteAsync(string precedingText, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(precedingText)) return null;
        // Spec 048 (FR-025): without ai.use in Team mode there is no ghost text and nothing is sent.
        if (!AiPermission.Allows(_team)) return null;

        var settings = await _settings.GetAsync().ConfigureAwait(false);
        if (!settings.GhostTextEnabled) return await RefuseAsync().ConfigureAwait(false); // opt-in (FR-027)
        var mode = settings.Resolve("ghosttext");

        // Schema is read from the local cache (no provider call), so the cache key is cheap.
        var schemaText = await _schema.GetSchemaTextAsync("ghosttext", precedingText, ct).ConfigureAwait(false);
        // The dialect is part of the key: the same text before the caret must not serve a T-SQL suggestion to a PostgreSQL
        // connection (spec 042).
        var key = _gate.Dialect + "|" + schemaText.GetHashCode().ToString("x") + "|" + precedingText;

        // Cache hit: serve immediately, no provider call, no rate-limit consumption (FR-025).
        if (_cache.TryGetValue(key, out var cached)) return cached;

        // Rate limit (FR-027): at most N requests per rolling 3s window.
        var now = _clock();
        while (_recent.Count > 0 && now - _recent.Peek() > Window) _recent.Dequeue();
        var max = Math.Max(1, settings.GhostTextMaxRequestsPer3s);
        if (_recent.Count >= max) return null;

        var agentId = await _preference.GetActiveAsync().ConfigureAwait(false);
        if (string.IsNullOrEmpty(agentId)) return null;
        var providerId = await _preference.GetActiveProviderAsync().ConfigureAwait(false);
        if (!_client.IsBrowserDirectCapable(providerId)) return null; // OpenAI/Azure: no ghost text

        var runsLocally = await _preference.IsLocalAsync(agentId).ConfigureAwait(false);
        if (mode == AiPrivacyMode.FullyLocal && !runsLocally) return await RefuseAsync().ConfigureAwait(false); // silent FR-004

        // PostgreSQL text bound for a cloud provider has its literals removed first. When that is not possible nothing is sent
        // and nothing is counted (spec 042, FR-081).
        AiOutbound outbound;
        try { outbound = await _gate.PrepareSqlAsync(runsLocally, precedingText, askUser: false, ct).ConfigureAwait(false); }
        catch (Exception) { return null; } // ghost text never surfaces an error into the editor
        if (outbound.Withheld) return null;

        // UI test 2026-12-29, CA-1: another window of the browser may have chosen otherwise since this one read its settings. The
        // stored choice decides before anything leaves; a text built under another privacy mode is dropped, and the next pause in
        // typing makes a new one. The client reads the agent's record itself (deleted, turned off).
        await _settings.ReloadAsync().ConfigureAwait(false);
        var stored = await _settings.GetAsync().ConfigureAwait(false);
        if (!stored.GhostTextEnabled || stored.Resolve("ghosttext") != mode) return null;
        if (await _preference.GetActiveAsync().ConfigureAwait(false) != agentId) return null;

        _recent.Enqueue(now);
        SessionRequestCount++;

        var (system, user) = GhostTextPrompt.Build(schemaText, outbound.Text, _gate.Dialect, _gate.ServerVersion);
        string raw;
        try
        {
            raw = await _client.SendAsync(agentId, new AiChatRequest
            {
                SystemPrompt = system,
                UserPrompt = user,
                MaxTokens = 150,
                Temperature = 0.2,
            }, ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return null; // ghost text never surfaces an error into the editor
        }

        var suggestion = StripFences(outbound.Restore(raw)).TrimEnd();
        if (string.IsNullOrWhiteSpace(suggestion)) return null; // don't cache an empty suggestion
        _cache[key] = suggestion;
        return suggestion;
    }

    /// <summary>
    /// No suggestion, because of a setting. The copy it was read from is forgotten, so that the next pause in typing sees when another
    /// window of the browser allows it again: with ghost text off or only local agents allowed nothing else here would read it again.
    /// </summary>
    private async Task<string?> RefuseAsync()
    {
        await _settings.ReloadAsync().ConfigureAwait(false);
        return null;
    }

    private static string StripFences(string s)
    {
        if (string.IsNullOrEmpty(s) || !s.Contains("```", StringComparison.Ordinal)) return s;
        var kept = s.Replace("\r\n", "\n").Split('\n').Where(l => !l.TrimStart().StartsWith("```", StringComparison.Ordinal));
        return string.Join("\n", kept);
    }
}
