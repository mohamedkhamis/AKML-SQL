using AkmlSql.Core.Models.History;
using AkmlSql.Engine.History;
using Xunit;

namespace AkmlSql.Engine.Tests.History;

/// <summary>
/// Spec 048 (T086, data-model §3): history schema v5. A v4 database upgrades in place, adding a null <c>user_id</c> to
/// <c>history</c> and <c>query_sessions</c> and the index <c>IX_history_user_executed</c>; its rows keep a null user and every
/// search returns what it returned before. The Team store's database (per user) makes query sessions unique per user.
/// </summary>
public sealed class HistorySchemaV5Tests : IAsyncLifetime
{
    private HistoryTestDb _db = null!;

    public async Task InitializeAsync() => _db = await HistoryTestDb.CreateAsync("akml-v5");

    public async Task DisposeAsync() => await _db.DisposeAsync();

    private Task<long> Columns(string table, string column) =>
        _db.CountAsync($"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'");

    private async Task<List<(long Id, string Sql)>> SearchAsync(bool group, string? text = null)
    {
        var (entries, _) = await _db.Database.SearchAsync(new HistoryFilter { Limit = 100, Deduplicate = group, SearchText = text });
        return entries.Select(e => (e.Id, e.SqlText)).ToList();
    }

    [Fact]
    public async Task A_v4_database_upgrades_to_v5_with_a_null_user_and_its_index()
    {
        await _db.RunAsync("SELECT 'one' FROM dbo.Orders", "k1");
        await _db.RunAsync("SELECT 'two' FROM dbo.Orders", "k1");
        await _db.RunAsync("SELECT 'three' FROM dbo.Customers", "k2");
        var before = (Grouped: await SearchAsync(true), Runs: await SearchAsync(false), Text: await SearchAsync(false, "Customers"));

        // Turn the database back into what a v4 engine left: no user columns, no index, version 4.
        await _db.ExecAsync("DROP INDEX IF EXISTS IX_history_user_executed;");
        await _db.ExecAsync("ALTER TABLE history DROP COLUMN user_id;");
        await _db.ExecAsync("ALTER TABLE query_sessions DROP COLUMN user_id;");
        await _db.ExecAsync("UPDATE metadata SET value = '4' WHERE key = 'schema_version';");
        Assert.Equal(0, await Columns("history", "user_id"));

        await _db.Database.InitializeAsync();
        await _db.Database.InitializeAsync();   // idempotent

        Assert.Equal("5", (await _db.ScalarAsync("SELECT value FROM metadata WHERE key = 'schema_version'"))?.ToString());
        Assert.Equal(1, await Columns("history", "user_id"));
        Assert.Equal(1, await Columns("query_sessions", "user_id"));
        Assert.Equal(1, await _db.CountAsync("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_history_user_executed'"));
        Assert.Equal(0, await _db.CountAsync("SELECT COUNT(*) FROM history WHERE user_id IS NOT NULL"));
        Assert.Equal(0, await _db.CountAsync("SELECT COUNT(*) FROM query_sessions WHERE user_id IS NOT NULL"));

        Assert.Equal(before.Grouped, await SearchAsync(true));
        Assert.Equal(before.Runs, await SearchAsync(false));
        Assert.Equal(before.Text, await SearchAsync(false, "Customers"));
    }

    [Fact]
    public async Task A_classic_database_keeps_one_session_per_key_and_writes_no_user()
    {
        await _db.RunAsync("SELECT 1", "same-key");
        await _db.RunAsync("SELECT 2", "same-key");

        Assert.Equal(1, await _db.CountAsync("SELECT COUNT(*) FROM query_sessions"));
        Assert.Equal(1, await _db.CountAsync("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'IX_qs_session_key'"));
        Assert.Equal(0, await _db.CountAsync("SELECT COUNT(*) FROM history WHERE user_id IS NOT NULL"));
        Assert.Throws<InvalidOperationException>(() => _db.Database.ForUser("ana"));
    }

    [Fact]
    public async Task The_team_database_keeps_sessions_and_day_numbers_per_user()
    {
        var path = Path.Combine(Path.GetTempPath(), $"akml-v5-team-{Guid.NewGuid():N}.db");
        try
        {
            var team = new HistoryDatabase(path, perUser: true);
            await team.InitializeAsync();
            var ana = team.ForUser("ana");
            var ben = team.ForUser("ben");

            // The same tab key from two users is two sessions, each numbered from 1 for the day.
            await ana.InsertEntryAsync("SELECT 'a'", false, "s", "d", null, 1, 1, (int)ExecutionStatus.Success, null, null, null, sessionKey: "k");
            await ben.InsertEntryAsync("SELECT 'b'", false, "s", "d", null, 1, 1, (int)ExecutionStatus.Success, null, null, null, sessionKey: "k");

            await using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}");
            await conn.OpenAsync();
            await using var cmd = new Microsoft.Data.Sqlite.SqliteCommand("SELECT user_id, ordinal, name FROM query_sessions ORDER BY user_id", conn);
            await using var r = await cmd.ExecuteReaderAsync();
            var sessions = new List<(string User, int Ordinal, string Name)>();
            while (await r.ReadAsync()) sessions.Add((r.GetString(0), r.GetInt32(1), r.GetString(2)));
            Assert.Equal(new[] { ("ana", 1), ("ben", 1) }, sessions.Select(s => (s.User, s.Ordinal)));
            Assert.Equal(sessions[0].Name, sessions[1].Name);

            // A row without a user is refused in the Team database: only a user's view writes.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                team.InsertEntryAsync("SELECT 'x'", false, "s", "d", null, 1, 1, 0, null, null, null));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            foreach (var p in new[] { path, path + "-wal", path + "-shm" })
                try { if (File.Exists(p)) File.Delete(p); } catch { /* best effort */ }
        }
    }
}
