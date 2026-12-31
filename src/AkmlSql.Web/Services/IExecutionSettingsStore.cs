using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 030 — Phase 5. Persists the user's execute resource caps (max rows / command timeout) to
/// IndexedDB, mirroring <see cref="IAnalysisSettingsStore"/>'s GetAsync/SetAsync POCO shape. These
/// caps are ADVISORY — the engine re-clamps them to its own ceilings on every execute (locked
/// constraint #6), so a tampered value can never exceed the engine limit.
///
/// <para>Spec 041 (research R52, FR-052): Settings › Queries owns the saved defaults. The toolbar's quick
/// control writes <see cref="SessionOverride"/> only — in memory, for this tab, never saved — and the editor
/// runs with <see cref="GetEffectiveAsync"/>. Saving a default clears the override.</para>
/// </summary>
public interface IExecutionSettingsStore
{
    /// <summary>The saved defaults.</summary>
    Task<ExecutionSettings> GetAsync();

    /// <summary>Save the defaults; clears <see cref="SessionOverride"/>.</summary>
    Task SetAsync(ExecutionSettings settings);

    /// <summary>The toolbar's row limit / timeout for this session; null when it follows the defaults.</summary>
    SessionOverride? SessionOverride { get; set; }

    /// <summary>The saved defaults with <see cref="SessionOverride"/> applied — what an execution uses.</summary>
    Task<ExecutionSettings> GetEffectiveAsync();

    /// <summary>
    /// UI test 2026-12-29, CA-2: changes one setting in what is stored now. The windows of a browser share the record: saving the copy
    /// this window read earlier would take back what another one changed since.
    /// </summary>
    async Task UpdateAsync(Action<ExecutionSettings> change)
    {
        await ReloadAsync().ConfigureAwait(false);
        var settings = await GetAsync().ConfigureAwait(false);
        change(settings);
        await SetAsync(settings).ConfigureAwait(false);
    }

    /// <summary>Restore defaults: delete the saved record (only its own key) and drop the override.</summary>
    Task ResetAsync();

    /// <summary>Forget the cached record, so the next read sees what another tab saved.</summary>
    Task ReloadAsync();

    /// <summary>UI test 2026-12-29, ST-1: raised by <see cref="ReloadAsync"/>. What is read next may be another tab's change.</summary>
    event Action? Reloaded { add { } remove { } }

    event Action? Changed { add { } remove { } }
}

/// <summary>Spec 041 (R52) — the toolbar's quick control: a value per cap, null where it follows the default.</summary>
public sealed class SessionOverride
{
    public int? MaxRows { get; init; }
    public int? CommandTimeoutSeconds { get; init; }
}

/// <summary>User-controlled execute caps (defaults match the engine defaults) and results-grid options.
/// New fields are additive JSON: an older record reads them as their defaults.</summary>
public sealed class ExecutionSettings
{
    public int MaxRows { get; set; } = 1000;
    public int CommandTimeoutSeconds { get; set; } = 30;

    /// <summary>Spec 041 (FR-011) — show each column's declared type as a second header line.</summary>
    public bool ShowColumnTypes { get; set; }

    /// <summary>Spec 041 (FR-009, FR-030, FR-052) — keep line breaks inside values on copy and Save results;
    /// off replaces them with a space, as SSMS does by default.</summary>
    public bool RetainLineBreaksOnCopy { get; set; }
}

internal sealed class ExecutionSettingsStore : IExecutionSettingsStore
{
    public event Action? Changed;
    public event Action? Reloaded;
    // Reuse the existing analysisSettings object-store with a distinct key so no IndexedDB version
    // bump (and its multi-tab "blocked" risk) is needed. The store is a flat key→JSON map.
    private const string Key = "executionSettings";
    private readonly IIndexedDbAdapter _store;
    private ExecutionSettings? _cached;
    private readonly SemaphoreSlim _updating = new(1, 1);   // two quick changes in this window: the second one reads what the first stored

    public ExecutionSettingsStore(IIndexedDbAdapter store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Settings.SettingsStorage.SetDefaults(store, StoreNames.AnalysisSettings, Key, JsonSerializer.Serialize(new ExecutionSettings()));
    }

    public async Task<ExecutionSettings> GetAsync()
    {
        if (_cached != null) return _cached;
        var read = await ReadAsync().ConfigureAwait(false);
        return _cached ??= read;   // saved while the record was read: that one is newer
    }

    private async Task<ExecutionSettings> ReadAsync()
    {
        var raw = await _store.GetAsync(StoreNames.AnalysisSettings, Key).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(raw))
        {
            try
            {
                return JsonSerializer.Deserialize<ExecutionSettings>(raw) ?? new ExecutionSettings();
            }
            catch (JsonException)
            {
                // fall through to defaults.
            }
        }
        return new ExecutionSettings();
    }

    public async Task UpdateAsync(Action<ExecutionSettings> change)
    {
        await _updating.WaitAsync().ConfigureAwait(false);
        try
        {
            var before = _cached;
            var stored = await ReadAsync().ConfigureAwait(false);
            if (ReferenceEquals(_cached, before)) _cached = stored;   // else saved while the record was read: that one is newer
            // Only now, with the record in memory: the synchronization takes what another window changed as known before the change
            // made here is there, and sends that one alone.
            Reloaded?.Invoke();
            var settings = await GetAsync().ConfigureAwait(false);
            change(settings);
            await SetAsync(settings).ConfigureAwait(false);
        }
        finally { _updating.Release(); }
    }

    public async Task SetAsync(ExecutionSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        _cached = settings;
        SessionOverride = null;
        await _store.SetAsync(StoreNames.AnalysisSettings, Key,
            JsonSerializer.Serialize(settings)).ConfigureAwait(false);
        Changed?.Invoke();
    }

    public SessionOverride? SessionOverride { get; set; }

    public async Task<ExecutionSettings> GetEffectiveAsync()
    {
        var saved = await GetAsync().ConfigureAwait(false);
        var o = SessionOverride;
        if (o == null) return saved;
        return new ExecutionSettings
        {
            MaxRows = o.MaxRows ?? saved.MaxRows,
            CommandTimeoutSeconds = o.CommandTimeoutSeconds ?? saved.CommandTimeoutSeconds,
            ShowColumnTypes = saved.ShowColumnTypes,
            RetainLineBreaksOnCopy = saved.RetainLineBreaksOnCopy,
        };
    }

    public async Task ResetAsync()
    {
        // The analysisSettings store is shared (current, executionSettings, editorSettings): delete our key only.
        await _store.DeleteAsync(StoreNames.AnalysisSettings, Key).ConfigureAwait(false);
        _cached = new ExecutionSettings();
        SessionOverride = null;
        Changed?.Invoke();
    }

    public Task ReloadAsync()
    {
        _cached = null;
        Reloaded?.Invoke();
        return Task.CompletedTask;
    }
}
