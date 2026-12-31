using AkmlSql.Core.Config;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using Microsoft.JSInterop;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test 2026-12-29, CN-11: with the browser's storage full, changing a setting ended in "Something went wrong. Reload the page" and
/// the change was half made: the theme was neither shown nor said.
/// </summary>
public sealed class SettingsStorageTests
{
    private const string Quota = "QuotaExceededError: The current transaction exceeded its quota limitations.";

    private readonly RecordingIndexedDbAdapter _db = new();
    private readonly NotificationService _notes = new();
    private readonly SettingsStorage _storage;

    public SettingsStorageTests() => _storage = new SettingsStorage(_db, _notes);

    [Fact]
    public async Task A_setting_that_cannot_be_stored_works_all_the_same_and_one_message_says_for_how_long()
    {
        var editor = new EditorSettingsStore(_storage);
        var applier = new RecordingApplier();
        var theme = new ThemeService(_storage, applier);
        int changes = 0;
        editor.Changed += () => changes++;
        theme.Changed += () => changes++;
        _db.Refusal = Quota;

        await theme.SetAsync(ThemeMode.Dark);
        await editor.SetAsync(new EditorSettings { FontSize = 20 });

        Assert.Equal(ThemeMode.Dark, Assert.Single(applier.Applied));
        Assert.Equal(2, changes);
        var note = Assert.Single(_notes.Visible);
        Assert.Equal(SettingsStorage.FullText, note.Text);
        Assert.Equal(NotificationKind.Error, note.Kind);

        await editor.ReloadAsync();   // Settings › Editor reads its record again when it opens
        Assert.Equal(20, (await editor.GetAsync()).FontSize);
        Assert.Equal(new EditorSettings().FontSize, (await new EditorSettingsStore(_db).GetAsync()).FontSize);   // the next visit
    }

    [Fact]
    public async Task What_was_refused_is_stored_with_the_next_setting_that_can_be_and_the_message_goes()
    {
        var editor = new EditorSettingsStore(_storage);
        var queries = new ExecutionSettingsStore(_storage);
        await queries.SetAsync(new ExecutionSettings { MaxRows = 100 });
        _db.Refusal = Quota;
        await editor.SetAsync(new EditorSettings { FontSize = 20 });
        await queries.ResetAsync();
        Assert.Equal(new ExecutionSettings().MaxRows, (await queries.GetAsync()).MaxRows);

        _db.Refusal = null;
        await new ThemeService(_storage, new RecordingApplier()).SetAsync(ThemeMode.Light);

        Assert.Empty(_notes.Visible);
        Assert.Equal(20, (await new EditorSettingsStore(_db).GetAsync()).FontSize);
        Assert.Equal(new ExecutionSettings().MaxRows, (await new ExecutionSettingsStore(_db).GetAsync()).MaxRows);

        _db.Refusal = "AbortError: The transaction was aborted.";
        await editor.SetAsync(new EditorSettings { FontSize = 22 });
        Assert.Equal(SettingsStorage.OtherText, Assert.Single(_notes.Visible).Text);
    }

    [Fact]
    public async Task The_workspace_layout_and_the_active_agent_work_too()
    {
        var layout = new WorkspaceLayoutStore(_storage);
        var agent = new AiPreference(_storage);
        await layout.SetAsync(WorkspaceLayoutFields.SchemaWidth, 300);
        await agent.SetActiveAsync("a1");
        _db.Refusal = Quota;

        await layout.SetAsync(WorkspaceLayoutFields.SchemaWidth, 420);
        await layout.SetAsync(WorkspaceLayoutFields.NavVisible, false);
        await agent.SetActiveAsync("a2");

        Assert.Equal(420, layout.Current.SchemaWidth);
        var again = await new WorkspaceLayoutStore(_storage).LoadAsync();   // the editor page made anew
        Assert.Equal((420, false), (again.SchemaWidth, again.NavVisible));
        Assert.Equal("a2", await agent.GetActiveAsync());

        await layout.ResetAsync();
        Assert.Equal(WorkspaceLayout.Default.NavVisible, (await new WorkspaceLayoutStore(_storage).LoadAsync()).NavVisible);
    }

    // UI test 2026-12-29, CA-1, CA-2: what was refused stayed as a copy of the whole record, over everything another window stored later:
    // this window went on under "Full schema" after the other one chose Fully local, and wrote that back with its next change.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_another_window_stores_after_a_refusal_counts_here_and_this_windows_change_stays(bool nothingStoredBefore)
    {
        var (here, there) = (new AiFeatureSettingsStore(_storage), new AiFeatureSettingsStore(new SettingsStorage(_db, new NotificationService())));
        if (!nothingStoredBefore) await here.UpdateAsync(s => s.GhostTextDelayMs = 500);
        _db.Refusal = Quota;
        await here.UpdateAsync(s => { s.GhostTextEnabled = true; s.FeatureModeOverrides["chat"] = AiPrivacyMode.SchemaNamesOnly; });
        _db.Refusal = null;

        await there.UpdateAsync(s => { s.GlobalDefaultMode = AiPrivacyMode.FullyLocal; s.FeatureModeOverrides["ghosttext"] = AiPrivacyMode.FullyLocal; });

        await here.ReloadAsync();
        AssertBoth(await here.GetAsync());
        await here.UpdateAsync(s => s.GhostTextMaxRequestsPer3s = 3);
        var stored = await new AiFeatureSettingsStore(_db).GetAsync();
        AssertBoth(stored);
        Assert.Equal(3, stored.GhostTextMaxRequestsPer3s);
        Assert.Empty(_notes.Visible);

        static void AssertBoth(AiFeatureSettings settings)
        {
            Assert.Equal(AiPrivacyMode.FullyLocal, settings.GlobalDefaultMode);
            Assert.Equal(AiPrivacyMode.FullyLocal, settings.Resolve("ghosttext"));
            Assert.Equal(AiPrivacyMode.SchemaNamesOnly, settings.Resolve("chat"));
            Assert.True(settings.GhostTextEnabled);
        }
    }

    [Fact]
    public async Task What_was_refused_does_not_take_back_another_windows_choice_when_it_is_stored_at_last()
    {
        var (here, there) = (new AiFeatureSettingsStore(_storage), new AiFeatureSettingsStore(_db));
        _db.Refusal = Quota;
        await here.UpdateAsync(s => s.GhostTextDelayMs = 700);
        await here.UpdateAsync(s => s.GlobalDefaultMode = AiPrivacyMode.SchemaNamesOnly);
        _db.Refusal = null;
        await there.UpdateAsync(s => s.GlobalDefaultMode = AiPrivacyMode.FullyLocal);   // the later choice for the same setting

        await new ThemeService(_storage, new RecordingApplier()).SetAsync(ThemeMode.Dark);   // stored: the browser has space again

        await there.ReloadAsync();
        Assert.Equal((AiPrivacyMode.FullyLocal, 700), ((await there.GetAsync()).GlobalDefaultMode, (await there.GetAsync()).GhostTextDelayMs));
        Assert.Empty(_notes.Visible);
    }

    [Fact]
    public async Task An_agent_made_active_in_another_window_after_a_refusal_is_the_active_one_here()
    {
        var (here, there) = (new AiPreference(_storage), new AiPreference(_db));
        await there.SetActiveAsync("11111111111111111111111111111111");   // an id may read as a number
        _db.Refusal = Quota;
        await here.SetActiveAsync("22222222222222222222222222222222");
        Assert.Equal("22222222222222222222222222222222", await here.GetActiveAsync());
        _db.Refusal = null;

        await there.SetActiveAsync("33333333333333333333333333333333");

        Assert.Equal("33333333333333333333333333333333", await here.GetActiveAsync());
        Assert.Contains(await _storage.ListAsync(StoreNames.AiKeys), r => r.Value == "33333333333333333333333333333333");
        await new ThemeService(_storage, new RecordingApplier()).SetAsync(ThemeMode.Dark);
        Assert.Equal("33333333333333333333333333333333", await there.GetActiveAsync());
    }

    [Fact]
    public async Task Defaults_restored_while_the_browser_refused_it_keep_what_another_window_changes_later()
    {
        var (here, there) = (new EditorSettingsStore(_storage), new EditorSettingsStore(_db));
        await there.SetAsync(new EditorSettings { FontSize = 20, TabSize = 2 });
        _db.Refusal = Quota;
        await here.ResetAsync();
        _db.Refusal = null;
        await there.UpdateAsync(s => s.TabSize = 8);

        await here.ReloadAsync();

        var settings = await here.GetAsync();
        Assert.Equal((new EditorSettings().FontSize, 8), (settings.FontSize, settings.TabSize));
    }

    [Fact]
    public async Task A_failure_that_is_not_the_browsers_storage_is_not_hidden()
    {
        var storage = new SettingsStorage(new BrokenAdapter(), _notes);

        await Assert.ThrowsAsync<InvalidOperationException>(() => storage.SetAsync(StoreNames.AnalysisSettings, "k", "1"));
        Assert.Empty(_notes.Visible);
    }

    // Review of the merged change: the browser stores again, and a setting is changed while the ones that waited are written.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // its own write has not ended when the turn of the older value comes
    public async Task A_value_that_waited_does_not_go_over_the_one_chosen_meanwhile(bool stillOnItsWay)
    {
        var db = new SlowAdapter { Refuses = true };
        var storage = new SettingsStorage(db, _notes);
        await storage.SetAsync(StoreNames.AnalysisSettings, "a", "a-old");
        await storage.SetAsync(StoreNames.AnalysisSettings, "b", "b-old");
        db.Refuses = false;
        var (a, b) = (db.Hold("a-old"), db.Hold("b-old"));

        var third = storage.SetAsync(StoreNames.AnalysisSettings, "c", "c");
        var first = await db.Reached(1);   // of the two that waited, whichever it is
        var other = first == "a-old" ? "b" : "a";
        var hold = stillOnItsWay ? db.Hold("new") : null;
        var newer = storage.SetAsync(StoreNames.AnalysisSettings, other, "new");
        if (!stillOnItsWay) await newer;
        a.SetResult();
        b.SetResult();
        await third;
        hold?.SetResult();
        await newer;

        Assert.Equal("new", await db.GetAsync(StoreNames.AnalysisSettings, other));
        Assert.Equal("new", await storage.GetAsync(StoreNames.AnalysisSettings, other));
        Assert.Equal(first, await db.GetAsync(StoreNames.AnalysisSettings, first[..1]));
        Assert.Empty(_notes.Visible);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_older_write_that_ends_last_changes_nothing_of_the_newer_one(bool newerRefused)
    {
        var db = new SlowAdapter { Refuses = !newerRefused };
        var storage = new SettingsStorage(db, _notes);
        var hold = db.Hold("old");
        var older = storage.SetAsync(StoreNames.AnalysisSettings, "a", "old");
        db.Refuses = newerRefused;
        await storage.SetAsync(StoreNames.AnalysisSettings, "a", "new");

        hold.SetResult();
        await older;

        Assert.Equal("new", await storage.GetAsync(StoreNames.AnalysisSettings, "a"));
        Assert.Equal(newerRefused ? 1 : 0, _notes.Visible.Count);   // nothing to tell when the newest value is stored
    }

    /// <summary>As IndexedDB: writes take effect in the order they were asked for; the answer to one may come later.</summary>
    private sealed class SlowAdapter : IIndexedDbAdapter
    {
        private readonly InMemoryIndexedDbAdapter _db = new();
        private readonly Dictionary<string, TaskCompletionSource> _held = new();
        private readonly List<string> _reached = new();
        public bool Refuses { get; set; }

        public TaskCompletionSource Hold(string value) => _held[value] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<string> Reached(int count)
        {
            for (var i = 0; i < 500 && _reached.Count < count; i++) await Task.Delay(10);
            return _reached[count - 1];
        }

        public async Task SetAsync(string store, string key, string valueJson)
        {
            var refused = Refuses;
            if (!refused) await _db.SetAsync(store, key, valueJson);
            if (_held.TryGetValue(valueJson, out var hold))
            {
                _reached.Add(valueJson);
                await hold.Task;
            }
            if (refused) throw new JSException(Quota);
        }

        public Task<string?> GetAsync(string store, string key) => _db.GetAsync(store, key);
        public Task DeleteAsync(string store, string key) => _db.DeleteAsync(store, key);
        public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) => _db.ListAsync(store);
        public Task ClearAsync(string store) => _db.ClearAsync(store);
    }

    private sealed class RecordingApplier : IThemeApplier
    {
        public List<ThemeMode> Applied { get; } = new();
        public Task ApplyAsync(ThemeMode mode) { Applied.Add(mode); return Task.CompletedTask; }
        public Task ForgetAsync() => Task.CompletedTask;
    }

    private sealed class BrokenAdapter : IIndexedDbAdapter
    {
        public Task<string?> GetAsync(string store, string key) => Task.FromResult<string?>(null);
        public Task SetAsync(string store, string key, string valueJson) => throw new InvalidOperationException("a fault of ours");
        public Task DeleteAsync(string store, string key) => Task.CompletedTask;
        public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) =>
            Task.FromResult<IReadOnlyList<KeyValuePair<string, string>>>(Array.Empty<KeyValuePair<string, string>>());
        public Task ClearAsync(string store) => Task.CompletedTask;
    }
}
