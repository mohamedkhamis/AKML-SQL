using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M2 foundation. Abstraction over the browser's IndexedDB API.
/// All M2 stores (<see cref="ProfileStore"/>, <see cref="AnalysisSettingsStore"/>,
/// <see cref="EditorSessionStore"/>, <see cref="DiagnosticsRingBufferReal"/>, and the M5
/// SchemaCacheStore) talk to IndexedDB through this interface so:
///
/// <list type="bullet">
///   <item>The production binding (<see cref="JsIndexedDbAdapter"/>) calls into the
///   <c>akml-indexeddb.js</c> shim via <c>IJSRuntime</c>.</item>
///   <item>Tests bind to <see cref="InMemoryIndexedDbAdapter"/> and run without a browser.</item>
/// </list>
///
/// Records are stored as JSON strings -- callers serialise / deserialise. Keeping the
/// adapter primitive simple keeps the JS shim small.
/// </summary>
public interface IIndexedDbAdapter
{
    /// <summary>Read one record by key. Returns null when the record does not exist.</summary>
    Task<string?> GetAsync(string store, string key);

    /// <summary>Insert or replace a record. The store is created on first write.</summary>
    Task SetAsync(string store, string key, string valueJson);

    /// <summary>Replace a record only if its stored JSON still equals the value read. Null expects an absent key.</summary>
    Task<bool> CompareExchangeAsync(string store, string key, string? expected, string replacement) =>
        throw new NotSupportedException("This adapter cannot update a record atomically.");

    /// <summary>Remove a record. No-op when the record does not exist.</summary>
    Task DeleteAsync(string store, string key);

    /// <summary>
    /// Enumerate every record in the store. The returned pairs are not ordered -- callers
    /// that need an order must sort on a field in the deserialised record.
    /// </summary>
    Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store);

    /// <summary>Reads pre-Team records without changing this page's selected user database.</summary>
    Task<IReadOnlyList<KeyValuePair<string, string>>> ListGlobalAsync(string store) =>
        SelectedUserDatabase == null ? ListAsync(store) : Task.FromResult<IReadOnlyList<KeyValuePair<string,string>>>(Array.Empty<KeyValuePair<string,string>>());

    /// <summary>Drop every record in the store.</summary>
    Task ClearAsync(string store);

    /// <summary>
    /// Spec 043 (review of US1): insert a record only when its key is free — false, and nothing written, when it exists. The
    /// browser adapter does it in one IndexedDB request (<c>add</c>), so of two windows writing the same key exactly one wins;
    /// this default reads, then writes, which is enough for a single caller.
    /// </summary>
    async Task<bool> AddAsync(string store, string key, string valueJson)
    {
        if (await GetAsync(store, key).ConfigureAwait(false) != null) return false;
        await SetAsync(store, key, valueJson).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Spec 048 (research R19): the signed-in user's database (<c>AkmlSqlWeb.u.{16 hex}</c>) that the user stores are routed
    /// to, or null when every store is in <c>AkmlSqlWeb</c> (always while Team mode was never on).
    /// </summary>
    string? SelectedUserDatabase => null;

    /// <summary>Tab-local sign-out survives reloads until the user signs in again in this tab.</summary>
    Task<bool> IsTabSignedOutAsync() => Task.FromResult(false);
    Task SetTabSignedOutAsync(bool signedOut) => Task.CompletedTask;

    /// <summary>
    /// Spec 048: routes every store except <see cref="StoreNames.GlobalStores"/> to <paramref name="name"/>; null or empty
    /// routes them back to <c>AkmlSqlWeb</c>. Called at start-up, before the first store access.
    /// </summary>
    Task SelectUserDatabaseAsync(string? name) => throw new NotSupportedException("This adapter has no user databases.");

    /// <summary>
    /// Spec 048: deletes a user's database ("Remove this browser's data"); a deleted selected database is deselected. Review
    /// R45: from then until a database is selected again (the page's next start) the user stores are shut, so that a late
    /// write neither creates the deleted database again nor lands in <c>AkmlSqlWeb</c>: reads find nothing, writes are
    /// dropped and <see cref="AddAsync"/> answers false. Other tabs on that database are told to stop and reload.
    /// </summary>
    Task DeleteUserDatabaseAsync(string name) => throw new NotSupportedException("This adapter has no user databases.");
}
