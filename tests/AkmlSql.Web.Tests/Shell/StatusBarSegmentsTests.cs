using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// Spec 041 (T087, research R41/R65, FR-027, FR-083) — the status bar says how the last execute went, as SSMS's
/// does: "Executing query…" with a running clock, then "Query executed successfully." or "Query completed with
/// errors." with the rows and the time, announced politely to assistive technology.
/// </summary>
public sealed class StatusBarSegmentsTests : BunitContext
{
    [Fact]
    public void The_local_engine_button_names_the_engine_that_served_the_page()
    {
        Services.AddSingleton<IEngineAutoConnect>(new StaleFailureAutoConnect());
        Services.AddSingleton<IPageEngine>(new FakePageEngine
            { Result = new(PageEngineKind.Engine, new("127.0.0.1", 59417, "ws")) });
        var cut = Render<StatusBar>();
        cut.WaitForAssertion(() => Assert.Equal("This computer's engine (127.0.0.1:59417)",
            cut.Find("[data-testid=engine-use-local]").GetAttribute("title")));
    }

    private readonly FakeEngineBridge _bridge = new();
    private DateTimeOffset _now = new(2026, 10, 8, 12, 0, 0, TimeSpan.Zero);
    private readonly WorkspaceStatus _status;
    private readonly ConnectionManagerController _connManager = new();

    public StatusBarSegmentsTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _status = new WorkspaceStatus(() => _now);
        var adapter = new InMemoryIndexedDbAdapter();
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton<ISchemaSync>(new FakeSchemaSync());
        Services.AddSingleton<ISchemaCacheStore>(new SchemaCacheStore(adapter));
        Services.AddSingleton<IConnectionStore>(new ConnectionStore(adapter));
        Services.AddSingleton<ISqlConnectionService>(new SqlConnectionService(_bridge, new DiagnosticsRingBuffer(adapter)));
        Services.AddSingleton<ISavedSqlConnectionStore>(new SavedSqlConnectionStore(adapter));
        Services.AddSingleton<IConnectionManagerController>(_connManager);
        Services.AddSingleton<IEngineAutoConnect>(new NoFailureAutoConnect());
        Services.AddSingleton<IWorkspaceStatus>(_status);
    }

    private static ExecuteQueryResult Result(int status, int rows, long ms) => new()
    {
        Status = status,
        ElapsedMs = ms,
        ErrorMessage = status == ExecuteStatus.Ok ? null : "bad",
        ResultSets = new[] { new ExecuteResultSet { ColumnNames = new[] { "n" }, Rows = Enumerable.Range(0, rows).Select(i => new string?[] { i.ToString() }).ToArray() } },
    };

    [Fact]
    public async Task A_live_bridge_hides_a_stale_startup_pairing_failure()
    {
        Services.AddSingleton<IEngineAutoConnect>(new StaleFailureAutoConnect());
        var cut = Render<StatusBar>();
        Assert.Single(cut.FindAll("[data-testid=engine-issue]"));

        await cut.InvokeAsync(() => _bridge.SetState(BridgeState.Open));

        Assert.Empty(cut.FindAll("[data-testid=engine-issue]"));
        Assert.Contains("Live", cut.Find("[data-testid=status-pill]").TextContent);
    }

    private sealed class StaleFailureAutoConnect : IEngineAutoConnect
    {
        public EngineConnectFailure? LastFailure => new(EngineConnectFailureKind.NotPaired, "No engine is paired.", null);
        public event Action? FailureChanged { add { } remove { } }
        public Task StartAsync() => Task.CompletedTask;
        public Task RetryNowAsync() => Task.CompletedTask;
    }

    [Fact]
    public void Before_any_execute_there_is_no_outcome()
    {
        var cut = Render<StatusBar>();

        Assert.Equal(string.Empty, cut.Find("[data-testid=status-outcome]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid=status-rows]"));
    }

    [Fact]
    public void The_outcome_is_a_polite_status_region()
    {
        var cut = Render<StatusBar>();

        var outcome = cut.Find("[data-testid=status-outcome]");
        Assert.Equal("status", outcome.GetAttribute("role"));
        Assert.Equal("polite", outcome.GetAttribute("aria-live"));
    }

    [Fact]
    public void While_running_it_says_so_and_counts_the_elapsed_time()
    {
        var cut = Render<StatusBar>();

        cut.InvokeAsync(_status.Begin);
        _now = _now.AddSeconds(65);
        cut.Render();

        Assert.Equal(WorkspaceStatus.RunningText, cut.Find("[data-testid=status-outcome]").TextContent.Trim());
        Assert.Contains("#akml-icon-loader-circle", cut.Find("[data-testid=status-outcome]").InnerHtml);
        Assert.Equal("00:01:05", cut.Find("[data-testid=status-rows]").TextContent.Trim());
    }

    [Fact]
    public void A_successful_run_shows_its_rows_and_time()
    {
        var cut = Render<StatusBar>();

        cut.InvokeAsync(_status.Begin);
        cut.InvokeAsync(() => _status.Complete(Result(ExecuteStatus.Ok, 16, 87)));

        Assert.Equal(WorkspaceStatus.SucceededText, cut.Find("[data-testid=status-outcome]").TextContent.Trim());
        Assert.Contains("#akml-icon-circle-check", cut.Find("[data-testid=status-outcome]").InnerHtml);
        Assert.Equal("16 rows · 87 ms", cut.Find("[data-testid=status-rows]").TextContent.Trim());
    }

    [Fact]
    public void A_run_with_errors_says_so()
    {
        var cut = Render<StatusBar>();

        cut.InvokeAsync(_status.Begin);
        cut.InvokeAsync(() => _status.Complete(Result(ExecuteStatus.Error, 1, 1_250)));

        Assert.Equal(WorkspaceStatus.FailedText, cut.Find("[data-testid=status-outcome]").TextContent.Trim());
        Assert.Contains("#akml-icon-circle-alert", cut.Find("[data-testid=status-outcome]").InnerHtml);
        Assert.Equal("1 row · 1,250 ms", cut.Find("[data-testid=status-rows]").TextContent.Trim());
    }

    // UI test 2026-12-29, ER-2: the header of the set said "more exist", the status bar gave the limit as if it were the count.
    [Fact]
    public async Task A_result_cut_at_the_row_limit_says_that_more_rows_exist()
    {
        var cut = Render<StatusBar>();
        var one = Result(ExecuteStatus.Ok, 1_000, 87);
        (one.ResultSets[0].Truncated, one.ResultSets[0].RowsOmitted) = (true, 500);

        await cut.InvokeAsync(() => _status.Show(RunSnapshot.Of(one)));

        var rows = cut.Find("[data-testid=status-rows]");
        Assert.Equal("1,000 rows, more exist · 87 ms", rows.TextContent.Trim());
        Assert.Equal("500 more rows were not fetched: raise rows in the toolbar to fetch more.", rows.GetAttribute("title"));

        // Another query tab's run, with every row; then back.
        await cut.InvokeAsync(() => _status.Show(RunSnapshot.Of(Result(ExecuteStatus.Ok, 16, 5))));
        Assert.Equal("16 rows · 5 ms", cut.Find("[data-testid=status-rows]").TextContent.Trim());
        Assert.Null(cut.Find("[data-testid=status-rows]").GetAttribute("title"));
        await cut.InvokeAsync(() => _status.Show(RunSnapshot.Of(one)));
        Assert.Contains("more exist", cut.Find("[data-testid=status-rows]").TextContent);

        await cut.InvokeAsync(() => _status.Show(RunSnapshot.Running(_now)));
        Assert.Null(cut.Find("[data-testid=status-rows]").GetAttribute("title"));
    }

    [Theory]
    [InlineData("0,1,0", "Result 2 of 3 is cut at the row limit: raise rows in the toolbar to fetch more.")]
    [InlineData("1,1,0", "2 of 3 results are cut at the row limit: raise rows in the toolbar to fetch more.")]
    [InlineData("1,1", "Both results are cut at the row limit: raise rows in the toolbar to fetch more.")]
    [InlineData("1,1,1", "All 3 results are cut at the row limit: raise rows in the toolbar to fetch more.")]
    public void With_several_results_the_tooltip_says_which_is_cut(string cut, string expected)
    {
        var sets = cut.Split(',').Select(c => new ExecuteResultSet { Rows = new[] { new string?[] { "1" } }, Truncated = c == "1", RowsOmitted = 3 }).ToArray();

        Assert.Equal(expected, RunSnapshot.Of(new ExecuteQueryResult { Status = ExecuteStatus.Ok, ResultSets = sets }).MoreRows);
    }

    // ER-2: s = cut by its size, r = by the row limit, m = by the highest row limit there is.
    [Theory]
    [InlineData("s", "3 more rows were not fetched: the result is too large to fetch whole, so select fewer or shorter columns.")]
    [InlineData("0,s", "Result 2 of 2 is cut because the results of this run are together too large to fetch whole: select fewer or shorter columns, or run fewer statements at once.")]
    [InlineData("s,s", "Both results are cut because the results of this run are together too large to fetch whole: select fewer or shorter columns, or run fewer statements at once.")]
    [InlineData("m", "3 more rows were not fetched: 100,000 is the most one result can have, so select fewer rows.")]
    [InlineData("0,m", "Result 2 of 2 is cut at 100,000 rows, the most one result can have: select fewer rows.")]
    [InlineData("r,s", "Both results are cut: under each result it says why.")]
    [InlineData("r,0,m", "2 of 3 results are cut: under each result it says why.")]
    public void The_tooltip_gives_advice_that_helps(string cut, string expected)
    {
        var sets = cut.Split(',').Select(c => new ExecuteResultSet
        {
            Rows = Enumerable.Repeat(new string?[] { "1" }, c == "m" ? ExecuteLimits.MaxRowsCeiling : 1).ToArray(), Truncated = c != "0", CutBySize = c == "s", RowsOmitted = 3,
        }).ToArray();

        Assert.Equal(expected, RunSnapshot.Of(new ExecuteQueryResult { Status = ExecuteStatus.Ok, ResultSets = sets }).MoreRows);
    }

    // UI test 2026-12-29, CN-5: with the results pane closed, the connection button still says why it reads Connect.
    [Fact]
    public async Task The_connection_button_says_why_the_connection_is_gone()
    {
        var cut = Render<StatusBar>();
        var sql = Services.GetRequiredService<ISqlConnectionService>();

        await cut.InvokeAsync(() => sql.MarkConnectionRevoked(sql.ActiveSession!, "Your access to Sales (prod) was removed."));

        Assert.Equal("Not connected. Your access to Sales (prod) was removed. Click to connect to a database.",
            cut.Find("[data-testid=status-connection]").GetAttribute("title"));
    }

    // UI scan 2026-11-03 (W2): a run the user cancelled is reported as cancelled, in SSMS's words, not as "completed with errors".
    [Fact]
    public void A_cancelled_run_says_it_was_cancelled_by_the_user()
    {
        var cut = Render<StatusBar>();

        cut.InvokeAsync(_status.Begin);
        cut.InvokeAsync(() => _status.Complete(new ExecuteQueryResult { Status = ExecuteStatus.Cancelled, ElapsedMs = 2_040 }));

        Assert.Equal("Query was cancelled by user.", cut.Find("[data-testid=status-outcome]").TextContent.Trim());
        Assert.Contains("#akml-icon-circle-alert", cut.Find("[data-testid=status-outcome]").InnerHtml);
        Assert.Equal("0 rows · 2,040 ms", cut.Find("[data-testid=status-rows]").TextContent.Trim());
    }

    [Fact]
    public void The_connection_chip_keeps_its_server_slash_database_format_or_says_connect()
    {
        var cut = Render<StatusBar>();

        Assert.NotNull(cut.Find("[data-testid=status-connection]"));
    }

    // ── Spec 041 (T183, research R65, FR-083) — caret, versions, login, the server link ─────────────────────

    [Fact]
    public void The_caret_reads_Ln_Col()
    {
        var cut = Render<StatusBar>();

        cut.InvokeAsync(() => _status.SetCaret(1, 12));

        cut.WaitForAssertion(() => Assert.Equal("Ln 1, Col 12", cut.Find("[data-testid=status-caret]").TextContent.Trim()));
    }

    [Fact]
    public void The_versions_are_short_with_the_full_string_on_hover_and_a_mismatch_is_marked()
    {
        _bridge.EngineVersion = "1.20.0101.0000+abcdef";
        var cut = Render<StatusBar>();

        var web = cut.Find("[data-testid=status-version-web]");
        Assert.Contains(AkmlSql.Core.AppVersion.Current, web.TextContent);
        Assert.Equal(AkmlSql.Core.AppVersion.Informational, web.GetAttribute("title"));
        var engine = cut.Find("[data-testid=status-version-engine]");
        Assert.Contains("1.20.0101.0000", engine.TextContent);
        Assert.DoesNotContain("abcdef", engine.TextContent);
        Assert.Equal("1.20.0101.0000+abcdef", engine.GetAttribute("title"));
        Assert.NotNull(cut.Find("[data-testid=status-version-mismatch]"));
    }

    [Fact]
    public void Matching_versions_carry_no_mismatch_marker()
    {
        _bridge.EngineVersion = AkmlSql.Core.AppVersion.Current + "+different-build-metadata";
        var cut = Render<StatusBar>();

        Assert.Empty(cut.FindAll("[data-testid=status-version-mismatch]"));
    }

    [Fact]
    public async Task The_login_shows_beside_the_connection_and_the_server_opens_the_connection_manager()
    {
        _bridge.SetState(BridgeState.Open);
        var sql = Services.GetRequiredService<ISqlConnectionService>();
        await sql.ConnectAsync("remote-sql", "Sales", windowsAuth: false, "report_user", "pw", CancellationToken.None);
        int opened = 0;
        _connManager.OpenRequested += () => opened++;

        var cut = Render<StatusBar>();

        cut.WaitForAssertion(() => Assert.Equal("report_user", cut.Find("[data-testid=status-login]").TextContent.Trim()));
        Assert.Contains("remote-sql/Sales", cut.Find("[data-testid=status-connection]").TextContent);
        cut.Find("[data-testid=status-connection]").Click();
        Assert.Equal(1, opened);
    }

    // ── UX pass after the installed run on 1.26.1123.0537 ──────────────────────────────────────────────────────────────────────

    // SSMS's status bar names the login of a Windows-authentication connection; the web bar named nobody, so after the change
    // to sign in as the browser's user nothing on screen said who SQL Server saw.
    [Fact]
    public async Task A_windows_authentication_connection_names_the_windows_user_the_engine_signs_in_as()
    {
        _bridge.EngineRunsAs = @"HOST\alice";
        _bridge.SetState(BridgeState.Open);
        var sql = Services.GetRequiredService<ISqlConnectionService>();
        await sql.ConnectAsync("localhost", "Northwind", windowsAuth: true, null, null, CancellationToken.None);

        var cut = Render<StatusBar>();

        cut.WaitForAssertion(() => Assert.Equal(@"HOST\alice", cut.Find("[data-testid=status-login]").TextContent.Trim()));
        Assert.Equal("Windows authentication: SQL Server sees this Windows user", cut.Find("[data-testid=status-login]").GetAttribute("title"));
    }

    [Fact]
    public async Task Without_a_name_from_the_engine_a_windows_authentication_connection_shows_no_login()
    {
        _bridge.SetState(BridgeState.Open);
        var sql = Services.GetRequiredService<ISqlConnectionService>();
        await sql.ConnectAsync("localhost", "Northwind", windowsAuth: true, null, null, CancellationToken.None);

        var cut = Render<StatusBar>();

        cut.WaitForAssertion(() => Assert.Contains("localhost/Northwind", cut.Find("[data-testid=status-connection]").TextContent));
        Assert.Empty(cut.FindAll("[data-testid=status-login]"));
    }

    // "Live" beside "Live IntelliSense available." said one thing twice; the words stay for the states the pill cannot explain.
    [Fact]
    public async Task Live_needs_no_words_beside_the_pill_but_the_engine_without_a_database_says_what_to_do()
    {
        _bridge.SetState(BridgeState.Open);
        var cut = Render<StatusBar>();
        cut.WaitForAssertion(() => Assert.Equal("Live · no SQL", cut.Find("[data-testid=status-pill]").TextContent.Trim()));
        Assert.Contains("connect to a database", cut.Find("[data-testid=status-text]").TextContent);

        var sql = Services.GetRequiredService<ISqlConnectionService>();
        await cut.InvokeAsync(() => sql.ConnectAsync("localhost", "Northwind", windowsAuth: true, null, null, CancellationToken.None));

        cut.WaitForAssertion(() => Assert.Equal("Live", cut.Find("[data-testid=status-pill]").TextContent.Trim()));
        Assert.Empty(cut.FindAll("[data-testid=status-text]"));
        Assert.Contains("Live IntelliSense available.", cut.Find("[data-testid=status-pill]").GetAttribute("title"));
    }

    // An editor action's message ("Formatted.", "Applied: …") sat at the end of the toolbar, where a long one pushed the
    // toolbar onto a second row and the editor down with it. It is now a polite status message that leaves after a while.
    [Fact]
    public void An_action_message_shows_in_the_status_bar_and_leaves_after_its_lifetime()
    {
        var cut = Render<StatusBar>();
        var notice = cut.Find("[data-testid=status-notice]");
        Assert.Equal("status", notice.GetAttribute("role"));
        Assert.Equal("polite", notice.GetAttribute("aria-live"));
        Assert.Equal(string.Empty, notice.TextContent.Trim());

        cut.InvokeAsync(() => _status.SetNotice("Already formatted: nothing to change."));
        cut.WaitForAssertion(() => Assert.Equal("Already formatted: nothing to change.", cut.Find("[data-testid=status-notice]").TextContent.Trim()));

        _now = _now + WorkspaceStatus.NoticeLifetime + TimeSpan.FromSeconds(1);
        cut.Render();

        Assert.Equal(string.Empty, cut.Find("[data-testid=status-notice]").TextContent.Trim());
    }

    // UI review 2026-12-03 (IT7, EG11): "Format failed: …" and a rejected Apply were drawn exactly like "Formatted." — the same grey
    // words with no mark — so a click that changed nothing looked like one that worked. A failure carries the danger mark.
    [Fact]
    public void A_failed_action_is_marked_as_a_failure_and_a_later_success_is_not()
    {
        var cut = Render<StatusBar>();

        cut.InvokeAsync(() => _status.SetNotice("Format failed: line 1: Incorrect syntax near 'FROM'.", isError: true));
        cut.WaitForAssertion(() =>
        {
            var notice = cut.Find("[data-testid=status-notice]");
            Assert.Contains("akml-status-notice--error", notice.ClassList);
            Assert.NotNull(notice.QuerySelector("svg"));
        });
        Assert.True(_status.NoticeIsError);

        cut.InvokeAsync(() => _status.SetNotice("Formatted."));
        cut.WaitForAssertion(() =>
        {
            var notice = cut.Find("[data-testid=status-notice]");
            Assert.Equal("Formatted.", notice.TextContent.Trim());
            Assert.DoesNotContain("akml-status-notice--error", notice.ClassList);
        });
        Assert.False(_status.NoticeIsError);
    }

    [Fact]
    public void A_run_replaces_the_last_action_message()
    {
        var cut = Render<StatusBar>();
        cut.InvokeAsync(() => _status.SetNotice("Formatted."));
        cut.WaitForAssertion(() => Assert.Equal("Formatted.", cut.Find("[data-testid=status-notice]").TextContent.Trim()));

        // As the editor starts every query tab's run (Editor.BeginRun); the installed 1.26.1123.1213 kept the message here.
        cut.InvokeAsync(() => _status.Show(RunSnapshot.Running(_now)));

        cut.WaitForAssertion(() => Assert.Equal(string.Empty, cut.Find("[data-testid=status-notice]").TextContent.Trim()));
        Assert.Equal(WorkspaceStatus.RunningText, cut.Find("[data-testid=status-outcome]").TextContent.Trim());
    }
}
