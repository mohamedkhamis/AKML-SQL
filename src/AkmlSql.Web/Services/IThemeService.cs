using System;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M2 task T034. Reads OS <c>prefers-color-scheme</c> and a user
/// override from IndexedDB (<c>ThemePreference</c> per data-model.md E10), then drives the
/// theme via an <see cref="IThemeApplier"/> abstraction. The production applier
/// (<see cref="JsThemeApplier"/>) calls into <c>akml-theme.js</c>, which swaps the
/// <c>&lt;link&gt;</c> tag's <c>href</c> and listens for OS-theme changes.
/// </summary>
public interface IThemeService
{
    /// <summary>The current mode (resolved -- "system" surfaces as the OS preference).</summary>
    ThemeMode Current { get; }

    /// <summary>Raised whenever <see cref="Current"/> changes.</summary>
    event Action? Changed;

    /// <summary>Initial mount: pull the stored override and apply.</summary>
    Task InitializeAsync();

    /// <summary>Update the user override; persists to IndexedDB and re-applies.</summary>
    Task SetAsync(ThemeMode mode);

    /// <summary>
    /// Spec 041 (R47, R54): Restore defaults — delete the stored override (also when it already says System),
    /// forget the boot mirror the first paint reads, and follow the system again.
    /// </summary>
    Task ResetAsync();
}

public enum ThemeMode { System, Light, Dark, HighContrast }

/// <summary>
/// Strategy used by <see cref="ThemeService"/> to drive the browser's effective theme.
/// Implementations: <see cref="JsThemeApplier"/> (production, JS interop) and an in-memory
/// no-op used by tests.
/// </summary>
public interface IThemeApplier
{
    /// <summary>Apply <paramref name="mode"/> and remember it for the next first paint (the boot mirror).</summary>
    Task ApplyAsync(ThemeMode mode);

    /// <summary>The mode in the boot mirror: the one this browser showed last. Null when there is none.</summary>
    Task<ThemeMode?> RememberedAsync() => Task.FromResult<ThemeMode?>(null);

    /// <summary>Spec 041 (R54): forget the boot mirror, so the next first paint follows the system.</summary>
    Task ForgetAsync();
}

internal sealed class JsThemeApplier : IThemeApplier
{
    private readonly IJSRuntime _js;
    private readonly Lazy<Task<IJSObjectReference>> _moduleLoader;

    public JsThemeApplier(IJSRuntime js)
    {
        _js = js ?? throw new ArgumentNullException(nameof(js));
        _moduleLoader = new Lazy<Task<IJSObjectReference>>(() =>
            _js.InvokeAsync<IJSObjectReference>("import", "./js/akml-theme.js").AsTask());
    }

    public async Task ApplyAsync(ThemeMode mode)
    {
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        await mod.InvokeVoidAsync("apply", ToToken(mode), true).ConfigureAwait(false);
    }

    public async Task<ThemeMode?> RememberedAsync()
    {
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        var token = await mod.InvokeAsync<string?>("remembered").ConfigureAwait(false);
        foreach (var mode in Enum.GetValues<ThemeMode>())
            if (ToToken(mode) == token) return mode;
        return null;
    }

    public async Task ForgetAsync()
    {
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        await mod.InvokeVoidAsync("forget").ConfigureAwait(false);
    }

    internal static string ToToken(ThemeMode mode) => mode switch
    {
        ThemeMode.Light => "light",
        ThemeMode.Dark => "dark",
        ThemeMode.HighContrast => "high-contrast",
        _ => "system",
    };
}

internal sealed class ThemeService : IThemeService
{
    private const string PreferenceKey = "current";
    private readonly IIndexedDbAdapter _store;
    private readonly IThemeApplier _applier;
    private readonly IBrowserUserData? _userData;

    public ThemeService(IIndexedDbAdapter store, IThemeApplier applier, IBrowserUserData? userData = null)
    {
        _userData = userData;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _applier = applier ?? throw new ArgumentNullException(nameof(applier));
    }

    public ThemeMode Current { get; private set; } = ThemeMode.System;
    public event Action? Changed;

    // Cached so multiple callers (MainLayout + Settings page + Editor page) all share
    // one IndexedDB read. The first caller wins; subsequent awaits resolve immediately
    // once the initial read completes. Critical for the Settings page binding race --
    // it must await the same Task before reading Current.
    private Task? _initTask;

    public Task InitializeAsync() => _initTask ??= InitializeCoreAsync();

    private async Task InitializeCoreAsync()
    {
        var stored = await _store.GetAsync(StoreNames.ThemePreference, PreferenceKey).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(stored))
        {
            try
            {
                var record = JsonSerializer.Deserialize<ThemePreferenceRecord>(stored);
                if (record != null) Current = record.Mode;
            }
            catch (JsonException)
            {
                // Corrupt record -- ignore and stay on System default.
            }
        }
        // UI test 2026-12-29, SI-15: the sign-in page after a sign-out. The person's theme is in their own database, so the
        // page keeps the one it was first painted with; whoever signs in next gets their own.
        if (_userData is { UserDatabase: null, Current: { TeamMode: true, UserId.Length: > 0 } }
            && await _applier.RememberedAsync().ConfigureAwait(false) is { } shown)
            Current = shown;
        await _applier.ApplyAsync(Current).ConfigureAwait(false);
    }

    public async Task SetAsync(ThemeMode mode)
    {
        if (mode == Current) return;
        Current = mode;
        await _store.SetAsync(StoreNames.ThemePreference, PreferenceKey,
            JsonSerializer.Serialize(new ThemePreferenceRecord { Mode = mode })).ConfigureAwait(false);
        await _applier.ApplyAsync(mode).ConfigureAwait(false);
        Changed?.Invoke();
    }

    public async Task ResetAsync()
    {
        // Not through SetAsync: its "unchanged → return" would keep a stored System record.
        await _store.DeleteAsync(StoreNames.ThemePreference, PreferenceKey).ConfigureAwait(false);
        Current = ThemeMode.System;
        await _applier.ApplyAsync(ThemeMode.System).ConfigureAwait(false);
        await _applier.ForgetAsync().ConfigureAwait(false);   // after Apply, which writes the mirror
        Changed?.Invoke();
    }

    private sealed class ThemePreferenceRecord
    {
        public ThemeMode Mode { get; set; }
    }
}
