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

namespace AkmlSql.Web.Services;

public sealed record LegacyImportOffer(int SettingsSections, int Styles, int Snippets, int Connections);
public sealed record LegacyImportResult(int Imported, int Skipped);
public interface ILegacyImport
{
    Task<LegacyImportOffer?> PrepareAsync();
    Task<LegacyImportResult> ImportAsync();
    Task DeclineAsync();
}

/// <summary>A one-time copy from the global database. The source remains untouched on either decision.</summary>
public sealed class LegacyImport(IIndexedDbAdapter db, IBrowserUserData userData, ITeamAccount team, ISettingsPortability portability,
    IProfileStore profiles, ISnippetStore snippets, ITeamConnections connections, IPreferencesSync sync) : ILegacyImport
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private LegacyImportOffer? _offer;
    private IReadOnlyList<KeyValuePair<string,string>> _styles = Array.Empty<KeyValuePair<string,string>>(), _snippets = Array.Empty<KeyValuePair<string,string>>(), _connections = Array.Empty<KeyValuePair<string,string>>();
    private readonly List<string> _settings = new();
    public async Task<LegacyImportOffer?> PrepareAsync()
    {
        if (!team.IsTeamOn || team.Account == null || team.Account.MustChangePassword) return null;
        var decision = await userData.GetLegacyImportAsync().ConfigureAwait(false);
        if (decision != null && !decision.IsPendingFor(team.Account.UserId, userData.UserDatabase)) return null;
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
        var offer = new LegacyImportOffer(_settings.Count, _styles.Count, _snippets.Count, _connections.Count);
        return _offer = offer.SettingsSections + offer.Styles + offer.Snippets + offer.Connections == 0 ? null : offer;
    }
    public async Task<LegacyImportResult> ImportAsync()
    {
        if (await PrepareAsync().ConfigureAwait(false) == null) return new(0, 0);
        var claim = new LegacyImportRecord { Decision = LegacyImportRecord.InProgress, UserId = team.Account?.UserId, UserDb = userData.UserDatabase };
        if (claim.UserId == null || claim.UserDb == null || !await userData.SaveLegacyImportAsync(claim).ConfigureAwait(false)) return new(0, 0);
        var imported = 0; var skipped = 0;
        var oldActive = (await db.ListGlobalAsync(StoreNames.Profiles).ConfigureAwait(false)).FirstOrDefault(p => p.Key == "_active").Value;
        string? activeId = null;
        if (oldActive != null) { try { activeId = JsonSerializer.Deserialize<string>(oldActive); } catch (JsonException) { activeId = oldActive; } }
        string? mappedActiveId = null;
        foreach (var item in _styles)
        {
            try
            {
                using var doc = JsonDocument.Parse(item.Value);
                var profile = doc.RootElement.GetProperty("Profile").Deserialize<FormattingProfile>(Json);
                if (string.IsNullOrWhiteSpace(profile?.Metadata?.Name)) { skipped++; continue; }
                var document = SqlPromptStyles.ToDocument(profile);
                var identity = await ImportIdAsync("style", item.Key).ConfigureAwait(false);
                document.Id = identity.Id;
                var existing = await profiles.ListAsync().ConfigureAwait(false);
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
                saved ??= await profiles.SaveDocumentAsync(null, document).ConfigureAwait(false);
                if (activeId == item.Key || item.Key == "override:" + activeId) mappedActiveId = saved.Id;
                imported++;
            }
            catch (JsonException) { skipped++; }
        }
        // Import styles first so the typed Format section can resolve the migrated active identifier.
        if (_settings.Count > 0)
        {
            var old = new GlobalReader(db);
            var oldPortability = new SettingsPortabilityService(new ISettingsSection[] {
                new GeneralSettingsSection(new ThemeService(old, new NoThemeChange())), new EditorSettingsSection(new EditorSettingsStore(old)),
                new FormatSettingsSection(new ProfileStore(old)), new QueriesSettingsSection(new ExecutionSettingsStore(old)), new CodeAnalysisSettingsSection(new AnalysisSettingsStore(old)) });
            var settings = JsonNode.Parse(await oldPortability.ExportSubsetAsync(DateTimeOffset.UtcNow, _settings).ConfigureAwait(false))!;
            if (mappedActiveId != null) settings["sections"]!["format"]!["activeStyleId"] = mappedActiveId;
            var result = await portability.ImportSubsetAsync(settings.ToJsonString(), PreferencesSync.Sections).ConfigureAwait(false);
            imported += result.SectionsApplied; skipped += result.Skipped;
        }
        foreach (var item in _snippets)
        {
            try
            {
                var value = Read<WebSnippet>(item.Value)!;
                if (value.Metadata == null || value.IsReadOnly) { skipped++; continue; }
                value.Metadata.Id = (await ImportIdAsync("snippet", item.Key).ConfigureAwait(false)).Id;
                if (await snippets.GetByIdAsync(value.Metadata.Id).ConfigureAwait(false) == null)
                    await snippets.SaveAsync(value).ConfigureAwait(false);
                imported++;
            }
            catch (JsonException) { skipped++; }
        }
        if (_connections.Count > 0 && team.HasPermission(TeamPermissions.ConnectionsPersonal) &&
            await connections.RefreshAsync().ConfigureAwait(false) == null)
            throw new InvalidOperationException("The AKML server could not be reached.");
        foreach (var item in _connections)
        {
            if (!team.HasPermission(TeamPermissions.ConnectionsPersonal) || !connections.CanAddPersonal) { skipped++; continue; }
            try
            {
                var value = Read<SavedSqlConnection>(item.Value)!;
                var dto = TeamSavedSqlConnectionStore.ToPersonal(value);
                dto.Id = (await ImportIdAsync("connection", item.Key).ConfigureAwait(false)).Id;
                var result = await connections.SavePersonalAsync(PersonalConnectionActions.Import, dto).ConfigureAwait(false);
                if (result.Ok) imported++; else skipped++;
            }
            catch (JsonException) { skipped++; }
        }
        await sync.PushAsync().ConfigureAwait(false);
        claim.Decision = LegacyImportRecord.Imported;
        claim.AtUtc = DateTimeOffset.UtcNow;
        await userData.SaveLegacyImportAsync(claim).ConfigureAwait(false);
        _offer = null; return new(imported, skipped);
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
