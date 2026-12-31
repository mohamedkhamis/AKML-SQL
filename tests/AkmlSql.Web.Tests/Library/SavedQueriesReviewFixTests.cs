using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Library;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// Review of PR #262 (2026-12-03), the Saved queries page: a long name keeps its full text in a tooltip (PS1); a menu
/// opened with Enter or Space opens under its button (PS4, TM4); the list is rendered again after a command run from the
/// menu (TM4); a folder name that is taken is refused in the dialog, and a refusal only the engine can find asks again
/// with the name typed (PS5); Shared folders says what it needs without Team mode (PS11); the page and the preview use the
/// header and empty state History and Snippets use (TH13).
/// </summary>
public sealed class SavedQueriesReviewFixTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeLibrary _library = new();
    private readonly FakeDialogService _fakeDialogs = new();
    private readonly LateDialogs _dialogs;
    private readonly FakeNotificationService _notifications = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeTeamAdminClient _admin = new();

    private sealed class Downloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    /// <summary>The fake dialogs, with a prompt the test can leave open: its answer comes when the test gives it.</summary>
    private sealed class LateDialogs(FakeDialogService inner) : IDialogService
    {
        public TaskCompletionSource<string?>? Pending { get; set; }

        public Task<bool> ConfirmAsync(DialogRequest request) => inner.ConfirmAsync(request);
        public Task<DialogChoice> ChooseAsync(DialogRequest request) => inner.ChooseAsync(request);
        public Task AlertAsync(string title, string message) => inner.AlertAsync(title, message);
        public DialogEntry? Current => null;
#pragma warning disable CS0067 // never raised: no host in component tests
        public event Action? Changed;
#pragma warning restore CS0067
        public void Complete(DialogEntry entry, object? result) { }

        public Task<string?> PromptAsync(PromptRequest request)
        {
            if (Pending == null) return inner.PromptAsync(request);
            inner.Prompts.Add(request);
            return Pending.Task;
        }
    }

    public SavedQueriesReviewFixTests()
    {
        _dialogs = new LateDialogs(_fakeDialogs);
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var downloads = new Downloads();
        var sql = new SqlConnectionService(new FakeEngineBridge(), new FakeDiagnosticsRingBuffer());
        var tabs = new QueryTabs(new EditorSessionStore(new InMemoryIndexedDbAdapter()), sql, _fakeDialogs, _notifications, downloads);
        _ctx.Services.AddSingleton<ILibraryService>(_library);
        _ctx.Services.AddSingleton<IDialogService>(_dialogs);
        _ctx.Services.AddSingleton<INotificationService>(_notifications);
        _ctx.Services.AddSingleton<IFileDownloader>(downloads);
        _ctx.Services.AddSingleton<IQueryTabs>(tabs);
        _ctx.Services.AddSingleton<ITeamAccount>(_ => _team);
        _ctx.Services.AddSingleton<ITeamAdminClient>(_admin);
        _ctx.Services.AddSingleton(new LibraryEditorFlow(_library, new LibraryDialogs(), _fakeDialogs, _notifications));
    }

    public void Dispose() => _ctx.Dispose();

    private IRenderedComponent<SavedQueries> Page()
    {
        var page = _ctx.Render<SavedQueries>();
        page.WaitForElement("[data-testid=library-tree]");
        return page;
    }

    private static string Row(QueryDto q) => $"[data-testid=library-query-{q.Id}]";

    private static readonly MouseEventArgs Pointer = new() { Detail = 1, ClientX = 300, ClientY = 200 };

    // ── PS1 / TV12: a long name ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_name_carries_its_full_text_as_a_tooltip_because_the_row_cuts_it()
    {
        var name = "Quarterly revenue by customer segment and sales region including returns and credit notes";
        var q = _library.Add(name, "SELECT 1;");

        var page = Page();

        Assert.Equal(name, page.Find($"{Row(q)} .akml-library-row-name").GetAttribute("title"));
    }

    // ── PS4 / TM4: where the menu opens ─────────────────────────────────────────────────────────────────

    [Fact]
    public void More_actions_opened_from_the_keyboard_opens_under_its_button()
    {
        var anchor = _ctx.JSInterop.SetupModule("./js/akml-menu-anchor.js");
        anchor.Setup<double[]?>("focusedCorner").SetResult(new[] { 749d, 213d });
        var q = _library.Add("Daily orders", "SELECT 1;");
        var page = Page();

        // Enter or Space on the button: a click with no pointer position (0, 0) and no click count.
        page.Find($"{Row(q)} [data-testid=library-more]").Click(new MouseEventArgs { Detail = 0, ClientX = 0, ClientY = 0 });

        page.WaitForAssertion(() =>
        {
            var menu = page.FindComponent<ContextMenu>().Instance;
            Assert.Equal((749d, 213d), (menu.X, menu.Y));
        });
    }

    [Fact]
    public void Folder_actions_opened_from_the_keyboard_opens_under_its_button()
    {
        var anchor = _ctx.JSInterop.SetupModule("./js/akml-menu-anchor.js");
        anchor.Setup<double[]?>("focusedCorner").SetResult(new[] { 758d, 128d });
        var sales = _library.AddFolder("Sales");
        var page = Page();
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();

        page.WaitForElement("[data-testid=library-folder-actions]").Click(new MouseEventArgs { Detail = 0 });

        page.WaitForAssertion(() =>
        {
            var menu = page.FindComponent<ContextMenu>().Instance;
            Assert.Equal((758d, 128d), (menu.X, menu.Y));
        });
    }

    [Fact]
    public void The_mouse_still_opens_the_menu_at_the_pointer()
    {
        var anchor = _ctx.JSInterop.SetupModule("./js/akml-menu-anchor.js");
        anchor.Setup<double[]?>("focusedCorner").SetResult(new[] { 749d, 213d });
        var q = _library.Add("Daily orders", "SELECT 1;");
        var page = Page();

        page.Find($"{Row(q)} [data-testid=library-more]").Click(Pointer);

        page.WaitForAssertion(() =>
        {
            var menu = page.FindComponent<ContextMenu>().Instance;
            Assert.Equal((300d, 208d), (menu.X, menu.Y));
        });
        Assert.Empty(anchor.Invocations["focusedCorner"]);
    }

    [Fact]
    public void Without_a_place_for_the_button_the_menu_still_opens()
    {
        var q = _library.Add("Daily orders", "SELECT 1;");
        var page = Page();   // loose interop: the module is not there, as before the page is interactive

        page.Find($"{Row(q)} [data-testid=library-more]").Click();

        page.WaitForElement("[data-testid=library-rename]");
    }

    // ── TM4: the list after a command from the menu ─────────────────────────────────────────────────────

    [Fact]
    public void The_list_shows_the_new_name_after_Rename_from_the_menu()
    {
        var q = _library.Add("Daily orders", "SELECT 1;");
        var page = Page();
        _dialogs.Pending = new TaskCompletionSource<string?>();
        page.Find($"{Row(q)} [data-testid=library-more]").Click(Pointer);
        page.WaitForElement("[data-testid=library-rename]").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=library-menu]")));

        // The answer comes after the menu has closed and the page has rendered without it, as in the browser.
        page.InvokeAsync(() => _dialogs.Pending.SetResult("Morning orders"));

        page.WaitForAssertion(() => Assert.Equal("Morning orders", page.Find($"{Row(q)} .akml-library-row-name").TextContent));
    }

    // ── ER-4 (UI test 2026-12-29): a name the folder already has, for Rename and Move to ──────────────

    [Fact]
    public void Rename_warns_when_the_folder_has_the_name_and_blocks_nothing()
    {
        var sales = _library.AddFolder("Sales");
        var q = _library.Add("Daily orders", "SELECT 1;");
        _library.Add("Monthly", "SELECT 2;");
        _library.Add("Yearly", "SELECT 3;", sales.Id);
        var page = Page();
        _fakeDialogs.PromptAnswer = _ => null;
        page.Find($"{Row(q)} [data-testid=library-more]").Click(Pointer);
        page.WaitForElement("[data-testid=library-rename]").Click();

        page.WaitForAssertion(() => Assert.Single(_fakeDialogs.Prompts));
        var ask = _fakeDialogs.Prompts.Single();
        Assert.Equal("This folder already has a saved query named “MONTHLY”. Renaming keeps both.", ask.Warn!(" MONTHLY "));
        Assert.Null(ask.Validate!("Monthly"));
        Assert.Null(ask.Warn!("DAILY ORDERS"));   // its own name
        Assert.Null(ask.Warn!("Yearly"));         // in another folder
        Assert.Null(ask.Warn!(" "));
    }

    [Theory]
    [InlineData("daily ORDERS", "Moved Daily orders to My queries / Sales. That folder already had a saved query of that name, and now has both.")]
    [InlineData("Yearly", "Moved Daily orders to My queries / Sales.")]
    public void Move_to_says_when_the_folder_had_the_name(string there, string said)
    {
        var sales = _library.AddFolder("Sales");
        var q = _library.Add("Daily orders", "SELECT 1;");
        _library.Add(there, "SELECT 2;", sales.Id);
        var page = Page();
        page.Find($"{Row(q)} [data-testid=library-more]").Click(Pointer);
        page.WaitForElement("[data-testid=library-move]").Click();
        page.WaitForElement($"[data-testid=library-move-to-{sales.Id}]").Click();

        page.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text == said));
        Assert.Equal(sales.Id, _library.Queries.Single(x => x.Id == q.Id).FolderId);
    }

    // ── PS5: a folder name that is taken ────────────────────────────────────────────────────────────────

    [Fact]
    public void New_folder_refuses_a_name_already_in_that_folder_while_the_dialog_is_open()
    {
        var sales = _library.AddFolder("Sales");
        _library.AddFolder("Monthly", sales.Id);
        var page = Page();
        _fakeDialogs.PromptAnswer = _ => null;

        page.Find("[data-testid=library-new-folder]").Click();

        page.WaitForAssertion(() => Assert.Single(_fakeDialogs.Prompts));
        var ask = _fakeDialogs.Prompts.Single();
        Assert.Equal("A folder of that name is already here.", ask.Validate!("Sales"));
        Assert.Equal("A folder of that name is already here.", ask.Validate!("  sales "));   // trimmed, any letter case: the engine's rule
        Assert.Null(ask.Validate!("Monthly"));                                               // that one is inside Sales, not here
        Assert.Null(ask.Validate!("Reports"));
        Assert.Equal("Enter a name.", ask.Validate!("  "));
        Assert.DoesNotContain(_library.Sent<LibraryActionRequest>(), r => r.Action == LibraryActions.CreateFolder);
    }

    [Fact]
    public void Rename_folder_refuses_a_sibling_name_and_accepts_its_own()
    {
        var sales = _library.AddFolder("Sales");
        _library.AddFolder("Reports");
        var page = Page();
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        _fakeDialogs.PromptAnswer = _ => null;

        page.WaitForElement("[data-testid=library-folder-actions]").Click(Pointer);
        page.WaitForElement("[data-testid=library-folder-rename]").Click();

        page.WaitForAssertion(() => Assert.Single(_fakeDialogs.Prompts));
        var ask = _fakeDialogs.Prompts.Single();
        Assert.Equal("A folder of that name is already here.", ask.Validate!("reports"));
        Assert.Null(ask.Validate!("Sales"));
        Assert.Null(ask.Validate!("SALES"));   // only the letter case changes: allowed
    }

    [Fact]
    public void New_shared_folder_refuses_the_name_of_a_shared_folder_shown()
    {
        _team.As("owner", TeamPermissions.FoldersShare);
        _library.Folders.Add(new FolderDto { Id = "s1", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "me", Access = FolderAccessLevels.Owner });
        _library.AddFolder("Sales");
        var page = Page();
        _fakeDialogs.PromptAnswer = _ => null;

        page.Find("[data-testid=library-new-shared]").Click();

        page.WaitForAssertion(() => Assert.Single(_fakeDialogs.Prompts));
        var ask = _fakeDialogs.Prompts.Single();
        Assert.Equal("A folder of that name is already here.", ask.Validate!("team reports"));
        Assert.Null(ask.Validate!("Sales"));   // a private folder of that name does not stand in the way
    }

    [Fact]
    public void A_refusal_only_the_engine_can_find_asks_again_with_the_name_typed_and_the_reason()
    {
        var page = Page();
        // Another window made "Monthly" meanwhile: this page's list does not have it, the engine does.
        _library.ActAnswer = r => r.Action == LibraryActions.CreateFolder && r.Name == "Monthly"
            ? new LibraryActionResponse { Ok = false, Status = LibraryStatuses.Refused, Message = "A folder of that name is already here." }
            : null;
        var answers = new Queue<string?>(new[] { "Monthly", "Monthly 2" });
        _fakeDialogs.PromptAnswer = _ => answers.Dequeue();

        page.Find("[data-testid=library-new-folder]").Click();

        page.WaitForAssertion(() => Assert.Single(_library.Folders, f => f.Name == "Monthly 2"));
        Assert.Equal(2, _fakeDialogs.Prompts.Count);
        var again = _fakeDialogs.Prompts[1];
        Assert.Equal("Monthly", again.InitialValue);
        Assert.Contains("A folder of that name is already here.", again.Message);
        Assert.Equal("New folder", again.Title);
        Assert.Empty(page.FindAll("[data-testid=library-error]"));   // said in the dialog, not left on the page
    }

    [Fact]
    public void Cancel_after_a_refusal_leaves_nothing_on_the_page()
    {
        var page = Page();
        _library.ActAnswer = r => r.Action == LibraryActions.CreateFolder
            ? new LibraryActionResponse { Ok = false, Status = LibraryStatuses.Refused, Message = "A folder of that name is already here." }
            : null;
        var answers = new Queue<string?>(new[] { "Monthly", null });
        _fakeDialogs.PromptAnswer = _ => answers.Dequeue();

        page.Find("[data-testid=library-new-folder]").Click();

        page.WaitForAssertion(() => Assert.Equal(2, _fakeDialogs.Prompts.Count));
        Assert.Empty(page.FindAll("[data-testid=library-error]"));
        Assert.DoesNotContain(_library.Folders, f => f.Name == "Monthly");
    }

    // ── PS11: Shared folders without Team mode ──────────────────────────────────────────────────────────

    [Fact]
    public void Shared_folders_without_Team_mode_says_what_it_needs()
    {
        var page = Page();   // classic: no account, Team mode off

        page.Find("[data-testid=library-node-shared]").Click();

        page.WaitForAssertion(() =>
        {
            var empty = page.Find("[data-testid=library-empty]").TextContent;
            Assert.Contains("No shared folders.", empty);
            Assert.Contains("Team mode", empty);
        });
    }

    [Fact]
    public void Shared_folders_in_Team_mode_says_who_makes_them()
    {
        _team.As("ben", TeamPermissions.RunRead);
        var page = Page();
        page.Find("[data-testid=library-node-shared]").Click();
        page.WaitForAssertion(() =>
        {
            var empty = page.Find("[data-testid=library-empty]").TextContent;
            Assert.Contains("No shared folders.", empty);
            Assert.Contains("administrator", empty);
            Assert.DoesNotContain("Team mode is off", empty);
        });
    }

    [Fact]
    public void Shared_folders_for_someone_who_can_share_points_at_the_button()
    {
        _team.As("owner", TeamPermissions.FoldersShare);
        var page = Page();
        page.Find("[data-testid=library-node-shared]").Click();
        page.WaitForAssertion(() => Assert.Contains("New shared folder", page.Find("[data-testid=library-empty]").TextContent));
    }

    // ── R14: deleting a recycled shared folder for good ─────────────────────────────────────────────────

    private IRenderedComponent<SavedQueries> DeletedPageWith(string access)
    {
        _team.As("ben", TeamPermissions.RunRead);
        _library.Folders.Add(new FolderDto { Id = "s1", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = access });
        _library.Deleted.Add("s1");
        var page = Page();
        page.Find("[data-testid=library-node-deleted]").Click();
        page.WaitForElement("[data-testid=library-deleted-folder-s1]");
        return page;
    }

    [Fact]
    public void A_recycled_shared_folder_offers_Delete_permanently_only_to_its_owner_and_administrators()
    {
        var page = DeletedPageWith(FolderAccessLevels.Edit);   // an edit grant recycles and restores, nothing more

        var row = page.Find("[data-testid=library-deleted-folder-s1]");
        Assert.NotNull(row.QuerySelector("[data-testid=library-restore]"));
        Assert.Null(row.QuerySelector("[data-testid=library-purge]"));
    }

    [Fact]
    public void The_owner_or_an_administrator_of_a_recycled_shared_folder_can_delete_it_permanently()
    {
        var page = DeletedPageWith(FolderAccessLevels.Owner);   // the engine reports an administrator as Owner too

        var row = page.Find("[data-testid=library-deleted-folder-s1]");
        Assert.NotNull(row.QuerySelector("[data-testid=library-restore]"));
        Assert.NotNull(row.QuerySelector("[data-testid=library-purge]"));
    }

    [Fact]
    public void Recycled_private_folders_and_queries_keep_Delete_permanently()
    {
        var folder = _library.AddFolder("Old");
        var q = _library.Add("Gone", "SELECT 1;");
        _library.Deleted.Add(folder.Id);
        _library.Deleted.Add(q.Id);
        var page = Page();
        page.Find("[data-testid=library-node-deleted]").Click();

        page.WaitForAssertion(() => Assert.NotNull(page.Find($"[data-testid=library-deleted-folder-{folder.Id}] [data-testid=library-purge]")));
        Assert.NotNull(page.Find($"{Row(q)} [data-testid=library-purge]"));
    }

    // ── TH13: the header and the empty preview, as History and Snippets have them ──────────────────────

    [Fact]
    public void The_page_header_and_the_empty_preview_use_the_shared_patterns()
    {
        var page = Page();

        Assert.Contains("akml-library-header", page.Find("[data-testid=page-header]").ClassList);
        var empty = page.Find("[data-testid=library-preview-empty]");
        Assert.Contains("akml-empty", empty.ClassList);
        Assert.Equal("No saved query selected", empty.QuerySelector(".akml-empty-title")!.TextContent.Trim());
        Assert.Contains("Select a saved query to see its text here.", empty.TextContent);
    }

    // ── UI test 2026-12-29, LQ-35: a Restore answered after its dialog was closed ───────────────────────

    [Fact]
    public async Task The_late_answer_of_a_Restore_leaves_the_versions_of_another_query_open()
    {
        var orders = _library.Add("Daily orders", "SELECT 1;");
        var stock = _library.Add("Stock", "SELECT 2;");
        var page = Page();
        page.Find($"{Row(orders)} [data-testid=library-versions]").Click();
        var restored = page.FindComponent<LibraryVersionsDialog>().Instance.OnRestored;
        page.Find("[data-testid=library-versions-close]").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=library-versions-dialog]")));
        page.Find($"{Row(stock)} [data-testid=library-versions]").Click();

        await page.InvokeAsync(() => restored.InvokeAsync(new QueryHeaderDto { Id = orders.Id, FolderId = orders.FolderId, Name = "Daily orders", Version = 2 }));

        Assert.Contains("Stock", page.Find("#library-versions-title").TextContent);
        Assert.Contains(_notifications.Sent, n => n.Text.Contains("Restored as version 2 of Daily orders."));
    }
}
