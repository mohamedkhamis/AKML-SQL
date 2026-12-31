using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using AkmlSql.Web.Services.Settings;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M3 task T067. IndexedDB-backed store for
/// <see cref="EngineConnection"/> records (data-model.md E2). Surfaces connection
/// metadata to the picker UI; the wrapped bearer token itself lives in
/// <see cref="IPairingTokenVault"/>.
/// </summary>
public interface IConnectionStore
{
    /// <summary>
    /// UI test 2026-12-29, CN-19: a connection was added, or another one is the active one. The engine that serves the page is
    /// recorded only after the page connected to it, so a list that was shown before then has to read it again.
    /// </summary>
    event Action? Changed { add { } remove { } }

    /// <summary>Return every stored connection. Sorted by <see cref="EngineConnection.Name"/>.</summary>
    Task<IReadOnlyList<EngineConnection>> ListAsync();

    Task<EngineConnection?> GetAsync(string id);

    /// <summary>Insert a new record. Throws if the id already exists.</summary>
    Task AddAsync(EngineConnection connection);

    /// <summary>Replace an existing record. Throws if the id is unknown.</summary>
    Task UpdateAsync(EngineConnection connection);

    /// <summary>Drop the record. Caller is responsible for also dropping the bearer-token vault entry.</summary>
    Task RemoveAsync(string id);

    /// <summary>
    /// UI test 2026-12-29, SI-3: the id for a new record of this address. An account's browser data is kept under the record's id,
    /// so an engine that was removed here and is added again gets the id it had; any other address gets a new one.
    /// </summary>
    Task<string> IdForAddressAsync(string host, int port) => Task.FromResult(Guid.NewGuid().ToString());

    /// <summary>The id of the currently active connection. Null until the user picks one.</summary>
    Task<string?> GetActiveIdAsync();
    Task SetActiveIdAsync(string? id);
}

/// <summary>One paired engine. Per data-model.md E2.</summary>
public sealed class EngineConnection
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "Local engine";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 47291;   // engine bridge default (BridgeOptions.Port); was 5081 (matched nothing)

    /// <summary>
    /// True when the engine takes this browser without pairing (an engine bound to loopback). False for
    /// any connection that paired with a PIN and so carries a token -- a network-mode engine reached at
    /// <c>localhost</c> included. Where the engine is comes from <see cref="Host"/>, not from this flag.
    /// </summary>
    public bool IsLocalhost { get; set; } = true;

    /// <summary>Id of the wrapped record in <see cref="IPairingTokenVault"/>. Null for localhost.</summary>
    public string? BearerTokenWrappedRef { get; set; }

    /// <summary>Hex SHA-256 of the engine's TLS cert. Pinned after first connect for LAN.</summary>
    public string? TlsFingerprint { get; set; }

    /// <summary>
    /// The URL scheme (<c>ws</c> or <c>wss</c>) that last connected successfully, remembered so a
    /// returning visitor reconnects in one attempt instead of re-probing. Null until something has
    /// worked; <see cref="EngineEndpoint"/> then falls back to probing.
    /// </summary>
    public string? ResolvedScheme { get; set; }

    /// <summary>An HTTPS page's own engine must keep HTTPS on the first dial and every reconnect.</summary>
    public bool StrictScheme { get; set; }

    public DateTimeOffset? LastConnectedAt { get; set; }
    public string? LastKnownEngineVersion { get; set; }
    public string[] LastKnownCapabilities { get; set; } = Array.Empty<string>();
}

internal sealed class ConnectionStore : IConnectionStore
{
    private const string ActiveIdKey = "_active";

    // A removed record's id by its address (SI-3). A plain id like the active pointer's, so an older page skips it too.
    private const string RemovedPrefix = "_removed:";
    private static readonly string[] LoopbackNames = { "localhost", "127.0.0.1", "::1" };
    private static string RemovedKey(string host, int port) => $"{RemovedPrefix}{host.Trim().ToLowerInvariant()}:{port}";

    private readonly IIndexedDbAdapter _store;
    private readonly IIndexedDbAdapter _settings;
    private readonly IBrowserStorageState? _storage;

    /// <param name="storage">Spec 047 (WEB-003): asked once to keep the browser's data, after the first saved engine.</param>
    /// <param name="settings">UI test 2026-12-29, CA-4: keeps the active engine for this visit when the browser's storage is full (<see cref="SettingsStorage"/>).</param>
    public ConnectionStore(IIndexedDbAdapter store, IBrowserStorageState? storage = null, IIndexedDbAdapter? settings = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _settings = settings ?? store;
        _storage = storage;
    }

    public event Action? Changed;

    public async Task<IReadOnlyList<EngineConnection>> ListAsync()
    {
        var entries = await _store.ListAsync(StoreNames.Connections).ConfigureAwait(false);
        return entries
            .Where(kv => kv.Key != ActiveIdKey && !kv.Key.StartsWith(RemovedPrefix, StringComparison.Ordinal))
            .Select(kv => SafeDeserialize(kv.Value))
            .Where(c => c != null)
            .Cast<EngineConnection>()
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<EngineConnection?> GetAsync(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var raw = await _store.GetAsync(StoreNames.Connections, id).ConfigureAwait(false);
        return string.IsNullOrEmpty(raw) ? null : SafeDeserialize(raw!);
    }

    public async Task AddAsync(EngineConnection connection)
    {
        if (connection == null) throw new ArgumentNullException(nameof(connection));
        if (string.IsNullOrEmpty(connection.Id)) connection.Id = Guid.NewGuid().ToString();

        var existing = await _store.GetAsync(StoreNames.Connections, connection.Id).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(existing))
        {
            throw new InvalidOperationException($"Connection '{connection.Id}' already exists.");
        }

        ValidateConnection(connection);
        await WriteAsync(connection).ConfigureAwait(false);
        BrowserStorageRequest.Ask(_storage);   // spec 047 (WEB-003): never fails the save
        Changed?.Invoke();
    }

    public async Task UpdateAsync(EngineConnection connection)
    {
        if (connection == null) throw new ArgumentNullException(nameof(connection));
        var existing = await _store.GetAsync(StoreNames.Connections, connection.Id).ConfigureAwait(false);
        if (string.IsNullOrEmpty(existing))
        {
            throw new InvalidOperationException($"Connection '{connection.Id}' does not exist.");
        }
        ValidateConnection(connection);
        await WriteAsync(connection).ConfigureAwait(false);
    }

    /// <summary>UI test 2026-12-29, CA-4: a refusal in words, not the browser's own ("QuotaExceededError: …").</summary>
    private async Task WriteAsync(EngineConnection connection)
    {
        try { await _store.SetAsync(StoreNames.Connections, connection.Id, JsonSerializer.Serialize(connection)).ConfigureAwait(false); }
        catch (JSException ex) { throw new InvalidOperationException(SettingsStorage.NotStoredText($"“{connection.Name}”", ex), ex); }
    }

    public async Task RemoveAsync(string id)
    {
        if (string.IsNullOrEmpty(id)) return;
        if (await GetAsync(id).ConfigureAwait(false) is { Host.Length: > 0 } removed)
            await _store.SetAsync(StoreNames.Connections, RemovedKey(removed.Host, removed.Port), id).ConfigureAwait(false);
        await _store.DeleteAsync(StoreNames.Connections, id).ConfigureAwait(false);

        // Drop the active-id pointer too if it was pointing here.
        var active = await GetActiveIdAsync().ConfigureAwait(false);
        if (active == id) await SetActiveIdAsync(null).ConfigureAwait(false);
    }

    public async Task<string> IdForAddressAsync(string host, int port)
    {
        // This computer has three names: removed as localhost, it may be added again as 127.0.0.1.
        var names = EngineEndpoint.IsLoopbackHost(host) ? LoopbackNames.Prepend(host) : new[] { host };
        foreach (var name in names)
        {
            var id = await _store.GetAsync(StoreNames.Connections, RemovedKey(name, port)).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(id) && await GetAsync(id!).ConfigureAwait(false) == null) return id!;
        }
        return Guid.NewGuid().ToString();
    }

    public async Task<string?> GetActiveIdAsync()
    {
        var v = await _settings.GetAsync(StoreNames.Connections, ActiveIdKey).ConfigureAwait(false);
        return string.IsNullOrEmpty(v) ? null : v;
    }

    public async Task SetActiveIdAsync(string? id)
    {
        await (string.IsNullOrEmpty(id)
            ? _settings.DeleteAsync(StoreNames.Connections, ActiveIdKey)
            : _settings.SetAsync(StoreNames.Connections, ActiveIdKey, id)).ConfigureAwait(false);
        Changed?.Invoke();
    }

    private static void ValidateConnection(EngineConnection c)
    {
        if (string.IsNullOrEmpty(c.Host)) throw new ArgumentException("Host is required.");
        if (c.Port is < 1024 or > 65535 && !(c.Port == 443 && c.StrictScheme && c.ResolvedScheme == "wss"))
            throw new ArgumentOutOfRangeException(nameof(c.Port), "Port must be 1024..65535, or 443 for an HTTPS page's engine.");

        // Per data-model.md E2 validation: bearerTokenWrappedRef MUST be non-null when !isLocalhost.
        if (!c.IsLocalhost && string.IsNullOrEmpty(c.BearerTokenWrappedRef))
        {
            throw new InvalidOperationException(
                "Non-localhost connections must reference a wrapped bearer token (BearerTokenWrappedRef).");
        }
    }

    private static EngineConnection? SafeDeserialize(string json)
    {
        try { return JsonSerializer.Deserialize<EngineConnection>(json); }
        catch (JsonException) { return null; }
    }
}
