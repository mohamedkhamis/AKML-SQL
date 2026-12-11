using System.Reflection;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Formatting.Pipeline;
using AkmlSql.Formatting.Profiles;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Grid;
using AkmlSql.Web.Tests.Settings;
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
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public Task InitializeAsync() => OnInitializedAsync();

        public void Inject(string name, object value) => PageType.GetProperty(name, Private)!.SetValue(this, value);

        public void SetEditor(EditorComponent editor) => PageType.GetField("_editor", Private)!.SetValue(this, editor);

        public T Field<T>(string name) => (T)PageType.GetField(name, Private)!.GetValue(this)!;

        public T Property<T>(string name) => (T)PageType.GetProperty(name, Private)!.GetValue(this)!;

        public object? Call(string name, params object?[] args) => PageType.GetMethod(name, Private)!.Invoke(this, args);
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

        public Task<ExecuteQueryResult> ExecuteAsync(string sql, int maxRows, int timeoutSeconds, string queryId, CancellationToken ct)
        {
            Runs++;
            return Task.FromResult(new ExecuteQueryResult
            {
                QueryId = queryId,
                Status = ExecuteStatus.Ok,
                ResultSets = new[] { new ExecuteResultSet { ColumnNames = new[] { "id" }, ColumnSqlTypes = new[] { "int" }, Rows = new[] { new string?[] { "1" } } } },
            });
        }

        public Task CancelAsync(string queryId, CancellationToken ct) => Task.CompletedTask;

        public Task<ApplyChangesResult> ApplyAsync(ApplyChangesRequest request, CancellationToken ct) =>
            Task.FromResult(new ApplyChangesResult { Status = ExecuteStatus.Ok });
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

    private sealed class Page : IDisposable
    {
        public SettingsPageHost Host { get; } = new();
        public DrivableEditor Editor { get; } = new();
        public QueryTabs Tabs { get; }
        public WorkspaceStatus Workspace { get; } = new();
        public FailingFormatter Formatter { get; } = new();
        public CountingExecution Exec { get; } = new();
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
            Editor.Inject("Bridge", Host.Bridge);
            Editor.Inject("ConnManager", new ConnectionManagerController());
            Editor.Inject("Services", new ServiceCollection().BuildServiceProvider());
            Editor.Inject("Commands", new CommandRegistry());
            Editor.Inject("Notifications", Host.Notifications);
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

        page.Editor.Call("OnApplyFailed", page.Tab);

        Assert.True(page.Workspace.NoticeIsError);
        Assert.Equal(AkmlSql.Web.Pages.Editor.ApplyFailedNotice, page.Workspace.Notice);
    }

    // ── EG13: a rows or timeout value that was not taken ─────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("")]
    [InlineData("abc")]
    public async Task A_rows_value_that_is_not_taken_is_said_and_the_box_goes_back_to_the_value_in_effect(string typed)
    {
        using var page = new Page();
        await page.OpenAsync("SELECT 1");
        int before = page.Editor.Field<int>("_maxRows");
        int key = page.Editor.Field<int>("_capsRevision");

        page.Editor.Call("OnMaxRowsChanged", new ChangeEventArgs { Value = typed });

        Assert.Equal(before, page.Editor.Field<int>("_maxRows"));
        Assert.Null(page.ExecSettings.SessionOverride);
        Assert.NotEqual(key, page.Editor.Field<int>("_capsRevision"));   // the box is drawn again with the value in effect
        var (text, _) = Assert.Single(page.Host.Notifications.Sent);
        Assert.Contains("from 1 to 100,000", text);
        Assert.Contains(before.ToString("N0", System.Globalization.CultureInfo.InvariantCulture), text);
    }

    [Fact]
    public async Task A_timeout_of_0_is_not_taken_and_a_timeout_above_the_limit_is_shown_as_the_limit()
    {
        using var page = new Page();
        await page.OpenAsync("SELECT 1");
        int before = page.Editor.Field<int>("_timeoutSeconds");

        int key = page.Editor.Field<int>("_capsRevision");
        page.Editor.Call("OnTimeoutChanged", new ChangeEventArgs { Value = "0" });
        Assert.Equal(before, page.Editor.Field<int>("_timeoutSeconds"));
        Assert.NotEqual(key, page.Editor.Field<int>("_capsRevision"));
        Assert.Contains("from 1 to 600", Assert.Single(page.Host.Notifications.Sent).Text);

        // 99999 is taken as 600; the box must show 600 even when 600 was already in effect (no change for the renderer to see).
        page.Editor.Call("OnTimeoutChanged", new ChangeEventArgs { Value = "600" });
        key = page.Editor.Field<int>("_capsRevision");
        page.Editor.Call("OnTimeoutChanged", new ChangeEventArgs { Value = "99999" });
        Assert.Equal(600, page.Editor.Field<int>("_timeoutSeconds"));
        Assert.NotEqual(key, page.Editor.Field<int>("_capsRevision"));
    }

    [Fact]
    public async Task A_rows_value_that_is_taken_as_typed_does_not_redraw_the_box()
    {
        using var page = new Page();
        await page.OpenAsync("SELECT 1");
        int key = page.Editor.Field<int>("_capsRevision");

        page.Editor.Call("OnMaxRowsChanged", new ChangeEventArgs { Value = "7" });

        Assert.Equal(7, page.Editor.Field<int>("_maxRows"));
        Assert.Equal(7, page.ExecSettings.SessionOverride!.MaxRows);
        Assert.Equal(key, page.Editor.Field<int>("_capsRevision"));
        Assert.Empty(page.Host.Notifications.Sent);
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
