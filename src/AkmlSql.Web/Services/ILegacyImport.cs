using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Formatting.SqlPrompt;
using AkmlSql.Web.Services.Settings;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Services;

public sealed record LegacyImportOffer(int SettingsSections, int Styles, int Snippets, int Connections)
{
    /// <summary>UI test 2026-12-29, SI-2: the names of the query tabs with text that were open before Team mode, in their order.</summary>
    public IReadOnlyList<string> Tabs { get; init; } = Array.Empty<string>();

    /// <summary>SI-2: the AI agents that stay behind. They are only counted: their API keys would go to whoever signs in first here.</summary>
    public int AiAgents { get; init; }

    /// <summary>There is something to import; false when AI agents are all this browser holds.</summary>
    public bool HasItems => SettingsSections + Styles + Snippets + Connections + Tabs.Count > 0;
}

public sealed record LegacyImportResult(int Imported, int Skipped)
{
    /// <summary>Items the account had already, word for word; nothing was added for them.</summary>
    public int AlreadyThere { get; init; }

    /// <summary>What was skipped and why. <see cref="Skipped"/> also counts single settings, which have no name.</summary>
    public IReadOnlyList<LegacyImportSkip> SkippedItems { get; init; } = Array.Empty<LegacyImportSkip>();

    /// <summary>Snippets that arrived under another shortcode, because theirs was taken (SN-2).</summary>
    public IReadOnlyList<LegacyImportRename> Renamed { get; init; } = Array.Empty<LegacyImportRename>();

    /// <summary>Another tab or window answered the question first; nothing was imported from here.</summary>
    public bool AnsweredElsewhere { get; init; }
}

public sealed record LegacyImportSkip(string Kind, string Name, string Reason);
/// <param name="Kind">The kind of server the snippet is for, as <c>WebSnippetMetadata.Kind</c>.</param>
public sealed record LegacyImportRename(string From, string To, int Kind = 0);

/// <summary>What the import says when it is done (UI test 2026-12-29, SI-4, SI-10, SN-2).</summary>
internal static class LegacyImportText
{
    private const int MaxNamed = 5;

    /// <summary>"1 snippet", "2 snippets".</summary>
    internal static string Count(int n, string one, string? many = null) => n + " " + (n == 1 ? one : many ?? one + "s");

    internal static string For(LegacyImportResult result)
    {
        if (result.AnsweredElsewhere) return "This question was already answered in another tab or window, so nothing was imported from here. What was imported there appears here when you reload the page.";
        var parts = new List<string>();
        if (result.Imported > 0 || (result.AlreadyThere == 0 && result.Skipped == 0)) parts.Add($"Imported {Count(result.Imported, "item")}.");
        if (result.AlreadyThere > 0) parts.Add($"{Count(result.AlreadyThere, "item")} {(result.AlreadyThere == 1 ? "was" : "were")} already in your account.");
        if (result.Renamed.Count > 0)
            parts.Add($"{(result.Renamed.Count == 1 ? "A shortcode was" : "Some shortcodes were")} taken, so " +
                Named(result.Renamed, r => $"{Name(r.From)}{KindOf(r, result.Renamed)} is now {Name(r.To)}", ", ") + ".");
        if (result.Skipped > 0)
        {
            var settings = result.Skipped - result.SkippedItems.Count;
            var what = Named(result.SkippedItems, s => (s.Name.Length > 0 ? $"{s.Kind} {Name(s.Name)}" : s.Kind) + $" ({s.Reason.TrimEnd('.', ' ')})", "; ");
            if (settings > 0) what += (what.Length > 0 ? "; " : "") + Count(settings, "setting") + " that cannot be used here";
            parts.Add($"Skipped {Count(result.Skipped, "item")}: {what}. The originals are kept in this browser.");
        }
        return string.Join(" ", parts);
    }

    /// <summary>One shortcode taken for both kinds of server: which of the two this is (WD-2).</summary>
    private static string KindOf(LegacyImportRename rename, IReadOnlyList<LegacyImportRename> all) =>
        !all.Any(r => r.Kind != rename.Kind && string.Equals(r.From, rename.From, StringComparison.OrdinalIgnoreCase)) ? string.Empty
        : rename.Kind == 1 ? " (PostgreSQL)" : " (SQL Server)";

    private static string Named<T>(IReadOnlyList<T> items, Func<T, string> text, string separator) =>
        string.Join(separator, items.Take(MaxNamed).Select(text)) + (items.Count > MaxNamed ? $" and {items.Count - MaxNamed} more" : "");

    /// <summary>A name typed by a person keeps the direction of its own letters (Unicode isolates: a message is plain text).</summary>
    private static string Name(string name) => "\u2068" + (name.Length > 60 ? name[..59] + "…" : name) + "\u2069";
}

public interface ILegacyImport
{
    Task<LegacyImportOffer?> PrepareAsync();

    /// <summary>Copies what was offered. An item the server refuses is skipped; only a lost link or an ended session stops the copy
    /// (<see cref="EngineLinkLostException"/>), which can then be started again and adds nothing twice.</summary>
    Task<LegacyImportResult> ImportAsync();
    Task DeclineAsync();

    /// <summary>
    /// UI test 2026-12-29, SI-4: every open tab asks. Calls <paramref name="answered"/> when this tab is shown again and another one has
    /// the answer, until the result is disposed.
    /// </summary>
    Task<IAsyncDisposable?> WatchAnswerAsync(Func<Task> answered) => Task.FromResult<IAsyncDisposable?>(null);
}

/// <summary>A one-time copy from the global database. The source remains untouched on either decision.</summary>
public sealed class LegacyImport(IIndexedDbAdapter db, IBrowserUserData userData, ITeamAccount team, ISettingsPortability portability,
    IProfileStore profiles, ISnippetStore snippets, ITeamConnections connections, IPreferencesSync sync, IEngineBridge bridge, IQueryTabs queryTabs) : ILegacyImport
{
    private const int MaxShortcodeChars = 160;   // the engine's limit (SnippetLoader)
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private LegacyImportOffer? _offer;
    private IReadOnlyList<KeyValuePair<string,string>> _styles = Array.Empty<KeyValuePair<string,string>>(), _snippets = Array.Empty<KeyValuePair<string,string>>(), _connections = Array.Empty<KeyValuePair<string,string>>();
    private readonly List<string> _settings = new();
    private IReadOnlyList<EditorSessionRecord> _tabs = Array.Empty<EditorSessionRecord>();
    private int _nextTabNumber = 1;
    private bool _linkLost;

    private async Task<bool> IsAnsweredAsync() =>
        team.Account is { } account && await userData.GetLegacyImportAsync().ConfigureAwait(false) is { } decision
        && !decision.IsPendingFor(account.UserId, userData.UserDatabase);

    public Task<IAsyncDisposable?> WatchAnswerAsync(Func<Task> answered) =>
        team.WatchSignInsAsync(async () => { if (await IsAnsweredAsync().ConfigureAwait(false)) await answered().ConfigureAwait(false); });

    public async Task<LegacyImportOffer?> PrepareAsync()
    {
        if (!team.IsTeamOn || team.Account == null || team.Account.MustChangePassword) return null;
        if (await IsAnsweredAsync().ConfigureAwait(false)) return null;
        if (_offer != null) return _offer;
        _styles = (await db.ListGlobalAsync(StoreNames.Profiles).ConfigureAwait(false)).Where(p => p.Key != "_active").Where(p => IsStyle(p.Value)).ToArray();
        _snippets = (await db.ListGlobalAsync(StoreNames.Snippets).ConfigureAwait(false)).Where(p => Read<WebSnippet>(p.Value) is { Metadata: not null, IsBuiltIn: false }).ToArray();
        _connections = (await db.ListGlobalAsync(StoreNames.SavedSqlConnections).ConfigureAwait(false)).Where(p => Read<SavedSqlConnection>(p.Value) != null).ToArray();
        _settings.Clear();
        if ((await db.ListGlobalAsync(StoreNames.ThemePreference).ConfigureAwait(false)).Any(p => p.Key == "current")) _settings.Add("general");
        var analysis = await db.ListGlobalAsync(StoreNames.AnalysisSettings).ConfigureAwait(false);
        if (analysis.Any(p => p.Key == "editorSettings")) _settings.Add("editor");
        if (analysis.Any(p => p.Key == "executionSettings")) _settings.Add("queries");
        if (analysis.Any(p => p.Key == "current")) _settings.Add("codeAnalysis");
        if ((await db.ListGlobalAsync(StoreNames.Profiles).ConfigureAwait(false)).Any(p => p.Key == "_active")) _settings.Add("format");
        await ReadTabsAsync().ConfigureAwait(false);
        var offer = new LegacyImportOffer(_settings.Count, _styles.Count, _snippets.Count, _connections.Count)
        {
            Tabs = _tabs.Select(t => t.DocumentName!).ToArray(),
            AiAgents = (await db.ListGlobalAsync(StoreNames.AiKeys).ConfigureAwait(false)).Count(p => IsAgent(p.Value)),
        };
        return _offer = offer.HasItems || offer.AiAgents > 0 ? offer : null;
    }

    /// <summary>SI-2: the query tabs of before Team mode that hold text, as they were last saved.</summary>
    private async Task ReadTabsAsync()
    {
        var rows = (await db.ListGlobalAsync(StoreNames.EditorTabs).ConfigureAwait(false)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        var set = rows.TryGetValue(EditorSessionStore.SetKey, out var raw) ? Read<EditorTabSetRecord>(raw) : null;
        var tabs = new List<EditorSessionRecord>();
        foreach (var id in (set?.Order ?? new()).Distinct(StringComparer.Ordinal))
        {
            if (!rows.TryGetValue(EditorSessionStore.TabKey(id), out raw) || Read<EditorSessionRecord>(raw) is not { } tab || string.IsNullOrWhiteSpace(tab.DocumentText)) continue;
            tab.TabId = id;
            if (string.IsNullOrWhiteSpace(tab.DocumentName)) tab.DocumentName = EditorDocument.DefaultName(tabs.Count + 1);
            tabs.Add(tab);
        }
        _tabs = tabs;
        _nextTabNumber = set?.NextDefaultNumber ?? 1;
    }

    public async Task<LegacyImportResult> ImportAsync()
    {
        if (await PrepareAsync().ConfigureAwait(false) == null) return new(0, 0) { AnsweredElsewhere = true };
        var claim = new LegacyImportRecord { Decision = LegacyImportRecord.InProgress, UserId = team.Account?.UserId, UserDb = userData.UserDatabase };
        if (claim.UserId == null || claim.UserDb == null || !await userData.SaveLegacyImportAsync(claim).ConfigureAwait(false))
        {
            _offer = null;
            return new(0, 0) { AnsweredElsewhere = true };
        }
        var tally = new Tally();
        _linkLost = false;
        bridge.StateChanged += OnBridgeState;
        try
        {
            // The tabs first: they need no server, and unsaved text is what nobody can get back.
            await ImportTabsAsync(tally).ConfigureAwait(false);
            var activeStyle = await ImportStylesAsync(tally).ConfigureAwait(false);
            // Import styles first so the typed Format section can resolve the migrated active identifier.
            await ImportSettingsAsync(tally, activeStyle).ConfigureAwait(false);
            await ImportSnippetsAsync(tally).ConfigureAwait(false);
            await ImportConnectionsAsync(tally).ConfigureAwait(false);
            await sync.PushAsync().ConfigureAwait(false);
        }
        finally { bridge.StateChanged -= OnBridgeState; }
        claim.Decision = LegacyImportRecord.Imported;
        claim.AtUtc = DateTimeOffset.UtcNow;
        await userData.SaveLegacyImportAsync(claim).ConfigureAwait(false);
        _offer = null; return tally.ToResult();
    }

    private void OnBridgeState(BridgeState state) { if (state != BridgeState.Open) _linkLost = true; }

    /// <summary>
    /// UI test 2026-12-29, SI-4: one item. What the server refuses, or cannot be read, is skipped with its reason and the next
    /// one follows; only a lost link, an ended session (refused on a link that is still open) or this browser's storage failing
    /// stops the import.
    /// </summary>
    private async Task ItemAsync(Tally tally, string kind, string name, Func<Task<string?>> copy)
    {
        if (_linkLost) throw new EngineLinkLostException();
        string? reason;
        try { reason = await copy().ConfigureAwait(false); }
        catch (Exception ex) when (_linkLost || ex is EngineLinkLostException or UnansweredException or OperationCanceledException || ex.Message == TeamAccessTexts.SessionEnded) { throw new EngineLinkLostException(); }
        catch (Exception ex) when (ex is not JSException)
        {
            reason = ex is InvalidOperationException or ArgumentException ? ex.Message : "it could not be read";
        }
        if (reason == null) tally.Imported++;
        else if (reason.Length > 0) tally.Skip(kind, name, reason);
    }

    private async Task ImportTabsAsync(Tally tally)
    {
        if (_tabs.Count == 0) return;
        var records = new List<EditorSessionRecord>();
        foreach (var tab in _tabs)
        {
            // A new document of this account: its own history, no connection, and no link to a saved query of the single user.
            records.Add(new EditorSessionRecord
            {
                TabId = (await ImportIdAsync("tab", tab.TabId + ":" + QueryTabs.TextHash(tab.DocumentText)).ConfigureAwait(false)).Id,
                DocumentText = tab.DocumentText,
                CursorOffset = tab.CursorOffset,
                DocumentName = tab.DocumentName,
                IsModified = tab.IsModified || tab.LibraryQueryId != null,
            });
        }
        await queryTabs.BringInAsync(records, _nextTabNumber).ConfigureAwait(false);
        tally.Imported += records.Count;
    }

    /// <returns>The id the active style of before has now; null when it did not come along.</returns>
    private async Task<string?> ImportStylesAsync(Tally tally)
    {
        var oldActive = (await db.ListGlobalAsync(StoreNames.Profiles).ConfigureAwait(false)).FirstOrDefault(p => p.Key == "_active").Value;
        string? activeId = null;
        if (oldActive != null) { try { activeId = JsonSerializer.Deserialize<string>(oldActive); } catch (JsonException) { activeId = oldActive; } }
        string? mappedActiveId = null;
        var onEngine = profiles.EngineStylesAvailable;
        foreach (var item in _styles)
        {
            using var doc = JsonDocument.Parse(item.Value);
            var profile = doc.RootElement.GetProperty("Profile");
            await ItemAsync(tally, "style", StyleName(doc.RootElement) ?? item.Key, async () =>
            {
                var legacy = profile.Deserialize<FormattingProfile>(Json);
                if (string.IsNullOrWhiteSpace(legacy?.Metadata?.Name)) return "it has no name";
                var document = SqlPromptStyles.ToDocument(legacy);
                var identity = await ImportIdAsync("style", item.Key).ConfigureAwait(false);
                document.Id = identity.Id;
                var existing = await profiles.ListAsync().ConfigureAwait(false);
                if (onEngine && profiles.EngineStylesUnanswered) throw new EngineLinkLostException();
                var originalName = document.Name; var suffix = 2;
                ProfileRecord? saved = null;
                if (!identity.Created || existing.Any(p => string.Equals(p.Name, originalName, StringComparison.OrdinalIgnoreCase)))
                {
                    foreach (var candidate in existing.Where(p => p.Origin != ProfileOrigin.BuiltIn))
                    {
                        var prior = await profiles.GetDocumentAsync(candidate.Id).ConfigureAwait(false)
                            ?? throw new InvalidOperationException("An existing style could not be checked.");
                        if (prior.Id == document.Id) { saved = candidate; break; }
                    }
                }
                while (saved == null && existing.Any(p => string.Equals(p.Name, document.Name, StringComparison.OrdinalIgnoreCase)))
                    document.Name = originalName + " (imported " + suffix++ + ")";
                if (saved == null)
                {
                    try { saved = await profiles.SaveDocumentAsync(null, document).ConfigureAwait(false); }
                    // SI-4: the store lists the styles again to check the name. No answer is no reason to leave the style behind.
                    catch (InvalidOperationException) when (onEngine && profiles.EngineStylesUnanswered) { throw new EngineLinkLostException(); }
                    // Without the link the store keeps a new style in this browser, where it would not follow the account.
                    if (onEngine && saved.Location == ProfileLocation.Browser)
                    {
                        await profiles.DeleteAsync(saved.Id).ConfigureAwait(false);
                        throw new EngineLinkLostException();
                    }
                }
                if (activeId == item.Key || item.Key == "override:" + activeId) mappedActiveId = saved.Id;
                return null;
            }).ConfigureAwait(false);
        }
        // UI test 2026-12-29, RT-22: a style of the engine is not imported, it is there; one that this account does not have is skipped. Read
        // without the engine, the choice was the default style, and that was brought along.
        return mappedActiveId ?? (activeId?.StartsWith(ProfileStore.EnginePrefix, StringComparison.Ordinal) == true ? activeId : null);
    }

    private async Task ImportSettingsAsync(Tally tally, string? activeStyle)
    {
        if (_settings.Count == 0) return;
        await ItemAsync(tally, "settings", string.Empty, async () =>
        {
            var old = new GlobalReader(db);
            var oldPortability = new SettingsPortabilityService(new ISettingsSection[] {
                new GeneralSettingsSection(new ThemeService(old, new NoThemeChange())), new EditorSettingsSection(new EditorSettingsStore(old)),
                new FormatSettingsSection(new ProfileStore(old)), new QueriesSettingsSection(new ExecutionSettingsStore(old)), new CodeAnalysisSettingsSection(new AnalysisSettingsStore(old)) });
            var settings = JsonNode.Parse(await oldPortability.ExportSubsetAsync(DateTimeOffset.UtcNow, _settings).ConfigureAwait(false))!;
            if (activeStyle != null) settings["sections"]!["format"]!["activeStyleId"] = activeStyle;
            var result = await portability.ImportSubsetAsync(settings.ToJsonString(), PreferencesSync.Sections).ConfigureAwait(false);
            tally.Imported += result.SectionsApplied; tally.SkippedSettings += result.Skipped;
            return string.Empty;   // counted by section
        }).ConfigureAwait(false);
    }

    /// <summary>
    /// UI test 2026-12-29, SN-2: nothing of the account is replaced. A shortcode the account uses, or an earlier snippet of this
    /// import, gets a free one (<c>mysel_2</c>); one used for the other kind of server is no clash (WD-2). A snippet the account has word
    /// for word is not added again.
    /// </summary>
    private async Task ImportSnippetsAsync(Tally tally)
    {
        if (_snippets.Count == 0) return;
        List<WebSnippet>? own = null;
        foreach (var item in _snippets)
        {
            var value = Read<WebSnippet>(item.Value)!;
            var shortcode = value.Metadata.Shortcode ?? string.Empty;
            await ItemAsync(tally, "snippet", shortcode.Length > 0 ? shortcode : value.Metadata.Title, async () =>
            {
                if (string.IsNullOrWhiteSpace(shortcode)) return "it has no shortcode";
                if (shortcode.Length > MaxShortcodeChars) return $"its shortcode is longer than {MaxShortcodeChars} characters";
                own ??= (await snippets.ListAsync().ConfigureAwait(false)).Where(s => !s.IsReadOnly).ToList();
                value.Metadata.Id = (await ImportIdAsync("snippet", item.Key).ConfigureAwait(false)).Id;
                if (own.Any(s => s.Metadata.Id == value.Metadata.Id)) return null;   // arrived before the link was lost
                if (own.Any(s => IsSame(s, value))) { tally.AlreadyThere++; return string.Empty; }
                var free = FreeShortcode(shortcode, own.Where(s => s.Metadata.Kind == value.Metadata.Kind).ToList());
                value.Metadata.Shortcode = free;
                await snippets.SaveAsync(value).ConfigureAwait(false);
                own.Add(value);
                if (free != shortcode) tally.Renamed.Add(new(shortcode, free, value.Metadata.Kind));
                return null;
            }).ConfigureAwait(false);
        }
    }

    private static string FreeShortcode(string shortcode, List<WebSnippet> sameKind)
    {
        var candidate = shortcode;
        for (var n = 2; sameKind.Any(s => string.Equals(s.Metadata.Shortcode, candidate, StringComparison.OrdinalIgnoreCase)); n++)
        {
            var suffix = "_" + n;
            candidate = (shortcode.Length + suffix.Length > MaxShortcodeChars ? shortcode[..(MaxShortcodeChars - suffix.Length)] : shortcode) + suffix;
        }
        return candidate;
    }

    /// <summary>The same in everything the server keeps and the person would miss.</summary>
    private static bool IsSame(WebSnippet a, WebSnippet b) =>
        a.Metadata.Kind == b.Metadata.Kind
        && string.Equals(a.Metadata.Shortcode, b.Metadata.Shortcode, StringComparison.OrdinalIgnoreCase)
        && a.Metadata.Title == b.Metadata.Title
        && (a.Metadata.Description ?? string.Empty) == (b.Metadata.Description ?? string.Empty)
        && a.Metadata.SurroundsWith == b.Metadata.SurroundsWith
        && string.Join("\n", a.Body) == string.Join("\n", b.Body)
        && Variables(a).SequenceEqual(Variables(b));

    private static IEnumerable<(string, string, string)> Variables(WebSnippet snippet) =>
        (snippet.Variables ?? Array.Empty<WebSnippetVariable>()).OrderBy(v => v.Name, StringComparer.Ordinal).Select(v => (v.Name, v.Default ?? string.Empty, v.Tooltip ?? string.Empty));

    private async Task ImportConnectionsAsync(Tally tally)
    {
        if (_connections.Count == 0) return;
        if (_linkLost) throw new EngineLinkLostException();
        if (team.HasPermission(TeamPermissions.ConnectionsPersonal) && await connections.RefreshAsync().ConfigureAwait(false) == null)
            throw new EngineLinkLostException();
        foreach (var item in _connections)
        {
            var value = Read<SavedSqlConnection>(item.Value)!;
            await ItemAsync(tally, "connection", string.IsNullOrWhiteSpace(value.Name) ? value.Server : value.Name, async () =>
            {
                if (!team.HasPermission(TeamPermissions.ConnectionsPersonal) || !connections.CanAddPersonal)
                    return "your account cannot add personal connections";
                var dto = TeamSavedSqlConnectionStore.ToPersonal(value);
                dto.Id = (await ImportIdAsync("connection", item.Key).ConfigureAwait(false)).Id;
                var result = await connections.SavePersonalAsync(PersonalConnectionActions.Import, dto).ConfigureAwait(false);
                return result.Ok ? null : result.Problems.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? "the server refused it";
            }).ConfigureAwait(false);
        }
    }

    private sealed class Tally
    {
        public int Imported, AlreadyThere, SkippedSettings;
        public readonly List<LegacyImportRename> Renamed = new();
        private readonly List<LegacyImportSkip> _skipped = new();

        public void Skip(string kind, string name, string reason) => _skipped.Add(new(kind, name, reason));

        public LegacyImportResult ToResult() => new(Imported, _skipped.Count + SkippedSettings)
        {
            AlreadyThere = AlreadyThere,
            SkippedItems = _skipped.Count == 0 ? Array.Empty<LegacyImportSkip>() : _skipped,
            Renamed = Renamed.Count == 0 ? Array.Empty<LegacyImportRename>() : Renamed,
        };
    }

    // Reserve the destination identity before the first server write, including when a reload loses its reply.
    private async Task<(string Id, bool Created)> ImportIdAsync(string kind, string sourceKey)
    {
        var key = $"legacy-import:{kind}:{sourceKey}";
        var id = Guid.NewGuid().ToString("N");
        if (await db.CompareExchangeAsync(StoreNames.AnalysisSettings, key, null, id).ConfigureAwait(false)) return (id, true);
        var reserved = await db.GetAsync(StoreNames.AnalysisSettings, key).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The import identifier could not be read.");
        return (reserved, false);
    }

    public async Task DeclineAsync()
    {
        await userData.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.Declined, UserId = team.Account?.UserId, UserDb = userData.UserDatabase, AtUtc = DateTimeOffset.UtcNow }).ConfigureAwait(false);
        _offer = null;
    }
    private static T? Read<T>(string text) where T : class { try { return JsonSerializer.Deserialize<T>(text, Json); } catch (JsonException) { return null; } }
    private static string? StyleName(JsonElement style) =>
        style.TryGetProperty("Name", out var name) && name.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(name.GetString()) ? name.GetString() : null;
    private static bool IsAgent(string text) { try { using var doc = JsonDocument.Parse(text); return doc.RootElement.ValueKind == JsonValueKind.Object
        && doc.RootElement.TryGetProperty("Config", out var c) && c.ValueKind == JsonValueKind.Object && c.TryGetProperty("ProviderId", out var p) && !string.IsNullOrEmpty(p.GetString()); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return false; } }
    private static bool IsStyle(string text) { try { using var doc = JsonDocument.Parse(text); return doc.RootElement.TryGetProperty("Profile", out var p) && p.ValueKind == JsonValueKind.Object; } catch (JsonException) { return false; } }
    private sealed class NoThemeChange : IThemeApplier
    {
        public Task ApplyAsync(ThemeMode mode) => Task.CompletedTask;
        public Task ForgetAsync() => Task.CompletedTask;
    }
    private sealed class GlobalReader(IIndexedDbAdapter source) : IIndexedDbAdapter
    {
        public async Task<string?> GetAsync(string store, string key) => (await source.ListGlobalAsync(store).ConfigureAwait(false)).FirstOrDefault(p => p.Key == key).Value;
        public Task<IReadOnlyList<KeyValuePair<string,string>>> ListAsync(string store) => source.ListGlobalAsync(store);
        public Task SetAsync(string store, string key, string valueJson) => throw new NotSupportedException();
        public Task DeleteAsync(string store, string key) => throw new NotSupportedException();
        public Task ClearAsync(string store) => throw new NotSupportedException();
    }
}
