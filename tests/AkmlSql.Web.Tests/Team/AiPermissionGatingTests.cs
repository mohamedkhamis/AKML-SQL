using System.Net;
using System.Runtime.CompilerServices;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Settings;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T101, T110, FR-025, web-ui.md §7): without ai.use in Team mode nothing reaches an AI provider from this browser —
/// the AI client refuses every call and connection test itself (zero HTTP requests), ghost text asks nothing, the AI panel's
/// command is off with the reason, and Settings › AI assistance shows "Your role does not include AI assistance." A
/// permissions change shows or hides it without a reload. Without Team mode nothing changes.
/// </summary>
public sealed class AiPermissionGatingTests : BunitContext
{
    private readonly FakeTeamAccount _team = new();

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"content\":[{\"type\":\"text\",\"text\":\"OK\"}]}") });
        }
    }

    private static async Task<(AiClientFactory Client, RecordingHandler Http, string AgentId)> ClientAsync(ITeamAccount? team)
    {
        var db = new InMemoryIndexedDbAdapter();
        var vault = new AiKeyVault(db, new InMemoryWebCryptoWrapper());
        var agent = new AiProviderConfig
        {
            Id = Guid.NewGuid().ToString("N"), ProviderId = "anthropic", DisplayName = "Claude", Model = "claude-sonnet-5-5",
            CreatedUtc = DateTime.UtcNow.ToString("O"),
        };
        await vault.SaveAgentAsync(agent, "sk-test-key");
        var http = new RecordingHandler();
        return (new AiClientFactory(vault, new HttpClient(http), new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter()), team), http, agent.Id);
    }

    [Fact]
    public async Task Without_ai_use_the_client_sends_nothing_and_says_why()
    {
        _team.As("ana", TeamPermissions.RunRead);
        var (client, http, agent) = await ClientAsync(_team);

        var send = await Assert.ThrowsAsync<AiNotPermittedException>(() => client.SendAsync(agent, new AiChatRequest { UserPrompt = "hi" }, CancellationToken.None));
        await Assert.ThrowsAsync<AiNotPermittedException>(async () =>
        {
            await foreach (var _ in client.StreamAsync(agent, new AiChatRequest { UserPrompt = "hi" }, CancellationToken.None)) { }
        });
        var test = await client.TestAsync(new AiProviderConfig { ProviderId = "anthropic", Model = "m" }, "sk", CancellationToken.None);

        Assert.Equal("Your role does not include AI assistance.", send.Message);
        Assert.False(test.Success);
        Assert.Equal(AiPermission.NotPermittedText, test.Message);
        Assert.Equal(0, http.Requests);
    }

    [Fact]
    public async Task With_ai_use_or_without_team_mode_the_client_calls_the_provider()
    {
        _team.As("ana", TeamPermissions.AiUse);
        var (allowed, allowedHttp, agent) = await ClientAsync(_team);
        await allowed.SendAsync(agent, new AiChatRequest { UserPrompt = "hi" }, CancellationToken.None);

        var (single, singleHttp, singleAgent) = await ClientAsync(new FakeTeamAccount());
        await single.SendAsync(singleAgent, new AiChatRequest { UserPrompt = "hi" }, CancellationToken.None);

        Assert.Equal(1, allowedHttp.Requests);
        Assert.Equal(1, singleHttp.Requests);
    }

    private sealed class CountingClient : IAiClientFactory
    {
        public int Calls { get; private set; }

        public Task<string> SendAsync(string providerId, AiChatRequest request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult("SELECT 1");
        }

#pragma warning disable CS1998
        public async IAsyncEnumerable<string> StreamAsync(string providerId, AiChatRequest request, [EnumeratorCancellation] CancellationToken ct)
        {
            Calls++;
            yield return "x";
        }
#pragma warning restore CS1998

        public bool IsOriginAllowed(string providerId, string origin) => true;
        public bool IsBrowserDirectCapable(string providerId) => true;
    }

    private sealed class Preference : IAiPreference
    {
        public Task<string> GetActiveAsync() => Task.FromResult("anthropic");
        public Task SetActiveAsync(string providerId) => Task.CompletedTask;
    }

    private sealed class NoSchema : IAiSchemaContextProvider
    {
        public Task<string> GetSchemaTextAsync(string featureId, string? promptOrSql, CancellationToken ct) => Task.FromResult(string.Empty);
    }

    [Fact]
    public async Task Without_ai_use_there_is_no_ghost_text_and_no_call()
    {
        _team.As("ana", TeamPermissions.RunRead);
        var settings = new AiFeatureSettingsStore(new InMemoryIndexedDbAdapter());
        await settings.SetAsync(new AiFeatureSettings { GhostTextEnabled = true, GhostTextMaxRequestsPer3s = 5, GlobalDefaultMode = AiPrivacyMode.FullSchema });
        var client = new CountingClient();
        var ghost = new AiGhostTextService(client, new Preference(), new NoSchema(), settings, team: _team);

        Assert.Null(await ghost.CompleteAsync("SELECT * FROM ", CancellationToken.None));
        Assert.Equal(0, client.Calls);

        _team.Account!.Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.AiUse };   // permissionsChanged: no reload
        Assert.NotNull(await ghost.CompleteAsync("SELECT * FROM ", CancellationToken.None));
        Assert.Equal(1, client.Calls);
    }

    private sealed class Host(string? reason) : IWorkspaceViewHost
    {
        public WorkspaceLayout Layout => WorkspaceLayout.Default;
        public Task ToggleNavAsync() => Task.CompletedTask;
        public Task ToggleSchemaAsync() => Task.CompletedTask;
        public Task ToggleResultsAsync() => Task.CompletedTask;
        public Task ToggleAiAsync() => Task.CompletedTask;
        public Task ToggleMaximiseResultsAsync() => Task.CompletedTask;
        public Task CyclePanesAsync(bool backwards) => Task.CompletedTask;
        public Task ResetLayoutAsync() => Task.CompletedTask;
        public string? AiUnavailableReason => reason;
    }

    [Fact]
    public void The_AI_panel_command_is_off_with_the_reason_without_ai_use()
    {
        var off = WorkspaceViewActions.Build(new Host(AiPermission.NotPermittedText)).Single(a => a.Id == WorkspaceViewActions.ToggleAi);
        var on = WorkspaceViewActions.Build(new Host(null)).Single(a => a.Id == WorkspaceViewActions.ToggleAi);

        Assert.False(off.IsEnabled!());
        Assert.Equal("Your role does not include AI assistance.", off.DisabledReason!());
        Assert.True(on.IsEnabled!());
    }

    private sealed class Settings : IAiFeatureSettings
    {
        public Task<AiFeatureSettings> GetAsync() => Task.FromResult(new AiFeatureSettings());
        public Task SetAsync(AiFeatureSettings settings) => Task.CompletedTask;
        public Task<AiPrivacyMode> ResolveModeAsync(string featureId) => Task.FromResult(AiPrivacyMode.FullSchema);
        public Task ResetAsync() => Task.CompletedTask;
        public Task ReloadAsync() => Task.CompletedTask;
    }

    [Fact]
    public void Settings_says_why_and_a_permissions_change_shows_the_section_without_a_reload()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var db = new InMemoryIndexedDbAdapter();
        Services.AddSingleton<IAiKeyVault>(new AiKeyVault(db, new InMemoryWebCryptoWrapper()));
        Services.AddSingleton<IAiPreference>(new AiPreference(db));
        Services.AddSingleton<IAiFeatureSettings>(new Settings());
        Services.AddSingleton<IAiClientFactory>(new CountingClient());
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Services.AddSingleton<ITeamAccount>(_ => _team);
        _team.As("ana", TeamPermissions.RunRead);

        var cut = Render<AiAssistanceSection>();

        Assert.Equal("Your role does not include AI assistance.", cut.Find("[data-testid=ai-not-permitted]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid=ai-agents]"));

        _team.Account!.Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.AiUse };
        _team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=ai-not-permitted]")));
        // UI test 2026-12-29 (AI-22): the whole section, not "Loading…" for ever. With no agent yet the form is open.
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=ai-agents]")));
        Assert.DoesNotContain("Loading…", cut.Markup);
        Assert.Single(cut.FindAll("[data-testid=ai-agent-form]"));
        Assert.Contains("Global default", cut.Markup);
        Assert.Contains("Enable ghost text", cut.Markup);
    }

    [Theory]
    [InlineData("details")]
    [InlineData("form")]
    [InlineData("read late in the details")]
    [InlineData("read late in the form")]
    public async Task A_key_on_screen_is_gone_when_the_permission_comes_back(string where)
    {
        var late = where.Contains("late");
        var show = where.EndsWith("form") ? "[data-testid=ai-agent-key-toggle]" : "[data-testid=ai-agent-key-show]";
        JSInterop.Mode = JSRuntimeMode.Loose;
        var db = new InMemoryIndexedDbAdapter();
        var crypto = new SlowCrypto();
        var vault = new AiKeyVault(db, crypto);
        await vault.SaveAgentAsync(new AiProviderConfig { Id = "a1", ProviderId = "anthropic", DisplayName = "Claude", Model = "m" }, "SECRET-KEY");
        Services.AddSingleton<IAiKeyVault>(vault);
        Services.AddSingleton<IAiPreference>(new AiPreference(db));
        Services.AddSingleton<IAiFeatureSettings>(new Settings());
        Services.AddSingleton<IAiClientFactory>(new CountingClient());
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Services.AddSingleton<ITeamAccount>(_ => _team);
        _team.As("ana", TeamPermissions.AiUse);
        var cut = Render<AiAssistanceSection>();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=ai-agent-key-show]")));
        if (where.EndsWith("form")) cut.Find("[data-testid=ai-agent-edit]").Click();
        if (!late) crypto.Reading.SetResult();
        cut.Find(show).Click();
        if (!late) cut.WaitForAssertion(() => Assert.Contains("SECRET-KEY", cut.Markup));

        _team.Account!.Permissions = new[] { TeamPermissions.RunRead };
        _team.RaiseChanged();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=ai-not-permitted]")));
        if (late) await cut.InvokeAsync(crypto.Reading.SetResult);
        _team.Account!.Permissions = new[] { TeamPermissions.AiUse };
        _team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.Null(cut.Find(show).GetAttribute("aria-disabled")));
        Assert.DoesNotContain("SECRET-KEY", cut.Markup);
    }

    /// <summary>A browser that has not finished reading a key yet.</summary>
    private sealed class SlowCrypto : IWebCryptoWrapper
    {
        private readonly InMemoryWebCryptoWrapper _inner = new();
        public TaskCompletionSource Reading { get; } = new();
        public Task<WrappedSecret> WrapAsync(string plaintext, string aadString) => _inner.WrapAsync(plaintext, aadString);
        public async Task<string> UnwrapAsync(WrappedSecret wrapped)
        {
            await Reading.Task;
            return await _inner.UnwrapAsync(wrapped);
        }
        public Task<string> Sha256HexAsync(string text) => _inner.Sha256HexAsync(text);
    }
}
