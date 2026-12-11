using System;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services.Settings;

namespace AkmlSql.Web.Services;

public interface IPreferencesSync
{
    Task StartAsync();
    Task PushAsync();

    /// <summary>Why the settings are not in step with the server (a read or a save that failed), in words to show; null while they are.</summary>
    string? Error { get; }

    /// <summary>Spec 048 (review R42): raised when <see cref="Error"/> changes, so a page that shows it can render again.</summary>
    event Action? Changed { add { } remove { } }
}

/// <summary>
/// One signed-in page's settings synchronization (spec 048, research R18, contracts/web-ui.md §12). AI, layout and secrets
/// never enter its document.
/// <para>
/// Only a setting the user changed is sent (review R15): the engine coming or going is not a change, so a page left open
/// never writes its old copy over what another browser saved since. A read or a save that failed is tried again (review
/// R42): what changed here meanwhile stays in this browser and is sent as soon as the server answers, instead of being
/// dropped or overwritten by the server's copy.
/// </para>
/// <para>
/// A change is also marked as owed in this browser's own database at once (UI review 2026-12-03, TM11), with the server
/// stamp it was based on, so a page left before the two quiet seconds does not lose it: the next page sends it while the
/// account still holds that document, and otherwise takes the account's newer one.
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

    // UI review 2026-12-03, TM11: a change not yet sent, kept in this browser's own database with the server stamp it was
    // made on, so a page left within the two quiet seconds does not lose it. Its presence means "owed".
    private const string OwedKey = "team-settings-owed";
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
    // _dirty: the user changed a setting that the server does not have yet.
    private bool _attempted, _started, _disposed, _pulling, _dirty, _stampRead;
    private int _failures;
    private DateTimeOffset? _stamp;
    // TM11: an earlier page's unsent change (its value is the stamp it was based on); decided at the first read that succeeds.
    private bool _carried;
    private DateTimeOffset? _carriedBase;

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
        _theme.Changed += OnSettingChanged; _editor.Changed += OnSettingChanged; _queries.Changed += OnSettingChanged;
        _analysis.Changed += OnSettingChanged; _profiles.ActiveStyleChanged += OnSettingChanged;
        _profiles.StylesChanged += OnEngineOrStylesChanged;
    }

    public async Task StartAsync()
    {
        var owed = false;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_started || _disposed) return;
            _attempted = true;
            if (!_stampRead)
            {
                var stored = await _db.GetAsync(StoreNames.AnalysisSettings, StampKey).ConfigureAwait(false);
                if (stored != null) { try { _stamp = JsonSerializer.Deserialize<DateTimeOffset?>(stored); } catch (JsonException) { } }
                var mark = await _db.GetAsync(StoreNames.AnalysisSettings, OwedKey).ConfigureAwait(false);
                if (mark != null)
                {
                    _carried = true;
                    try { _carriedBase = JsonSerializer.Deserialize<DateTimeOffset?>(mark); } catch (JsonException) { }
                }
                _stampRead = true;
            }
            var response = await _admin.PreferencesAsync(new()).ConfigureAwait(false);
            if (!response.Ok) { Failed(ReadError); return; }

            // TM11: a change an earlier page made and could not send. It is the latest write only while the account still
            // holds the document it was based on; if the account moved since (or this browser had never read it), the
            // account's document wins below and the change is dropped, so the browsers agree again (R15: no old document
            // goes over a newer one).
            // Restoring a backup can move the server's revision backwards or remove its settings document.
            // Discard pending changes based on the replaced store before accepting further edits.
            var restored = _stamp.HasValue && (!response.UpdatedUtc.HasValue || response.UpdatedUtc < _stamp);
            var dropCarried = restored;
            if (restored)
            {
                _pulling = true;
                _dirty = false;
                foreach (var section in _portability.Sections.Where(section => Sections.Contains(section.ExportKey)))
                    await section.ResetAsync().ConfigureAwait(false);
            }
            else if (_carried)
            {
                // The later of the mark's base and the stamp this browser stored: a save of its own is not "the account moved".
                var basedOn = _carriedBase.HasValue && _stamp.HasValue ? (_carriedBase > _stamp ? _carriedBase : _stamp) : _carriedBase;
                var accountMoved = response.UpdatedUtc != basedOn;
                if (accountMoved) dropCarried = true;
                else _dirty = true;
            }

            // Review R42: a setting changed here since the read first failed is the latest write (last writer wins, R18): it
            // is sent below, and the server's copy is not applied over it.
            if (!_dirty && response.Json != null && response.UpdatedUtc.HasValue && response.UpdatedUtc != _stamp)
            {
                _pulling = true;
                var result = await _portability.ImportSubsetAsync(response.Json, Sections).ConfigureAwait(false);
                if (!result.Ok) { Failed(result.Error ?? ReadError); return; }
            }
            if (dropCarried && !_dirty) await _db.DeleteAsync(StoreNames.AnalysisSettings, OwedKey).ConfigureAwait(false);
            if (!_dirty && response.UpdatedUtc != _stamp) await RememberAsync(response.UpdatedUtc).ConfigureAwait(false);
            _carried = false;
            _started = true;
            owed = _dirty;
            if (!owed) Succeeded();
        }
        catch (Exception) { Failed(ReadError); }
        finally { _pulling = false; _gate.Release(); }

        if (owed) await PushAsync().ConfigureAwait(false);
    }

    /// <summary>A setting the user changed (never a reconnect: review R15). Sent after two seconds of quiet.</summary>
    private void OnSettingChanged()
    {
        // Before the first read nothing here is the user's change, and while a pull is applied the stores echo the server.
        if (!_attempted || _pulling || _disposed) return;
        _dirty = true;
        _ = NoteOwedAsync(_stamp);
        Arm(Quiet);
    }

    /// <summary>TM11: written at once, so the change is still owed if the page goes before it is sent.</summary>
    private async Task NoteOwedAsync(DateTimeOffset? basedOn)
    {
        try { await _db.SetAsync(StoreNames.AnalysisSettings, OwedKey, JsonSerializer.Serialize(basedOn)).ConfigureAwait(false); }
        catch (Exception) { /* the change is still owed in memory; a page that stays sends it */ }
    }

    /// <summary>
    /// The engine came or went, or a style was edited. Not a settings change (review R15): nothing is marked to send. It is
    /// only a good moment to try again a read or a save that is owed (review R42).
    /// </summary>
    private void OnEngineOrStylesChanged()
    {
        if (!_attempted || _pulling || _disposed) return;
        if (!_started || (_dirty && Error != null)) Arm(Quiet);
    }

    private void Arm(TimeSpan due)
    {
        _timer?.Dispose();
        _timer = _clock.CreateTimer(_ => _ = FlushAsync(), null, due, Timeout.InfiniteTimeSpan);
    }

    private async Task FlushAsync()
    {
        if (_disposed) return;
        if (!_started) await StartAsync().ConfigureAwait(false);   // sends what is owed itself once the read succeeds
        else if (_dirty) await PushAsync().ConfigureAwait(false);
    }

    public async Task PushAsync()
    {
        _timer?.Dispose(); _timer = null;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _attempted = true;
            _dirty = false;   // a change made while this is on its way marks it again
            var json = await _portability.ExportSubsetAsync(_clock.GetUtcNow(), Sections).ConfigureAwait(false);
            var response = await _admin.PreferencesAsync(new() { Action = "set", Json = json, BaseUpdatedUtc = _stamp }).ConfigureAwait(false);
            if (!response.Ok) { _dirty = true; Failed(SaveError); return; }
            if (response.UpdatedUtc is { } at) await RememberAsync(at).ConfigureAwait(false);
            // TM11: nothing is owed any more, unless a change came while this was on its way (it wrote the mark again).
            // That change is now based on the document just saved: the mark moves to its stamp.
            if (!_dirty) await _db.DeleteAsync(StoreNames.AnalysisSettings, OwedKey).ConfigureAwait(false);
            else await NoteOwedAsync(_stamp).ConfigureAwait(false);
            // The server now holds this page's document: there is nothing older left to read.
            _started = true;
            Succeeded();
        }
        catch (Exception) { _dirty = true; Failed(SaveError); }
        finally { _gate.Release(); }
    }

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
        _theme.Changed -= OnSettingChanged; _editor.Changed -= OnSettingChanged; _queries.Changed -= OnSettingChanged;
        _analysis.Changed -= OnSettingChanged; _profiles.ActiveStyleChanged -= OnSettingChanged;
        _profiles.StylesChanged -= OnEngineOrStylesChanged;
    }
}
