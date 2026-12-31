using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M2 foundation. In-memory <see cref="IIndexedDbAdapter"/> used
/// by tests that exercise store logic without a real browser. Safe for parallel use by xUnit
/// (the test classes do not share instances).
///
/// <para>Spec 048 (R19): it routes stores the way <c>akml-indexeddb.js</c> does — with a user database selected, every store
/// except <see cref="StoreNames.GlobalStores"/> lives in that user's database — so bUnit tests see the same partitioning.</para>
///
/// <para>Review R45, also as the shim: once the selected user database was deleted, the user stores are shut until a database
/// is selected again (the page's next start). Reads find nothing and writes are dropped; they never go to the shared
/// database and never bring the deleted one back.</para>
/// </summary>
public sealed class InMemoryIndexedDbAdapter : IIndexedDbAdapter
{
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, ConcurrentDictionary<string, string>>> _databases;

    // UI test 2026-12-29, FS-1: what should have been removed, for every tab of this browser.
    private readonly ConcurrentDictionary<string, string?> _unremoved;

    public InMemoryIndexedDbAdapter() => (_databases, _unremoved) = (new(), new());
    private InMemoryIndexedDbAdapter(InMemoryIndexedDbAdapter browser) => (_databases, _unremoved) = (browser._databases, browser._unremoved);
    public InMemoryIndexedDbAdapter OpenTab() => new(this);

    private ConcurrentDictionary<string, ConcurrentDictionary<string, string>> Database(string name) =>
        _databases.GetOrAdd(name, _ => new ConcurrentDictionary<string, ConcurrentDictionary<string, string>>());

    // Review R45: the selected user database was deleted and none was selected since.
    private bool _userStoresShut;

    private bool IsShut(string store) => _userStoresShut && !StoreNames.IsGlobal(store);

    private ConcurrentDictionary<string, string> Bucket(string store) =>
        IsShut(store)
            ? new ConcurrentDictionary<string, string>()   // nothing to read, and what is written here is dropped
            : Database(DatabaseFor(store)).GetOrAdd(store, _ => new ConcurrentDictionary<string, string>());

    private string DatabaseFor(string store) =>
        SelectedUserDatabase is { } user && !StoreNames.IsGlobal(store) ? user : StoreNames.SharedDatabase;

    public string? SelectedUserDatabase { get; private set; }

    private bool _tabSignedOut;
    public Task<bool> IsTabSignedOutAsync() => Task.FromResult(_tabSignedOut);
    public Task SetTabSignedOutAsync(bool signedOut)
    {
        _tabSignedOut = signedOut;
        return Task.CompletedTask;
    }

    /// <summary>How often this tab told the others that the remembered sign-in is another one (UI test 2026-12-29, CD-2).</summary>
    public int SignInAnnouncements { get; private set; }
    public Task AnnounceSignInAsync()
    {
        SignInAnnouncements++;
        return Task.CompletedTask;
    }

    private TeamModeEnd _teamModeEnded;
    public Task MarkTeamModeEndedAsync(TeamModeEnd end)
    {
        _teamModeEnded = end;
        return Task.CompletedTask;
    }
    public Task<TeamModeEnd> TakeTeamModeEndedAsync()
    {
        var ended = _teamModeEnded;
        _teamModeEnded = TeamModeEnd.None;
        return Task.FromResult(ended);
    }

    public Task SelectUserDatabaseAsync(string? name)
    {
        if (!string.IsNullOrEmpty(name) && !StoreNames.IsUserDatabaseName(name))
            throw new ArgumentException("Not a user database name.", nameof(name));
        SelectedUserDatabase = string.IsNullOrEmpty(name) ? null : name;
        _userStoresShut = false;
        return Task.CompletedTask;
    }

    /// <summary>Test helper: another window keeps every user database open, so that none can be deleted (FS-1).</summary>
    public bool DeletesAreHeldUp { get; set; }

    public Task<bool> DeleteUserDatabaseAsync(string name, string? username = null)
    {
        if (!StoreNames.IsUserDatabaseName(name)) throw new ArgumentException("Not a user database name.", nameof(name));
        if (SelectedUserDatabase == name)
        {
            SelectedUserDatabase = null;
            _userStoresShut = true;
        }
        _unremoved[name] = username;
        if (DeletesAreHeldUp) return Task.FromResult(false);
        _databases.TryRemove(name, out _);
        _unremoved.TryRemove(name, out _);
        return Task.FromResult(true);
    }

    public Task<IReadOnlyList<UnremovedData>> UnremovedDataAsync() => Task.FromResult<IReadOnlyList<UnremovedData>>(
        _unremoved.Where(u => HasDatabase(u.Key)).Select(u => new UnremovedData(u.Key, u.Value)).ToArray());

    public Task<bool> RemoveUnremovedAsync(string name) =>
        _unremoved.TryGetValue(name, out var username) ? DeleteUserDatabaseAsync(name, username) : Task.FromResult(!HasDatabase(name));

    public async Task<bool> FinishRemovalAsync(string name) => !_unremoved.ContainsKey(name) || await RemoveUnremovedAsync(name);

    public Task KeepUserDatabaseAsync(string name)
    {
        _unremoved.TryRemove(name, out _);
        return Task.CompletedTask;
    }

    /// <summary>Test helper: whether a database holds anything.</summary>
    public bool HasDatabase(string name) => _databases.ContainsKey(name);

    /// <summary>Test helper: the record count of <paramref name="store"/> in <paramref name="database"/>, whatever is selected.</summary>
    public int Count(string database, string store) =>
        _databases.TryGetValue(database, out var db) && db.TryGetValue(store, out var bucket) ? bucket.Count : 0;

    public Task<string?> GetAsync(string store, string key)
    {
        Bucket(store).TryGetValue(key, out var v);
        return Task.FromResult<string?>(v);
    }

    public Task SetAsync(string store, string key, string valueJson)
    {
        Bucket(store)[key] = valueJson;
        return Task.CompletedTask;
    }

    public Task<bool> CompareExchangeAsync(string store, string key, string? expected, string? replacement)
    {
        var bucket = Bucket(store);
        return Task.FromResult(!IsShut(store) && (replacement == null
            ? expected == null || bucket.TryRemove(new KeyValuePair<string, string>(key, expected))
            : expected == null ? bucket.TryAdd(key, replacement) : bucket.TryUpdate(key, replacement, expected)));
    }

    public Task<GuardedWrite> SetUnlessChangedAsync(string store, string key, string valueJson, string? baseJson, IReadOnlyList<string> fields)
    {
        if (IsShut(store)) return Task.FromResult(GuardedWrite.Written);
        var bucket = Bucket(store);
        while (true)
        {
            var stored = bucket.GetValueOrDefault(key);
            var answer = StoredRecord.Look(stored, valueJson, baseJson, fields);
            if (answer != GuardedWrite.Written || (stored == null ? bucket.TryAdd(key, valueJson) : bucket.TryUpdate(key, valueJson, stored)))
                return Task.FromResult(answer);
        }
    }

    public Task<bool> DeleteUnlessChangedAsync(string store, string key, string? baseJson, IReadOnlyList<string> fields)
    {
        var bucket = Bucket(store);
        while (bucket.TryGetValue(key, out var stored))
        {
            if (!StoredRecord.IsAsKnown(stored, baseJson, fields)) return Task.FromResult(false);
            if (bucket.TryRemove(KeyValuePair.Create(key, stored))) break;
        }
        return Task.FromResult(true);
    }

    public Task<bool> SetIfSameAsync(string store, string key, string? expected, string valueJson) =>
        IsShut(store) ? Task.FromResult(true) : CompareExchangeAsync(store, key, expected, valueJson);

    public Task DeleteAsync(string store, string key)
    {
        Bucket(store).TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store)
    {
        var snapshot = new List<KeyValuePair<string, string>>(Bucket(store));
        return Task.FromResult<IReadOnlyList<KeyValuePair<string, string>>>(snapshot);
    }

    public Task<IReadOnlyList<KeyValuePair<string,string>>> ListGlobalAsync(string store)
    {
        var bucket = Database(StoreNames.SharedDatabase).GetOrAdd(store, _ => new ConcurrentDictionary<string,string>());
        return Task.FromResult<IReadOnlyList<KeyValuePair<string,string>>>(bucket.ToArray());
    }

    public Task ClearAsync(string store)
    {
        Bucket(store).Clear();
        return Task.CompletedTask;
    }

    public Task<bool> AddAsync(string store, string key, string valueJson) =>
        Task.FromResult(!IsShut(store) && Bucket(store).TryAdd(key, valueJson));

    /// <summary>Test helper: pre-load a record without going through SetAsync.</summary>
    public void Seed(string store, string key, string valueJson) =>
        Bucket(store)[key] = valueJson;

    /// <summary>Test helper: read current record count for assertions.</summary>
    public int Count(string store) => Bucket(store).Count;
}
