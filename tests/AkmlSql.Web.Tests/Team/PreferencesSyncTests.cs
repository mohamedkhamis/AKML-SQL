using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Settings;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

public sealed class PreferencesSyncTests
{
    private static readonly string[] Sections = { "general", "editor", "format", "queries", "codeAnalysis" };
    [Fact]
    public async Task The_subset_export_and_import_leave_AI_and_layout_local()
    {
        var host = new SettingsStoresHost(); await host.SeedEverythingAsync();
        var method = typeof(SettingsPortabilityService).GetMethod("ExportSubsetAsync"); Assert.NotNull(method);
        var json = await (Task<string>)method!.Invoke(host.Portability, new object[] { DateTimeOffset.UtcNow, Sections })!;
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(Sections, doc.RootElement.GetProperty("sections").EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain(SettingsStoresHost.OpenAiKey, json);
        var import = typeof(SettingsPortabilityService).GetMethod("ImportSubsetAsync"); Assert.NotNull(import);
        var priorLayout = await host.Portability.ExportAsync(DateTimeOffset.UtcNow);
        var result = await (Task<SettingsImportResult>)import!.Invoke(host.Portability, new object[] {
            "{\"format\":\"akmlsql-web-settings\",\"sections\":{\"editor\":{\"fontSize\":21},\"layout\":{\"schemaVisible\":true},\"aiAssistance\":{\"activeProviderId\":\"bad\"}}}", Sections })!;
        Assert.True(result.Ok); Assert.Equal(21, (await host.Editor.GetAsync()).FontSize);
        using var before = JsonDocument.Parse(priorLayout);
        using var after = JsonDocument.Parse(await host.Portability.ExportAsync(DateTimeOffset.UtcNow));
        Assert.Equal(before.RootElement.GetProperty("sections").GetProperty("layout").GetRawText(), after.RootElement.GetProperty("sections").GetProperty("layout").GetRawText());
    }
    private static object Sync(SettingsStoresHost host, FakeTeamAdminClient admin, TimeProvider clock)
    {
        var type = typeof(ITeamAccount).Assembly.GetType("AkmlSql.Web.Services.PreferencesSync"); Assert.NotNull(type);
        return Activator.CreateInstance(type!, admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock)!;
    }
    private static Task Start(object sync) => (Task)sync.GetType().GetMethod("StartAsync")!.Invoke(sync, null)!;
    [Fact]
    public async Task A_newer_document_is_pulled_without_echoing_it_then_changes_push_after_two_seconds_of_quiet()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        admin.PreferenceAnswer = r => new() { Ok = true, Json = r.Action == "set" ? r.Json : "{\"format\":\"akmlsql-web-settings\",\"sections\":{\"editor\":{\"fontSize\":20}}}", UpdatedUtc = clock.GetUtcNow() };
        using var sync = (IDisposable)Sync(host, admin, clock);
        await Start(sync);
        Assert.Equal(20, (await host.Editor.GetAsync()).FontSize);
        Assert.DoesNotContain(admin.PreferenceRequests, r => r.Action == "set");
        await host.Theme.SetAsync(ThemeMode.Dark); clock.Advance(TimeSpan.FromSeconds(1));
        await host.Editor.SetAsync(new() { FontSize = 22 }); clock.Advance(TimeSpan.FromSeconds(1));
        Assert.DoesNotContain(admin.PreferenceRequests, r => r.Action == "set");
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(SpinWait.SpinUntil(() => admin.PreferenceRequests.Any(r => r.Action == "set"), 1000));
        var request = Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
        using var doc = JsonDocument.Parse(request.Json!);
        Assert.Equal(22, doc.RootElement.GetProperty("sections").GetProperty("editor").GetProperty("fontSize").GetInt32());
        Assert.Equal(Sections, doc.RootElement.GetProperty("sections").EnumerateObject().Select(p => p.Name));
        await host.Queries.SetAsync(new() { MaxRows = 17 }); clock.Advance(TimeSpan.FromSeconds(2));
        await host.Queries.ResetAsync(); clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(3, admin.PreferenceRequests.Count(r => r.Action == "set"));
        await host.Analysis.SetAsync(new() { Enabled = false }); clock.Advance(TimeSpan.FromSeconds(2));
        await host.Analysis.ResetAsync(); clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(5, admin.PreferenceRequests.Count(r => r.Action == "set"));
    }
    [Fact]
    public async Task Starting_again_does_not_reapply_the_same_version_or_attach_duplicate_subscriptions()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        using var sync = (IDisposable)Sync(host, admin, clock);
        await Start(sync); await Start(sync);
        Assert.Single(admin.PreferenceRequests, r => r.Action == "get");
        await host.Queries.SetAsync(new() { MaxRows = 17 }); clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
    }

    private static string ServerDocument(int fontSize) =>
        "{\"format\":\"akmlsql-web-settings\",\"sections\":{\"editor\":{\"fontSize\":" + fontSize + "}}}";
    private static int PushedFontSize(PreferencesRequest request)
    {
        using var doc = JsonDocument.Parse(request.Json!);
        return doc.RootElement.GetProperty("sections").GetProperty("editor").GetProperty("fontSize").GetInt32();
    }

    // Review R15: the profile store raises StylesChanged whenever the engine comes or goes. That is not a settings change:
    // a page whose copy may be hours old must not write it over what another browser saved since.
    [Fact]
    public async Task A_bridge_that_reconnects_pushes_nothing_and_a_chosen_style_still_does()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        var bridge = new FakeEngineBridge(); var profiles = new ProfileStore(host.Db, bridge);
        using var sync = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, profiles, clock);
        await sync.StartAsync();
        foreach (var state in new[] { BridgeState.Reconnecting, BridgeState.Connecting, BridgeState.Open })
        {
            bridge.SetState(state); clock.Advance(TimeSpan.FromSeconds(3));
        }
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.DoesNotContain(admin.PreferenceRequests, r => r.Action == "set");
        Assert.Single(admin.PreferenceRequests, r => r.Action == "get");

        await profiles.SetActiveIdAsync("builtin.collapsed"); clock.Advance(TimeSpan.FromSeconds(2));
        var request = Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
        using var doc = JsonDocument.Parse(request.Json!);
        Assert.Equal("builtin.collapsed", doc.RootElement.GetProperty("sections").GetProperty("format").GetProperty("activeStyleId").GetString());
    }

    // Review R42: one failed read used to turn the synchronization off until the page was reloaded.
    [Fact]
    public async Task A_first_read_that_fails_is_tried_again_and_a_change_made_meanwhile_is_sent_not_overwritten()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        var reachable = false;
        admin.PreferenceAnswer = r => !reachable ? new() { Ok = false }
            : new() { Ok = true, Json = r.Action == "set" ? r.Json : ServerDocument(20), UpdatedUtc = clock.GetUtcNow() };
        using var sync = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock);
        await sync.StartAsync();
        Assert.NotNull(sync.Error);

        await host.Editor.SetAsync(new() { FontSize = 22 });
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.DoesNotContain(admin.PreferenceRequests, r => r.Action == "set");
        reachable = true;
        clock.Advance(TimeSpan.FromMinutes(2));

        var request = Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
        Assert.Equal(22, PushedFontSize(request));
        Assert.Equal(22, (await host.Editor.GetAsync()).FontSize);
        Assert.Null(sync.Error);
    }

    [Fact]
    public async Task A_first_read_that_fails_is_tried_again_and_with_no_change_here_the_server_document_is_applied()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        var reachable = false;
        admin.PreferenceAnswer = r => !reachable ? new() { Ok = false }
            : new() { Ok = true, Json = r.Action == "set" ? r.Json : ServerDocument(20), UpdatedUtc = clock.GetUtcNow() };
        using var sync = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock);
        await sync.StartAsync();
        Assert.NotNull(sync.Error);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.NotNull(sync.Error);
        var failedReads = admin.PreferenceRequests.Count(r => r.Action == "get");
        Assert.True(failedReads > 1, "the read is tried again while it fails");

        reachable = true;
        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Null(sync.Error);
        Assert.Equal(20, (await host.Editor.GetAsync()).FontSize);
        Assert.DoesNotContain(admin.PreferenceRequests, r => r.Action == "set");
        Assert.Equal(failedReads + 1, admin.PreferenceRequests.Count(r => r.Action == "get"));
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(failedReads + 1, admin.PreferenceRequests.Count(r => r.Action == "get"));
    }

    [Fact]
    public async Task A_save_that_fails_is_tried_again_until_the_server_takes_it()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        var saves = true;
        admin.PreferenceAnswer = r => r.Action != "set" ? new() { Ok = true }
            : saves ? new() { Ok = true, Json = r.Json, UpdatedUtc = clock.GetUtcNow() } : new() { Ok = false };
        using var sync = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock);
        await sync.StartAsync();
        saves = false;
        await host.Editor.SetAsync(new() { FontSize = 23 }); clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
        Assert.NotNull(sync.Error);

        saves = true;
        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.Equal(2, admin.PreferenceRequests.Count(r => r.Action == "set"));
        Assert.Equal(23, PushedFontSize(admin.PreferenceRequests.Last(r => r.Action == "set")));
        Assert.Null(sync.Error);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(2, admin.PreferenceRequests.Count(r => r.Action == "set"));
    }

    // UI review 2026-12-03, TM11: a change is sent after two seconds of quiet, so a reload within them lost it. This browser
    // kept the new value and the account the old one, for good. A page is modelled as one PreferencesSync over the browser's
    // stores; the first is disposed (the reload) before its timer fires.
    [Fact]
    public async Task A_change_left_unsent_by_a_reload_is_sent_by_the_next_page_when_the_account_has_not_moved()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        var saved = clock.GetUtcNow();
        var server = ServerDocument(20);
        admin.PreferenceAnswer = r =>
        {
            if (r.Action == "set")
            {
                server = r.Json!;
                saved = clock.GetUtcNow();
            }
            return new() { Ok = true, Json = server, UpdatedUtc = saved };
        };
        using (var page = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock))
        {
            await page.StartAsync();
            await host.Editor.SetAsync(new() { FontSize = 22 });
            clock.Advance(TimeSpan.FromMilliseconds(400));
        }
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.DoesNotContain(admin.PreferenceRequests, r => r.Action == "set");

        using (var next = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock))
        {
            await next.StartAsync();
            var request = Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
            Assert.Equal(22, PushedFontSize(request));
            Assert.Equal(22, (await host.Editor.GetAsync()).FontSize);
        }

        // Once sent, nothing is owed: the page after that sends nothing.
        using var third = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock);
        await third.StartAsync();
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
        Assert.Equal(22, (await host.Editor.GetAsync()).FontSize);
    }

    // TM11: a change made while a save is on its way is owed after that save; its mark must not stay on the stamp from before
    // the save, or the next page would read "the account moved" and drop it without importing anything.
    [Fact]
    public async Task A_change_made_while_a_save_is_on_its_way_and_left_by_a_reload_is_sent_by_the_next_page()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        var saved = clock.GetUtcNow(); var server = ServerDocument(20); Func<Task>? duringSave = null;
        admin.PreferenceAnswer = r =>
        {
            if (r.Action != "set") return new() { Ok = true, Json = server, UpdatedUtc = saved };
            duringSave?.Invoke().GetAwaiter().GetResult(); duringSave = null;
            server = r.Json!; saved = clock.GetUtcNow();
            return new() { Ok = true, Json = server, UpdatedUtc = saved };
        };
        using (var page = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock))
        {
            await page.StartAsync();
            clock.Advance(TimeSpan.FromMinutes(1));
            await host.Editor.SetAsync(new() { FontSize = 22 });
            duringSave = () => host.Editor.SetAsync(new() { FontSize = 24 });
            clock.Advance(TimeSpan.FromSeconds(2));   // sends 22; 24 is made while it is on its way
            Assert.True(SpinWait.SpinUntil(() => admin.PreferenceRequests.Any(r => r.Action == "set"), 1000));
        }

        using var next = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock);
        await next.StartAsync();

        Assert.Equal(2, admin.PreferenceRequests.Count(r => r.Action == "set"));
        Assert.Equal(24, PushedFontSize(admin.PreferenceRequests.Last(r => r.Action == "set")));
        Assert.Equal(24, (await host.Editor.GetAsync()).FontSize);
    }

    // TM11 and R15, as changed by the UI test of 2026-12-29 (ST-1): the account changed elsewhere after this browser's unsent
    // change was made. The next page sends that change alone, not its old document (PreferencesMergeTests: what the account keeps).
    [Fact]
    public async Task A_change_left_unsent_by_a_reload_is_sent_alone_when_the_account_moved()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        var stamp = clock.GetUtcNow(); var fontSize = 20;
        admin.PreferenceAnswer = r => new() { Ok = true, Json = r.Action == "set" ? r.Json : ServerDocument(fontSize), UpdatedUtc = stamp };
        using (var page = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock))
        {
            await page.StartAsync();
            await host.Editor.SetAsync(new() { FontSize = 20, WordWrap = true });
        }
        clock.Advance(TimeSpan.FromMinutes(1));
        stamp = clock.GetUtcNow(); fontSize = 30;   // another browser saved since

        using var next = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock);
        await next.StartAsync();
        clock.Advance(TimeSpan.FromMinutes(1));

        var request = Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
        Assert.Equal("{\"editor\":{\"wordWrap\":true}}", request.Patch);
        Assert.Equal(30, PushedFontSize(request));
        Assert.Equal(30, (await host.Editor.GetAsync()).FontSize);
    }

    // TM11, guard, as changed by ST-1: a browser that never read the account (its first read failed, so it has no stamp) and
    // changed a setting sends, after a reload, that setting and nothing else of its own.
    [Fact]
    public async Task A_change_made_before_the_account_was_ever_read_is_sent_alone_after_a_reload()
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        var reachable = false;
        admin.PreferenceAnswer = r => !reachable ? new() { Ok = false }
            : new() { Ok = true, Json = r.Action == "set" ? r.Json : ServerDocument(20), UpdatedUtc = clock.GetUtcNow() };
        using (var page = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock))
        {
            await page.StartAsync();
            await host.Editor.SetAsync(new() { WordWrap = true });
        }
        reachable = true;

        using var next = new PreferencesSync(admin, host.Portability, host.Db, host.Theme, host.Editor, host.Queries, host.Analysis, host.Profiles, clock);
        await next.StartAsync();
        clock.Advance(TimeSpan.FromMinutes(1));

        var request = Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
        Assert.Equal("{\"editor\":{\"wordWrap\":true}}", request.Patch);
        Assert.Equal(20, (await host.Editor.GetAsync()).FontSize);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_restore_replaces_cached_settings_before_the_next_local_save(bool noDocument, bool pendingEdit)
    {
        var host = new SettingsStoresHost();
        var clock = new ManualPreferenceTime();
        var admin = new FakeTeamAdminClient();
        var defaults = (await host.Editor.GetAsync()).FontSize;
        var initialRevision = clock.GetUtcNow();
        admin.PreferenceAnswer = _ => new() { Ok = true, Json = ServerDocument(30), UpdatedUtc = initialRevision };
        using (var first = (PreferencesSync)Sync(host, admin, clock))
        {
            await first.StartAsync();
            if (pendingEdit) await host.Editor.SetAsync(new() { FontSize = 28 });
        }

        DateTimeOffset? restoredRevision = noDocument ? null : initialRevision.AddDays(-1);
        admin.PreferenceAnswer = r => r.Action == "set" ? new() { Ok = true, Json = r.Json, UpdatedUtc = initialRevision }
            : new() { Ok = true, Json = noDocument ? null : ServerDocument(20), UpdatedUtc = restoredRevision };
        using var next = (PreferencesSync)Sync(host, admin, clock);
        await next.StartAsync();
        clock.Advance(TimeSpan.FromSeconds(3));
        Assert.DoesNotContain(admin.PreferenceRequests, r => r.Action == "set");
        Assert.Equal(noDocument ? defaults : 20, (await host.Editor.GetAsync()).FontSize);

        await host.Theme.SetAsync(ThemeMode.Dark);
        clock.Advance(TimeSpan.FromSeconds(3));
        var save = Assert.Single(admin.PreferenceRequests, r => r.Action == "set");
        Assert.Equal(noDocument ? defaults : 20, PushedFontSize(save));
        Assert.Equal(restoredRevision, save.BaseUpdatedUtc);
    }

    // Review R42: nothing read Error. Registered as Program.cs registers it, the service says a failure once in the status
    // bar and raises Changed for a page that shows it.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_failure_is_said_once_in_the_status_bar_and_announced_until_the_server_answers(bool manualClock)
    {
        var host = new SettingsStoresHost(); var clock = new ManualPreferenceTime(); var admin = new FakeTeamAdminClient();
        var status = new WorkspaceStatus(); var reachable = false;
        admin.PreferenceAnswer = _ => new() { Ok = reachable };
        var services = new ServiceCollection();
        services.AddSingleton<ITeamAdminClient>(admin).AddSingleton<ISettingsPortability>(host.Portability).AddSingleton<IIndexedDbAdapter>(host.Db)
            .AddSingleton<IThemeService>(host.Theme).AddSingleton<IEditorSettingsStore>(host.Editor).AddSingleton<IExecutionSettingsStore>(host.Queries)
            .AddSingleton<IAnalysisSettingsStore>(host.Analysis).AddSingleton<IProfileStore>(host.Profiles).AddSingleton<IWorkspaceStatus>(status);
        if (manualClock) services.AddSingleton<TimeProvider>(clock);   // Program.cs registers none: the system clock is used
        services.AddSingleton<IPreferencesSync, PreferencesSync>();
        using var provider = services.BuildServiceProvider();
        var sync = provider.GetRequiredService<IPreferencesSync>();
        var changes = 0; sync.Changed += () => changes++;

        await sync.StartAsync();

        Assert.Equal("Your settings could not be read from the AKML server. Changes you make stay in this browser and are sent when it answers.", sync.Error);
        Assert.Equal(sync.Error, status.Notice);
        Assert.Equal(1, changes);
        if (!manualClock) return;

        status.SetNotice(null);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Null(status.Notice);
        Assert.Equal(1, changes);
        reachable = true;
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(sync.Error);
        Assert.Equal(2, changes);
    }
}

internal sealed class ManualPreferenceTime : TimeProvider
{
    private DateTimeOffset _now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
    private readonly List<ManualTimer> _timers = new();
    public override DateTimeOffset GetUtcNow() => _now;
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ManualTimer(this, callback, state); _timers.Add(timer); timer.Change(dueTime, period); return timer;
    }
    internal void Advance(TimeSpan amount)
    {
        _now += amount;
        foreach (var timer in _timers.Where(t => t.At <= _now).ToArray()) timer.Fire();
    }
    private sealed class ManualTimer(ManualPreferenceTime clock, TimerCallback callback, object? state) : ITimer
    {
        internal DateTimeOffset At { get; private set; } = DateTimeOffset.MaxValue;
        public bool Change(TimeSpan dueTime, TimeSpan period) { At = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : clock._now + dueTime; return true; }
        internal void Fire() { At = DateTimeOffset.MaxValue; callback(state); }
        public void Dispose() => At = DateTimeOffset.MaxValue;
        public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
    }
}
