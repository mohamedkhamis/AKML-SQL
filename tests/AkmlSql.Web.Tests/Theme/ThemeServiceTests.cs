using System.Collections.Generic;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using Xunit;

namespace AkmlSql.Web.Tests.Theme;

/// <summary>
/// Spec 021 (web edition) -- M2 task T035. Covers <see cref="ThemeService"/> with an
/// in-memory IndexedDB adapter and a recording-only <see cref="IThemeApplier"/>: the
/// service is verified to (a) start at System default, (b) persist + restore the
/// override across instances, and (c) call the applier when the mode changes.
/// </summary>
public sealed class ThemeServiceTests
{
    private sealed class RecordingApplier : IThemeApplier
    {
        public List<ThemeMode> Applied { get; } = new();
        public int Forgets { get; private set; }
        public ThemeMode? Mirror { get; set; }
        public Task ApplyAsync(ThemeMode mode)
        {
            Applied.Add(mode);
            Mirror = mode;
            return Task.CompletedTask;
        }

        public Task<ThemeMode?> RememberedAsync() => Task.FromResult(Mirror);

        public Task ForgetAsync()
        {
            Forgets++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Default_mode_on_a_fresh_store_is_System()
    {
        var store = new InMemoryIndexedDbAdapter();
        var applier = new RecordingApplier();
        var service = new ThemeService(store, applier);

        await service.InitializeAsync();

        Assert.Equal(ThemeMode.System, service.Current);
        Assert.Contains(ThemeMode.System, applier.Applied);
    }

    [Fact]
    public async Task SetAsync_updates_Current_and_calls_the_applier()
    {
        var store = new InMemoryIndexedDbAdapter();
        var applier = new RecordingApplier();
        var service = new ThemeService(store, applier);
        await service.InitializeAsync();

        await service.SetAsync(ThemeMode.Dark);

        Assert.Equal(ThemeMode.Dark, service.Current);
        Assert.Contains(ThemeMode.Dark, applier.Applied);
    }

    [Fact]
    public async Task SetAsync_persists_the_choice_so_a_fresh_instance_restores_it()
    {
        var store = new InMemoryIndexedDbAdapter();
        var firstApplier = new RecordingApplier();
        var first = new ThemeService(store, firstApplier);
        await first.InitializeAsync();
        await first.SetAsync(ThemeMode.HighContrast);

        // Construct a second service over the SAME store -- it should restore HighContrast.
        var secondApplier = new RecordingApplier();
        var second = new ThemeService(store, secondApplier);
        await second.InitializeAsync();

        Assert.Equal(ThemeMode.HighContrast, second.Current);
        Assert.Contains(ThemeMode.HighContrast, secondApplier.Applied);
    }

    [Fact]
    public async Task SetAsync_no_op_when_mode_is_unchanged()
    {
        var store = new InMemoryIndexedDbAdapter();
        var applier = new RecordingApplier();
        var service = new ThemeService(store, applier);
        await service.InitializeAsync();
        applier.Applied.Clear();

        // System is the current mode; setting it again should be a no-op.
        await service.SetAsync(ThemeMode.System);
        Assert.Empty(applier.Applied);
    }

    [Fact]
    public async Task Changed_event_fires_when_mode_changes()
    {
        var store = new InMemoryIndexedDbAdapter();
        var applier = new RecordingApplier();
        var service = new ThemeService(store, applier);
        await service.InitializeAsync();

        var fired = 0;
        service.Changed += () => fired++;

        await service.SetAsync(ThemeMode.Light);
        await service.SetAsync(ThemeMode.Light); // no-op
        await service.SetAsync(ThemeMode.Dark);

        Assert.Equal(2, fired);
    }

    // ── UI test 2026-12-29, SI-15 — the sign-in page keeps the theme this browser showed last ──────

    private const string Engine = "engine-1";
    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly RecordingApplier _browser = new();

    /// <summary>A page load: which database is used is chosen first, then the theme is read from it.</summary>
    private async Task<(ThemeService Theme, BrowserUserData Data)> LoadPageAsync()
    {
        var connections = new Bridge.FakeConnectionStore();
        await connections.AddAsync(new EngineConnection { Id = Engine, Name = "Server" });
        await connections.SetActiveIdAsync(Engine);
        var data = new BrowserUserData(_db, connections, new InMemoryWebCryptoWrapper());
        await data.InitializeAsync();
        var theme = new ThemeService(_db, _browser, data);
        await theme.InitializeAsync();
        return (theme, data);
    }

    private async Task<(ThemeService Theme, BrowserUserData Data)> SignInAsync(string user)
    {
        var (_, data) = await LoadPageAsync();
        await data.SaveSignInAsync(Engine, user, user, "token-" + user);
        return await LoadPageAsync();
    }

    [Theory]
    [InlineData(ThemeMode.HighContrast)]
    [InlineData(ThemeMode.Dark)]
    public async Task The_sign_in_page_keeps_the_theme_of_the_person_who_signed_out(ThemeMode mode)
    {
        var (theme, data) = await SignInAsync("keeper");
        await theme.SetAsync(mode);
        await data.ClearSignInAsync();

        for (var reload = 0; reload < 2; reload++)
        {
            (theme, data) = await LoadPageAsync();
            Assert.Null(data.UserDatabase);
            Assert.Equal(mode, theme.Current);
            Assert.Equal(mode, _browser.Mirror);
        }
        Assert.Null(await _db.GetAsync(StoreNames.ThemePreference, "current"));   // shown only: not a choice for this browser's shared data
    }

    [Fact]
    public async Task The_next_person_gets_the_theme_of_their_own_account()
    {
        var (theme, data) = await SignInAsync("keeper");
        await theme.SetAsync(ThemeMode.HighContrast);
        await data.ClearSignInAsync();

        (theme, data) = await SignInAsync("dev");
        Assert.Equal(ThemeMode.System, theme.Current);
        await data.ClearSignInAsync();
        (theme, data) = await SignInAsync("keeper");

        Assert.Equal(ThemeMode.HighContrast, theme.Current);
    }

    [Fact]
    public async Task Removing_this_browsers_data_removes_the_theme_as_well()
    {
        var (theme, data) = await SignInAsync("keeper");
        await theme.SetAsync(ThemeMode.HighContrast);
        await data.ClearSignInAsync();
        await data.RemoveThisBrowsersDataAsync();

        (theme, _) = await LoadPageAsync();

        Assert.Equal(ThemeMode.System, theme.Current);
        Assert.Equal(ThemeMode.System, _browser.Mirror);
    }

    [Fact]
    public async Task Without_team_mode_the_stored_choice_counts_not_the_mirror()
    {
        _browser.Mirror = ThemeMode.Dark;

        var (theme, _) = await LoadPageAsync();

        Assert.Equal(ThemeMode.System, theme.Current);
    }

    // ── Spec 041 (T131, research R47, R54) — Restore defaults ──────────────────────────────────

    [Fact]
    public async Task Reset_deletes_the_record_even_when_already_on_System_and_forgets_the_boot_mirror()
    {
        var store = new InMemoryIndexedDbAdapter();
        store.Seed(StoreNames.ThemePreference, "current", "{\"Mode\":0}");   // a stored System
        var applier = new RecordingApplier();
        var service = new ThemeService(store, applier);
        await service.InitializeAsync();
        Assert.Equal(ThemeMode.System, service.Current);
        int changed = 0;
        service.Changed += () => changed++;

        await service.ResetAsync();

        Assert.Null(await store.GetAsync(StoreNames.ThemePreference, "current"));
        Assert.Equal(1, applier.Forgets);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Reset_from_Dark_goes_back_to_System()
    {
        var store = new InMemoryIndexedDbAdapter();
        var applier = new RecordingApplier();
        var service = new ThemeService(store, applier);
        await service.InitializeAsync();
        await service.SetAsync(ThemeMode.Dark);
        applier.Applied.Clear();

        await service.ResetAsync();

        Assert.Equal(ThemeMode.System, service.Current);
        Assert.Equal(new[] { ThemeMode.System }, applier.Applied);
        Assert.Null(await store.GetAsync(StoreNames.ThemePreference, "current"));
    }
}
