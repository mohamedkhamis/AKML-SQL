using Xunit;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T017, research R2/R3, data-model §1): where the Team store lives, what its first write creates, and that reading
/// the state of a store that does not exist creates nothing.
/// </summary>
public sealed class TeamStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("akml-team-store-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private TeamStore NewStore() => new(TeamStoreLocator.Resolve(Path.Combine(_dir, "engine-config.json")));

    [Fact]
    public void A_config_path_puts_the_store_beside_it()
    {
        var config = Path.Combine(_dir, "engine-config.json");
        var location = TeamStoreLocator.Resolve(config);

        Assert.Equal(Path.Combine(_dir, "team"), location.Root);
        Assert.Equal(Path.Combine(_dir, "team", "team.db"), location.TeamDbPath);
        Assert.False(location.IsServiceDefault);
    }

    [Fact]
    public void No_config_path_puts_the_store_under_the_app_data_folder()
    {
        var location = TeamStoreLocator.Resolve(null);

        Assert.Equal(Path.Combine(AkmlSql.Core.Constants.AppDataPath, "team"), location.Root);
        Assert.False(location.IsServiceDefault);
    }

    [Fact]
    public void The_service_config_is_recognised_whatever_its_spelling()
    {
        var spelled = TeamStoreLocator.DefaultServiceConfigPath.ToUpperInvariant();

        Assert.True(TeamStoreLocator.Resolve(spelled).IsServiceDefault);
    }

    [Fact]
    public void Reading_the_state_of_a_missing_store_creates_nothing()
    {
        var store = NewStore();
        using var mode = new TeamModeService(store);

        Assert.Equal("never", mode.State);
        Assert.False(store.Exists);
        Assert.Null(store.OpenIfExists());
        Assert.False(Directory.Exists(store.Location.Root));
    }

    [Fact]
    public void The_first_write_creates_every_table_trigger_and_pragma()
    {
        var store = NewStore();
        store.EnsureCreated();

        using var conn = store.Open();
        var names = Names(conn, "SELECT name FROM sqlite_master WHERE type IN ('table','index','trigger')");
        foreach (var table in new[]
                 {
                     "metadata", "team_state", "policy", "users", "roles", "role_permissions", "user_roles", "sessions",
                     "shared_connections", "connection_grants", "personal_connections", "folders", "folder_grants", "queries",
                     "query_versions", "queries_fts", "preferences", "backup_status",
                 })
        {
            Assert.Contains(table, names);
        }
        Assert.Contains("queries_ai", names);
        Assert.Contains("queries_ad", names);
        Assert.Contains("queries_au", names);
        Assert.Equal("wal", Scalar(conn, "PRAGMA journal_mode"));
        Assert.Equal("1", Scalar(conn, "PRAGMA foreign_keys"));
        Assert.Equal(TeamStore.SchemaVersion.ToString(), Scalar(conn, "SELECT value FROM metadata WHERE key='schema_version'"));
    }

    [Fact]
    public void The_seeds_are_the_data_model_defaults()
    {
        var store = NewStore();
        store.EnsureCreated();
        using var conn = store.Open();

        Assert.Equal("never|owner|0", Scalar(conn, "SELECT state || '|' || owner_user_id || '|' || store_epoch FROM team_state"));
        Assert.Equal("12|5|15|120|12|365",
            Scalar(conn, "SELECT password_min_length||'|'||lockout_threshold||'|'||lockout_minutes||'|'||idle_minutes||'|'||max_session_hours||'|'||audit_retention_days FROM policy"));

        foreach (var role in BuiltInRoles.All)
        {
            var permissions = Names(conn, $"SELECT permission FROM role_permissions WHERE role_id = '{role}'");
            Assert.Equal(BuiltInRoles.PermissionsOf(role).OrderBy(p => p), permissions.OrderBy(p => p));
            Assert.Equal("1", Scalar(conn, $"SELECT is_built_in FROM roles WHERE id = '{role}'"));
        }

        Assert.Equal("active", Scalar(conn, "SELECT status FROM users WHERE id = 'owner'"));
        Assert.Equal("", Scalar(conn, "SELECT COALESCE(password_hash, '') FROM users WHERE id = 'owner'"));
        Assert.Equal("administrator", Scalar(conn, "SELECT role_id FROM user_roles WHERE user_id = 'owner'"));
        Assert.Equal("1", Scalar(conn, "SELECT COUNT(*) FROM backup_status"));
    }

    [Fact]
    public void Creating_twice_changes_nothing()
    {
        var store = NewStore();
        store.EnsureCreated();
        new TeamStore(store.Location).EnsureCreated();

        using var conn = store.Open();
        Assert.Equal("3", Scalar(conn, "SELECT COUNT(*) FROM roles"));
        Assert.Equal("1", Scalar(conn, "SELECT COUNT(*) FROM users"));
        Assert.Equal("1", Scalar(conn, "SELECT COUNT(*) FROM team_state"));
        Assert.Equal("15", Scalar(conn, "SELECT COUNT(*) FROM role_permissions WHERE role_id = 'administrator'"));
    }

    /// <summary>
    /// Review R13: the owner's Administrator role is seeded with the owner's account, once. An administrator who removed it
    /// later does not see it come back when the engine (or the support tool) opens the store again.
    /// </summary>
    [Fact]
    public void A_removed_owner_administrator_role_is_not_seeded_again()
    {
        var store = NewStore();
        store.EnsureCreated();
        using (var conn = store.Open())
        {
            Exec(conn, "INSERT INTO users (id, username, username_key, display_name, created_utc) VALUES ('u2', 'ada', 'ADA', 'Ada', '2026-12-03T00:00:00Z')");
            Exec(conn, "INSERT INTO user_roles (user_id, role_id) VALUES ('u2', 'administrator')");
            Exec(conn, "DELETE FROM user_roles WHERE user_id = 'owner'");
            Exec(conn, "INSERT INTO user_roles (user_id, role_id) VALUES ('owner', 'analyst')");
        }

        new TeamStore(store.Location).EnsureCreated();

        using var after = store.Open();
        Assert.Equal("analyst", Scalar(after, "SELECT group_concat(role_id) FROM user_roles WHERE user_id = 'owner'"));
    }

    [Fact]
    public void Saved_queries_are_found_through_full_text_search()
    {
        var store = NewStore();
        store.EnsureCreated();
        using var conn = store.Open();
        Exec(conn, "INSERT INTO folders (id, kind, owner_user_id, name, created_utc) VALUES ('f1', 'private', 'owner', 'My queries', '2026-11-25T00:00:00Z')");
        Exec(conn, "INSERT INTO queries (id, folder_id, name, description, sql_text, created_utc, modified_utc) " +
                   "VALUES ('q1', 'f1', 'Monthly sales', 'by region', 'SELECT * FROM dbo.Orders', '2026-11-25T00:00:00Z', '2026-11-25T00:00:00Z')");

        Assert.Equal("q1", Scalar(conn, "SELECT q.id FROM queries_fts JOIN queries q ON q.rowid = queries_fts.rowid WHERE queries_fts MATCH 'Orders'"));

        Exec(conn, "UPDATE queries SET sql_text = 'SELECT * FROM dbo.Invoices' WHERE id = 'q1'");
        Assert.Equal("0", Scalar(conn, "SELECT COUNT(*) FROM queries_fts WHERE queries_fts MATCH 'Orders'"));
        Assert.Equal("1", Scalar(conn, "SELECT COUNT(*) FROM queries_fts WHERE queries_fts MATCH 'Invoices'"));
    }

    [Fact]
    public void A_corrupt_file_is_set_aside_and_a_fresh_store_created()
    {
        var store = NewStore();
        Directory.CreateDirectory(store.Location.Root);
        File.WriteAllText(store.Location.TeamDbPath, "this is not a database file, it is plain text that is long enough");

        store.EnsureCreated();

        Assert.Single(Directory.GetFiles(store.Location.Root, "team.db.corrupt.*"));
        using var conn = store.Open();
        Assert.Equal("never", Scalar(conn, "SELECT state FROM team_state"));
    }

    private static string Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static List<string> Names(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        using var reader = cmd.ExecuteReader();
        var list = new List<string>();
        while (reader.Read()) list.Add(reader.GetString(0));
        return list;
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
