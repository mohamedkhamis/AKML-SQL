using System.Text.Json;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Settings;
using Bunit;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, SN-6: the account's settings name a style that is no longer on the server. A browser that never used
/// the style kept its own choice and said nothing, so Format looked different there for no visible reason.
/// </summary>
public sealed class MissingTeamStyleTests
{
    private const string Told = "Your settings name the style “Shared style”, but this AKML server does not have it. It may have been removed from the team or deleted. Format uses “Khamis Style”.";

    private readonly SettingsStoresHost _host = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly FakeTeamAdminClient _admin = new();
    private readonly ManualPreferenceTime _clock = new();
    private readonly FakeEngineBridge _bridge = new() { EngineCapabilities = new[] { "styles.sqlprompt.v1" }, LastHandshake = new() { TeamMode = TeamStates.On } };
    private ProfileInfo[]? _styles = { new() { Name = "Mine style", Source = "user" } };
    private readonly ProfileStore _profiles;
    private readonly SettingsPortabilityService _portability;

    public MissingTeamStyleTests()
    {
        _bridge.SetState(BridgeState.Open);
        _bridge.RequestAnswer = (type, request) => type switch
        {
            MessageTypes.ProfileList => new ProfileListResponse { Profiles = _styles! },
            MessageTypes.ProfileGet => Get(((ProfileGetRequest)request).Name),
            _ => null
        };
        _profiles = new ProfileStore(_host.Db, _bridge, _notifications);
        _portability = new SettingsPortabilityService(new ISettingsSection[] { new FormatSettingsSection(_profiles) });
        Account("engine:Shared style");
    }

    private ProfileGetResponse Get(string name)
    {
        if (_styles?.Any(s => s.Name == name) != true) return new() { Success = false, ErrorMessage = "Style not found" };
        var profile = new FormattingProfile();
        profile.Metadata.Name = name;
        return new() { Success = true, Name = name, ProfileJson = ProfileSerializer.Serialize(profile) };
    }

    private static string Document(string style) => JsonSerializer.Serialize(new { format = "akmlsql-web-settings", version = 1, sections = new { format = new { activeStyleId = style } } });
    private void Account(string style) =>
        _admin.PreferenceAnswer = r => new() { Ok = true, Json = r.Action == "set" ? r.Json : Document(style), UpdatedUtc = _clock.GetUtcNow() };

    private PreferencesSync Sync() => new(_admin, _portability, _host.Db, _host.Theme, _host.Editor, _host.Queries, _host.Analysis, _profiles, _clock);

    [Fact]
    public async Task A_browser_that_never_had_the_style_says_that_it_is_gone_once()
    {
        using var sync = Sync();
        await sync.StartAsync();

        var (text, kind) = Assert.Single(_notifications.Sent);
        Assert.Equal(Told, text);
        Assert.Equal(NotificationKind.Warning, kind);
        Assert.Equal("builtin.khamis", await _profiles.GetActiveIdAsync());

        Assert.Null(await _profiles.GetAsync("engine:Shared style"));   // asked again: told already
        Assert.Single(_notifications.Sent);
    }

    [Fact]
    public async Task The_message_names_the_style_this_browser_uses_and_the_account_hears_of_it()
    {
        await _profiles.SetActiveIdAsync("engine:Mine style");
        var changes = 0;
        _profiles.ActiveStyleChanged += () => changes++;

        Assert.Null(await _profiles.GetAsync("engine:Shared style"));

        Assert.EndsWith("Format uses “Mine style”.", Assert.Single(_notifications.Sent).Text);
        Assert.Equal(1, changes);   // the settings sync answers with this browser's style, so the next browser is not told again
        Assert.Equal("engine:Mine style", await _profiles.GetActiveIdAsync());
    }

    [Fact]
    public async Task The_active_style_that_goes_while_a_page_is_open_is_told_as_before()
    {
        _styles = new[] { new ProfileInfo { Name = "Shared style", Source = "team" } };
        await _profiles.ListAsync();
        await _profiles.SetActiveIdAsync("engine:Shared style");
        _styles = Array.Empty<ProfileInfo>();

        Assert.Null(await _profiles.GetAsync("engine:Shared style"));

        Assert.Equal("The style “Shared style” is gone: it was removed from the team or deleted. Format now uses “Khamis Style”.", Assert.Single(_notifications.Sent).Text);
        Assert.Equal("builtin.khamis", await _profiles.GetActiveIdAsync());
    }

    /// <summary>The page found the style gone before it read the account's settings: they kept its name, and the next page told again in other words.</summary>
    [Fact]
    public async Task A_style_found_gone_while_the_page_loads_is_told_once_and_the_account_hears_of_it()
    {
        _styles = new[] { new ProfileInfo { Name = "Shared style", Source = "team" } };
        await _profiles.ListAsync();
        await _profiles.SetActiveIdAsync("engine:Shared style");
        _styles = Array.Empty<ProfileInfo>();
        await _profiles.ListAsync();
        Assert.Equal("builtin.khamis", await _profiles.GetActiveIdAsync());   // the editor's picker asks first
        Assert.StartsWith("The style “Shared style” is gone", Assert.Single(_notifications.Sent).Text);

        using var sync = Sync();
        await sync.StartAsync();
        _clock.Advance(TimeSpan.FromSeconds(2));

        Assert.True(SpinWait.SpinUntil(() => _admin.PreferenceRequests.Any(r => r.Action == "set"), 2000));
        Assert.Contains("\"activeStyleId\":\"builtin.khamis\"", _admin.PreferenceRequests.First(r => r.Action == "set").Patch);
        Assert.Single(_notifications.Sent);
    }

    [Fact]
    public async Task A_style_that_is_there_and_a_list_the_engine_could_not_give_say_nothing()
    {
        Account("engine:Mine style");
        using var sync = Sync();
        await sync.StartAsync();
        Assert.Equal("engine:Mine style", await _profiles.GetActiveIdAsync());

        _styles = null;   // the listing fails: it proves nothing
        Assert.Null(await _profiles.GetAsync("engine:Shared style"));
        Assert.Empty(_notifications.Sent);
    }

    [Fact]
    public async Task Outside_Team_mode_nothing_is_said()
    {
        _bridge.LastHandshake = new();
        Assert.Null(await _profiles.GetAsync("engine:Shared style"));
        Assert.Empty(_notifications.Sent);
    }
}
