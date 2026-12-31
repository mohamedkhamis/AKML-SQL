using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Library;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using AkmlSql.Web.Tests.Bridge;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// Spec 048 (T076, web-ui.md §6, FR-035–FR-038): the editor and the library. Save to Saved queries starts from the tab's
/// name and links the connection when the tab is connected; a linked tab takes the query's name, and Ctrl+S saves back from
/// the version it holds. A newer version saved meanwhile asks — Cancel by default and focused — and each answer does what it
/// says. An unlinked tab still downloads. A query whose connection can no longer be used opens unconnected, with the notice.
/// </summary>
public sealed class LibraryEditorFlowTests : IDisposable
{
    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly Downloads _downloads = new();
    private readonly FakeLibrary _library = new();
    private readonly ScriptedLibraryDialogs _ask = new();
    private readonly WorkspaceStatus _status = new();
    private readonly SavedConnections _saved = new();
    private readonly BunitContext _ctx = new();

    public void Dispose() => _ctx.Dispose();

    private sealed class Downloads : IFileDownloader
    {
        public List<(string Name, string Text)> Files { get; } = new();

        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom)
        {
            Files.Add((fileName, text));
            return Task.CompletedTask;
        }
    }

    /// <summary>The editor's text for a tab (what CurrentTextAsync reads while the tab is shown).</summary>
    private sealed class Text(string text) : IEditorText
    {
        public string Value { get; set; } = text;
        public Task<string> GetTextAsync() => Task.FromResult(Value);
        public Task SetTextAsync(string text) { Value = text; return Task.CompletedTask; }
    }

    /// <summary>Answers the library's two questions as the test says, recording them.</summary>
    private sealed class ScriptedLibraryDialogs : ILibraryDialogs
    {
        public List<LibrarySaveQuestion> SaveQuestions { get; } = new();
        public List<LibraryConflictQuestion> Conflicts { get; } = new();
        public Func<LibrarySaveQuestion, LibrarySaveAnswer?> SaveAnswer { get; set; } =
            q => new LibrarySaveAnswer(q.Name, q.FolderId!, null, q.Link);
        public LibraryConflictChoice ConflictAnswer { get; set; } = LibraryConflictChoice.Cancel;

        /// <summary>The questions as they were asked, before the library had said the rest.</summary>
        public List<LibrarySaveQuestion> Opened { get; } = new();

        /// <summary>The answer to a question that comes back because the first answer could not be saved: Cancel, unless the test says more.</summary>
        public Func<LibrarySaveQuestion, LibrarySaveAnswer?> SecondAnswer { get; set; } = _ => null;

        public async Task<LibrarySaveAnswer?> AskSaveAsync(LibrarySaveQuestion question)
        {
            Opened.Add(question);
            if (question.Read != null) question = await question.Read();
            SaveQuestions.Add(question);
            return question.ReadError != null ? null : question.Problem != null ? SecondAnswer(question) : SaveAnswer(question);
        }

        public Task<LibraryConflictChoice> AskConflictAsync(LibraryConflictQuestion question)
        {
            Conflicts.Add(question);
            return Task.FromResult(ConflictAnswer);
        }

        public object? Current => null;
#pragma warning disable CS0067
        public event Action? Changed;
#pragma warning restore CS0067
        public void Complete(object question, object? answer) { }
    }

    private sealed class SavedConnections : ISavedSqlConnectionStore
    {
        public List<SavedSqlConnection> Rows { get; } = new();
        public Task<IReadOnlyList<SavedSqlConnection>> ListAsync() => Task.FromResult<IReadOnlyList<SavedSqlConnection>>(Rows.ToList());
        public Task<SavedSqlConnection?> GetAsync(string id) => Task.FromResult(Rows.FirstOrDefault(r => r.Id == id));
        public Task AddAsync(SavedSqlConnection connection) { Rows.Add(connection); return Task.CompletedTask; }
        public Task UpdateAsync(SavedSqlConnection connection) => Task.CompletedTask;
        public Task RemoveAsync(string id) { Rows.RemoveAll(r => r.Id == id); return Task.CompletedTask; }
        public Task<string?> GetActiveIdAsync() => Task.FromResult<string?>(null);
        public Task SetActiveIdAsync(string? id) => Task.CompletedTask;
    }

    /// <summary>The library, its answers to writes (and to reads while <see cref="HoldReads"/>) held until the test lets them go.</summary>
    private sealed class SlowLibrary(FakeLibrary inner) : ILibraryService
    {
        public Queue<TaskCompletionSource> Held { get; } = new();
        public bool HoldReads { get; set; }
        public bool IsAvailable => inner.IsAvailable;

        public async Task<LibraryResponse> ReadAsync(LibraryRequest request)
        {
            var reply = await inner.ReadAsync(request);
            if (!HoldReads) return reply;
            var held = new TaskCompletionSource();
            Held.Enqueue(held);
            await held.Task;
            return reply;
        }

        public Task<LibraryActionResponse> ImportAsync(string? folderId, IReadOnlyList<ImportFileDto> files) => inner.ImportAsync(folderId, files);

        public async Task<LibraryActionResponse> ActAsync(LibraryActionRequest request)
        {
            var reply = await inner.ActAsync(request);
            var held = new TaskCompletionSource();
            Held.Enqueue(held);
            await held.Task;
            return reply;
        }
    }

    private EditorSessionStore? _store;

    private async Task<(QueryTabs Tabs, LibraryEditorFlow Flow)> OpenAsync(ILibraryService? library = null, INotificationService? notifications = null)
    {
        notifications ??= _notifications;
        var sql = new SqlConnectionService(new FakeEngineBridge(), new FakeDiagnosticsRingBuffer());
        _store = new EditorSessionStore(_db);
        var tabs = new QueryTabs(_store, sql, _dialogs, notifications, _downloads, _status);
        await tabs.LoadAsync();
        return (tabs, new LibraryEditorFlow(library ?? _library, _ask, _dialogs, notifications, _status, _saved, () => "Me"));
    }

    private static Text Show(QueryTab tab, string text)
    {
        var editor = new Text(text);
        tab.Document.Attach(editor, () => Task.FromResult(true));
        tab.Text = text;
        tab.Document.OnTextChanged(text);
        return editor;
    }

    private SavedSqlConnection SaveNorthwind()
    {
        var row = new SavedSqlConnection { Id = "nw", Name = "Northwind dev", Server = "localhost", Database = "Northwind", WindowsAuth = true };
        _saved.Rows.Add(row);
        return row;
    }

    private static void Connect(QueryTab tab, SavedSqlConnection row, string database)
    {
        tab.Session.Restore(ConnectionBinding.FromSaved(row, database));
        tab.Session.IsConnected = true;
        tab.Session.Database = database;
    }

    // ── Save to Saved queries ───────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task The_save_dialog_starts_from_the_tab_name_and_links_the_connection_of_a_connected_tab()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        Show(tab, "SELECT * FROM dbo.Orders;");
        Connect(tab, SaveNorthwind(), "Northwind");
        var sales = _library.AddFolder("Sales");

        Assert.True(await flow.SaveToLibraryAsync(tab));

        var q = Assert.Single(_ask.SaveQuestions);
        Assert.Equal("SQLQuery1", q.Name);
        Assert.Equal(FakeLibrary.RootId, q.FolderId);
        Assert.Equal(new[] { "My queries", "My queries / Sales" }, q.Folders.Select(f => f.Path));
        Assert.Contains(q.Folders, f => f.Id == sales.Id);
        Assert.True(q.CanLink);
        Assert.True(q.Link);
        Assert.Equal("Northwind dev — Northwind", q.LinkDescription);

        var sent = _library.Sent<LibraryActionRequest>().Single();
        Assert.Equal(LibraryActions.SaveAs, sent.Action);
        Assert.Equal("SELECT * FROM dbo.Orders;", sent.SqlText);
        Assert.Equal("personal:nw", sent.ConnectionRef);
        Assert.Equal("Northwind", sent.Database);
        Assert.Equal(ConnectionKinds.SqlServer, sent.Kind);
    }

    [Fact]
    public async Task A_tab_without_a_saved_connection_cannot_link_and_says_why()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        Show(tab, "SELECT 1;");

        await flow.SaveToLibraryAsync(tab);

        var q = Assert.Single(_ask.SaveQuestions);
        Assert.False(q.CanLink);
        Assert.False(q.Link);
        Assert.Equal("Connect the tab to link its connection.", q.LinkUnavailableReason);
        Assert.Null(_library.Sent<LibraryActionRequest>().Single().ConnectionRef);
    }

    [Fact]
    public async Task Saving_links_the_tab_which_takes_the_query_name_and_is_not_modified()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        Show(tab, "SELECT 1;");
        _ask.SaveAnswer = q => new LibrarySaveAnswer("Daily orders", q.FolderId!, "For the 9 o'clock call", false);

        await flow.SaveToLibraryAsync(tab);

        var link = tab.Document.Library!;
        Assert.Equal(_library.Queries.Single().Id, link.QueryId);
        Assert.Equal(1, link.Version);
        Assert.Equal("Daily orders", tab.Name);
        Assert.False(tab.IsModified);
        Assert.Equal("For the 9 o'clock call", _library.Queries.Single().Description);
        Assert.Equal("Saved Daily orders to Saved queries.", _status.Notice);
    }

    [Fact]
    public async Task Cancelling_the_save_dialog_saves_nothing()
    {
        var (tabs, flow) = await OpenAsync();
        Show(tabs.Active!, "SELECT 1;");
        _ask.SaveAnswer = _ => null;

        Assert.False(await flow.SaveToLibraryAsync(tabs.Active!));

        Assert.Empty(_library.Sent<LibraryActionRequest>());
        Assert.Null(tabs.Active!.Document.Library);
    }

    // ── Ctrl+S ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Ctrl_S_on_a_linked_tab_saves_back_from_the_version_it_holds()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        var editor = Show(tab, "SELECT 1;");
        await flow.SaveToLibraryAsync(tab);
        editor.Value = "SELECT 2;";
        tab.Document.OnTextChanged("SELECT 2;");
        Assert.True(tab.IsModified);

        Assert.True(await flow.SaveAsync(tab));

        var save = _library.Sent<LibraryActionRequest>().Last();
        Assert.Equal(LibraryActions.Save, save.Action);
        Assert.Equal(1, save.BaseVersion);
        Assert.False(save.Force);
        Assert.Equal("SELECT 2;", save.SqlText);
        Assert.Equal(2, tab.Document.Library!.Version);
        Assert.False(tab.IsModified);
        Assert.Empty(_downloads.Files);
    }

    [Fact]
    public async Task Edits_made_while_saving_leave_the_tab_dirty_for_the_close_dialog()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        var editor = Show(tab, "SELECT 1;");
        Assert.True(await flow.SaveToLibraryAsync(tab));
        editor.Value = "SELECT 2;";
        tab.Document.OnTextChanged(editor.Value);
        _library.ActAnswer = _ =>
        {
            editor.Value = "SELECT 3;";
            tab.Document.OnTextChanged(editor.Value);
            return null;
        };

        Assert.False(await flow.SaveAsync(tab));
        Assert.True(tab.IsModified);
        Assert.Equal("SELECT 2;", _library.Queries.Single().SqlText);
        Assert.Equal("SELECT 3;", await tab.Document.CurrentTextAsync());
    }

    [Fact]
    public async Task An_offline_save_keeps_the_link_and_edits_until_the_library_accepts_them()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        var editor = Show(tab, "SELECT 1;");
        Assert.True(await flow.SaveToLibraryAsync(tab));
        var link = tab.Document.Library;
        editor.Value = "SELECT 2;";
        tab.Document.OnTextChanged(editor.Value);
        _library.IsAvailable = false;

        Assert.False(await flow.SaveAsync(tab));
        Assert.Empty(_downloads.Files);
        Assert.True(tab.IsModified);
        Assert.Equal(link, tab.Document.Library);
        Assert.Equal("SELECT 1;", _library.Queries.Single().SqlText);

        _library.IsAvailable = true;
        Assert.True(await flow.SaveAsync(tab));
        Assert.False(tab.IsModified);
        Assert.Equal("SELECT 2;", _library.Queries.Single().SqlText);
    }

    /// <summary>UI test 2026-12-29, LQ-10: every Ctrl+S on unchanged text wrote one more identical version.</summary>
    [Fact]
    public async Task Ctrl_S_without_changes_saves_nothing_and_says_so()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        var editor = Show(tab, "SELECT 1;");
        await flow.SaveToLibraryAsync(tab);

        Assert.True(await flow.SaveAsync(tab));

        Assert.DoesNotContain(_library.Sent<LibraryActionRequest>(), r => r.Action == LibraryActions.Save);
        Assert.Equal("No changes to save (version 1).", _status.Notice);
        Assert.Empty(_downloads.Files);

        // Typed and taken back is no change either; a real one is saved.
        Type(tab, editor, "SELECT 12;");
        Type(tab, editor, "SELECT 1;");
        Assert.True(await flow.SaveAsync(tab));
        Assert.Equal(1, _library.Queries.Single().Version);
        Type(tab, editor, "SELECT 2;");
        Assert.True(await flow.SaveAsync(tab));
        Assert.Equal(2, _library.Queries.Single().Version);
    }

    [Fact]
    public async Task Ctrl_S_without_changes_needs_no_server()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        Show(tab, "SELECT 1;");
        await flow.SaveToLibraryAsync(tab);
        _library.IsAvailable = false;

        Assert.True(await flow.SaveAsync(tab));

        Assert.Equal("No changes to save (version 1).", _status.Notice);
        Assert.Empty(_notifications.Sent);
    }

    /// <summary>An unchanged tab linked to a query that then changes behind its back.</summary>
    private async Task<(LibraryEditorFlow Flow, QueryTab Tab, QueryDto Saved)> UnchangedAsync()
    {
        var (tabs, flow) = await OpenAsync();
        var saved = _library.Add("Recent orders", "SELECT 1;");
        var tab = (await flow.OpenAsync(tabs, saved.Id))!;
        Show(tab, "SELECT 1;");
        return (flow, tab, saved);
    }

    /// <summary>"No changes to save" alone read as "it is safe in the library" when the query was gone.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Ctrl_S_without_changes_says_when_the_query_is_gone_and_offers_to_keep_the_text(bool keep)
    {
        var (flow, tab, saved) = await UnchangedAsync();
        _library.Deleted.Add(saved.Id);
        _dialogs.ConfirmAnswer = _ => keep;

        Assert.Equal(keep, await flow.SaveAsync(tab).WaitAsync(Soon));

        var ask = Assert.Single(_dialogs.Confirms);
        Assert.Equal(("library-cannot-save", "No longer in Saved queries"), (ask.DialogId, ask.Title));
        Assert.DoesNotContain("changes", ask.Message);   // there are none
        Assert.Contains("The text of Recent orders is still in its tab.", ask.Message);
        Assert.Null(keep ? null : _status.Notice);
        Assert.Equal(keep ? 1 : 0, _library.Sent<LibraryActionRequest>().Count());
        Assert.Equal(keep ? _library.Queries.Last().Id : saved.Id, tab.Document.Library!.QueryId);
        if (keep) Assert.Equal("SELECT 1;", _library.Queries.Last(q => q.Id != saved.Id).SqlText);
    }

    [Fact]
    public async Task Ctrl_S_without_changes_names_a_newer_version_and_leaves_the_text_alone()
    {
        var (flow, tab, saved) = await UnchangedAsync();
        (saved.Version, saved.SqlText, saved.ModifiedBy) = (3, "SELECT 'his';", "Dawood Developer");

        Assert.True(await flow.SaveAsync(tab));

        Assert.Equal(("No changes to save, but Recent orders is now at version 3, saved by Dawood Developer; the tab holds version 1. " +
                      "Open the query again to load the newer version.", NotificationKind.Info), Assert.Single(_notifications.Sent));
        Assert.Equal(("SELECT 1;", 1), (tab.Text, tab.Document.Library!.Version));
        Assert.Empty(_library.Sent<LibraryActionRequest>());
    }

    /// <summary>
    /// UI test 2026-12-29, RT-17: a backup was restored, and the library is behind the tab. "No changes to save (version 4)" was said while it held
    /// version 3, and the tab with the only copy of the work was closed.
    /// </summary>
    [Theory]
    [InlineData(LibraryConflictChoice.SaveAsNewest, "Saved Recent orders (version 4).", "SELECT 1;")]
    [InlineData(LibraryConflictChoice.Cancel, null, "SELECT 'old';")]
    public async Task Ctrl_S_without_changes_asks_when_the_library_holds_an_older_version(LibraryConflictChoice answer, string? said, string left)
    {
        var (flow, tab, saved) = await UnchangedAsync();
        await tab.Document.LinkAsync(new LibraryLink(saved.Id, 4, saved.FolderId), saved.Name, "SELECT 1;");
        (saved.Version, saved.SqlText) = (3, "SELECT 'old';");
        _ask.ConflictAnswer = answer;

        Assert.Equal(said != null, await flow.SaveAsync(tab).WaitAsync(Soon));

        var question = Assert.Single(_ask.Conflicts);
        Assert.Equal((4, 3, saved.Id, "SELECT 1;"), (question.OpenedVersion, question.CurrentVersion, question.Newest!.Id, question.Mine));
        Assert.Equal((said, left), (_status.Notice, saved.SqlText));   // the new version has the number of the one that was lost: it is saved all the same
        Assert.Equal(4, tab.Document.Library!.Version);
    }

    [Fact]
    public async Task An_older_version_with_the_text_of_the_tab_is_taken_without_a_question()
    {
        var (flow, tab, saved) = await UnchangedAsync();
        await tab.Document.LinkAsync(new LibraryLink(saved.Id, 4, saved.FolderId), saved.Name, "SELECT 1;");
        saved.Version = 3;

        Assert.True(await flow.SaveAsync(tab).WaitAsync(Soon));

        Assert.Empty(_ask.Conflicts);
        Assert.Equal((3, "No changes to save (version 3)."), (tab.Document.Library!.Version, _status.Notice));
    }

    /// <summary>UI test 2026-12-29 (final check): the status bar said "No changes to save (version 1)." beside it for twelve seconds.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("Formatted.", "Formatted.")]   // said by another action meanwhile
    public async Task The_status_bar_does_not_name_the_old_version_beside_the_message_about_the_new_one(string? meanwhile, string? left)
    {
        var (flow, tab, saved) = await UnchangedAsync();
        await flow.SaveAsync(tab);
        Assert.Equal("No changes to save (version 1).", _status.Notice);
        if (meanwhile != null) _status.SetNotice(meanwhile);
        (saved.Version, saved.SqlText) = (2, "SELECT 'his';");

        Assert.True(await flow.SaveAsync(tab));

        Assert.Contains("is now at version 2", Assert.Single(_notifications.Sent).Text);
        Assert.Equal(left, _status.Notice);
    }

    /// <summary>A query can hold megabytes: its text is not fetched only to say that nothing changed.</summary>
    [Fact]
    public async Task Ctrl_S_without_changes_does_not_fetch_the_text()
    {
        var (flow, tab, _) = await UnchangedAsync();
        var before = _library.Sent<LibraryRequest>().Count(r => r.Action == LibraryReadActions.Get);

        Assert.True(await flow.SaveAsync(tab));

        Assert.Equal(before, _library.Sent<LibraryRequest>().Count(r => r.Action == LibraryReadActions.Get));
        Assert.Equal("No changes to save (version 1).", _status.Notice);
    }

    /// <summary>"The tab holds version 1" is not true any more once the newer version is loaded or replaced, and is said once.</summary>
    [Theory]
    [InlineData("again")]
    [InlineData("open")]
    [InlineData("save")]
    public async Task The_message_about_a_newer_version_goes_when_it_is_no_longer_true(string then)
    {
        var shown = new NotificationService();
        var (tabs, flow) = await OpenAsync(notifications: shown);
        var saved = _library.Add("Recent orders", "SELECT 1;");
        var tab = (await flow.OpenAsync(tabs, saved.Id))!;
        Show(tab, "SELECT 1;");
        (saved.Version, saved.SqlText, saved.ModifiedBy) = (3, "SELECT 'his';", "Dawood Developer");
        await flow.SaveAsync(tab);
        Assert.StartsWith("No changes to save, but", Assert.Single(shown.Visible).Text);

        if (then == "again") await flow.SaveAsync(tab);
        else if (then == "open") await flow.OpenAsync(tabs, saved.Id);
        else
        {
            Show(tab, "SELECT 'mine';");
            _ask.ConflictAnswer = LibraryConflictChoice.SaveAsNewest;
            Assert.True(await flow.SaveAsync(tab));
        }

        var expected = then switch { "again" => "No changes to save, but", "open" => "Loaded version 3", _ => null };
        if (expected == null) Assert.Empty(shown.Visible);
        else Assert.StartsWith(expected, Assert.Single(shown.Visible).Text);
    }

    /// <summary>The engine did not answer: that the query is gone is not known then.</summary>
    [Fact]
    public async Task Ctrl_S_without_changes_does_not_call_a_query_gone_when_the_library_cannot_be_read()
    {
        var (flow, tab, _) = await UnchangedAsync();
        _library.ReadAnswer = _ => new LibraryResponse { Ok = false, Message = "Can't reach the AKML server." };

        Assert.True(await flow.SaveAsync(tab));

        Assert.Empty(_dialogs.Confirms);
        Assert.Equal("No changes to save (version 1).", _status.Notice);
    }

    /// <summary>After a reload a changed tab does not know its saved text: the engine finds that nothing changed.</summary>
    [Fact]
    public async Task A_save_the_engine_finds_unchanged_is_not_reported_as_saved()
    {
        var (flow, tab, saved) = await UnchangedAsync();
        Type(tab, Show(tab, "SELECT 1;"), "SELECT 2;");
        _library.ActAnswer = _ => new LibraryActionResponse { Ok = true, Status = LibraryStatuses.Ok,
            Query = new QueryHeaderDto { Id = saved.Id, FolderId = saved.FolderId, Name = saved.Name, Version = 1 } };

        Assert.True(await flow.SaveAsync(tab));

        Assert.Equal("No changes to save (version 1).", _status.Notice);
    }

    /// <summary>The editor hands every text back with LF line ends; an imported file's CRLF is not a change.</summary>
    [Fact]
    public async Task Line_ends_the_editor_rewrites_are_not_a_change()
    {
        var (tabs, flow) = await OpenAsync();
        var saved = _library.Add("Imported", "SELECT 1;\r\nSELECT 2;\r\n");
        var tab = (await flow.OpenAsync(tabs, saved.Id))!;
        var editor = Show(tab, "SELECT 1;\nSELECT 2;\n");
        Assert.False(tab.IsModified);

        Assert.True(await flow.SaveAsync(tab));

        Assert.Equal(1, saved.Version);
        Type(tab, editor, "SELECT 1;\nSELECT 3;\n");
        Assert.True(tab.IsModified);
        Assert.True(await flow.SaveAsync(tab));
        Assert.Equal(2, saved.Version);
    }

    /// <summary>A downloaded copy is not the saved query: the changes are still to be saved, and Ctrl+S must not say there are none.</summary>
    [Fact]
    public async Task Downloading_a_copy_of_a_changed_saved_query_leaves_the_changes_to_save()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        var editor = Show(tab, "SELECT 1;");
        await flow.SaveToLibraryAsync(tab);
        Type(tab, editor, "SELECT 2;");
        _dialogs.ChooseAnswer = _ => DialogChoice.Alternate;
        _dialogs.PromptAnswer = _ => "export";

        Assert.True(await flow.SaveAsAsync(tab));

        Assert.Equal(("export.sql", "SELECT 2;"), Assert.Single(_downloads.Files));
        Assert.True(tab.IsModified);
        Assert.Equal("SQLQuery1", tab.Name);   // the saved query's name
        Assert.True(await flow.SaveAsync(tab));
        Assert.Equal("SELECT 2;", _library.Queries.Single().SqlText);
        Assert.False(tab.IsModified);
    }

    // ── A second Ctrl+S while the first is on its way (UI test 2026-12-29, LQ-19) ───────────────────────────

    private async Task<(LibraryEditorFlow Flow, QueryTab Tab, Text Editor, SlowLibrary Slow)> SlowAsync()
    {
        var slow = new SlowLibrary(_library);
        var (tabs, flow) = await OpenAsync(slow);
        var saved = _library.Add("Daily orders", "SELECT 1;");
        var tab = (await flow.OpenAsync(tabs, saved.Id))!;
        var editor = Show(tab, "SELECT 1;");
        Type(tab, editor, "SELECT 2;");
        return (flow, tab, editor, slow);
    }

    private static void Type(QueryTab tab, Text editor, string text)
    {
        editor.Value = text;
        tab.Text = text;
        tab.Document.OnTextChanged(text);
    }

    [Fact]
    public async Task A_second_press_while_the_first_save_runs_is_one_save_and_no_conflict()
    {
        var (flow, tab, _, slow) = await SlowAsync();

        var first = flow.SaveAsync(tab);
        var second = flow.SaveAsync(tab);
        slow.Held.Dequeue().SetResult();

        Assert.True(await first.WaitAsync(Soon));
        Assert.True(await second.WaitAsync(Soon));
        Assert.Empty(_ask.Conflicts);
        Assert.Single(_library.Sent<LibraryActionRequest>());
        Assert.Equal(2, _library.Queries.Single().Version);
        Assert.Equal("Saved Daily orders (version 2).", _status.Notice);   // not "No changes to save"
    }

    [Fact]
    public async Task What_was_typed_between_two_presses_is_saved_by_the_second_from_the_version_the_first_made()
    {
        var (flow, tab, editor, slow) = await SlowAsync();

        var first = flow.SaveAsync(tab);
        Type(tab, editor, "SELECT 3;");
        var second = flow.SaveAsync(tab);
        slow.Held.Dequeue().SetResult();
        Assert.False(await first.WaitAsync(Soon));   // typed on meanwhile: that is not saved yet
        await WaitForAsync(() => slow.Held.Count == 1);
        slow.Held.Dequeue().SetResult();

        Assert.True(await second.WaitAsync(Soon));
        Assert.Empty(_ask.Conflicts);
        Assert.Equal(new[] { 1, 2 }, _library.Sent<LibraryActionRequest>().Select(r => r.BaseVersion));
        Assert.Equal(("SELECT 3;", 3), (_library.Queries.Single().SqlText, _library.Queries.Single().Version));
        Assert.False(tab.IsModified);
    }

    [Theory]
    [InlineData(LibraryStatuses.Conflict)]
    [InlineData(LibraryStatuses.Refused)]
    public async Task A_second_press_does_not_ask_or_fail_again_after_a_save_that_did_not_happen(string status)
    {
        var (flow, tab, _, slow) = await SlowAsync();
        _library.ActAnswer = _ => new LibraryActionResponse { Ok = false, Status = status, CurrentVersion = 5, Message = "No." };
        _ask.ConflictAnswer = LibraryConflictChoice.Cancel;

        var first = flow.SaveAsync(tab);
        var second = flow.SaveAsync(tab);
        slow.Held.Dequeue().SetResult();

        Assert.False(await first.WaitAsync(Soon));
        Assert.False(await second.WaitAsync(Soon));
        Assert.Single(_library.Sent<LibraryActionRequest>());
        Assert.Equal(1, _ask.Conflicts.Count + _notifications.Sent.Count);

        // The next press is a new save.
        _library.ActAnswer = null;
        var third = flow.SaveAsync(tab);
        slow.Held.Dequeue().SetResult();
        Assert.True(await third.WaitAsync(Soon));
    }

    [Fact]
    public async Task Saving_as_a_new_query_waits_for_the_save_that_runs_so_the_tab_ends_on_the_new_one()
    {
        var (flow, tab, _, slow) = await SlowAsync();
        _ask.SaveAnswer = q => new LibrarySaveAnswer("Mine", q.FolderId!, null, false);

        var first = flow.SaveAsync(tab);
        var other = flow.SaveToLibraryAsync(tab);
        slow.Held.Dequeue().SetResult();
        await first.WaitAsync(Soon);
        await WaitForAsync(() => slow.Held.Count == 1);
        slow.Held.Dequeue().SetResult();

        Assert.True(await other.WaitAsync(Soon));
        Assert.Equal("Mine", tab.Name);
        Assert.Equal(_library.Queries.Single(q => q.Name == "Mine").Id, tab.Document.Library!.QueryId);
    }

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    // ── A save the query cannot take: view access, deleted, access removed (UI test 2026-12-29, LQ-11, LQ-12) ─────

    /// <summary>A tab with unsaved changes, linked to a query in a shared folder, whose saves the engine answers with <paramref name="status"/>.</summary>
    private async Task<(LibraryEditorFlow Flow, QueryTab Tab, QueryDto Shared)> RefusedAsync(string status, string message, string access)
    {
        _library.Folders.Add(new FolderDto { Id = "team", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "dina", Access = access });
        var shared = _library.Add("Customers by country", "SELECT 1;", folderId: "team");
        shared.Description = "For the weekly call";
        shared.Kind = ConnectionKinds.PostgreSql;
        _library.ActAnswer = r => r.Action == LibraryActions.Save ? new() { Status = status, Message = message } : null;
        var (tabs, flow) = await OpenAsync();
        var tab = (await flow.OpenAsync(tabs, shared.Id))!;
        Type(tab, Show(tab, "SELECT 1;"), "SELECT 1; -- my change");
        return (flow, tab, shared);
    }

    [Fact]
    public async Task A_save_with_view_access_only_offers_to_keep_the_changes_in_a_query_of_your_own()
    {
        var (flow, tab, shared) = await RefusedAsync(LibraryStatuses.Refused, "You have view access.", FolderAccessLevels.View);

        Assert.True(await flow.SaveAsync(tab).WaitAsync(Soon));

        var ask = Assert.Single(_dialogs.Confirms);
        Assert.Equal("library-cannot-save", ask.DialogId);
        Assert.Contains("a shared folder that you can only view", ask.Message);
        // The dialog may stand over another tab or page: it names the tab.
        Assert.Contains("Your changes to Customers by country are still in its tab.", ask.Message);
        Assert.Equal("Save to Saved queries…", ask.ConfirmLabel);
        // My queries first: the shared folder is not one of the places.
        var where = Assert.Single(_ask.SaveQuestions);
        Assert.Equal(("Customers by country", "My queries", "For the weekly call"), (where.Name, Assert.Single(where.Folders).Path, where.Description));
        var mine = _library.Queries.Single(q => q.Id != shared.Id);
        Assert.Equal(("SELECT 1; -- my change", ConnectionKinds.PostgreSql), (mine.SqlText, mine.Kind));
        Assert.Equal("SELECT 1;", shared.SqlText);
        Assert.Equal((mine.Id, false), (tab.Document.Library!.QueryId, tab.IsModified));
        Assert.Empty(_notifications.Sent);
    }

    [Fact]
    public async Task Not_keeping_a_refused_save_leaves_the_tab_as_it_was_and_can_be_asked_again()
    {
        var (flow, tab, shared) = await RefusedAsync(LibraryStatuses.Refused, "You have view access.", FolderAccessLevels.View);
        _dialogs.ConfirmAnswer = _ => false;

        Assert.False(await flow.SaveAsync(tab).WaitAsync(Soon));
        Assert.False(await flow.SaveAsync(tab).WaitAsync(Soon));

        Assert.Equal(2, _dialogs.Confirms.Count);
        Assert.Empty(_ask.SaveQuestions);
        Assert.Equal((shared.Id, "SELECT 1; -- my change", true), (tab.Document.Library!.QueryId, tab.Text, tab.IsModified));
        // The gate is free: the way through the menu still works.
        Assert.True(await flow.SaveToLibraryAsync(tab).WaitAsync(Soon));
    }

    /// <summary>Only the engine knows whether the caller can restore it, and from where: its sentence is shown.</summary>
    [Fact]
    public async Task A_save_to_a_query_that_is_gone_says_what_the_engine_knows_and_offers_to_keep_the_text()
    {
        var (flow, tab, _) = await RefusedAsync(LibraryStatuses.NotFound, "The engine's sentence.", FolderAccessLevels.Edit);

        Assert.True(await flow.SaveAsync(tab).WaitAsync(Soon));

        var ask = Assert.Single(_dialogs.Confirms);
        Assert.Equal("The engine's sentence. Your changes to Customers by country are still in its tab. To keep them, save them as a query of your own.", ask.Message);
        Assert.Equal("SELECT 1; -- my change", _library.Queries.Last().SqlText);
        Assert.False(tab.IsModified);
        Assert.Empty(_notifications.Sent);
    }

    [Fact]
    public async Task Any_other_refusal_is_said_as_the_engine_words_it()
    {
        var (flow, tab, _) = await RefusedAsync(LibraryStatuses.Refused, "The query is larger than 10 MB.", FolderAccessLevels.Edit);

        Assert.False(await flow.SaveAsync(tab));

        Assert.Empty(_dialogs.Confirms);
        Assert.Equal(("The query is larger than 10 MB.", NotificationKind.Error), Assert.Single(_notifications.Sent));
    }

    [Fact]
    public async Task Ctrl_S_on_an_unlinked_tab_still_downloads()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        Show(tab, "SELECT 1;");
        _dialogs.PromptAnswer = _ => "orders";

        Assert.True(await flow.SaveAsync(tab));

        Assert.Equal(("orders.sql", "SELECT 1;"), Assert.Single(_downloads.Files));
        Assert.Empty(_library.Requests);
    }

    [Fact]
    public async Task The_link_is_kept_in_the_tab_record_and_comes_back_after_a_reload()
    {
        var (tabs, flow) = await OpenAsync();
        Show(tabs.Active!, "SELECT 1;");
        await flow.SaveToLibraryAsync(tabs.Active!);
        await _store!.FlushAsync();

        var (reloaded, _) = await OpenAsync();

        var link = reloaded.Active!.Document.Library!;
        Assert.Equal(_library.Queries.Single().Id, link.QueryId);
        Assert.Equal(1, link.Version);
        Assert.Equal(FakeLibrary.RootId, link.FolderId);
    }

    // ── Conflicts ───────────────────────────────────────────────────────────────────────────────────────

    private async Task<(QueryTabs Tabs, LibraryEditorFlow Flow, QueryTab Tab, QueryDto Saved)> ConflictAsync()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        var editor = Show(tab, "SELECT 1;");
        await flow.SaveToLibraryAsync(tab);
        var saved = _library.Queries.Single();
        saved.Version = 3;   // saved twice meanwhile, from another tab
        editor.Value = "SELECT 'mine';";
        tab.Document.OnTextChanged(editor.Value);
        return (tabs, flow, tab, saved);
    }

    [Fact]
    public async Task A_conflict_asks_and_Cancel_saves_nothing()
    {
        var (_, flow, tab, saved) = await ConflictAsync();
        _ask.ConflictAnswer = LibraryConflictChoice.Cancel;

        Assert.False(await flow.SaveAsync(tab));

        var question = Assert.Single(_ask.Conflicts);
        Assert.Equal(1, question.OpenedVersion);
        Assert.Equal(3, question.CurrentVersion);
        Assert.Equal(1, tab.Document.Library!.Version);
        Assert.True(tab.IsModified);
        Assert.Equal(3, saved.Version);
    }

    [Fact]
    public async Task Save_mine_as_the_newest_version_forces_the_save()
    {
        var (_, flow, tab, saved) = await ConflictAsync();
        _ask.ConflictAnswer = LibraryConflictChoice.SaveAsNewest;

        Assert.True(await flow.SaveAsync(tab));

        var forced = _library.Sent<LibraryActionRequest>().Last();
        Assert.True(forced.Force);
        Assert.Equal(1, forced.BaseVersion);
        Assert.Equal("SELECT 'mine';", saved.SqlText);
        Assert.Equal(4, tab.Document.Library!.Version);
        Assert.False(tab.IsModified);
    }

    [Fact]
    public async Task Save_as_a_copy_makes_a_new_query_and_moves_the_tab_to_it()
    {
        var (_, flow, tab, saved) = await ConflictAsync();
        _ask.ConflictAnswer = LibraryConflictChoice.SaveAsCopy;

        Assert.True(await flow.SaveAsync(tab));

        var copy = _library.Queries.Single(q => q.Id != saved.Id);
        Assert.Equal("SQLQuery1 (copy)", copy.Name);
        Assert.Equal("SELECT 'mine';", copy.SqlText);
        Assert.Equal("SELECT 1;", saved.SqlText);
        Assert.Equal(copy.Id, tab.Document.Library!.QueryId);
        Assert.Equal("SQLQuery1 (copy)", tab.Name);
    }

    [Fact]
    public async Task The_conflict_question_says_who_saved_and_when_and_carries_both_texts()
    {
        var (_, flow, tab, saved) = await ConflictAsync();
        (saved.ModifiedBy, saved.SqlText) = ("Dawood Developer", "SELECT 'his';");

        await flow.SaveAsync(tab);

        var question = Assert.Single(_ask.Conflicts);
        Assert.Equal((3, "Dawood Developer", saved.ModifiedUtc, "SELECT 'his';"),
            (question.CurrentVersion, question.Newest!.ModifiedBy, question.Newest.ModifiedUtc, question.Newest.SqlText));
        Assert.Equal("SELECT 'mine';", question.Mine);
    }

    /// <summary>UI test 2026-12-29, LQ-31: the copy lost the description, and without a connection its link and its kind.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_copy_keeps_what_the_query_says_about_itself(bool connected)
    {
        var (_, flow, tab, saved) = await ConflictAsync();
        (saved.Description, saved.ConnectionRef, saved.Database, saved.Kind) = ("Morning check", "personal:pg", "sales", ConnectionKinds.PostgreSql);
        if (connected) Connect(tab, SaveNorthwind(), "Northwind");
        _ask.ConflictAnswer = LibraryConflictChoice.SaveAsCopy;

        Assert.True(await flow.SaveAsync(tab));

        var copy = _library.Queries.Single(q => q.Id != saved.Id);
        Assert.Equal("Morning check", copy.Description);
        Assert.Equal(connected ? ("personal:nw", "Northwind", ConnectionKinds.SqlServer) : ("personal:pg", "sales", ConnectionKinds.PostgreSql),
            (copy.ConnectionRef, copy.Database, copy.Kind));
    }

    [Fact]
    public void The_name_of_a_copy_keeps_its_ending_when_the_name_is_long()
    {
        Assert.Equal("Daily orders (copy)", LibraryEditorFlow.CopyName("Daily orders"));
        Assert.Equal(new string('x', 193) + " (copy)", LibraryEditorFlow.CopyName(new string('x', 200)));
        Assert.Equal(new string('x', 192) + " (copy)", LibraryEditorFlow.CopyName(new string('x', 192) + "\U0001F600"));   // never half a character
    }

    [Fact]
    public async Task A_query_deleted_while_the_conflict_is_answered_offers_to_keep_the_text()
    {
        var (_, flow, tab, saved) = await ConflictAsync();
        _ask.ConflictAnswer = LibraryConflictChoice.SaveAsNewest;
        _library.ActAnswer = r => r.Force ? new() { Status = LibraryStatuses.NotFound, Message = "Gone." } : null;
        _library.Deleted.Add(saved.Id);

        Assert.True(await flow.SaveAsync(tab).WaitAsync(Soon));

        Assert.Equal("library-cannot-save", Assert.Single(_dialogs.Confirms).DialogId);
        Assert.Null(Assert.Single(_ask.Conflicts).Newest);   // it could not be read: the question has the numbers only
        Assert.Equal("SELECT 'mine';", _library.Queries.Last().SqlText);
    }

    [Fact]
    public void The_conflict_dialog_names_who_saved_and_shows_the_two_texts_on_request()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var dialogs = new LibraryDialogs();
        _ctx.Services.AddSingleton<ILibraryDialogs>(dialogs);
        var host = _ctx.Render<LibraryDialogHost>();
        var at = new DateTimeOffset(2026, 12, 29, 19, 56, 0, TimeSpan.Zero);
        var answer = dialogs.AskConflictAsync(new LibraryConflictQuestion("Daily orders", 1, 3,
            new QueryDto { ModifiedBy = "داليا", ModifiedUtc = at, SqlText = "SELECT 1;\nSELECT 'hers';" }, "SELECT 1;\nSELECT 'mine';"));

        var message = host.WaitForElement("[data-testid=library-conflict-message]");
        var when = at.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal($"Daily orders was saved again after you opened it: version 3, saved by داليا on {when}, is newer than your version 1.",
            System.Text.RegularExpressions.Regex.Replace(message.TextContent, "\\s+", " ").Trim());
        Assert.Equal(new[] { "Daily orders", "داليا" }, message.QuerySelectorAll("[dir=auto]").Select(e => e.TextContent));
        Assert.Empty(host.FindAll("[data-testid=library-conflict-compare-view]"));

        var compare = host.Find("[data-testid=library-conflict-compare]");
        Assert.Equal("Compare the two texts", compare.TextContent.Trim());
        compare.Click();

        Assert.Contains("SELECT 'hers';", host.Find("[data-testid=text-compare-left]").TextContent);
        Assert.Contains("SELECT 'mine';", host.Find("[data-testid=text-compare-right]").TextContent);
        Assert.Contains("Version 3", host.Find("[data-testid=text-compare-left-label]").TextContent);
        Assert.Contains("Your tab", host.Find("[data-testid=text-compare-right-label]").TextContent);
        Assert.Equal("Hide the comparison", host.Find("[data-testid=library-conflict-compare]").TextContent.Trim());
        Assert.False(answer.IsCompleted);

        host.Find("[data-testid=library-conflict-compare]").Click();
        Assert.Empty(host.FindAll("[data-testid=library-conflict-compare-view]"));
    }

    /// <summary>UI test 2026-12-29, CB-4: without Team mode nobody has a name, and then the time was left out too.</summary>
    [Fact]
    public void The_conflict_dialog_says_when_also_without_a_name()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var dialogs = new LibraryDialogs();
        _ctx.Services.AddSingleton<ILibraryDialogs>(dialogs);
        var host = _ctx.Render<LibraryDialogHost>();
        var at = new DateTimeOffset(2026, 12, 29, 19, 56, 0, TimeSpan.Zero);
        _ = dialogs.AskConflictAsync(new LibraryConflictQuestion("Daily orders", 1, 3, new QueryDto { ModifiedUtc = at, SqlText = "SELECT 1;" }, "SELECT 2;"));

        var message = host.WaitForElement("[data-testid=library-conflict-message]");
        Assert.Equal($"Daily orders was saved again after you opened it: version 3, saved on {LocalTime.Stamp(at)}, is newer than your version 1.",
            System.Text.RegularExpressions.Regex.Replace(message.TextContent, "\\s+", " ").Trim());
    }

    /// <summary>RT-17: "version 3 is newer than your version 4" was said after a restored backup.</summary>
    [Fact]
    public void The_conflict_dialog_says_when_the_version_there_is_the_older_one()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var dialogs = new LibraryDialogs();
        _ctx.Services.AddSingleton<ILibraryDialogs>(dialogs);
        var host = _ctx.Render<LibraryDialogHost>();
        var at = new DateTimeOffset(2026, 12, 29, 19, 56, 0, TimeSpan.Zero);
        _ = dialogs.AskConflictAsync(new LibraryConflictQuestion("Daily orders", 4, 3,
            new QueryDto { ModifiedBy = "Dawood Developer", ModifiedUtc = at, SqlText = "SELECT 1;" }, "SELECT 2;"));

        var message = host.WaitForElement("[data-testid=library-conflict-message]");
        Assert.Equal($"Your tab holds version 4 of Daily orders, and Saved queries has version 3, saved by Dawood Developer on {LocalTime.Stamp(at)}. " +
                     "That is so after a backup was restored: the text in your tab may be the only copy.",
            System.Text.RegularExpressions.Regex.Replace(message.TextContent, "\\s+", " ").Trim());
        Assert.Equal("An older version is saved", host.Find("#library-conflict-title").TextContent);
        Assert.Contains("Save mine as the newest version: version 3 stays in Versions.", host.Find("[data-testid=library-conflict-dialog]").TextContent);
    }

    [Fact]
    public void The_conflict_dialog_focuses_Cancel_makes_no_save_the_default_and_Escape_cancels()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var dialogs = new LibraryDialogs();
        _ctx.Services.AddSingleton<ILibraryDialogs>(dialogs);
        var host = _ctx.Render<LibraryDialogHost>();
        var answer = dialogs.AskConflictAsync(new LibraryConflictQuestion("Daily orders", 1, 3));

        var dialog = host.WaitForElement("[data-testid=library-conflict-dialog]");
        Assert.Equal("dialog", dialog.GetAttribute("role"));
        Assert.Contains("version 3 is newer than your version 1", host.Find("[data-testid=library-conflict-message]").TextContent);
        // Cancel takes the focus on open; neither save button is a submit or primary-by-default Enter target.
        var cancelRef = host.Find("[data-testid=library-conflict-cancel]").GetAttribute("blazor:elementReference");
        var focused = _ctx.JSInterop.Invocations.Where(i => i.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase))
            .Select(i => i.Arguments.OfType<Microsoft.AspNetCore.Components.ElementReference>().FirstOrDefault().Id).ToList();
        Assert.Contains(cancelRef, focused);
        Assert.All(host.FindAll("[data-testid=library-conflict-dialog] button"), b => Assert.Equal("button", b.GetAttribute("type")));
        var order = host.FindAll("[data-testid=library-conflict-dialog] button").Select(b => b.GetAttribute("data-testid")).ToArray();
        Assert.Equal(new[] { "library-conflict-cancel", "library-conflict-copy", "library-conflict-newest" }, order);

        dialog.KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Escape" });

        Assert.Equal(LibraryConflictChoice.Cancel, answer.Result);
        host.WaitForAssertion(() => Assert.Empty(host.FindAll("[data-testid=library-conflict-dialog]")));
    }

    /// <summary>The question stood over the sign-in page and showed both texts to whoever was at the screen.</summary>
    [Fact]
    public void The_end_of_the_session_cancels_every_question_and_one_asked_after_it()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var dialogs = new LibraryDialogs();
        var bridge = new FakeEngineBridge();
        bridge.SetState(BridgeState.Open);
        _ctx.Services.AddSingleton<ILibraryDialogs>(dialogs);
        _ctx.Services.AddSingleton<IEngineBridge>(bridge);
        var host = _ctx.Render<LibraryDialogHost>();
        var conflict = dialogs.AskConflictAsync(new LibraryConflictQuestion("Daily orders", 1, 3, new QueryDto { SqlText = "SELECT 'his';" }, "SELECT 'mine';"));
        var next = dialogs.AskSaveAsync(new LibrarySaveQuestion("Save to Saved queries", "Other", new[] { new LibraryFolderChoice("root", "My queries") },
            "root", null, false, false, null, null));
        host.WaitForElement("[data-testid=library-conflict-compare]").Click();

        // The link alone is down: the page keeps the work, and the question.
        bridge.SetState(BridgeState.Reconnecting);
        Assert.NotEmpty(host.FindAll("[data-testid=library-conflict-dialog]"));

        bridge.SetState(BridgeState.SignInRequired);

        host.WaitForAssertion(() => Assert.Empty(host.FindAll("[role=dialog]")));
        Assert.Equal(LibraryConflictChoice.Cancel, conflict.Result);
        Assert.Null(next.Result);

        var late = dialogs.AskConflictAsync(new LibraryConflictQuestion("Daily orders", 1, 3));
        host.WaitForAssertion(() => Assert.True(late.IsCompleted));
        Assert.Equal(LibraryConflictChoice.Cancel, late.Result);
        Assert.Empty(host.FindAll("[role=dialog]"));

        bridge.SetState(BridgeState.Open);
        _ = dialogs.AskConflictAsync(new LibraryConflictQuestion("Daily orders", 1, 3));
        host.WaitForElement("[data-testid=library-conflict-dialog]");
    }

    [Theory]
    [InlineData("library-conflict-newest", LibraryConflictChoice.SaveAsNewest)]
    [InlineData("library-conflict-copy", LibraryConflictChoice.SaveAsCopy)]
    [InlineData("library-conflict-cancel", LibraryConflictChoice.Cancel)]
    public void Each_conflict_button_gives_its_answer(string button, LibraryConflictChoice expected)
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var dialogs = new LibraryDialogs();
        _ctx.Services.AddSingleton<ILibraryDialogs>(dialogs);
        var host = _ctx.Render<LibraryDialogHost>();
        var answer = dialogs.AskConflictAsync(new LibraryConflictQuestion("Daily orders", 1, 2));

        host.WaitForElement($"[data-testid={button}]").Click();

        Assert.Equal(expected, answer.Result);
    }

    [Fact]
    public void The_save_dialog_shows_its_defaults_and_answers_with_what_was_typed()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var dialogs = new LibraryDialogs();
        _ctx.Services.AddSingleton<ILibraryDialogs>(dialogs);
        var host = _ctx.Render<LibraryDialogHost>();
        var folders = new[] { new LibraryFolderChoice("root", "My queries"), new LibraryFolderChoice("f1", "My queries / Sales") };
        var answer = dialogs.AskSaveAsync(new LibrarySaveQuestion("Save to Saved queries", "SQLQuery4", folders, "root", null,
            CanLink: true, Link: true, LinkDescription: "Northwind dev — Northwind", LinkUnavailableReason: null));

        host.WaitForElement("[data-testid=library-save-dialog]");
        Assert.Equal("SQLQuery4", host.Find("[data-testid=library-save-name]").GetAttribute("value"));
        Assert.True(host.Find("[data-testid=library-save-link]").HasAttribute("checked"));
        Assert.Equal("Northwind dev — Northwind", host.Find("[data-testid=library-save-link-detail]").TextContent.Trim());
        Assert.Equal(new[] { "My queries", "My queries / Sales" }, host.FindAll("[data-testid=library-save-folder] option").Select(o => o.TextContent));

        host.Find("[data-testid=library-save-name]").Input("Daily orders");
        host.Find("[data-testid=library-save-folder]").Change("f1");
        host.Find("[data-testid=library-save-description]").Input("Morning check");
        host.Find("[data-testid=library-save-link]").Change(false);
        host.Find("[data-testid=library-save-confirm]").Click();

        Assert.Equal(new LibrarySaveAnswer("Daily orders", "f1", "Morning check", false), answer.Result);
    }

    [Fact]
    public void The_save_dialog_refuses_an_empty_name_and_Cancel_answers_nothing()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var dialogs = new LibraryDialogs();
        _ctx.Services.AddSingleton<ILibraryDialogs>(dialogs);
        var host = _ctx.Render<LibraryDialogHost>();
        var answer = dialogs.AskSaveAsync(new LibrarySaveQuestion("Save to Saved queries", "SQLQuery4",
            new[] { new LibraryFolderChoice("root", "My queries") }, "root", null, false, false, null, "Connect the tab to link its connection."));

        host.WaitForElement("[data-testid=library-save-name]").Input("   ");
        Assert.True(host.Find("[data-testid=library-save-confirm]").HasAttribute("disabled"));
        Assert.True(host.Find("[data-testid=library-save-link]").HasAttribute("disabled"));
        Assert.Equal("Connect the tab to link its connection.", host.Find("[data-testid=library-save-link-detail]").TextContent.Trim());

        host.Find("[data-testid=library-save-cancel]").Click();

        Assert.Null(answer.Result);
    }

    // ── UI test 2026-12-29, LQ-9: the way to the dialog on a slow link ──────────────────────────────────

    [Fact]
    public async Task The_save_question_brings_the_names_already_saved_without_the_deleted_ones()
    {
        var (tabs, flow) = await OpenAsync();
        _library.Add("Top customers", "SELECT 1;");
        _library.Deleted.Add(_library.Add("Old orders", "SELECT 2;").Id);
        Show(tabs.Active!, "SELECT 3;");

        await flow.SaveToLibraryAsync(tabs.Active!);

        Assert.Equal(new[] { "Top customers" }, Assert.Single(_ask.SaveQuestions).Existing.Select(q => q.Name));
        Assert.Single(_library.Sent<LibraryRequest>());   // read once
    }

    /// <summary>The folders were read first, and what was typed until then went into the SQL text.</summary>
    [Fact]
    public async Task The_save_question_is_asked_before_the_folders_are_read_and_once_for_each_tab()
    {
        var (tabs, flow) = await OpenAsync();
        var a = tabs.Active!;
        Show(a, "SELECT 'a';");
        var b = (await tabs.NewAsync(null))!;
        var gate = _library.Gate = new TaskCompletionSource();

        var first = flow.SaveToLibraryAsync(a);
        Assert.Equal("SQLQuery1", Assert.Single(_ask.Opened).Name);
        Assert.False(await flow.SaveToLibraryAsync(a).WaitAsync(Soon));   // the same press again
        var other = flow.SaveToLibraryAsync(b);
        Assert.Equal(new[] { "SQLQuery1", "SQLQuery2" }, _ask.Opened.Select(q => q.Name));

        gate.SetResult();
        Assert.True(await first.WaitAsync(Soon));
        Assert.True(await other.WaitAsync(Soon));
        Assert.Equal("SELECT 'a';", _library.Queries.Single(q => q.Name == "SQLQuery1").SqlText);

        // And the next one asks again.
        Assert.True(await flow.SaveToLibraryAsync(a).WaitAsync(Soon));
        Assert.Equal(3, _ask.Opened.Count);
    }

    [Fact]
    public async Task A_library_that_cannot_be_read_is_said_in_the_dialog()
    {
        var (tabs, flow) = await OpenAsync();
        Show(tabs.Active!, "SELECT 1;");
        _library.ReadAnswer = _ => new LibraryResponse { Ok = false, Message = "Can't reach the AKML server." };

        Assert.False(await flow.SaveToLibraryAsync(tabs.Active!).WaitAsync(Soon));

        Assert.Equal("Can't reach the AKML server.", Assert.Single(_ask.SaveQuestions).ReadError);
        Assert.Empty(_notifications.Sent);
    }

    /// <summary>The tab was not linked yet when Ctrl+S was pressed, so it asked for the name of a file to download.</summary>
    [Fact]
    public async Task Ctrl_S_while_the_first_save_to_the_library_is_on_its_way_saves_to_that_query()
    {
        var slow = new SlowLibrary(_library);
        var (tabs, flow) = await OpenAsync(slow);
        var tab = tabs.Active!;
        var text = Show(tab, "SELECT 1;");

        var first = flow.SaveToLibraryAsync(tab);
        await WaitForAsync(() => slow.Held.Count == 1);
        text.Value = tab.Text = "SELECT 1; -- typed on";
        var second = flow.SaveAsync(tab);
        slow.Held.Dequeue().SetResult();
        Assert.True(await first.WaitAsync(Soon));
        await WaitForAsync(() => slow.Held.Count == 1);
        slow.Held.Dequeue().SetResult();

        Assert.True(await second.WaitAsync(Soon));
        Assert.Equal((2, "SELECT 1; -- typed on"), (_library.Queries.Single().Version, _library.Queries.Single().SqlText));
        Assert.Empty(_dialogs.Prompts);
        Assert.Empty(_downloads.Files);
    }

    [Fact]
    public async Task Ctrl_S_after_a_first_save_that_failed_does_not_download_either()
    {
        var slow = new SlowLibrary(_library);
        var (tabs, flow) = await OpenAsync(slow);
        Show(tabs.Active!, "SELECT 1;");
        _library.ActAnswer = _ => new LibraryActionResponse { Ok = false, Message = "Can't reach the AKML server." };

        var first = flow.SaveToLibraryAsync(tabs.Active!);
        await WaitForAsync(() => slow.Held.Count == 1);
        var second = flow.SaveAsync(tabs.Active!);
        slow.Held.Dequeue().SetResult();

        Assert.False(await first.WaitAsync(Soon));
        Assert.False(await second.WaitAsync(Soon));
        Assert.Equal("Can't reach the AKML server.", _ask.SaveQuestions[^1].Problem);   // it was said once, in the dialog that came back
        Assert.Empty(_notifications.Sent);
        Assert.Empty(_dialogs.Prompts);
    }

    /// <summary>The dialog closed with the press of Save, and the name and the description went with it when the engine refused.</summary>
    [Fact]
    public async Task A_new_query_that_could_not_be_saved_comes_back_with_what_was_typed_and_why()
    {
        const string gone = "The saved query or folder was deleted, or you no longer have access to it.";
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        Show(tab, "SELECT 42;");
        _library.Folders.Add(new FolderDto { Id = "team", Name = "Team reports", OwnerUserId = "me" });
        _ask.SaveAnswer = q => new LibrarySaveAnswer("The answer", "team", "Why it is 42", q.Link);
        _library.ActAnswer = a =>
        {
            if (a.FolderId != "team") return null;
            _library.Folders.RemoveAll(f => f.Id == "team");   // deleted by somebody else while the dialog was open
            return new LibraryActionResponse { Ok = false, Status = LibraryStatuses.NotFound, Message = gone };
        };
        _ask.SecondAnswer = q => new LibrarySaveAnswer(q.Name, q.FolderId!, q.Description, q.Link);

        Assert.True(await flow.SaveToLibraryAsync(tab).WaitAsync(Soon));

        var back = _ask.SaveQuestions[^1];
        Assert.Equal(("The answer", "Why it is 42", gone, FakeLibrary.RootId), (back.Name, back.Description, back.Problem, back.FolderId));
        Assert.Equal(("The answer", "Why it is 42"), (_ask.Opened[^1].Name, _ask.Opened[^1].Description));   // before the folders are read
        var saved = _library.Queries.Single();
        Assert.Equal(("The answer", "Why it is 42", "SELECT 42;"), (saved.Name, saved.Description, saved.SqlText));
        Assert.Equal(saved.Id, tab.Document.Library!.QueryId);
        Assert.Empty(_notifications.Sent);
    }

    // ── LN-2: the answer to a save is late ──────────────────────────────────────────────────────────────

    private async Task NoticeAsync(string? expected)
    {
        for (var until = DateTime.UtcNow + Soon; _status.Notice != expected && DateTime.UtcNow < until;) await Task.Delay(20);
        Assert.Equal(expected, _status.Notice);
    }

    [Fact]
    public async Task A_save_that_takes_long_says_so_and_so_does_a_second_press()
    {
        var lossy = new LossyLibrary(_library);
        var (tabs, flow) = await OpenAsync(lossy);
        var tab = tabs.Active!;
        Show(tab, "SELECT 42;");
        _ask.SaveAnswer = q => new LibrarySaveAnswer("The answer", q.FolderId!, null, false);
        lossy.Slow = new TaskCompletionSource();

        var first = flow.SaveToLibraryAsync(tab);
        await NoticeAsync("Saving “The answer”…");
        Assert.False(await flow.SaveToLibraryAsync(tab).WaitAsync(Soon));   // it would make a second one
        Assert.Equal("Still saving “The answer”…", _status.Notice);
        var ctrlS = flow.SaveAsync(tab);
        lossy.Slow.SetResult();

        Assert.True(await first.WaitAsync(Soon));
        Assert.True(await ctrlS.WaitAsync(Soon));
        Assert.Equal("Saved The answer to Saved queries.", _status.Notice);
        Assert.Single(_library.Queries);
        Assert.Single(_ask.SaveQuestions);
    }

    [Fact]
    public async Task A_save_whose_answer_never_came_is_not_on_its_way_any_more()
    {
        var query = _library.Add("Daily", "SELECT 1;");
        var lossy = new LossyLibrary(_library);
        var (tabs, flow) = await OpenAsync(lossy);
        var tab = (await flow.OpenAsync(tabs, query.Id))!;
        Show(tab, "SELECT 2;");
        (lossy.Slow, lossy.Lose) = (new TaskCompletionSource(), 1);

        var save = flow.SaveAsync(tab);
        await NoticeAsync("Saving “Daily”…");
        lossy.Slow.SetResult();

        Assert.False(await save.WaitAsync(Soon));
        Assert.Null(_status.Notice);
    }

    // ── LN-1: the answer to a save was lost ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true, "SELECT 42;", 1)]
    [InlineData(true, "SELECT 43;", 2)]    // changed before the second press: the same query, its next version
    [InlineData(false, "SELECT 42;", 1)]   // the first one never arrived
    public async Task Saving_a_new_query_again_after_a_lost_answer_makes_one_query(bool reached, string textThen, int version)
    {
        var lossy = new LossyLibrary(_library) { Lose = 1, Reaches = reached };
        var (tabs, flow) = await OpenAsync(lossy);
        var tab = tabs.Active!;
        var editor = Show(tab, "SELECT 42;");
        _library.Add("The answer", "SELECT 42;");   // there before, with the same name and text: not the one that was lost
        _ask.SaveAnswer = q => new LibrarySaveAnswer("The answer", q.FolderId!, "Why", q.Link);
        _ask.SecondAnswer = q =>
        {
            editor.Value = textThen;
            return new LibrarySaveAnswer(q.Name, q.FolderId!, q.Description, q.Link);
        };

        Assert.True(await flow.SaveToLibraryAsync(tab).WaitAsync(Soon));

        var back = _ask.SaveQuestions[^1];
        Assert.Equal(reached, back.Saved);
        Assert.StartsWith(reached ? "The answer was saved before the connection was lost." : "The connection was lost before the query was saved.", back.Problem);
        Assert.StartsWith(LostAnswer.Text, _ask.Opened[^1].Problem);        // until the list is read
        Assert.Equal(1, back.Existing.Count(q => q.Name == "The answer"));   // "Saving keeps both" is about the other one only
        Assert.Equal(2, _library.Queries.Count);
        var saved = _library.Queries[^1];
        Assert.Equal((saved.Id, version), (tab.Document.Library!.QueryId, tab.Document.Library.Version));
        Assert.Equal((textThen, version, "Why"), (saved.SqlText, saved.Version, saved.Description));
        Assert.False(tab.IsModified);
        Assert.Equal("Saved The answer to Saved queries.", _status.Notice);
    }

    /// <summary>The dialog was closed, and the shortcut pressed again later.</summary>
    [Fact]
    public async Task A_save_begun_anew_after_a_lost_answer_goes_on_with_the_first_too()
    {
        var lossy = new LossyLibrary(_library) { Lose = 1 };
        var (tabs, flow) = await OpenAsync(lossy);
        Show(tabs.Active!, "SELECT 42;");
        var folder = _library.AddFolder("Sales");
        _ask.SaveAnswer = q => new LibrarySaveAnswer("The answer", folder.Id, "Why", q.Link);   // not the tab's name, nor the first folder
        Assert.False(await flow.SaveToLibraryAsync(tabs.Active!).WaitAsync(Soon));
        _ask.SecondAnswer = q => new LibrarySaveAnswer(q.Name, q.FolderId!, q.Description, q.Link);   // Save, with nothing typed

        Assert.True(await flow.SaveToLibraryAsync(tabs.Active!).WaitAsync(Soon));

        var saved = _library.Queries.Single();
        Assert.Equal(saved.Id, tabs.Active!.Document.Library!.QueryId);
        Assert.Equal(("The answer", folder.Id, "Why"), (saved.Name, saved.FolderId, saved.Description));
    }

    /// <summary>While the library cannot say whether the first is there, a second is not sent.</summary>
    [Fact]
    public async Task Nothing_is_sent_again_while_the_library_cannot_be_read()
    {
        var lossy = new LossyLibrary(_library) { Lose = 1 };
        var (tabs, flow) = await OpenAsync(lossy);
        Show(tabs.Active!, "SELECT 42;");
        _ask.SecondAnswer = q =>
        {
            lossy.Down = true;
            _ask.SecondAnswer = _ => null;
            return new LibrarySaveAnswer(q.Name, q.FolderId!, null, q.Link);
        };

        Assert.False(await flow.SaveToLibraryAsync(tabs.Active!).WaitAsync(Soon));

        Assert.Single(_library.Sent<LibraryActionRequest>());
        Assert.StartsWith(LostAnswer.Text, _ask.Opened[^1].Problem);
    }

    [Theory]
    [InlineData("SELECT 2;", 2)]   // pressed again as it was
    [InlineData("SELECT 3;", 3)]   // typed on: no "Saved meanwhile" about one's own save
    [InlineData("SELECT 1;", 3)]   // taken back: the library holds the text of the lost save, so this is a change too
    public async Task Saving_back_again_after_a_lost_answer_goes_on_from_the_lost_save(string textThen, int version)
    {
        var saved = _library.Add("Daily orders", "SELECT 1;");
        var lossy = new LossyLibrary(_library) { Lose = 1 };
        var shown = new NotificationService();
        var (tabs, flow) = await OpenAsync(lossy, shown);
        var tab = (await flow.OpenAsync(tabs, saved.Id))!;
        var editor = Show(tab, "SELECT 2;");

        Assert.False(await flow.SaveAsync(tab).WaitAsync(Soon));
        Assert.Equal("The connection was lost before the AKML server answered. The changes to Daily orders may have been saved. Save again to be sure.",
            shown.Visible.Single().Text);
        editor.Value = textThen;
        tab.Document.OnTextChanged(textThen);

        Assert.True(await flow.SaveAsync(tab).WaitAsync(Soon));

        Assert.Empty(_ask.Conflicts);
        Assert.Equal((version, textThen), (saved.Version, saved.SqlText));
        Assert.Equal(version, tab.Document.Library!.Version);
        Assert.Equal($"Saved Daily orders (version {version}).", _status.Notice);
        Assert.Empty(shown.Visible);   // the message about the first press is over
    }

    /// <summary>Somebody else's version after the lost one is still a question.</summary>
    [Fact]
    public async Task A_version_of_somebody_else_after_a_lost_answer_is_still_a_conflict()
    {
        var saved = _library.Add("Daily orders", "SELECT 1;");
        var lossy = new LossyLibrary(_library) { Lose = 1 };
        var (tabs, flow) = await OpenAsync(lossy);
        var tab = (await flow.OpenAsync(tabs, saved.Id))!;
        Show(tab, "SELECT 2;");
        await flow.SaveAsync(tab).WaitAsync(Soon);
        saved.SqlText = "SELECT 'theirs';";
        saved.Version++;

        Assert.False(await flow.SaveAsync(tab).WaitAsync(Soon));

        Assert.Single(_ask.Conflicts);
        Assert.Equal("SELECT 'theirs';", saved.SqlText);
    }

    // ── LQ-5: the list was closed while the query was on its way ────────────────────────────────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // it is open in a tab already, which would come to the front
    public async Task A_query_whose_opening_was_taken_back_opens_and_shows_nothing(bool openAlready)
    {
        var (tabs, flow) = await OpenAsync();
        var q = _library.Add("Daily orders", "SELECT 1;");
        if (openAlready) await flow.OpenAsync(tabs, q.Id);
        var mine = await tabs.NewAsync(null);
        Show(mine!, "SELECT 'mine';");
        var before = tabs.Tabs.Count;
        if (openAlready) { q.SqlText = "SELECT 2;"; q.Version = 2; }
        var gate = _library.Gate = new TaskCompletionSource();
        var closed = new CancellationTokenSource();

        var first = flow.OpenAsync(tabs, q.Id, cancel: closed.Token);
        closed.Cancel();
        var again = flow.OpenAsync(tabs, q.Id);   // picked again in a new list: not the one that was taken back
        Assert.NotSame(first, again);
        _library.Gate = null;
        gate.SetResult();

        Assert.Null(await first.WaitAsync(Soon));
        Assert.Equal("Daily orders", (await again.WaitAsync(Soon))!.Name);
        Assert.Equal(openAlready ? before : before + 1, tabs.Tabs.Count);
    }

    [Fact]
    public async Task A_taken_back_opening_leaves_the_active_tab_and_the_text_of_the_open_one()
    {
        var (tabs, flow) = await OpenAsync();
        var q = _library.Add("Daily orders", "SELECT 1;");
        var open = await flow.OpenAsync(tabs, q.Id);
        var mine = await tabs.NewAsync(null);
        (q.SqlText, q.Version) = ("SELECT 2;", 2);
        var gate = _library.Gate = new TaskCompletionSource();
        var closed = new CancellationTokenSource();

        var opening = flow.OpenAsync(tabs, q.Id, cancel: closed.Token);
        closed.Cancel();
        gate.SetResult();

        Assert.Null(await opening.WaitAsync(Soon));
        Assert.Same(mine, tabs.Active);
        Assert.Equal("SELECT 1;", open!.Text);
    }

    // ── Save as ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Save_as_on_a_linked_tab_offers_the_library_or_a_download()
    {
        var (tabs, flow) = await OpenAsync();
        var tab = tabs.Active!;
        Show(tab, "SELECT 1;");
        await flow.SaveToLibraryAsync(tab);
        _dialogs.ChooseAnswer = _ => DialogChoice.Alternate;
        _dialogs.PromptAnswer = _ => "export";

        Assert.True(await flow.SaveAsAsync(tab));

        var ask = _dialogs.Confirms.Single(c => c.DialogId == "library-saveas");
        Assert.Equal("To Saved queries…", ask.ConfirmLabel);
        Assert.Equal("Download .sql…", ask.AlternateLabel);
        Assert.Equal("export.sql", Assert.Single(_downloads.Files).Name);
        Assert.NotNull(tab.Document.Library);   // a download keeps the link
    }

    [Fact]
    public async Task Save_as_on_an_unlinked_tab_is_the_download_as_before()
    {
        var (tabs, flow) = await OpenAsync();
        Show(tabs.Active!, "SELECT 1;");
        _dialogs.PromptAnswer = _ => "plain";

        Assert.True(await flow.SaveAsAsync(tabs.Active!));

        Assert.DoesNotContain(_dialogs.Confirms, c => c.DialogId == "library-saveas");
        Assert.Equal("plain.sql", Assert.Single(_downloads.Files).Name);
    }

    // ── Open ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Opening_a_saved_query_links_the_tab_and_binds_its_connection_and_database()
    {
        var (tabs, flow) = await OpenAsync();
        var row = SaveNorthwind();
        var saved = _library.Add("Daily orders", "SELECT * FROM dbo.Orders;", connectionRef: "personal:" + row.Id, database: "Sales");

        var tab = await flow.OpenAsync(tabs, saved.Id);

        Assert.NotNull(tab);
        Assert.Same(tab, tabs.Active);
        Assert.Equal("Daily orders", tab!.Name);
        Assert.Equal("SELECT * FROM dbo.Orders;", tab.Text);
        Assert.Equal(saved.Id, tab.Document.Library!.QueryId);
        Assert.Equal("localhost", tab.Session.Binding!.Server);
        Assert.Equal("Sales", tab.Session.Binding.Database);
        Assert.True(tab.Session.NeedsReattach);   // connects when shown: Windows authentication needs no password
        Assert.Null(_status.Notice);
    }

    [Theory]
    [InlineData("shared:nw")]
    [InlineData("personal:shared:nw")]
    public async Task A_shared_link_reopens_the_granted_connection_and_saves_its_canonical_reference(string reference)
    {
        var (tabs, flow) = await OpenAsync();
        var row = SaveNorthwind();
        row.SharedConnectionId = "nw";
        row.Id = "shared:nw";
        var saved = _library.Add("Report", "SELECT 1;", connectionRef: reference, database: "Sales");
        var tab = await flow.OpenAsync(tabs, saved.Id);
        Assert.Equal("nw", tab!.Session.Binding?.SharedConnectionId);
        Assert.Equal("Sales", tab.Session.Binding!.Database);
        Connect(tab, row, "Sales");
        Assert.True(await flow.SaveToLibraryAsync(tab));
        Assert.Equal("shared:nw", _library.Sent<LibraryActionRequest>().Single().ConnectionRef);
    }

    [Fact]
    public async Task A_query_whose_connection_cannot_be_used_opens_without_one_and_says_so()
    {
        var (tabs, flow) = await OpenAsync();
        var row = SaveNorthwind();
        var saved = _library.Add("Daily orders", "SELECT 1;", connectionRef: "personal:" + row.Id, database: "Sales", connectionUsable: false);

        var tab = await flow.OpenAsync(tabs, saved.Id);

        Assert.Null(tab!.Session.Binding);
        Assert.False(tab.Session.IsConnected);
        Assert.Equal(("Opened without a connection: Northwind dev was deleted, or you do not have access to it. Connect the tab to run the query.", NotificationKind.Warning),
            Assert.Single(_notifications.Sent));
        Assert.Null(_status.Notice);   // UI test 2026-12-29, LQ-33: the status bar cut it off
    }

    /// <summary>The user may never have had it (a shared connection without a grant, a colleague's own one), and the name is not theirs to know;
    /// or it is gone for everybody, the administrator who deleted it included.</summary>
    [Theory]
    [InlineData("shared:x", "Sales", "the connection it is linked to (database Sales) was deleted, or you do not have access to it")]
    [InlineData("shared:x", null, "the connection it is linked to was deleted, or you do not have access to it")]
    [InlineData("personal:gone", "Sales", "the connection it is linked to is not one of your saved connections (database Sales)")]
    public async Task A_query_whose_connection_the_user_does_not_have_opens_without_one_and_does_not_say_it_was_taken_away(string reference, string? database, string expected)
    {
        var (tabs, flow) = await OpenAsync();
        var saved = _library.Add("Daily orders", "SELECT 1;", connectionRef: reference, database: database, connectionUsable: false);

        var tab = await flow.OpenAsync(tabs, saved.Id);

        Assert.Null(tab!.Session.Binding);
        Assert.Equal(($"Opened without a connection: {expected}. Connect the tab to run the query.", NotificationKind.Warning), Assert.Single(_notifications.Sent));
    }

    [Fact]
    public async Task A_query_with_no_link_opens_like_History_on_the_active_connection()
    {
        var (tabs, flow) = await OpenAsync();
        var first = tabs.Active!;
        Show(first, "SELECT 'busy';");
        Connect(first, SaveNorthwind(), "Northwind");
        var saved = _library.Add("Scratch", "SELECT 1;");

        var tab = await flow.OpenAsync(tabs, saved.Id);

        Assert.NotSame(first, tab);
        Assert.Equal("Northwind", tab!.Session.Binding!.Database);
        Assert.Null(_status.Notice);
    }

    [Fact]
    public async Task A_query_already_open_in_a_linked_tab_shows_that_tab()
    {
        var (tabs, flow) = await OpenAsync();
        var saved = _library.Add("Daily orders", "SELECT 1;");
        var first = await flow.OpenAsync(tabs, saved.Id);
        Show(first!, "SELECT 1; -- edited");
        await tabs.NewAsync(first);

        var again = await flow.OpenAsync(tabs, saved.Id);

        Assert.Same(first, again);
        Assert.Same(first, tabs.Active);
        Assert.Equal(2, tabs.Tabs.Count);
        Assert.Equal("SELECT 1; -- edited", first!.Text);
        Assert.True(first.IsModified);
        Assert.Empty(_dialogs.Confirms);   // the same version: nothing to ask
        Assert.Null(_status.Notice);
    }

    // ── Open, already open, saved again meanwhile (UI test 2026-12-29, LQ-1) ────────────────────────────────

    private async Task<(QueryTabs Tabs, LibraryEditorFlow Flow, QueryTab Tab, Text Editor, QueryDto Saved)> StaleAsync(string typed = "")
    {
        var (tabs, flow) = await OpenAsync();
        var saved = _library.Add("Recent orders", "SELECT 'one';");
        var tab = (await flow.OpenAsync(tabs, saved.Id))!;
        var editor = Show(tab, "SELECT 'one';");
        if (typed.Length > 0) Type(tab, editor, typed);
        await tabs.NewAsync(tab);
        saved.SqlText = "SELECT 'three';";
        saved.Version = 3;
        saved.Name = "Newest orders";
        saved.ModifiedBy = "Dawood Developer";
        return (tabs, flow, tab, editor, saved);
    }

    [Fact]
    public async Task Opening_a_query_saved_meanwhile_loads_the_newer_text_into_its_unchanged_tab()
    {
        var (tabs, flow, tab, editor, saved) = await StaleAsync();
        tab.Findings = new CodeAnalysisResponse();

        var again = await flow.OpenAsync(tabs, saved.Id);

        Assert.Same(tab, again);
        Assert.Same(tab, tabs.Active);
        Assert.Equal(2, tabs.Tabs.Count);
        Assert.Equal("SELECT 'three';", tab.Text);
        Assert.Equal("SELECT 'three';", editor.Value);
        Assert.Equal((3, "Newest orders", false), (tab.Document.Library!.Version, tab.Name, tab.IsModified));
        Assert.Null(tab.Findings);   // they belong to the old text
        // A message, not the status bar, which cut it off: it is the only sign that the text was replaced.
        Assert.Equal(("Loaded version 3 of Newest orders, saved meanwhile by Dawood Developer.", NotificationKind.Info), Assert.Single(_notifications.Sent));
        Assert.Empty(_dialogs.Confirms);

        // A change made now is saved from that version, without a conflict.
        Type(tab, editor, "SELECT 'four';");
        Assert.True(await flow.SaveAsync(tab));
        Assert.Empty(_ask.Conflicts);
    }

    /// <summary>The tab's own save was answered after the library had read the query for Open.</summary>
    [Fact]
    public async Task An_open_that_read_an_older_version_than_the_tab_holds_changes_nothing()
    {
        var (tabs, flow, tab, editor, saved) = await StaleAsync();
        editor.Value = tab.Text = "SELECT 'four';";
        await tab.Document.LinkAsync(new LibraryLink(saved.Id, 4, saved.FolderId), "Newest orders", "SELECT 'four';");

        Assert.Same(tab, await flow.OpenAsync(tabs, saved.Id));

        Assert.Equal(("SELECT 'four';", "SELECT 'four';", 4), (tab.Text, editor.Value, tab.Document.Library!.Version));
        Assert.Same(tab, tabs.Active);
    }

    [Fact]
    public async Task Opening_a_query_saved_meanwhile_asks_before_it_touches_unsaved_changes_and_keeps_them_by_default()
    {
        var (tabs, flow, tab, editor, saved) = await StaleAsync("SELECT 'mine';");
        _dialogs.ConfirmAnswer = _ => false;

        Assert.Same(tab, await flow.OpenAsync(tabs, saved.Id));

        var ask = Assert.Single(_dialogs.Confirms);
        Assert.Equal("library-newer", ask.DialogId);
        Assert.Contains("version 3, saved by Dawood Developer", ask.Message);
        Assert.Contains("version 1", ask.Message);
        Assert.True(ask.Destructive);
        Assert.Equal("Load version 3", ask.ConfirmLabel);
        Assert.Equal("Keep my changes", ask.CancelLabel);
        Assert.Same(tab, tabs.Active);
        Assert.Equal(("SELECT 'mine';", "SELECT 'mine';"), (tab.Text, editor.Value));
        Assert.True(tab.IsModified);
        Assert.Equal(1, tab.Document.Library!.Version);   // so a save still asks what to do with version 3
    }

    /// <summary>A double click on Open: one read, one question, one answer for both.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_second_Open_while_the_first_runs_is_the_same_Open(bool alreadyOpen)
    {
        var slow = new SlowLibrary(_library);
        var (tabs, flow) = await OpenAsync(slow);
        var saved = _library.Add("Recent orders", "SELECT 'one';");
        QueryTab? tab = null;
        if (alreadyOpen)
        {
            tab = await flow.OpenAsync(tabs, saved.Id);
            Type(tab!, Show(tab!, "SELECT 'one';"), "SELECT 'mine';");
            (saved.SqlText, saved.Version) = ("SELECT 'two';", 2);
        }
        slow.HoldReads = true;
        _library.Requests.Clear();

        var first = flow.OpenAsync(tabs, saved.Id);
        var second = flow.OpenAsync(tabs, saved.Id);
        await WaitForAsync(() => slow.Held.Count > 0);
        while (slow.Held.TryDequeue(out var held)) held.SetResult();

        var shown = await first.WaitAsync(Soon);
        Assert.Same(shown, await second.WaitAsync(Soon));
        if (alreadyOpen) Assert.Same(tab, shown);
        Assert.Single(tabs.Tabs, t => t.Document.Library?.QueryId == saved.Id);
        Assert.Single(_library.Sent<LibraryRequest>());
        Assert.Equal(alreadyOpen ? 1 : 0, _dialogs.Confirms.Count);

        // The next one is a new Open.
        slow.HoldReads = false;
        await flow.OpenAsync(tabs, saved.Id);
        Assert.Equal(2, _library.Sent<LibraryRequest>().Count());
    }

    /// <summary>The save of the tab is asking about the same newer version: one question at a time, and Open reads the tab after it.</summary>
    [Fact]
    public async Task An_Open_waits_for_the_save_of_the_tab_that_is_still_on_its_way()
    {
        var slow = new SlowLibrary(_library);
        var (tabs, flow) = await OpenAsync(slow);
        var saved = _library.Add("Recent orders", "SELECT 'one';");
        var tab = (await flow.OpenAsync(tabs, saved.Id))!;
        Type(tab, Show(tab, "SELECT 'one';"), "SELECT 'mine';");
        (saved.SqlText, saved.Version) = ("SELECT 'his';", 2);
        _ask.ConflictAnswer = LibraryConflictChoice.SaveAsNewest;

        var save = flow.SaveAsync(tab);
        var open = flow.OpenAsync(tabs, saved.Id);
        Assert.False(open.IsCompleted);
        slow.Held.Dequeue().SetResult();              // the conflict
        await WaitForAsync(() => slow.Held.Count == 1);
        slow.Held.Dequeue().SetResult();              // the forced save

        Assert.True(await save.WaitAsync(Soon));
        Assert.Same(tab, await open.WaitAsync(Soon));
        Assert.Single(_ask.Conflicts);
        Assert.Empty(_dialogs.Confirms);
        Assert.Equal(("SELECT 'mine';", 3, false), (tab.Text, tab.Document.Library!.Version, tab.IsModified));
    }

    /// <summary>A rename makes no version. The tab came to the front under the old name, as if another query had been opened.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Opening_a_renamed_query_gives_its_tab_the_new_name_and_keeps_its_text(bool modified, bool newer)
    {
        var (tabs, flow) = await OpenAsync();
        var team = _library.AddFolder("Team");
        var saved = _library.Add("Rep", "SELECT 1;");
        var tab = (await flow.OpenAsync(tabs, saved.Id))!;
        var text = modified ? "SELECT 'mine';" : "SELECT 1;";
        var editor = Show(tab, text);
        (saved.Name, saved.FolderId) = ("Rep new", team.Id);
        if (newer) (saved.SqlText, saved.Version) = ("SELECT 2;", 2);
        _dialogs.ConfirmAnswer = _ => false;   // Keep my changes

        Assert.Same(tab, await flow.OpenAsync(tabs, saved.Id));

        Assert.Equal(("Rep new", team.Id, 1), (tab.Name, tab.Document.Library!.FolderId, tab.Document.Library.Version));
        Assert.Equal((text, text, modified), (tab.Text, editor.Value, tab.IsModified));
        Assert.Equal(newer ? 1 : 0, _dialogs.Confirms.Count);
    }

    /// <summary>On Saved queries after a reload no editor holds the text: the tab must not come out as "no changes".</summary>
    [Fact]
    public async Task After_a_reload_a_renamed_query_leaves_the_unsaved_changes_of_its_tab_marked()
    {
        var saved = _library.Add("Rep", "SELECT 1;");
        _store = new EditorSessionStore(_db);
        await _store.SaveSetAsync(new EditorTabSetRecord { Order = { "t1" }, ActiveId = "t1", NextDefaultNumber = 2 });
        await _store.SaveTabAsync("t1", new EditorSessionRecord
        {
            TabId = "t1", DocumentText = "SELECT 'mine';", DocumentName = "Rep", IsModified = true, SessionKey = "k",
            LibraryQueryId = saved.Id, LibraryVersion = 1, LibraryFolderId = saved.FolderId,
        });
        await _store.FlushAsync();
        var (tabs, flow) = await OpenAsync();
        saved.Name = "Rep new";

        var tab = (await flow.OpenAsync(tabs, saved.Id))!;

        Assert.Equal(("t1", "Rep new", "SELECT 'mine';", true), (tab.Id, tab.Name, tab.Text, tab.IsModified));
    }

    [Fact]
    public async Task Ctrl_S_without_changes_takes_the_new_name_of_a_renamed_query()
    {
        var (flow, tab, saved) = await UnchangedAsync();
        saved.Name = "Orders of the week";

        Assert.True(await flow.SaveAsync(tab));

        Assert.Equal("Orders of the week", tab.Name);
    }

    [Fact]
    public async Task Loading_the_newer_version_discards_the_changes_when_the_user_says_so()
    {
        var (tabs, flow, tab, editor, saved) = await StaleAsync("SELECT 'mine';");

        await flow.OpenAsync(tabs, saved.Id);

        Assert.Equal(("SELECT 'three';", "SELECT 'three';"), (tab.Text, editor.Value));
        Assert.Equal((3, false), (tab.Document.Library!.Version, tab.IsModified));
        Assert.Same(tab, tabs.Active);
    }

    [Fact]
    public async Task A_tab_that_already_holds_the_newer_text_takes_its_version_without_a_question()
    {
        var (tabs, flow, tab, _, saved) = await StaleAsync("SELECT 'three';");

        await flow.OpenAsync(tabs, saved.Id);

        Assert.Empty(_dialogs.Confirms);
        Assert.Equal((3, false), (tab.Document.Library!.Version, tab.IsModified));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task After_a_reload_the_open_tab_is_found_and_its_unsaved_changes_are_asked_about(bool modified)
    {
        var (_, _, tab, _, saved) = await StaleAsync(modified ? "SELECT 'mine';" : "");
        await _store!.SaveTabAsync(tab.Id, new EditorSessionRecord
        {
            TabId = tab.Id, DocumentText = tab.Text, DocumentName = tab.Name, IsModified = modified, SessionKey = "k",
            LibraryQueryId = saved.Id, LibraryVersion = 1, LibraryFolderId = saved.FolderId,
        });
        await _store.FlushAsync();
        _dialogs.ConfirmAnswer = _ => false;

        // Saved queries is the page that was reloaded: nothing has read the tabs yet, and no editor holds their text.
        var sql = new SqlConnectionService(new FakeEngineBridge(), new FakeDiagnosticsRingBuffer());
        var tabs = new QueryTabs(new EditorSessionStore(_db), sql, _dialogs, _notifications, _downloads, _status);
        var shown = await new LibraryEditorFlow(_library, _ask, _dialogs, _notifications, _status, _saved).OpenAsync(tabs, saved.Id);

        Assert.Equal(tab.Id, shown!.Id);
        Assert.Equal(2, tabs.Tabs.Count);
        Assert.Equal(modified ? "SELECT 'mine';" : "SELECT 'three';", shown.Text);
        Assert.Equal(modified, shown.IsModified);
        Assert.Equal(modified ? 1 : 0, _dialogs.Confirms.Count);
    }

    [Fact]
    public async Task A_query_that_cannot_be_read_any_more_still_shows_its_open_tab_and_says_why()
    {
        var (tabs, flow, tab, _, saved) = await StaleAsync("SELECT 'mine';");
        _library.Deleted.Add(saved.Id);

        Assert.Same(tab, await flow.OpenAsync(tabs, saved.Id));

        Assert.Same(tab, tabs.Active);
        Assert.Equal("SELECT 'mine';", tab.Text);
        Assert.Equal(("The saved query or folder was not found. Your tab keeps the text it has.", NotificationKind.Warning), Assert.Single(_notifications.Sent));
    }

    [Fact]
    public async Task A_reviewed_query_opens_unlinked_and_unconnected()
    {
        var (tabs, flow) = await OpenAsync();
        _library.Reviewed["ana"] = new List<QueryDto> { new() { Id = "a1", Name = "Ana's", SqlText = "SELECT 'ana';", Version = 1, ConnectionRef = "personal:x" } };

        var tab = await flow.OpenAsync(tabs, "a1", forUserId: "ana", ownerName: "Ana Analyst");

        Assert.Equal("SELECT 'ana';", tab!.Text);
        Assert.Null(tab.Document.Library);
        Assert.Null(tab.Session.Binding);
        // UI test 2026-12-29, LQ-28: the tab says that it is a copy, and the message whose, and why a save downloads.
        Assert.Equal("Ana's (copy)", tab.Name);
        Assert.Equal(("This is a copy of Ana Analyst's query. Save downloads it as a file; the original does not change.", NotificationKind.Info),
            Assert.Single(_notifications.Sent));
    }
}
