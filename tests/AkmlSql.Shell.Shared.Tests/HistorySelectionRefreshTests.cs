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
    /// Spec 040 (HIS-12) — a refresh (a run in another tab, a draft, a closed tab) rebuilds the rows.
    /// It kept only the first selected one, so rows picked for Delete or Compare dropped to one.
    /// </summary>
    public class HistorySelectionRefreshTests
    {
        private static HistoryViewModel Model(FakeRpcClientAccessor rpc) =>
            new HistoryViewModel(rpc) { SettingsProvider = () => new AppSettings() };

        /// <summary>Answers every search with fresh rows (new objects, as the engine sends them).</summary>
        private static FakeRpcClientAccessor Server(System.Func<HistoryEntryDto[]> rows)
        {
            var rpc = new FakeRpcClientAccessor();
            rpc.Respond<HistorySearchRequest>(MessageTypes.HistorySearch, _ => new HistorySearchResponse
            {
                Success = true,
                TotalCount = rows().Length,
                Entries = rows(),
            });
            return rpc;
        }

        private static HistoryEntryDto Row(long id, string session) =>
            new HistoryEntryDto { Id = id, SessionKey = session, SqlText = "SELECT " + id };

        [Fact]
        public async Task Several_selected_rows_stay_selected_after_a_refresh()
        {
            var vm = Model(Server(() => new[] { Row(1, "a"), Row(2, "b"), Row(3, "c"), Row(4, "d") }));
            await vm.RunSearchAsync(resetOffset: true);
            vm.UpdateSelectedEntries(new List<HistoryEntryDto> { vm.Entries[1], vm.Entries[3] });
            IReadOnlyList<HistoryEntryDto>? restored = null;
            vm.SelectionRestored += rows => restored = rows;

            await vm.RefreshKeepingSelectionAsync();

            Assert.Equal(new long[] { 2, 4 }, vm.SelectedEntries.Select(e => e.Id).ToArray());
            Assert.Equal(2, vm.SelectedEntry!.Id);
            Assert.NotNull(restored);
            Assert.Equal(new long[] { 2, 4 }, restored!.Select(e => e.Id).ToArray());
            Assert.All(restored, e => Assert.Contains(e, vm.Entries));   // the new rows, not the old objects
        }

        [Fact]
        public async Task A_selected_row_replaced_by_a_new_run_is_kept_by_its_session()
        {
            var newest = 2L;
            var vm = Model(Server(() => new[] { Row(1, "a"), Row(newest, "b"), Row(3, "c") }));
            await vm.RunSearchAsync(resetOffset: true);
            vm.UpdateSelectedEntries(new List<HistoryEntryDto> { vm.Entries[0], vm.Entries[1] });

            newest = 9;   // query "b" ran again: its row is now entry 9
            await vm.RefreshKeepingSelectionAsync();

            Assert.Equal(new long[] { 1, 9 }, vm.SelectedEntries.Select(e => e.Id).ToArray());
        }

        [Fact]
        public async Task One_selected_row_is_kept_without_a_multi_restore()
        {
            var vm = Model(Server(() => new[] { Row(1, "a"), Row(2, "b") }));
            await vm.RunSearchAsync(resetOffset: true);
            vm.UpdateSelectedEntries(new List<HistoryEntryDto> { vm.Entries[1] });
            var raised = false;
            vm.SelectionRestored += _ => raised = true;

            await vm.RefreshKeepingSelectionAsync();

            Assert.Equal(2, vm.SelectedEntry!.Id);
            Assert.False(raised);
        }

        /// <summary>An engine with <paramref name="total"/> queries whose answers wait until the test gives them; new queries come before the first.</summary>
        private sealed class SlowServer
        {
            public FakeRpcClientAccessor Rpc { get; } = new FakeRpcClientAccessor();
            public List<(HistorySearchRequest Request, TaskCompletionSource<HistorySearchResponse> Answer)> Waiting { get; } =
                new List<(HistorySearchRequest, TaskCompletionSource<HistorySearchResponse>)>();
            public bool Holds { get; set; }
            public List<long> Ids { get; }

            public SlowServer(int total)
            {
                Ids = Enumerable.Range(1, total).Select(i => (long)i).ToList();
                Rpc.Respond<HistorySearchRequest>(MessageTypes.HistorySearch, req =>
                {
                    var answer = Answer(req);
                    if (!Holds) return answer;
                    var later = new TaskCompletionSource<HistorySearchResponse>();
                    Waiting.Add((req, later));
                    return later.Task;
                });
            }

            public HistorySearchResponse Answer(HistorySearchRequest req) => new HistorySearchResponse
            {
                Success = true,
                TotalCount = Ids.Count,
                HasMore = req.Offset + req.Limit < Ids.Count,
                Entries = Ids.Skip(req.Offset).Take(req.Limit).Select(id => Row(id, "s" + id)).ToArray(),
            };

            public void Give(int index) => Waiting[index].Answer.SetResult(Answer(Waiting[index].Request));
        }

        /// <summary>HS-7: a run recorded while the next page is read refreshes the list. Both answers moved the offset, and the page after them was
        /// read from 300 with 200 rows on the screen.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task A_refresh_while_the_next_page_is_read_leaves_no_rows_out(bool pageFirst)
        {
            var server = new SlowServer(500);
            var vm = Model(server.Rpc);
            await vm.RunSearchAsync(resetOffset: true);
            server.Holds = true;

            var page = vm.RunSearchAsync(resetOffset: false);
            var refresh = vm.RefreshKeepingSelectionAsync();
            server.Give(pageFirst ? 0 : 1);
            server.Give(pageFirst ? 1 : 0);
            await Task.WhenAll(page, refresh);

            Assert.False(vm.IsLoading);
            Assert.Equal(server.Ids.Take(vm.Entries.Count), vm.Entries.Select(e => e.Id));
            server.Holds = false;
            while (vm.HasMoreEntries) await vm.RunSearchAsync(resetOffset: false);
            Assert.Equal(server.Ids, vm.Entries.Select(e => e.Id));
        }

        [Fact]
        public async Task The_list_is_loading_until_the_newest_search_is_answered()
        {
            var server = new SlowServer(500) { Holds = true };
            var vm = Model(server.Rpc);

            var first = vm.RunSearchAsync(resetOffset: true);
            var second = vm.RunSearchAsync(resetOffset: true);
            server.Give(0);
            await first;
            Assert.True(vm.IsLoading);
            Assert.Empty(vm.Entries);
            server.Give(1);
            await second;

            Assert.False(vm.IsLoading);
            Assert.Equal(100, vm.Entries.Count);
        }

        /// <summary>Two runs recorded in quick succession: the second refresh read one page only, and the selection fell to the first row.</summary>
        [Fact]
        public async Task A_second_refresh_while_the_first_is_read_keeps_the_rows_and_the_selection()
        {
            var server = new SlowServer(500);
            var vm = Model(server.Rpc);
            await vm.RunSearchAsync(resetOffset: true);
            await vm.RunSearchAsync(resetOffset: false);
            await vm.RunSearchAsync(resetOffset: false);
            vm.UpdateSelectedEntries(new List<HistoryEntryDto> { vm.Entries[249] });
            server.Holds = true;

            var first = vm.RefreshKeepingSelectionAsync();
            var second = vm.RefreshKeepingSelectionAsync();
            server.Give(0);
            server.Give(1);
            await Task.WhenAll(first, second);

            Assert.Equal(300, vm.Entries.Count);
            Assert.Equal(250, vm.SelectedEntry!.Id);
        }

        /// <summary>HS-10: the last row of the page was pushed off the list by a new query, and the first row was selected instead.</summary>
        [Fact]
        public async Task The_last_row_of_the_list_stays_selected_when_new_queries_come()
        {
            var server = new SlowServer(500);
            var vm = Model(server.Rpc);
            await vm.RunSearchAsync(resetOffset: true);
            vm.UpdateSelectedEntries(new List<HistoryEntryDto> { vm.Entries[99] });
            server.Ids.InsertRange(0, new long[] { 1003, 1002, 1001 });

            await vm.RefreshKeepingSelectionAsync();

            Assert.Equal(100, vm.SelectedEntry!.Id);
            Assert.Contains(vm.SelectedEntry, vm.Entries);
            while (vm.HasMoreEntries) await vm.RunSearchAsync(resetOffset: false);
            Assert.Equal(server.Ids, vm.Entries.Select(e => e.Id));
        }

        /// <summary>A page that could not be read is asked for again, not left out.</summary>
        [Fact]
        public async Task A_page_that_got_no_answer_is_read_the_next_time()
        {
            var server = new SlowServer(300);
            var vm = Model(server.Rpc);
            await vm.RunSearchAsync(resetOffset: true);
            server.Holds = true;
            var page = vm.RunSearchAsync(resetOffset: false);
            server.Waiting[0].Answer.SetException(new System.TimeoutException());
            await Assert.ThrowsAsync<System.TimeoutException>(() => page);
            server.Holds = false;

            while (vm.HasMoreEntries) await vm.RunSearchAsync(resetOffset: false);

            Assert.Equal(server.Ids, vm.Entries.Select(e => e.Id));
        }
    }
}
