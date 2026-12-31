using AkmlSql.Web.Services;

namespace AkmlSql.Web.Tests;

/// <summary>
/// Spec 041 — the in-memory adapter, recording every write, delete and clear, so a test can assert that a reset
/// deletes only its own key and that loading or filtering writes nothing.
/// </summary>
internal sealed class RecordingIndexedDbAdapter : IIndexedDbAdapter
{
    private readonly InMemoryIndexedDbAdapter _inner = new();

    public List<(string Store, string Key, string Value)> Writes { get; } = new();
    public List<(string Store, string Key)> Deletes { get; } = new();
    public List<string> Clears { get; } = new();

    /// <summary>Every change of any kind.</summary>
    public int ChangeCount => Writes.Count + Deletes.Count + Clears.Count;

    /// <summary>What the caller of a read or a write of this key waits for, once: a browser's database never answers at once.</summary>
    public Dictionary<string, Task> Slow { get; } = new();

    /// <summary>While set, every change is refused with this message, as a browser whose storage is full does.</summary>
    public string? Refusal { get; set; }

    /// <summary>False: only what stores something is refused. A full browser still deletes.</summary>
    public bool RefusesDeletes { get; set; } = true;

    private void Refuse()
    {
        if (Refusal != null) throw new Microsoft.JSInterop.JSException(Refusal);
    }

    private Task AnswerAsync(string key) => Slow.Remove(key, out var answer) ? answer : Task.CompletedTask;

    public async Task<string?> GetAsync(string store, string key)
    {
        var value = await _inner.GetAsync(store, key);
        await AnswerAsync(key).ConfigureAwait(false);
        return value;
    }

    public async Task SetAsync(string store, string key, string valueJson)
    {
        Refuse();
        Writes.Add((store, key, valueJson));
        await _inner.SetAsync(store, key, valueJson);
        await AnswerAsync(key).ConfigureAwait(false);
    }

    public Task DeleteAsync(string store, string key)
    {
        if (RefusesDeletes) Refuse();
        Deletes.Add((store, key));
        return _inner.DeleteAsync(store, key);
    }

    public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) => _inner.ListAsync(store);

    public Task ClearAsync(string store)
    {
        if (RefusesDeletes) Refuse();
        Clears.Add(store);
        return _inner.ClearAsync(store);
    }

    /// <summary>Put a record in place without recording it as a change.</summary>
    public void Seed(string store, string key, string valueJson) => _inner.Seed(store, key, valueJson);

    /// <summary>Forget the recorded changes (after arranging a test).</summary>
    public void ResetLog()
    {
        Writes.Clear();
        Deletes.Clear();
        Clears.Clear();
    }
}
