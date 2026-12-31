using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Models.History;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Settings;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using HistoryPage = AkmlSql.Web.Pages.History;

namespace AkmlSql.Web.Tests.History;

/// <summary>
/// UI test 2026-12-29, HS-1 to HS-3 (review of the fixes): the list on the screen is older than History. Entries run again, or are
/// deleted in another window, while they are read, compared, exported or removed. The page over its real service and an engine that
/// keeps queries with several runs, answers as the classic, the Team or an older engine does, and can stop answering.
/// </summary>
public sealed class HistoryLiveListTests : BunitContext
{
    private const string Gone = "This entry is no longer in History.";

    private sealed record Run(long Id, string Sql, DateTime At);

    private sealed class Query
    {
        public required string Key { get; init; }
        public bool Starred { get; init; }
        public List<Run> Runs { get; } = new();   // the oldest first
        public DateTime Last => Runs[^1].At;
    }

    private sealed class Engine
    {
        public List<Query> Queries { get; } = new();
        public bool Team { get; init; }
        /// <summary>From before the count of older entries, the row-wise removal and (Team) the answer for an entry that is gone.</summary>
        public bool Older { get; init; }
        public Func<HistoryActionRequest, bool> Silent { get; set; } = _ => false;
        public List<HistoryActionRequest> Asked { get; } = new();
        private long _nextId = 1;

        public Query Add(string key, string sql, int daysAgo, bool starred = false)
        {
            var query = Queries.Find(q => q.Key == key);
            if (query == null) Queries.Add(query = new Query { Key = key, Starred = starred });
            query.Runs.Add(new Run(_nextId++, sql, new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc).AddDays(-daysAgo)));
            return query;
        }

        private Run? Find(long id) => Queries.SelectMany(q => q.Runs).FirstOrDefault(r => r.Id == id);
        private Query? QueryOf(long id) => Queries.Find(q => q.Runs.Exists(r => r.Id == id));

        public object Answer(int type, object message)
        {
            if (type == MessageTypes.HistorySearch) return Search((HistorySearchRequest)message);
            var request = (HistoryActionRequest)message;
            Asked.Add(request);
            if (Silent(request)) throw new TimeoutException("no answer");
            var refused = new HistoryActionResponse { Error = "Entry not found" };
            if (Team && request.EntryIds.Any(id => Find(id) == null)
                     && !(request.Action == HistoryActions.CountDeletion && !Older && request.EntryIds.All(id => Find(id) == null))) return refused;
            var found = request.EntryIds.Select(QueryOf).OfType<Query>().Distinct().ToList();
            switch (request.Action)
            {
                case HistoryActions.GetFullSql:
                    return Find(request.EntryIds[0]) is { } run ? new HistoryActionResponse { Success = true, FullSqlText = run.Sql } : refused;
                case HistoryActions.GetEntries:
                    return new HistoryActionResponse { Success = true, Entries = request.EntryIds.Select(Find).OfType<Run>().Select(r => new HistoryEntryDto { Id = r.Id, SqlText = r.Sql }).ToArray() };
                case HistoryActions.GetVersions:
                    return new HistoryActionResponse { Success = true, Versions = found.Count == 0 ? Array.Empty<HistoryVersionDto>() : Versions(found[0], request.EntryIds[0]) };
                case HistoryActions.GetDiff:
                    return Find(request.EntryIds[0]) is { } a && Find(request.EntryIds[1]) is { } b
                        ? new HistoryActionResponse { Success = true, DiffLeftSql = a.Sql, DiffRightSql = b.Sql }
                        : new HistoryActionResponse { Error = "One or both entries not found" };
                case HistoryActions.Rename:
                    return new HistoryActionResponse { Success = found.Count > 0 };
                case HistoryActions.Delete:
                    Queries.RemoveAll(found.Contains);
                    return new HistoryActionResponse { Success = true, DeletedCount = found.Sum(q => q.Runs.Count) };
                case HistoryActions.CountDeletion when !Older:
                    return new HistoryActionResponse { Success = true, RunCount = found.Sum(q => q.Runs.Count), VersionCount = found.Sum(q => q.Runs.Count) };
                case HistoryActions.CountOlder when !Older:
                case HistoryActions.RemoveOlderThan:
                    return RemoveOlder(request);
                default:
                    return new HistoryActionResponse { Error = $"Unknown action: {request.Action}" };
            }
        }

        private HistoryActionResponse RemoveOlder(HistoryActionRequest request)
        {
            if (Find(request.EntryIds[0]) is not { } anchor)
                return Older ? new HistoryActionResponse { Success = true } : new HistoryActionResponse { Error = "Entry not found" };
            if (Older)
            {
                var runs = Queries.Where(q => !q.Starred).Sum(q => q.Runs.RemoveAll(r => r.At < anchor.At));
                Queries.RemoveAll(q => q.Runs.Count == 0);
                return new HistoryActionResponse { Success = true, DeletedCount = runs };
            }
            Assert.True(request.GroupScope);
            Assert.True(request.KeepFavorites);
            var older = Queries.Where(q => !q.Starred && q.Last < anchor.At).ToList();
            if (request.Action == HistoryActions.RemoveOlderThan) Queries.RemoveAll(older.Contains);
            return new HistoryActionResponse { Success = true, EntryCount = older.Count, DeletedCount = older.Sum(q => q.Runs.Count) };
        }

        private static HistoryVersionDto[] Versions(Query query, long entry) => query.Runs.AsEnumerable().Reverse()
            .DistinctBy(r => HistoryEntryVersions.HashOf(r.Sql))
            .Select(r => new HistoryVersionDto { Id = r.Id, SqlText = r.Sql, SavedAt = r.At.ToString("O"), Server = "srv", Database = "db", Kind = 0, IsEntry = r.Id == entry }).ToArray();

        private HistorySearchResponse Search(HistorySearchRequest request)
        {
            var rows = Queries.Where(q => request.SearchText == null || q.Runs[^1].Sql.Contains(request.SearchText)).OrderByDescending(q => q.Last).ToList();
            return new HistorySearchResponse
            {
                Success = true, TotalCount = rows.Count,
                Entries = rows.Skip(request.Offset).Take(request.Limit).Select(q => new HistoryEntryDto
                {
                    Id = q.Runs[^1].Id, SqlText = q.Runs[^1].Sql.Length > 500 ? q.Runs[^1].Sql[..500] : q.Runs[^1].Sql, TabTitle = q.Key, SessionKey = q.Key,
                    ContentHash = HistoryEntryVersions.HashOf(q.Runs[^1].Sql), Server = "srv", Database = "db", ExecutedAt = q.Last.ToString("O"),
                    ExecutionCount = q.Runs.Count, VersionCount = Versions(q, 0).Length, IsFavorite = q.Starred,
                }).ToArray(),
            };
        }
    }

    private sealed class NoThemeApply : IThemeApplier
    {
        public Task ApplyAsync(ThemeMode mode) => Task.CompletedTask;
        public Task ForgetAsync() => Task.CompletedTask;
    }

    private sealed class NoDownload : IFileDownloader
    {
        public Task DownloadTextAsync(string name, string mime, string text, bool bom) => Task.CompletedTask;
    }

    /// <summary>The page's service with the slow requests held back until <see cref="Free"/>.</summary>
    private sealed class Slow(IHistoryService inner) : IHistoryService
    {
        public TaskCompletionSource Free { get; } = new();
        public int Counted { get; private set; }

        /// <summary>Holds the next answers with the text of one entry back.</summary>
        public TaskCompletionSource? Text { get; set; }

        public async Task<IReadOnlyDictionary<long, string>?> GetFullSqlAsync(long[] ids, CancellationToken ct)
        {
            await Free.Task;
            return await inner.GetFullSqlAsync(ids, ct);
        }

        public async Task<(HistoryAnswer Answer, int? Entries)> CountOlderAsync(long anchorId, bool keepFavorites, CancellationToken ct)
        {
            Counted++;
            await Free.Task;
            return await inner.CountOlderAsync(anchorId, keepFavorites, ct);
        }

        public bool IsAvailable => inner.IsAvailable;
        public Task<HistorySearchResponse> SearchAsync(HistorySearchRequest request, CancellationToken ct) => inner.SearchAsync(request, ct);
        public Task RecordAsync(HistoryRecordRequest request, CancellationToken ct) => inner.RecordAsync(request, ct);
        public Task<bool> ToggleFavoriteAsync(long id, CancellationToken ct) => inner.ToggleFavoriteAsync(id, ct);
        public Task<bool> RenameAsync(long id, string newName, CancellationToken ct) => inner.RenameAsync(id, newName, ct);
        public Task<int> DeleteAsync(long[] ids, CancellationToken ct) => inner.DeleteAsync(ids, ct);
        public Task<int> RemoveOlderThanAsync(long anchorId, bool keepFavorites, CancellationToken ct) => inner.RemoveOlderThanAsync(anchorId, keepFavorites, ct);
        public async Task<string?> GetFullSqlAsync(long id, CancellationToken ct)
        {
            if (Text is { } text) await text.Task;
            return await inner.GetFullSqlAsync(id, ct);
        }

        public Task<HistoryVersionDto[]> GetVersionsAsync(long id, CancellationToken ct) => inner.GetVersionsAsync(id, ct);
        public Task<(string left, string right)?> GetDiffAsync(long a, long b, CancellationToken ct) => inner.GetDiffAsync(a, b, ct);
    }

    private Slow? _slow;
    private Engine _engine = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNotificationService _notes = new();
    private BunitJSModuleInterop _download = null!, _ui = null!;

    private IRenderedComponent<HistoryPage> Open(Engine? engine = null, int rows = 0, bool slow = false)
    {
        if (engine != null) _engine = engine;
        JSInterop.Mode = JSRuntimeMode.Loose;
        (_download = JSInterop.SetupModule("./js/akml-download.js")).Mode = JSRuntimeMode.Loose;
        (_ui = JSInterop.SetupModule("./js/akml-ui.js")).Mode = JSRuntimeMode.Loose;
        var adapter = new InMemoryIndexedDbAdapter();
        var bridge = new FakeEngineBridge { RequestAnswer = (type, request) => _engine.Answer(type, request) };
        bridge.SetState(BridgeState.Open);
        IHistoryService service = new HistoryService(bridge, new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<IHistoryService>(slow ? _slow = new Slow(service) : service);
        Services.AddSingleton<IEngineBridge>(bridge);
        Services.AddSingleton<ISqlConnectionService>(new SettingsPageHost.FakeSql());
        Services.AddSingleton<IThemeService>(new ThemeService(adapter, new NoThemeApply()));
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<IEditorSessionStore>(new EditorSessionStore(adapter));
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<INotificationService>(_notes);
        Services.AddSingleton<IFileDownloader>(new NoDownload());
        Services.AddSingleton<IQueryTabs, QueryTabs>();
        var page = Render<HistoryPage>();
        page.WaitForAssertion(() => Assert.Equal(rows > 0 ? rows : Math.Min(100, _engine.Queries.Count), page.FindAll("[data-testid=history-row]").Count));
        return page;
    }

    private static string[] Rows(IRenderedComponent<HistoryPage> page) => page.FindAll(".akml-hist-name").Select(n => n.TextContent).ToArray();

    private static void Choose(IRenderedComponent<HistoryPage> page, string name)
    {
        // Found and pressed in one step: a search may be drawing the list again.
        page.InvokeAsync(() => page.FindAll("[data-testid=history-row]").Single(r => r.QuerySelector(".akml-hist-name")!.TextContent == name).Click());
        page.WaitForAssertion(() => Assert.Equal(name, page.Find(".akml-hist-pname").TextContent));
    }

    private static void Tick(IRenderedComponent<HistoryPage> page, string name, bool on = true) => page.FindAll("[data-testid=history-row]")
        .Single(r => r.QuerySelector(".akml-hist-name")!.TextContent == name).QuerySelector(".akml-hist-cmp")!.Change(on);

    private static string[] Ticked(IRenderedComponent<HistoryPage> page) => page.FindAll("[data-testid=history-row]")
        .Where(r => r.QuerySelector(".akml-hist-cmp")!.HasAttribute("checked")).Select(r => r.QuerySelector(".akml-hist-name")!.TextContent).ToArray();

    private static void Press(IRenderedComponent<HistoryPage> page, string id) => page.Find($"[data-testid={id}]").Click();

    private string Said() => Assert.Single(_notes.Sent).Text;

    /// <summary>daily (three versions, also a month ago), weekly (chosen), monthly and yearly, and a starred one of long ago.</summary>
    private static Engine Several(bool team = false, bool older = false)
    {
        var engine = new Engine { Team = team, Older = older };
        engine.Add("daily", "SELECT 'first'", 40);
        engine.Add("daily", "SELECT 'second'", 20);
        engine.Add("daily", "SELECT 'third'", 1);
        engine.Add("weekly", "SELECT 'w1'", 30);
        engine.Add("weekly", "SELECT 'w2'", 7);
        engine.Add("monthly", "SELECT 'm1'", 60);
        engine.Add("monthly", "SELECT 'm2'", 30);
        engine.Add("yearly", "SELECT 'y'", 300);
        engine.Add("kept", "SELECT 'k'", 400, starred: true);
        return engine;
    }

    // -- HS-2: Remove older ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Remove_older_says_how_many_entries_go_and_leaves_the_versions_of_the_others(bool team)
    {
        var page = Open(Several(team));
        Choose(page, "weekly");
        var time = page.Find(".akml-hist-ptime").TextContent;

        Press(page, "history-remove-older");

        Assert.Equal($"Remove the 2 entries that last ran before this one ({time}), with all their runs and versions? Favorites are kept. This cannot be undone.",
            Assert.Single(_dialogs.Confirms).Message);
        page.WaitForAssertion(() => Assert.Equal("Removed 2 older entries.", Said()));
        page.WaitForAssertion(() => Assert.Equal(new[] { "daily", "weekly", "kept" }, Rows(page)));
        Assert.Equal("weekly", page.Find(".akml-hist-pname").TextContent);
        Assert.Equal(new[] { 3, 2, 1 }, _engine.Queries.Select(q => q.Runs.Count).ToArray());
        Assert.Equal(2, page.FindAll("[data-testid=history-version]").Count);
    }

    [Fact]
    public void Remove_older_of_one_entry_and_of_none()
    {
        var page = Open(Several());
        Choose(page, "monthly");
        Press(page, "history-remove-older");
        Assert.StartsWith("Remove the 1 entry that last ran before this one (", _dialogs.Confirms[0].Message);
        Assert.Contains("), with all its runs and versions?", _dialogs.Confirms[0].Message);
        page.WaitForAssertion(() => Assert.Equal("Removed 1 older entry.", Said()));

        _notes.Sent.Clear();
        Press(page, "history-remove-older");
        page.WaitForAssertion(() => Assert.Equal("There are no older entries to remove. Favorites are kept.", Said()));
        Assert.Single(_dialogs.Confirms);
        Assert.Equal(3, _engine.Queries[0].Runs.Count);
    }

    [Fact]
    public void An_engine_that_removes_single_runs_is_described_as_it_is()
    {
        var page = Open(Several(older: true));
        Choose(page, "weekly");
        var time = page.Find(".akml-hist-ptime").TextContent;

        Press(page, "history-remove-older");

        Assert.Equal($"Remove what is older than this entry ({time})? Favorites are kept. How many entries go is not known, and this one and newer ones can lose earlier runs and versions. This cannot be undone.",
            Assert.Single(_dialogs.Confirms).Message);
        page.WaitForAssertion(() => Assert.Equal("Removed 6 older runs.", Said()));
        // The chosen entry has one version left: the list of versions follows.
        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-testid=history-version]")));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Remove_older_of_an_entry_that_is_gone_asks_nothing(bool team, bool older)
    {
        var page = Open(Several(team, older));
        Choose(page, "weekly");
        _engine.Queries.RemoveAll(q => q.Key == "weekly");

        Press(page, "history-remove-older");

        page.WaitForAssertion(() => Assert.Equal(Gone, Said()));
        Assert.Empty(_dialogs.Confirms);
        page.WaitForAssertion(() => Assert.DoesNotContain("weekly", Rows(page)));
        Assert.Equal(4, _engine.Queries.Count);
    }

    [Fact]
    public void A_removal_that_the_engine_does_not_confirm_is_no_success()
    {
        var page = Open(Several());
        Choose(page, "weekly");
        _engine.Silent = r => r.Action == HistoryActions.RemoveOlderThan;

        Press(page, "history-remove-older");

        page.WaitForAssertion(() => Assert.Equal(("The engine did not confirm the removal. Check the list and try again.", NotificationKind.Error), Assert.Single(_notes.Sent)));
    }

    [Fact]
    public void Remove_older_pressed_twice_asks_once_and_not_for_an_entry_that_is_no_longer_chosen()
    {
        var page = Open(Several(), slow: true);
        Choose(page, "weekly");
        Press(page, "history-remove-older");
        Assert.Equal("true", page.Find("[data-testid=history-remove-older]").GetAttribute("aria-disabled"));
        Press(page, "history-remove-older");
        Assert.Equal(1, _slow!.Counted);
        Choose(page, "daily");

        page.InvokeAsync(_slow.Free.SetResult);

        page.WaitForAssertion(() => Assert.False(page.Find("[data-testid=history-remove-older]").HasAttribute("aria-disabled")));
        Assert.Empty(_dialogs.Confirms);
        Press(page, "history-remove-older");
        page.WaitForAssertion(() => Assert.Contains("the 3 entries", Assert.Single(_dialogs.Confirms).Message));
    }

    // -- HS-3: Delete ----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Deleting_an_entry_that_is_gone_says_so_and_asks_nothing(bool team, bool older)
    {
        var page = Open(Several(team, older));
        Choose(page, "weekly");
        _engine.Queries.RemoveAll(q => q.Key == "weekly");

        Press(page, "history-delete");

        page.WaitForAssertion(() => Assert.Equal(Gone, Said()));
        Assert.Empty(_dialogs.Confirms);
        page.WaitForAssertion(() => Assert.Equal("monthly", page.Find(".akml-hist-pname").TextContent));   // the one that takes its place
        Assert.DoesNotContain("weekly", Rows(page));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_entry_that_goes_while_the_question_is_open_is_no_error(bool team)
    {
        var page = Open(Several(team));
        Choose(page, "weekly");
        _dialogs.ConfirmAnswer = _ => { _engine.Queries.RemoveAll(q => q.Key == "weekly"); return true; };

        Press(page, "history-delete");

        page.WaitForAssertion(() => Assert.Equal(Gone, Said()));
        page.WaitForAssertion(() => Assert.DoesNotContain("weekly", Rows(page)));
    }

    /// <summary>HS-9: a run recorded while the question was open went too, although the question had named two.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void A_run_recorded_while_the_question_was_open_is_asked_about_too(bool team, bool goesOn)
    {
        var page = Open(Several(team));
        Choose(page, "weekly");
        _dialogs.ConfirmAnswer = _ =>
        {
            if (_dialogs.Confirms.Count > 1) return goesOn;
            _engine.Add("weekly", "SELECT 'w3'", 0);
            return true;
        };

        Press(page, "history-delete");

        page.WaitForAssertion(() => Assert.Equal(2, _dialogs.Confirms.Count));
        Assert.Equal("Delete “weekly” from History? All its 2 runs and 2 versions are deleted. This cannot be undone.", _dialogs.Confirms[0].Message);
        Assert.Equal("This query ran again meanwhile. Delete “weekly” from History? All its 3 runs and 3 versions are deleted. This cannot be undone.", _dialogs.Confirms[1].Message);
        if (goesOn) page.WaitForAssertion(() => Assert.DoesNotContain("weekly", Rows(page)));
        else Assert.Contains(_engine.Queries, q => q.Key == "weekly");
        Assert.Equal(goesOn ? 1 : 0, _engine.Asked.Count(a => a.Action == HistoryActions.Delete));
    }

    /// <summary>HS-10: the last row was pushed off the list by a new query, and with it the text that was being read.</summary>
    [Fact]
    public void The_last_row_of_the_list_stays_chosen_when_new_queries_come()
    {
        var page = Open(Many(150));
        Choose(page, "q99");
        for (var i = 1; i <= 3; i++) _engine.Add("new" + i, "SELECT " + i, -i);

        Press(page, "history-refresh");

        page.WaitForAssertion(() => Assert.Equal("new3", Rows(page)[0]));
        Assert.Equal("q99", page.Find(".akml-hist-pname").TextContent);
        Assert.Equal("q99", page.Find(".akml-hist-row.is-selected .akml-hist-name").TextContent);
        Press(page, "history-refresh");
        page.WaitForAssertion(() => Assert.Equal("q99", page.Find(".akml-hist-row.is-selected .akml-hist-name").TextContent));
        Assert.InRange(Rows(page).Length, 103, 125);   // it does not grow with every refresh
    }

    [Fact]
    public void A_name_that_was_not_saved_is_said()
    {
        var page = Open(Several(team: true));
        Choose(page, "weekly");
        _dialogs.PromptAnswer = _ => "other";
        _engine.Silent = r => r.Action == HistoryActions.Rename;
        Press(page, "history-rename");
        page.WaitForAssertion(() => Assert.Equal(("The entry could not be renamed. Try again.", NotificationKind.Error), Assert.Single(_notes.Sent)));

        _notes.Sent.Clear();
        _engine.Queries.RemoveAll(q => q.Key == "weekly");
        Press(page, "history-rename");
        page.WaitForAssertion(() => Assert.Equal(Gone, Said()));
        page.WaitForAssertion(() => Assert.DoesNotContain("weekly", Rows(page)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Choosing_an_entry_that_is_gone_does_not_offer_to_load_it_again(bool team)
    {
        var page = Open(Several(team));
        _engine.Queries.RemoveAll(q => q.Key == "weekly");

        Choose(page, "weekly");

        page.WaitForAssertion(() => Assert.Contains("This entry is no longer in History.", page.Find("[data-testid=history-excerpt-notice]").TextContent));
        Assert.Empty(page.FindAll("[data-testid=history-detail-retry]"));
        Assert.True(page.Find("[data-testid=history-open]").HasAttribute("disabled"));
    }

    // -- HS-1: Export ----------------------------------------------------------------------------------------------------

    private static string Long(string name) => $"SELECT '{name}{new string('x', 600)}' WHERE 1 = 0 -- end of {name}";

    private static Engine Many(int count, bool team = false)
    {
        var engine = new Engine { Team = team };
        for (var i = 0; i < count; i++) engine.Add("q" + i, Long("q" + i + "."), i);
        return engine;
    }

    private static void Export(IRenderedComponent<HistoryPage> page, string format = "sql") => page.Find("select[aria-label='Export visible entries']").Change(format);

    private byte[][] Parts() => (byte[][])Assert.Single(_download.Invocations["downloadBytes"]).Arguments[1]!;

    private string Exported() => System.Text.Encoding.UTF8.GetString(Parts().SelectMany(part => part).ToArray());

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_whole_texts_are_asked_for_together(bool team)
    {
        var page = Open(Many(100, team));
        _engine.Asked.Clear();

        Export(page);

        page.WaitForAssertion(() => Assert.Equal("Exported 100 entries (sql).", Said()));
        Assert.Equal(100, Exported().Split("-- end of ").Length - 1);
        Assert.Single(_engine.Asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_entry_deleted_meanwhile_does_not_cost_the_export(bool team)
    {
        var page = Open(Many(100, team));
        _engine.Queries.RemoveAt(41);
        _engine.Asked.Clear();

        Export(page);

        page.WaitForAssertion(() => Assert.Equal("Exported 99 entries (sql). 1 entry is no longer in History and was left out.", Said()));
        Assert.Equal(99, Exported().Split("-- end of ").Length - 1);
        Assert.DoesNotContain("q41.", Exported());
        Assert.InRange(_engine.Asked.Count, 1, 16);
        page.WaitForAssertion(() => Assert.DoesNotContain("q41", Rows(page)));   // the list says it too
    }

    [Fact]
    public void An_export_says_that_it_is_working_and_a_second_choice_starts_no_other()
    {
        var page = Open(Many(12), slow: true);
        string Box() => page.Find("[data-testid=history-export] option").TextContent + "|" + page.Find("[data-testid=history-export]").GetAttribute("value");

        Export(page, "csv");
        page.WaitForAssertion(() => Assert.Equal("Exporting 12 entries…", page.Find("[data-testid=history-export-status]").TextContent));
        Assert.Equal("Exporting…|", Box());
        Assert.Equal("true", page.Find("[data-testid=history-export]").GetAttribute("aria-disabled"));
        Export(page, "json");
        page.WaitForAssertion(() => Assert.Equal("Exporting…|", Box()));

        page.InvokeAsync(_slow!.Free.SetResult);

        page.WaitForAssertion(() => Assert.Equal("Exported 12 entries (csv).", Said()));
        Assert.Equal("history.csv", Assert.Single(_download.Invocations["downloadBytes"]).Arguments[0]);
        page.WaitForAssertion(() => Assert.Equal("Export…|", Box()));
        Assert.Equal(string.Empty, page.Find("[data-testid=history-export-status]").TextContent);
    }

    [Fact]
    public void An_export_the_engine_does_not_answer_writes_nothing_and_says_why()
    {
        var page = Open(Many(4));
        _engine.Silent = _ => true;

        Export(page);

        page.WaitForAssertion(() => Assert.Equal(("Nothing was exported: the engine did not send the full text of every entry. Try again.", NotificationKind.Error), Assert.Single(_notes.Sent)));
        Assert.Empty(_download.Invocations["downloadBytes"]);
    }

    /// <summary>HS-8: whoever went to another page while the texts were read got no file and no word.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_export_goes_on_when_the_page_is_left(bool gone)
    {
        var page = Open(Many(12), slow: true);
        Export(page);
        page.WaitForAssertion(() => Assert.Equal("Exporting 12 entries…", page.Find("[data-testid=history-export-status]").TextContent));

        await DisposeComponentsAsync();
        if (gone) _engine.Queries.RemoveAt(3);
        _slow!.Free.SetResult();

        for (var i = 0; i < 100 && _notes.Sent.Count == 0; i++) await Task.Delay(20);
        Assert.Equal(gone ? "Exported 11 entries (sql). 1 entry is no longer in History and was left out." : "Exported 12 entries (sql).", Said());
        Assert.Equal(gone ? 11 : 12, Exported().Split("-- end of ").Length - 1);
    }

    /// <summary>A few hundred very long queries as one text held the page for half a minute.</summary>
    [Theory]
    [InlineData("sql")]
    [InlineData("csv")]
    public void Long_queries_are_written_in_parts_and_nothing_is_lost_between_them(string format)
    {
        var engine = new Engine();
        for (var i = 0; i < 5; i++) engine.Add("q" + i, $"SELECT N'{new string('\u0645', 450_000)}' -- end of q{i}.", i);
        var page = Open(engine);

        Export(page, format);

        page.WaitForAssertion(() => Assert.Equal($"Exported 5 entries ({format}).", Said()));
        Assert.Equal(2, Parts().Length);
        var text = Exported();
        Assert.Equal(5 * 450_000, text.Count(c => c == '\u0645'));
        Assert.Equal(new[] { "q0.", "q1.", "q2.", "q3.", "q4." }, System.Text.RegularExpressions.Regex.Matches(text, "-- end of (q\\d\\.)").Select(m => m.Groups[1].Value));
    }

    [Fact]
    public void An_export_of_entries_that_are_all_gone_writes_nothing()
    {
        var page = Open(Many(3, team: true));
        _engine.Queries.Clear();

        Export(page);

        page.WaitForAssertion(() => Assert.Equal("Nothing was exported: the entries are no longer in History.", Said()));
        Assert.Empty(_download.Invocations["downloadBytes"]);
        page.WaitForAssertion(() => Assert.Empty(Rows(page)));
    }

    // -- HS-1: Compare ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_deleted_entry_is_no_longer_ticked_for_compare(bool rerun)
    {
        var page = Open(Several());
        Tick(page, "daily");
        Tick(page, "weekly");
        Assert.NotEmpty(page.FindAll("[data-testid=history-compare]"));
        if (rerun)
        {
            // Its row is another run now; the ticked run goes with the query all the same.
            _engine.Add("weekly", "SELECT 'w3'", 0);
            Press(page, "history-refresh");
            page.WaitForAssertion(() => Assert.Equal("weekly", Rows(page)[0]));
        }
        Choose(page, "weekly");
        Press(page, "history-delete");

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=history-compare]")));
        Assert.Equal(new[] { "daily" }, Ticked(page));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_entry_removed_with_the_older_ones_is_no_longer_ticked(bool older)
    {
        var page = Open(Several(older: older));
        Tick(page, "daily");
        Tick(page, "yearly");
        Choose(page, "weekly");

        Press(page, "history-remove-older");

        page.WaitForAssertion(() => Assert.DoesNotContain("yearly", Rows(page)));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=history-compare]")));
        Assert.Equal(new[] { "daily" }, Ticked(page));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Comparing_an_entry_that_is_gone_says_which_and_unticks_it(bool team)
    {
        var page = Open(Several(team));
        Tick(page, "daily");
        Tick(page, "weekly");
        _engine.Queries.RemoveAll(q => q.Key == "weekly");

        Press(page, "history-compare");

        page.WaitForAssertion(() => Assert.Equal("“weekly” is no longer in History. Choose another entry to compare.", Said()));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=history-compare]")));
        page.WaitForAssertion(() => Assert.Equal(new[] { "daily", "monthly", "yearly", "kept" }, Rows(page)));
        Assert.Equal(new[] { "daily" }, Ticked(page));
        // The button is gone with the second tick: the focus goes to the search box, not to the page.
        page.WaitForAssertion(() => Assert.Equal(".akml-hist-search", _ui.Invocations["focusIfLost"][^1].Arguments[1]));
    }

    [Fact]
    public void A_comparison_without_an_answer_keeps_the_ticks()
    {
        var page = Open(Several());
        Tick(page, "daily");
        Tick(page, "weekly");
        _engine.Silent = _ => true;

        Press(page, "history-compare");

        page.WaitForAssertion(() => Assert.Equal(("The entries could not be compared. Try again.", NotificationKind.Error), Assert.Single(_notes.Sent)));
        Assert.Equal(new[] { "daily", "weekly" }, Ticked(page));
    }

    [Fact]
    public void An_export_of_an_empty_list_says_that_there_is_nothing_to_export()
    {
        var page = Open(new Engine());

        page.Find("[data-testid=history-export]").Change("csv");

        page.WaitForAssertion(() => Assert.Equal("There are no entries to export.", Said()));
        Assert.Empty(_download.Invocations);
        Assert.False(page.Find("[data-testid=history-export]").HasAttribute("aria-disabled"));
    }

    // -- HS-1: Refresh ---------------------------------------------------------------------------------------------------

    private static string Marked(IRenderedComponent<HistoryPage> page) =>
        page.Find("[data-testid=history-version][aria-pressed=true] .akml-hist-vlabel").TextContent;

    [Theory]
    [InlineData(null, "v3")]             // the version of the row, which is not the newest any more
    [InlineData(2, "v1")]                // an earlier one, chosen by hand
    public void A_refresh_keeps_the_query_and_the_version_being_read_when_it_ran_again(int? chosen, string marked)
    {
        var page = Open(Several());
        page.Find("[data-testid=history-search]").Input("SELECT");
        page.Find("[data-testid=history-search]").KeyDown("Enter");
        Choose(page, "daily");
        if (chosen is { } at) page.FindAll("[data-testid=history-version]")[at].Click();
        var text = page.Find("[data-testid=history-preview]").TextContent;
        _engine.Add("daily", "SELECT 'fourth'", 0);

        Press(page, "history-refresh");

        page.WaitForAssertion(() => Assert.Equal(new[] { "v4 (current)", "v3", "v2", "v1" }, page.FindAll(".akml-hist-vlabel").Select(v => v.TextContent).ToArray()));
        Assert.Equal(marked, Marked(page));
        Assert.Equal(text, page.Find("[data-testid=history-preview]").TextContent);
        Assert.Equal("daily", page.Find(".akml-hist-row.is-selected .akml-hist-name").TextContent);

        // What is done now is done to the row on the screen.
        Press(page, "history-delete");
        page.WaitForAssertion(() => Assert.DoesNotContain("daily", Rows(page)));
    }

    [Fact]
    public void While_a_refresh_reads_the_query_again_its_versions_stay_and_can_be_chosen()
    {
        var page = Open(Several(), slow: true);
        Choose(page, "daily");
        page.WaitForAssertion(() => Assert.Equal("v3 (current)", Marked(page)));
        _engine.Add("daily", "SELECT 'fourth'", 0);
        _slow!.Text = new TaskCompletionSource();

        Press(page, "history-refresh");

        // Emptied meanwhile, the list of versions lost the focus of whoever was in it.
        Assert.Equal("v3 (current)", Marked(page));
        page.FindAll("[data-testid=history-version]")[1].Click();
        _slow.Text.SetResult();
        page.WaitForAssertion(() => Assert.Equal(4, page.FindAll("[data-testid=history-version]").Count));
        Assert.Equal("v2", Marked(page));
        Assert.Equal("SELECT 'second'", page.Find("[data-testid=history-preview]").TextContent);
    }

    [Fact]
    public void The_version_being_read_is_found_again_when_its_text_ran_again_with_other_spaces()
    {
        var page = Open(Several());
        Choose(page, "daily");
        page.FindAll("[data-testid=history-version]")[1].Click();
        _engine.Add("daily", "SELECT  'second' ", 0);

        Press(page, "history-refresh");

        page.WaitForAssertion(() => Assert.Equal("v3 (current)", Marked(page)));
        Assert.Equal("SELECT  'second' ", page.Find("[data-testid=history-preview]").TextContent);
        Assert.Equal(3, page.FindAll("[data-testid=history-version]").Count);
    }

    [Fact]
    public void A_refresh_reads_as_many_entries_as_were_loaded()
    {
        var page = Open(Many(150), rows: 100);
        page.Find(".akml-hist-more").Click();
        page.WaitForAssertion(() => Assert.Equal(150, Rows(page).Length));
        Choose(page, "q140");

        Press(page, "history-refresh");

        page.WaitForAssertion(() => Assert.Equal(150, Rows(page).Length));
        Assert.Equal("q140", page.Find(".akml-hist-pname").TextContent);
    }

    [Fact]
    public void A_refresh_keeps_the_ticks_of_a_query_that_ran_again()
    {
        var page = Open(Several());
        Tick(page, "daily");
        Tick(page, "weekly");
        _engine.Add("weekly", "SELECT 'w3'", 0);

        Press(page, "history-refresh");

        page.WaitForAssertion(() => Assert.Equal("weekly", Rows(page)[0]));
        Assert.Equal(new[] { "weekly", "daily" }, Ticked(page));
        Press(page, "history-compare");
        page.WaitForAssertion(() => Assert.Equal("SELECT 'w3'", page.Find("[data-testid=text-compare-right]").TextContent));   // the run the list shows
        Tick(page, "weekly", on: false);
        Assert.Equal(new[] { "daily" }, Ticked(page));
    }
}
