#nullable enable
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Core.Config;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Shell.Shared.History;
using Xunit;

namespace AkmlSql.Shell.Shared.Tests
{
    /// <summary>
    /// Spec 040 (T057, HIS-01/HIS-04, FR-010/FR-014) — the preview gets the full text (fetched once
    /// per entry, without the list's loading state), and a row's Delete / Star act on that row's
    /// whole grouped query, not on whatever the selection holds.
    /// </summary>
    public class HistoryPreviewAndActionsTests
    {
        private readonly FakeRpcClientAccessor _rpc = new FakeRpcClientAccessor();
        private readonly List<HistoryActionRequest> _actions = new List<HistoryActionRequest>();
        private readonly List<string> _prompts = new List<string>();

        public HistoryPreviewAndActionsTests()
        {
            _rpc.Respond<HistorySearchRequest>(MessageTypes.HistorySearch, _ => new HistorySearchResponse
            {
                Success = true,
                TotalCount = 0,
                Entries = new HistoryEntryDto[0],
            });
            _rpc.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, req =>
            {
                _actions.Add(req);
                return new HistoryActionResponse
                {
                    Success = true,
                    FullSqlText = "SELECT full text of " + req.EntryIds.FirstOrDefault(),
                    IsFavorite = true,
                    DeletedCount = 3,
                };
            });
        }

        private HistoryViewModel Model(bool grouping = true)
        {
            var settings = new AppSettings();
            settings.History.Deduplication = grouping;
            return new HistoryViewModel(_rpc)
            {
                SettingsProvider = () => settings,
                ConfirmPrompt = text => { _prompts.Add(text); return true; },
            };
        }

        [Fact]
        public async Task Preview_fetches_the_full_text_once_per_entry_without_the_loading_state()
        {
            var vm = Model();
            var entry = new HistoryEntryDto { Id = 7, SqlText = "SELECT full text of…" };
            var loadingSeen = false;
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(HistoryViewModel.IsLoading)) loadingSeen = true; };

            Assert.Equal("SELECT full text of 7", await vm.GetPreviewTextAsync(entry));
            Assert.Equal("SELECT full text of 7", await vm.GetPreviewTextAsync(entry));

            Assert.Single(_actions, a => a.Action == HistoryActions.GetFullSql);
            Assert.False(loadingSeen);
        }

        [Fact]
        public async Task Refresh_clears_the_preview_cache()
        {
            var vm = Model();
            var entry = new HistoryEntryDto { Id = 7 };

            await vm.GetPreviewTextAsync(entry);
            await vm.RunSearchAsync(resetOffset: true);
            await vm.GetPreviewTextAsync(entry);

            Assert.Equal(2, _actions.Count(a => a.Action == HistoryActions.GetFullSql));
        }

        [Fact]
        public async Task Row_delete_acts_on_that_rows_group_not_the_selection()
        {
            var vm = Model();
            vm.SelectedEntries.Add(new HistoryEntryDto { Id = 1 });
            vm.SelectedEntries.Add(new HistoryEntryDto { Id = 2 });
            var row = new HistoryEntryDto { Id = 9, TabTitle = "query-04" };

            await vm.DeleteEntryAsync(row);

            var delete = Assert.Single(_actions, a => a.Action == HistoryActions.Delete);
            Assert.Equal(new long[] { 9 }, delete.EntryIds);
            Assert.True(delete.GroupScope);
            Assert.Equal(new[] { "Remove 'query-04' and its history? All its runs and versions are removed." }, _prompts);
        }

        /// <summary>
        /// UI test 2026-12-29, HS-3: the question names what goes, not the runs that match the search; asked for just before, so a
        /// run made after the list was read counts too.
        /// </summary>
        [Theory]
        [InlineData(1, true, 1, 1, "Remove 'q1' and its history? Its 1 run is removed.")]
        [InlineData(1, true, 5, 3, "Remove 'q1' and its history? All its 5 runs and 3 versions are removed.")]
        [InlineData(3, true, 9, 4, "Remove 3 queries and their history? All their 9 runs and 4 versions are removed.")]
        [InlineData(1, false, 1, 1, "Remove 'q1' and its history? Its 1 run is removed.")]
        public async Task The_question_names_the_runs_that_go(int rows, bool grouping, int runs, int versions, string expected)
        {
            var vm = Model(grouping);
            _rpc.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, req =>
            {
                _actions.Add(req);
                return new HistoryActionResponse { Success = true, RunCount = runs, VersionCount = versions, DeletedCount = runs };
            });

            await vm.DeleteEntriesAsync(Enumerable.Range(1, rows).Select(i => new HistoryEntryDto { Id = i, TabTitle = "q" + i, ExecutionCount = 7 }).ToList());

            Assert.Equal(new[] { expected }, _prompts);
            var delete = Assert.Single(_actions, a => a.Action == HistoryActions.Delete);
            var counts = _actions.Where(a => a.Action == HistoryActions.CountDeletion).ToList();
            Assert.Equal(2, counts.Count);   // before the question, and once more after it (HS-9)
            Assert.All(counts, count => Assert.Equal(delete.EntryIds, count.EntryIds));
            Assert.All(counts, count => Assert.Equal(delete.GroupScope, count.GroupScope));
        }

        /// <summary>HS-9: a run recorded while the question was open went too, although the question had named one.</summary>
        [Theory]
        [InlineData(1, true, "This query ran again meanwhile. Remove 'q1' and its history? All its 2 runs and 2 versions are removed.")]
        [InlineData(1, false, "This query ran again meanwhile. Remove 'q1' and its history? All its 2 runs and 2 versions are removed.")]
        [InlineData(2, true, "Some of these queries ran again meanwhile. Remove 2 queries and their history? All their 2 runs are removed.")]
        public async Task A_run_recorded_while_the_question_was_open_is_asked_about_too(int rows, bool goesOn, string second)
        {
            var vm = Model();
            var runs = 1;
            vm.ConfirmPrompt = text =>
            {
                _prompts.Add(text);
                if (_prompts.Count > 1) return goesOn;
                runs++;
                return true;
            };
            _rpc.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, req =>
            {
                _actions.Add(req);
                return new HistoryActionResponse { Success = true, RunCount = runs, VersionCount = runs, DeletedCount = runs };
            });

            await vm.DeleteEntriesAsync(Enumerable.Range(1, rows).Select(i => new HistoryEntryDto { Id = i, TabTitle = "q" + i }).ToList());

            Assert.Equal(2, _prompts.Count);
            Assert.Equal(second, _prompts[1]);
            Assert.Equal(goesOn ? 1 : 0, _actions.Count(a => a.Action == HistoryActions.Delete));
        }

        [Fact]
        public async Task An_engine_that_cannot_count_is_no_reason_not_to_ask()
        {
            var vm = Model();
            vm.Notify = _ => { };
            _rpc.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, req =>
            {
                _actions.Add(req);
                if (req.Action == HistoryActions.CountDeletion) return new System.TimeoutException();
                return new HistoryActionResponse { Success = true };
            });

            await vm.DeleteEntryAsync(new HistoryEntryDto { Id = 9, TabTitle = "q9", ExecutionCount = 2 });

            Assert.Equal(new[] { "Remove 'q9' and its history? All its runs and versions are removed." }, _prompts);
            Assert.Single(_actions, a => a.Action == HistoryActions.Delete);
        }

        [Fact]
        public async Task A_query_that_is_gone_or_stays_is_said()
        {
            var vm = Model();
            var said = new List<string>();
            vm.Notify = said.Add;
            var versions = 0;
            _rpc.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, req =>
            {
                _actions.Add(req);
                return req.Action == HistoryActions.CountDeletion
                    ? new HistoryActionResponse { Success = true, RunCount = versions, VersionCount = versions }
                    : new HistoryActionResponse { Success = false, Error = "locked" };
            });

            await vm.DeleteEntryAsync(new HistoryEntryDto { Id = 9 });
            Assert.Empty(_prompts);
            Assert.DoesNotContain(_actions, a => a.Action == HistoryActions.Delete);

            versions = 1;
            await vm.DeleteEntryAsync(new HistoryEntryDto { Id = 9 });
            Assert.Equal(new[] { "This query is no longer in History.", "The query could not be removed. Try again." }, said);
        }

        [Fact]
        public async Task Delete_pressed_again_while_the_question_is_open_asks_once()
        {
            var vm = Model();
            var row = new HistoryEntryDto { Id = 9, TabTitle = "q9" };
            vm.ConfirmPrompt = text =>
            {
                _prompts.Add(text);
                if (_prompts.Count == 1) _ = vm.DeleteEntryAsync(row);   // a message box keeps the window alive
                return true;
            };

            await vm.DeleteEntryAsync(row);

            Assert.Single(_prompts);
            Assert.Single(_actions, a => a.Action == HistoryActions.Delete);
        }

        [Theory]
        [InlineData("", false)]
        [InlineData("orders", true)]
        public async Task Remove_older_says_that_hidden_queries_go_too(string search, bool filtered)
        {
            var vm = Model();
            vm.Scheduler = (_, _) => new NoOp();
            vm.Notify = _ => { };
            vm.SearchText = search;

            await vm.RemoveOlderThanAsync(new HistoryEntryDto { Id = 9, ExecutedAt = "2026-09-28T10:00:00.0000000Z" });

            Assert.Equal(filtered, Assert.Single(_prompts).Contains("Queries that the search or the filters hide are removed too."));
        }

        private sealed class NoOp : System.IDisposable { public void Dispose() { } }

        // UI test 2026-12-29, HS-2 (review): the question names what goes; the selected and newer queries keep their versions.
        private static readonly HistoryEntryDto Anchor = new HistoryEntryDto { Id = 9, ExecutedAt = "2026-09-28T10:00:00.0000000Z" };

        private async Task<(string? Question, string? Said)> RemoveOlderAsync(bool grouping, System.Func<HistoryActionRequest, object> answer, string search = "")
        {
            string? said = null;
            var vm = Model(grouping);
            vm.Scheduler = (_, _) => new NoOp();
            vm.Notify = text => said = text;
            vm.SearchText = search;
            _rpc.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, req => { _actions.Add(req); return answer(req); });
            await vm.RemoveOlderThanAsync(Anchor);
            return (_prompts.SingleOrDefault()?.Replace(HistoryTimeFormat.Absolute(System.DateTime.Parse(Anchor.ExecutedAt).ToLocalTime()), "{when}"), said);
        }

        [Theory]
        [InlineData(true, 3, "Remove the 3 queries that last ran before {when}, with all their runs and versions? Starred queries are kept. This can't be undone.", "Removed 3 older queries.")]
        [InlineData(true, 1, "Remove the 1 query that last ran before {when}, with all its runs and versions? Starred queries are kept. This can't be undone.", "Removed 1 older query.")]
        [InlineData(false, 7, "Remove the 7 runs before {when}? Starred queries are kept. This can't be undone.", "Removed 7 older runs.")]
        [InlineData(true, 0, null, "There are no older queries to remove. Starred queries are kept.")]
        public async Task Remove_older_names_how_much_goes(bool grouping, int count, string? question, string said)
        {
            var shown = await RemoveOlderAsync(grouping, req => new HistoryActionResponse
            {
                Success = true, DeletedCount = 7, EntryCount = req.Action == HistoryActions.CountOlder || grouping ? count : (int?)null,
            });

            Assert.Equal((question, said), shown);
            Assert.Equal(count == 0 ? 0 : 1, _actions.Count(a => a.Action == HistoryActions.RemoveOlderThan));
            Assert.All(_actions, a => Assert.Equal((9L, (bool?)true, grouping ? true : (bool?)null), (a.EntryIds.Single(), a.KeepFavorites, a.GroupScope)));
        }

        [Theory]
        [InlineData(true, "Remove what is older than {when}? Starred queries are kept. How many queries go is not known, and this one and newer ones can lose earlier runs and versions. This can't be undone.")]
        [InlineData(false, "Remove all runs before {when}? Starred queries are kept. This can't be undone.")]
        public async Task An_older_engine_removes_runs_and_is_described_so(bool grouping, string question)
        {
            var shown = await RemoveOlderAsync(grouping, req => req.Action == HistoryActions.CountOlder
                ? new HistoryActionResponse { Error = "Unknown action: 15" }
                : new HistoryActionResponse { Success = true, DeletedCount = 1 });

            Assert.Equal((question, "Removed 1 older run."), shown);
        }

        [Fact]
        public async Task Remove_older_of_a_query_that_is_gone_or_without_an_answer_is_said()
        {
            Assert.Equal(((string?)null, "This query is no longer in History."), await RemoveOlderAsync(true, _ => new HistoryActionResponse { Error = HistoryActions.NotFound }));
            Assert.Contains(_rpc.Requests, r => r.MessageType == MessageTypes.HistorySearch);   // the list is read again

            var (question, said) = await RemoveOlderAsync(true, req => req.Action == HistoryActions.CountOlder
                ? new HistoryActionResponse { Success = true, EntryCount = 2 }
                : (object)new System.TimeoutException());
            Assert.NotNull(question);
            Assert.Equal("The engine did not confirm the removal. Check the list and try again.", said);
        }

        [Fact]
        public async Task Remove_older_chosen_again_while_the_question_is_open_asks_once()
        {
            var vm = Model();
            vm.Notify = _ => { };
            vm.ConfirmPrompt = text =>
            {
                _prompts.Add(text);
                if (_prompts.Count == 1) _ = vm.RemoveOlderThanAsync(Anchor);
                return true;
            };
            await vm.RemoveOlderThanAsync(Anchor);
            Assert.Single(_prompts);
        }

        [Fact]
        public async Task A_query_that_goes_while_the_question_is_open_is_said()
        {
            var vm = Model();
            string? said = null;
            vm.Notify = text => said = text;
            _rpc.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, req => new HistoryActionResponse { Success = true, RunCount = 1, VersionCount = 1, DeletedCount = 0 });
            await vm.DeleteEntryAsync(new HistoryEntryDto { Id = 9 });
            Assert.Equal("This query is no longer in History.", said);
        }

        [Theory]
        [InlineData("One or both entries not found", "One of the queries is no longer in History.")]
        [InlineData("locked", "The queries could not be compared. Try again.")]
        [InlineData(null, "The queries could not be compared. Try again.")]
        public void A_comparison_that_fails_is_said(string? error, string expected)
        {
            var vm = Model();
            string? said = null;
            vm.Notify = text => said = text;
            _rpc.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, _ => error == null ? new System.TimeoutException() : (object)new HistoryActionResponse { Error = error });
            vm.SelectedEntries.Add(new HistoryEntryDto { Id = 1 });
            vm.SelectedEntries.Add(new HistoryEntryDto { Id = 2 });

            vm.CompareCommand.Execute(null);

            Assert.Equal(expected, said);
        }

        [Fact]
        public async Task A_name_that_was_not_saved_is_said()
        {
            var vm = Model();
            string? said = null;
            vm.Notify = text => said = text;
            vm.FindOpenDocument = _ => null;
            vm.PromptRename = _ => "other";
            _rpc.Respond<HistoryActionRequest>(MessageTypes.HistoryAction, _ => new HistoryActionResponse { Error = "locked" });
            Assert.False(await vm.RenameEntryAsync(new HistoryEntryDto { Id = 9, TabTitle = "q" }));
            Assert.Equal("The query could not be renamed. Try again.", said);
        }

        // HS-1 (review): a refresh reads as much of the list as was loaded, or the selection falls to the first row.
        [Fact]
        public async Task A_refresh_keeps_a_selection_beyond_the_first_page_and_one_without_a_session()
        {
            var rows = Enumerable.Range(1, 250).Select(i => new HistoryEntryDto { Id = i, ContentHash = "h" + i }).ToList();
            _rpc.Respond<HistorySearchRequest>(MessageTypes.HistorySearch, r =>
            {
                var page = rows.Skip(r.Offset).Take(r.Limit).ToArray();
                return new HistorySearchResponse { Success = true, TotalCount = rows.Count, Entries = page, HasMore = r.Offset + page.Length < rows.Count };
            });
            var vm = Model();
            await vm.RunSearchAsync(resetOffset: true);
            await vm.RunSearchAsync(resetOffset: false);
            vm.SelectedEntry = vm.Entries[149];
            rows.RemoveAt(149);
            rows.Insert(0, new HistoryEntryDto { Id = 900, ContentHash = "h150" });   // it ran again; it has no session

            await vm.RefreshKeepingSelectionAsync();
            Assert.Equal((900L, 200), (vm.SelectedEntry!.Id, vm.Entries.Count));

            vm.SelectedEntry = vm.Entries[180];
            await vm.RefreshKeepingSelectionAsync();
            Assert.Equal(rows[180].Id, vm.SelectedEntry!.Id);
            Assert.True(vm.HasMoreEntries);
            await vm.RunSearchAsync(resetOffset: false);
            Assert.Equal(rows.Select(r => r.Id), vm.Entries.Select(e => e.Id));   // the next page, no row twice
            Assert.False(vm.HasMoreEntries);
        }

        /// <summary>Export writes the runs of the rows on the screen: every filter the list has, also those typed into the search box.</summary>
        [Fact]
        public async Task Export_asks_for_what_the_list_shows()
        {
            var vm = Model();
            vm.Scheduler = (_, _) => new NoOp();
            vm.SearchText = "server:srv-b sql:orders path:reports";
            vm.IsOpenFilter = true;
            await vm.RunSearchAsync(resetOffset: true);
            var listed = (HistorySearchRequest)_rpc.Requests.Last(r => r.MessageType == MessageTypes.HistorySearch).Payload!;

            var export = vm.ExportFilter();

            Assert.Equal("srv-b", export.Server);
            Assert.Equal(true, export.IsOpen);
            Assert.True(export.SqlOnly);
            Assert.Equal((listed.SearchText, listed.PathFilter, listed.Deduplicate), (export.SearchText, export.PathFilter, export.Deduplicate));
        }

        [Fact]
        public async Task Row_star_acts_on_that_rows_group_and_applies_the_returned_state()
        {
            var vm = Model();
            vm.SelectedEntries.Add(new HistoryEntryDto { Id = 1 });
            var row = new HistoryEntryDto { Id = 9, IsFavorite = false };

            await vm.ToggleFavoriteEntryAsync(row);

            var toggle = Assert.Single(_actions, a => a.Action == HistoryActions.ToggleFavorite);
            Assert.Equal(new long[] { 9 }, toggle.EntryIds);
            Assert.True(toggle.GroupScope);
            Assert.True(row.IsFavorite);
        }

        [Fact]
        public async Task Without_grouping_row_actions_are_per_entry()
        {
            var vm = Model(grouping: false);

            await vm.ToggleFavoriteEntryAsync(new HistoryEntryDto { Id = 9 });

            Assert.Null(Assert.Single(_actions).GroupScope);
        }

        [Fact]
        public async Task Declining_the_confirmation_deletes_nothing()
        {
            var vm = Model();
            vm.ConfirmPrompt = _ => false;

            await vm.DeleteEntryAsync(new HistoryEntryDto { Id = 9 });

            Assert.DoesNotContain(_actions, a => a.Action == HistoryActions.Delete);
        }
    }
}
