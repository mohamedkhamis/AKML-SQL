using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Models.History;
using AkmlSql.Engine.History;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.History;

/// <summary>
/// UI test 2026-12-29, HS-2: the runs of a row are the ones the list grouped into it (one query session, one kind of
/// server), for the list, the version count, the versions, the star, Delete and "keep starred" alike.
/// </summary>
public sealed class HistoryRowRunsTests : IAsyncLifetime
{
    private const DatabaseKind Ms = DatabaseKind.SqlServer;
    private const DatabaseKind Pg = DatabaseKind.PostgreSql;
    private HistoryTestDb _db = null!;

    public async Task InitializeAsync() => _db = await HistoryTestDb.CreateAsync("akml-row-runs");

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private Task<long> RunAsync(string sql, DatabaseKind kind, string? session = "tab", string database = "northwind", ExecutionStatus status = ExecutionStatus.Success) =>
        _db.Database.InsertEntryAsync(sql, false, kind == Pg ? "localhost:5432" : "localhost", database, "user", 5, 1, (int)status, null,
            source: null, tabTitle: null, sessionKey: session, kind: (int)kind);

    private async Task<List<HistoryEntryDto>> RowsAsync(Action<HistoryFilter>? configure = null)
    {
        var filter = new HistoryFilter { Limit = 100, Deduplicate = true };
        configure?.Invoke(filter);
        var (entries, total) = await _db.Database.SearchAsync(filter);
        Assert.Equal(entries.Count, total);
        return entries;
    }

    private async Task<HistoryEntryDto> RowAsync(DatabaseKind kind) => (await RowsAsync()).Single(e => e.Kind == (int)kind);

    /// <summary>Two texts on SQL Server, one on PostgreSQL: in one query tab, or the same text without a session.</summary>
    private async Task<(long Ms, long Pg)> BothKindsAsync(string? session)
    {
        if (session != null) await RunAsync("select 1 as older", Ms, session);
        var ms = await RunAsync("select now()", Ms, session);
        var pg = await RunAsync("select now()", Pg, session);
        return (ms, pg);
    }

    [Theory]
    [InlineData("tab")]
    [InlineData(null)]
    public async Task Deleting_a_row_leaves_the_same_query_on_the_other_kind_of_server(string? session)
    {
        var (ms, _) = await BothKindsAsync(session);
        await _db.Database.InsertVersionAsync(ms, "select now() -- edited");

        Assert.Equal(1, await _db.Database.DeleteGroupsAsync(new[] { (await RowAsync(Pg)).Id }));

        var left = Assert.Single(await RowsAsync());
        Assert.Equal((int)Ms, left.Kind);
        Assert.Equal(session == null ? 1 : 2, left.ExecutionCount);
        Assert.Equal(1, await _db.CountAsync("SELECT COUNT(*) FROM history_versions"));
        // The runs that stay still need the session's record: it holds the query's name.
        Assert.Equal(session == null ? 0 : 1, await _db.CountAsync("SELECT COUNT(*) FROM query_sessions"));
        Assert.Equal(session, left.SessionKey);

        await _db.Database.DeleteGroupsAsync(new[] { left.Id });
        Assert.Empty(await RowsAsync());
        Assert.Equal(0, await _db.CountAsync("SELECT COUNT(*) FROM query_sessions"));
        Assert.Equal(0, await _db.CountAsync("SELECT COUNT(*) FROM history_versions"));
    }

    [Fact]
    public async Task Deleting_both_rows_at_once_removes_the_session_too()
    {
        await BothKindsAsync("tab");

        Assert.Equal(3, await _db.Database.DeleteGroupsAsync((await RowsAsync()).Select(r => r.Id).ToArray()));

        Assert.Equal(0, await _db.CountAsync("SELECT COUNT(*) FROM history"));
        Assert.Equal(0, await _db.CountAsync("SELECT COUNT(*) FROM query_sessions"));
    }

    [Theory]
    [InlineData("tab")]
    [InlineData(null)]
    public async Task The_star_of_a_row_is_not_the_other_rows(string? session)
    {
        await BothKindsAsync(session);

        Assert.True(await _db.Database.ToggleFavoriteGroupAsync((await RowAsync(Pg)).Id));

        Assert.True((await RowAsync(Pg)).IsFavorite);
        Assert.False((await RowAsync(Ms)).IsFavorite);

        // "Clear history (except starred)" follows the stars on the screen.
        await _db.Database.DeleteAllNonFavoriteAsync();
        Assert.Equal((int)Pg, Assert.Single(await RowsAsync()).Kind);
    }

    [Fact]
    public async Task A_new_run_takes_the_star_of_its_own_row_only()
    {
        await BothKindsAsync("tab");
        await _db.Database.ToggleFavoriteGroupAsync((await RowAsync(Pg)).Id);

        await RunAsync("select 3", Ms);
        await RunAsync("select 4", Pg);

        Assert.False((await RowAsync(Ms)).IsFavorite);
        Assert.Equal(0, await _db.CountAsync("SELECT COUNT(*) FROM history WHERE kind = 'postgresql' AND is_favorite = 0"));
    }

    [Theory]
    [InlineData("tab")]
    [InlineData(null)]
    public async Task The_versions_of_a_row_and_their_number_are_its_own(string? session)
    {
        var (ms, pg) = await BothKindsAsync(session);
        await _db.Database.InsertVersionAsync(pg, "select now() -- edited");

        Assert.Equal(2, (await RowAsync(Pg)).VersionCount);
        Assert.Equal(new[] { "select now()", "select now() -- edited" },
            (await _db.Database.GetVersionsForGroupAsync(pg)).Select(v => v.SqlText).OrderBy(t => t.Length).ToArray());

        var own = (await _db.Database.GetVersionsForGroupAsync(ms)).Select(v => v.SqlText).ToArray();
        Assert.Equal(session == null ? new[] { "select now()" } : new[] { "select now()", "select 1 as older" }, own);
        Assert.Equal(own.Length, (await RowAsync(Ms)).VersionCount);
    }

    [Fact]
    public async Task A_run_replaces_the_drafts_of_its_own_row_only()
    {
        await RunAsync("select 1 as draft", Ms, status: ExecutionStatus.NotExecuted);

        await RunAsync("select 2", Pg);
        Assert.Equal(1, (await RowAsync(Pg)).VersionCount);
        Assert.Equal("select 1 as draft", (await RowAsync(Ms)).SqlText);

        await RunAsync("select 3", Ms);
        Assert.Equal(1, await _db.CountAsync("SELECT COUNT(*) FROM history WHERE kind = 'sqlserver'"));
        Assert.Equal(2, (await RowAsync(Ms)).VersionCount);
    }

    [Fact]
    public async Task Renaming_a_row_without_a_session_renames_its_own_runs_only()
    {
        var (ms, pg) = await BothKindsAsync(null);
        var inTab = await RunAsync("select now()", Ms, "tab");

        await _db.Database.UpdateTabTitleAsync(pg, "Clock");

        Assert.Equal("Clock", (await _db.ScalarAsync($"SELECT tab_title FROM history WHERE id = {pg}"))?.ToString());
        Assert.Equal(0, await _db.CountAsync($"SELECT COUNT(*) FROM history WHERE id IN ({ms}, {inTab}) AND tab_title IS NOT NULL"));
    }

    // -- A filter chooses rows; it does not change what a row is ----------------------------------------------------------

    /// <summary>A row with one starred, open run on db1 and a plain, newer one on db2 (as an older engine left it).</summary>
    private async Task<(long OnDb1, long OnDb2)> StarredAndOpenOnDb1Async()
    {
        var first = await RunAsync("select 1", Ms, "mixed", "db1");
        var second = await RunAsync("select 2", Ms, "mixed", "db2");
        await _db.ExecAsync($"UPDATE history SET is_favorite = 1, is_open = 1 WHERE id = {first};");
        return (first, second);
    }

    [Fact]
    public async Task A_filter_does_not_change_the_star_or_the_open_state_of_a_row()
    {
        await StarredAndOpenOnDb1Async();

        var row = Assert.Single(await RowsAsync(f => f.Database = "db2"));
        Assert.True(row.IsFavorite);
        Assert.True(row.IsOpen);
        Assert.Equal(1, row.ExecutionCount);   // the runs that match

        Assert.Single(await RowsAsync(f => { f.Database = "db2"; f.FavoritesOnly = true; }));
        Assert.Single(await RowsAsync(f => { f.Database = "db2"; f.IsOpen = true; }));
        Assert.Empty(await RowsAsync(f => { f.Database = "db2"; f.IsOpen = false; }));
    }

    [Fact]
    public async Task Keeping_starred_queries_keeps_every_run_of_a_starred_row()
    {
        var (first, second) = await StarredAndOpenOnDb1Async();
        var plain = await RunAsync("select 9", Ms, "plain");
        await _db.ExecAsync($"UPDATE history SET executed_at = '2020-01-01T00:00:00.0000000Z' WHERE id <> {plain};");

        Assert.Equal(0, await _db.Database.DeleteEntriesOlderThanAsync(plain));
        await _db.Database.PurgeExpiredEntriesAsync(30, 100);
        Assert.Equal(1, await _db.Database.DeleteAllNonFavoriteAsync());

        Assert.Equal(2, await _db.CountAsync($"SELECT COUNT(*) FROM history WHERE id IN ({first}, {second})"));
    }

    // -- HS-1: which version a run is ------------------------------------------------------------------------------------

    private async Task<HistoryActionResponse> SendAsync(HistoryActionRequest request)
    {
        var reply = await new HistoryRequestHandler(_db.Database).HandleActionAsync(new RpcMessage
        {
            MessageType = MessageTypes.HistoryAction,
            RequestId = 7,
            Payload = MessagePackSerializer.Serialize(request),
        });
        return MessagePackSerializer.Deserialize<HistoryActionResponse>(reply!.Payload!);
    }

    private async Task<HistoryVersionDto[]> VersionsAsync(long entryId) =>
        (await SendAsync(new HistoryActionRequest { Action = HistoryActions.GetVersions, EntryIds = new[] { entryId }, GroupScope = true })).Versions!;

    [Fact]
    public async Task The_versions_say_which_one_is_the_row_a_filter_found()
    {
        await RunAsync("select 1", Pg, database: "db1");
        await RunAsync("select 2", Pg, database: "db2");
        var row = Assert.Single(await RowsAsync(f => f.Database = "db1"));

        var versions = await VersionsAsync(row.Id);

        Assert.Equal(new[] { "select 2", "select 1" }, versions.Select(v => v.SqlText).ToArray());
        Assert.Equal(new bool?[] { false, true }, versions.Select(v => v.IsEntry).ToArray());
        Assert.Equal(new[] { "db2", "db1" }, versions.Select(v => v.Database).ToArray());
        Assert.All(versions, v => Assert.Equal((int?)Pg, v.Kind));
    }

    [Fact]
    public async Task The_version_of_a_row_is_the_run_the_row_shows_not_another_run_of_the_same_text()
    {
        // The same text ran on db1 and later, written differently, on db2: one version. For the row found on db1 it is the run on db1.
        var onDb1 = await RunAsync("select 1", Ms, database: "db1");
        await RunAsync("select 2", Ms, database: "db2");
        var again = await RunAsync("SELECT  1", Ms, database: "db2");

        var versions = await VersionsAsync(onDb1);
        Assert.Equal(2, versions.Length);
        Assert.Equal((onDb1, "select 1", "db1", (bool?)true), (versions[0].Id, versions[0].SqlText, versions[0].Database, versions[0].IsEntry));
        Assert.Equal((await _db.ScalarAsync($"SELECT executed_at FROM history WHERE id = {onDb1}"))?.ToString(), versions[0].SavedAt);

        // Without a filter the row is the newest run, and so is its version.
        Assert.Equal((again, "SELECT  1", "db2"), ((await VersionsAsync(again))[0].Id, (await VersionsAsync(again))[0].SqlText, (await VersionsAsync(again))[0].Database));
    }

    [Fact]
    public async Task A_run_whose_text_a_snapshot_repeats_is_still_the_row_s_version()
    {
        var run = await RunAsync("select 1", Ms);
        await _db.Database.InsertVersionAsync(run, "select 1");
        await _db.Database.InsertVersionAsync(run, "select 1 -- edited");

        var own = Assert.Single(await VersionsAsync(run), v => v.IsEntry == true);
        Assert.Equal((run, "select 1"), (own.Id, own.SqlText));
    }

    // -- HS-3: what a deletion removes, asked before it ------------------------------------------------------------------

    private async Task<(int?, int?)> CountAsync(params long[] ids)
    {
        var reply = await SendAsync(new HistoryActionRequest { Action = HistoryActions.CountDeletion, EntryIds = ids, GroupScope = true });
        Assert.True(reply.Success, reply.Error);
        return (reply.RunCount, reply.VersionCount);
    }

    [Fact]
    public async Task The_runs_counted_before_a_deletion_are_the_ones_it_removes()
    {
        await RunAsync("select 1", Ms, database: "db1");
        await RunAsync("select 2", Ms, database: "db2");
        await RunAsync("select 2", Ms, database: "db2");
        await RunAsync("select 2", Pg);
        var other = await RunAsync("select 5", Ms, "other");

        var found = Assert.Single(await RowsAsync(f => f.Database = "db1"));
        Assert.Equal(1, found.ExecutionCount);                 // the runs that match
        Assert.Equal((3, 2), await CountAsync(found.Id));      // the runs that go

        // A run added after the list was read counts; several rows add up; two ids of one row count once.
        var later = await RunAsync("select 3", Ms, database: "db2");
        Assert.Equal((4, 3), await CountAsync(found.Id));
        Assert.Equal((5, 4), await CountAsync(found.Id, other, later));

        Assert.Equal(5, await _db.Database.DeleteGroupsAsync(new[] { found.Id, other, later }));
        Assert.Equal((0, 0), await CountAsync(found.Id));      // gone
    }

    [Fact]
    public async Task A_draft_is_a_version_but_not_a_run()
    {
        var draft = await RunAsync("select 1", Ms, status: ExecutionStatus.NotExecuted);
        await RunAsync("select 2", Ms, status: ExecutionStatus.NotExecuted);
        Assert.Equal((0, 2), await CountAsync(draft));
        Assert.Equal(2, (await RowAsync(Ms)).VersionCount);
    }

    [Fact]
    public async Task Without_group_scope_only_the_named_runs_count()
    {
        var first = await RunAsync("select 1", Ms);
        await RunAsync("select 2", Ms);

        var reply = await SendAsync(new HistoryActionRequest { Action = HistoryActions.CountDeletion, EntryIds = new[] { first, 999L } });

        Assert.Equal((1, 1), (reply.RunCount, reply.VersionCount));
    }

    // -- HS-2: "Remove older" goes by the rows of the list ----------------------------------------------------------------

    private Task DateAsync(long id, string at) => _db.ExecAsync($"UPDATE history SET executed_at = '{at}' WHERE id = {id};");

    private Task<HistoryActionResponse> OlderAsync(int action, long anchor, bool? keep = true, bool? group = true) =>
        SendAsync(new HistoryActionRequest { Action = action, EntryIds = new[] { anchor }, KeepFavorites = keep, GroupScope = group });

    /// <summary>Four queries of two runs each, last run in September (starred), October, November and December. Every first run is of January.</summary>
    private async Task<long[]> FourQueriesAsync()
    {
        var last = new long[4];
        for (var i = 0; i < 4; i++)
        {
            await DateAsync(await RunAsync($"select {i} as first", Ms, "tab" + i), "2026-01-01T10:00:00.0000000Z");
            last[i] = await RunAsync($"select {i} as second", Ms, "tab" + i);
            await _db.Database.InsertVersionAsync(last[i], $"select {i} as snapshot");
            await DateAsync(last[i], $"2026-{9 + i:00}-01T10:00:00.0000000Z");
        }
        await _db.Database.ToggleFavoriteGroupAsync(last[0]);
        return last;
    }

    [Fact]
    public async Task Remove_older_removes_whole_rows_and_leaves_the_runs_of_the_chosen_and_newer_ones()
    {
        var last = await FourQueriesAsync();
        var before = (await RowsAsync()).ToDictionary(r => r.SessionKey!, r => (r.ExecutionCount, r.VersionCount));

        var counted = await OlderAsync(HistoryActions.CountOlder, last[2]);
        Assert.Equal((true, (int?)1), (counted.Success, counted.EntryCount));
        Assert.Equal(8, await _db.CountAsync("SELECT COUNT(*) FROM history"));   // a question changes nothing

        var removed = await OlderAsync(HistoryActions.RemoveOlderThan, last[2]);

        Assert.Equal((true, 2, (int?)1), (removed.Success, removed.DeletedCount, removed.EntryCount));
        var rows = await RowsAsync();
        Assert.Equal(new[] { "tab3", "tab2", "tab0" }, rows.Select(r => r.SessionKey).ToArray());
        Assert.All(rows, r => Assert.Equal(before[r.SessionKey!], (r.ExecutionCount, r.VersionCount)));
        // Nothing of the removed one stays behind: no snapshot, no name.
        Assert.Equal(3, await _db.CountAsync("SELECT COUNT(*) FROM history_versions"));
        Assert.Equal(3, await _db.CountAsync("SELECT COUNT(*) FROM query_sessions"));
    }

    [Fact]
    public async Task Remove_older_takes_starred_rows_only_when_told_to()
    {
        var last = await FourQueriesAsync();
        Assert.Equal(2, (await OlderAsync(HistoryActions.CountOlder, last[2], keep: false)).EntryCount);
        Assert.Equal(2, (await OlderAsync(HistoryActions.RemoveOlderThan, last[2], keep: false)).EntryCount);
        Assert.Equal(new[] { "tab3", "tab2" }, (await RowsAsync()).Select(r => r.SessionKey).ToArray());
    }

    [Fact]
    public async Task Remove_older_with_nothing_older_removes_nothing_although_there_are_earlier_runs()
    {
        var last = await FourQueriesAsync();
        Assert.Equal(0, (await OlderAsync(HistoryActions.CountOlder, last[0])).EntryCount);
        var removed = await OlderAsync(HistoryActions.RemoveOlderThan, last[0]);
        Assert.Equal((true, 0, (int?)0), (removed.Success, removed.DeletedCount, removed.EntryCount));
        Assert.Equal(8, await _db.CountAsync("SELECT COUNT(*) FROM history"));
    }

    [Fact]
    public async Task Remove_older_keeps_the_sessions_name_while_a_newer_row_of_the_same_tab_needs_it()
    {
        await DateAsync(await RunAsync("select 1", Pg), "2026-01-01T10:00:00.0000000Z");
        var ms = await RunAsync("select 1", Ms);
        Assert.Equal(1, (await OlderAsync(HistoryActions.RemoveOlderThan, ms)).EntryCount);
        Assert.Equal("tab", Assert.Single(await RowsAsync()).SessionKey);
    }

    [Fact]
    public async Task Remove_older_compares_times_not_their_spelling()
    {
        // A saved version rewrites the time as "YYYY-MM-DD HH:MM:SS": as text it is before every ISO time of that day.
        var newer = await RunAsync("select 1", Ms, "a");
        var anchor = await RunAsync("select 2", Ms, "b");
        await DateAsync(newer, "2026-06-16 05:17:30");
        await DateAsync(anchor, "2026-06-16T05:17:00.0000000Z");
        Assert.Equal(0, (await OlderAsync(HistoryActions.RemoveOlderThan, anchor)).EntryCount);
        Assert.Equal(2, (await RowsAsync()).Count);
    }

    [Theory]
    [InlineData(HistoryActions.CountOlder)]
    [InlineData(HistoryActions.RemoveOlderThan)]
    public async Task Remove_older_of_an_entry_that_is_gone_says_so(int action)
    {
        await FourQueriesAsync();
        var reply = await OlderAsync(action, 999);
        Assert.Equal((false, "Entry not found", (int?)null), (reply.Success, reply.Error, reply.EntryCount));
        Assert.Equal(8, await _db.CountAsync("SELECT COUNT(*) FROM history"));
    }

    [Fact]
    public async Task Without_group_scope_remove_older_removes_runs_as_an_earlier_page_expects()
    {
        var last = await FourQueriesAsync();
        Assert.Equal(4, (await OlderAsync(HistoryActions.CountOlder, last[2], group: null)).EntryCount);
        var removed = await OlderAsync(HistoryActions.RemoveOlderThan, last[2], group: null);
        Assert.Equal((true, 4), (removed.Success, removed.DeletedCount));   // both of tab1, the first of tab2 and tab3
        Assert.Equal(4, await _db.CountAsync("SELECT COUNT(*) FROM history"));
        Assert.True((await OlderAsync(HistoryActions.RemoveOlderThan, 999, group: null)).Success);
    }
}
