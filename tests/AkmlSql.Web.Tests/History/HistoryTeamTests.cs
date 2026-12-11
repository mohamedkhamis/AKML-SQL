using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Settings;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using HistoryPage = AkmlSql.Web.Pages.History;

namespace AkmlSql.Web.Tests.History;

/// <summary>
/// Spec 048 (T088, web-ui.md §9, FR-042–FR-045): SQL History in Team mode. Everyone but an administrator is told
/// administrators can view their history. With activity.review a User picker lists the accounts — a deleted one as
/// "{username} (deleted account)" (the Directory is asked for deleted accounts) — and choosing one sends <c>ForUserId</c> and
/// shows that history read-only: no favourite, rename, delete, remove older or re-execute; open, copy and compare stay.
/// </summary>
public sealed class HistoryTeamTests : BunitContext
{
    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    private sealed class NoopApplier : IThemeApplier
    {
        public Task ApplyAsync(ThemeMode mode) => Task.CompletedTask;
        public Task ForgetAsync() => Task.CompletedTask;
    }

    /// <summary>Answers every search with the entries of the user it names (null: the caller's own), recording the requests.</summary>
    private sealed class FakeHistory : IHistoryService
    {
        public Dictionary<string, HistoryEntryDto[]> ByUser { get; } = new();
        public List<HistorySearchRequest> Searches { get; } = new();
        public bool IsAvailable => true;

        public Task<HistorySearchResponse> SearchAsync(HistorySearchRequest request, CancellationToken ct)
        {
            Searches.Add(request);
            var entries = ByUser.GetValueOrDefault(request.ForUserId ?? "me") ?? Array.Empty<HistoryEntryDto>();
            return Task.FromResult(new HistorySearchResponse { Success = true, Entries = entries, TotalCount = entries.Length });
        }

        public Task RecordAsync(HistoryRecordRequest request, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> ToggleFavoriteAsync(long id, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> RenameAsync(long id, string newName, CancellationToken ct) => Task.FromResult(true);
        public Task<int> DeleteAsync(long[] ids, CancellationToken ct) => Task.FromResult(ids.Length);
        public Task<int> RemoveOlderThanAsync(long anchorId, bool keepFavorites, CancellationToken ct) => Task.FromResult(0);
        public Task<string?> GetFullSqlAsync(long id, CancellationToken ct) =>
            Task.FromResult<string?>(ByUser.Values.SelectMany(v => v).First(e => e.Id == id).SqlText);
        public Task<HistoryVersionDto[]> GetVersionsAsync(long id, CancellationToken ct) => Task.FromResult(Array.Empty<HistoryVersionDto>());
        public Task<(string left, string right)?> GetDiffAsync(long a, long b, CancellationToken ct) => Task.FromResult<(string, string)?>(("a", "b"));
    }

    private readonly FakeHistory _history = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeTeamAdminClient _admin = new();

    public HistoryTeamTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var adapter = new InMemoryIndexedDbAdapter();
        var bridge = new FakeEngineBridge();
        bridge.SetState(BridgeState.Open);
        Services.AddSingleton<IHistoryService>(_history);
        Services.AddSingleton<IEngineBridge>(bridge);
        Services.AddSingleton<ISqlConnectionService>(new SettingsPageHost.FakeSql());
        Services.AddSingleton<IThemeService>(new ThemeService(adapter, new NoopApplier()));
        Services.AddSingleton<IDiagnosticsRingBuffer>(new DiagnosticsRingBuffer(adapter));
        Services.AddSingleton<IEditorSessionStore>(new EditorSessionStore(adapter));
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Services.AddSingleton<IFileDownloader>(new NoDownloads());
        Services.AddSingleton<IQueryTabs, QueryTabs>();
        Services.AddSingleton<ITeamAccount>(_ => _team);
        Services.AddSingleton<ITeamAdminClient>(_admin);

        _history.ByUser["me"] = new[] { Entry(1, "SELECT 'mine'") };
        _history.ByUser["ana"] = new[] { Entry(10, "SELECT 'ana one'"), Entry(11, "SELECT 'ana two'") };
        _history.ByUser["gone"] = new[] { Entry(20, "SELECT 'left behind'") };
        _admin.DirectoryUsers = new[]
        {
            new DirectoryUserDto { Id = "id-owner", Username = "owner", DisplayName = "Owner" },
            new DirectoryUserDto { Id = "ana", Username = "ana", DisplayName = "Ana" },
            new DirectoryUserDto { Id = "gone", Username = "oldtimer", DisplayName = "Old Timer", IsDeleted = true },
        };
    }

    private static HistoryEntryDto Entry(long id, string sql) =>
        new() { Id = id, SqlText = sql, TabTitle = sql, Server = "srv", Database = "db", ExecutedAt = "2026-11-26T09:00:00Z" };

    private IRenderedComponent<HistoryPage> Page()
    {
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        return page;
    }

    [Fact]
    public void Activity_deep_link_reviews_the_named_user_and_ignores_the_parameter_without_permission()
    {
        _team.As("owner", TeamPermissions.ActivityReview);
        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        nav.NavigateTo("/history?user=gone");
        var page = Render<HistoryPage>();
        page.WaitForAssertion(() => Assert.Contains("oldtimer (deleted account)", page.Find("[data-testid=history-review-banner]").TextContent));
        Assert.All(_history.Searches, s => Assert.Equal("gone", s.ForUserId));
        page.Dispose(); _history.Searches.Clear();
        _team.As("ben", TeamPermissions.RunRead);
        Render<HistoryPage>();
        Assert.All(_history.Searches, s => Assert.Null(s.ForUserId));
    }

    [Fact]
    public void A_user_without_administrator_permissions_sees_the_notice_and_no_picker()
    {
        _team.As("ben", TeamPermissions.RunRead);

        var page = Page();

        Assert.Equal("Administrators can view your query history.", page.Find("[data-testid=history-admin-notice]").TextContent.Trim());
        Assert.Empty(page.FindAll("[data-testid=history-user]"));
        Assert.DoesNotContain("Directory", _admin.Calls);
        Assert.All(_history.Searches, s => Assert.Null(s.ForUserId));
    }

    [Fact]
    public void Without_team_mode_there_is_no_notice_and_no_picker()
    {
        var page = Page();

        Assert.Empty(page.FindAll("[data-testid=history-admin-notice]"));
        Assert.Empty(page.FindAll("[data-testid=history-user]"));
    }

    [Fact]
    public void An_administrator_without_activity_review_sees_neither()
    {
        _team.As("una", TeamPermissions.UsersManage);

        var page = Page();

        Assert.Empty(page.FindAll("[data-testid=history-admin-notice]"));
        Assert.Empty(page.FindAll("[data-testid=history-user]"));
    }

    [Fact]
    public void The_picker_lists_the_other_accounts_and_a_deleted_one_by_its_username()
    {
        _team.As("owner", TeamPermissions.ActivityReview, TeamPermissions.UsersManage);

        var page = Page();

        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("[data-testid=history-user] option").Count));
        var options = page.FindAll("[data-testid=history-user] option").Select(o => o.TextContent).ToArray();
        Assert.Equal(new[] { "My history", "Ana (ana)", "oldtimer (deleted account)" }, options);
        Assert.Equal(new[] { true }, _admin.DirectoryIncludeDeleted);   // deleted accounts asked for
        Assert.Empty(page.FindAll("[data-testid=history-admin-notice]"));
    }

    [Fact]
    public void Reviewing_a_user_sends_ForUserId_and_shows_their_history_read_only()
    {
        _team.As("owner", TeamPermissions.ActivityReview, TeamPermissions.UsersManage);
        var page = Page();
        Assert.NotEmpty(page.FindAll("[data-testid=history-row-favorite]"));

        page.WaitForElement("[data-testid=history-user] option[value=ana]");
        page.Find("[data-testid=history-user]").Change("ana");

        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("[data-testid=history-row]").Count));
        Assert.Equal("ana", _history.Searches.Last().ForUserId);
        Assert.Contains("Ana (ana)", page.Find("[data-testid=history-review-banner]").TextContent);
        Assert.Empty(page.FindAll("[data-testid=history-row-favorite]"));

        page.FindAll("[data-testid=history-row]")[0].Click();
        page.WaitForElement("[data-testid=history-open]");
        Assert.NotNull(page.Find("[data-testid=history-copy]"));
        foreach (var gone in new[] { "history-rename", "history-delete", "history-remove-older", "history-reexecute" })
            Assert.Empty(page.FindAll($"[data-testid={gone}]"));

        // Compare still works on another user's entries.
        page.FindAll(".akml-hist-cmp")[0].Change(true);
        page.FindAll(".akml-hist-cmp")[1].Change(true);
        Assert.NotNull(page.Find("[data-testid=history-compare]"));

        // Back to the reviewer's own history: the controls return and ForUserId is cleared.
        page.Find("[data-testid=history-user]").Change("");
        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-testid=history-row]")));
        Assert.Null(_history.Searches.Last().ForUserId);
        Assert.Empty(page.FindAll("[data-testid=history-review-banner]"));
        Assert.NotEmpty(page.FindAll("[data-testid=history-row-favorite]"));
    }

    [Fact]
    public void A_deleted_accounts_history_can_be_reviewed_under_its_username()
    {
        _team.As("owner", TeamPermissions.ActivityReview);
        var page = Page();

        page.WaitForElement("[data-testid=history-user] option[value=gone]");
        page.Find("[data-testid=history-user]").Change("gone");

        page.WaitForAssertion(() => Assert.Contains("oldtimer (deleted account)", page.Find("[data-testid=history-review-banner]").TextContent));
        Assert.Equal("gone", _history.Searches.Last().ForUserId);
    }
}
