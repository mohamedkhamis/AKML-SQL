using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Library;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// UI test 2026-12-29, the Saved queries page: one press is one action (LQ-3, LQ-34), the focus stays near the row that went
/// (LQ-3, LQ-32, AD-26), folders say what goes with them (LQ-14, LQ-32), the text pane follows the list (LQ-26), Recently deleted
/// can be read (LQ-20), and the page comes back to the folder shown (LQ-24).
/// </summary>
public sealed class SavedQueriesPlaceTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeLibrary _library = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeTeamAdminClient _admin = new();
    private readonly LibraryPlace _place = new();
    private readonly BunitJSModuleInterop _ui;

    private sealed class Downloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    public SavedQueriesPlaceTests()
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
        _ctx.Services.AddSingleton(_place);
        _dialogs.ConfirmAnswer = _ => true;
    }

    public void Dispose() => _ctx.Dispose();

    private NavigationManager Nav => _ctx.Services.GetRequiredService<NavigationManager>();

    private IRenderedComponent<SavedQueries> Page(string address = "/saved-queries")
    {
        Nav.NavigateTo(address);
        var page = _ctx.Render<SavedQueries>();
        page.WaitForElement("[data-testid=library-tree]");
        return page;
    }

    private static string Row(QueryDto q) => $"[data-testid=library-query-{q.Id}]";

    private static MouseEventArgs At(double x, double y) => new() { Detail = 1, ClientX = x, ClientY = y };

    private static readonly MouseEventArgs Enter = new() { Detail = 0 };

    private int Sent(string action) => _library.Sent<LibraryActionRequest>().Count(r => r.Action == action);

    private string? LastFocus => _ui.Invocations["focusIfLost"].LastOrDefault().Arguments?[1] as string;

    private string Said => string.Join("|", _notifications.Sent.Select(n => n.Text));

    private void OpenDeleted(IRenderedComponent<SavedQueries> page) => page.Find("[data-testid=library-node-deleted]").Click();

    private void DeleteShownFolder(IRenderedComponent<SavedQueries> page)
    {
        page.WaitForElement("[data-testid=library-folder-actions]").Click(At(700, 100));
        page.WaitForElement("[data-testid=library-folder-delete]").Click();
    }

    // ── LQ-3, LQ-34: one press, one action ──────────────────────────────────────────────────────────────

    [Fact]
    public void A_double_click_on_Delete_deletes_one_query()
    {
        var first = _library.Add("0", "SELECT 0;");
        var a = _library.Add("A", "SELECT 1;");
        var b = _library.Add("B", "SELECT 2;");
        var page = Page();
        // One elsewhere before: the first of all, on a busy machine, took longer than a double click lasts.
        page.Find($"{Row(first)} [data-testid=library-delete]").Click(At(100, 600));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(first))));

        page.Find($"{Row(a)} [data-testid=library-delete]").Click(At(900, 200));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(a))));
        // UI test 2026-12-29, LQ-3: and the mouse button that goes down there does not put the focus on that bin.
        Assert.Contains(_ui.Invocations["holdSecondPress"], call => call.Arguments[0] is Microsoft.AspNetCore.Components.ElementReference);
        // B has taken A's place: the second click of the double click falls on its bin.
        page.Find($"{Row(b)} [data-testid=library-delete]").Click(At(900, 200));

        Assert.Equal(2, Sent(LibraryActions.Delete));
        Assert.NotNull(page.Find(Row(b)));
    }

    [Fact]
    public void Two_presses_on_two_rows_delete_both()
    {
        var a = _library.Add("A", "SELECT 1;");
        _library.Add("B", "SELECT 2;");
        var c = _library.Add("C", "SELECT 3;");
        var page = Page();

        page.Find($"{Row(a)} [data-testid=library-delete]").Click(At(900, 200));
        page.Find($"{Row(c)} [data-testid=library-delete]").Click(At(900, 300));

        page.WaitForAssertion(() => Assert.Equal(2, Sent(LibraryActions.Delete)));
    }

    [Fact]
    public async Task The_same_spot_deletes_again_after_the_double_click_time()
    {
        var a = _library.Add("A", "SELECT 1;");
        var b = _library.Add("B", "SELECT 2;");
        var page = Page();

        page.Find($"{Row(a)} [data-testid=library-delete]").Click(At(900, 200));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(a))));
        await Task.Delay(SavedQueries.DoublePress + TimeSpan.FromMilliseconds(100));
        page.Find($"{Row(b)} [data-testid=library-delete]").Click(At(900, 200));

        page.WaitForAssertion(() => Assert.Equal(2, Sent(LibraryActions.Delete)));
    }

    [Theory]
    [InlineData("library-delete")]
    [InlineData("library-restore")]
    public void A_second_press_while_the_first_runs_does_nothing_and_the_button_says_it_is_busy(string button)
    {
        var a = _library.Add("A", "SELECT 1;");
        if (button == "library-restore") _library.Deleted.Add(a.Id);
        var page = Page();
        if (button == "library-restore") OpenDeleted(page);
        _library.ActGate = new TaskCompletionSource();

        page.WaitForElement($"{Row(a)} [data-testid={button}]").Click(Enter);
        page.WaitForAssertion(() => Assert.Equal("true", page.Find($"{Row(a)} [data-testid={button}]").GetAttribute("aria-disabled")));
        page.Find($"{Row(a)} [data-testid={button}]").Click(Enter);
        _library.ActGate.SetResult();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(a))));
        Assert.Single(_library.Sent<LibraryActionRequest>());
        Assert.Empty(page.FindAll("[data-testid=library-error]"));   // not "was deleted, or you no longer have access to it"
    }

    [Fact]
    public void A_double_click_on_Restore_restores_one_query()
    {
        var first = _library.Add("0", "SELECT 0;");
        var a = _library.Add("A", "SELECT 1;");
        var b = _library.Add("B", "SELECT 2;");
        _library.Deleted.Add(first.Id);
        _library.Deleted.Add(a.Id);
        _library.Deleted.Add(b.Id);
        var page = Page();
        OpenDeleted(page);
        page.WaitForElement($"{Row(first)} [data-testid=library-restore]").Click(At(100, 600));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(first))));

        page.WaitForElement($"{Row(a)} [data-testid=library-restore]").Click(At(900, 200));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(a))));
        page.Find($"{Row(b)} [data-testid=library-restore]").Click(At(900, 200));

        Assert.Equal(2, Sent(LibraryActions.Restore));
        Assert.NotNull(page.Find(Row(b)));
    }

    [Fact]
    public async Task The_second_click_on_the_dialogs_button_does_not_reach_the_row_under_it()
    {
        var first = _library.Add("0", "SELECT 0;");
        var a = _library.Add("A", "SELECT 1;");
        var b = _library.Add("B", "SELECT 2;");
        _library.Deleted.Add(first.Id);
        _library.Deleted.Add(a.Id);
        _library.Deleted.Add(b.Id);
        var page = Page();
        OpenDeleted(page);
        // One before, as above: the first of all can take longer than a double click lasts.
        page.WaitForElement($"{Row(first)} [data-testid=library-purge]").Click(At(100, 600));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(first))));
        await Task.Delay(SavedQueries.DoublePress + TimeSpan.FromMilliseconds(100));

        page.WaitForElement($"{Row(a)} [data-testid=library-purge]").Click(At(900, 200));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(a))));
        page.Find($"{Row(b)} [data-testid=library-restore]").Click(At(700, 450));

        Assert.Equal(0, Sent(LibraryActions.Restore));
        Assert.Contains("Deleted A permanently.", Said);
    }

    // ── LQ-3, AD-26: the focus ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public void After_a_deletion_the_focus_goes_to_the_next_name_then_the_one_before_then_the_folder()
    {
        var a = _library.Add("A", "SELECT 1;");
        var b = _library.Add("B", "SELECT 2;");
        var c = _library.Add("C", "SELECT 3;");
        var page = Page();

        page.Find($"{Row(b)} [data-testid=library-delete]").Click(At(900, 200));
        page.WaitForAssertion(() => Assert.Equal("#akml-library-row-" + c.Id, LastFocus));
        Assert.NotNull(page.Find("#akml-library-row-" + c.Id));

        page.Find($"{Row(c)} [data-testid=library-delete]").Click(At(900, 300));
        page.WaitForAssertion(() => Assert.Equal("#akml-library-row-" + a.Id, LastFocus));

        page.Find($"{Row(a)} [data-testid=library-delete]").Click(At(900, 100));
        page.WaitForAssertion(() => Assert.Equal(".akml-library-node[aria-current]", LastFocus));
        Assert.NotNull(page.Find(".akml-library-node[aria-current]"));
    }

    [Fact]
    public void After_restoring_the_last_row_the_focus_goes_to_the_row_before_and_then_to_the_place()
    {
        var folder = _library.AddFolder("Old");
        var a = _library.Add("A", "SELECT 1;");
        _library.Deleted.Add(folder.Id);
        _library.Deleted.Add(a.Id);
        var page = Page();
        OpenDeleted(page);

        page.WaitForElement($"{Row(a)} [data-testid=library-restore]").Click(Enter);
        page.WaitForAssertion(() => Assert.Equal("#akml-library-row-" + folder.Id, LastFocus));
        Assert.Equal("-1", page.Find("#akml-library-row-" + folder.Id).GetAttribute("tabindex"));

        page.Find($"[data-testid=library-deleted-folder-{folder.Id}] [data-testid=library-restore]").Click(Enter);
        page.WaitForAssertion(() => Assert.Equal(".akml-library-node[aria-current]", LastFocus));
    }

    // ── LQ-14: what goes with a folder ──────────────────────────────────────────────────────────────────

    private string[] PurgeDialogFor(int? queries, int? subfolders, int? earlier, string kind = FolderKinds.Private)
    {
        var folder = _library.AddFolder("Old");
        folder.Kind = kind;
        folder.QueryCount = queries;
        folder.SubfolderCount = subfolders;
        folder.DeletedEarlierCount = earlier;
        _library.Deleted.Add(folder.Id);
        var page = Page();
        OpenDeleted(page);
        _dialogs.ConfirmAnswer = _ => false;
        page.WaitForElement("[data-testid=library-purge]").Click(At(900, 200));
        return _dialogs.Confirms.Single().Details.ToArray();
    }

    [Theory]
    [InlineData(2, 0, 1, "2 queries are deleted with it, with all versions.|That includes 1 query deleted earlier, before the folder was.|It cannot be restored afterwards.")]
    [InlineData(1, 0, 0, "1 query is deleted with it, with all versions.|It cannot be restored afterwards.")]
    [InlineData(5, 2, 0, "5 queries and 2 subfolders are deleted with it, with all versions.|It cannot be restored afterwards.")]
    [InlineData(0, 1, 0, "1 subfolder is deleted with it.|It cannot be restored afterwards.")]
    [InlineData(0, 0, 0, "The folder is empty.|It cannot be restored afterwards.")]
    [InlineData(null, null, null, "Its subfolders and every query in it are deleted too, with all versions, also queries that were deleted from it earlier.|It cannot be restored afterwards.")]
    public void Delete_permanently_says_what_goes_with_the_folder(int? queries, int? subfolders, int? earlier, string expected) =>
        Assert.Equal(expected, string.Join("|", PurgeDialogFor(queries, subfolders, earlier)));

    // ── LQ-32: deleting and moving a folder ─────────────────────────────────────────────────────────────

    [Fact]
    public void Deleting_a_folder_counts_its_queries_says_so_and_shows_the_folder_above()
    {
        var sales = _library.AddFolder("Sales");
        var monthly = _library.AddFolder("Monthly", sales.Id);
        var deep = _library.AddFolder("2026", monthly.Id);
        _library.Add("One", "SELECT 1;", monthly.Id);
        _library.Add("Two", "SELECT 2;", deep.Id);
        var page = Page();
        page.Find($"[data-testid=library-folder-{monthly.Id}]").Click();

        DeleteShownFolder(page);

        page.WaitForAssertion(() => Assert.Contains("Moved Monthly to Recently deleted.", Said));
        Assert.Equal("2 queries go with it.", _dialogs.Confirms.Single().Details[0]);
        page.WaitForAssertion(() => Assert.Equal("Sales", page.Find("[data-testid=library-list-title]").TextContent));
        page.WaitForAssertion(() => Assert.Equal(".akml-library-node[aria-current]", LastFocus));
    }

    [Fact]
    public void An_editor_is_told_that_everyone_loses_the_shared_folder()
    {
        _team.As("ben", TeamPermissions.RunRead);
        _library.Folders.Add(new FolderDto { Id = "s1", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = FolderAccessLevels.Edit });
        _library.Folders.Add(new FolderDto { Id = "s2", ParentId = "s1", Name = "Old", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = FolderAccessLevels.Edit });
        var page = Page();
        page.Find("[data-testid=library-folder-s2]").Click();
        DeleteShownFolder(page);
        page.WaitForAssertion(() => Assert.Equal("Team reports", page.Find("[data-testid=library-list-title]").TextContent));
        DeleteShownFolder(page);
        page.WaitForAssertion(() => Assert.Equal("Shared folders", page.Find("[data-testid=library-list-title]").TextContent));

        Assert.Contains(_dialogs.Confirms[0].Details, d => d.Contains("part of the shared folder Team reports") && d.Contains("not only you"));
        Assert.Contains(_dialogs.Confirms[1].Details, d => d.Contains("Everyone who has access loses it") && d.Contains("not only you"));
    }

    [Fact]
    public void Deleting_a_folder_shows_that_it_runs_does_it_once_and_the_folder_goes_with_the_answer()
    {
        var sales = _library.AddFolder("Sales");
        var q = _library.Add("One", "SELECT 1;", sales.Id);
        var page = Page();
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        page.Find($"{Row(q)} [data-testid=library-select]").Click();
        page.WaitForElement("[data-testid=library-preview]");
        var answer = _library.ActGate = new TaskCompletionSource();
        DeleteShownFolder(page);

        page.WaitForAssertion(() => Assert.Equal("true", page.Find("[data-testid=library-folder-actions]").GetAttribute("aria-disabled")));
        Assert.Equal("Deleting…", page.Find("[data-testid=library-folder-busy]").TextContent);
        page.Find("[data-testid=library-folder-actions]").Click(At(700, 100));
        Assert.Empty(page.FindAll("[data-testid=library-menu]"));

        // The answer is there, the list is not read again yet.
        var list = new TaskCompletionSource();
        _library.Hold = r => r.Action == LibraryReadActions.Tree ? list.Task : null;
        answer.SetResult();
        page.WaitForAssertion(() => Assert.Contains("Moved Sales to Recently deleted.", Said));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll($"[data-testid=library-folder-{sales.Id}]")));
        Assert.Equal("My queries", page.Find("[data-testid=library-list-title]").TextContent);
        Assert.Empty(page.FindAll("[data-testid=library-preview]"));
        Assert.Empty(page.FindAll("[data-testid=library-folder-busy]"));
        Assert.EndsWith("/saved-queries", Nav.Uri);
        list.SetResult();
        page.WaitForAssertion(() => Assert.Equal(".akml-library-node[aria-current]", LastFocus));
        Assert.Equal(1, Sent(LibraryActions.DeleteFolder));
        Assert.Empty(page.FindAll("[data-testid=library-error]"));
    }

    [Theory]
    [InlineData("library-duplicate", LibraryActions.Duplicate)]
    [InlineData("library-rename", LibraryActions.Rename)]
    public void A_menu_command_that_runs_cannot_be_chosen_again(string command, string action)
    {
        var a = _library.Add("A", "SELECT 1;");
        _dialogs.PromptAnswer = _ => "B";
        var page = Page();
        var answer = _library.ActGate = new TaskCompletionSource();
        page.Find($"{Row(a)} [data-testid=library-more]").Click(At(900, 200));
        page.WaitForElement($"[data-testid={command}]").Click();

        page.WaitForAssertion(() => Assert.Equal("true", page.Find($"{Row(a)} [data-testid=library-more]").GetAttribute("aria-disabled")));
        page.Find($"{Row(a)} [data-testid=library-more]").Click(At(900, 200));
        Assert.Empty(page.FindAll("[data-testid=library-menu]"));
        page.Find($"{Row(a)} [data-testid=library-versions]").Click();
        Assert.Empty(page.FindAll("[data-testid=library-versions-dialog]"));

        answer.SetResult();
        page.WaitForAssertion(() => Assert.Null(page.Find($"{Row(a)} [data-testid=library-more]").GetAttribute("aria-disabled")));
        Assert.Equal(1, Sent(action));
    }

    [Fact]
    public void Moving_a_folder_says_where_it_went()
    {
        var sales = _library.AddFolder("Sales");
        var old = _library.AddFolder("Old");
        var page = Page();
        page.Find($"[data-testid=library-folder-{old.Id}]").Click();
        page.WaitForElement("[data-testid=library-folder-actions]").Click(At(700, 100));
        page.WaitForElement("[data-testid=library-folder-move]").Click();
        page.WaitForElement($"[data-testid=library-folder-move-to-{sales.Id}]").Click();

        page.WaitForAssertion(() => Assert.Contains("Moved Old to My queries / Sales.", Said));
    }

    // ── LQ-26: the text pane follows the list ───────────────────────────────────────────────────────────

    [Fact]
    public void The_text_pane_takes_the_new_name_without_reading_the_text_again()
    {
        var q = _library.Add("Zebra", "SELECT 1;");
        _library.Add("Mouse", "SELECT 2;");
        // As the engine does: each answer is a new object.
        _library.ReadAnswer = r => r.Action == LibraryReadActions.Get
            ? new LibraryResponse { Ok = true, Query = new QueryDto { Id = q.Id, FolderId = q.FolderId, Name = q.Name, SqlText = q.SqlText, Version = q.Version, ModifiedUtc = q.ModifiedUtc } }
            : null;
        var page = Page();
        page.Find($"{Row(q)} [data-testid=library-select]").Click();
        page.WaitForElement("[data-testid=library-preview]");
        _dialogs.PromptAnswer = _ => "Ant";

        page.Find($"{Row(q)} [data-testid=library-more]").Click(At(900, 200));
        page.WaitForElement("[data-testid=library-rename]").Click();

        page.WaitForAssertion(() => Assert.Equal("Ant", page.Find("[data-testid=library-preview-name]").TextContent));
        Assert.Equal("SELECT 1;", page.Find("[data-testid=library-preview]").TextContent);
        Assert.Equal(1, _library.Sent<LibraryRequest>().Count(r => r.Action == LibraryReadActions.Get));
        page.WaitForAssertion(() => Assert.Equal("#akml-library-row-" + q.Id, LastFocus));
    }

    [Fact]
    public void A_renamed_query_that_leaves_the_search_hands_the_focus_to_the_next_match_and_then_to_the_box()
    {
        var one = _library.Add("stock one", "SELECT 1;");
        var two = _library.Add("stock two", "SELECT 2;");
        _dialogs.PromptAnswer = _ => "other";
        var page = Page();
        page.Find("[data-testid=library-search]").Input("stock");
        page.WaitForAssertion(() => Assert.Equal("2 matches", page.Find("[data-testid=library-search-status]").TextContent.Trim()), TimeSpan.FromSeconds(3));

        Rename(one);
        page.WaitForAssertion(() => Assert.Equal("#akml-library-row-" + two.Id, LastFocus));
        Rename(two);
        page.WaitForAssertion(() => Assert.Equal("#akml-library-search", LastFocus));

        void Rename(QueryDto q)
        {
            page.Find($"{Row(q)} [data-testid=library-more]").Click(At(900, 200));
            page.WaitForElement("[data-testid=library-rename]").Click();
            page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(q))));
        }
    }

    [Theory]
    [InlineData("library-node-deleted")]
    [InlineData("library-node-shared")]
    [InlineData("library-folder-f2")]
    public void Another_place_empties_the_text_pane(string node)
    {
        var q = _library.Add("Zebra", "SELECT 1;");
        _library.AddFolder("Sales");   // f2
        var page = Page();
        page.Find($"{Row(q)} [data-testid=library-select]").Click();
        page.WaitForElement("[data-testid=library-preview]");

        page.Find($"[data-testid={node}]").Click();

        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=library-preview-empty]")));
    }

    [Fact]
    public void Refresh_reads_a_newer_text()
    {
        var text = "SELECT 1;";
        var q = _library.Add("Zebra", text);
        _library.ReadAnswer = r => r.Action == LibraryReadActions.Get
            ? new LibraryResponse { Ok = true, Query = new QueryDto { Id = q.Id, FolderId = q.FolderId, Name = q.Name, SqlText = text, Version = q.Version } }
            : null;
        var page = Page();
        page.Find($"{Row(q)} [data-testid=library-select]").Click();
        page.WaitForElement("[data-testid=library-preview]");
        text = "SELECT 2;";
        q.Version = 2;

        page.Find("[data-testid=library-refresh]").Click();

        page.WaitForAssertion(() => Assert.Equal("SELECT 2;", page.Find("[data-testid=library-preview]").TextContent));
    }

    // ── LQ-20: Recently deleted ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_deleted_query_says_when_and_from_where_and_shows_its_text()
    {
        var at = new DateTimeOffset(2026, 12, 20, 9, 30, 0, TimeSpan.Zero);
        var sales = _library.AddFolder("Sales");
        var q = _library.Add("Gone", "SELECT 7;", sales.Id);
        _library.Deleted.Add(q.Id);
        _library.DeletedAt = at;
        var page = Page();
        OpenDeleted(page);

        page.WaitForAssertion(() => Assert.Contains($"Deleted {LocalTime.Stamp(at)} from My queries / Sales · Version 1", page.Find(Row(q)).TextContent));
        page.Find($"{Row(q)} [data-testid=library-select]").Click();

        page.WaitForAssertion(() => Assert.Equal("SELECT 7;", page.Find("[data-testid=library-preview]").TextContent));
        Assert.Contains(_library.Sent<LibraryRequest>(), r => r.Action == LibraryReadActions.GetDeleted && r.QueryId == q.Id);
        page.Find($"{Row(q)} [data-testid=library-restore]").Click(At(900, 200));
        page.WaitForAssertion(() => Assert.Contains("Restored Gone to My queries / Sales.", Said));
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=library-preview-empty]")));
    }

    [Fact]
    public void An_older_engine_that_cannot_show_a_deleted_text_is_said_plainly()
    {
        var q = _library.Add("Gone", "SELECT 7;");
        _library.Deleted.Add(q.Id);
        _library.DeletedAt = null;
        var page = Page();
        OpenDeleted(page);

        page.WaitForElement($"{Row(q)} [data-testid=library-select]").Click();

        page.WaitForAssertion(() => Assert.Contains("Restore the query to read it.", page.Find("[data-testid=library-error]").TextContent));
        Assert.DoesNotContain(_library.Sent<LibraryRequest>(), r => r.Action == LibraryReadActions.GetDeleted);
    }

    [Fact]
    public void A_folder_restored_under_another_name_says_which()
    {
        var old = _library.AddFolder("Old");
        _library.Deleted.Add(old.Id);
        _library.ActAnswer = r => new LibraryActionResponse { Ok = true, Folder = new FolderDto { Id = old.Id, ParentId = FakeLibrary.RootId, Name = "Old (2)" } };
        var page = Page();
        OpenDeleted(page);

        page.WaitForElement("[data-testid=library-restore]").Click(At(900, 200));

        page.WaitForAssertion(() => Assert.Contains("Restored Old to My queries as Old (2), because that name is taken now.", Said));
    }

    [Fact]
    public void Recently_deleted_that_could_not_be_read_does_not_say_that_nothing_was_deleted()
    {
        _library.ReadAnswer = r => r.Action == LibraryReadActions.Deleted ? new LibraryResponse { Ok = false, Message = "The AKML server did not answer in time." } : null;
        var page = Page();

        OpenDeleted(page);

        page.WaitForAssertion(() => Assert.Contains("did not answer", page.Find("[data-testid=library-error]").TextContent));
        Assert.Empty(page.FindAll("[data-testid=library-empty]"));
        Assert.Empty(page.FindAll("[data-testid=library-loading]"));
    }

    // ── LQ-24: the place ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_folder_shown_is_in_the_address_and_comes_back_from_it_and_from_the_menu()
    {
        var sales = _library.AddFolder("Sales");
        var page = Page();
        Assert.EndsWith("/saved-queries", Nav.Uri);

        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        Assert.EndsWith($"/saved-queries?folder={sales.Id}", Nav.Uri);
        page.Find("[data-testid=library-node-deleted]").Click();
        Assert.EndsWith("/saved-queries?folder=deleted", Nav.Uri);
        page.Find("[data-testid=library-node-shared]").Click();
        Assert.EndsWith("/saved-queries?folder=shared", Nav.Uri);
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        await _ctx.DisposeComponentsAsync();

        // The menu's link names no folder.
        page = Page();
        page.WaitForAssertion(() => Assert.Equal("Sales", page.Find("[data-testid=library-list-title]").TextContent));
        Assert.EndsWith($"/saved-queries?folder={sales.Id}", Nav.Uri);
        page.Find($"[data-testid=library-folder-{FakeLibrary.RootId}]").Click();
        Assert.EndsWith("/saved-queries", Nav.Uri);
        await _ctx.DisposeComponentsAsync();

        page = Page("/saved-queries?folder=deleted");
        page.WaitForAssertion(() => Assert.Equal("Recently deleted", page.Find("[data-testid=library-list-title]").TextContent));
    }

    /// <summary>UI test 2026-12-29, CB-4: the folder came back and the words in the search box did not.</summary>
    [Fact]
    public async Task The_words_in_the_search_box_come_back_with_the_folder()
    {
        var sales = _library.AddFolder("Sales");
        var other = _library.AddFolder("Other");
        _library.Add("Daily stock", "SELECT 1;");
        var page = Page();
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        page.Find("[data-testid=library-search]").Input("stock");
        page.WaitForAssertion(() => Assert.Equal("1 match", page.Find("[data-testid=library-search-status]").TextContent.Trim()), TimeSpan.FromSeconds(3));
        await _ctx.DisposeComponentsAsync();

        // The menu's link, and Back, whose address names the folder.
        var script = _ctx.JSInterop.SetupModule(ListScript);
        script.Setup<bool>("wordsWereHere").SetResult(true);
        foreach (var address in new[] { "/saved-queries", $"/saved-queries?folder={sales.Id}" })
        {
            page = Page(address);
            page.WaitForAssertion(() => Assert.NotEmpty(script.Invocations["keepWordsHere"]));   // Back comes here again later
            page.WaitForAssertion(() => Assert.Equal("1 match", page.Find("[data-testid=library-search-status]").TextContent.Trim()), TimeSpan.FromSeconds(3));
            Assert.Equal("stock", page.Find("[data-testid=library-search]").GetAttribute("value"));
            Assert.EndsWith($"/saved-queries?folder={sales.Id}", Nav.Uri);
            await _ctx.DisposeComponentsAsync();
        }

        // A link to another folder shows that folder.
        page = Page($"/saved-queries?folder={other.Id}");
        page.WaitForAssertion(() => Assert.Equal("Other", page.Find("[data-testid=library-list-title]").TextContent));
        Assert.Equal(string.Empty, page.Find("[data-testid=library-search]").GetAttribute("value"));
        await _ctx.DisposeComponentsAsync();
        page = Page();
        Assert.Equal(string.Empty, page.Find("[data-testid=library-search]").GetAttribute("value"));
    }

    /// <summary>Review of CB-4: "Open in Saved queries" of Administration, on the folder shown last, showed the old search in its place.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_link_to_the_folder_shown_last_shows_the_folder_and_not_the_old_search(bool review)
    {
        _team.As("owner", TeamPermissions.ActivityReview);
        var sales = _library.AddFolder("Sales");
        var address = review ? "/saved-queries?review=id-ana" : $"/saved-queries?folder={sales.Id}";
        var page = Page(address);
        page.Find("[data-testid=library-search]").Input("zzz");
        page.WaitForAssertion(() => Assert.Equal("Search results", page.Find("[data-testid=library-list-title]").TextContent));
        await _ctx.DisposeComponentsAsync();

        page = Page(address);

        Assert.Equal(string.Empty, page.Find("[data-testid=library-search]").GetAttribute("value"));
        if (!review) page.WaitForAssertion(() => Assert.Equal("Sales", page.Find("[data-testid=library-list-title]").TextContent));
    }

    [Fact]
    public async Task An_emptied_search_box_and_the_words_of_another_person_do_not_come_back()
    {
        _library.Add("Daily stock", "SELECT 1;");
        var page = Page();
        page.Find("[data-testid=library-search]").Input("stock");
        await _ctx.DisposeComponentsAsync();
        _team.As("somebody-else");
        page = Page();
        Assert.Equal(string.Empty, page.Find("[data-testid=library-search]").GetAttribute("value"));

        page.Find("[data-testid=library-search]").Input("stock");
        page.Find("[data-testid=library-search]").Input(string.Empty);
        await _ctx.DisposeComponentsAsync();
        page = Page();
        Assert.Equal(string.Empty, page.Find("[data-testid=library-search]").GetAttribute("value"));
    }

    /// <summary>UI test 2026-12-29, CB-4: one query was read as "1 queries".</summary>
    [Fact]
    public void The_count_of_a_folder_is_read_in_the_right_number()
    {
        var one = _library.AddFolder("One");
        var two = _library.AddFolder("Two");
        _library.Add("A", "SELECT 1;", one.Id);
        _library.Add("B", "SELECT 2;", two.Id);
        _library.Add("C", "SELECT 3;", two.Id);
        var page = Page();

        string? Read(FolderDto f) => page.Find($"[data-testid=library-folder-{f.Id}] .akml-library-node-count").GetAttribute("aria-label");
        Assert.Equal("1 query", Read(one));
        Assert.Equal("2 queries", Read(two));
    }

    [Fact]
    public async Task The_place_of_one_account_is_not_the_next_ones()
    {
        var sales = _library.AddFolder("Sales");
        _team.As("ana", TeamPermissions.RunRead);
        var page = Page();
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        await _ctx.DisposeComponentsAsync();
        _team.As("ben", TeamPermissions.RunRead);

        page = Page();

        page.WaitForAssertion(() => Assert.Equal("My queries", page.Find("[data-testid=library-list-title]").TextContent));
    }

    // Signing out and in load the page again, with the address of the person before.

    private const string ListScript = "./js/akml-library-list.js";

    private BunitJSModuleInterop AddressIsOf(string? user)
    {
        var module = _ctx.JSInterop.SetupModule(ListScript);
        module.Setup<string?>("addressOwner", _ => true).SetResult(user);
        return module;
    }

    [Fact]
    public void The_next_person_in_the_window_is_not_told_about_the_folder_of_the_one_before()
    {
        AddressIsOf("id-ana");
        _team.As("ben", TeamPermissions.RunRead);

        var page = Page("/saved-queries?folder=anas-folder");

        page.WaitForAssertion(() => Assert.EndsWith("/saved-queries", Nav.Uri));
        Assert.Equal("My queries", page.Find("[data-testid=library-list-title]").TextContent);
        Assert.Empty(page.FindAll("[data-testid=library-error]"));
        // Only for that address: a link followed from here says when its folder is gone.
        page.InvokeAsync(() => Nav.NavigateTo("/saved-queries?folder=gone"));
        page.WaitForAssertion(() => Assert.Equal(SavedQueries.FolderGone, page.Find("[data-testid=library-error]").TextContent));
    }

    [Theory]
    [InlineData("id-ana")]
    [InlineData("id-ben")]
    [InlineData(null)]
    public void An_address_opens_a_folder_the_person_can_open_whoever_was_there(string? before)
    {
        AddressIsOf(before);
        _team.As("ben", TeamPermissions.RunRead);
        var sales = _library.AddFolder("Sales");

        var page = Page($"/saved-queries?folder={sales.Id}");

        page.WaitForAssertion(() => Assert.Equal("Sales", page.Find("[data-testid=library-list-title]").TextContent));
    }

    [Fact]
    public void The_same_person_is_told_that_the_folder_is_gone()
    {
        AddressIsOf("id-ben");
        _team.As("ben", TeamPermissions.RunRead);

        var page = Page("/saved-queries?folder=gone");

        page.WaitForAssertion(() => Assert.Equal(SavedQueries.FolderGone, page.Find("[data-testid=library-error]").TextContent));
    }

    [Fact]
    public void The_next_administrator_in_the_window_does_not_take_over_a_review()
    {
        AddressIsOf("id-owner");
        _team.As("admin2", TeamPermissions.ActivityReview);
        _admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "ana", Username = "ana", DisplayName = "Ana" } };
        _library.Reviewed["ana"] = new List<QueryDto>();

        var page = Page("/saved-queries?review=ana&folder=deleted");

        page.WaitForAssertion(() => Assert.EndsWith("/saved-queries", Nav.Uri));
        page.WaitForAssertion(() => Assert.Equal("My queries", page.Find("[data-testid=library-list-title]").TextContent));
        Assert.Empty(page.FindAll("[data-testid=library-review-banner]"));
        Assert.DoesNotContain(_library.Sent<LibraryRequest>(), r => r.ForUserId != null);
    }

    [Fact]
    public void The_page_notes_whose_address_it_is()
    {
        var module = AddressIsOf(null);
        _team.As("ana", TeamPermissions.RunRead);
        var sales = _library.AddFolder("Sales");
        var page = Page();

        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(module.Invocations["ownAddress"]));
        var noted = module.Invocations["ownAddress"].Last().Arguments;
        Assert.Equal("id-ana", noted[0]);
        // The words that are looked up when the page starts at that address.
        var next = Page($"/saved-queries?folder={sales.Id}");
        next.WaitForAssertion(() => Assert.Equal(noted[1], module.Invocations["addressOwner"].Last().Arguments[0]));
    }

    [Fact]
    public async Task While_the_list_is_read_the_title_is_the_folder_on_its_way_and_never_My_queries()
    {
        var sales = _library.AddFolder("Sales");
        var page = Page();
        page.Find($"[data-testid=library-folder-{sales.Id}]").Click();
        await _ctx.DisposeComponentsAsync();
        _library.Gate = new TaskCompletionSource();

        page = Page();   // the menu's link

        Assert.Equal("Sales", page.Find("[data-testid=library-list-title]").TextContent);
        await _ctx.DisposeComponentsAsync();
        page = Page("/saved-queries?folder=of-a-link");   // its name is not known yet
        Assert.NotNull(page.Find("[data-testid=library-loading]"));
        Assert.Equal("Folder", page.Find("[data-testid=library-list-title]").TextContent);
        await _ctx.DisposeComponentsAsync();
        page = Page("/saved-queries?folder=shared");
        Assert.Equal("Shared folders", page.Find("[data-testid=library-list-title]").TextContent);
    }

    [Fact]
    public void Nothing_can_be_put_in_a_folder_before_the_list_was_read()
    {
        var sales = _library.AddFolder("Sales");
        var list = _library.Gate = new TaskCompletionSource();

        var page = Page($"/saved-queries?folder={sales.Id}");

        foreach (var id in new[] { "library-new-folder", "library-import" })
            Assert.Equal("true", page.Find($"[data-testid={id}]").GetAttribute("aria-disabled"));
        list.SetResult();
        page.WaitForAssertion(() => Assert.False(page.Find("[data-testid=library-import]").HasAttribute("aria-disabled")));
        Assert.False(page.Find("[data-testid=library-new-folder]").HasAttribute("aria-disabled"));
        Assert.Equal("Import .sql files into My queries / Sales", page.Find("[data-testid=library-import]").GetAttribute("title"));
    }

    [Fact]
    public void A_folder_that_is_gone_is_said_and_My_queries_shown()
    {
        var page = Page("/saved-queries?folder=nothere");

        page.WaitForAssertion(() => Assert.Equal(SavedQueries.FolderGone, page.Find("[data-testid=library-error]").TextContent));
        Assert.Equal("My queries", page.Find("[data-testid=library-list-title]").TextContent);
        Assert.EndsWith("/saved-queries", Nav.Uri);
    }

    [Fact]
    public void Leaving_a_review_leaves_its_address_too()
    {
        _team.As("owner", TeamPermissions.ActivityReview);
        _admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "ana", Username = "ana", DisplayName = "Ana" } };
        _library.Reviewed["ana"] = new List<QueryDto>();
        var page = Page("/saved-queries?review=ana");
        page.WaitForElement("[data-testid=library-review-leave]").Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=library-review-banner]")));
        Assert.EndsWith("/saved-queries", Nav.Uri);
        page.WaitForElement("[data-testid=library-review-user]").Change("ana");
        page.WaitForAssertion(() => Assert.EndsWith("/saved-queries?review=ana", Nav.Uri));
    }

    [Fact]
    public void Refresh_keeps_the_rows_on_screen_while_it_reads()
    {
        var q = _library.Add("A", "SELECT 1;");
        var page = Page();
        _library.Gate = new TaskCompletionSource();

        page.Find("[data-testid=library-refresh]").Click();

        page.WaitForAssertion(() => Assert.Equal("true", page.Find("[data-testid=library-refresh]").GetAttribute("aria-disabled")));
        Assert.NotNull(page.Find(Row(q)));
        Assert.Empty(page.FindAll("[data-testid=library-loading]"));
        _library.Gate.SetResult();
        page.WaitForAssertion(() => Assert.Null(page.Find("[data-testid=library-refresh]").GetAttribute("aria-disabled")));
    }

    [Fact]
    public async Task A_failed_refresh_keeps_the_list_and_never_says_there_are_no_queries()
    {
        var q = _library.Add("A", "SELECT 1;");
        var page = Page();
        _library.ReadAnswer = _ => new LibraryResponse { Ok = false, Message = "The AKML server did not answer in time." };

        page.Find("[data-testid=library-refresh]").Click();

        page.WaitForAssertion(() => Assert.Contains("did not answer", page.Find("[data-testid=library-error]").TextContent));
        Assert.NotNull(page.Find(Row(q)));
        await _ctx.DisposeComponentsAsync();
        page = Page();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=library-error]")));
        Assert.Empty(page.FindAll("[data-testid=library-empty]"));
    }
}
