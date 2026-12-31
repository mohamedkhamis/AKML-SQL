using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Settings;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using HistoryPage = AkmlSql.Web.Pages.History;

namespace AkmlSql.Web.Tests.History;

/// <summary>
/// Spec 041 (T185, research R59, SC-012) — SQL History renames, deletes and removes older entries through the in-app
/// dialog, never the browser's prompt or confirm; declining changes nothing.
/// </summary>
public sealed class HistoryDialogTests : BunitContext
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

    private sealed class FakeHistory : IHistoryService
    {
        public List<HistoryEntryDto> Entries { get; } = new()
        {
            new HistoryEntryDto { Id = 1, SqlText = "SELECT 1", TabTitle = "orders-audit", Server = "srv", Database = "db", ExecutedAt = "2026-10-09T10:00:00Z" },
            new HistoryEntryDto { Id = 2, SqlText = "SELECT 2", TabTitle = "older", Server = "srv", Database = "db", ExecutedAt = "2026-10-08T10:00:00Z" },
        };
        public List<string> Calls { get; } = new();

        public bool IsAvailable { get; set; } = true;

        public Task<HistorySearchResponse> SearchAsync(HistorySearchRequest request, CancellationToken ct) =>
            Task.FromResult(new HistorySearchResponse { Success = true, Entries = Entries.ToArray(), TotalCount = Entries.Count });

        public Task RecordAsync(HistoryRecordRequest request, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> ToggleFavoriteAsync(long id, CancellationToken ct) => Task.FromResult(true);

        public Task<bool> RenameAsync(long id, string newName, CancellationToken ct)
        {
            Calls.Add($"rename {id} {newName}");
            return Task.FromResult(true);
        }

        public Func<(int, int)?> Goes { get; set; } = () => (1, 1);
        public Task<(int, int)?>? Counting { get; set; }
        public bool DeleteFails { get; set; }
        public string? Whole { get; set; }

        public Task<(int Runs, int Versions)?> CountDeletionAsync(long[] ids, CancellationToken ct) => Counting ?? Task.FromResult(Goes());

        public Task<int> DeleteAsync(long[] ids, CancellationToken ct)
        {
            if (DeleteFails) return Task.FromResult(0);
            Calls.Add($"delete {string.Join(",", ids)}");
            Entries.RemoveAll(e => ids.Contains(e.Id));
            return Task.FromResult(ids.Length);
        }

        public Task<int> RemoveOlderThanAsync(long anchorId, bool keepFavorites, CancellationToken ct)
        {
            Calls.Add($"remove-older {anchorId} {keepFavorites}");
            return Task.FromResult(1);
        }

        public Task<string?> GetFullSqlAsync(long id, CancellationToken ct) => Task.FromResult<string?>(Whole != null && id == 1 ? Whole : Entries.First(e => e.Id == id).SqlText);
        public Task<HistoryVersionDto[]> GetVersionsAsync(long id, CancellationToken ct) => Task.FromResult(Array.Empty<HistoryVersionDto>());
        public Task<(string left, string right)?> GetDiffAsync(long a, long b, CancellationToken ct) => Task.FromResult<(string, string)?>(("SELECT 1", "SELECT 2"));
    }

    private readonly FakeHistory _history = new();
    private readonly FakeDialogService _dialogs = new() { ConfirmAnswer = _ => false, PromptAnswer = _ => null };
    private readonly FakeNotificationService _notes = new();

    public HistoryDialogTests()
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
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<INotificationService>(_notes);
        Services.AddSingleton<IFileDownloader>(new NoDownloads());
        Services.AddSingleton<IQueryTabs, QueryTabs>();   // spec 043: History opens queries in tabs
    }

    private IRenderedComponent<HistoryPage> OpenFirstEntry()
    {
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]").Click();
        page.WaitForElement("[data-testid=history-rename]");
        return page;
    }

    private void NoBrowserPopUp() =>
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier is "confirm" or "prompt" or "alert");

    [Fact]
    public void Rename_asks_for_the_name_in_the_app()
    {
        var page = OpenFirstEntry();
        _dialogs.PromptAnswer = _ => "  nightly report ";

        page.Find("[data-testid=history-rename]").Click();

        var prompt = Assert.Single(_dialogs.Prompts);
        Assert.Equal("Rename history entry", prompt.Title);
        Assert.Equal("Name", prompt.Label);
        Assert.Equal("orders-audit", prompt.InitialValue);
        Assert.Equal("Rename", prompt.ConfirmLabel);
        page.WaitForAssertion(() => Assert.Contains("rename 1 nightly report", _history.Calls));
        NoBrowserPopUp();
    }

    // UI test 2026-12-29, HS-3: the numbers are the engine's, of what goes now, not the row's (the runs that match the search).
    [Theory]
    [InlineData(1, 1, "Its 1 run is deleted.")]
    [InlineData(3, 1, "All its 3 runs are deleted.")]
    [InlineData(3, 2, "All its 3 runs and 2 versions are deleted.")]
    [InlineData(1, 2, "Its 1 run and 2 versions are deleted.")]
    [InlineData(-1, 0, "All its runs and versions are deleted.")]   // an engine that cannot say it
    public void The_question_before_a_deletion_names_all_that_goes(int runs, int versions, string goes)
    {
        _history.Goes = () => runs < 0 ? null : (runs, versions);
        _history.Entries[0].ExecutionCount = 7;
        _history.Entries[0].VersionCount = 7;
        var page = OpenFirstEntry();

        page.Find("[data-testid=history-delete]").Click();

        Assert.Equal($"Delete “orders-audit” from History? {goes} This cannot be undone.", Assert.Single(_dialogs.Confirms).Message);
    }

    [Fact]
    public async Task Delete_pressed_twice_asks_once()
    {
        var answer = new TaskCompletionSource<(int, int)?>();
        _history.Counting = answer.Task;
        var page = OpenFirstEntry();

        page.Find("[data-testid=history-delete]").Click();
        Assert.Equal("true", page.Find("[data-testid=history-delete]").GetAttribute("aria-disabled"));
        page.Find("[data-testid=history-delete]").Click();
        await page.InvokeAsync(() => answer.SetResult((2, 1)));

        Assert.Single(_dialogs.Confirms);
        page.WaitForAssertion(() => Assert.False(page.Find("[data-testid=history-delete]").HasAttribute("aria-disabled")));
    }

    [Fact]
    public async Task An_entry_left_before_its_question_came_is_not_asked_about()
    {
        var answer = new TaskCompletionSource<(int, int)?>();
        _history.Counting = answer.Task;
        var page = OpenFirstEntry();

        page.Find("[data-testid=history-delete]").Click();
        page.FindAll("[data-testid=history-row]")[1].Click();
        await page.InvokeAsync(() => answer.SetResult((2, 1)));

        Assert.Empty(_dialogs.Confirms);
        Assert.Empty(_history.Calls);
    }

    [Fact]
    public void An_entry_deleted_elsewhere_is_said_and_leaves_the_list()
    {
        var page = OpenFirstEntry();
        _history.Goes = () => (0, 0);
        _history.Entries.RemoveAt(0);

        page.Find("[data-testid=history-delete]").Click();

        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-testid=history-row]")));
        Assert.Contains(_notes.Sent, n => n.Text == "This entry is no longer in History.");
        Assert.Empty(_dialogs.Confirms);
        Assert.Empty(_history.Calls);
    }

    [Fact]
    public void A_deletion_that_failed_is_said_and_the_entry_stays()
    {
        _history.DeleteFails = true;
        _dialogs.ConfirmAnswer = _ => true;
        var page = OpenFirstEntry();

        page.Find("[data-testid=history-delete]").Click();

        page.WaitForAssertion(() => Assert.Contains(_notes.Sent, n => n.Kind == NotificationKind.Error && n.Text.StartsWith("The entry could not be deleted.")));
        Assert.Contains("orders-audit", page.Find(".akml-hist-row.is-selected").TextContent);
    }

    /// <summary>A search result holds the first 500 characters of a query; the export used to stop there.</summary>
    [Theory]
    [InlineData("sql")]
    [InlineData("csv")]
    [InlineData("json")]
    public void The_export_holds_the_whole_queries(string format)
    {
        var whole = "SELECT '" + new string('x', 600) + "' WHERE 1 = 0";
        _history.Entries[0].SqlText = whole[..500];
        _history.Whole = whole;
        var download = JSInterop.SetupModule("./js/akml-download.js");
        download.Mode = JSRuntimeMode.Loose;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");

        page.Find("select[aria-label='Export visible entries']").Change(format);

        page.WaitForAssertion(() => Assert.Single(download.Invocations["downloadBytes"]));
        var saved = download.Invocations["downloadBytes"].Single().Arguments;
        Assert.Equal("history." + format, saved[0]);
        var text = System.Text.Encoding.UTF8.GetString(((byte[][])saved[1]!).SelectMany(part => part).ToArray());
        Assert.Contains("WHERE 1 = 0", text);
        Assert.Contains("SELECT 2", text);
        Assert.Equal(500, _history.Entries[0].SqlText.Length);
    }

    [Fact]
    public void Remove_older_names_the_time_and_the_entries_a_search_hides()
    {
        var page = OpenFirstEntry();
        var time = page.Find(".akml-hist-ptime").TextContent;
        page.Find("[data-testid=history-remove-older]").Click();
        // This fake cannot count: the question of an older engine. The counted one is in HistoryLiveListTests.
        Assert.StartsWith($"Remove what is older than this entry ({time})? Favorites are kept. How many", _dialogs.Confirms[0].Message);

        page.Find("button[title='Favorites only']").Click();
        page.Find("[data-testid=history-remove-older]").Click();
        Assert.Contains("Favorites are kept. Entries that the search or the filters hide are removed too. ", _dialogs.Confirms[1].Message);
    }

    [Fact]
    public void Cancelling_the_rename_changes_nothing()
    {
        var page = OpenFirstEntry();

        page.Find("[data-testid=history-rename]").Click();

        Assert.Single(_dialogs.Prompts);
        Assert.Empty(_history.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Delete_confirms_destructively_first(bool answer)
    {
        var page = OpenFirstEntry();
        _dialogs.ConfirmAnswer = _ => answer;

        page.Find("[data-testid=history-delete]").Click();

        var confirm = Assert.Single(_dialogs.Confirms);
        Assert.Equal("Delete history entry", confirm.Title);
        Assert.Equal("Delete", confirm.ConfirmLabel);
        Assert.True(confirm.Destructive);
        if (answer) page.WaitForAssertion(() => Assert.Equal(new[] { "delete 1" }, _history.Calls));
        else Assert.Empty(_history.Calls);
        NoBrowserPopUp();
    }

    /// <summary>UI test 2026-12-29 (found by the last testers): the focus fell to the page with the Delete button. The entry that takes the
    /// place of the deleted one is chosen and has it, the last one after a deletion at the end; with none left, the search box.</summary>
    [Fact]
    public void After_a_deletion_the_entry_that_takes_its_place_is_chosen()
    {
        var ui = JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        _dialogs.ConfirmAnswer = _ => true;
        _history.Entries.Add(new HistoryEntryDto { Id = 3, SqlText = "SELECT 3", TabTitle = "oldest", Server = "srv", Database = "db", ExecutedAt = "2026-10-07T10:00:00Z" });
        var page = Render<HistoryPage>();
        page.WaitForAssertion(() => Assert.Equal(3, page.FindAll("[data-testid=history-row]").Count));
        string Focused() => (string)ui.Invocations.Last(i => i.Identifier == "focusIfLost").Arguments[1]!;
        void DeleteChosen(int left)
        {
            page.WaitForElement("[data-testid=history-delete]").Click();
            page.WaitForAssertion(() => Assert.Equal(left, page.FindAll("[data-testid=history-row]").Count));
        }

        page.FindAll("[data-testid=history-row]")[1].Click();
        DeleteChosen(2);
        page.WaitForAssertion(() => Assert.Contains("oldest", page.Find(".akml-hist-row.is-selected").TextContent));
        page.WaitForAssertion(() => Assert.Equal("#" + page.Find(".akml-hist-row.is-selected [data-testid=history-row-select]").Id, Focused()));

        DeleteChosen(1);
        page.WaitForAssertion(() => Assert.Contains("orders-audit", page.Find(".akml-hist-row.is-selected").TextContent));

        DeleteChosen(0);
        page.WaitForAssertion(() => Assert.Equal(".akml-hist-search", Focused()));
        Assert.Equal(new[] { "delete 2", "delete 3", "delete 1" }, _history.Calls);
    }

    /// <summary>UI test 2026-12-29 (found by the last testers): the box kept the last format, and choosing the same one again did nothing.</summary>
    [Fact]
    public void The_export_box_goes_back_to_its_first_word()
    {
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        string? Shown() => page.Find("select[aria-label='Export visible entries']").GetAttribute("value");
        var drawn = new List<string?> { Shown() };
        page.OnMarkupUpdated += (_, _) => { if (Shown() != drawn[^1]) drawn.Add(Shown()); };

        page.Find("select[aria-label='Export visible entries']").Change("csv");

        page.WaitForAssertion(() => Assert.Contains(_notes.Sent, n => n.Text == "Exported 2 entries (csv)."));
        page.WaitForAssertion(() => Assert.Equal(new[] { "", "csv", "" }, drawn));   // drawn in between, or the browser is told nothing
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Remove_older_confirms_destructively_first_and_keeps_favourites(bool answer)
    {
        var page = OpenFirstEntry();
        _dialogs.ConfirmAnswer = _ => answer;

        page.Find("[data-testid=history-remove-older]").Click();

        var confirm = Assert.Single(_dialogs.Confirms);
        Assert.Equal("Remove older entries", confirm.Title);
        Assert.Contains("Favorites are kept", confirm.Message);
        Assert.Equal("Remove", confirm.ConfirmLabel);
        Assert.True(confirm.Destructive);
        if (answer) page.WaitForAssertion(() => Assert.Equal(new[] { "remove-older 1 True" }, _history.Calls));
        else Assert.Empty(_history.Calls);
        NoBrowserPopUp();
    }

    [Fact]
    public void Compare_opens_the_shared_dialog_and_Close_closes_it()
    {
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        page.FindAll(".akml-hist-cmp")[0].Change(true);
        page.FindAll(".akml-hist-cmp")[1].Change(true);   // found again: the first change re-rendered the list

        page.Find("[data-testid=history-compare]").Click();

        var dialog = page.WaitForElement("[data-testid=history-compare-dialog]");
        Assert.Equal("dialog", dialog.GetAttribute("role"));
        Assert.Equal("true", dialog.GetAttribute("aria-modal"));
        Assert.Contains("akml-dialog", dialog.ClassList);
        Assert.NotNull(page.Find(".akml-scrim"));

        page.Find("[data-testid=history-compare-close]").Click();
        Assert.Empty(page.FindAll("[data-testid=history-compare-dialog]"));
    }

    // UI review 2026-12-03, PS7: the comparison takes the focus (its Escape handler only hears keys from inside), keeps Tab
    // inside, and gives the focus back to Compare when it closes — by Close, by Escape or by the scrim.
    [Theory]
    [InlineData("close")]
    [InlineData("escape")]
    [InlineData("scrim")]
    public void Compare_takes_the_focus_keeps_Tab_inside_and_gives_it_back(string how)
    {
        var ui = JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        page.FindAll(".akml-hist-cmp")[0].Change(true);
        page.FindAll(".akml-hist-cmp")[1].Change(true);

        page.Find("[data-testid=history-compare]").Click();

        page.WaitForElement("[data-testid=history-compare-dialog]");
        page.WaitForAssertion(() => Assert.Single(ui.Invocations["trapTab"]));
        Assert.Equal(".akml-dialog", Assert.Single(ui.Invocations["stashFocus"]).Arguments[0]);
        Assert.Single(ui.Invocations["focusFirst"]);
        Assert.Empty(ui.Invocations["restoreFocus"]);

        switch (how)
        {
            case "close": page.Find("[data-testid=history-compare-close]").Click(); break;
            case "escape": page.Find("[data-testid=history-compare-dialog]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" }); break;
            default: page.Find(".akml-scrim").Click(); break;
        }

        Assert.Empty(page.FindAll("[data-testid=history-compare-dialog]"));
        page.WaitForAssertion(() => Assert.Single(ui.Invocations["restoreFocus"]));
    }

    // UI review 2026-12-03, TM8: History's comparison marks the lines that differ (it shares TextCompareView).
    [Fact]
    public void Compare_marks_the_changed_line()
    {
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        page.FindAll(".akml-hist-cmp")[0].Change(true);
        page.FindAll(".akml-hist-cmp")[1].Change(true);

        page.Find("[data-testid=history-compare]").Click();

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=history-compare-dialog] [data-diff=changed]")));
    }

    // Spec 041 (T201, R5, N14) — Copy works on the http LAN deployment and says whether it did.
    [Theory]
    [InlineData(true, NotificationKind.Success, "Copied")]
    [InlineData(false, NotificationKind.Error, "Copy failed")]
    public void Copy_uses_the_copy_that_works_over_http_and_says_what_happened(bool copied, NotificationKind kind, string text)
    {
        var ui = JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        ui.Setup<bool>("copyText", _ => true).SetResult(copied);
        var page = OpenFirstEntry();

        page.Find("[data-testid=history-copy]").Click();

        page.WaitForAssertion(() => Assert.Contains(_notes.Sent, n => n.Kind == kind && n.Text.Contains(text)));
        Assert.Equal("SELECT 1", Assert.Single(ui.Invocations["copyText"]).Arguments[0]);
        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier.StartsWith("navigator.clipboard", StringComparison.Ordinal));
    }

    // Spec 041 (T203, FR-085) — the one page header every page shares.
    private static void HasThePageHeader(AngleSharp.Dom.IParentNode page, string title)
    {
        var header = page.QuerySelector("[data-testid=page-header]")!;
        Assert.Contains("akml-page-header", header.ClassList);
        var h1 = header.QuerySelector("[data-testid=page-title]")!;
        Assert.Equal("H1", h1.TagName);
        Assert.Contains("akml-page-title", h1.ClassList);
        Assert.Equal(title, h1.TextContent.Trim());
        Assert.Contains("akml-page-actions", header.QuerySelector("[data-testid=page-actions]")!.ClassList);
    }

    [Fact]
    public void History_has_the_shared_page_header_and_its_selected_row_uses_the_shared_style()
    {
        var page = OpenFirstEntry();

        HasThePageHeader(page.Find(".akml-page"), "History");   // as in the navigation bar (VA-4)
        // Review WEB-13: the row is not an ARIA option (it holds a favorite button and a checkbox); its select button carries
        // the selection, as aria-current.
        var selected = page.Find("[data-testid=history-row].is-selected");
        Assert.Contains("akml-list-row", selected.ClassList);
        Assert.Equal("true", selected.QuerySelector("[data-testid=history-row-select]")!.GetAttribute("aria-current"));
        Assert.Single(page.FindAll("[data-testid=history-row-select][aria-current=true]"));
    }

    // Spec 041 (T205, R66, FR-088) — empty and unavailable states say what to do next.
    [Fact]
    public void An_empty_history_says_how_it_fills()
    {
        _history.Entries.Clear();

        var page = Render<HistoryPage>();

        var empty = page.WaitForElement("[data-testid=history-empty]");
        Assert.Contains("akml-empty", empty.ClassList);
        Assert.Contains("Run a query", empty.TextContent);
    }

    [Fact]
    public void Without_an_engine_History_offers_retry_and_engine_setup()
    {
        _history.IsAvailable = false;

        var page = Render<HistoryPage>();

        var empty = page.Find("[data-testid=history-unavailable]");
        Assert.Contains("akml-empty", empty.ClassList);
        Assert.NotNull(empty.QuerySelector("[data-testid=history-retry]"));
        Assert.Equal("settings/connections", empty.QuerySelector("a[data-testid=history-setup]")!.GetAttribute("href"));
    }

    // ── PR #255: Open and Re-execute never overwrite a modified document without asking ─────────────────

    // Spec 043 (R11, T024): History opens a query in a new tab — the modified document stays untouched in its own tab, so
    // nothing is asked (as SSMS opens a new window). Re-execute's run flag is the new tab's, never the address's.
    [Theory]
    [InlineData("history-open")]
    [InlineData("history-reexecute")]
    public async Task Opening_over_a_modified_document_opens_a_new_tab_and_asks_nothing(string button)
    {
        var store = Services.GetRequiredService<IEditorSessionStore>();
        await store.SaveAsync(new EditorSessionRecord { DocumentName = "orders-audit", DocumentText = "edited", IsModified = true, NextDefaultNumber = 3, SessionKey = "k" });
        await store.FlushAsync();
        var page = OpenFirstEntry();

        page.Find($"[data-testid={button}]").Click();

        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.Equal(2, tabs.Tabs.Count));
        var kept = tabs.Tabs[0];
        Assert.Equal("edited", kept.Text);
        Assert.Equal("orders-audit", kept.Name);
        Assert.True(kept.IsModified);
        Assert.NotSame(kept, tabs.Active);
        Assert.Equal("SELECT 1", tabs.Active!.Text);
        Assert.Equal(button == "history-reexecute", tabs.Active.AutorunPending);
        Assert.Empty(_dialogs.Confirms);
        Assert.DoesNotContain("autorun", Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>().Uri);
        NoBrowserPopUp();
    }

    [Fact]
    public async Task Opening_an_entry_opens_it_in_a_new_tab_named_from_the_entry()
    {
        var store = Services.GetRequiredService<IEditorSessionStore>();
        await store.SaveAsync(new EditorSessionRecord { DocumentName = "orders-audit", DocumentText = "SELECT 1;", IsModified = false, NextDefaultNumber = 3, SessionKey = "k" });
        await store.FlushAsync();
        var page = OpenFirstEntry();

        page.Find("[data-testid=history-open]").Click();

        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.Equal(2, tabs.Tabs.Count));
        // R11: the tab takes the entry's title; the query is its unmodified baseline; Open never runs it.
        Assert.Equal("orders-audit", tabs.Active!.Name);
        Assert.Equal("SELECT 1", tabs.Active.Text);
        Assert.False(tabs.Active.IsModified);
        Assert.False(tabs.Active.AutorunPending);
        Assert.Empty(_dialogs.Confirms);
    }

    // Spec 043 (R11, data-model §1): an entry from a default-named tab reads query-NN in History (the engine's name for the
    // session); the tab it opens takes the next default name, never the engine's — kept, its runs would be recorded under
    // "query-01" as if it were a file name, a second "query-01" session.
    [Fact]
    public async Task Opening_an_entry_the_engine_named_query_NN_takes_the_next_default_name()
    {
        _history.Entries[0].TabTitle = "query-01";
        var store = Services.GetRequiredService<IEditorSessionStore>();
        await store.SaveAsync(new EditorSessionRecord { DocumentName = "orders-audit", DocumentText = "SELECT 1;", IsModified = false, NextDefaultNumber = 3, SessionKey = "k" });
        await store.FlushAsync();
        var page = OpenFirstEntry();

        page.Find("[data-testid=history-open]").Click();

        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.Equal(2, tabs.Tabs.Count));
        Assert.Equal("SQLQuery3", tabs.Active!.Name);
        Assert.Empty(_dialogs.Confirms);
    }
}
