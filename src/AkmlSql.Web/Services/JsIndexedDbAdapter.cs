using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M2 foundation. Production binding of
/// <see cref="IIndexedDbAdapter"/> backed by the browser's IndexedDB API via the
/// <c>akml-indexeddb.js</c> shim. The shim is loaded once on first use and exposes
/// <c>get / set / delete / list / clear</c> against a single IndexedDB database
/// (<c>AkmlSqlWeb</c>) with one object-store per <see cref="StoreNames"/> entry.
///
/// All operations are thin wrappers over the matching JS export; failures bubble
/// as <see cref="JSException"/>.
/// </summary>
internal sealed class JsIndexedDbAdapter : IIndexedDbAdapter
{
    private readonly IJSRuntime _js;
    private readonly Lazy<Task<IJSObjectReference>> _moduleLoader;

    public JsIndexedDbAdapter(IJSRuntime js)
    {
        _js = js ?? throw new ArgumentNullException(nameof(js));
        _moduleLoader = new Lazy<Task<IJSObjectReference>>(LoadModule);
    }

    private Task<IJSObjectReference> LoadModule() => _js
        .InvokeAsync<IJSObjectReference>("import", "./js/akml-indexeddb.js")
        .AsTask();

    public StorageProblem? Problem { get; private set; }

    public async Task ProbeAsync()
    {
        try
        {
            var module = await _moduleLoader.Value.ConfigureAwait(false);
            Problem = await module.InvokeAsync<StorageProblem?>("probe").ConfigureAwait(false);
        }
        catch (JSException ex)
        {
            // The script did not load: that is not the browser refusing to store data, so the app starts as before.
            Console.Error.WriteLine("[JsIndexedDbAdapter] could not check the browser's storage: " + ex.Message);
        }
    }

    public async Task<string?> GetAsync(string store, string key)
    {
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        return await mod.InvokeAsync<string?>("get", store, key).ConfigureAwait(false);
    }

    public async Task SetAsync(string store, string key, string valueJson)
    {
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        await mod.InvokeVoidAsync("set", store, key, valueJson).ConfigureAwait(false);
    }

    public async Task<bool> CompareExchangeAsync(string store, string key, string? expected, string? replacement)
    {
        var module = await _moduleLoader.Value.ConfigureAwait(false);
        return await module.InvokeAsync<bool>("compareExchange", store, key, expected, replacement).ConfigureAwait(false);
    }

    public async Task<GuardedWrite> SetUnlessChangedAsync(string store, string key, string valueJson, string? baseJson, IReadOnlyList<string> fields)
    {
        var module = await _moduleLoader.Value.ConfigureAwait(false);
        return await module.InvokeAsync<string>("setUnlessChanged", store, key, valueJson, baseJson, fields).ConfigureAwait(false) switch
        {
            "changed" => GuardedWrite.Changed,
            "gone" => GuardedWrite.Gone,
            _ => GuardedWrite.Written,
        };
    }

    public async Task<bool> DeleteUnlessChangedAsync(string store, string key, string? baseJson, IReadOnlyList<string> fields)
    {
        var module = await _moduleLoader.Value.ConfigureAwait(false);
        return await module.InvokeAsync<bool>("deleteUnlessChanged", store, key, baseJson, fields).ConfigureAwait(false);
    }

    public async Task<bool> SetIfSameAsync(string store, string key, string? expected, string valueJson)
    {
        var module = await _moduleLoader.Value.ConfigureAwait(false);
        return await module.InvokeAsync<bool>("setIfSame", store, key, expected, valueJson).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string store, string key)
    {
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        await mod.InvokeVoidAsync("del", store, key).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store)
    {
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        // The JS shim returns an array of { key, value } objects; we deserialise to a
        // KeyValuePair list rather than allocating a wrapper DTO.
        var raw = await mod.InvokeAsync<JsRecord[]>("list", store).ConfigureAwait(false);
        var output = new KeyValuePair<string, string>[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            output[i] = new KeyValuePair<string, string>(raw[i].Key, raw[i].Value);
        }
        return output;
    }

    public async Task ClearAsync(string store)
    {
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        await mod.InvokeVoidAsync("clear", store).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<KeyValuePair<string,string>>> ListGlobalAsync(string store)
    {
        var module = await _moduleLoader.Value.ConfigureAwait(false);
        var rows = await module.InvokeAsync<JsRecord[]>("listGlobal", store).ConfigureAwait(false);
        return rows.Select(r => new KeyValuePair<string,string>(r.Key, r.Value)).ToArray();
    }

    public async Task<bool> AddAsync(string store, string key, string valueJson)
    {
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        return await mod.InvokeAsync<bool>("add", store, key, valueJson).ConfigureAwait(false);
    }

    public string? SelectedUserDatabase { get; private set; }

    public async Task<bool> IsTabSignedOutAsync() =>
        await (await _moduleLoader.Value).InvokeAsync<bool>("isTabSignedOut");

    public async Task SetTabSignedOutAsync(bool signedOut) =>
        await (await _moduleLoader.Value).InvokeVoidAsync("setTabSignedOut", signedOut);

    public async Task MarkTeamModeEndedAsync(TeamModeEnd end) =>
        await (await _moduleLoader.Value).InvokeVoidAsync("markTeamModeEnded", (int)end);

    public async Task<TeamModeEnd> TakeTeamModeEndedAsync() =>
        (TeamModeEnd)await (await _moduleLoader.Value).InvokeAsync<int>("takeTeamModeEnded");

    public async Task AnnounceSignInAsync() =>
        await (await _moduleLoader.Value).InvokeVoidAsync("announceSignIn");

    public async Task<IAsyncDisposable?> WatchSignInsAsync(Func<Task> look)
    {
        var module = await _moduleLoader.Value;
        var watch = new SignInWatch(look);
        await watch.StartAsync(module);
        return watch;
    }

    /// <summary>CD-2: what akml-indexeddb.js <c>watchSignIns</c> calls. Public members: the runtime invokes them.</summary>
    public sealed class SignInWatch : IAsyncDisposable
    {
        private readonly Func<Task> _look;
        private readonly DotNetObjectReference<SignInWatch> _self;
        private IJSObjectReference? _watch;

        internal SignInWatch(Func<Task> look)
        {
            _look = look;
            _self = DotNetObjectReference.Create(this);
        }

        internal async Task StartAsync(IJSObjectReference module) => _watch = await module.InvokeAsync<IJSObjectReference?>("watchSignIns", _self);

        [JSInvokable]
        public Task OnSignInsChangedAsync() => _look();

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_watch != null)
                {
                    await _watch.InvokeVoidAsync("dispose");
                    await _watch.DisposeAsync();
                }
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException) { /* the page is going away */ }
            _self.Dispose();
        }
    }

    public async Task SelectUserDatabaseAsync(string? name)
    {
        if (!string.IsNullOrEmpty(name) && !StoreNames.IsUserDatabaseName(name))
            throw new ArgumentException("Not a user database name.", nameof(name));
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        await mod.InvokeVoidAsync("selectUserDatabase", string.IsNullOrEmpty(name) ? null : name).ConfigureAwait(false);
        SelectedUserDatabase = string.IsNullOrEmpty(name) ? null : name;
    }

    public async Task<bool> DeleteUserDatabaseAsync(string name, string? username = null)
    {
        if (!StoreNames.IsUserDatabaseName(name)) throw new ArgumentException("Not a user database name.", nameof(name));
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        // The script shuts the user stores of this page before it deletes, whatever becomes of the deletion.
        if (SelectedUserDatabase == name) SelectedUserDatabase = null;
        return await mod.InvokeAsync<bool>("deleteUserDatabase", name, username).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<UnremovedData>> UnremovedDataAsync() =>
        await (await _moduleLoader.Value).InvokeAsync<UnremovedData[]?>("unremovedData") ?? Array.Empty<UnremovedData>();

    public async Task<bool> RemoveUnremovedAsync(string name) =>
        await (await _moduleLoader.Value).InvokeAsync<bool>("removeUnremoved", name);

    public async Task<bool> FinishRemovalAsync(string name) =>
        await (await _moduleLoader.Value).InvokeAsync<bool>("finishRemoval", name);

    public async Task KeepUserDatabaseAsync(string name) =>
        await (await _moduleLoader.Value).InvokeVoidAsync("forgetUnremoved", name);

    private sealed class JsRecord
    {
        [System.Text.Json.Serialization.JsonPropertyName("key")] public string Key { get; set; } = string.Empty;
        [System.Text.Json.Serialization.JsonPropertyName("value")] public string Value { get; set; } = string.Empty;
    }
}

/// <summary>
/// Canonical store-name constants. Centralised here so a typo at the call site cannot
/// silently spawn a phantom store.
/// </summary>
public static class StoreNames
{
    public const string Profiles = "profiles";
    public const string AnalysisSettings = "analysisSettings";
    public const string EditorSession = "editorSession";
    public const string Diagnostics = "diagnostics";
    public const string ThemePreference = "themePreference";

    // Reserved for M5 / M6 (not used in M2 but listed here so the JS shim knows about them).
    public const string SchemaEntries = "schemaEntries";
    public const string AiKeys = "aiKeys";

    // Spec 021 M3 -- bridge state.
    public const string Connections = "connections";
    public const string PairingTokens = "pairingTokens";

    // Spec 021 M3/M6 -- non-extractable wrap-key handle.
    public const string KeyMaterial = "keyMaterial";

    // Spec 021 M5 -- snippets persisted browser-side.
    public const string Snippets = "snippets";

    // Spec 028 M6 -- per-feature/global AI privacy modes + ghost-text settings.
    public const string AiFeatureSettings = "aiFeatureSettings";

    // Spec 028 M6 -- persisted AI chat conversations (local-only).
    public const string ChatHistory = "chatHistory";

    // Phase 4 (web connection manager) -- saved SQL-Server connections. The value MUST
    // match the JS STORES string in akml-indexeddb.js exactly. NO password is ever stored.
    public const string SavedSqlConnections = "savedSqlConnections";

    // Spec 041 (R36) -- the editor workspace layout, one record per field (IndexedDB version 4).
    public const string WorkspaceLayout = "workspaceLayout";

    // Spec 043 (R8) -- query tabs: "tab:{id}" per tab and "set" for their order, the active one and the default-name
    // counter (IndexedDB version 5). Never a password: a tab's connection binding holds no secret.
    public const string EditorTabs = "editorTabs";

    // Spec 048 (R19) -- the Team sign-in per engine ("engine:{id}": user, wrapped session token, Team mode) and the
    // legacy-import choice (IndexedDB version 6). Global: it decides which user database to open.
    public const string TeamAuth = "teamAuth";

    /// <summary>
    /// Spec 048: the stores that belong to the browser, not to a user — they stay in <c>AkmlSqlWeb</c> whichever user
    /// database is selected. Matches <c>GLOBAL_STORES</c> in <c>akml-indexeddb.js</c>.
    /// </summary>
    public static readonly IReadOnlyList<string> GlobalStores = new[] { Connections, PairingTokens, KeyMaterial, TeamAuth };

    /// <summary>The shared database every global store, and every store while no user database is selected, lives in.</summary>
    public const string SharedDatabase = "AkmlSqlWeb";

    /// <summary>Spec 048: a user database name is <c>AkmlSqlWeb.u.</c> followed by 16 lower-case hex digits.</summary>
    public static bool IsUserDatabaseName(string? name)
    {
        const string prefix = "AkmlSqlWeb.u.";
        if (name is null || name.Length != prefix.Length + 16 || !name.StartsWith(prefix, StringComparison.Ordinal)) return false;
        for (var i = prefix.Length; i < name.Length; i++)
        {
            if (!(name[i] is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
        }
        return true;
    }

    public static bool IsGlobal(string store) => GlobalStores.Contains(store, StringComparer.Ordinal);
}
