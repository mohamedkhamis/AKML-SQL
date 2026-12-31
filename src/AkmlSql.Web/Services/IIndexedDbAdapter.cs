using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace AkmlSql.Web.Services;

/// <summary>UI test 2026-12-29, SI-22, SI-23: what a page was when Team mode was turned off on its engine.</summary>
public enum TeamModeEnd
{
    None,
    /// <summary>Signed in: that person's query tabs are out of reach now.</summary>
    SignedIn,
    /// <summary>On the sign-in page.</summary>
    SignedOut,
}

/// <summary>UI test 2026-12-29, CX-3: the answer to <see cref="IIndexedDbAdapter.SetUnlessChangedAsync"/>.</summary>
public enum GuardedWrite
{
    Written,
    /// <summary>Another window changed the record; nothing was written.</summary>
    Changed,
    /// <summary>The record this window knew is deleted; nothing was written.</summary>
    Gone,
}

/// <summary>CX-3: the comparison of <c>setUnlessChanged</c> in <c>akml-indexeddb.js</c>, for the adapters without a browser.</summary>
internal static class StoredRecord
{
    public static GuardedWrite Look(string? stored, string value, string? known, IReadOnlyList<string> fields)
    {
        if (stored == null) return known == null ? GuardedWrite.Written : GuardedWrite.Gone;
        return (known != null && Same(stored, known, fields)) || Same(stored, value, fields) ? GuardedWrite.Written : GuardedWrite.Changed;
    }

    public static bool IsAsKnown(string stored, string? known, IReadOnlyList<string> fields) => known != null && Same(stored, known, fields);

    private static bool Same(string a, string b, IReadOnlyList<string> fields)
    {
        using var x = JsonDocument.Parse(a);
        using var y = JsonDocument.Parse(b);
        return fields.All(f => Comparable(x, f) == Comparable(y, f));
    }

    private static string? Comparable(JsonDocument record, string field)
    {
        if (!record.RootElement.TryGetProperty(field, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() is { Length: > 0 } text ? text.Replace("\r\n", "\n").Replace('\r', '\n') : null,
            JsonValueKind.Null or JsonValueKind.False => null,
            _ => value.GetRawText(),
        };
    }
}

/// <summary>UI test 2026-12-29, FS-1: a user database that somebody asked to remove and that is not known to be gone.</summary>
public sealed record UnremovedData(string Database, string? Username);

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
    /// <summary>UI test 2026-12-29, CN-20: why this browser does not open the database; null when it does, or before <see cref="ProbeAsync"/>.</summary>
    StorageProblem? Problem => null;

    /// <summary>Opens the database once, at start-up, before anything reads it. A failure is kept in <see cref="Problem"/>, not thrown.</summary>
    Task ProbeAsync() => Task.CompletedTask;

    /// <summary>Read one record by key. Returns null when the record does not exist.</summary>
    Task<string?> GetAsync(string store, string key);

    /// <summary>Insert or replace a record. The store is created on first write.</summary>
    Task SetAsync(string store, string key, string valueJson);

    /// <summary>
    /// Replace a record only if its stored JSON still equals the value read. Null expects an absent key. A null
    /// <paramref name="replacement"/> removes the record, which a browser whose storage is full still does (UI test 2026-12-29, FS-1).
    /// </summary>
    Task<bool> CompareExchangeAsync(string store, string key, string? expected, string? replacement) =>
        throw new NotSupportedException("This adapter cannot update a record atomically.");

    /// <summary>
    /// UI test 2026-12-29, CX-3: replace a record unless another window changed one of its <paramref name="fields"/> since
    /// <paramref name="baseJson"/>, what this window last read or wrote (null: it wrote none yet). Line ends do not count, nor does
    /// a record that says the same as <paramref name="valueJson"/> already. The browser adapter looks and writes in one transaction;
    /// this default reads, then writes, which is enough for a single caller.
    /// </summary>
    async Task<GuardedWrite> SetUnlessChangedAsync(string store, string key, string valueJson, string? baseJson, IReadOnlyList<string> fields)
    {
        var answer = StoredRecord.Look(await GetAsync(store, key).ConfigureAwait(false), valueJson, baseJson, fields);
        if (answer == GuardedWrite.Written) await SetAsync(store, key, valueJson).ConfigureAwait(false);
        return answer;
    }

    /// <summary>Remove a record. No-op when the record does not exist.</summary>
    Task DeleteAsync(string store, string key);

    /// <summary>CX-3: remove a record unless another window changed one of its <paramref name="fields"/> since
    /// <paramref name="baseJson"/> (null: this window never read or wrote it). False when it stays; in one transaction as
    /// <see cref="SetUnlessChangedAsync"/>.</summary>
    async Task<bool> DeleteUnlessChangedAsync(string store, string key, string? baseJson, IReadOnlyList<string> fields)
    {
        if (await GetAsync(store, key).ConfigureAwait(false) is { } stored && !StoredRecord.IsAsKnown(stored, baseJson, fields)) return false;
        await DeleteAsync(store, key).ConfigureAwait(false);
        return true;
    }

    /// <summary>CX-3: write a record only over the one that was read (<paramref name="expected"/>, as stored; null: none); false, and
    /// nothing written, when another window wrote it meanwhile. Unlike <see cref="CompareExchangeAsync"/>, a store that is shut (review
    /// R45) drops the write as <see cref="SetAsync"/> does.</summary>
    async Task<bool> SetIfSameAsync(string store, string key, string? expected, string valueJson)
    {
        if (await GetAsync(store, key).ConfigureAwait(false) != expected) return false;
        await SetAsync(store, key, valueJson).ConfigureAwait(false);
        return true;
    }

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

    /// <summary>UI test 2026-12-29, SI-22, SI-23: Team mode ended under this browser tab, signed in or not. Kept over the reload
    /// that follows, and taken once.</summary>
    Task MarkTeamModeEndedAsync(TeamModeEnd end) => Task.CompletedTask;
    Task<TeamModeEnd> TakeTeamModeEndedAsync() => Task.FromResult(TeamModeEnd.None);

    /// <summary>UI test 2026-12-29, CD-2: tells the other tabs of this browser that its remembered sign-in is another one now.</summary>
    Task AnnounceSignInAsync() => Task.CompletedTask;

    /// <summary>CD-2: calls <paramref name="look"/> when another tab signed in or out, and when this tab is shown again, until disposed.</summary>
    Task<IAsyncDisposable?> WatchSignInsAsync(Func<Task> look) => Task.FromResult<IAsyncDisposable?>(null);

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
    /// <returns>FS-1: whether the browser said that it is gone. Until then <see cref="UnremovedDataAsync"/> names it, with
    /// <paramref name="username"/>, also on the pages that follow.</returns>
    Task<bool> DeleteUserDatabaseAsync(string name, string? username = null) => throw new NotSupportedException("This adapter has no user databases.");

    /// <summary>FS-1: the databases that should have been removed from this browser and are, or may be, still here.</summary>
    Task<IReadOnlyList<UnremovedData>> UnremovedDataAsync() => Task.FromResult<IReadOnlyList<UnremovedData>>(Array.Empty<UnremovedData>());

    /// <summary>FS-1: tries again to remove one of these. True when it is gone; false also when its owner signed in again
    /// meanwhile, and then nothing is removed.</summary>
    Task<bool> RemoveUnremovedAsync(string name) => Task.FromResult(false);

    /// <summary>FS-1: before the owner of this database signs in again, what was to be removed goes. False while another window holds it
    /// up: opening the database would wait for that too. True, and nothing is removed, when nobody asked for a removal.</summary>
    Task<bool> FinishRemovalAsync(string name) => Task.FromResult(true);

    /// <summary>FS-1: the owner of this database signed in again and works in it, so nothing says any more that it should go.</summary>
    Task KeepUserDatabaseAsync(string name) => Task.CompletedTask;
}
