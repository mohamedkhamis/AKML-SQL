using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Models.History;
using AkmlSql.Core.Team;
using AkmlSql.Engine.History;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team;
using AkmlSql.Engine.Tests.Team.Handlers;
using MessagePack;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AkmlSql.Engine.Tests.History;

/// <summary>
/// Spec 048 (T087, research R16, FR-042–FR-045): history in Team mode. Once Team mode has been on, a browser's records go to
/// the Team store's history database stamped with the signed-in user (the owner while Team mode is off), its searches list
/// only that user's rows, and an action naming an entry that is not the caller's is refused whole. With activity.review a
/// search may name another user (<c>ForUserId</c>): read-only, with full SQL, versions and diff, audited once per reviewer and
/// user per 10 minutes. The first activation copies the classic web history in as the owner's, once. Before any activation,
/// and over the named pipe, the classic database is used exactly as before.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamHistoryTests : IAsyncLifetime
{
    private TeamTestKit _kit = null!;
    private readonly TeamTestKit.CapturingAuditLog _audit = new();
    private HistoryTestDb _classic = null!;
    private HistoryRequestHandler _handler = null!;
    private string _ana = null!;
    private string _ben = null!;
    private string _rae = null!;

    public async Task InitializeAsync()
    {
        _kit = new TeamTestKit();
        _kit.Services.Audit = _audit;
        _classic = await HistoryTestDb.CreateAsync("akml-team-classic");
        _handler = new HistoryRequestHandler(_classic.Database, _kit.Services.History);
        _ana = _kit.AddUser("ana", BuiltInRoles.Developer);
        _ben = _kit.AddUser("ben", BuiltInRoles.Developer);
        _rae = _kit.AddUser("rae", BuiltInRoles.Administrator);
        _kit.SetState(TeamStates.On);
    }

    public async Task DisposeAsync()
    {
        await _classic.DisposeAsync();
        _kit.Dispose();
    }

    private string TeamDbPath => Path.Combine(_kit.Location.Root, "history.db");

    // ── helpers: a request on a bridge connection acting for a user (null: the named pipe) ──────────────

    private static async Task<RpcMessage?> AsAsync(string? userId, Func<Task<RpcMessage?>> send)
    {
        if (userId == null) return await send();
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetPrincipal(new TeamPrincipal(userId, userId == TeamStore.OwnerUserId ? null : "session-" + userId));
            BridgeConnection.SetAuthenticated(true);
            return await send();
        }
    }

    private static RpcMessage Message<T>(int type, T payload) =>
        new() { MessageType = type, RequestId = 7, Payload = MessagePackSerializer.Serialize(payload) };

    private async Task<long> RecordAsync(string? userId, string sql, string? sessionKey = "tab-1")
    {
        var reply = await AsAsync(userId, () => _handler.HandleRecordAsync(Message(MessageTypes.HistoryRecord, new HistoryRecordRequest
        {
            SqlText = sql, Server = "srv", Database = "Northwind", DurationMs = 3, RowCount = 1, Status = (int)ExecutionStatus.Success,
            SessionKey = sessionKey,
        })));
        var response = MessagePackSerializer.Deserialize<HistoryRecordResponse>(reply!.Payload!);
        Assert.True(response.Success, response.Error);
        return response.EntryId;
    }

    private async Task<HistorySearchResponse> SearchAsync(string? userId, string? forUserId = null, bool group = false)
    {
        var reply = await AsAsync(userId, () => _handler.HandleSearchAsync(Message(MessageTypes.HistorySearch,
            new HistorySearchRequest { Limit = 100, Deduplicate = group, ForUserId = forUserId })));
        return MessagePackSerializer.Deserialize<HistorySearchResponse>(reply!.Payload!);
    }

    private async Task<HistoryActionResponse> ActAsync(string? userId, HistoryActionRequest request)
    {
        var reply = await AsAsync(userId, () => _handler.HandleActionAsync(Message(MessageTypes.HistoryAction, request)));
        return MessagePackSerializer.Deserialize<HistoryActionResponse>(reply!.Payload!);
    }

    private async Task<long> CountAsync(string path, string sql)
    {
        await using var conn = new SqliteConnection($"Data Source={path}");
        await conn.OpenAsync();
        await using var cmd = new SqliteCommand(sql, conn);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync());
    }

    private static string[] Texts(HistorySearchResponse r) => r.Entries.Select(e => e.SqlText).OrderBy(t => t).ToArray();

    // ── recording and searching ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_record_is_stamped_with_the_signed_in_user_in_the_team_database()
    {
        var id = await RecordAsync(_ana, "SELECT 'ana 1'");

        Assert.Equal(1, await CountAsync(TeamDbPath, $"SELECT COUNT(*) FROM history WHERE id = {id} AND user_id = '{_ana}'"));
        Assert.Equal(0, await _classic.CountAsync("SELECT COUNT(*) FROM history"));
    }

    [Fact]
    public async Task A_search_lists_only_the_callers_rows()
    {
        await RecordAsync(_ana, "SELECT 'ana 1'");
        await RecordAsync(_ana, "SELECT 'ana 2'", "tab-2");
        await RecordAsync(_ben, "SELECT 'ben 1'");

        Assert.Equal(new[] { "SELECT 'ana 1'", "SELECT 'ana 2'" }, Texts(await SearchAsync(_ana)));
        Assert.Equal(new[] { "SELECT 'ben 1'" }, Texts(await SearchAsync(_ben)));
        Assert.Equal(2, (await SearchAsync(_ana, group: true)).TotalCount);
    }

    [Fact]
    public async Task Query_sessions_are_per_user_even_for_the_same_tab_key()
    {
        await RecordAsync(_ana, "SELECT 'ana'", "shared-key");
        await RecordAsync(_ben, "SELECT 'ben'", "shared-key");

        Assert.Equal(2, await CountAsync(TeamDbPath, "SELECT COUNT(*) FROM query_sessions WHERE session_key = 'shared-key'"));
        Assert.Equal(1, await CountAsync(TeamDbPath, $"SELECT COUNT(*) FROM query_sessions WHERE user_id = '{_ana}'"));
        Assert.Single((await SearchAsync(_ana, group: true)).Entries);
    }

    // ── review ──────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Another_users_history_needs_activity_review()
    {
        await RecordAsync(_ana, "SELECT 'ana'");

        var refused = await SearchAsync(_ben, forUserId: _ana);

        Assert.False(refused.Success);
        Assert.Equal(HistoryTeamTexts.ReviewNotAllowed, refused.Error);
        Assert.Empty(refused.Entries);
    }

    [Fact]
    public async Task A_reviewer_reads_another_users_history_and_each_browse_is_audited_once_per_10_minutes()
    {
        await RecordAsync(_ana, "SELECT 'ana'");
        await RecordAsync(_rae, "SELECT 'rae'");

        Assert.Equal(new[] { "SELECT 'ana'" }, Texts(await SearchAsync(_rae, forUserId: _ana)));
        await SearchAsync(_rae, forUserId: _ana);
        Assert.Single(_audit.Entries, e => e.Event == AuditEvents.ReviewHistory);
        var entry = _audit.Entries.Single(e => e.Event == AuditEvents.ReviewHistory);
        Assert.Equal(_rae, entry.UserId);
        Assert.Equal("user:" + _ana, entry.Target);

        _kit.Advance(TimeSpan.FromMinutes(11));
        await SearchAsync(_rae, forUserId: _ana);
        Assert.Equal(2, _audit.Entries.Count(e => e.Event == AuditEvents.ReviewHistory));
        Assert.Equal(new[] { "SELECT 'rae'" }, Texts(await SearchAsync(_rae)));   // without ForUserId: the reviewer's own
    }

    [Fact]
    public async Task A_review_is_read_only_full_sql_versions_and_diff_work()
    {
        var first = await RecordAsync(_ana, "SELECT 'ana one'");
        var second = await RecordAsync(_ana, "SELECT 'ana two'", "tab-2");

        Assert.Equal("SELECT 'ana one'", (await ActAsync(_rae, new HistoryActionRequest { Action = HistoryActions.GetFullSql, EntryIds = new[] { first } })).FullSqlText);
        Assert.True((await ActAsync(_rae, new HistoryActionRequest { Action = HistoryActions.GetVersions, EntryIds = new[] { first } })).Success);
        var diff = await ActAsync(_rae, new HistoryActionRequest { Action = HistoryActions.GetDiff, EntryIds = new[] { first, second } });
        Assert.True(diff.Success, diff.Error);

        foreach (var change in new[]
                 {
                     new HistoryActionRequest { Action = HistoryActions.ToggleFavorite, EntryIds = new[] { first } },
                     new HistoryActionRequest { Action = HistoryActions.Rename, EntryIds = new[] { first }, NewName = "mine now" },
                     new HistoryActionRequest { Action = HistoryActions.Delete, EntryIds = new[] { first } },
                     new HistoryActionRequest { Action = HistoryActions.CountDeletion, EntryIds = new[] { first }, GroupScope = true },
                     new HistoryActionRequest { Action = HistoryActions.RemoveOlderThan, EntryIds = new[] { second }, KeepFavorites = false },
                 })
        {
            var reply = await ActAsync(_rae, change);
            Assert.False(reply.Success);
            Assert.Equal(HistoryTeamTexts.ReviewReadOnly, reply.Error);
        }
        Assert.Equal(2, await CountAsync(TeamDbPath, $"SELECT COUNT(*) FROM history WHERE user_id = '{_ana}' AND is_favorite = 0"));
    }

    [Fact]
    public async Task Without_activity_review_another_users_entry_does_not_exist()
    {
        var anas = await RecordAsync(_ana, "SELECT 'ana'");

        var read = await ActAsync(_ben, new HistoryActionRequest { Action = HistoryActions.GetFullSql, EntryIds = new[] { anas } });

        Assert.False(read.Success);
        Assert.Equal(HistoryTeamTexts.NotFound, read.Error);
        Assert.Null(read.FullSqlText);
    }

    [Fact]
    public async Task One_foreign_id_refuses_the_whole_action()
    {
        var mine = await RecordAsync(_ana, "SELECT 'ana'");
        var bens = await RecordAsync(_ben, "SELECT 'ben'");

        var reply = await ActAsync(_ana, new HistoryActionRequest { Action = HistoryActions.Delete, EntryIds = new[] { mine, bens } });

        Assert.False(reply.Success);
        Assert.Equal(2, await CountAsync(TeamDbPath, "SELECT COUNT(*) FROM history"));
        var counted = await ActAsync(_ana, new HistoryActionRequest { Action = HistoryActions.CountDeletion, EntryIds = new[] { mine, bens }, GroupScope = true });
        Assert.Equal((false, HistoryTeamTexts.NotFound), (counted.Success, counted.Error));
        Assert.True((await ActAsync(_ana, new HistoryActionRequest { Action = HistoryActions.Delete, EntryIds = new[] { mine } })).Success);
        Assert.Equal(1, await CountAsync(TeamDbPath, "SELECT COUNT(*) FROM history"));
    }

    /// <summary>
    /// UI test 2026-12-29, HS-3: an entry deleted in another window is 0 runs and 0 versions, so the page can say that it is gone. The
    /// answer for another person's entry is the same to the byte, whatever is asked: it never says that there is one.
    /// </summary>
    [Theory]
    [InlineData(HistoryActions.CountDeletion)]
    [InlineData(HistoryActions.Delete)]
    [InlineData(HistoryActions.CountOlder)]
    [InlineData(HistoryActions.RemoveOlderThan)]
    [InlineData(HistoryActions.GetFullSql)]
    [InlineData(HistoryActions.GetEntries)]
    [InlineData(HistoryActions.GetVersions)]
    [InlineData(HistoryActions.Rename)]
    [InlineData(HistoryActions.ToggleFavorite)]
    public async Task An_entry_that_is_gone_and_another_persons_get_the_same_answer(int action)
    {
        var gone = await RecordAsync(_ana, "SELECT 'gone'", "tab-0");
        Assert.True((await ActAsync(_ana, new HistoryActionRequest { Action = HistoryActions.Delete, EntryIds = new[] { gone }, GroupScope = true })).Success);
        var mine = await RecordAsync(_ana, "SELECT 'ana'");
        var bens = await RecordAsync(_ben, "SELECT 'ben'");

        foreach (var with in new[] { Array.Empty<long>(), new[] { mine } })
        {
            var replies = new List<byte[]>();
            foreach (var id in new[] { gone, bens })
            {
                var request = new HistoryActionRequest { Action = action, EntryIds = with.Append(id).ToArray(), GroupScope = true, KeepFavorites = true, NewName = "x" };
                replies.Add((await AsAsync(_ana, () => _handler.HandleActionAsync(Message(MessageTypes.HistoryAction, request))))!.Payload!);
            }
            Assert.Equal(replies[0], replies[1]);
            var reply = MessagePackSerializer.Deserialize<HistoryActionResponse>(replies[0]);
            if (action == HistoryActions.CountDeletion && with.Length == 0) Assert.Equal((true, (int?)0, (int?)0), (reply.Success, reply.RunCount, reply.VersionCount));
            else Assert.Equal((false, HistoryTeamTexts.NotFound), (reply.Success, reply.Error));
        }
        Assert.Equal(2, await CountAsync(TeamDbPath, "SELECT COUNT(*) FROM history"));
    }

    [Fact]
    public async Task A_reviewer_is_told_that_an_entry_is_gone_and_still_changes_nothing_of_another_person()
    {
        var anas = await RecordAsync(_ana, "SELECT 'ana'");
        HistoryActionRequest Count(long id) => new() { Action = HistoryActions.CountDeletion, EntryIds = new[] { id }, GroupScope = true };

        Assert.Equal((true, (int?)0), ((await ActAsync(_rae, Count(9999))).Success, (await ActAsync(_rae, Count(9999))).VersionCount));
        foreach (var action in new[] { HistoryActions.CountDeletion, HistoryActions.CountOlder, HistoryActions.RemoveOlderThan })
        {
            var reply = await ActAsync(_rae, new HistoryActionRequest { Action = action, EntryIds = new[] { anas }, GroupScope = true });
            Assert.Equal((false, HistoryTeamTexts.ReviewReadOnly), (reply.Success, reply.Error));
        }
    }

    [Fact]
    public async Task Older_entries_are_counted_and_removed_among_the_callers_own()
    {
        await RecordAsync(_ben, "SELECT 'ben old'");
        await RecordAsync(_ana, "SELECT 'ana old'");
        await RecordAsync(_ana, "SELECT 'ana old too'", "tab-3");
        await Task.Delay(1100);   // the times are compared by the second
        var anchor = await RecordAsync(_ana, "SELECT 'ana new'", "tab-2");
        HistoryActionRequest Older(int action) => new() { Action = action, EntryIds = new[] { anchor }, KeepFavorites = true, GroupScope = true };

        Assert.Equal(2, (await ActAsync(_ana, Older(HistoryActions.CountOlder))).EntryCount);
        Assert.Equal(2, (await ActAsync(_ana, Older(HistoryActions.RemoveOlderThan))).EntryCount);
        Assert.Equal(new[] { "SELECT 'ana new'" }, Texts(await SearchAsync(_ana)));
        Assert.Equal(new[] { "SELECT 'ben old'" }, Texts(await SearchAsync(_ben)));
        Assert.Equal(1, await CountAsync(TeamDbPath, $"SELECT COUNT(*) FROM query_sessions WHERE user_id = '{_ben}'"));
    }

    /// <summary>UI test 2026-12-29, HS-2: without a query session the same text of two people is two rows with one key; each acts on their own.</summary>
    [Fact]
    public async Task The_same_text_of_two_users_is_two_rows()
    {
        var mine = await RecordAsync(_ana, "SELECT 'same'", null);
        await RecordAsync(_ben, "SELECT 'same'", null);
        await RecordAsync(_ben, "SELECT 'same'", null);

        var counted = await ActAsync(_ana, new HistoryActionRequest { Action = HistoryActions.CountDeletion, EntryIds = new[] { mine }, GroupScope = true });
        Assert.Equal((1, 1), (counted.RunCount, counted.VersionCount));
        Assert.True((await ActAsync(_ana, new HistoryActionRequest { Action = HistoryActions.ToggleFavorite, EntryIds = new[] { mine }, GroupScope = true })).IsFavorite);
        Assert.False(Assert.Single((await SearchAsync(_ben, group: true)).Entries).IsFavorite);

        // "Clear history (except starred)" of Ben: Ana's star does not keep his.
        Assert.True((await ActAsync(_ben, new HistoryActionRequest { Action = HistoryActions.DeleteAll })).Success);
        Assert.Empty((await SearchAsync(_ben)).Entries);
        Assert.Equal(1, (await ActAsync(_ana, new HistoryActionRequest { Action = HistoryActions.Delete, EntryIds = new[] { mine }, GroupScope = true })).DeletedCount);
    }

    [Fact]
    public async Task Clearing_history_and_removing_older_entries_touch_only_the_callers_rows()
    {
        await RecordAsync(_ben, "SELECT 'ben old'");
        await RecordAsync(_ana, "SELECT 'ana old'");
        var anchor = await RecordAsync(_ana, "SELECT 'ana new'", "tab-2");

        Assert.True((await ActAsync(_ana, new HistoryActionRequest { Action = HistoryActions.RemoveOlderThan, EntryIds = new[] { anchor }, KeepFavorites = false })).Success);
        Assert.True((await ActAsync(_ana, new HistoryActionRequest { Action = HistoryActions.DeleteAll })).Success);

        Assert.Empty((await SearchAsync(_ana)).Entries);
        Assert.Equal(new[] { "SELECT 'ben old'" }, Texts(await SearchAsync(_ben)));
    }

    [Fact]
    public async Task Export_to_a_file_and_open_state_reconciliation_are_not_for_browsers()
    {
        foreach (var action in new[]
                 {
                     new HistoryActionRequest { Action = HistoryActions.Export, ExportPath = Path.Combine(_kit.Folder, "out.csv"), ExportFormat = 0 },
                     new HistoryActionRequest { Action = HistoryActions.ReconcileOpen, OwnerPid = Environment.ProcessId },
                 })
        {
            var reply = await ActAsync(_ana, action);
            Assert.False(reply.Success);
            Assert.Equal(HistoryTeamTexts.NotFromBrowser, reply.Error);
        }
        Assert.False(File.Exists(Path.Combine(_kit.Folder, "out.csv")));
    }

    // ── retention (review R35) ──────────────────────────────────────────────────────────────────────────

    /// <summary>One run in <paramref name="db"/> (a user's view, or the classic database) made <paramref name="age"/> ago.</summary>
    private static async Task<long> SeedRunAsync(HistoryDatabase db, string path, string sql, TimeSpan age, bool favourite = false)
    {
        var id = await db.InsertEntryAsync(sql, false, "srv", "Northwind", null, 3, 1, (int)ExecutionStatus.Success, null, source: null, tabTitle: null);
        await using var conn = new SqliteConnection($"Data Source={path}");
        await conn.OpenAsync();
        await using var cmd = new SqliteCommand("UPDATE history SET executed_at = @at, is_favorite = @fav WHERE id = @id;", conn);
        cmd.Parameters.AddWithValue("@at", (DateTime.UtcNow - age).ToString("o", System.Globalization.CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("@fav", favourite ? 1 : 0);
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync();
        return id;
    }

    private static async Task<long[]> RunIdsAsync(string path, string where)
    {
        await using var conn = new SqliteConnection($"Data Source={path}");
        await conn.OpenAsync();
        await using var cmd = new SqliteCommand($"SELECT id FROM history WHERE {where} ORDER BY id;", conn);
        var ids = new List<long>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) ids.Add(reader.GetInt64(0));
        return ids.ToArray();
    }

    /// <summary>
    /// Review R35 (data-model §3): the Team database holds every user's history, and <c>history.maxEntries</c> was sized for
    /// one person's, so the cap counts each user's rows. One user's volume never removes another user's history.
    /// </summary>
    [Fact]
    public async Task Retention_applies_the_entry_cap_to_each_user_and_never_removes_another_users_rows()
    {
        var history = _kit.Services.History;
        await history.EnsureInitializedAsync();
        var (ana, ben) = (history.Database.ForUser(_ana), history.Database.ForUser(_ben));
        // Ben ran two queries three weeks ago. Ana ran five today. The cap is three.
        var bens = new[]
        {
            await SeedRunAsync(ben, TeamDbPath, "SELECT 'ben 1'", TimeSpan.FromDays(21)),
            await SeedRunAsync(ben, TeamDbPath, "SELECT 'ben 2'", TimeSpan.FromDays(20)),
        };
        var anas = new List<long>();
        for (var i = 1; i <= 5; i++) anas.Add(await SeedRunAsync(ana, TeamDbPath, $"SELECT 'ana {i}'", TimeSpan.FromMinutes(60 - i)));

        await history.StartRetentionAsync(new AkmlSql.Core.Config.HistorySettings { Enabled = true, RetentionDays = 90, MaxEntries = 3 });

        Assert.Equal(bens, await RunIdsAsync(TeamDbPath, $"user_id = '{_ben}'"));                  // under the cap: untouched
        Assert.Equal(anas.Skip(2).ToArray(), await RunIdsAsync(TeamDbPath, $"user_id = '{_ana}'")); // over it: her two oldest go
    }

    [Fact]
    public async Task Retention_keeps_starred_rows_and_still_removes_every_users_rows_past_the_age_limit()
    {
        var history = _kit.Services.History;
        await history.EnsureInitializedAsync();
        var (ana, ben) = (history.Database.ForUser(_ana), history.Database.ForUser(_ben));
        var benOld = await SeedRunAsync(ben, TeamDbPath, "SELECT 'ben old'", TimeSpan.FromDays(100));
        var benStar = await SeedRunAsync(ben, TeamDbPath, "SELECT 'ben starred'", TimeSpan.FromDays(100), favourite: true);
        // Ana is two over the cap of three; her oldest row is starred, so the two oldest unstarred rows go instead.
        var anaStar = await SeedRunAsync(ana, TeamDbPath, "SELECT 'ana starred'", TimeSpan.FromMinutes(60), favourite: true);
        var anas = new List<long>();
        for (var i = 1; i <= 4; i++) anas.Add(await SeedRunAsync(ana, TeamDbPath, $"SELECT 'ana {i}'", TimeSpan.FromMinutes(50 - i)));

        await history.StartRetentionAsync(new AkmlSql.Core.Config.HistorySettings { Enabled = true, RetentionDays = 90, MaxEntries = 3 });

        Assert.Equal(new[] { benStar }, await RunIdsAsync(TeamDbPath, $"user_id = '{_ben}'"));
        Assert.DoesNotContain(benOld, await RunIdsAsync(TeamDbPath, "1 = 1"));
        Assert.Equal(new[] { anaStar, anas[2], anas[3] }, await RunIdsAsync(TeamDbPath, $"user_id = '{_ana}'"));
    }

    /// <summary>Review R35: the classic database (SSMS, and a browser before any activation) keeps its one cap over all rows.</summary>
    [Fact]
    public async Task The_classic_database_keeps_one_entry_cap_over_all_its_rows()
    {
        var ids = new List<long>();
        for (var i = 1; i <= 5; i++) ids.Add(await SeedRunAsync(_classic.Database, _classic.Path, $"SELECT 'classic {i}'", TimeSpan.FromMinutes(60 - i)));

        await _classic.Database.PurgeExpiredEntriesAsync(retentionDays: 90, maxEntries: 3);

        Assert.Equal(ids.Skip(2).ToArray(), await RunIdsAsync(_classic.Path, "1 = 1"));
    }

    // ── activation, Team mode off, never on, the pipe ───────────────────────────────────────────────────

    [Fact]
    public async Task The_first_activation_copies_the_classic_web_history_as_the_owners_once()
    {
        using var h = new TeamEngineHarness(on: false);
        var classic = new HistoryDatabase(h.Kit.ClassicHistoryPath);
        await classic.InitializeAsync();
        var copied = await classic.InsertEntryAsync("SELECT 'from before team mode'", false, "srv", "db", null, 1, 1, 0, null, null, null, sessionKey: "old-tab");
        await classic.SaveVersionBySourceAsync(string.Empty, "SELECT 'edited before team mode'", "old-tab");

        var on = await h.Team.Mode.EnableAsync(new TeamEnableArgs("khamis", "Owner", TeamEngineHarness.OwnerPassword, "backup passphrase long", true));
        Assert.True(on.Ok, on.Message);
        await h.Team.Mode.LastClearing;

        var teamDb = Path.Combine(h.Kit.Location.Root, "history.db");
        Assert.Equal(1, await CountAsync(teamDb, "SELECT COUNT(*) FROM history WHERE user_id = 'owner'"));
        Assert.Equal(1, await CountAsync(teamDb, "SELECT COUNT(*) FROM query_sessions WHERE user_id = 'owner' AND session_key = 'old-tab'"));
        Assert.Equal(1, await CountAsync(teamDb, "SELECT COUNT(*) FROM history_versions"));
        Assert.Equal(1, await CountAsync(teamDb, "SELECT COUNT(*) FROM history_fts WHERE history_fts MATCH 'edited'"));
        Assert.Equal(1, await CountAsync(h.Kit.ClassicHistoryPath, "SELECT COUNT(*) FROM history"));   // the classic database is kept

        Assert.Equal(0, await h.Team.History.CopyClassicAsync(h.Kit.ClassicHistoryPath));   // a re-run adds nothing
        Assert.Equal(1, await CountAsync(teamDb, "SELECT COUNT(*) FROM history"));
        Assert.True(copied > 0);
    }

    [Fact]
    public async Task With_team_mode_off_after_an_activation_requests_act_as_the_owner_in_the_team_database()
    {
        var before = await RecordAsync(TeamStore.OwnerUserId, "SELECT 'owner while on'");
        _kit.SetState(TeamStates.Off);

        await RecordAsync(TeamStore.OwnerUserId, "SELECT 'owner while off'", "tab-2");

        Assert.Equal(new[] { "SELECT 'owner while off'", "SELECT 'owner while on'" }, Texts(await SearchAsync(TeamStore.OwnerUserId)));
        Assert.Equal(2, await CountAsync(TeamDbPath, "SELECT COUNT(*) FROM history WHERE user_id = 'owner'"));
        Assert.True(before > 0);
        Assert.Equal(0, await _classic.CountAsync("SELECT COUNT(*) FROM history"));
    }

    [Fact]
    public async Task Before_any_activation_a_browser_uses_the_classic_database_as_before()
    {
        _kit.SetState(TeamStates.Never);

        var id = await RecordAsync(TeamStore.OwnerUserId, "SELECT 'single user'");

        Assert.Equal(1, await _classic.CountAsync($"SELECT COUNT(*) FROM history WHERE id = {id} AND user_id IS NULL"));
        Assert.Equal(new[] { "SELECT 'single user'" }, Texts(await SearchAsync(TeamStore.OwnerUserId)));
        Assert.False(File.Exists(TeamDbPath) && await CountAsync(TeamDbPath, "SELECT COUNT(*) FROM history") > 0);
    }

    [Fact]
    public async Task The_named_pipe_keeps_the_classic_database_with_team_mode_on()
    {
        await RecordAsync(_ana, "SELECT 'ana in the browser'");

        var id = await RecordAsync(null, "SELECT 'from SSMS'");

        Assert.Equal(1, await _classic.CountAsync($"SELECT COUNT(*) FROM history WHERE id = {id} AND user_id IS NULL"));
        Assert.Equal(new[] { "SELECT 'from SSMS'" }, Texts(await SearchAsync(null)));
    }

    [Fact]
    public async Task The_engine_composition_serves_team_history_over_the_bridge()
    {
        using var h = new TeamEngineHarness();
        var (_, ana, _) = h.SignedInUser("ana", BuiltInRoles.Developer);
        var (_, ben, _) = h.SignedInUser("ben", BuiltInRoles.Developer);

        h.SendRaw(ana, MessageTypes.HistoryRecord, new HistoryRecordRequest { SqlText = "SELECT 'routed ana'", Status = 0, SessionKey = "t" });
        h.SendRaw(ben, MessageTypes.HistoryRecord, new HistoryRecordRequest { SqlText = "SELECT 'routed ben'", Status = 0, SessionKey = "t" });

        var reply = h.SendRaw(ana, MessageTypes.HistorySearch, new HistorySearchRequest { Limit = 50 });
        var found = MessagePackSerializer.Deserialize<HistorySearchResponse>(reply!.Payload!);
        Assert.Equal(new[] { "SELECT 'routed ana'" }, found.Entries.Select(e => e.SqlText));
    }
}
