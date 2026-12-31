using System.Reflection;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Formatting.Pipeline;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Grid;
using AkmlSql.Web.Tests.Grid;
using AkmlSql.Web.Tests.Settings;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Editor;

/// <summary>
/// UI review 2026-12-03 — what the editor page tells the user after an action: a failed Format (IT7), a successful Apply that the
/// page follows with a re-run (EG1), a rejected Apply (EG11), a rows or timeout value that was not taken (EG13), and the AI panel
/// opened by hand surviving a visit to another page (IT14). The page is driven as <see cref="EditorFormatAnalysisTests"/> drives
/// it: initialised without a renderer (its trailing StateHasChanged throws after the decisions under test were made).
/// </summary>
[Collection(EditorPanelMemoryCollection.Name)]
public sealed class EditorUiReviewTests
{
    private sealed class DrivableEditor : AkmlSql.Web.Pages.Editor
    {
        private static readonly Type PageType = typeof(AkmlSql.Web.Pages.Editor);
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        public Task InitializeAsync() => OnInitializedAsync();

        public void Inject(string name, object value) => PageType.GetProperty(name, Private)!.SetValue(this, value);

        public void SetEditor(EditorComponent editor) => PageType.GetField("_editor", Private)!.SetValue(this, editor);

        public T Field<T>(string name) => (T)PageType.GetField(name, Private)!.GetValue(this)!;

        public T Property<T>(string name) => (T)PageType.GetProperty(name, Private)!.GetValue(this)!;

        public object? Call(string name, params object?[] args) => PageType.GetMethod(name, Private)!.Invoke(this, args);

        /// <summary>The page is on no renderer, so <c>StateHasChanged</c> throws and ends the method under test. With a render said to be
        /// waiting it does nothing, and the method runs to its end.</summary>
        public void RunWithoutRenderer() =>
            typeof(ComponentBase).GetField("_hasPendingQueuedRender", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(this, true);
    }

    /// <summary>Formats nothing: every document fails as SQL that does not parse.</summary>
    private sealed class FailingFormatter : IFormatterService
    {
        public int Calls { get; private set; }

        public FormatResult Format(string sql, FormattingProfile? profile = null)
        {
            Calls++;
            return new()
            {
                Success = false,
                FormattedText = sql,
                Diagnostics = new[] { new FormatDiagnostic { Severity = DiagnosticSeverity.Error, Message = "Failed to parse SQL" } },
            };
        }

        public Task<FormatResult> FormatAsync(string sql, FormattingProfile? profile = null, CancellationToken ct = default) =>
            Task.FromResult(Format(sql, profile));

        public Task<FormatResult> PreviewAsync(string sample, FormattingProfile profile, CancellationToken ct = default) =>
            Task.FromResult(Format(sample, profile));
    }

    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    private sealed class ReadySettings : IExecutionSettingsStore
    {
        public SessionOverride? SessionOverride { get; set; }
        public Task<ExecutionSettings> GetEffectiveAsync() => Task.FromResult(new ExecutionSettings());
        public Task<ExecutionSettings> GetAsync() => Task.FromResult(new ExecutionSettings());
        public Task SetAsync(ExecutionSettings settings) => Task.CompletedTask;
        public Task ResetAsync() => Task.CompletedTask;
        public Task ReloadAsync() => Task.CompletedTask;
    }

    /// <summary>Answers every run with one row and counts the runs.</summary>
    private sealed class CountingExecution : IQueryExecutionService
    {
        public int Runs { get; private set; }

        /// <summary>What the script does to the tab while it runs (a USE moves it).</summary>
        public Action? OnRun { get; set; }

        public Task<ExecuteQueryResult> ExecuteAsync(string sql, int maxRows, int timeoutSeconds, string queryId, CancellationToken ct)
        {
            Runs++;
            OnRun?.Invoke();
            return Task.FromResult(new ExecuteQueryResult
            {
                QueryId = queryId,
                Status = ExecuteStatus.Ok,
                ResultSets = new[] { new ExecuteResultSet { ColumnNames = new[] { "id" }, ColumnSqlTypes = new[] { "int" }, Rows = new[] { new string?[] { "1" } } } },
            });
        }

        public List<string> Cancelled { get; } = new();

        public Task CancelAsync(string queryId, CancellationToken ct) { Cancelled.Add(queryId); return Task.CompletedTask; }

        public Task<ApplyChangesResult> ApplyAsync(ApplyChangesRequest request, CancellationToken ct) =>
            Task.FromResult(new ApplyChangesResult { Status = ExecuteStatus.Ok });
    }

    private sealed class RecordingHistory : IHistoryService
    {
        public List<HistoryRecordRequest> Recorded { get; } = new();
        public bool IsAvailable => true;
        public Task RecordAsync(HistoryRecordRequest request, CancellationToken ct) { Recorded.Add(request); return Task.CompletedTask; }
        public Task<HistorySearchResponse> SearchAsync(HistorySearchRequest request, CancellationToken ct) => Task.FromResult(new HistorySearchResponse());
        public Task<bool> ToggleFavoriteAsync(long id, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> RenameAsync(long id, string newName, CancellationToken ct) => Task.FromResult(true);
        public Task<int> DeleteAsync(long[] ids, CancellationToken ct) => Task.FromResult(0);
        public Task<int> RemoveOlderThanAsync(long anchorId, bool keepFavorites, CancellationToken ct) => Task.FromResult(0);
        public Task<string?> GetFullSqlAsync(long id, CancellationToken ct) => Task.FromResult<string?>(null);
        public Task<HistoryVersionDto[]> GetVersionsAsync(long id, CancellationToken ct) => Task.FromResult(Array.Empty<HistoryVersionDto>());
        public Task<(string left, string right)?> GetDiffAsync(long a, long b, CancellationToken ct) => Task.FromResult<(string, string)?>(null);
    }

    /// <summary>A layout store that keeps what is set and never raises Changed (the page's handler needs a renderer).</summary>
    private sealed class SilentLayout : IWorkspaceLayoutStore
    {
        private readonly WorkspaceLayoutStore _inner = new(new InMemoryIndexedDbAdapter());
        public WorkspaceLayout Current => _inner.Current;
        public event Action? Changed { add { } remove { } }
        public Task<WorkspaceLayout> LoadAsync() => Task.FromResult(_inner.Current);
        public Task SetAsync<T>(string field, T value) => _inner.SetAsync(field, value);
        public Task ResetAsync() => _inner.ResetAsync();
    }

    /// <summary>UI test 2026-12-29 (found by the last testers): "Discard 1 pending edit?" over a tab without changes did not say which tab has them.</summary>
    [Theory]
    [InlineData(new string[0], "The changes in the results grid have not been applied. Discard them?")]
    [InlineData(new[] { "SQLQuery1" }, "The changes in the results grid of SQLQuery1 have not been applied. Discard them?")]
    [InlineData(new[] { "a.sql", "SQLQuery2", "SQLQuery3" }, "The changes in the results grids of a.sql, SQLQuery2 and SQLQuery3 have not been applied. Discard them?")]
    public void The_question_about_pending_edits_names_the_tabs_that_are_not_on_screen(string[] tabs, string text)
    {
        Assert.Equal(text, AkmlSql.Web.Pages.Editor.UnappliedText(tabs, mayBeSaved: false));
        Assert.StartsWith(ResultSetGrid.MayBeSavedMessage, AkmlSql.Web.Pages.Editor.UnappliedText(tabs, mayBeSaved: true));
        Assert.All(tabs, name => Assert.Contains(name, AkmlSql.Web.Pages.Editor.UnappliedText(tabs, mayBeSaved: true)));
    }

    /// <summary>UI test 2026-12-29, FS-4: Cancel gave no sign that it was pressed while the server took its time to stop the statement.</summary>
    [Fact]
    public async Task Cancel_says_that_it_was_pressed_until_the_run_ends()
    {
        using var page = new Page();
        await page.OpenAsync("WAITFOR DELAY '00:00:20'");
        page.Editor.RunWithoutRenderer();
        page.Tab.Session.IsConnected = true;
        page.Tab.IsExecuting = true;
        string? pressed = null;
        page.Exec.OnRun = () =>
        {
            Assert.Equal(WorkspaceStatus.RunningText, page.Workspace.Outcome);
            page.Editor.Call("CancelExecuteAsync");
            pressed = page.Tab.IsCancelling ? page.Workspace.Outcome : "not cancelling";
        };

        await page.RunAsync("RunSqlAsync", page.Tab, page.Tab.Text, 1, 1);

        Assert.Equal(WorkspaceStatus.CancellingText, pressed);
        Assert.Single(page.Exec.Cancelled);
        Assert.False(page.Tab.CancelRequested, "the query was sent: that flag is for one that was not");
        Assert.Equal(WorkspaceStatus.SucceededText, page.Workspace.Outcome);   // it had finished before Cancel reached it

        await page.RunAsync("EndRunAsync", page.Tab);
        Assert.False(page.Tab.IsCancelling);
        page.Editor.Call("CancelExecuteAsync");
        Assert.False(page.Tab.IsCancelling, "nothing runs");
    }

    [Fact]
    public async Task Cancel_while_the_tab_still_connects_says_so_too_and_the_query_is_not_sent()
    {
        using var page = new Page();
        await page.OpenAsync("SELECT 1");
        page.Editor.RunWithoutRenderer();
        page.Tab.IsExecuting = true;

        page.Editor.Call("CancelExecuteAsync");

        Assert.True(page.Tab is { IsCancelling: true, CancelRequested: true });
        Assert.Empty(page.Exec.Cancelled);
        Assert.Null(page.Workspace.Outcome);   // no run has begun
    }

    private sealed class Page : IDisposable
    {
        public SettingsPageHost Host { get; } = new();
        public DrivableEditor Editor { get; } = new();
        public QueryTabs Tabs { get; }
        public WorkspaceStatus Workspace { get; } = new();
        public FailingFormatter Formatter { get; } = new();
        public CountingExecution Exec { get; } = new();
        public RecordingHistory History { get; } = new();
        public ReadySettings ExecSettings { get; } = new();
        public IWorkspaceLayoutStore Layout { get; }
        public QueryTab Tab => Tabs.Active!;

        public Page(IWorkspaceLayoutStore? layout = null)
        {
            Layout = layout ?? new SilentLayout();
            var session = Host.Ctx.Services.GetRequiredService<IEditorSessionStore>();
            Tabs = new QueryTabs(session, Host.Sql, Host.Dialogs, Host.Notifications, new NoDownloads());
            Editor.Inject("Nav", Host.Nav);
            Editor.Inject("Theme", Host.Stores.Theme);
            Editor.Inject("Layout", Layout);
            Editor.Inject("SessionStore", session);
            Editor.Inject("QueryTabs", Tabs);
            Editor.Inject("Workspace", Workspace);
            Editor.Inject("ProfileStore", Host.Stores.Profiles);
            Editor.Inject("AnalysisSettings", Host.Stores.Analysis);
            Editor.Inject("Diagnostics", Host.Diagnostics);
            Editor.Inject("SqlConn", Host.Sql);
            Editor.Inject("ExecSettings", ExecSettings);
            Editor.Inject("QueryExec", Exec);
            Editor.Inject("History", History);
            Editor.Inject("SchemaSync", new AkmlSql.Web.Tests.Bridge.FakeSchemaSync());
            Editor.Inject("Bridge", Host.Bridge);
            Editor.Inject("ConnManager", new ConnectionManagerController());
            Editor.Inject("Services", new ServiceCollection().BuildServiceProvider());
            Editor.Inject("Commands", new CommandRegistry());
            Editor.Inject("Notifications", Host.Notifications);
            Editor.Inject("Dialogs", Host.Dialogs);
            Editor.Inject("Formatter", Formatter);
        }

        public async Task OpenAsync(string sql)
        {
            await RunAsync(Editor.InitializeAsync);
            Assert.NotNull(Tabs.Active);
            var editor = new EditorComponent();
            await editor.SwitchTabAsync(Tab.Id, sql, Tab.Session.Kind);
            Tab.Text = sql;
            Editor.SetEditor(editor);
        }

        public static async Task RunAsync(Func<Task> action)
        {
            try { await action(); }
            catch (InvalidOperationException) { }
        }

        public Task RunAsync(string method, params object?[] args) => RunAsync(() => (Task)Editor.Call(method, args)!);

        public void Dispose() => Host.Dispose();
    }

    // ── IT7: a failed Format says so, and where ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_failed_Format_is_marked_as_a_failure_and_names_the_line_of_the_first_syntax_error()
    {
        using var page = new Page();
        await page.OpenAsync("SELECT 1;\nSELECT FROM WHERE");

        await page.RunAsync("FormatAsync");

        Assert.True(page.Workspace.NoticeIsError);
        Assert.StartsWith("Format failed: line 2:", page.Workspace.Notice);
        Assert.Contains("Incorrect syntax", page.Workspace.Notice);
        Assert.Contains("Parse (Ctrl+F5)", page.Workspace.Notice);
    }

    [Fact]
    public async Task Format_on_an_empty_editor_says_there_is_nothing_to_format_and_is_not_a_failure()
    {
        using var page = new Page();
        await page.OpenAsync("  \n ");

        await page.RunAsync("FormatAsync");

        Assert.Equal(AkmlSql.Web.Pages.Editor.NothingToFormatNotice, page.Workspace.Notice);
        Assert.False(page.Workspace.NoticeIsError);
        Assert.Equal(0, page.Formatter.Calls);
    }

    // ── EG1 / EG11: what the user is told after Apply ────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_successful_Apply_keeps_its_confirmation_in_the_status_bar_after_the_automatic_re_run()
    {
        using var page = new Page();
        await page.OpenAsync("SELECT * FROM dbo.akml_demo");
        page.Tab.Session.IsConnected = true;
        page.Tab.LastExecutedSql = "SELECT * FROM dbo.akml_demo";

        await page.RunAsync("OnAppliedReExecuteAsync", page.Tab, "Applied 4 changes.");

        Assert.Equal(1, page.Exec.Runs);                                   // the page re-ran the single SELECT
        Assert.Equal("Applied 4 changes.", page.Workspace.Notice);         // and the run start did not wipe the confirmation
        Assert.False(page.Workspace.NoticeIsError);
    }

    [Fact]
    public async Task An_Apply_the_page_does_not_re_run_after_also_confirms_in_the_status_bar()
    {
        using var page = new Page();
        await page.OpenAsync("DECLARE @n int = 1; SELECT * FROM dbo.akml_demo");
        page.Tab.Session.IsConnected = true;
        page.Tab.LastExecutedSql = "DECLARE @n int = 1; SELECT * FROM dbo.akml_demo";

        await page.RunAsync("OnAppliedReExecuteAsync", page.Tab, "Applied 1 change.");

        Assert.Equal(0, page.Exec.Runs);
        Assert.Equal("Applied 1 change.", page.Workspace.Notice);
    }

    [Fact]
    public async Task A_rejected_Apply_puts_a_failure_beside_the_last_run_outcome()
    {
        using var page = new Page();
        await page.OpenAsync("SELECT * FROM dbo.akml_demo");

        page.Editor.Call("OnApplyFailed", page.Tab, GridApplyFailureKind.ChangeRefused);

        Assert.True(page.Workspace.NoticeIsError);
        Assert.Equal(AkmlSql.Web.Pages.Editor.ApplyFailedNotice, page.Workspace.Notice);
    }

    /// <summary>UI test 2026-12-29 (GR-6, GR-7): the note named a change the server had refused, also when it had refused none.</summary>
    [Theory]
    [InlineData(GridApplyFailureKind.Refused, "says why", "nothing was saved")]
    [InlineData(GridApplyFailureKind.NoConnection, "no connection to the database", "nothing was saved")]
    [InlineData(GridApplyFailureKind.Unknown, "may have been saved", "Run the query again")]
    public async Task A_failed_Apply_says_in_the_status_bar_what_is_known(GridApplyFailureKind kind, string first, string second)
    {
        using var page = new Page();
        await page.OpenAsync("SELECT * FROM dbo.akml_demo");

        page.Editor.Call("OnApplyFailed", page.Tab, kind);

        Assert.True(page.Workspace.NoticeIsError);
        Assert.Contains(first, page.Workspace.Notice);
        Assert.Contains(second, page.Workspace.Notice);
        Assert.DoesNotContain("which change", page.Workspace.Notice);
    }

    /// <summary>GR-7: rows read before the engine restarted can be edited once the tab is back on the same target, and nowhere else.</summary>
    [Fact]
    public async Task Rows_are_frozen_by_another_target_and_not_by_a_new_connection_to_the_same_one()
    {
        using var page = new Page();
        await page.OpenAsync("SELECT * FROM dbo.akml_demo");
        var session = page.Tab.Session;
        session.IsConnected = true;
        session.Server = "localhost";
        session.Database = "Sales";
        page.Editor.Call("ShowResult", page.Tab, new ExecuteQueryResult { Status = ExecuteStatus.Ok }, 1, 1, false, true);
        string? Frozen() => (string?)page.Editor.Call("FrozenReasonOf", page.Tab);

        session.IsConnected = false;         // lost, then opened again
        session.ConnectionGeneration++;
        Assert.Null(Frozen());
        session.IsConnected = true;
        session.ConnectionGeneration++;
        Assert.Null(Frozen());

        session.Database = "Archive";
        session.ConnectionGeneration++;
        Assert.Equal(AkmlSql.Web.Pages.Editor.StaleResultsReason, Frozen());
        session.Database = "Sales";
        session.SharedConnectionId = "another way in";
        Assert.Equal(AkmlSql.Web.Pages.Editor.StaleResultsReason, Frozen());
        session.SharedConnectionId = null;
        session.Server = null;               // disconnected
        Assert.Equal(AkmlSql.Web.Pages.Editor.StaleResultsReason, Frozen());
    }

    /// <summary>GR-7: rows read inside a transaction that a restart rolled back were still offered for Apply, which then committed the
    /// edits alone.</summary>
    [Fact]
    public async Task Rows_read_inside_a_transaction_that_was_rolled_back_stay_frozen_on_the_new_connection()
    {
        using var page = new Page();
        await page.OpenAsync("BEGIN; UPDATE t SET a = 1; SELECT * FROM t");
        var session = page.Tab.Session;
        session.NoteNewConnection();
        session.Kind = AkmlSql.Core.DatabaseKind.PostgreSql;
        session.Server = "localhost:5432";
        session.TransactionState = AkmlSql.Core.TransactionState.Open;
        page.Editor.Call("ShowResult", page.Tab, new ExecuteQueryResult { Status = ExecuteStatus.Ok }, 1, 1, false, true);
        string? Frozen() => (string?)page.Editor.Call("FrozenReasonOf", page.Tab);
        Assert.Null(Frozen());

        session.NoteConnectionEnded();
        Assert.Equal(AkmlSql.Web.Pages.Editor.RolledBackResultsReason, Frozen());
        session.NoteNewConnection();
        Assert.Equal(AkmlSql.Web.Pages.Editor.RolledBackResultsReason, Frozen());

        page.Editor.Call("ShowResult", page.Tab, new ExecuteQueryResult { Status = ExecuteStatus.Ok }, 1, 1, false, true);   // run again
        Assert.Null(Frozen());
        session.NoteNewConnection();   // no transaction this time: the rows are the table's
        Assert.Null(Frozen());
    }

    /// <summary>GR-7: SQL Server does not say whether a transaction was open, so the user is asked, once for a result.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SQL_Server_rows_of_a_connection_that_ended_are_applied_only_after_a_question(bool apply)
    {
        using var page = new Page();
        await page.OpenAsync("SELECT * FROM dbo.akml_demo");
        page.Tab.Session.NoteNewConnection();
        page.Editor.Call("ShowResult", page.Tab, new ExecuteQueryResult { Status = ExecuteStatus.Ok }, 1, 1, false, true);
        Task<bool> MayApply() => (Task<bool>)page.Editor.Call("MayApplyAsync", page.Tab)!;
        Assert.True(await MayApply());
        Assert.Empty(page.Host.Dialogs.Confirms);

        page.Tab.Session.NoteNewConnection();
        page.Host.Dialogs.ConfirmAnswer = _ => apply;

        Assert.Equal(apply, await MayApply());
        var question = Assert.Single(page.Host.Dialogs.Confirms);
        Assert.Contains("rolled back", question.Message);
        Assert.Equal(apply, await MayApply());
        Assert.Equal(apply ? 1 : 2, page.Host.Dialogs.Confirms.Count);
    }

    // ── UI test 2026-12-29, CN-10: an engine restart says what is gone ───────────────────────────────────────────────────

    /// <summary>The note in the status bar was cut off before it said what is gone, and a run cleared it.</summary>
    [Fact]
    public async Task An_engine_restart_is_one_message_that_stays_and_comes_once()
    {
        using var page = new Page();
        await page.OpenAsync("SELECT * FROM #work");
        page.Tab.Session.IsConnected = true;
        page.Tab.Session.RestartToSay = true;

        await page.RunAsync("ReattachIfQuietAsync", page.Tab);
        await page.RunAsync("ReattachIfQuietAsync", page.Tab);

        var (text, kind) = Assert.Single(page.Host.Notifications.Sent);
        Assert.Equal(NotificationKind.Warning, kind);
        Assert.Equal(AkmlSql.Web.Pages.Editor.EngineRestartedText(Array.Empty<string>()), text);
        Assert.Contains("emporary tables", text);
        Assert.Contains("open transactions", text);
    }

    /// <summary>A tab whose password was typed does not connect again by itself, and lost its transaction without a word.</summary>
    [Fact]
    public async Task A_transaction_a_restart_rolled_back_is_said_before_the_tab_is_connected_again()
    {
        using var page = new Page();
        await page.OpenAsync("COMMIT");
        page.Tab.Session.EngineRestarted = page.Tab.Session.RestartToSay = page.Tab.Session.RestartRolledBack = true;
        Assert.False(page.Tab.Session.IsConnected);

        await page.RunAsync("ReattachIfQuietAsync", page.Tab);

        var text = Assert.Single(page.Host.Notifications.Sent).Text;
        Assert.Equal(AkmlSql.Web.Pages.Editor.EngineRestartedText(new[] { page.Tab.Name }), text);
        Assert.Contains($"{page.Tab.Name} had an open transaction, and it was rolled back", text);
    }

    [Fact]
    public void Several_tabs_with_a_transaction_are_named_in_one_message() =>
        Assert.EndsWith("a, b and c had open transactions, and they were rolled back: what they had not committed is not saved.",
            AkmlSql.Web.Pages.Editor.EngineRestartedText(new[] { "a", "b", "c" }));

    // ── UI test 2026-12-29, GR-1: a query re-executed from History runs only where it ran ───────────────────────────────

    [Theory]
    [InlineData("srv", "other")]
    [InlineData("srv2", "db")]
    public async Task A_re_executed_query_is_not_run_on_another_server_or_database_and_both_are_named(string server, string database)
    {
        using var page = new Page();
        await page.OpenAsync("DELETE dbo.orders");
        var tab = page.Tab;
        tab.Session.IsConnected = true;
        tab.Session.Server = server;
        tab.Session.Database = database;
        tab.AutorunPending = true;
        tab.AutorunSql = "DELETE dbo.orders";
        tab.AutorunPlace = new HistoryPlace(AkmlSql.Core.DatabaseKind.SqlServer, "srv", "db");

        await page.RunAsync("RunAutorunAsync");

        Assert.False(tab.AutorunPending);
        Assert.Null(tab.ActiveQueryId);   // no run was started
        Assert.False(tab.IsExecuting);
        var note = Assert.Single(page.Host.Notifications.Sent).Text;
        Assert.Contains("srv/db", note);
        Assert.Contains($"{server}/{database}", note);
        Assert.Contains("not run", note);
    }

    private const string Promise = "This query ran on SQL Server srv/db. Connect its tab to that server and database and it runs.";

    private static async Task<Page> PendingAsync()
    {
        var page = new Page();
        page.Host.Bridge.SetState(BridgeState.Open);
        await page.OpenAsync("SELECT 1");
        page.Editor.RunWithoutRenderer();
        var tab = page.Tab;
        (tab.AutorunPending, tab.AutorunSql, tab.AutorunPlace) = (true, "SELECT 1", new HistoryPlace(AkmlSql.Core.DatabaseKind.SqlServer, "srv", "db"));
        ((IQueryTabs)page.Tabs).Say(tab, Promise);
        Assert.Equal(Promise, Assert.Single(page.Host.Notifications.Visible).Text);
        return page;
    }

    private static void Connected(Page page, string database)
    {
        page.Tab.Session.IsConnected = true;
        page.Tab.Session.Server = "srv";
        page.Tab.Session.Database = database;
    }

    [Fact]
    public async Task The_message_that_a_query_runs_once_connected_goes_when_it_runs()
    {
        using var page = await PendingAsync();
        Connected(page, "db");

        await page.RunAsync("RunAutorunAsync");

        Assert.Equal(1, page.Exec.Runs);
        Assert.Empty(page.Host.Notifications.Visible);
    }

    [Fact]
    public async Task After_a_connect_elsewhere_one_message_says_what_to_do_until_the_tab_runs()
    {
        using var page = await PendingAsync();
        Connected(page, "other");

        await page.RunAsync("RunAutorunAsync");

        var text = Assert.Single(page.Host.Notifications.Visible).Text;
        Assert.Contains("not run", text);
        Assert.Contains("press F5", text);
        Connected(page, "db");
        await page.RunAsync("RunAutorunAsync");        // once is once: it does not start by itself later
        Assert.Equal(0, page.Exec.Runs);

        await page.RunAsync("ExecuteAsync");
        Assert.Equal(1, page.Exec.Runs);
        Assert.Empty(page.Host.Notifications.Visible);
    }

    [Fact]
    public async Task An_edit_or_a_close_takes_the_promise_away()
    {
        using var page = await PendingAsync();
        await page.RunAsync("OnTabTextChangedAsync", new EditorTabText(page.Tab.Id, "SELECT 2"));
        Assert.False(page.Tab.AutorunPending);
        Assert.Empty(page.Host.Notifications.Visible);

        ((IQueryTabs)page.Tabs).Say(page.Tab, Promise);
        await Page.RunAsync(() => page.Tabs.CloseAsync(page.Tab));
        Assert.Empty(page.Host.Notifications.Visible);
    }

    /// <summary>The script ran on "db" and ended with USE: the database it ended in is where the tab is, not where the script ran.</summary>
    [Fact]
    public async Task History_keeps_the_database_the_script_started_in()
    {
        using var page = new Page();
        page.Host.Bridge.SetState(BridgeState.Open);
        await page.OpenAsync("SELECT 1; USE tempdb;");
        page.Editor.RunWithoutRenderer();
        Connected(page, "db");
        page.Exec.OnRun = () => page.Tab.Session.Database = "tempdb";

        await page.RunAsync("ExecuteAsync");

        Assert.Equal(("srv", "db"), (page.History.Recorded.Single().Server, page.History.Recorded.Single().Database));
        Assert.Equal("tempdb", page.Tab.Session.Database);
    }

    // ── EG13: a rows or timeout value that was not taken ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("100001")]
    [InlineData("99999999999")]
    public async Task A_rows_value_that_is_not_taken_is_said_and_the_box_goes_back_to_the_value_in_effect(string typed)
    {
        using var page = new Page();
        await page.OpenAsync("SELECT 1");
        int before = page.Editor.Field<int>("_maxRows");

        page.Editor.Call("OnMaxRowsChanged", typed);

        Assert.Equal(before, page.Editor.Field<int>("_maxRows"));
        Assert.Null(page.ExecSettings.SessionOverride);
        var (text, _) = Assert.Single(page.Host.Notifications.Sent);
        Assert.Contains("from 1 to 100,000", text);
        Assert.Contains(before.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), text);
    }

    // UI test 2026-12-29, ER-7: 99999 became 600 without a word, while Settings refused the same number with a reason.
    [Theory]
    [InlineData("0")]
    [InlineData("601")]
    [InlineData("99999")]
    public async Task A_timeout_out_of_its_range_is_not_taken(string typed)
    {
        using var page = new Page();
        await page.OpenAsync("SELECT 1");
        int before = page.Editor.Field<int>("_timeoutSeconds");

        page.Editor.Call("OnTimeoutChanged", typed);
        Assert.Null(page.ExecSettings.SessionOverride);
        Assert.Equal(before, page.Editor.Field<int>("_timeoutSeconds"));
        Assert.Contains("from 1 to 600", Assert.Single(page.Host.Notifications.Sent).Text);

        page.Editor.Call("OnTimeoutChanged", "600");
        Assert.Equal(600, page.Editor.Field<int>("_timeoutSeconds"));
    }

    [Fact]
    public async Task A_rows_value_that_is_taken_is_the_one_for_this_session()
    {
        using var page = new Page();
        await page.OpenAsync("SELECT 1");

        page.Editor.Call("OnMaxRowsChanged", "7");

        Assert.Equal(7, page.Editor.Field<int>("_maxRows"));
        Assert.Equal(7, page.ExecSettings.SessionOverride!.MaxRows);
        Assert.Empty(page.Host.Notifications.Sent);
    }

    // UI test 2026-12-29, ER-7: what was typed goes to the page as typed. That the box keeps the focus is checked in a browser
    // (SettingsPageTests), because bUnit makes its elements anew for every render.
    [Theory]
    [InlineData("999999")]
    [InlineData("")]
    [InlineData("7")]
    public void The_toolbar_box_hands_over_what_was_typed_and_shows_the_value_in_effect(string typed)
    {
        using var ctx = new Bunit.BunitContext();
        int inEffect = 1000, asked = 0;
        var box = ctx.Render<AkmlSql.Web.Shared.CapsInput>(p => p.Add(c => c.TestId, "caps-maxrows").Add(c => c.Max, 100_000).Add(c => c.Value, inEffect)
            .Add(c => c.OnTyped, (string? text) => { asked++; Assert.Equal(typed, text ?? string.Empty); }));
        box.Find("input").Change(typed);

        Assert.Equal(1, asked);
        Assert.Equal("1000", box.Find("input").GetAttribute("value"));
    }

    // ── IT14: the AI panel opened by hand survives a visit to another page ───────────────────────────────────────────────

    [Fact]
    public async Task The_AI_panel_opened_by_hand_at_1440_px_is_still_open_after_leaving_the_editor_and_coming_back()
    {
        var layout = new SilentLayout();
        using (var first = new Page(layout))
        {
            await first.OpenAsync("SELECT 1");
            await Page.RunAsync(() => first.Editor.OnWorkspaceResized(1440, 860));
            await Page.RunAsync(first.Editor.ToggleAiAsync);
            Assert.True(first.Editor.Property<bool>("AiShown"));
            await first.Editor.DisposeAsync();   // Settings, then back: a new page instance
        }

        using var second = new Page(layout);
        await second.OpenAsync("SELECT 1");
        await Page.RunAsync(() => second.Editor.OnWorkspaceResized(1440, 860));

        Assert.True(second.Editor.Property<bool>("AiShown"));
    }

    [Fact]
    public async Task Reset_layout_forgets_the_panel_opened_by_hand()
    {
        var layout = new SilentLayout();
        using (var first = new Page(layout))
        {
            await first.OpenAsync("SELECT 1");
            await Page.RunAsync(() => first.Editor.OnWorkspaceResized(1440, 860));
            await Page.RunAsync(first.Editor.ToggleAiAsync);
            await Page.RunAsync(first.Editor.ResetLayoutAsync);
            await first.Editor.DisposeAsync();
        }

        using var second = new Page(layout);
        await second.OpenAsync("SELECT 1");
        await Page.RunAsync(() => second.Editor.OnWorkspaceResized(1440, 860));

        Assert.False(second.Editor.Property<bool>("AiShown"));
    }
}

/// <summary>The editor page keeps the panel opened by hand for the browser tab (IT14): tests that open and close it run one at a time.</summary>
[CollectionDefinition(Name)]
public sealed class EditorPanelMemoryCollection
{
    public const string Name = "Editor panel memory";
}
