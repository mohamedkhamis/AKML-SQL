using System.Collections.Concurrent;

namespace AkmlSql.Engine.Team;

/// <summary>
/// Values loaded on demand and kept until invalidated, where an invalidation that runs while a value is being loaded wins: the
/// loaded value is returned to its caller but not kept. Code review of PR #262 (second round): the one copy of a pattern
/// <see cref="Access.TeamPermissionCache"/> and <see cref="Connections.SharedConnectionStore"/> each wrote by hand (the first
/// review had to fix an ordering bug in one of them).
/// <para>The order is what makes it safe. <see cref="Invalidate"/> counts the generation first and removes second; a load reads
/// the generation before loading, adds only while it is unchanged, and checks it again after the add, removing what it added
/// itself if it moved. So an invalidation either removes the entry or is seen by the load — never neither.</para>
/// </summary>
internal sealed class GenerationCache<TValue>
{
    private readonly ConcurrentDictionary<string, Entry> _values = new(StringComparer.Ordinal);
    private long _generation;

    /// <summary>One load's result; compared by reference, so a load removes only what it added itself.</summary>
    private sealed class Entry(TValue value)
    {
        public TValue Value { get; } = value;
    }

    /// <param name="keep">Whether a loaded value may be kept; false returns it without keeping it (an id that names nothing,
    /// which a caller could otherwise use to fill the cache).</param>
    public TValue GetOrLoad(string key, Func<string, TValue> load, Func<TValue, bool>? keep = null)
    {
        if (_values.TryGetValue(key, out var cached)) return cached.Value;

        var generation = Interlocked.Read(ref _generation);
        var entry = new Entry(load(key));
        if ((keep != null && !keep(entry.Value)) || Interlocked.Read(ref _generation) != generation) return entry.Value;
        BeforeAddForTests?.Invoke(key);
        if (_values.TryAdd(key, entry) && Interlocked.Read(ref _generation) != generation)
            _values.TryRemove(new KeyValuePair<string, Entry>(key, entry));
        return entry.Value;
    }

    public void Invalidate(string key)
    {
        Interlocked.Increment(ref _generation);
        _values.TryRemove(key, out _);
    }

    public void InvalidateAll()
    {
        Interlocked.Increment(ref _generation);
        _values.Clear();
    }

    /// <summary>Test seam: runs between a load's generation check and its add (the window the pattern closes).</summary>
    internal Action<string>? BeforeAddForTests { get; set; }
}
