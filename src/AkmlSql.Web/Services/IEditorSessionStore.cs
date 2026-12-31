using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Text;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M2 task T051. Persists the editor session (text, caret,
/// selected profile id) to IndexedDB so a reload restores the working state. Writes are
/// debounced 500 ms by <see cref="SaveAsync"/>; restoration on <see cref="RestoreAsync"/>
/// returns the most recent record or null.
/// <para>
/// Spec 043 (research R8, data-model §5): the query tabs. Each tab has its own record (<c>tab:{id}</c> in the
/// <c>editorTabs</c> store) and the set of tabs one more (<c>set</c>: their order, the active one, the next default
/// name number). The single-document record above stays readable for the one-time migration into tab 1.
/// </para>
/// </summary>
public interface IEditorSessionStore
{
    /// <summary>Schedule a debounced write. Multiple calls within 500 ms collapse to one write.</summary>
    Task SaveAsync(EditorSessionRecord record);

    /// <summary>Force-flush any pending debounced write.</summary>
    Task FlushAsync();

    /// <summary>Read the most recent record. Returns null when nothing is persisted yet.</summary>
    Task<EditorSessionRecord?> RestoreAsync();

    /// <summary>Drop the persisted session. Used by the "Reset editor" Settings action.</summary>
    Task ClearAsync();

    // ── Spec 043 — query tabs. Default members: a fake that predates them is one document, as before tabs. ────────────

    /// <summary>Schedule a debounced write of one tab's record (one pending write per tab). A tab no longer in the set when the
    /// write is due writes nothing.</summary>
    Task SaveTabAsync(string tabId, EditorSessionRecord record) => SaveAsync(record);

    /// <summary>One tab's record: its save still in its debounce, else the stored one, else null.</summary>
    Task<EditorSessionRecord?> RestoreTabAsync(string tabId) => RestoreAsync();

    /// <summary>UI test 2026-12-29, CX-3: read a tab to show it in this window. A later save of it is compared with what was read
    /// here: only then is another window's change told from this one's.</summary>
    Task<EditorSessionRecord?> OpenTabAsync(string tabId) => RestoreTabAsync(tabId);

    /// <summary>CX-3: this window's text of a tab does not go into that tab's record: another window changed the record (false) or
    /// closed the tab (true) since this window last read or wrote it, under the name given last (null: none). Told for a text, name or
    /// modified state of this window only.</summary>
    Func<string, bool, string?, Task>? TabTaken { get => null; set { } }

    /// <summary>CX-3: this window saves the tab under another id from now on; the record stays, for the window that has it.</summary>
    void LeaveTab(string tabId) { }

    /// <summary>A tab record that is not needed any more, whoever wrote it: its pending save is dropped and it is deleted.</summary>
    Task DeleteTabAsync(string tabId) => Task.CompletedTask;

    /// <summary>CX-3: a tab closed in this window, as <see cref="DeleteTabAsync"/>; false when the record stays, because another window
    /// changed its text, name or modified state since this one last read or wrote it.</summary>
    async Task<bool> CloseTabAsync(string tabId)
    {
        await DeleteTabAsync(tabId).ConfigureAwait(false);
        return true;
    }

    /// <summary>Write the tab set at once (create, close, reorder, activate).</summary>
    Task SaveSetAsync(EditorTabSetRecord set) => Task.CompletedTask;

    /// <summary>CX-3: write what <paramref name="change"/> makes of the stored tab set (null: there is none). It is asked again when
    /// another window wrote the set meanwhile, so that neither window's tabs nor the numbers it gave out are lost.</summary>
    async Task UpdateSetAsync(Func<EditorTabSetRecord?, EditorTabSetRecord> change) =>
        await SaveSetAsync(change(await RestoreSetAsync().ConfigureAwait(false))).ConfigureAwait(false);

    /// <summary>The tab set, or null before the first load after the upgrade (the migration then makes it).</summary>
    Task<EditorTabSetRecord?> RestoreSetAsync() => Task.FromResult<EditorTabSetRecord?>(null);

    /// <summary>Review of US1: write the tab set only when there is none yet (the move to tabs); false when another window of
    /// the app made one first, which then stands.</summary>
    async Task<bool> CreateSetAsync(EditorTabSetRecord set)
    {
        if (await RestoreSetAsync().ConfigureAwait(false) != null) return false;
        await SaveSetAsync(set).ConfigureAwait(false);
        return true;
    }

    /// <summary>Settings › Editor › Reset editor session: every tab record, the set and the old single document.</summary>
    Task ClearTabsAsync() => ClearAsync();

    /// <summary>The old single-document record as stored, whatever the set says (null when there is none). A window of an
    /// older build may still write it after the move to tabs; the next load brings it back as a tab and deletes it.</summary>
    Task<EditorSessionRecord?> RestoreLegacyAsync() => Task.FromResult<EditorSessionRecord?>(null);

    /// <summary>UI test 2026-12-29, CN-11: whether the last write failed, so that what is typed now is gone after a reload. The store
    /// keeps what it could not write and tries again with the next write.</summary>
    EditorStoreFailure Failure => EditorStoreFailure.None;

    event Action? FailureChanged { add { } remove { } }
}

/// <summary>CN-11: why the browser does not keep the query tabs.</summary>
public enum EditorStoreFailure { None, StorageFull, Other }

/// <summary>Editor session per data-model.md E6.</summary>
public sealed class EditorSessionRecord
{
    public string DocumentText { get; set; } = string.Empty;
    public int CursorOffset { get; set; }
    public string? ActiveProfileId { get; set; }

    /// <summary>
    /// Query-session grouping key (GUID "N" format), minted by <see cref="EditorSessionKeys"/> on
    /// first use and persisted alongside the rest of this record so a Blazor circuit reset (full
    /// page reload) keeps landing in the SAME history session. Null until first minted.
    /// </summary>
    public string? SessionKey { get; set; }
    public DateTimeOffset SavedAt { get; set; } = DateTimeOffset.UtcNow;

    // Spec 041 (research R64, data-model.md §1.3) — the document. Additive: an older record reads the defaults.
    // SaveAsync overwrites the whole record, so every writer carries these (EditorSessionKeys).

    /// <summary>The document's name (<c>SQLQuery{n}</c> until the user names it); null in a record from before
    /// documents had names.</summary>
    public string? DocumentName { get; set; }

    /// <summary>The text differs from what was last opened, started or saved.</summary>
    public bool IsModified { get; set; }

    /// <summary>The number the next default name takes (<c>SQLQuery{n}</c>); never reused. Spec 043: for a tab record the
    /// set's counter is the one that counts; this copy is kept for the single-document record.</summary>
    public int NextDefaultNumber { get; set; } = 1;

    // Spec 043 (data-model §5) — a query tab's record. Additive, as above.

    /// <summary>The tab this record belongs to; null in the single-document record.</summary>
    public string? TabId { get; set; }

    /// <summary>The tab's engine session id, reused after a reload (research R2).</summary>
    public string? EngineSessionId { get; set; }

    /// <summary>The kind of server the tab was last bound to (a <c>DatabaseKind</c> number).</summary>
    public int Kind { get; set; }

    /// <summary>What the tab connected to, without the password; null for a tab with no connection.</summary>
    public ConnectionBinding? Binding { get; set; }

    /// <summary>History's Re-execute put the query here: run it once the tab is connected.</summary>
    public bool AutorunPending { get; set; }

    /// <summary>Spec 042 (FR-070): the kind (a DatabaseKind number) the re-executed entry ran on; null for any.</summary>
    public int? AutorunKind { get; set; }

    /// <summary>Review of US1: the user disconnected this tab. A reload leaves it without a connection: the status bar's one-time
    /// restore of the most recent saved connection passes it by.</summary>
    public bool DisconnectedByUser { get; set; }

    /// <summary>Review of US1: the history key of the single document an older build kept writing that this tab was brought back
    /// from. A later copy of that document updates this tab instead of adding another.</summary>
    public string? ImportedFromKey { get; set; }

    /// <summary>Review of US1: the fingerprint of the text the tab was last brought back with (see <see cref="ImportedFromKey"/>).</summary>
    public string? ImportedTextHash { get; set; }

    // Spec 048 (US2, web-ui.md §6) — the saved query the tab is linked to. Additive: an older record is not linked.

    /// <summary>The saved query's id; null when the tab is not linked.</summary>
    public string? LibraryQueryId { get; set; }

    /// <summary>The version the tab opened or last saved: a save from it that finds a newer one is a conflict.</summary>
    public int LibraryVersion { get; set; }

    /// <summary>The folder the saved query is in (a copy saved after a conflict goes there).</summary>
    public string? LibraryFolderId { get; set; }
}

/// <summary>Spec 043 (data-model §2) — the query tabs: their order, the active one, and the next default name number.</summary>
public sealed class EditorTabSetRecord
{
    public List<string> Order { get; set; } = new();
    public string? ActiveId { get; set; }
    public int NextDefaultNumber { get; set; } = 1;
    public int Version { get; set; } = 1;
}

internal sealed class EditorSessionStore : IEditorSessionStore, IDisposable
{
    private const string Key = "current";
    internal const string SetKey = "set";
    private static readonly TimeSpan DebounceDelay = TimeSpan.FromMilliseconds(500);

    internal static string TabKey(string tabId) => "tab:" + tabId;

    private readonly IIndexedDbAdapter _store;
    private readonly object _gate = new();

    // Spec 043 (R8): one pending write per record (the single document, and each tab), so saves of two tabs within the
    // pause do not collapse into one.
    private readonly Dictionary<(string Store, string Key), (EditorSessionRecord Record, CancellationTokenSource Cts)> _pending = new();

    // A tab save already past its debounce when the tab is deleted (or every tab is cleared) must not write the record back as
    // an orphan: deleted tab keys (tab ids are never reused) and a generation that a reset moves on.
    private readonly HashSet<string> _deletedTabKeys = new();
    private int _tabsGeneration;

    // CN-11: what the browser refused to store, the newest state of each record. It is read as if it were stored and written again
    // after the next write that works; nothing the user typed is given up on.
    private readonly Dictionary<(string Store, string Key), (EditorSessionRecord Record, int Generation)> _unsaved = new();
    private EditorTabSetRecord? _unsavedSet;
    private bool _retrying;

    // CX-3: what this window last read or wrote of each tab it shows, and one tab write at a time, so that it is the last one.
    private readonly Dictionary<string, EditorSessionRecord> _known = new();
    private readonly SemaphoreSlim _writing = new(1, 1);
    private static readonly string[] Shared = { nameof(EditorSessionRecord.DocumentText), nameof(EditorSessionRecord.DocumentName), nameof(EditorSessionRecord.IsModified) };

    public Func<string, bool, string?, Task>? TabTaken { get; set; }

    public EditorStoreFailure Failure { get; private set; }

    public event Action? FailureChanged;

    public EditorSessionStore(IIndexedDbAdapter store)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
    }

    public Task SaveAsync(EditorSessionRecord record) => Schedule(StoreNames.EditorSession, Key, record);

    public Task SaveTabAsync(string tabId, EditorSessionRecord record)
    {
        if (string.IsNullOrEmpty(tabId)) throw new ArgumentException("A tab id is required.", nameof(tabId));
        if (record != null) record.TabId = tabId;
        return Schedule(StoreNames.EditorTabs, TabKey(tabId), record!);
    }

    private Task Schedule(string store, string key, EditorSessionRecord record)
    {
        if (record == null) throw new ArgumentNullException(nameof(record));
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_pending.TryGetValue((store, key), out var old))
            {
                old.Cts.Cancel();
                old.Cts.Dispose();
            }
            cts = new CancellationTokenSource();
            _pending[(store, key)] = (record, cts);
            _unsaved.Remove((store, key));   // this one is newer
        }
        ScheduleDebouncedWrite(store, key, cts);
        return Task.CompletedTask;
    }

    private void ScheduleDebouncedWrite(string store, string key, CancellationTokenSource cts)
    {
        var ct = cts.Token;
        int generation;
        lock (_gate) generation = _tabsGeneration;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(DebounceDelay, ct).ConfigureAwait(false);
            }
            catch (TaskCanceledException) { return; }

            EditorSessionRecord? snapshot;
            lock (_gate)
            {
                if (ct.IsCancellationRequested) return;
                if (!_pending.TryGetValue((store, key), out var entry) || !ReferenceEquals(entry.Cts, cts)) return;
                snapshot = entry.Record;
                _pending.Remove((store, key));
            }

            await TryWriteAsync(store, key, snapshot, generation).ConfigureAwait(false);
        }, ct);
    }

    private async Task TryWriteAsync(string store, string key, EditorSessionRecord record, int generation)
    {
        try
        {
            await WriteAsync(store, key, record, generation).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                if (!_pending.ContainsKey((store, key)) && generation == _tabsGeneration && !_deletedTabKeys.Contains(key))
                    _unsaved[(store, key)] = (record, generation);
            }
            SetFailure(FailureOf(ex));
            return;
        }
        await RetryAsync().ConfigureAwait(false);
    }

    // A write worked: the ones that did not are tried again, the set first (a tab that is not in it writes nothing).
    private async Task RetryAsync()
    {
        lock (_gate)
        {
            if (Failure == EditorStoreFailure.None || _retrying) return;
            _retrying = true;
        }
        try
        {
            while (true)
            {
                EditorTabSetRecord? set;
                ((string Store, string Key) At, (EditorSessionRecord Record, int Generation) Value)? next = null;
                lock (_gate)
                {
                    set = _unsavedSet;
                    if (set == null && _unsaved.Count > 0) next = _unsaved.Select(p => (p.Key, p.Value)).First();
                }
                if (set != null)
                {
                    await PutSetAsync(stored => Merged(set, stored)).ConfigureAwait(false);
                    lock (_gate) { if (ReferenceEquals(_unsavedSet, set)) _unsavedSet = null; }
                }
                else if (next is { } n)
                {
                    await WriteAsync(n.At.Store, n.At.Key, n.Value.Record, n.Value.Generation).ConfigureAwait(false);
                    lock (_gate) { if (_unsaved.TryGetValue(n.At, out var now) && ReferenceEquals(now.Record, n.Value.Record)) _unsaved.Remove(n.At); }
                }
                else break;
            }
            SetFailure(EditorStoreFailure.None);
        }
        catch (Exception ex) { SetFailure(FailureOf(ex)); }
        finally { lock (_gate) _retrying = false; }
    }

    // Another window may have added tabs to the stored set meanwhile: they stay in it.
    private EditorTabSetRecord Merged(EditorTabSetRecord set, EditorTabSetRecord? stored)
    {
        lock (_gate)
        {
            return new EditorTabSetRecord
            {
                Order = set.Order.Concat((stored?.Order ?? new()).Where(id => !set.Order.Contains(id) && !_deletedTabKeys.Contains(TabKey(id)))).ToList(),
                ActiveId = set.ActiveId,
                NextDefaultNumber = Math.Max(set.NextDefaultNumber, stored?.NextDefaultNumber ?? 1),
                Version = set.Version,
            };
        }
    }

    internal static EditorStoreFailure FailureOf(Exception ex) =>
        ex.Message.Contains("quota", StringComparison.OrdinalIgnoreCase) ? EditorStoreFailure.StorageFull : EditorStoreFailure.Other;

    private void SetFailure(EditorStoreFailure failure)
    {
        if (Failure == failure) return;
        Failure = failure;
        FailureChanged?.Invoke();
    }

    private async Task WriteAsync(string store, string key, EditorSessionRecord record, int generation)
    {
        if (store == StoreNames.EditorTabs && record.TabId is { } tabId)
        {
            await WriteTabAsync(tabId, key, record, generation).ConfigureAwait(false);
            return;
        }
        record.SavedAt = DateTimeOffset.UtcNow;
        await _store.SetAsync(store, key, JsonSerializer.Serialize(record)).ConfigureAwait(false);
    }

    /// <summary>
    /// CX-3: two windows show the same tabs. What another one wrote into the record, or its close of the tab, stands; a text of this
    /// window that would replace it is handed to <see cref="TabTaken"/>. Nothing is said when only the caret or the connection is new.
    /// </summary>
    private async Task WriteTabAsync(string tabId, string key, EditorSessionRecord record, int generation)
    {
        GuardedWrite answer;
        string? knownName;
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            // Spec 043 (G9): a tab closed meanwhile (here, or in another window of the app) is not written back.
            var set = await RestoreSetAsync().ConfigureAwait(false);
            bool closed = set != null && !set.Order.Contains(tabId);
            record.SavedAt = DateTimeOffset.UtcNow;
            var json = JsonSerializer.Serialize(record);
            EditorSessionRecord? known;
            Task<GuardedWrite> write;
            lock (_gate)
            {
                // Checked right before the write: the tab may have been deleted, or every tab cleared, while the set was read.
                if (Dropped()) return;
                known = _known.GetValueOrDefault(key);
                write = closed ? Task.FromResult(GuardedWrite.Gone)
                    : _store.SetUnlessChangedAsync(StoreNames.EditorTabs, key, json, known == null ? null : SharedJson(known), Shared);
            }
            answer = await write.ConfigureAwait(false);
            lock (_gate)
            {
                if (Dropped()) return;
                if (answer == GuardedWrite.Written) { _known[key] = record; return; }
                if (known != null && known.IsModified == record.IsModified && known.DocumentName == record.DocumentName
                    && SavedQueryText.SameText(known.DocumentText, record.DocumentText)) return;
                if (answer == GuardedWrite.Gone) _known.Remove(key);
                knownName = known?.DocumentName;
            }
        }
        finally { _writing.Release(); }
        if (TabTaken is { } taken) await taken(tabId, answer == GuardedWrite.Gone, knownName).ConfigureAwait(false);

        bool Dropped() => generation != _tabsGeneration || _deletedTabKeys.Contains(key);
    }

    private static string SharedJson(EditorSessionRecord r) => JsonSerializer.Serialize(new { r.DocumentText, r.DocumentName, r.IsModified });

    public async Task<EditorSessionRecord?> OpenTabAsync(string tabId)
    {
        var record = await RestoreTabAsync(tabId).ConfigureAwait(false);
        // A save still waiting is this window's own; what is known of the record stays.
        var at = (StoreNames.EditorTabs, TabKey(tabId));
        lock (_gate)
        {
            if (record != null && !_pending.ContainsKey(at) && !_unsaved.ContainsKey(at)) _known[TabKey(tabId)] = Copy(record);
        }
        return record;
    }

    public void LeaveTab(string tabId)
    {
        lock (_gate) Forget(TabKey(tabId));
    }

    private void Forget(string key)
    {
        if (_pending.Remove((StoreNames.EditorTabs, key), out var entry)) entry.Cts.Cancel();
        _unsaved.Remove((StoreNames.EditorTabs, key));
        _known.Remove(key);
    }

    public async Task FlushAsync()
    {
        List<((string Store, string Key) At, EditorSessionRecord Record)> snapshot;
        int generation;
        lock (_gate)
        {
            snapshot = _pending.Select(p => (p.Key, p.Value.Record)).ToList();
            foreach (var p in _pending.Values) p.Cts.Cancel();
            _pending.Clear();
            generation = _tabsGeneration;
        }
        foreach (var (at, record) in snapshot)
        {
            await TryWriteAsync(at.Store, at.Key, record, generation).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The single document — spec 043: once there are query tabs, the ACTIVE tab's record (the offline quick info and signature
    /// help read "the" document through this). Before the first load with tabs (no set yet) it is the old single-document
    /// record, which the migration reads to make tab 1.
    /// </summary>
    public async Task<EditorSessionRecord?> RestoreAsync()
    {
        var set = await RestoreSetAsync().ConfigureAwait(false);
        if (set?.ActiveId is { Length: > 0 } active) return await RestoreTabAsync(active).ConfigureAwait(false);
        return await ReadAsync(StoreNames.EditorSession, Key).ConfigureAwait(false);
    }

    public Task<EditorSessionRecord?> RestoreLegacyAsync() => ReadAsync(StoreNames.EditorSession, Key);

    public Task<EditorSessionRecord?> RestoreTabAsync(string tabId) =>
        string.IsNullOrEmpty(tabId) ? Task.FromResult<EditorSessionRecord?>(null) : ReadAsync(StoreNames.EditorTabs, TabKey(tabId));

    private async Task<EditorSessionRecord?> ReadAsync(string store, string key)
    {
        // Spec 041: a save still in its debounce is the newest record — a read-modify-write (New, Open, History's
        // "Open in editor") must not lose the keystroke saved a moment ago.
        lock (_gate)
        {
            if (_pending.TryGetValue((store, key), out var entry)) return Copy(entry.Record);
            if (_unsaved.TryGetValue((store, key), out var unsaved)) return Copy(unsaved.Record);
        }
        var raw = await _store.GetAsync(store, key).ConfigureAwait(false);
        if (string.IsNullOrEmpty(raw)) return null;
        try { return JsonSerializer.Deserialize<EditorSessionRecord>(raw); }
        catch (JsonException) { return null; }
    }

    private static EditorSessionRecord Copy(EditorSessionRecord r) => new()
    {
        DocumentText = r.DocumentText,
        CursorOffset = r.CursorOffset,
        ActiveProfileId = r.ActiveProfileId,
        SessionKey = r.SessionKey,
        SavedAt = r.SavedAt,
        DocumentName = r.DocumentName,
        IsModified = r.IsModified,
        NextDefaultNumber = r.NextDefaultNumber,
        TabId = r.TabId,
        EngineSessionId = r.EngineSessionId,
        Kind = r.Kind,
        Binding = r.Binding?.Clone(),
        AutorunPending = r.AutorunPending,
        AutorunKind = r.AutorunKind,
        DisconnectedByUser = r.DisconnectedByUser,
        ImportedFromKey = r.ImportedFromKey,
        ImportedTextHash = r.ImportedTextHash,
        LibraryQueryId = r.LibraryQueryId,
        LibraryVersion = r.LibraryVersion,
        LibraryFolderId = r.LibraryFolderId,
    };

    public async Task DeleteTabAsync(string tabId)
    {
        if (string.IsNullOrEmpty(tabId)) return;
        lock (_gate)
        {
            Forget(TabKey(tabId));
            _deletedTabKeys.Add(TabKey(tabId));
        }
        await _store.DeleteAsync(StoreNames.EditorTabs, TabKey(tabId)).ConfigureAwait(false);
        await RetryAsync().ConfigureAwait(false);   // that made room
    }

    public async Task<bool> CloseTabAsync(string tabId)
    {
        if (string.IsNullOrEmpty(tabId)) return true;
        var key = TabKey(tabId);
        lock (_gate)
        {
            if (_pending.Remove((StoreNames.EditorTabs, key), out var entry)) entry.Cts.Cancel();
            _unsaved.Remove((StoreNames.EditorTabs, key));
        }
        bool deleted;
        // A save of this window that is on its way is no change of another one: it ends first, and is then what this window knows.
        await _writing.WaitAsync().ConfigureAwait(false);
        try
        {
            string? known;
            lock (_gate) known = _known.TryGetValue(key, out var record) ? SharedJson(record) : null;
            deleted = await _store.DeleteUnlessChangedAsync(StoreNames.EditorTabs, key, known, Shared).ConfigureAwait(false);
            lock (_gate)
            {
                Forget(key);
                if (deleted) _deletedTabKeys.Add(key);
            }
        }
        finally { _writing.Release(); }
        if (deleted) await RetryAsync().ConfigureAwait(false);   // that made room
        return deleted;
    }

    public async Task SaveSetAsync(EditorTabSetRecord set)
    {
        if (set == null) throw new ArgumentNullException(nameof(set));
        bool behind;
        lock (_gate) behind = _unsavedSet != null;
        try
        {
            if (behind) await PutSetAsync(stored => Merged(set, stored)).ConfigureAwait(false);
            else await WriteSetAsync(set).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_gate) _unsavedSet = set;
            SetFailure(FailureOf(ex));
            return;
        }
        lock (_gate) _unsavedSet = null;
        await RetryAsync().ConfigureAwait(false);
    }

    public async Task UpdateSetAsync(Func<EditorTabSetRecord?, EditorTabSetRecord> change)
    {
        if (change == null) throw new ArgumentNullException(nameof(change));
        EditorTabSetRecord? unsaved, made = null;
        lock (_gate) unsaved = _unsavedSet;
        try
        {
            await PutSetAsync(stored => made = change(unsaved == null ? stored : Merged(unsaved, stored))).ConfigureAwait(false);
        }
        catch (Exception ex) when (made != null || unsaved != null)   // a set that cannot be read is the caller's, as before
        {
            made ??= change(unsaved);
            lock (_gate) _unsavedSet = made;
            SetFailure(FailureOf(ex));
            return;
        }
        lock (_gate) _unsavedSet = null;
        await RetryAsync().ConfigureAwait(false);
    }

    // Read, change, write; from the start again when another window wrote it in between. That window got on, so this ends; the
    // count is for a browser that never gives back what it was given.
    private async Task PutSetAsync(Func<EditorTabSetRecord?, EditorTabSetRecord> change)
    {
        for (int attempt = 0; attempt < 50; attempt++)
        {
            var raw = await _store.GetAsync(StoreNames.EditorTabs, SetKey).ConfigureAwait(false);
            var set = change(SetOf(raw));
            if (await _store.SetIfSameAsync(StoreNames.EditorTabs, SetKey, raw, JsonSerializer.Serialize(set)).ConfigureAwait(false)) return;
        }
        await WriteSetAsync(change(await ReadSetAsync().ConfigureAwait(false))).ConfigureAwait(false);
    }

    private Task WriteSetAsync(EditorTabSetRecord set) => _store.SetAsync(StoreNames.EditorTabs, SetKey, JsonSerializer.Serialize(set));

    public async Task<bool> CreateSetAsync(EditorTabSetRecord set)
    {
        if (set == null) throw new ArgumentNullException(nameof(set));
        try
        {
            return await _store.AddAsync(StoreNames.EditorTabs, SetKey, JsonSerializer.Serialize(set)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            lock (_gate) _unsavedSet = set;
            SetFailure(FailureOf(ex));
            return true;   // this window's tabs, for as long as it is open
        }
    }

    public Task<EditorTabSetRecord?> RestoreSetAsync()
    {
        lock (_gate)
        {
            if (_unsavedSet is { } set)
                return Task.FromResult<EditorTabSetRecord?>(new() { Order = set.Order.ToList(), ActiveId = set.ActiveId, NextDefaultNumber = set.NextDefaultNumber, Version = set.Version });
        }
        return ReadSetAsync();
    }

    private async Task<EditorTabSetRecord?> ReadSetAsync() => SetOf(await _store.GetAsync(StoreNames.EditorTabs, SetKey).ConfigureAwait(false));

    private static EditorTabSetRecord? SetOf(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try { return JsonSerializer.Deserialize<EditorTabSetRecord>(raw); }
        catch (JsonException) { return null; }
    }

    public Task ClearAsync()
    {
        lock (_gate)
        {
            if (_pending.Remove((StoreNames.EditorSession, Key), out var entry)) entry.Cts.Cancel();
        }
        return _store.DeleteAsync(StoreNames.EditorSession, Key);
    }

    public async Task ClearTabsAsync()
    {
        lock (_gate)
        {
            foreach (var p in _pending.Values) p.Cts.Cancel();
            _pending.Clear();
            _unsaved.Clear();
            _known.Clear();
            _unsavedSet = null;
            _tabsGeneration++;   // a tab save already past its debounce writes nothing now
        }
        await _store.ClearAsync(StoreNames.EditorTabs).ConfigureAwait(false);
        await _store.DeleteAsync(StoreNames.EditorSession, Key).ConfigureAwait(false);
        SetFailure(EditorStoreFailure.None);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var p in _pending.Values)
            {
                p.Cts.Cancel();
                p.Cts.Dispose();
            }
            _pending.Clear();
        }
    }
}
