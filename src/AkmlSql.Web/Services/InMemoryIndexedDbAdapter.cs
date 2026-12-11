using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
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

    public InMemoryIndexedDbAdapter() => _databases = new();
    private InMemoryIndexedDbAdapter(InMemoryIndexedDbAdapter browser) => _databases = browser._databases;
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

    public Task SelectUserDatabaseAsync(string? name)
    {
        if (!string.IsNullOrEmpty(name) && !StoreNames.IsUserDatabaseName(name))
            throw new ArgumentException("Not a user database name.", nameof(name));
        SelectedUserDatabase = string.IsNullOrEmpty(name) ? null : name;
        _userStoresShut = false;
        return Task.CompletedTask;
    }

    public Task DeleteUserDatabaseAsync(string name)
    {
        if (!StoreNames.IsUserDatabaseName(name)) throw new ArgumentException("Not a user database name.", nameof(name));
        if (SelectedUserDatabase == name)
        {
            SelectedUserDatabase = null;
            _userStoresShut = true;
        }
        _databases.TryRemove(name, out _);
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

    public Task<bool> CompareExchangeAsync(string store, string key, string? expected, string replacement)
    {
        var bucket = Bucket(store);
        return Task.FromResult(!IsShut(store) && (expected == null
            ? bucket.TryAdd(key, replacement) : bucket.TryUpdate(key, replacement, expected)));
    }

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
