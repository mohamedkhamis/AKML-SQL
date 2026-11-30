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
        if (!team.IsTeamOn || team.Account == null || team.Account.MustChangePassword || await userData.GetLegacyImportAsync().ConfigureAwait(false) != null) return null;
        if (_offer != null) return _offer;
        _styles = (await db.ListGlobalAsync(StoreNames.Profiles).ConfigureAwait(false)).Where(p => p.Key != "_active").Where(p => IsStyle(p.Value)).ToArray();
        _snippets = (await db.ListGlobalAsync(StoreNames.Snippets).ConfigureAwait(false)).Where(p => Read<WebSnippet>(p.Value) is { IsBuiltIn: false }).ToArray();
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
                if (profile == null) { skipped++; continue; }
                var document = SqlPromptStyles.ToDocument(profile);
                var existing = await profiles.ListAsync().ConfigureAwait(false);
                var originalName = document.Name; var suffix = 2;
                while (existing.Any(p => string.Equals(p.Name, document.Name, StringComparison.OrdinalIgnoreCase))) document.Name = originalName + " (imported " + suffix++ + ")";
                var saved = await profiles.SaveDocumentAsync(null, document).ConfigureAwait(false);
                if (activeId == item.Key || item.Key == "override:" + activeId) mappedActiveId = saved.Id;
                imported++;
            }
            catch (Exception) { skipped++; }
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
            try { var value = Read<WebSnippet>(item.Value)!; value.Metadata.Id = Guid.NewGuid().ToString("N"); await snippets.SaveAsync(value).ConfigureAwait(false); imported++; }
            catch (Exception) { skipped++; }
        }
        if (_connections.Count > 0) await connections.RefreshAsync().ConfigureAwait(false);
        foreach (var item in _connections)
        {
            if (!team.HasPermission(TeamPermissions.ConnectionsPersonal) || !connections.CanAddPersonal) { skipped++; continue; }
            try
            {
                var value = Read<SavedSqlConnection>(item.Value)!;
                var result = await connections.SavePersonalAsync(PersonalConnectionActions.Add, TeamSavedSqlConnectionStore.ToPersonal(value)).ConfigureAwait(false);
                if (result.Ok) imported++; else skipped++;
            }
            catch (Exception) { skipped++; }
        }
        await sync.PushAsync().ConfigureAwait(false);
        await userData.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.Imported, UserId = team.Account?.UserId, AtUtc = DateTimeOffset.UtcNow }).ConfigureAwait(false);
        _offer = null; return new(imported, skipped);
    }
    public async Task DeclineAsync()
    {
        await userData.SaveLegacyImportAsync(new() { Decision = LegacyImportRecord.Declined, UserId = team.Account?.UserId, AtUtc = DateTimeOffset.UtcNow }).ConfigureAwait(false);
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
