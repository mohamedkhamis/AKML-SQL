using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// UI test 2026-12-29, the Saved queries page: an import says and shows where the files went, and what it did not take (LQ-22, LQ-23);
/// a review names whose library it shows and has no shared folders (AD-48, LQ-27); without Team mode there is no author (LQ-39);
/// a row whose query is gone says so and leaves (LQ-12); the address opens a folder (LQ-24, LQ-29).
/// </summary>
public sealed class SavedQueriesImportReviewTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeLibrary _library = new();
    private readonly FakeDialogService _dialogs = new() { ConfirmAnswer = _ => true };
    private readonly FakeNotificationService _notifications = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeTeamAdminClient _admin = new();
    private readonly BunitJSModuleInterop _ui;

    private sealed class Downloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    public SavedQueriesImportReviewTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ui = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        var downloads = new Downloads();
        var sql = new SqlConnectionService(new FakeEngineBridge(), new FakeDiagnosticsRingBuffer());
        _ctx.Services.AddSingleton<ILibraryService>(_library);
        _ctx.Services.AddSingleton<IDialogService>(_dialogs);
        _ctx.Services.AddSingleton<INotificationService>(_notifications);
        _ctx.Services.AddSingleton<IFileDownloader>(downloads);
        _ctx.Services.AddSingleton<IQueryTabs>(new QueryTabs(new EditorSessionStore(new InMemoryIndexedDbAdapter()), sql, _dialogs, _notifications, downloads));
        _ctx.Services.AddSingleton<ITeamAccount>(_ => _team);
        _ctx.Services.AddSingleton<ITeamAdminClient>(_admin);
        _ctx.Services.AddSingleton(new LibraryEditorFlow(_library, new LibraryDialogs(), _dialogs, _notifications));
    }

    public void Dispose() => _ctx.Dispose();

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(3);

    private NavigationManager Nav => _ctx.Services.GetRequiredService<NavigationManager>();

    private IRenderedComponent<SavedQueries> Page(string address = "/saved-queries")
    {
        Nav.NavigateTo(address);
        var page = _ctx.Render<SavedQueries>();
        page.WaitForElement("[data-testid=library-tree]");
        return page;
    }

    private static string Row(QueryDto q) => $"[data-testid=library-query-{q.Id}]";

    private static string Title(IRenderedComponent<SavedQueries> page) => page.Find("[data-testid=library-list-title]").TextContent.Trim();

    private static string Error(IRenderedComponent<SavedQueries> page) => page.Find("[data-testid=library-error]").TextContent;

    private string Said => string.Join("|", _notifications.Sent.Select(n => n.Text));

    private string? LastFocus => _ui.Invocations["focusIfLost"].LastOrDefault().Arguments?[1] as string;

    private static Task Choose(IRenderedComponent<SavedQueries> page, params IBrowserFile[] files)
    {
        var input = page.FindComponent<InputFile>().Instance;
        return page.InvokeAsync(() => input.OnChange.InvokeAsync(new InputFileChangeEventArgs(files)));
    }

    [Fact]
    public async Task Files_chosen_before_the_folders_were_read_are_not_lost_without_a_word()
    {
        _library.Gate = new TaskCompletionSource();
        var page = Page();

        await Choose(page, new FileOf("a.sql"));

        Assert.StartsWith("Nothing was imported, because the folders have not been read yet.", Said);
        Assert.Empty(_library.Sent<LibraryActionRequest>());
    }

    private sealed class FileOf(string name, string text = "SELECT 1;") : IBrowserFile
    {
        public string Name => name;
        public DateTimeOffset LastModified => DateTimeOffset.UnixEpoch;
        public long Size => text.Length;
        public string ContentType => "text/plain";

        /// <summary>Reading waits for it.</summary>
        public Task Ready { get; init; } = Task.CompletedTask;

        /// <summary>As when the file was moved after it was chosen.</summary>
        public bool Gone { get; init; }

        public Stream OpenReadStream(long maxAllowedSize, CancellationToken cancellationToken) => new Reading(this, System.Text.Encoding.UTF8.GetBytes(text));

        private sealed class Reading(FileOf file, byte[] bytes) : MemoryStream(bytes)
        {
            public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
            {
                await file.Ready;
                if (file.Gone) throw new Microsoft.JSInterop.JSException("The requested file could not be read.");
                await base.CopyToAsync(destination, bufferSize, cancellationToken);
            }
        }
    }

    // ── LQ-22 ───────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("library-node-deleted")]
    [InlineData("library-node-shared")]
    public async Task An_import_where_no_folder_is_shown_goes_to_My_queries_says_so_and_shows_it(string node)
    {
        var page = Page();
        page.Find($"[data-testid={node}]").Click();
        page.WaitForAssertion(() => Assert.Equal("Import .sql files into My queries", page.Find("[data-testid=library-import]").GetAttribute("title")));

        await Choose(page, new FileOf("monthly.sql"));

        Assert.Equal("Imported 1 to My queries.", Said);
        page.WaitForAssertion(() => Assert.Equal("My queries", Title(page)), Soon);
        Assert.Contains("monthly", page.Find(".akml-library-row").TextContent);
    }

    [Fact]
    public async Task An_import_into_a_folder_names_its_path()
    {
        var sales = _library.AddFolder("Sales");
        var page = Page();
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        Assert.Equal("Import .sql files into My queries / Sales", page.Find("[data-testid=library-import]").GetAttribute("title"));

        await Choose(page, new FileOf("a.sql"), new FileOf("b.sql"));

        Assert.Equal("Imported 2 to My queries / Sales.", Said);
        page.WaitForAssertion(() => Assert.Equal("Sales", Title(page)), Soon);
        Assert.All(_library.Queries, q => Assert.Equal(sales.Id, q.FolderId));
    }

    /// <summary>The folder chosen before the search is not on screen, and may be one that can only be viewed.</summary>
    [Fact]
    public async Task During_a_search_an_import_and_a_new_folder_go_to_My_queries()
    {
        _team.As("ben", TeamPermissions.RunRead);
        _library.Folders.Add(new FolderDto { Id = "s1", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = FolderAccessLevels.View });
        var page = Page();
        page.Find("[data-testid=library-folder-s1]").Click();
        page.Find("[data-testid=library-search]").Input("month");
        page.WaitForElement("[data-testid=library-import]");

        await Choose(page, new FileOf("monthly.sql"));

        Assert.Equal("Imported 1 to My queries.", Said);
        page.WaitForAssertion(() => Assert.Equal("My queries", Title(page)), Soon);
        Assert.Equal(string.Empty, page.Find("[data-testid=library-search]").GetAttribute("value"));

        page.Find("[data-testid=library-folder-s1]").Click();
        page.Find("[data-testid=library-search]").Input("month");
        _dialogs.PromptAnswer = _ => "Old";
        page.WaitForElement("[data-testid=library-new-folder]").Click();
        page.WaitForAssertion(() => Assert.Equal("Old", Title(page)), Soon);
        Assert.Equal(FakeLibrary.RootId, _library.Folders.Single(f => f.Name == "Old").ParentId);
    }

    [Fact]
    public async Task An_import_does_not_pull_back_someone_who_went_elsewhere()
    {
        var sales = _library.AddFolder("Sales");
        var page = Page();
        var ready = new TaskCompletionSource();
        var importing = Choose(page, new FileOf("a.sql") { Ready = ready.Task });
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        ready.SetResult();
        await importing;

        Assert.Equal("Imported 1 to My queries.", Said);
        Assert.Equal("Sales", Title(page));
    }

    [Theory]
    [InlineData("library-new-folder")]
    [InlineData("library-new-shared")]
    public void A_new_folder_does_not_pull_back_someone_who_went_elsewhere(string button)
    {
        _team.As("me", TeamPermissions.FoldersShare);
        var sales = _library.AddFolder("Sales");
        var page = Page();
        _dialogs.PromptAnswer = _ => "Late";
        var answer = _library.ActGate = new TaskCompletionSource();
        page.Find($"[data-testid={button}]").Click();
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        answer.SetResult();

        page.WaitForAssertion(() => Assert.Contains("Late", page.Find("[data-testid=library-tree]").TextContent), Soon);
        Assert.Equal("Sales", Title(page));
    }

    // ── LQ-23 ───────────────────────────────────────────────────────────────────────────────────────────

    private static IBrowserFile[] Files(int count) => Enumerable.Range(0, count).Select(i => (IBrowserFile)new FileOf($"f{i}.sql")).ToArray();

    [Fact]
    public async Task More_files_than_the_limit_are_refused_in_words()
    {
        var page = Page();

        await Choose(page, Files(501));

        Assert.Equal(("Choose up to 500 files at a time. You chose 501, so nothing was imported.", NotificationKind.Warning), Assert.Single(_notifications.Sent));
        Assert.Empty(_library.Imports);

        await Choose(page, Files(500));
        Assert.Equal(500, Assert.Single(_library.Imports).Count);
        Assert.Contains("Imported 500 to My queries.", Said);
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_is_named_and_the_others_are_imported()
    {
        var page = Page();

        await Choose(page, new FileOf("a.sql"), new FileOf("moved.sql") { Gone = true }, new FileOf("b.sql"));

        Assert.Equal(("Imported 2 to My queries. Skipped 1: moved.sql (could not be read).", NotificationKind.Warning), Assert.Single(_notifications.Sent));
    }

    [Fact]
    public async Task An_import_whose_answer_was_lost_stays_on_screen_and_shows_the_folder_to_look_in()
    {
        _library.ImportAnswer = _ => new LibraryActionResponse { Ok = false, Status = LibraryService.NoAnswer };
        var page = Page("/saved-queries?folder=deleted");

        await Choose(page, new FileOf("a.sql"));

        Assert.Contains("Look in My queries before you import", Assert.Single(_notifications.Staying).Text);
        Assert.DoesNotContain("Nothing was imported", Said);
        page.WaitForAssertion(() => Assert.Equal("My queries", Title(page)), Soon);
    }

    [Fact]
    public async Task While_files_are_read_a_second_choice_does_nothing_and_the_file_box_stays()
    {
        _team.As("ben", TeamPermissions.RunRead);
        _library.Folders.Add(new FolderDto { Id = "s1", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = FolderAccessLevels.View });
        var page = Page();
        var ready = new TaskCompletionSource();
        var importing = Choose(page, new FileOf("a.sql") { Ready = ready.Task });
        page.WaitForAssertion(() => Assert.Equal("true", page.Find("[data-testid=library-import]").GetAttribute("aria-disabled")));
        Assert.Equal("Importing…", page.Find("[data-testid=library-importing]").TextContent);

        await Choose(page, new FileOf("b.sql"));
        page.Find("[data-testid=library-folder-s1]").Click();   // no import there, but the file box is still being read
        Assert.NotNull(page.Find("[data-testid=library-import-input]"));
        ready.SetResult();
        await importing;

        Assert.Equal("Imported 1 to My queries.", Said);
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=library-import]")), Soon);
    }

    [Fact]
    public async Task Leaving_the_page_while_files_are_read_says_that_nothing_was_imported()
    {
        var page = Page();
        var ready = new TaskCompletionSource();
        var importing = Choose(page, new FileOf("a.sql") { Ready = ready.Task });
        await _ctx.DisposeComponentsAsync();
        ready.SetResult();
        await importing;

        Assert.Empty(_library.Imports);
        Assert.Contains("Nothing was imported, because you left Saved queries", Said);
    }

    // ── AD-48, LQ-27, LQ-37: the review ─────────────────────────────────────────────────────────────────

    private void AnaIsReviewed(bool deleted = false)
    {
        _team.As("owner", TeamPermissions.ActivityReview);
        _admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "ana", Username = "ana.k", DisplayName = "Ana Karim", IsDeleted = deleted } };
        _library.Reviewed["ana"] = new List<QueryDto>
        {
            new() { Id = "a1", FolderId = "root-ana", Name = "Hers", SqlText = "SELECT 1;", Version = 1, ModifiedUtc = DateTimeOffset.UtcNow, ModifiedBy = "Ana Karim" },
        };
    }

    [Fact]
    public void A_review_calls_the_library_by_its_owners_name()
    {
        AnaIsReviewed();
        var page = Page("/saved-queries?review=ana");

        page.WaitForAssertion(() => Assert.Equal("Ana Karim's queries", Title(page)), Soon);
        Assert.Contains("Ana Karim's queries", page.Find("[data-testid=library-folder-root-ana]").TextContent);
        Assert.Equal("Ana Karim", page.Find("[data-testid=library-list-title] [dir=auto]").TextContent);
        Assert.DoesNotContain("My queries", page.Find("[data-testid=library-tree]").TextContent);
        page.Find("[data-testid=library-search]").Input("hers");
        page.WaitForAssertion(() => Assert.Equal("Ana Karim's queries", page.Find("[data-testid=library-row-folder]").TextContent.Trim()), Soon);

        page.Find("[data-testid=library-review-leave]").Click();
        page.WaitForAssertion(() => Assert.Equal("My queries", Title(page)), Soon);
        Assert.Contains("My queries", page.Find("[data-testid=library-tree]").TextContent);
    }

    [Fact]
    public void The_reviewed_library_is_there_before_the_names_are()
    {
        AnaIsReviewed();
        var names = new TaskCompletionSource();
        _admin.Gate = names;

        var page = Page("/saved-queries?review=ana");

        page.WaitForElement("[data-testid=library-query-a1]");
        Assert.Equal("This person's queries", Title(page));
        Assert.Contains("You are reviewing this person's saved queries.", page.Find("[data-testid=library-review-banner]").TextContent);
        names.SetResult();
        page.WaitForAssertion(() => Assert.Equal("Ana Karim's queries", Title(page)), Soon);
    }

    /// <summary>One span over " / مبيعات" took the direction of the name, and the slash went to its far end.</summary>
    [Fact]
    public void Each_name_of_a_folder_path_takes_its_own_direction()
    {
        AnaIsReviewed();
        FolderDto Private(string id, string? parent, string name) => new() { Id = id, ParentId = parent, Name = name, OwnerUserId = "ana", Access = FolderAccessLevels.Review };
        _library.ReadAnswer = r => r.ForUserId != "ana" ? null : r.Action switch
        {
            LibraryReadActions.Tree => new LibraryResponse { Ok = true, Folders = new[] { Private("root-ana", null, "My queries"), Private("f1", "root-ana", "مبيعات"), Private("f2", "f1", "تقارير") } },
            LibraryReadActions.Deleted => new LibraryResponse { Ok = true, Queries = new[] { new QueryHeaderDto { Id = "a9", FolderId = "f2", Name = "Old", Version = 1, DeletedUtc = DateTimeOffset.UtcNow } } },
            _ => new LibraryResponse { Ok = true, Total = 1, Queries = new[] { new QueryHeaderDto { Id = "a1", FolderId = "f2", Name = "Hers", Version = 1 } } },
        };
        var page = Page("/saved-queries?review=ana");
        page.WaitForAssertion(() => Assert.Equal("Ana Karim's queries", Title(page)), Soon);

        page.Find("[data-testid=library-search]").Input("hers");
        page.WaitForAssertion(() => Assert.Equal("Ana Karim's queries / مبيعات / تقارير", page.Find("[data-testid=library-row-folder]").TextContent.Trim()), Soon);
        Assert.Equal(new[] { "Ana Karim", "مبيعات", "تقارير" }, page.FindAll("[data-testid=library-row-folder] [dir=auto]").Select(n => n.TextContent));

        page.Find("[data-testid=library-node-deleted]").Click();
        var said = page.WaitForElement("[data-testid=library-query-a9] .akml-hint");
        Assert.Contains("from Ana Karim's queries / مبيعات / تقارير · Version 1", said.TextContent);
        Assert.Equal(new[] { "Ana Karim", "مبيعات", "تقارير" }, said.QuerySelectorAll("[dir=auto]").Select(n => n.TextContent));
    }

    [Fact]
    public void A_deleted_account_is_named_by_its_username()
    {
        AnaIsReviewed(deleted: true);
        var page = Page("/saved-queries?review=ana");

        page.WaitForAssertion(() => Assert.Equal("ana.k's queries", Title(page)), Soon);
        Assert.Contains("ana.k (deleted account)'s saved queries", page.Find("[data-testid=library-review-banner]").TextContent);
    }

    [Theory]
    [InlineData("/saved-queries?review=ana")]
    [InlineData("/saved-queries?review=ana&folder=shared")]
    public void A_review_has_no_shared_folders_and_says_where_they_are(string address)
    {
        AnaIsReviewed();
        var page = Page(address);

        page.WaitForAssertion(() => Assert.Equal("Ana Karim's queries", Title(page)), Soon);
        Assert.Empty(page.FindAll("[data-testid=library-node-shared]"));
        var note = page.Find("[data-testid=library-review-shared-note]");
        Assert.Contains("Shared folders are not part of a review.", note.TextContent);
        Assert.Equal("admin/folders", note.QuerySelector("a")!.GetAttribute("href"));
        Assert.Empty(page.FindAll("[data-testid=library-error]"));
    }

    [Fact]
    public void Someone_who_never_saved_a_query_has_a_library_to_come_back_to()
    {
        AnaIsReviewed();
        _library.Reviewed["ana"].Clear();
        _library.ReviewedHasRoot = false;
        var page = Page("/saved-queries?review=ana");
        page.WaitForAssertion(() => Assert.Equal("Ana Karim's queries", Title(page)), Soon);
        Assert.Equal("No saved queries.", page.Find("[data-testid=library-empty]").TextContent.Trim());

        page.Find("[data-testid=library-node-deleted]").Click();
        page.WaitForAssertion(() => Assert.Equal("Recently deleted", Title(page)), Soon);
        Assert.Contains("folder=deleted", Nav.Uri);
        var own = page.Find("[data-testid=library-review-root]");
        Assert.Equal("Ana Karim's queries", own.TextContent.Trim());
        own.Click();

        page.WaitForAssertion(() => Assert.Equal("Ana Karim's queries", Title(page)), Soon);
        Assert.Equal("true", page.Find("[data-testid=library-review-root]").GetAttribute("aria-current"));
        Assert.DoesNotContain("folder=", Nav.Uri);
        Assert.Empty(page.FindAll("[data-testid=library-error]"));
    }

    // ── LQ-18: a small window ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public void What_was_chosen_is_brought_into_view()
    {
        var module = _ctx.JSInterop.SetupModule("./js/akml-library-list.js");
        module.SetupVoid("keepScroll", _ => true).SetVoidResult();
        module.SetupVoid("bringIntoView", _ => true).SetVoidResult();
        var sales = _library.AddFolder("Sales");
        var q = _library.Add("A", "SELECT 1;", sales.Id);
        var page = Page();
        Assert.Empty(module.Invocations["bringIntoView"]);

        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        page.WaitForAssertion(() => Assert.Single(module.Invocations["bringIntoView"]), Soon);
        page.Find($"{Row(q)} [data-testid=library-select]").Click();
        page.WaitForAssertion(() => Assert.Equal(2, module.Invocations["bringIntoView"].Count), Soon);
    }

    [Fact]
    public void Why_an_action_did_not_work_is_brought_into_view_each_time()
    {
        var module = _ctx.JSInterop.SetupModule("./js/akml-library-list.js");
        module.SetupVoid("keepScroll", _ => true).SetVoidResult();
        module.SetupVoid("bringIntoView", _ => true).SetVoidResult();
        var a = _library.Add("A", "SELECT 1;");
        var b = _library.Add("B", "SELECT 2;");
        _library.Add("C", "SELECT 3;");
        var page = Page();
        _library.Queries.Remove(a);

        page.Find($"{Row(a)} [data-testid=library-delete]").Click(new MouseEventArgs { Detail = 1, ClientX = 900, ClientY = 200 });
        page.WaitForAssertion(() => Assert.StartsWith("A was deleted meanwhile", Error(page)), Soon);
        page.WaitForAssertion(() => Assert.Single(module.Invocations["bringIntoView"]), Soon);

        _library.Queries.Remove(b);
        page.Find($"{Row(b)} [data-testid=library-delete]").Click(new MouseEventArgs { Detail = 1, ClientX = 900, ClientY = 600 });
        page.WaitForAssertion(() => Assert.StartsWith("B was deleted meanwhile", Error(page)), Soon);
        page.WaitForAssertion(() => Assert.Equal(2, module.Invocations["bringIntoView"].Count), Soon);
    }

    /// <summary>In one column the matches stood under the whole folder tree; the style sheet hides it by this class.</summary>
    [Fact]
    public void While_there_are_words_in_the_search_box_the_page_says_so_to_its_style_sheet()
    {
        var page = Page();
        Assert.Empty(page.FindAll(".akml-library-body.is-searching"));

        page.Find("[data-testid=library-search]").Input("x");
        Assert.NotNull(page.Find(".akml-library-body.is-searching"));

        page.Find("[data-testid=library-search]").Input(string.Empty);
        Assert.Empty(page.FindAll(".akml-library-body.is-searching"));
    }

    // ── LQ-39 ───────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_versions_name_who_saved_them_only_in_Team_mode(bool team)
    {
        if (team) _team.As("ben", TeamPermissions.RunRead);
        var q = _library.Add("Daily orders", "SELECT 1;");
        _library.Versions[q.Id][0].SavedBy = "Owner";
        var page = Page();

        page.Find($"{Row(q)} [data-testid=library-versions]").Click();

        var row = page.WaitForElement("[data-testid=library-version-1]");
        var heads = page.FindAll("[data-testid=library-versions-list] th").Select(h => h.TextContent).ToArray();
        Assert.Equal(team, row.TextContent.Contains("Owner"));
        Assert.Equal(team, heads.Contains("By"));
        Assert.Equal(heads.Length, row.QuerySelectorAll("td").Length);
    }

    [Fact]
    public void Without_Team_mode_no_row_and_no_text_names_an_author()
    {
        var q = _library.Add("Daily orders", "SELECT 1;");
        q.ModifiedBy = "Owner";
        var page = Page();

        page.Find($"{Row(q)} [data-testid=library-select]").Click();
        page.WaitForElement("[data-testid=library-preview]");

        // The text, not the markup: in the markup the name stands in an element of its own.
        var row = page.Find(Row(q)).TextContent;
        Assert.Contains("Version 1", row);
        Assert.DoesNotContain("Owner", row);
        Assert.DoesNotContain("Owner", page.Find("[data-testid=library-preview]").TextContent);
    }

    // ── LQ-12: a row that another window or another person took away ─────────────────────────────────────

    [Theory]
    [InlineData("library-delete")]
    [InlineData("library-select")]
    [InlineData("library-open")]
    public void A_row_whose_query_is_gone_says_so_and_leaves(string button)
    {
        var a = _library.Add("A", "SELECT 1;");
        var b = _library.Add("B", "SELECT 2;");
        var page = Page();
        _library.Queries.Remove(a);

        page.Find($"{Row(a)} [data-testid={button}]").Click(new MouseEventArgs { Detail = 1, ClientX = 900, ClientY = 200 });

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(a))), Soon);
        Assert.NotNull(page.Find(Row(b)));
        page.WaitForAssertion(() => Assert.Equal("#akml-library-row-" + b.Id, LastFocus), Soon);
        if (button == "library-open") Assert.Contains("not found", Said);   // said by the flow that opens it
        else Assert.Equal("A was deleted meanwhile, or you no longer have access to it.", Error(page));
    }

    [Fact]
    public void A_double_click_on_a_query_that_is_gone_says_it_once_and_keeps_the_focus_in_the_list()
    {
        var a = _library.Add("A", "SELECT 1;");
        var b = _library.Add("B", "SELECT 2;");
        var c = _library.Add("C", "SELECT 3;");
        var page = Page();
        _library.Queries.Remove(a);
        _library.Queries.Remove(b);   // the row below went too, so the focus cannot go there
        var reading = _library.Gate = new TaskCompletionSource();
        var name = $"{Row(a)} [data-testid=library-select]";

        page.Find(name).Click(new MouseEventArgs { Detail = 1, ClientX = 300, ClientY = 200 });
        page.Find(name).Click(new MouseEventArgs { Detail = 2, ClientX = 300, ClientY = 200 });
        page.Find(name).DoubleClick(new MouseEventArgs { Detail = 2, ClientX = 300, ClientY = 200 });
        _library.Gate = null;
        reading.SetResult();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(a))), Soon);
        page.WaitForAssertion(() => Assert.Equal("#akml-library-row-" + c.Id, LastFocus), Soon);
        Assert.Single(_notifications.Sent);
        Assert.Empty(page.FindAll("[data-testid=library-error]"));
    }

    [Fact]
    public void Closing_the_versions_of_a_query_that_is_gone_reads_the_list_again()
    {
        var a = _library.Add("A", "SELECT 1;");
        var b = _library.Add("B", "SELECT 2;");
        var page = Page();
        _library.Queries.Remove(a);

        page.Find($"{Row(a)} [data-testid=library-versions]").Click();
        page.WaitForElement("[data-testid=library-versions-close]").Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(a))), Soon);
        page.WaitForAssertion(() => Assert.Equal("#akml-library-row-" + b.Id, LastFocus), Soon);
    }

    [Fact]
    public void Closing_the_versions_of_a_query_that_is_there_leaves_the_focus_with_it()
    {
        var a = _library.Add("A", "SELECT 1;");
        _library.Add("B", "SELECT 2;");
        var page = Page();

        page.Find($"{Row(a)} [data-testid=library-versions]").Click();
        page.WaitForElement("[data-testid=library-versions-close]").Click();

        page.WaitForAssertion(() => Assert.Equal("#akml-library-row-" + a.Id, LastFocus), Soon);
    }

    [Fact]
    public void A_query_restored_elsewhere_is_not_said_to_be_deleted()
    {
        var sales = _library.AddFolder("Sales");
        var a = _library.Add("A", "SELECT 1;", sales.Id);
        _library.Deleted.Add(a.Id);
        var page = Page();
        page.Find("[data-testid=library-node-deleted]").Click();
        page.WaitForElement(Row(a));
        _library.Deleted.Remove(a.Id);
        _library.ActAnswer = _ => new LibraryActionResponse { Ok = false, Status = LibraryStatuses.NotFound, Message = "The saved query or folder was deleted, or you no longer have access to it." };

        page.Find($"{Row(a)} [data-testid=library-restore]").Click();

        page.WaitForAssertion(() => Assert.Equal("A was restored meanwhile. It is in My queries / Sales.", Error(page)), Soon);
        Assert.Empty(page.FindAll(Row(a)));
    }

    [Fact]
    public void A_move_to_a_folder_that_is_gone_names_the_folder()
    {
        var sales = _library.AddFolder("Sales");
        var a = _library.Add("A", "SELECT 1;");
        var page = Page();
        page.Find($"{Row(a)} [data-testid=library-more]").Click();
        page.WaitForElement("[data-testid=library-move]").Click();
        _library.Folders.Remove(sales);
        _library.ActAnswer = _ => new LibraryActionResponse { Ok = false, Status = LibraryStatuses.NotFound, Message = "The saved query or folder was deleted, or you no longer have access to it." };
        page.WaitForElement($"[data-testid=library-move-to-{sales.Id}]").Click();

        page.WaitForAssertion(() => Assert.Equal("A was not moved. My queries / Sales was deleted, or you no longer have access to it.", Error(page)), Soon);
        Assert.NotNull(page.Find(Row(a)));
        Assert.Empty(page.FindAll($"[data-testid=library-folder-{sales.Id}]"));
    }

    // ── LQ-24, LQ-29: an address that names a folder (Administration › Shared folders links here) ────────

    private void ReportsAreShared()
    {
        _team.As("admin", TeamPermissions.UsersManage);
        _library.Folders.Add(new FolderDto { Id = "shared", Name = "Reports", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = FolderAccessLevels.Owner });
        _library.Folders.Add(new FolderDto { Id = "child", ParentId = "shared", Name = "Monthly", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = FolderAccessLevels.Owner });
    }

    [Fact]
    public void The_address_of_a_folder_that_is_gone_says_so_once()
    {
        ReportsAreShared();

        var page = Page("/saved-queries?folder=gone");
        page.WaitForAssertion(() => Assert.Contains("not among", Error(page)), Soon);
        Assert.Equal("My queries", Title(page));
        page.Find("[data-testid=library-refresh]").Click();   // said once
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=library-error]")), Soon);
    }

    [Fact]
    public void The_address_of_a_folder_is_kept_until_the_server_answers()
    {
        ReportsAreShared();
        _library.IsAvailable = false;
        Nav.NavigateTo("/saved-queries?folder=child");
        var page = _ctx.Render<SavedQueries>();
        page.WaitForElement("[data-testid=library-unavailable]");

        _library.IsAvailable = true;
        page.Find("[data-testid=library-refresh]").Click();

        page.WaitForAssertion(() => Assert.Equal("Monthly", Title(page)), Soon);
        Assert.Equal("true", page.Find("[data-testid=library-folder-child]").GetAttribute("aria-current"));
        // Only where the page starts: a refresh keeps the folder chosen since.
        page.Find("[data-testid=library-folder-root]").Click();
        page.Find("[data-testid=library-refresh]").Click();
        page.WaitForAssertion(() => Assert.Null(page.Find("[data-testid=library-refresh]").GetAttribute("aria-disabled")), Soon);
        Assert.Equal("My queries", Title(page));
    }
}
