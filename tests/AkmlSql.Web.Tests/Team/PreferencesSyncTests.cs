using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using AkmlSql.Web.Tests.Settings;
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
        await host.Queries.ResetAsync(); clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(2, admin.PreferenceRequests.Count(r => r.Action == "set"));
        await host.Analysis.ResetAsync(); clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(3, admin.PreferenceRequests.Count(r => r.Action == "set"));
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
