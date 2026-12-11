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

        public Task<LibrarySaveAnswer?> AskSaveAsync(LibrarySaveQuestion question)
        {
            SaveQuestions.Add(question);
            return Task.FromResult(SaveAnswer(question));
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

    private EditorSessionStore? _store;

    private async Task<(QueryTabs Tabs, LibraryEditorFlow Flow)> OpenAsync()
    {
        var sql = new SqlConnectionService(new FakeEngineBridge(), new FakeDiagnosticsRingBuffer());
        _store = new EditorSessionStore(_db);
        var tabs = new QueryTabs(_store, sql, _dialogs, _notifications, _downloads, _status);
        await tabs.LoadAsync();
        return (tabs, new LibraryEditorFlow(_library, _ask, _dialogs, _notifications, _status, _saved));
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
        Assert.Equal("Opened without a connection: you no longer have access to Northwind dev.", _status.Notice);
    }

    [Fact]
    public async Task A_query_whose_saved_connection_is_gone_opens_without_one_naming_its_database()
    {
        var (tabs, flow) = await OpenAsync();
        var saved = _library.Add("Daily orders", "SELECT 1;", connectionRef: "personal:gone", database: "Sales");

        var tab = await flow.OpenAsync(tabs, saved.Id);

        Assert.Null(tab!.Session.Binding);
        Assert.Equal("Opened without a connection: you no longer have access to Sales.", _status.Notice);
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
        Assert.Single(_library.Sent<LibraryRequest>(), r => r.Action == LibraryReadActions.Get);
    }

    [Fact]
    public async Task A_reviewed_query_opens_unlinked_and_unconnected()
    {
        var (tabs, flow) = await OpenAsync();
        _library.Reviewed["ana"] = new List<QueryDto> { new() { Id = "a1", Name = "Ana's", SqlText = "SELECT 'ana';", Version = 1, ConnectionRef = "personal:x" } };

        var tab = await flow.OpenAsync(tabs, "a1", forUserId: "ana");

        Assert.Equal("SELECT 'ana';", tab!.Text);
        Assert.Null(tab.Document.Library);
        Assert.Null(tab.Session.Binding);
    }
}
