using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 041 (research R53, FR-053) — the editor options of Settings › Editor: font size, word wrap and tab size.
/// Kept as key <c>editorSettings</c> in the <c>analysisSettings</c> object store (beside <c>current</c> and
/// <c>executionSettings</c>), so no IndexedDB version bump is needed. The editor applies them on create and on
/// <see cref="Changed"/>.
/// </summary>
public interface IEditorSettingsStore
{
    /// <summary>The current settings, already within their limits. Cached after the first read.</summary>
    Task<EditorSettings> GetAsync();

    /// <summary>Save (clamped to the limits) and raise <see cref="Changed"/>.</summary>
    Task SetAsync(EditorSettings settings);

    /// <summary>
    /// UI test 2026-12-29, CA-2: changes one setting in what is stored now. The windows of a browser share the record: saving the copy
    /// this window read earlier would take back what another one changed since.
    /// </summary>
    async Task UpdateAsync(Action<EditorSettings> change)
    {
        await ReloadAsync().ConfigureAwait(false);
        var settings = await GetAsync().ConfigureAwait(false);
        change(settings);
        await SetAsync(settings).ConfigureAwait(false);
    }

    /// <summary>Restore defaults: delete the record (only its own key) and raise <see cref="Changed"/>.</summary>
    Task ResetAsync();

    /// <summary>Forget the cached record, so the next read sees what another tab saved.</summary>
    Task ReloadAsync();

    /// <summary>UI test 2026-12-29, ST-1: raised by <see cref="ReloadAsync"/>. What is read next may be another tab's change.</summary>
    event Action? Reloaded { add { } remove { } }

    event Action? Changed;
}

/// <summary>
/// Spec 043 (research R12, FR-017) — the fonts Settings › Editor offers. A short fixed list, not a free-text name, so the
/// choice can never leave the editor unreadable. <see cref="Default"/> is the theme's editor font (Consolas first).
/// </summary>
public enum EditorFontFamily
{
    Default = 0,
    CascadiaMono = 1,
    Consolas = 2,
    SystemMonospace = 3,
}

/// <summary>The editor options. Font size 9–32 px, tab size 1–8, a font from <see cref="EditorFontFamily"/>.</summary>
public sealed class EditorSettings
{
    public const int MinFontSize = 9;
    public const int MaxFontSize = 32;
    public const int MinTabSize = 1;
    public const int MaxTabSize = 8;

    public int FontSize { get; set; } = 13;
    public bool WordWrap { get; set; }
    public int TabSize { get; set; } = 4;

    /// <summary>Spec 043: the editor font; a record saved before the setting existed reads <see cref="EditorFontFamily.Default"/>.</summary>
    public EditorFontFamily FontFamily { get; set; }

    /// <summary>A copy within the limits (an unknown font number reads as the default font).</summary>
    public EditorSettings Clamped() => new()
    {
        FontSize = Math.Clamp(FontSize, MinFontSize, MaxFontSize),
        WordWrap = WordWrap,
        TabSize = Math.Clamp(TabSize, MinTabSize, MaxTabSize),
        FontFamily = Enum.IsDefined(FontFamily) ? FontFamily : EditorFontFamily.Default,
    };

    /// <summary>The name akml-editor.js knows the font by (<c>editorFontStack</c>).</summary>
    public static string FontName(EditorFontFamily font) => font switch
    {
        EditorFontFamily.CascadiaMono => "cascadia-mono",
        EditorFontFamily.Consolas => "consolas",
        EditorFontFamily.SystemMonospace => "system-monospace",
        _ => "default",
    };

    /// <summary>What Settings › Editor shows for each font.</summary>
    public static string FontLabel(EditorFontFamily font) => font switch
    {
        EditorFontFamily.CascadiaMono => "Cascadia Mono",
        EditorFontFamily.Consolas => "Consolas",
        EditorFontFamily.SystemMonospace => "System monospace",
        _ => "Default (Consolas, then Cascadia Mono)",
    };
}

internal sealed class EditorSettingsStore : IEditorSettingsStore
{
    private const string Key = "editorSettings";
    private readonly IIndexedDbAdapter _store;
    private EditorSettings? _cached;
    private readonly SemaphoreSlim _updating = new(1, 1);   // two quick changes in this window: the second one reads what the first stored

    public EditorSettingsStore(IIndexedDbAdapter store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        Settings.SettingsStorage.SetDefaults(store, StoreNames.AnalysisSettings, Key, JsonSerializer.Serialize(new EditorSettings()));
    }

    public event Action? Changed;
    public event Action? Reloaded;

    public async Task<EditorSettings> GetAsync()
    {
        if (_cached != null) return _cached;
        var stored = await ReadAsync().ConfigureAwait(false);
        return _cached ??= stored;   // saved while the record was read: that one is newer
    }

    private async Task<EditorSettings> ReadAsync()
    {
        var raw = await _store.GetAsync(StoreNames.AnalysisSettings, Key).ConfigureAwait(false);
        EditorSettings? read = null;
        if (!string.IsNullOrEmpty(raw))
        {
            try { read = JsonSerializer.Deserialize<EditorSettings>(raw); }
            catch (JsonException) { /* defaults */ }
        }
        return (read ?? new EditorSettings()).Clamped();
    }

    public async Task UpdateAsync(Action<EditorSettings> change)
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

    public async Task SetAsync(EditorSettings settings)
    {
        if (settings == null) throw new ArgumentNullException(nameof(settings));
        _cached = settings.Clamped();
        await _store.SetAsync(StoreNames.AnalysisSettings, Key, JsonSerializer.Serialize(_cached)).ConfigureAwait(false);
        Changed?.Invoke();
    }

    public async Task ResetAsync()
    {
        await _store.DeleteAsync(StoreNames.AnalysisSettings, Key).ConfigureAwait(false);
        _cached = new EditorSettings();
        Changed?.Invoke();
    }

    public Task ReloadAsync()
    {
        _cached = null;
        Reloaded?.Invoke();
        return Task.CompletedTask;
    }
}
