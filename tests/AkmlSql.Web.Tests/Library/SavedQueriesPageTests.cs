using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// Spec 048 (T076, web-ui.md §5, FR-033–FR-039, FR-041): the Saved queries page — the tree (My queries, Shared folders,
/// Recently deleted), search with marked excerpts, each row's actions and test ids, folders, import, versions, and
/// Recently deleted. The review picker and its read-only banner are there only with activity.review; anyone else in Team
/// mode is told administrators can view their private queries.
/// </summary>
public sealed class SavedQueriesPageTests : IDisposable
{
    [Fact]
    public void Activity_deep_link_reviews_the_named_library_and_ignores_the_parameter_without_permission()
    {
        _team.As("owner", TeamPermissions.ActivityReview);
        _admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "ana", Username = "ana", DisplayName = "Ana" } };
        _ctx.Services.GetRequiredService<NavigationManager>().NavigateTo("/saved-queries?review=ana");
        var page = _ctx.Render<AkmlSql.Web.Pages.SavedQueries>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=library-review-banner]")));
        Assert.All(_library.Sent<LibraryRequest>(), r => Assert.Equal("ana", r.ForUserId));
        page.Dispose(); _library.Requests.Clear();
        _team.As("dev", TeamPermissions.RunRead);
        _ctx.Render<AkmlSql.Web.Pages.SavedQueries>();
        Assert.All(_library.Sent<LibraryRequest>(), r => Assert.Null(r.ForUserId));
    }
    private readonly BunitContext _ctx = new();
    private readonly FakeLibrary _library = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeTeamAdminClient _admin = new();
    private readonly Downloads _downloads = new();
    private readonly QueryTabs _tabs;

    private sealed class Downloads : IFileDownloader
    {
        public List<(string Name, string Text)> Files { get; } = new();

        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom)
        {
            Files.Add((fileName, text));
            return Task.CompletedTask;
        }
    }

    public SavedQueriesPageTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var sql = new SqlConnectionService(new FakeEngineBridge(), new FakeDiagnosticsRingBuffer());
        _tabs = new QueryTabs(new EditorSessionStore(new InMemoryIndexedDbAdapter()), sql, _dialogs, _notifications, _downloads);
        _ctx.Services.AddSingleton<ILibraryService>(_library);
        _ctx.Services.AddSingleton<IDialogService>(_dialogs);
        _ctx.Services.AddSingleton<INotificationService>(_notifications);
        _ctx.Services.AddSingleton<IFileDownloader>(_downloads);
        _ctx.Services.AddSingleton<IQueryTabs>(_tabs);
        _ctx.Services.AddSingleton<ITeamAccount>(_ => _team);
        _ctx.Services.AddSingleton<ITeamAdminClient>(_admin);
        _ctx.Services.AddSingleton(new LibraryEditorFlow(_library, new LibraryDialogs(), _dialogs, _notifications));
    }

    public void Dispose() => _ctx.Dispose();

    private IRenderedComponent<SavedQueries> Page()
    {
        var page = _ctx.Render<SavedQueries>();
        page.WaitForElement("[data-testid=library-tree]");
        return page;
    }

    private static string Row(QueryDto q) => $"[data-testid=library-query-{q.Id}]";

    // ── the tree, the list, the preview ─────────────────────────────────────────────────────────────────

    [Fact]
    public void The_tree_has_my_queries_with_its_folders_shared_folders_and_recently_deleted()
    {
        var sales = _library.AddFolder("Sales");

        var page = Page();

        var tree = page.Find("[data-testid=library-tree]");
        Assert.Equal("nav", tree.TagName.ToLowerInvariant());
        Assert.Contains("My queries", page.Find($"[data-testid=library-folder-{FakeLibrary.RootId}]").TextContent);
        Assert.Contains("Sales", page.Find($"[data-testid=library-folder-{sales.Id}]").TextContent);
        Assert.Contains("Shared folders", page.Find("[data-testid=library-node-shared]").TextContent);
        Assert.Contains("Recently deleted", page.Find("[data-testid=library-node-deleted]").TextContent);
        Assert.Equal("true", page.Find($"[data-testid=library-folder-{FakeLibrary.RootId}]").GetAttribute("aria-current"));
    }

    [Fact]
    public void Each_query_is_a_row_with_its_actions_and_selecting_one_shows_its_text()
    {
        var q = _library.Add("Daily orders", "SELECT * FROM dbo.Orders;");
        var page = Page();

        var row = page.Find(Row(q));
        Assert.NotNull(row.QuerySelector("[data-testid=library-open]"));
        Assert.NotNull(row.QuerySelector("[data-testid=library-versions]"));
        Assert.NotNull(row.QuerySelector("[data-testid=library-delete]"));
        Assert.NotNull(row.QuerySelector("[data-testid=library-more]"));

        row.QuerySelector("[data-testid=library-select]")!.Click();

        page.WaitForAssertion(() => Assert.Equal("SELECT * FROM dbo.Orders;", page.Find("[data-testid=library-preview]").TextContent));
        Assert.Equal("Daily orders", page.Find("[data-testid=library-preview-name]").TextContent);
    }

    /// <summary>UI test 2026-12-29 (VA-3): year first; and a reviewer reads the zone, as in Activity.</summary>
    [Fact]
    public void Dates_are_year_first_in_local_time_and_in_UTC_for_a_reviewer()
    {
        var at = new DateTimeOffset(2026, 12, 3, 21, 5, 0, TimeSpan.Zero);
        var q = _library.Add("Daily orders", "SELECT 1;");
        q.ModifiedUtc = at;
        _team.As("owner", TeamPermissions.ActivityReview);
        _admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "ana", Username = "ana", DisplayName = "Ana" } };
        _library.Reviewed["ana"] = new List<QueryDto> { new() { Id = "qa", FolderId = "root-ana", Name = "Hers", SqlText = "SELECT 2;", Version = 3, ModifiedUtc = at, ModifiedBy = "Ana" } };
        var page = Page();

        Assert.Contains($"Version 1 · {LocalTime.Stamp(at)} by Me", page.Find(Row(q)).TextContent);

        page.WaitForElement("[data-testid=library-review-user]").Change("ana");
        page.WaitForAssertion(() => Assert.Contains("Version 3 · 2026-12-03 21:05 UTC by Ana", page.Find("[data-testid=library-query-qa]").TextContent));
    }

    [Fact]
    public void Every_node_has_an_empty_state()
    {
        var sales = _library.AddFolder("Sales");
        var page = Page();

        Assert.Contains("Save to Saved queries (Ctrl+K, Ctrl+Q)", page.Find("[data-testid=library-empty]").TextContent);
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        page.WaitForAssertion(() => Assert.Equal("This folder is empty.", page.Find("[data-testid=library-empty]").TextContent.Trim()));
        page.Find("[data-testid=library-node-shared]").Click();
        // UI review 2026-12-03, PS11: the empty text also says why and what to do (SavedQueriesReviewFixTests).
        page.WaitForAssertion(() => Assert.StartsWith("No shared folders.", page.Find("[data-testid=library-empty]").TextContent.Trim()));
        page.Find("[data-testid=library-node-deleted]").Click();
        page.WaitForAssertion(() => Assert.Equal("Nothing was deleted in the last 30 days.", page.Find("[data-testid=library-empty]").TextContent.Trim()));
        Assert.Equal("Items here are removed for good after 30 days.", page.Find("[data-testid=library-deleted-note]").TextContent.Trim());
    }

    [Fact]
    public void Without_a_library_on_the_engine_the_page_says_where_saved_queries_live()
    {
        _library.IsAvailable = false;

        var page = _ctx.Render<SavedQueries>();

        Assert.NotNull(page.Find("[data-testid=library-unavailable]"));
        Assert.Empty(page.FindAll("[data-testid=library-tree]"));
        Assert.Empty(_library.Requests);
    }

    // ── search ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Search_lists_the_matches_with_the_words_marked()
    {
        var hit = _library.Add("Stock", "SELECT * FROM dbo.Inventory WHERE quantity < reorder_level;");
        var miss = _library.Add("Revenue", "SELECT 1;");
        var page = Page();

        page.Find("[data-testid=library-search]").Input("reorder");

        page.WaitForAssertion(() => Assert.NotNull(page.Find(Row(hit))), TimeSpan.FromSeconds(2));
        Assert.Empty(page.FindAll(Row(miss)));
        Assert.Equal("Search results", page.Find("[data-testid=library-list-title]").TextContent);
        Assert.Equal("reorder", page.Find($"{Row(hit)} mark.akml-library-hit").TextContent);
        Assert.Equal("reorder", _library.Sent<LibraryRequest>().Last(r => r.Action == LibraryReadActions.Search).Text);
    }

    // ── row actions ─────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Open_opens_the_query_in_a_tab_linked_to_it_and_goes_to_the_editor()
    {
        var q = _library.Add("Daily orders", "SELECT 1;");
        var page = Page();

        page.Find($"{Row(q)} [data-testid=library-open]").Click();

        page.WaitForAssertion(() => Assert.EndsWith("/editor", _ctx.Services.GetRequiredService<NavigationManager>().Uri));
        Assert.Equal("Daily orders", _tabs.Active!.Name);
        Assert.Equal(q.Id, _tabs.Active.Document.Library!.QueryId);
    }

    [Fact]
    public void Delete_moves_a_query_to_recently_deleted_where_it_can_be_restored()
    {
        var q = _library.Add("Daily orders", "SELECT 1;");
        var page = Page();

        page.Find($"{Row(q)} [data-testid=library-delete]").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(q))));
        Assert.Contains(_notifications.Sent, n => n.Text == "Moved Daily orders to Recently deleted.");

        page.Find("[data-testid=library-node-deleted]").Click();
        page.WaitForElement($"{Row(q)} [data-testid=library-restore]").Click();

        page.WaitForAssertion(() => Assert.DoesNotContain(q.Id, _library.Deleted));
        Assert.Contains(_library.Sent<LibraryActionRequest>(), r => r.Action == LibraryActions.Restore && r.QueryId == q.Id);
    }

    [Fact]
    public void Delete_permanently_asks_first()
    {
        var q = _library.Add("Daily orders", "SELECT 1;");
        _library.Deleted.Add(q.Id);
        var page = Page();
        page.Find("[data-testid=library-node-deleted]").Click();

        _dialogs.ConfirmAnswer = _ => false;
        page.WaitForElement($"{Row(q)} [data-testid=library-purge]").Click();
        Assert.Equal("library-purge", _dialogs.Confirms.Last().DialogId);
        Assert.True(_dialogs.Confirms.Last().Destructive);
        Assert.Contains(q, _library.Queries);

        _dialogs.ConfirmAnswer = _ => true;
        page.Find($"{Row(q)} [data-testid=library-purge]").Click();
        page.WaitForAssertion(() => Assert.DoesNotContain(q, _library.Queries));
    }

    [Fact]
    public void More_renames_moves_duplicates_and_downloads()
    {
        var sales = _library.AddFolder("Sales");
        var q = _library.Add("Daily orders", "SELECT 1;");
        var page = Page();

        _dialogs.PromptAnswer = _ => "Morning orders";
        page.Find($"{Row(q)} [data-testid=library-more]").Click();
        page.WaitForElement("[data-testid=library-rename]").Click();
        page.WaitForAssertion(() => Assert.Equal("Morning orders", q.Name));

        page.Find($"{Row(q)} [data-testid=library-more]").Click();
        page.WaitForElement("[data-testid=library-duplicate]").Click();
        page.WaitForAssertion(() => Assert.Contains(_library.Queries, x => x.Name == "Morning orders (copy)"));

        page.Find($"{Row(q)} [data-testid=library-more]").Click();
        page.WaitForElement("[data-testid=library-download]").Click();
        page.WaitForAssertion(() => Assert.Equal(("Morning orders.sql", "SELECT 1;"), Assert.Single(_downloads.Files)));

        page.Find($"{Row(q)} [data-testid=library-more]").Click();
        page.WaitForElement("[data-testid=library-move]").Click();
        page.WaitForElement($"[data-testid=library-move-to-{sales.Id}]").Click();
        page.WaitForAssertion(() => Assert.Equal(sales.Id, q.FolderId));
    }

    [Fact]
    public void Versions_lists_them_compares_two_and_restores_one()
    {
        var q = _library.Add("Daily orders", "SELECT 1;");
        q.SqlText = "SELECT 2;";
        q.Version = 2;
        _library.Versions[q.Id].Add(new VersionDto { Version = 2, Name = q.Name, SavedUtc = DateTimeOffset.UtcNow, SqlText = "SELECT 2;", Length = 9 });
        var page = Page();

        page.Find($"{Row(q)} [data-testid=library-versions]").Click();
        page.WaitForElement("[data-testid=library-versions-dialog]");
        page.WaitForElement("[data-testid=library-version-2]");
        Assert.Contains("(current)", page.Find("[data-testid=library-version-2]").TextContent);
        Assert.True(page.Find("[data-testid=library-versions-compare]").HasAttribute("disabled"));

        page.Find("[data-testid=library-version-pick-1]").Change(true);
        page.Find("[data-testid=library-version-pick-2]").Change(true);
        page.Find("[data-testid=library-versions-compare]").Click();
        page.WaitForAssertion(() => Assert.Equal("SELECT 1;", page.Find("[data-testid=library-versions-compare-view] [data-testid=text-compare-left]").TextContent));
        Assert.Equal("SELECT 2;", page.Find("[data-testid=library-versions-compare-view] [data-testid=text-compare-right]").TextContent);

        page.Find("[data-testid=library-versions-back]").Click();
        page.WaitForElement("[data-testid=library-version-pick-2]").Change(false);
        page.Find("[data-testid=library-versions-restore]").Click();

        page.WaitForAssertion(() => Assert.Equal("SELECT 1;", q.SqlText));
        Assert.Equal(3, q.Version);
        Assert.Empty(page.FindAll("[data-testid=library-versions-dialog]"));
    }

    // ── folders and import ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void New_folder_goes_in_the_folder_shown_and_is_then_shown()
    {
        var sales = _library.AddFolder("Sales");
        var page = Page();
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        _dialogs.PromptAnswer = _ => "Monthly";

        page.Find("[data-testid=library-new-folder]").Click();

        page.WaitForAssertion(() => Assert.Single(_library.Folders, f => f.Name == "Monthly"));
        var created = _library.Folders.Single(f => f.Name == "Monthly");
        Assert.Equal(sales.Id, created.ParentId);
        page.WaitForAssertion(() => Assert.Equal("true", page.Find($"[data-testid=library-folder-{created.Id}]").GetAttribute("aria-current")));
    }

    private sealed class PendingFile : IBrowserFile
    {
        public string Name => "pending.sql";
        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
        public long Size => 9;
        public string ContentType => "text/plain";
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Stream OpenReadStream(long maxAllowedSize, CancellationToken cancellationToken) => new PendingStream(this);

        private sealed class PendingStream(PendingFile file) : MemoryStream("SELECT 1;"u8.ToArray())
        {
            public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
            {
                file.Reading.SetResult();
                await file.Resume.Task.WaitAsync(cancellationToken);
                await base.CopyToAsync(destination, bufferSize, cancellationToken);
            }
        }
    }

    [Fact]
    public async Task Selecting_another_folder_during_upload_keeps_the_original_destination()
    {
        var first = _library.AddFolder("First");
        var other = _library.AddFolder("Other");
        var page = Page();
        page.Find($"[data-testid=library-folder-{first.Id}]").Click();
        var file = new PendingFile();
        var input = page.FindComponent<InputFile>().Instance;
        var uploading = page.InvokeAsync(() => input.OnChange.InvokeAsync(new InputFileChangeEventArgs(new[] { file })));
        await file.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try { page.Find($"[data-testid=library-folder-{other.Id}]").Click(); }
        finally { file.Resume.SetResult(); }
        await uploading;
        Assert.Equal(first.Id, Assert.Single(_library.Queries, q => q.Name == "pending").FolderId);
    }

    [Fact]
    public void Import_sends_the_files_to_the_folder_shown_and_says_what_happened()
    {
        var page = Page();

        page.FindComponent<InputFile>().UploadFiles(
            InputFileContent.CreateFromText("SELECT 1;", "one.sql"),
            InputFileContent.CreateFromText("SELECT 2;", "two.sql"));

        page.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text == "Imported 2 to My queries."));
        var files = Assert.Single(_library.Imports);
        Assert.Equal(new[] { "one.sql", "two.sql" }, files.Select(f => f.Name));
        Assert.Equal("SELECT 1;", files[0].Content);
    }

    // ── Team mode: review and the notice ────────────────────────────────────────────────────────────────

    [Fact]
    public void Without_activity_review_there_is_no_review_picker_and_everyone_but_administrators_sees_the_notice()
    {
        _team.As("ben", TeamPermissions.RunRead);

        var page = Page();

        Assert.Empty(page.FindAll("[data-testid=library-review-user]"));
        Assert.Equal("Administrators can view your private saved queries.", page.Find("[data-testid=library-admin-notice]").TextContent.Trim());
        Assert.DoesNotContain("Directory", _admin.Calls);
    }

    [Fact]
    public void Without_team_mode_there_is_no_notice_and_no_picker()
    {
        var page = Page();

        Assert.Empty(page.FindAll("[data-testid=library-admin-notice]"));
        Assert.Empty(page.FindAll("[data-testid=library-review-user]"));
    }

    [Fact]
    public void A_reviewer_picks_a_user_and_sees_that_library_read_only_under_a_banner()
    {
        _team.As("owner", TeamPermissions.ActivityReview, TeamPermissions.UsersManage);
        _admin.DirectoryUsers = new[]
        {
            new DirectoryUserDto { Id = "id-owner", Username = "owner", DisplayName = "Owner" },
            new DirectoryUserDto { Id = "ana", Username = "ana", DisplayName = "Ana" },
        };
        _library.Reviewed["ana"] = new List<QueryDto>
        {
            new() { Id = "a1", FolderId = "root-ana", Name = "Ana's report", SqlText = "SELECT 'ana';", Version = 1, ModifiedUtc = DateTimeOffset.UtcNow },
        };
        var page = Page();
        Assert.Empty(page.FindAll("[data-testid=library-admin-notice]"));   // an administrator is not told about administrators

        var picker = page.Find("[data-testid=library-review-user]");
        Assert.Equal(new[] { "My saved queries", "Ana (ana)" }, picker.QuerySelectorAll("option").Select(o => o.TextContent));
        picker.Change("ana");

        page.WaitForAssertion(() => Assert.Contains("Ana's saved queries", page.Find("[data-testid=library-review-banner]").TextContent));
        var row = page.Find("[data-testid=library-query-a1]");
        Assert.Null(row.QuerySelector("[data-testid=library-delete]"));
        Assert.Null(row.QuerySelector("[data-testid=library-more]"));
        Assert.NotNull(row.QuerySelector("[data-testid=library-open]"));
        Assert.Empty(page.FindAll("[data-testid=library-new-folder]"));
        Assert.Empty(page.FindAll("[data-testid=library-import]"));
        Assert.All(_library.Sent<LibraryRequest>().SkipWhile(r => r.ForUserId == null), r => Assert.Equal("ana", r.ForUserId));

        // UI test 2026-12-29, LQ-28: an opened one says whose it is.
        row.QuerySelector("[data-testid=library-open]")!.Click();
        page.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text.StartsWith("This is a copy of Ana's query.", StringComparison.Ordinal)));

        page.Find("[data-testid=library-review-leave]").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=library-review-banner]")));
    }
}
