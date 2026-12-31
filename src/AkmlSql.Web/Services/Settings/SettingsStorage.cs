using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Services.Settings;

/// <summary>
/// UI test 2026-12-29, CN-11: the browser storage as the settings use it. A setting works from the moment it is changed, also while the
/// browser cannot store it (its storage is full): the value is kept here for as long as the page is open, one message that stays says
/// so, and it is stored with the next setting that can be. Before, the change was half made and the page said "Something went wrong".
/// CA-1, CA-2: only this window's change is kept, over what is stored when it is read. Another window's later choice (Fully local, say)
/// counts here too and is not written over.
/// What a person must know is not saved (an AI agent, a snippet, a style) does not go through here.
/// </summary>
internal sealed class SettingsStorage : IIndexedDbAdapter
{
    internal const string FullText =
        "This browser's storage is full. A setting you change works now, but may have its old value again after a reload.";
    internal const string OtherText =
        "This browser could not store a setting. It works now, but may have its old value again after a reload.";

    /// <summary>For what does not go through here: it was not saved, and why.</summary>
    internal static string NotStoredText(string name, JSException ex) =>
        EditorSessionStore.FailureOf(ex) == EditorStoreFailure.StorageFull
            ? $"This browser's storage is full, so {name} was not saved."
            : $"This browser could not store {name}. Try again.";

    private readonly IIndexedDbAdapter _inner;
    private readonly INotificationService _notifications;

    /// <summary>What the browser refused. The value is null for a record that should be gone.</summary>
    private sealed class Kept(string? value, long write)
    {
        public string? Value { get; } = value;

        /// <summary>The number of its write.</summary>
        public long Write { get; } = write;

        /// <summary>What was stored when the change was made; not known until it could be read.</summary>
        public string? Before { get; set; }
        public bool IsBeforeKnown { get; set; }
    }

    private readonly ConcurrentDictionary<(string Store, string Key), Kept> _kept = new();
    private readonly ConcurrentDictionary<(string Store, string Key), string> _defaults = new();

    // The newest write of every record: an older one that ends, fails or is repeated after it changes nothing any more.
    private readonly ConcurrentDictionary<(string Store, string Key), long> _newest = new();
    private long _writes;
    private bool _told;
    private bool _storingKept;

    public SettingsStorage(IIndexedDbAdapter inner, INotificationService notifications)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
    }

    public string? SelectedUserDatabase => _inner.SelectedUserDatabase;

    /// <summary>What a record that is not there, or an older one that lacks a setting, stands for: needed to tell what was changed in it.</summary>
    internal static void SetDefaults(IIndexedDbAdapter storage, string store, string key, string json)
    {
        if (storage is SettingsStorage settings) settings._defaults[(store, key)] = json;
    }

    public async Task<string?> GetAsync(string store, string key)
    {
        string? stored;
        try { stored = await _inner.GetAsync(store, key).ConfigureAwait(false); }
        catch (JSException) when (_kept.TryGetValue((store, key), out var only)) { return only.Value; }
        return _kept.TryGetValue((store, key), out var kept) ? Current(store, key, kept, stored) : stored;
    }

    public async Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store)
    {
        var stored = await _inner.ListAsync(store).ConfigureAwait(false);
        var kept = _kept.Where(k => k.Key.Store == store).ToList();
        if (kept.Count == 0) return stored;
        return stored.Where(r => !kept.Exists(k => k.Key.Key == r.Key))
            .Concat(kept
                .Select(k => (k.Key.Key, Value: Current(store, k.Key.Key, k.Value, stored.FirstOrDefault(r => r.Key == k.Key.Key).Value)))
                .Where(r => r.Value != null).Select(r => new KeyValuePair<string, string>(r.Key, r.Value!)))
            .ToList();
    }

    /// <summary>The value that counts: the kept change and what was stored since. For the same setting the later choice, the stored one, wins.</summary>
    private string? Current(string store, string key, Kept kept, string? stored)
    {
        if (!kept.IsBeforeKnown) (kept.Before, kept.IsBeforeKnown) = (stored, true);
        if (stored == kept.Before) return kept.Value;
        var defaults = _defaults.TryGetValue((store, key), out var json) ? ObjectOf(json) : null;
        return Full(kept.Before) is { } before && Full(kept.Value) is { } mine && Full(stored) is { } theirs
            ? Merged(before, mine, theirs).ToJsonString()
            : stored;   // one value, such as the active agent: there is nothing to put together

        JsonObject? Full(string? text)
        {
            var record = text == null && defaults != null ? new JsonObject() : ObjectOf(text);
            foreach (var setting in defaults ?? new())
                if (record?.ContainsKey(setting.Key) == false) record[setting.Key] = setting.Value?.DeepClone();
            return record;
        }
    }

    private static JsonObject? ObjectOf(string? json)
    {
        if (json == null) return null;
        try { return JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject; }
        catch (JsonException) { return null; }
    }

    private static JsonObject Merged(JsonObject before, JsonObject mine, JsonObject theirs)
    {
        var merged = (JsonObject)theirs.DeepClone();
        foreach (var key in mine.Select(p => p.Key).Union(before.Select(p => p.Key)))
        {
            bool had = before.TryGetPropertyValue(key, out var old), has = mine.TryGetPropertyValue(key, out var value);
            bool stands = theirs.TryGetPropertyValue(key, out var other);
            if (value is JsonObject inner && other is JsonObject otherInner)
                merged[key] = Merged(old as JsonObject ?? new(), inner, otherInner);
            else if (had != stands || !JsonNode.DeepEquals(old, other)) continue;   // changed by another window since
            else if (has) merged[key] = value?.DeepClone();
            else merged.Remove(key);
        }
        return merged;
    }

    public Task SetAsync(string store, string key, string valueJson) => WriteAsync(store, key, valueJson);

    public Task DeleteAsync(string store, string key) => WriteAsync(store, key, null);

    public async Task ClearAsync(string store)
    {
        foreach (var record in await ListAsync(store).ConfigureAwait(false)) await DeleteAsync(store, record.Key).ConfigureAwait(false);
    }

    private async Task WriteAsync(string store, string key, string? json)
    {
        var record = (store, key);
        var write = Interlocked.Increment(ref _writes);
        _newest[record] = write;
        try { await StoreAsync(store, key, json).ConfigureAwait(false); }
        catch (JSException ex)
        {
            if (_newest[record] != write) return;   // the newer value is stored, or says itself that it is not
            _kept[record] = new Kept(json, write);
            if (!_told)
            {
                _told = true;
                _notifications.NotifyUntilDismissed(
                    EditorSessionStore.FailureOf(ex) == EditorStoreFailure.StorageFull ? FullText : OtherText, NotificationKind.Error);
            }
            await GetAsync(store, key).ConfigureAwait(false);   // notes what is stored now
            return;
        }
        if (_newest[record] == write) _kept.TryRemove(record, out _);
        if (_told && !_storingKept) await StoreKeptAsync().ConfigureAwait(false);
    }

    private Task StoreAsync(string store, string key, string? json) =>
        json == null ? _inner.DeleteAsync(store, key) : _inner.SetAsync(store, key, json);

    /// <summary>The browser stores again: what it refused before goes with it.</summary>
    private async Task StoreKeptAsync()
    {
        _storingKept = true;
        try
        {
            foreach (var kept in _kept.ToArray())
            {
                var (store, key) = kept.Key;
                try
                {
                    var stored = await _inner.GetAsync(store, key).ConfigureAwait(false);
                    if (_newest[kept.Key] != kept.Value.Write) continue;   // changed meanwhile: the older value must not go over the newer
                    await StoreAsync(store, key, Current(store, key, kept.Value, stored)).ConfigureAwait(false);
                }
                catch (JSException) { return; }
                _kept.TryRemove(kept);   // not when it was changed meanwhile
            }
            if (!_kept.IsEmpty) return;
            _told = false;
            _notifications.Dismiss(FullText);
            _notifications.Dismiss(OtherText);
        }
        finally { _storingKept = false; }
    }
}
