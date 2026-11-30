using System;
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
    string? Error { get; }
}

/// <summary>One signed-in page's settings synchronization. AI, layout and secrets never enter its document.</summary>
public sealed class PreferencesSync : IPreferencesSync, IDisposable
{
    public static readonly string[] Sections = { "general", "editor", "format", "queries", "codeAnalysis" };
    private const string StampKey = "team-settings-sync";
    private readonly ITeamAdminClient _admin;
    private readonly ISettingsPortability _portability;
    private readonly IIndexedDbAdapter _db;
    private readonly IThemeService _theme;
    private readonly IEditorSettingsStore _editor;
    private readonly IExecutionSettingsStore _queries;
    private readonly IAnalysisSettingsStore _analysis;
    private readonly IProfileStore _profiles;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ITimer? _timer;
    private bool _started, _disposed, _pulling;
    private DateTimeOffset? _stamp;
    public string? Error { get; private set; }

    public PreferencesSync(ITeamAdminClient admin, ISettingsPortability portability, IIndexedDbAdapter db,
        IThemeService theme, IEditorSettingsStore editor, IExecutionSettingsStore queries, IAnalysisSettingsStore analysis,
        IProfileStore profiles, TimeProvider? clock = null)
    {
        _admin = admin; _portability = portability; _db = db; _theme = theme; _editor = editor; _queries = queries; _analysis = analysis;
        _profiles = profiles; _clock = clock ?? TimeProvider.System;
        _theme.Changed += Changed; _editor.Changed += Changed; _queries.Changed += Changed; _analysis.Changed += Changed; _profiles.StylesChanged += Changed;
    }
    public async Task StartAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_started || _disposed) return;
            var stored = await _db.GetAsync(StoreNames.AnalysisSettings, StampKey).ConfigureAwait(false);
            if (stored != null) { try { _stamp = JsonSerializer.Deserialize<DateTimeOffset?>(stored); } catch (JsonException) { } }
            var response = await _admin.PreferencesAsync(new()).ConfigureAwait(false);
            if (!response.Ok) { Error = "Your settings could not be read from the AKML server."; return; }
            if (response.Json != null && response.UpdatedUtc.HasValue && (!_stamp.HasValue || response.UpdatedUtc > _stamp))
            {
                _pulling = true;
                var result = await _portability.ImportSubsetAsync(response.Json, Sections).ConfigureAwait(false);
                if (!result.Ok) { Error = result.Error; return; }
                await RememberAsync(response.UpdatedUtc.Value).ConfigureAwait(false);
            }
            _started = true; Error = null;
        }
        catch (Exception) { Error = "Your settings could not be read from the AKML server."; }
        finally { _pulling = false; _gate.Release(); }
    }
    private void Changed()
    {
        if (!_started || _pulling || _disposed) return;
        _timer?.Dispose();
        _timer = _clock.CreateTimer(_ => _ = PushAsync(), null, TimeSpan.FromSeconds(2), Timeout.InfiniteTimeSpan);
    }
    public async Task PushAsync()
    {
        _timer?.Dispose(); _timer = null;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            var json = await _portability.ExportSubsetAsync(_clock.GetUtcNow(), Sections).ConfigureAwait(false);
            var response = await _admin.PreferencesAsync(new() { Action = "set", Json = json, BaseUpdatedUtc = _stamp }).ConfigureAwait(false);
            if (!response.Ok) { Error = "Your settings could not be saved on the AKML server."; return; }
            if (response.UpdatedUtc is { } at) await RememberAsync(at).ConfigureAwait(false);
            Error = null;
        }
        catch (Exception) { Error = "Your settings could not be saved on the AKML server."; }
        finally { _gate.Release(); }
    }
    private async Task RememberAsync(DateTimeOffset stamp)
    {
        _stamp = stamp;
        await _db.SetAsync(StoreNames.AnalysisSettings, StampKey, JsonSerializer.Serialize(stamp)).ConfigureAwait(false);
    }
    public void Dispose()
    {
        _disposed = true; _timer?.Dispose();
        _theme.Changed -= Changed; _editor.Changed -= Changed; _queries.Changed -= Changed; _analysis.Changed -= Changed; _profiles.StylesChanged -= Changed;
    }
}
