using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Text;
using AkmlSql.Web.Services.Settings;

namespace AkmlSql.Web.Services;

public interface IPreferencesSync
{
    Task StartAsync();

    /// <summary>Sends the settings changed here now, without waiting for the two quiet seconds; nothing when none was changed.</summary>
    Task PushAsync();

    /// <summary>
    /// UI test 2026-12-29, ST-1: the defaults of these sections (their export keys) were restored. Every setting in them counts
    /// as changed, also one that already had its default here: this page may be behind the account.
    /// </summary>
    Task DefaultsRestoredAsync(IEnumerable<string> sections) => Task.CompletedTask;

    /// <summary>ST-1: a settings file was imported. Every setting taken from it counts as changed; what the import skipped does not.</summary>
    Task SettingsImportedAsync(string json) => Task.CompletedTask;

    /// <summary>Why the settings are not in step with the server (a read or a save that failed), in words to show; null while they are.</summary>
    string? Error { get; }

    /// <summary>Spec 048 (review R42): raised when <see cref="Error"/> changes, so a page that shows it can render again.</summary>
    event Action? Changed { add { } remove { } }
}

/// <summary>
/// One signed-in page's settings synchronization (spec 048, research R18, contracts/web-ui.md §12). AI, layout and secrets
/// never enter its document.
/// <para>
/// Only the settings the user changed are sent (UI test 2026-12-29, ST-1), as a merge patch that the engine puts into the
/// account's document, so a page left open never writes its old copy over what another browser saved since. The answer is the
/// merged document: what others changed is taken over here, and that is no change of this page. The engine coming or going is
/// no change either (review R15). A read or a save that failed is tried again (review R42): what changed here meanwhile stays
/// in this browser and is sent as soon as the server answers, instead of being dropped or overwritten by the server's copy.
/// </para>
/// <para>
/// The patch is also kept in this browser's own database at once (UI review 2026-12-03, TM11), so a page left before the two
/// quiet seconds does not lose it: the next page, or another tab of this browser with its own next save, puts it on top of the
/// account's document, whoever saved meanwhile.
/// </para>
/// </summary>
public sealed class PreferencesSync : IPreferencesSync, IDisposable
{
    public static readonly string[] Sections = { "general", "editor", "format", "queries", "codeAnalysis" };
    internal const string ReadError =
        "Your settings could not be read from the AKML server. Changes you make stay in this browser and are sent when it answers.";
    internal const string SaveError =
        "Your settings could not be saved on the AKML server. They stay in this browser and are sent again when it answers.";
    private const string StampKey = "team-settings-sync";

    // UI review 2026-12-03, TM11: the changes not yet sent, kept in this browser's own database, so a page left within the two
    // quiet seconds does not lose them: { "patch", "replacesRules" }. The tabs of a browser share it, and each save sends all of
    // it: a closed tab cannot send its own. Before ST-1 it was only the server stamp the change was made on.
    private const string OwedKey = "team-settings-owed";
    private const string Format = "format", RulesSection = "codeAnalysis", Rules = "ruleOverrides";
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    // Review R42: a read or a save that failed is tried again after 5 s, then 10, 20, 40 and every 60 s.
    private static readonly TimeSpan FirstRetry = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan LastRetry = TimeSpan.FromSeconds(60);

    private readonly ITeamAdminClient _admin;
    private readonly ISettingsPortability _portability;
    private readonly IIndexedDbAdapter _db;
    private readonly IThemeService _theme;
    private readonly IEditorSettingsStore _editor;
    private readonly IExecutionSettingsStore _queries;
    private readonly IAnalysisSettingsStore _analysis;
    private readonly IProfileStore _profiles;
    private readonly TimeProvider _clock;
    private readonly IWorkspaceStatus? _status;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ITimer? _timer;

    // _attempted: the first read was asked for (nothing before it is the user's change). _started: a read succeeded.
    private bool _attempted, _started, _disposed;
    private int _failures;
    private DateTimeOffset? _stamp;

    // ST-1. _base: what this browser would export had the user changed nothing since the account was last read or saved. Not
    // the account's own document: that may hold what this page does not know or cannot take (a value out of range).
    // _pending: the changes the server does not have yet, as a patch over the sections; _sending: those on their way.
    // The rules flags: the rule list was replaced as a whole (restored or imported), so rules the account has beside it go too.
    private JsonObject _base = new(), _pending = new();
    private JsonObject? _sending;
    private bool _replacesRules, _sendingReplacesRules;
    // What this class writes itself: the section being reset or imported, and the style taken over from the account.
    private string? _writing, _takingStyle;
    private int _stylesChosen;
    private readonly SemaphoreSlim _markGate = new(1, 1);
    // The mark found is from before ST-1: the stamp it holds.
    private bool _oldMark;
    private DateTimeOffset? _oldMarkBase;

    public string? Error { get; private set; }

    public event Action? Changed;

    public PreferencesSync(ITeamAdminClient admin, ISettingsPortability portability, IIndexedDbAdapter db,
        IThemeService theme, IEditorSettingsStore editor, IExecutionSettingsStore queries, IAnalysisSettingsStore analysis,
        IProfileStore profiles, TimeProvider? clock = null)
        : this(admin, portability, db, theme, editor, queries, analysis, profiles, clock, status: null)
    {
    }

    /// <param name="status">Where a failure is said once, in the status bar (review R42); null says it nowhere but <see cref="Error"/>.</param>
    public PreferencesSync(ITeamAdminClient admin, ISettingsPortability portability, IIndexedDbAdapter db,
        IThemeService theme, IEditorSettingsStore editor, IExecutionSettingsStore queries, IAnalysisSettingsStore analysis,
        IProfileStore profiles, TimeProvider? clock = null, IWorkspaceStatus? status = null)
    {
        _admin = admin; _portability = portability; _db = db; _theme = theme; _editor = editor; _queries = queries; _analysis = analysis;
        _profiles = profiles; _clock = clock ?? TimeProvider.System; _status = status;
        _theme.Changed += OnThemeChanged; _editor.Changed += OnEditorChanged; _queries.Changed += OnQueriesChanged;
        _analysis.Changed += OnAnalysisChanged; _profiles.ActiveStyleChanged += OnFormatChanged;
        _editor.Reloaded += OnEditorReloaded; _queries.Reloaded += OnQueriesReloaded; _analysis.Reloaded += OnAnalysisReloaded;
        _profiles.StylesChanged += OnEngineOrStylesChanged;
    }

    public async Task StartAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_started || _disposed) return;
            if (!_attempted) await LoadAsync().ConfigureAwait(false);
            var response = await _admin.PreferencesAsync(new()).ConfigureAwait(false);
            if (!response.Ok) { Failed(ReadError); return; }

            // Restoring a backup can move the server's revision backwards or remove its settings document.
            // Discard pending changes based on the replaced store before accepting further edits.
            if (_stamp.HasValue && (!response.UpdatedUtc.HasValue || response.UpdatedUtc < _stamp))
            {
                _pending = new(); _replacesRules = _oldMark = false;
                foreach (var section in _portability.Sections.Where(section => Sections.Contains(section.ExportKey)))
                {
                    _writing = section.ExportKey;
                    await section.ResetAsync().ConfigureAwait(false);
                    _writing = null;
                    _base[section.ExportKey] = await ExportAsync(section.ExportKey).ConfigureAwait(false);
                }
                await _db.DeleteAsync(StoreNames.AnalysisSettings, OwedKey).ConfigureAwait(false);
            }
            else if (_oldMark)
            {
                // A mark from before ST-1 does not say what was changed. While the account still holds the document the change was
                // made on, all of this browser's settings are that document with the change; otherwise the account wins (TM11).
                // The later of the mark's base and the stamp this browser stored: a save of its own is not "the account moved".
                var basedOn = _oldMarkBase.HasValue && _stamp.HasValue && _oldMarkBase < _stamp ? _stamp : _oldMarkBase;
                if (response.UpdatedUtc == basedOn)
                {
                    _pending = await ExportAsync(Sections).ConfigureAwait(false);
                    _replacesRules = true;
                }
                _oldMark = false;
            }

            if (response.Json != null && await TakeAsync(response.Json).ConfigureAwait(false) is { } problem) { Failed(problem); return; }
            if (response.UpdatedUtc != _stamp) await RememberAsync(response.UpdatedUtc).ConfigureAwait(false);
            await KeepMarkAsync().ConfigureAwait(false);
            _started = true;
            if (_pending.Count == 0) { Succeeded(); return; }
        }
        catch (Exception) { Failed(ReadError); return; }
        finally { _writing = null; _gate.Release(); }

        await PushAsync().ConfigureAwait(false);
    }

    /// <summary>What this browser keeps between pages, and its settings as this page found them.</summary>
    private async Task LoadAsync()
    {
        var stored = await _db.GetAsync(StoreNames.AnalysisSettings, StampKey).ConfigureAwait(false);
        if (stored != null) { try { _stamp = JsonSerializer.Deserialize<DateTimeOffset?>(stored); } catch (JsonException) { } }
        var owed = await _db.GetAsync(StoreNames.AnalysisSettings, OwedKey).ConfigureAwait(false);
        if (ReadMark(owed) is { } mark) { _pending = mark.Patch; _replacesRules = mark.ReplacesRules; }
        else if (owed != null)
        {
            _oldMark = true;
            try { _oldMarkBase = JsonSerializer.Deserialize<DateTimeOffset?>(owed); } catch (JsonException) { }
        }
        _base = await ExportAsync(Sections).ConfigureAwait(false);
        // Two tabs write whole sections, so the last one can have stored its old value over a change the mark still holds.
        foreach (var section in Sections.Where(s => s != Format && _pending[s] is JsonObject))
        {
            var wanted = JsonMergePatch.Apply((JsonObject)SectionOf(_base, section).DeepClone(), SectionOf(_pending, section));
            if (Differs(wanted, SectionOf(_base, section))) await Import(section, wanted).ConfigureAwait(false);
        }
        _attempted = true;
    }

    private void OnThemeChanged() => OnSettingChanged("general");
    private void OnEditorChanged() => OnSettingChanged("editor");
    private void OnQueriesChanged() => OnSettingChanged("queries");
    private void OnAnalysisChanged() => OnSettingChanged(RulesSection);
    private void OnEditorReloaded() => OnReloaded("editor");
    private void OnQueriesReloaded() => OnReloaded("queries");
    private void OnAnalysisReloaded() => OnReloaded(RulesSection);

    /// <summary>
    /// A setting the user changed (never a reconnect: review R15). Sent after two seconds of quiet. What is taken over from the
    /// account raises this too once it is stored, and is told apart by its value: by then <see cref="_base"/> has it.
    /// </summary>
    private void OnSettingChanged(string section)
    {
        // Before the first read nothing here is the user's change.
        if (_attempted && !_disposed && _writing != section) _ = NoteChangeAsync(section);
    }

    private async Task NoteChangeAsync(string section)
    {
        try
        {
            if (Note(section, await ExportAsync(section).ConfigureAwait(false))) await OweAsync().ConfigureAwait(false);
        }
        catch (Exception) { /* the mark could not be written: the change is still owed in memory; a page that stays sends it */ }
    }

    /// <summary>
    /// The active style was chosen or reset. That is always sent: what this page exported before may be the default style only
    /// because the engine that has the chosen one was away.
    /// </summary>
    private void OnFormatChanged()
    {
        if (!_attempted || _disposed || _writing == Format) return;
        if (_takingStyle == null) _stylesChosen++;
        _ = NoteStyleAsync(_takingStyle);
    }

    private async Task NoteStyleAsync(string? taking)
    {
        try
        {
            var now = await ExportAsync(Format).ConfigureAwait(false);
            // The echo of the style taken over; with the engine gone meanwhile, the default is shown in its place.
            if (taking != null && (IsStyle(now, taking) || !_profiles.EngineStylesAvailable)) return;
            _pending[Format] = now;
            await OweAsync().ConfigureAwait(false);
        }
        catch (Exception) { /* as in NoteChangeAsync */ }
    }

    private Task OweAsync()
    {
        Arm(Quiet);
        return KeepMarkAsync();
    }

    /// <summary>Puts what the user changed in a section into the patch; false when that says nothing new.</summary>
    private bool Note(string section, JsonObject now)
    {
        // What was changed before is sent as it is now, also when it is back at its old value: the last change wins.
        var before = SectionOf(_pending, section);
        var changed = (JsonObject)before.DeepClone();
        foreach (var key in changed.Select(p => p.Key).ToArray()) Refresh(changed, key, now);
        JsonMergePatch.Combine(changed, JsonMergePatch.Diff(SectionOf(_base, section), now));
        if (JsonNode.DeepEquals(changed, before)) return false;
        _pending[section] = changed;
        return true;
    }

    private static void Refresh(JsonObject patch, string key, JsonObject now)
    {
        now.TryGetPropertyValue(key, out var value);
        if (patch[key] is JsonObject inner && value is JsonObject innerNow)
            foreach (var k in inner.Select(p => p.Key).ToArray()) Refresh(inner, k, innerNow);
        else patch[key] = value?.DeepClone();
    }

    /// <summary>A store read again what another tab of this browser saved: that tab sends it, so it is no change of this page.</summary>
    private void OnReloaded(string section)
    {
        if (_attempted && !_disposed) _ = TakeReloadedAsync(section);
    }

    private async Task TakeReloadedAsync(string section)
    {
        try { _base[section] = await ExportAsync(section).ConfigureAwait(false); }
        catch (Exception) { /* the record could not be read: the page shows what it had */ }
    }

    public async Task DefaultsRestoredAsync(IEnumerable<string> sections)
    {
        if (!_attempted || _disposed) return;
        await NoteAllAsync(await ExportAsync(sections.Where(s => Sections.Contains(s)).ToArray()).ConfigureAwait(false)).ConfigureAwait(false);
    }

    public async Task SettingsImportedAsync(string json)
    {
        if (!_attempted || _disposed || SectionsOf(json) is not { } named) return;
        foreach (var section in named.Where(s => !CanRead(s.Key, s.Value)).Select(s => s.Key).ToArray()) named.Remove(section);
        await NoteAllAsync(named).ConfigureAwait(false);
    }

    /// <summary>Every setting in <paramref name="named"/> counts as changed, with the value it has here now.</summary>
    private async Task NoteAllAsync(JsonObject named)
    {
        var changed = Named(named, await ExportAsync(Sections).ConfigureAwait(false));
        if (changed.Count == 0) return;
        if (SectionOf(changed, RulesSection)[Rules] != null) _replacesRules = true;
        JsonMergePatch.Combine(_pending, changed);
        try { await OweAsync().ConfigureAwait(false); }
        catch (Exception) { /* as in NoteChangeAsync */ }
    }

    private static JsonObject Named(JsonObject named, JsonObject now)
    {
        var changed = new JsonObject();
        foreach (var item in named)
        {
            if (item.Value == null || now[item.Key] is not { } value) continue;
            if (item.Value is JsonObject inner && value is JsonObject innerNow && item.Key != Rules)
            {
                var found = Named(inner, innerNow);
                if (found.Count > 0) changed[item.Key] = found;
            }
            // An import skips a style this browser does not have.
            else if (item.Key != "activeStyleId" || JsonNode.DeepEquals(item.Value, value)) changed[item.Key] = value.DeepClone();
        }
        return changed;
    }

    /// <summary>An import skips a section as a whole when one value in it is of the wrong kind: then the file changed nothing in it.</summary>
    private static bool CanRead(string section, JsonNode? value)
    {
        var element = JsonSerializer.SerializeToElement(value);
        return section switch
        {
            "general" => SettingsJson.Read<GeneralSettingsSection.GeneralDto>(element) != null,
            "editor" => SettingsJson.Read<EditorSettingsSection.EditorDto>(element) != null,
            Format => SettingsJson.Read<FormatSettingsSection.FormatDto>(element) != null,
            "queries" => SettingsJson.Read<QueriesSettingsSection.QueriesDto>(element) != null,
            RulesSection => SettingsJson.Read<CodeAnalysisSettingsSection.CodeAnalysisDto>(element) != null,
            _ => false,
        };
    }

    /// <summary>The patch holds the whole rule list: the account's rules that are not in it are removed.</summary>
    private static void RemoveOtherRules(JsonObject patch, JsonObject account)
    {
        if (SectionOf(patch, RulesSection)[Rules] is not JsonObject rules || SectionOf(account, RulesSection)[Rules] is not JsonObject theirs) return;
        foreach (var rule in theirs.Where(r => rules[r.Key] == null)) rules[rule.Key] = null;
    }

    /// <summary>
    /// TM11: written at once, so a change is still owed if the page goes before it is saved. What <paramref name="saved"/> has is
    /// owed no longer, whichever tab wrote it; what another tab changed since stays. Removed when nothing is left.
    /// </summary>
    private async Task KeepMarkAsync(JsonObject? saved = null, bool savedRules = false)
    {
        await _markGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var stored = await _db.GetAsync(StoreNames.AnalysisSettings, OwedKey).ConfigureAwait(false);
            var mark = ReadMark(stored);
            var owed = (JsonObject?)mark?.Patch.DeepClone() ?? new();
            if (saved != null) RemoveSaved(owed, saved);
            if (_sending != null) JsonMergePatch.Combine(owed, _sending);
            JsonMergePatch.Combine(owed, _pending);
            var rules = _replacesRules || (_sending != null && _sendingReplacesRules) || (mark?.ReplacesRules == true && !savedRules);
            if (owed.Count == 0)
            {
                if (stored != null) await _db.DeleteAsync(StoreNames.AnalysisSettings, OwedKey).ConfigureAwait(false);
            }
            else if (mark is not { } old || old.ReplacesRules != rules || !JsonNode.DeepEquals(old.Patch, owed))
                await _db.SetAsync(StoreNames.AnalysisSettings, OwedKey, new JsonObject { ["patch"] = owed, ["replacesRules"] = rules }.ToJsonString()).ConfigureAwait(false);
        }
        finally { _markGate.Release(); }
    }

    private static void RemoveSaved(JsonObject owed, JsonObject saved)
    {
        foreach (var key in owed.Select(p => p.Key).ToArray())
        {
            if (!saved.TryGetPropertyValue(key, out var value)) continue;
            if (owed[key] is JsonObject inner && value is JsonObject innerSaved)
            {
                RemoveSaved(inner, innerSaved);
                if (inner.Count == 0) owed.Remove(key);
            }
            else if (JsonNode.DeepEquals(owed[key], value)) owed.Remove(key);
        }
    }

    /// <summary>A mark's patch and rule flag; null when there is none, or it is from before ST-1.</summary>
    private static (JsonObject Patch, bool ReplacesRules)? ReadMark(string? text)
    {
        try
        {
            if (text == null || JsonNode.Parse(text) is not JsonObject mark || mark["patch"] is not JsonObject patch) return null;
            return ((JsonObject)patch.DeepClone(), mark["replacesRules"]?.GetValueKind() == JsonValueKind.True);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The engine came or went, or a style was edited. Not a settings change (review R15): nothing is marked to send. It is
    /// only a good moment to try again a read or a save that is owed (review R42).
    /// </summary>
    private void OnEngineOrStylesChanged()
    {
        if (!_attempted || _writing != null || _takingStyle != null || _disposed) return;
        if (!_started || (_pending.Count > 0 && Error != null)) Arm(Quiet);
    }

    private void Arm(TimeSpan due)
    {
        _timer?.Dispose();
        _timer = _clock.CreateTimer(_ => _ = PushAsync(), null, due, Timeout.InfiniteTimeSpan);
    }

    public async Task PushAsync()
    {
        if (_disposed) return;
        if (!_started) { await StartAsync().ConfigureAwait(false); return; }   // sends what is owed itself once the read succeeds
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed || _pending.Count == 0) return;
            _timer?.Dispose(); _timer = null;
            // What other tabs of this browser left unsent goes with it: one that was closed cannot send its own (its mark is all there is).
            var mark = ReadMark(await _db.GetAsync(StoreNames.AnalysisSettings, OwedKey).ConfigureAwait(false));
            JsonObject? account = null;
            var replaces = _replacesRules || mark?.ReplacesRules == true;
            if (replaces)
            {
                var now = await _admin.PreferencesAsync(new()).ConfigureAwait(false);
                if (!now.Ok) { Failed(SaveError); return; }
                account = now.Json == null ? null : SectionsOf(now.Json);
            }
            // A change made from here on is one after this save.
            _sending = _pending; _pending = new();
            _sendingReplacesRules = _replacesRules; _replacesRules = false;
            _base = JsonMergePatch.Apply((JsonObject)_base.DeepClone(), _sending);
            var patch = JsonMergePatch.Combine(mark?.Patch ?? new(), _sending);
            if (account != null) RemoveOtherRules(patch, account);
            // The whole document too: for an account that has none yet, and for an older engine, which stores it as it is.
            var document = (JsonObject)JsonNode.Parse(await _portability.ExportSubsetAsync(_clock.GetUtcNow(), Sections).ConfigureAwait(false))!;
            JsonMergePatch.Apply((JsonObject)document["sections"]!, patch);
            var response = await _admin.PreferencesAsync(new() { Action = "set", Json = document.ToJsonString(), BaseUpdatedUtc = _stamp, Patch = patch.ToJsonString() }).ConfigureAwait(false);
            if (!response.Ok) { PutBack(); Failed(SaveError); return; }
            _sending = null;
            if (response.UpdatedUtc is { } at) await RememberAsync(at).ConfigureAwait(false);
            await KeepMarkAsync(patch, replaces).ConfigureAwait(false);
            Succeeded();
            if (response.Json == null) return;
            try { await TakeAsync(response.Json).ConfigureAwait(false); }
            catch (Exception) { /* saved all the same; what could not be taken over now is taken by the next save or page */ }
        }
        catch (Exception) { PutBack(); if (_pending.Count > 0) Failed(SaveError); }
        finally { _gate.Release(); }
    }

    /// <summary>A save that failed: its changes are owed again, under those made since.</summary>
    private void PutBack()
    {
        if (_sending == null) return;
        _pending = JsonMergePatch.Combine(_sending, _pending);
        _replacesRules |= _sendingReplacesRules;
        _sending = null;
    }

    /// <summary>
    /// Takes over the account's document with the changes made here on top, and only the sections that say something else than this
    /// browser does. The person may go on changing settings meanwhile: each section is taken as it is at that moment, in one step,
    /// and what differs from it afterwards is a change made here. Returns why it could not.
    /// </summary>
    private async Task<string?> TakeAsync(string json)
    {
        if (SectionsOf(json, SettingsPortabilityService.Format) is not { } account)
        {
            var result = await _portability.ImportSubsetAsync(json, Sections).ConfigureAwait(false);   // not a settings document: the import says so
            return result.Ok ? null : result.Error ?? ReadError;
        }
        foreach (var section in Sections.Where(s => s != Format))
            if (account[section] is JsonObject) await TakeSectionAsync(section, account).ConfigureAwait(false);
        // Last, because looking the style up asks the engine.
        if (SectionOf(account, Format)["activeStyleId"] is JsonValue id && id.TryGetValue<string>(out var style)) await TakeStyleAsync(style).ConfigureAwait(false);
        return null;
    }

    private async Task TakeSectionAsync(string section, JsonObject account)
    {
        var here = await ExportAsync(section).ConfigureAwait(false);
        // From here until the new base is known nothing waits: the stores answer from memory and take a new value at once.
        if (Note(section, here)) _ = OweQuietlyAsync();   // a change whose event is still to come
        if (_replacesRules) RemoveOtherRules(_pending, account);
        var wanted = JsonMergePatch.Apply((JsonObject)SectionOf(account, section).DeepClone(), SectionOf(_pending, section));
        if (!Differs(wanted, here)) { _base[section] = here; return; }

        var toolbar = _queries.SessionOverride;   // saving the defaults drops it, but nobody chose new defaults here
        var import = Import(section, wanted);
        _queries.SessionOverride = toolbar;
        _base[section] = await ExportAsync(section).ConfigureAwait(false);
        await import.ConfigureAwait(false);
    }

    /// <summary>Starts writing a section. An event raised before this returns is its own; the browser's database raises it later.</summary>
    private Task Import(string section, JsonObject values)
    {
        var document = new JsonObject { ["format"] = SettingsPortabilityService.Format, ["sections"] = new JsonObject { [section] = values } };
        _writing = section;
        try { return _portability.ImportSubsetAsync(document.ToJsonString(), Sections); }
        finally { _writing = null; }
    }

    private async Task TakeStyleAsync(string id)
    {
        var chosen = _stylesChosen;
        if (_pending[Format] != null || IsStyle(await ExportAsync(Format).ConfigureAwait(false), id)) return;
        if (await _profiles.GetAsync(id).ConfigureAwait(false) == null) return;   // a style this browser does not have
        if (chosen != _stylesChosen) return;   // one was chosen here meanwhile
        _takingStyle = id;
        try { await _profiles.SetActiveIdAsync(id).ConfigureAwait(false); }
        finally { _takingStyle = null; }
    }

    private static bool IsStyle(JsonObject format, string id) => format["activeStyleId"] is JsonValue value && value.TryGetValue<string>(out var now) && now == id;

    private async Task OweQuietlyAsync()
    {
        try { await OweAsync().ConfigureAwait(false); }
        catch (Exception) { /* as in NoteChangeAsync */ }
    }

    /// <summary>Whether a setting both know has another value; one only the account has is not this page's to compare.</summary>
    private static bool Differs(JsonObject wanted, JsonObject here) => wanted.Any(item =>
        item.Value != null && here[item.Key] is { } value &&
        (item.Value is JsonObject inner && value is JsonObject innerHere && item.Key != Rules ? Differs(inner, innerHere) : !JsonNode.DeepEquals(item.Value, value)));

    private async Task<JsonObject> ExportAsync(IReadOnlyCollection<string> sections) =>
        SectionsOf(await _portability.ExportSubsetAsync(_clock.GetUtcNow(), sections).ConfigureAwait(false)) ?? new();

    private async Task<JsonObject> ExportAsync(string section) =>
        (JsonObject)SectionOf(await ExportAsync(new[] { section }).ConfigureAwait(false), section).DeepClone();

    /// <summary>A document's sections, free to be used elsewhere; null when it has none, or is not of <paramref name="format"/>.</summary>
    private static JsonObject? SectionsOf(string json, string? format = null)
    {
        try
        {
            if (JsonNode.Parse(json, documentOptions: new() { AllowDuplicateProperties = false }) is not JsonObject document || document["sections"] is not JsonObject sections) return null;
            if (format != null && !JsonNode.DeepEquals(document["format"], format)) return null;
            document.Remove("sections");
            return sections;
        }
        catch (JsonException) { return null; }
    }

    private static JsonObject SectionOf(JsonObject sections, string key) => sections[key] as JsonObject ?? new();

    private void Succeeded()
    {
        _failures = 0;
        SetError(null);
    }

    /// <summary>Says why (once per reason) and schedules the next try.</summary>
    private void Failed(string message)
    {
        SetError(message);
        if (_disposed) return;
        var seconds = Math.Min(LastRetry.TotalSeconds, FirstRetry.TotalSeconds * Math.Pow(2, Math.Min(_failures, 10)));
        _failures++;
        Arm(TimeSpan.FromSeconds(seconds));
    }

    private void SetError(string? message)
    {
        if (string.Equals(Error, message, StringComparison.Ordinal)) return;
        Error = message;
        if (message != null) _status?.SetNotice(message);
        Changed?.Invoke();
    }

    private async Task RememberAsync(DateTimeOffset? stamp)
    {
        if (stamp.HasValue)
            await _db.SetAsync(StoreNames.AnalysisSettings, StampKey, JsonSerializer.Serialize(stamp)).ConfigureAwait(false);
        else
            await _db.DeleteAsync(StoreNames.AnalysisSettings, StampKey).ConfigureAwait(false);
        _stamp = stamp;
    }

    public void Dispose()
    {
        _disposed = true; _timer?.Dispose();
        _theme.Changed -= OnThemeChanged; _editor.Changed -= OnEditorChanged; _queries.Changed -= OnQueriesChanged;
        _analysis.Changed -= OnAnalysisChanged; _profiles.ActiveStyleChanged -= OnFormatChanged;
        _editor.Reloaded -= OnEditorReloaded; _queries.Reloaded -= OnQueriesReloaded; _analysis.Reloaded -= OnAnalysisReloaded;
        _profiles.StylesChanged -= OnEngineOrStylesChanged;
    }
}
