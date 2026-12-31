using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// UI test 2026-12-29, the search on the Saved queries page: it says that it runs and never "No saved query matches" before the
/// answer, and drops an answer that was replaced (LQ-2); a list that is cut says so (LQ-13); each match says where it is (LQ-21).
/// </summary>
public sealed class SavedQueriesSearchTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeLibrary _library = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeTeamAdminClient _admin = new();

    /// <summary>The searches on their way, in the order they were asked.</summary>
    private readonly List<TaskCompletionSource> _held = new();

    private sealed class Downloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    public SavedQueriesSearchTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var dialogs = new FakeDialogService { ConfirmAnswer = _ => true };
        var downloads = new Downloads();
        var sql = new SqlConnectionService(new FakeEngineBridge(), new FakeDiagnosticsRingBuffer());
        _ctx.Services.AddSingleton<ILibraryService>(_library);
        _ctx.Services.AddSingleton<IDialogService>(dialogs);
        _ctx.Services.AddSingleton<INotificationService>(_notifications);
        _ctx.Services.AddSingleton<IFileDownloader>(downloads);
        _ctx.Services.AddSingleton<IQueryTabs>(new QueryTabs(new EditorSessionStore(new InMemoryIndexedDbAdapter()), sql, dialogs, _notifications, downloads));
        _ctx.Services.AddSingleton<ITeamAccount>(_ => _team);
        _ctx.Services.AddSingleton<ITeamAdminClient>(_admin);
        _ctx.Services.AddSingleton(new LibraryEditorFlow(_library, new LibraryDialogs(), dialogs, _notifications));
    }

    public void Dispose() => _ctx.Dispose();

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(3);

    private IRenderedComponent<SavedQueries> Page()
    {
        var page = _ctx.Render<SavedQueries>();
        page.WaitForElement("[data-testid=library-tree]");
        return page;
    }

    private static string Row(QueryDto q) => $"[data-testid=library-query-{q.Id}]";

    private static void Type(IRenderedComponent<SavedQueries> page, string words) => page.Find("[data-testid=library-search]").Input(words);

    private static string Note(IRenderedComponent<SavedQueries> page) => page.Find("[data-testid=library-search-status]").TextContent.Trim();

    /// <summary>Every search waits from now on.</summary>
    private void HoldSearches() => _library.Hold = r =>
    {
        if (r.Action != LibraryReadActions.Search) return null;
        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_held) _held.Add(wait);
        return wait.Task;
    };

    /// <summary>A search that is sent draws nothing, so bUnit's own waiting does not see it.</summary>
    private void Asked(int searches) =>
        Assert.True(SpinWait.SpinUntil(() => { lock (_held) return _held.Count == searches; }, Soon), $"{searches} searches were not asked for");

    // ── LQ-2 ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_search_that_runs_says_so_and_never_that_nothing_matches()
    {
        var q = _library.Add("Stock", "SELECT 1;");
        var page = Page();
        HoldSearches();

        Type(page, "stock");

        // From the first letter on: before the search is sent, and while it runs.
        Assert.Equal("Searching…", Note(page));
        Assert.Empty(page.FindAll("[data-testid=library-empty]"));
        Asked(1);
        Assert.Equal("Searching…", Note(page));

        _held[0].SetResult();
        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(q))), Soon);
        Assert.Equal("1 match", Note(page));
    }

    [Fact]
    public void Nothing_matches_is_said_of_the_words_that_were_searched_for()
    {
        _library.Add("Stock", "SELECT 1;");
        var page = Page();
        Type(page, "zebra");
        page.WaitForAssertion(() => Assert.Equal("No saved query matches “zebra”.", page.Find("[data-testid=library-empty]").TextContent.Trim()), Soon);
        HoldSearches();

        Type(page, "stock");

        page.WaitForAssertion(() => Assert.Equal("Searching…", Note(page)), Soon);
        Assert.Empty(page.FindAll("[data-testid=library-empty]"));
    }

    [Fact]
    public void The_answer_of_a_search_that_was_replaced_is_dropped()
    {
        var old = _library.Add("Stock 1", "SELECT 1;");
        var page = Page();
        HoldSearches();
        Type(page, "stock");
        Asked(1);
        // The same words again, asked after a change: the first answer comes last.
        _library.Deleted.Add(old.Id);
        var now = _library.Add("Stock 2", "SELECT 2;");
        page.Find("[data-testid=library-refresh]").Click();
        Asked(2);

        _held[1].SetResult();
        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(now))), Soon);
        _held[0].SetResult();

        page.WaitForAssertion(() => Assert.Null(page.Find("[data-testid=library-refresh]").GetAttribute("aria-disabled")), Soon);
        Thread.Sleep(50);
        page.Render();
        Assert.NotNull(page.Find(Row(now)));
        Assert.Empty(page.FindAll(Row(old)));
    }

    [Fact]
    public void An_answer_that_comes_after_the_search_was_left_does_not_come_back()
    {
        _library.Add("Stock", "SELECT 1;");
        var page = Page();
        HoldSearches();
        Type(page, "stock");
        Asked(1);
        page.Find("[data-testid=library-node-shared]").Click();
        Type(page, "stock");
        _held[0].SetResult();

        Thread.Sleep(50);
        page.Render();
        Assert.Equal("Searching…", Note(page));
    }

    [Fact]
    public void A_search_that_failed_says_why_and_not_that_nothing_matches()
    {
        _library.Add("Stock", "SELECT 1;");
        var page = Page();
        _library.ReadAnswer = r => r.Action == LibraryReadActions.Search ? new LibraryResponse { Ok = false, Message = "Can't reach the AKML server." } : null;

        Type(page, "stock");

        page.WaitForAssertion(() => Assert.Equal("Can't reach the AKML server.", page.Find("[data-testid=library-error]").TextContent), Soon);
        Assert.Equal(string.Empty, Note(page));
        Assert.Empty(page.FindAll("[data-testid=library-empty]"));
    }

    [Fact]
    public void Reading_the_same_words_again_keeps_the_matches_on_screen()
    {
        var q = _library.Add("Stock", "SELECT 1;");
        var page = Page();
        Type(page, "stock");
        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(q))), Soon);
        HoldSearches();

        page.Find("[data-testid=library-refresh]").Click();

        Asked(1);
        Assert.NotNull(page.Find(Row(q)));
        Assert.Equal("1 match", Note(page));
    }

    // ── LQ-13 ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_list_of_matches_that_is_cut_says_how_many_there_are()
    {
        for (var i = 0; i < 230; i++) _library.Add($"Bulk query {i:000}", "SELECT 1;");
        var page = Page();

        Type(page, "bulk");

        var drawn = TimeSpan.FromSeconds(20);   // 200 rows, while other tests keep the machine busy
        page.WaitForAssertion(() => Assert.Equal("First 200 of 230. Type more to narrow the list.", Note(page)), drawn);
        Assert.Equal(200, page.FindAll(".akml-library-row").Count);
        Type(page, "bulk query 00");
        page.WaitForAssertion(() => Assert.Equal("10 matches", Note(page)), drawn);
    }

    // ── LQ-21 ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Two_matches_of_one_name_say_where_they_are()
    {
        _team.As("ben", TeamPermissions.RunRead);
        _library.Folders.Add(new FolderDto { Id = "s1", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = FolderAccessLevels.View });
        var sales = _library.AddFolder("Sales");
        var mine = _library.Add("Orders", "SELECT 1;", sales.Id);
        var team = _library.Add("Orders", "SELECT 2;", "s1");
        var page = Page();

        Type(page, "orders");

        page.WaitForAssertion(() => Assert.Equal("My queries / Sales", page.Find($"{Row(mine)} [data-testid=library-row-folder]").TextContent.Trim()), Soon);
        Assert.Equal("Team reports", page.Find($"{Row(team)} [data-testid=library-row-folder]").TextContent.Trim());
        // In a folder's own list it would only repeat the title.
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(mine))));
        Assert.Empty(page.FindAll("[data-testid=library-row-folder]"));
    }

    /// <summary>Someone shares a folder while the page is open: the page has not read it.</summary>
    private QueryDto SharedMeanwhile()
    {
        _library.Folders.Add(new FolderDto { Id = "s1", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = FolderAccessLevels.View });
        return _library.Add("Orders", "SELECT 2;", "s1");
    }

    [Fact]
    public void A_match_in_a_folder_shared_since_the_page_was_opened_names_it_too()
    {
        _team.As("ben", TeamPermissions.RunRead);
        var page = Page();
        var team = SharedMeanwhile();

        Type(page, "orders");

        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(team))), Soon);
        Assert.Equal("Team reports", page.Find($"{Row(team)} [data-testid=library-row-folder]").TextContent.Trim());
        Assert.NotNull(page.Find($"{Row(team)} [data-testid=library-copy]"));
        Assert.NotNull(page.Find("[data-testid=library-folder-s1]"));
        // Once: the folders are known now.
        Type(page, "order");
        page.WaitForAssertion(() => Assert.Equal("1 match", Note(page)), Soon);
        Assert.Equal(2, _library.Sent<LibraryRequest>().Count(r => r.Action == LibraryReadActions.Tree));
    }

    [Fact]
    public void A_match_in_a_folder_that_stays_unknown_has_no_empty_folder_line()
    {
        var page = Page();
        var team = _library.Add("Orders", "SELECT 2;", "nowhere");

        Type(page, "orders");

        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(team))), Soon);
        Assert.Empty(page.FindAll("[data-testid=library-row-folder]"));
        // Read again for it once, not at every search: in a review each reading is recorded.
        Assert.Equal(2, TreesRead);
        Type(page, "order");
        page.WaitForAssertion(() => Assert.Equal(2, _library.Sent<LibraryRequest>().Count(r => r.Action == LibraryReadActions.Search)), Soon);
        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(team))), Soon);
        Assert.Equal(2, TreesRead);
    }

    private int TreesRead => _library.Sent<LibraryRequest>().Count(r => r.Action == LibraryReadActions.Tree);

    [Fact]
    public void Recently_deleted_with_a_query_of_a_deleted_folder_reads_the_folders_once_and_not_after_a_refresh()
    {
        var q = _library.Add("Orders", "SELECT 2;", "deleted-too");
        _library.Deleted.Add(q.Id);
        var page = Page();
        page.Find("[data-testid=library-node-deleted]").Click();
        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(q))), Soon);
        Assert.Equal(2, TreesRead);

        page.Find("[data-testid=library-node-deleted]").Click();
        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(q))), Soon);
        Assert.Equal(2, TreesRead);
        page.Find("[data-testid=library-refresh]").Click();
        page.WaitForAssertion(() => Assert.False(page.Find("[data-testid=library-refresh]").HasAttribute("aria-disabled")), Soon);

        Assert.Equal(3, TreesRead);
    }

    [Fact]
    public void Recently_deleted_names_a_folder_made_since_the_page_was_opened()
    {
        var page = Page();
        var sales = _library.AddFolder("Sales");
        var q = _library.Add("Orders", "SELECT 2;", sales.Id);
        _library.Deleted.Add(q.Id);

        page.Find("[data-testid=library-node-deleted]").Click();

        page.WaitForAssertion(() => Assert.Contains("from My queries / Sales", page.Find(Row(q)).TextContent), Soon);
    }

    /// <summary>The pane said "No saved query selected" beside the query just selected.</summary>
    [Fact]
    public void While_the_text_of_a_query_is_read_the_pane_does_not_say_that_none_is_selected()
    {
        var q = _library.Add("Orders", "SELECT 2;");
        var page = Page();
        var text = new TaskCompletionSource();
        _library.Hold = r => r.Action == LibraryReadActions.Get ? text.Task : null;

        page.Find($"{Row(q)} [data-testid=library-select]").Click();

        Assert.Empty(page.FindAll("[data-testid=library-preview-empty]"));
        Assert.Equal("Loading…", page.Find("[data-testid=library-preview-loading]").TextContent);
        text.SetResult();
        page.WaitForAssertion(() => Assert.Equal("SELECT 2;", page.Find("[data-testid=library-preview]").TextContent), Soon);
    }
}
