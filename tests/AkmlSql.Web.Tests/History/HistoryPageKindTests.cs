using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Settings;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using HistoryPage = AkmlSql.Web.Pages.History;

namespace AkmlSql.Web.Tests.History;

/// <summary>
/// Spec 042 (task T112, FR-070, FR-071, SC-009). The History page shows the kind of every entry, filters by it from a control
/// and from a <c>kind:</c> term, and on restore points to the saved connection the entry ran on. A page with nothing of
/// PostgreSQL in it, on an engine that has no PostgreSQL, looks as it did.
/// </summary>
public sealed class HistoryPageKindTests : BunitContext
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
            new HistoryEntryDto { Id = 1, SqlText = "SELECT 1", TabTitle = "sql-run", Server = "srv", Database = "db", ExecutedAt = "2026-10-09T10:00:00Z", Kind = 0 },
            new HistoryEntryDto { Id = 2, SqlText = "SELECT now()", TabTitle = "pg-run", Server = "pg1:5432", Database = "northwind", ExecutedAt = "2026-10-08T10:00:00Z", Kind = 1 },
        };

        public List<HistorySearchRequest> Searches { get; } = new();
        public bool IsAvailable => true;

        public Task<HistorySearchResponse> SearchAsync(HistorySearchRequest request, CancellationToken ct)
        {
            Searches.Add(request);
            var wanted = Entries.Where(e => request.Kind == null || e.Kind == request.Kind).ToArray();
            return Task.FromResult(new HistorySearchResponse { Success = true, Entries = wanted, TotalCount = wanted.Length });
        }

        public Task RecordAsync(HistoryRecordRequest request, CancellationToken ct) => Task.CompletedTask;
        public Task<bool> ToggleFavoriteAsync(long id, CancellationToken ct) => Task.FromResult(true);
        public Task<bool> RenameAsync(long id, string newName, CancellationToken ct) => Task.FromResult(true);
        public Task<int> DeleteAsync(long[] ids, CancellationToken ct) => Task.FromResult(ids.Length);
        public Task<int> RemoveOlderThanAsync(long anchorId, bool keepFavorites, CancellationToken ct) => Task.FromResult(0);
        public Task<string?> GetFullSqlAsync(long id, CancellationToken ct) => Task.FromResult<string?>(Entries.First(e => e.Id == id).SqlText);
        public HistoryVersionDto[] Versions { get; set; } = Array.Empty<HistoryVersionDto>();
        public Task<HistoryVersionDto[]> GetVersionsAsync(long id, CancellationToken ct) => Task.FromResult(Versions);
        public Task<(string left, string right)?> GetDiffAsync(long a, long b, CancellationToken ct) => Task.FromResult<(string, string)?>(("", ""));
    }

    private readonly FakeHistory _history = new();
    private readonly FakeNotificationService _notes = new();
    private readonly SettingsPageHost.FakeSql _sql = new();
    private readonly SavedSqlConnectionStore _saved;

    public HistoryPageKindTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var adapter = new InMemoryIndexedDbAdapter();
        _saved = new SavedSqlConnectionStore(adapter);
        var bridge = new FakeEngineBridge();
        bridge.SetState(BridgeState.Open);
        Services.AddSingleton<IHistoryService>(_history);
        Services.AddSingleton<IEngineBridge>(bridge);
        Services.AddSingleton<ISqlConnectionService>(_sql);
        Services.AddSingleton<ISavedSqlConnectionStore>(_saved);
        Services.AddSingleton<IThemeService>(new ThemeService(adapter, new NoopApplier()));
        Services.AddSingleton<IDiagnosticsRingBuffer>(new DiagnosticsRingBuffer(adapter));
        Services.AddSingleton<IEditorSessionStore>(new EditorSessionStore(adapter));
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        Services.AddSingleton<INotificationService>(_notes);
        Services.AddSingleton<IFileDownloader>(new NoDownloads());
        Services.AddSingleton<IQueryTabs, QueryTabs>();   // spec 043: History opens queries in tabs
    }

    // ---- the kind on every entry ---------------------------------------------------------------------------------

    [Fact]
    public void Every_entry_shows_its_kind_once_the_engine_supports_PostgreSQL()
    {
        _sql.EngineSupportsPostgres = true;

        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");

        var badges = page.FindAll("[data-testid=history-kind]");
        Assert.Equal(new[] { "SQL Server", "PostgreSQL" }, badges.Select(b => b.TextContent.Trim()).ToArray());
        Assert.Equal(new[] { "sqlserver", "postgresql" }, badges.Select(b => b.GetAttribute("data-kind")).ToArray());
    }

    [Fact]
    public void A_PostgreSQL_entry_in_the_history_shows_the_kind_even_when_this_engine_does_not_advertise_PostgreSQL()
    {
        _sql.EngineSupportsPostgres = false;

        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");

        Assert.Equal(2, page.FindAll("[data-testid=history-kind]").Count);
        Assert.NotEmpty(page.FindAll("[data-testid=history-kind-filter]"));
    }

    [Fact]
    public void A_page_with_only_SQL_Server_entries_on_an_engine_without_PostgreSQL_is_as_it_was()
    {
        _sql.EngineSupportsPostgres = false;
        _history.Entries.RemoveAll(e => e.Kind != 0);

        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");

        Assert.Empty(page.FindAll("[data-testid=history-kind]"));
        Assert.Empty(page.FindAll("[data-testid=history-kind-filter]"));
    }

    // ---- filtering by kind -----------------------------------------------------------------------------------------

    [Fact]
    public void The_kind_filter_offers_all_SQL_Server_and_PostgreSQL()
    {
        _sql.EngineSupportsPostgres = true;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");

        var options = page.Find("[data-testid=history-kind-filter]").QuerySelectorAll("option");

        Assert.Equal(new[] { "All kinds", "SQL Server", "PostgreSQL" }, options.Select(o => o.TextContent.Trim()).ToArray());
    }

    [Fact]
    public void Choosing_PostgreSQL_asks_for_PostgreSQL_entries_only_and_All_asks_for_both()
    {
        _sql.EngineSupportsPostgres = true;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");

        page.Find("[data-testid=history-kind-filter]").Change("1");

        page.WaitForAssertion(() => Assert.Equal(1, _history.Searches.Last().Kind));
        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-testid=history-row]")));
        Assert.Equal("PostgreSQL", page.Find("[data-testid=history-kind]").TextContent.Trim());

        page.Find("[data-testid=history-kind-filter]").Change("");

        page.WaitForAssertion(() => Assert.Null(_history.Searches.Last().Kind));
        page.WaitForAssertion(() => Assert.Equal(2, page.FindAll("[data-testid=history-row]").Count));
    }

    [Fact]
    public void A_kind_term_in_the_search_is_sent_as_the_kind_and_not_as_text()
    {
        _sql.EngineSupportsPostgres = true;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");

        page.Find("[data-testid=history-search]").Input("now kind:pg");
        page.Find("[data-testid=history-search]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Enter" });

        page.WaitForAssertion(() =>
        {
            var last = _history.Searches.Last();
            Assert.Equal("now", last.SearchText);
            Assert.Equal(1, last.Kind);
        });
    }

    /// <summary>UI test 2026-12-29, RT-19. A name is sent as the lists write it: the engine compares it with its letter case.</summary>
    [Fact]
    public void The_other_terms_are_sent_as_filters()
    {
        _sql.EngineSupportsPostgres = true;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        var box = page.Find("[data-testid=history-search]");

        box.Input("now server:PG1:5432 db:NORTHWIND name:\"pg run\" starred:true");
        page.Find("[data-testid=history-search]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Enter" });

        page.WaitForAssertion(() =>
        {
            var last = _history.Searches.Last();
            Assert.Equal(("now", "pg1:5432", "northwind", "pg run", true), (last.SearchText, last.Server, last.Database, last.NameFilter, last.FavoritesOnly));
        });
    }

    /// <summary>UI test 2026-12-29, RT-20.</summary>
    [Fact]
    public void A_chosen_server_stays_in_its_box_when_no_row_has_it()
    {
        _sql.EngineSupportsPostgres = true;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        page.Find("#akml-hist-server").Change("srv");

        page.Find("[data-testid=history-search]").Input("kind:pg");   // only rows of the other server
        page.Find("[data-testid=history-search]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Enter" });

        page.WaitForAssertion(() => Assert.Equal((1, "srv"), (_history.Searches.Last().Kind, _history.Searches.Last().Server)));
        page.WaitForAssertion(() => Assert.Equal(new[] { "", "pg1:5432", "srv" }, page.FindAll("#akml-hist-server option").Select(o => o.GetAttribute("value"))));
    }

    [Fact]
    public void A_search_without_a_kind_term_sends_the_text_as_typed_and_no_kind()
    {
        _sql.EngineSupportsPostgres = true;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");

        page.Find("[data-testid=history-search]").Input("orders");
        page.Find("[data-testid=history-search]").KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Enter" });

        page.WaitForAssertion(() =>
        {
            var last = _history.Searches.Last();
            Assert.Equal("orders", last.SearchText);
            Assert.Null(last.Kind);
        });
    }

    // ---- restore: the saved connection ---------------------------------------------------------------------------

    private void OpenEntry(IRenderedComponent<HistoryPage> page, int index)
    {
        page.FindAll("[data-testid=history-row]")[index].Click();
        page.WaitForElement("[data-testid=history-open]");
    }

    [Fact]
    public async Task Opening_a_PostgreSQL_entry_on_a_SQL_Server_connection_suggests_the_saved_PostgreSQL_connection()
    {
        _sql.EngineSupportsPostgres = true;
        _sql.IsConnected = true;
        _sql.Kind = DatabaseKind.SqlServer;
        _sql.Server = "srv";
        _sql.Database = "db";
        await _saved.AddAsync(new SavedSqlConnection { Name = "Local PG", Kind = DatabaseKind.PostgreSql, Server = "pg1", Port = 5432, Database = "northwind", Login = "alice", WindowsAuth = false });
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 1);

        page.Find("[data-testid=history-open]").Click();

        page.WaitForAssertion(() =>
        {
            var note = Assert.Single(_notes.Sent);
            Assert.Contains("PostgreSQL", note.Text);
            Assert.Contains("Local PG", note.Text);
        });
    }

    [Fact]
    public async Task Opening_an_entry_that_ran_on_the_active_connection_says_nothing()
    {
        _sql.EngineSupportsPostgres = true;
        _sql.IsConnected = true;
        _sql.Kind = DatabaseKind.PostgreSql;
        _sql.Server = "pg1:5432";
        _sql.Database = "northwind";
        await _saved.AddAsync(new SavedSqlConnection { Name = "Local PG", Kind = DatabaseKind.PostgreSql, Server = "pg1", Port = 5432, Database = "northwind", Login = "alice", WindowsAuth = false });
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 1);

        page.Find("[data-testid=history-open]").Click();

        page.WaitForAssertion(() => Assert.EndsWith("/", Services.GetRequiredService<NavigationManager>().Uri));
        Assert.Empty(_notes.Sent);
    }

    [Fact]
    public void A_PostgreSQL_entry_with_no_saved_connection_still_says_which_kind_it_ran_on()
    {
        _sql.EngineSupportsPostgres = true;
        _sql.IsConnected = true;
        _sql.Kind = DatabaseKind.SqlServer;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 1);

        page.Find("[data-testid=history-open]").Click();

        page.WaitForAssertion(() =>
        {
            var note = Assert.Single(_notes.Sent);
            Assert.Contains("PostgreSQL", note.Text);
            Assert.Contains("pg1:5432", note.Text);
        });
    }

    /// <summary>Re-execute of the PostgreSQL entry with a tab on SQL Server srv/db open.</summary>
    private QueryTab ReExecutePostgresOnSqlServer()
    {
        _sql.EngineSupportsPostgres = true;
        ConnectedTo("srv", "db");
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 1);
        page.Find("[data-testid=history-reexecute]").Click();
        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.Equal("SELECT now()", tabs.Active?.Text));
        Assert.DoesNotContain("autorun", Services.GetRequiredService<NavigationManager>().Uri);
        return tabs.Active!;
    }

    /// <summary>UI test 2026-12-29, RT-18: it was opened on the SQL Server at hand, with words about it that were gone after four seconds. F5 then ran it there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Re_executing_an_entry_of_the_other_kind_asks_and_goes_to_its_own_server(bool runs)
    {
        await _saved.AddAsync(new SavedSqlConnection { Name = "Local PG", Kind = DatabaseKind.PostgreSql, Server = "pg1", Port = 5432, Database = "northwind", Login = "alice", WindowsAuth = false });
        Dialogs.ChooseAnswer = _ => runs ? DialogChoice.Confirm : DialogChoice.Alternate;

        var tab = ReExecutePostgresOnSqlServer();

        Assert.Contains("SQL Server srv/db", Assert.Single(Dialogs.Confirms).Message);
        Assert.Equal((runs, DatabaseKind.PostgreSql, "pg1", "northwind"),
            (tab.AutorunPending, tab.Session.Binding!.Kind, tab.Session.Binding.Server, tab.Session.Binding.Database));
    }

    /// <summary>Nothing goes there: F5 asks for a connection. A run from before the port was recorded says that the port is assumed.</summary>
    [Theory]
    [InlineData("pg1:5432", false)]
    [InlineData("pg1", true)]
    public void With_no_connection_to_the_other_kind_of_server_the_tab_has_none(string server, bool saysPort)
    {
        _history.Entries[1].Server = server;

        var tab = ReExecutePostgresOnSqlServer();

        Assert.False(tab.AutorunPending);
        Assert.Null(tab.Session.Binding);
        var note = Assert.Single(_notes.Sent).Text;
        Assert.Contains($"{server}/northwind", note);
        Assert.Contains("not run", note);
        Assert.Equal(saysPort, note.EndsWith("History does not hold the port of this server. Port 5432 is assumed."));
    }

    [Fact]
    public void An_entry_of_the_other_kind_without_its_place_gets_no_connection_either()
    {
        _history.Entries[1].Database = null;

        var tab = ReExecutePostgresOnSqlServer();

        Assert.False(tab.AutorunPending);
        Assert.Null(tab.Session.Binding);
    }

    [Fact]
    public void Re_executing_an_entry_of_the_same_kind_runs_it_as_before()
    {
        _sql.EngineSupportsPostgres = true;
        _sql.IsConnected = true;
        _sql.Kind = DatabaseKind.SqlServer;
        _sql.Server = "srv";
        _sql.Database = "db";
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 0);

        page.Find("[data-testid=history-reexecute]").Click();

        // Spec 043 (R11): the run flag is the new tab's; the editor runs it once that tab is connected.
        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.True(tabs.Active?.AutorunPending));
        Assert.Equal((int)DatabaseKind.SqlServer, tabs.Active!.AutorunKind);
        Assert.DoesNotContain("autorun", Services.GetRequiredService<NavigationManager>().Uri);
        Assert.Empty(_notes.Sent);
    }

    [Fact]
    public void Re_executing_while_disconnected_carries_the_entrys_kind_so_the_editor_never_runs_it_on_the_other_kind()
    {
        _sql.EngineSupportsPostgres = true;
        _sql.IsConnected = false;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 1);   // the PostgreSQL entry

        page.Find("[data-testid=history-reexecute]").Click();

        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.True(tabs.Active?.AutorunPending));
        Assert.Equal((int)DatabaseKind.PostgreSql, tabs.Active!.AutorunKind);
        Assert.DoesNotContain("autorun", Services.GetRequiredService<NavigationManager>().Uri);   // contracts/web-ui.md §6
    }

    // ---- UI test 2026-12-29, GR-1: a query runs again where it ran, never on whatever database is open -----------------

    private FakeDialogService Dialogs => (FakeDialogService)Services.GetRequiredService<IDialogService>();

    private QueryTab ReExecuteFirstEntry()
    {
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 0);   // ran on srv/db
        page.Find("[data-testid=history-reexecute]").Click();
        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.Equal("SELECT 1", tabs.Active?.Text));
        return tabs.Active!;
    }

    private void ConnectedTo(string server, string database)
    {
        _sql.IsConnected = true;
        _sql.Kind = DatabaseKind.SqlServer;
        _sql.Server = server;
        _sql.Database = database;
    }

    [Fact]
    public async Task Re_executing_an_entry_of_another_database_asks_and_runs_it_on_the_saved_connection_it_ran_on()
    {
        ConnectedTo("srv", "other");
        await _saved.AddAsync(new SavedSqlConnection { Name = "Elsewhere", Server = "srv", Database = "other" });
        await _saved.AddAsync(new SavedSqlConnection { Name = "Orders", Server = "SRV", Database = "DB" });

        var tab = ReExecuteFirstEntry();

        var asked = Assert.Single(Dialogs.Confirms);
        Assert.Contains("srv/db", asked.Message);
        Assert.Contains("srv/other", asked.Message);
        Assert.True(tab.AutorunPending);
        Assert.Equal(new HistoryPlace(DatabaseKind.SqlServer, "srv", "db"), tab.AutorunPlace);
        Assert.Equal(("SRV", "DB"), (tab.Session.Binding!.Server, tab.Session.Binding.Database));
        Assert.Empty(_notes.Sent);
    }

    /// <summary>The runs of one query can be of different databases: the last one may have been on the copy, the one before on the original.</summary>
    [Fact]
    public async Task An_earlier_version_runs_where_that_version_ran()
    {
        ConnectedTo("srv", "db");   // where the query ran last
        await _saved.AddAsync(new SavedSqlConnection { Name = "Archive", Server = "srv", Database = "archive" });
        _history.Versions = new[]
        {
            new HistoryVersionDto { Id = 1, SqlText = "SELECT 1", SavedAt = "2026-10-09T10:00:00Z", Server = "srv", Database = "db" },
            new HistoryVersionDto { Id = 9, SqlText = "SELECT 0", SavedAt = "2026-10-07T10:00:00Z", Server = "srv", Database = "archive" },
        };
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 0);
        Assert.Contains("srv · db", page.Find("[data-testid=history-place]").TextContent);

        var earlier = page.WaitForElements("[data-testid=history-version]")[1];
        Assert.Contains("srv · archive", earlier.TextContent);
        earlier.Click();

        Assert.Contains("srv · archive", page.Find("[data-testid=history-place]").TextContent);
        page.Find("[data-testid=history-reexecute]").Click();
        var tabs = Services.GetRequiredService<IQueryTabs>();
        page.WaitForAssertion(() => Assert.Equal("SELECT 0", tabs.Active?.Text));
        Assert.Contains("srv/archive", Assert.Single(Dialogs.Confirms).Message);
        Assert.Equal(new HistoryPlace(DatabaseKind.SqlServer, "srv", "archive"), tabs.Active!.AutorunPlace);
        Assert.Equal("archive", tabs.Active.Session.Binding!.Database);
    }

    [Fact]
    public async Task Open_without_running_opens_it_on_that_connection_and_Cancel_opens_nothing()
    {
        ConnectedTo("srv", "other");
        await _saved.AddAsync(new SavedSqlConnection { Name = "Orders", Server = "srv", Database = "db" });
        Dialogs.ChooseAnswer = _ => DialogChoice.Alternate;

        var tab = ReExecuteFirstEntry();
        Assert.False(tab.AutorunPending);
        Assert.Equal("db", tab.Session.Binding!.Database);

        Dialogs.ChooseAnswer = _ => DialogChoice.Cancel;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 1);
        _sql.Kind = DatabaseKind.PostgreSql;
        _sql.Server = "pg2:5432";
        await _saved.AddAsync(new SavedSqlConnection { Name = "PG", Kind = DatabaseKind.PostgreSql, Server = "pg1", Login = "alice", Database = "northwind", WindowsAuth = false });
        int asked = Dialogs.Confirms.Count;
        page.Find("[data-testid=history-reexecute]").Click();
        page.WaitForAssertion(() => Assert.Equal(asked + 1, Dialogs.Confirms.Count));
        Assert.Single(Services.GetRequiredService<IQueryTabs>().Tabs);
    }

    [Fact]
    public async Task A_saved_connection_to_another_database_of_the_server_is_used_with_the_database_the_query_ran_on()
    {
        await _saved.AddAsync(new SavedSqlConnection { Name = "Server", Server = "srv", Database = "master" });

        var tab = ReExecuteFirstEntry();   // nothing is connected, so there is nothing to ask

        Assert.Empty(Dialogs.Confirms);
        Assert.True(tab.AutorunPending);
        Assert.Equal("db", tab.Session.Binding!.Database);
    }

    [Fact]
    public void With_no_connection_to_go_back_to_it_is_opened_without_one_and_not_run()
    {
        ConnectedTo("srv2", "db");

        var tab = ReExecuteFirstEntry();

        Assert.False(tab.AutorunPending);
        Assert.Null(tab.Session.Binding);   // F5 asks for a connection; it does not run on srv2
        var note = Assert.Single(_notes.Sent).Text;
        Assert.Contains("srv/db", note);
        Assert.Contains("srv2/db", note);
        Assert.Contains("not run", note);
    }

    [Fact]
    public void An_entry_that_does_not_say_where_it_ran_is_not_run()
    {
        ConnectedTo("srv", "db");
        _history.Entries[0].Database = null;

        var tab = ReExecuteFirstEntry();

        Assert.False(tab.AutorunPending);
        Assert.Contains("not run", Assert.Single(_notes.Sent).Text);
    }

    [Theory]
    [InlineData(0, "srv", "db", "SRV", "Db", true)]
    [InlineData(0, "srv", "db", "srv,1433", "db", false)]
    [InlineData(0, "srv", "db", "srv", "db2", false)]
    [InlineData(1, "pg1:5432", "app", "PG1:5432", "app", true)]
    [InlineData(1, "pg1:5432", "app", "pg1:5433", "app", false)]
    [InlineData(1, "pg1:5432", "app", "pg1", "app", true)]     // no port is 5432
    [InlineData(1, "pg1:5433", "app", "pg1", "app", false)]
    [InlineData(1, "pg1", "app", "pg1:5433", "app", false)]
    [InlineData(1, "pg1,5433", "app", "pg1:5433", "app", true)] // a shared connection writes its port after a comma
    [InlineData(1, "pg1,5433", "app", "pg1,5432", "app", false)]
    [InlineData(1, "[::1]:5432", "app", "[::1]:5433", "app", false)]
    [InlineData(1, "[::1]:5432", "app", "::1", "app", true)]
    [InlineData(1, "pg1:5432", "app", "pg1:5432", "App", false)]
    public void A_place_is_compared_as_its_server_compares_names(int kind, string server, string database, string onServer, string onDatabase, bool same)
    {
        var place = new HistoryPlace((DatabaseKind)kind, server, database);
        Assert.Equal(same, place.Is((DatabaseKind)kind, onServer, onDatabase));
        Assert.False(place.Is((DatabaseKind)(1 - kind), server, database));
        Assert.False(place.Is((DatabaseKind)kind, null, database));
    }

    [Theory]
    [InlineData("pg1", null, "pg1:5432")]
    [InlineData("pg1", 5433, "pg1:5433")]
    [InlineData("pg1,5433", null, "pg1:5433")]
    [InlineData("pg1:5433", 5432, "pg1:5433")]
    [InlineData("::1", 5433, "[::1]:5433")]
    [InlineData("[::1]:5433", null, "[::1]:5433")]
    public void A_PostgreSQL_server_is_written_in_one_form_with_its_port(string server, int? port, string text)
    {
        Assert.Equal(text, HistoryPlace.ServerText(DatabaseKind.PostgreSql, server, port));
        Assert.False(new HistoryPlace(DatabaseKind.PostgreSql, text, "app").IsPortUnknown);
        Assert.Equal(server, HistoryPlace.ServerText(DatabaseKind.SqlServer, server, port));
    }

    /// <summary>Without a port the entry can come from any server of that host: it runs only after a question.</summary>
    [Fact]
    public void An_entry_without_a_port_is_not_run_without_a_question()
    {
        _sql.EngineSupportsPostgres = true;
        _sql.IsConnected = true;
        _sql.Kind = DatabaseKind.PostgreSql;
        _sql.Server = "pg1:5432";
        _sql.Database = "northwind";
        _history.Entries[1].Server = "pg1";
        _history.Entries[1].Database = "northwind";
        Dialogs.ChooseAnswer = _ => DialogChoice.Alternate;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 1);

        page.Find("[data-testid=history-reexecute]").Click();

        page.WaitForAssertion(() => Assert.Contains("Port 5432", Assert.Single(Assert.Single(Dialogs.Confirms).Details!)));
        Assert.False(Services.GetRequiredService<IQueryTabs>().Active!.AutorunPending);
    }

    [Theory]
    [InlineData("SELECT 1;\nGO\nUSE tempdb;", true)]
    [InlineData("DELETE dbo.t; use [other]", true)]
    [InlineData("USE tempdb;\nGO\nSELECT 1", false)]                     // starts there from anywhere
    [InlineData("-- first\nUSE a; SELECT 1; USE b;", false)]
    [InlineData("SELECT 1 -- USE tempdb", false)]
    [InlineData("SELECT 'USE tempdb'", false)]
    [InlineData("SELECT * FROM t OPTION (USE HINT ('X'))", false)]
    [InlineData("SELECT * FROM t OPTION (USE PLAN N'<x/>')", false)]
    [InlineData("SELECT [use] FROM t", false)]
    [InlineData("", false)]
    public void Only_a_USE_after_another_statement_makes_the_start_doubtful(string sql, bool doubtful) =>
        Assert.Equal(doubtful, WebHistoryLogic.ChangesDatabaseOnTheWay(sql));

    /// <summary>An entry of an earlier release holds the database the script ended in.</summary>
    [Fact]
    public void A_script_that_changes_its_database_on_the_way_asks_before_it_runs()
    {
        ConnectedTo("srv", "db");
        _history.Entries[0].SqlText = "SELECT 1;\nUSE db;";
        Dialogs.ChooseAnswer = _ => DialogChoice.Cancel;
        var page = Render<HistoryPage>();
        page.WaitForElement("[data-testid=history-row]");
        OpenEntry(page, 0);
        page.Find("[data-testid=history-reexecute]").Click();
        page.WaitForAssertion(() => Assert.Contains("USE", Assert.Single(Assert.Single(Dialogs.Confirms).Details!)));
        Assert.DoesNotContain(Services.GetRequiredService<IQueryTabs>().Tabs, t => t.AutorunPending || t.Text.Length > 0);

        Dialogs.ChooseAnswer = _ => DialogChoice.Confirm;
        page.Find("[data-testid=history-reexecute]").Click();
        page.WaitForAssertion(() => Assert.True(Services.GetRequiredService<IQueryTabs>().Active!.AutorunPending));
    }

    [Fact]
    public void A_shared_connection_limited_to_other_databases_is_not_a_way_back()
    {
        var limited = new SavedSqlConnection { SharedConnectionId = "s1", Server = "srv", Database = "sales", AllowedDatabases = new[] { "sales", "stock" } };
        Assert.Null(WebHistoryLogic.FindConnectionFor(new[] { limited }, new HistoryPlace(DatabaseKind.SqlServer, "srv", "db")));
        Assert.Same(limited, WebHistoryLogic.FindConnectionFor(new[] { limited }, new HistoryPlace(DatabaseKind.SqlServer, "srv", "Stock")));
    }
}
