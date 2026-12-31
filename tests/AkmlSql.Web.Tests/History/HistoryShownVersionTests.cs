using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Models.History;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Settings;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using HistoryPage = AkmlSql.Web.Pages.History;

namespace AkmlSql.Web.Tests.History;

/// <summary>
/// UI test 2026-12-29, HS-1: with a search or a filter a row is the newest run that matches, not the newest version. The
/// version that is marked, the text, the line under it and what the buttons take are always one and the same version.
/// </summary>
public sealed class HistoryShownVersionTests : BunitContext
{
    private const string First = "UPDATE t SET a = 1";
    private const string Second = "UPDATE t SET a = 2";

    private sealed class NoopApplier : IThemeApplier
    {
        public Task ApplyAsync(ThemeMode mode) => Task.CompletedTask;
        public Task ForgetAsync() => Task.CompletedTask;
    }

    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    /// <summary>One query that ran on db1 (v1) and then, changed, on db2 (v2); the row the engine returns is the one found on db1.</summary>
    private sealed class FakeHistory : IHistoryService
    {
        public List<HistoryEntryDto> Entries { get; } = new()
        {
            new HistoryEntryDto { Id = 1, SqlText = First, ContentHash = HistoryEntryVersions.HashOf(First), TabTitle = "totals", Server = "srv", Database = "db1",
                ExecutedAt = "2026-10-09T10:00:00Z", ExecutionCount = 1, VersionCount = 2 },
            new HistoryEntryDto { Id = 5, SqlText = "SELECT 5", TabTitle = "other", Server = "srv", Database = "db1", ExecutedAt = "2026-10-08T10:00:00Z" },
        };
        public HistoryVersionDto[] Versions { get; set; } = VersionsOf(true);
        public Dictionary<long, string> FullSql { get; } = new() { [1] = First, [2] = Second, [5] = "SELECT 5" };
        public int VersionReads { get; private set; }

        public static HistoryVersionDto[] VersionsOf(bool currentEngine) => new[]
        {
            new HistoryVersionDto { Id = 2, SqlText = Second, SavedAt = "2026-10-09T11:00:00Z", Server = "srv", Database = "db2", Kind = currentEngine ? 0 : null, IsEntry = currentEngine ? false : null },
            new HistoryVersionDto { Id = 1, SqlText = First, SavedAt = "2026-10-09T10:00:00Z", Server = "srv", Database = "db1", Kind = currentEngine ? 0 : null, IsEntry = currentEngine ? true : null },
        };

        public bool IsAvailable => true;
        public Task<HistorySearchResponse> SearchAsync(HistorySearchRequest request, CancellationToken ct) =>
            Task.FromResult(new HistorySearchResponse { Success = true, Entries = Entries.ToArray(), TotalCount = Entries.Count });
        public Task RecordAsync(HistoryRecordRequest request, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> ToggleFavoriteAsync(long id, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> RenameAsync(long id, string newName, CancellationToken ct) => Task.FromResult(true);
        public Task<int> DeleteAsync(long[] ids, CancellationToken ct) => Task.FromResult(ids.Length);
        public Task<int> RemoveOlderThanAsync(long anchorId, bool keepFavorites, CancellationToken ct) => Task.FromResult(0);
        public Task<string?> GetFullSqlAsync(long id, CancellationToken ct) => Task.FromResult<string?>(FullSql[id]);
        public Task<HistoryVersionDto[]> GetVersionsAsync(long id, CancellationToken ct)
        {
            VersionReads++;
            return Task.FromResult(id == 5 ? Array.Empty<HistoryVersionDto>() : Versions);
        }
        public Task<(string left, string right)?> GetDiffAsync(long a, long b, CancellationToken ct) => Task.FromResult<(string, string)?>((FullSql[a], FullSql[b]));
    }

    private readonly FakeHistory _history = new();
    private readonly SettingsPageHost.FakeSql _sql = new() { IsConnected = true, Kind = DatabaseKind.SqlServer, Server = "srv", Database = "db1" };
    private readonly FakeDialogService _dialogs = new();
    private readonly SavedSqlConnectionStore _saved;

    public HistoryShownVersionTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var adapter = new InMemoryIndexedDbAdapter();
        var bridge = new FakeEngineBridge();
        bridge.SetState(BridgeState.Open);
        _saved = new SavedSqlConnectionStore(adapter);
        Services.AddSingleton<IHistoryService>(_history);
        Services.AddSingleton<IEngineBridge>(bridge);
        Services.AddSingleton<ISqlConnectionService>(_sql);
        Services.AddSingleton<ISavedSqlConnectionStore>(_saved);
        Services.AddSingleton<IThemeService>(new ThemeService(adapter, new NoopApplier()));
        Services.AddSingleton<IDiagnosticsRingBuffer>(new DiagnosticsRingBuffer(adapter));
        Services.AddSingleton<IEditorSessionStore>(new EditorSessionStore(adapter));
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Services.AddSingleton<IFileDownloader>(new NoDownloads());
        Services.AddSingleton<IQueryTabs, QueryTabs>();
    }

    private IRenderedComponent<HistoryPage> ChooseFirst()
    {
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]").Click();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=history-version]")));
        return page;
    }

    [Fact]
    public void The_marked_version_is_scrolled_into_view()
    {
        var ui = JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        ChooseFirst().WaitForAssertion(() => Assert.Equal("akml-hist-version-1", ui.Invocations["revealInList"].Single().Arguments[1]));
    }

    private static string? Marked(IRenderedComponent<HistoryPage> page) => page.FindAll("[data-testid=history-version][aria-pressed=true]")
        .Select(v => v.QuerySelector(".akml-hist-vlabel")!.TextContent).SingleOrDefault();

    /// <summary>The marked version, the text, the place and "v.. of .." say the same.</summary>
    private static void Shows(IRenderedComponent<HistoryPage> page, string marked, string sql, string database, string of)
    {
        Assert.Equal(marked, Marked(page));
        Assert.Single(page.FindAll(".akml-hist-vrow.selected"));
        Assert.Equal(sql, page.Find("[data-testid=history-preview]").TextContent);
        Assert.Equal("srv · " + database, page.Find("[data-testid=history-place]").TextContent);
        Assert.Contains(of, page.Find(".akml-hist-meta-bar").TextContent);
        Assert.Equal(new[] { "v2 (current)", "v1" }, page.FindAll(".akml-hist-vlabel").Select(v => v.TextContent).ToArray());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // an engine that does not say which version the row is
    public void The_version_of_the_row_is_the_one_marked_and_shown(bool currentEngine)
    {
        _history.Versions = FakeHistory.VersionsOf(currentEngine);

        Shows(ChooseFirst(), "v1", First, "db1", "v1 of 2");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_current_version_runs_on_its_own_database_after_a_question(bool currentEngine)
    {
        _history.Versions = FakeHistory.VersionsOf(currentEngine);
        await _saved.AddAsync(new SavedSqlConnection { Name = "Second", Server = "srv", Database = "db2" });
        var page = ChooseFirst();

        page.FindAll("[data-testid=history-version]")[0].Click();

        Shows(page, "v2 (current)", Second, "db2", "v2 of 2");
        page.Find("[data-testid=history-reexecute]").Click();
        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.Equal(Second, tabs.Active?.Text));
        Assert.Contains("srv/db2", Assert.Single(_dialogs.Confirms).Message);
        Assert.Equal(new HistoryPlace(DatabaseKind.SqlServer, "srv", "db2"), tabs.Active!.AutorunPlace);
    }

    [Fact]
    public void The_version_of_the_row_runs_where_the_row_did_without_a_question()
    {
        var page = ChooseFirst();

        page.Find("[data-testid=history-reexecute]").Click();

        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.Equal(First, tabs.Active?.Text));
        Assert.Equal(new HistoryPlace(DatabaseKind.SqlServer, "srv", "db1"), tabs.Active!.AutorunPlace);
        Assert.Empty(_dialogs.Confirms);
    }

    [Fact]
    public void Going_from_one_version_to_the_other_and_back_shows_each_with_its_own_time()
    {
        var page = ChooseFirst();
        var first = page.Find(".akml-hist-ptime").TextContent;

        page.FindAll("[data-testid=history-version]")[0].Click();
        Assert.NotEqual(first, page.Find(".akml-hist-ptime").TextContent);

        page.FindAll("[data-testid=history-version]")[1].Click();
        Shows(page, "v1", First, "db1", "v1 of 2");
        Assert.Equal(first, page.Find(".akml-hist-ptime").TextContent);
    }

    [Fact]
    public void A_row_that_is_none_of_the_versions_marks_none()
    {
        _history.Versions = FakeHistory.VersionsOf(false);
        _history.FullSql[1] = "UPDATE t SET a = 3";

        var page = ChooseFirst();

        Assert.Null(Marked(page));
        Assert.Equal("UPDATE t SET a = 3", page.Find("[data-testid=history-preview]").TextContent);
        Assert.Equal("srv · db1", page.Find("[data-testid=history-place]").TextContent);
        Assert.DoesNotContain(" of 2", page.Find(".akml-hist-meta-bar").TextContent);
    }

    [Fact]
    public void A_refresh_that_finds_another_version_reads_the_versions_again()
    {
        var page = ChooseFirst();
        page.FindAll("[data-testid=history-version]")[0].Click();
        var reads = _history.VersionReads;

        page.Find("[data-testid=history-refresh]").Click();   // nothing changed: the choice stays
        page.WaitForAssertion(() => Assert.Equal("v2 (current)", Marked(page)));
        Assert.Equal(reads, _history.VersionReads);

        // The query ran again, changed: what was the newest version is not "(current)" any more.
        var was = _history.Entries[0];
        _history.Entries[0] = new HistoryEntryDto { Id = 1, SqlText = was.SqlText, ContentHash = was.ContentHash, TabTitle = was.TabTitle, Server = was.Server,
            Database = was.Database, ExecutedAt = was.ExecutedAt, ExecutionCount = 1, VersionCount = 3 };
        _history.Versions = _history.Versions.Prepend(new HistoryVersionDto { Id = 9, SqlText = "UPDATE t SET a = 9", SavedAt = "2026-10-09T12:00:00Z", Server = "srv", Database = "db2", Kind = 0, IsEntry = false }).ToArray();
        page.Find("[data-testid=history-refresh]").Click();

        page.WaitForAssertion(() => Assert.Equal(new[] { "v3 (current)", "v2", "v1" }, page.FindAll(".akml-hist-vlabel").Select(v => v.TextContent).ToArray()));
        page.WaitForAssertion(() => Assert.Equal("v2", Marked(page)));   // still the version that was being read
        Assert.Equal(Second, page.Find("[data-testid=history-preview]").TextContent);
    }

    [Fact]
    public void Compare_takes_the_version_on_the_screen_and_says_what_each_side_is()
    {
        var page = ChooseFirst();
        page.FindAll("[data-testid=history-version]")[0].Click();
        page.FindAll(".akml-hist-cmp")[0].Change(true);
        page.FindAll(".akml-hist-cmp")[1].Change(true);

        page.Find("[data-testid=history-compare]").Click();

        page.WaitForElement("[data-testid=history-compare-dialog]");
        Assert.Equal(Second, page.Find("[data-testid=text-compare-left]").TextContent);
        Assert.Equal("totals · v2 · srv · db2", page.Find("[data-testid=text-compare-left-label]").TextContent);
        Assert.Equal("SELECT 5", page.Find("[data-testid=text-compare-right]").TextContent);
        Assert.Equal("other · srv · db1", page.Find("[data-testid=text-compare-right-label]").TextContent);
    }
}
