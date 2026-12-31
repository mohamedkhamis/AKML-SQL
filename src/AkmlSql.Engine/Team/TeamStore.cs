using System.Globalization;
using AkmlSql.Core.Team;
using Microsoft.Data.Sqlite;
using Serilog;

namespace AkmlSql.Engine.Team;

/// <summary>
/// Spec 048 (T020, research R3, data-model §1): <c>team.db</c>, the Team store's relational database. It follows
/// <c>HistoryDatabase</c>: WAL, <c>busy_timeout</c>, <c>foreign_keys</c>, a <c>metadata(schema_version)</c> row, a corrupt file set
/// aside and recreated, one connection per operation. Every table of data-model §1 is created by the first write; the stories
/// fill them. Nothing is created by reading: an engine that never used the library or Team mode has no <c>team.db</c>
/// (SC-010).
/// </summary>
public sealed class TeamStore
{
    public const int SchemaVersion = 1;

    /// <summary>The fixed id of the local owner (research R4). The account exists before it has credentials.</summary>
    public const string OwnerUserId = "owner";

    private readonly object _createLock = new();
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _connectionString;
    private volatile bool _created;

    public TeamStore(TeamStoreLocation location, Func<DateTimeOffset>? clock = null)
    {
        Location = location ?? throw new ArgumentNullException(nameof(location));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        // No pooling: a pooled connection keeps the file open, and a restore (or a test) must be able to move the folder.
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = location.TeamDbPath,
            Pooling = false,
            DefaultTimeout = 30,
        }.ToString();
    }

    public TeamStoreLocation Location { get; }

    public bool Exists => File.Exists(Location.TeamDbPath);

    public DateTimeOffset Now() => _clock();

    /// <summary>Opens a connection, creating the store first if this is its first use.</summary>
    public SqliteConnection Open()
    {
        EnsureCreated();
        return OpenRaw();
    }

    /// <summary>Opens a connection only when the store exists; never creates it.</summary>
    public SqliteConnection? OpenIfExists() => Exists ? OpenRaw() : null;

    /// <summary>Creates the folder, the schema and the seeds; idempotent and safe to call from several threads.</summary>
    public void EnsureCreated()
    {
        if (_created && Exists) return;
        lock (_createLock)
        {
            if (_created && Exists) return;
            TeamStoreLocator.EnsureRoot(Location);
            try
            {
                CreateSchema();
            }
            catch (SqliteException ex) when (IsCorruption(ex))
            {
                Log.Warning(ex, "TeamStore: {Path} is damaged; it is set aside and a fresh store created", Location.TeamDbPath);
                SetAside();
                CreateSchema();
            }
            _created = true;
        }
    }

    /// <summary>The <c>metadata</c> key a restore writes, with its time.</summary>
    public const string RestoredKey = "restored_utc";

    /// <summary>
    /// UI test 2026-12-29, AD-22: why the store has no row for a session. No row is ever deleted, so the session began in a store
    /// that this one replaced: by a restore when it says so, otherwise nobody knows (<c>unknown</c>).
    /// </summary>
    public static string MissingSessionReason(SqliteConnection conn)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM metadata WHERE key = $k";
        cmd.Parameters.AddWithValue("$k", RestoredKey);
        return cmd.ExecuteScalar() == null ? "unknown" : "restored";
    }

    /// <summary>ISO-8601 UTC text, the way every time is stored.</summary>
    public static string Iso(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    public static DateTimeOffset? ParseIso(object? value) =>
        value is string text && text.Length > 0
            ? DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
            : null;

    /// <summary>How often the store was opened (test seam, LE-1): each time costs 10 ms and more, so no request may do it per person.</summary>
    internal int Opens => Volatile.Read(ref _opens);

    private int _opens;

    private SqliteConnection OpenRaw()
    {
        Interlocked.Increment(ref _opens);
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        cmd.ExecuteNonQuery();
        return conn;
    }

    private void CreateSchema()
    {
        using var conn = OpenRaw();
        using (var check = conn.CreateCommand())
        {
            check.CommandText = "PRAGMA integrity_check(1);";
            var result = Convert.ToString(check.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                throw new SqliteException("Team store integrity check failed: " + result, 11);
        }

        Exec(conn, "PRAGMA journal_mode=WAL;");
        using var tx = conn.BeginTransaction();
        foreach (var statement in Schema) Exec(conn, statement, tx);
        Exec(conn, $"INSERT INTO metadata (key, value) VALUES ('schema_version', '{SchemaVersion}') " +
                   "ON CONFLICT(key) DO UPDATE SET value = excluded.value;", tx);
        Seed(conn, tx);
        tx.Commit();
    }

    private void Seed(SqliteConnection conn, SqliteTransaction tx)
    {
        var now = Iso(_clock());
        Exec(conn, "INSERT OR IGNORE INTO team_state (id, state, owner_user_id, store_epoch) VALUES (1, 'never', 'owner', 0);", tx);
        Exec(conn, "INSERT OR IGNORE INTO policy (id) VALUES (1);", tx);
        Exec(conn, "INSERT OR IGNORE INTO backup_status (id) VALUES (1);", tx);

        foreach (var role in BuiltInRoles.All)
        {
            var name = BuiltInRoles.NameOf(role);
            Exec(conn, "INSERT OR IGNORE INTO roles (id, name, name_key, is_built_in) VALUES ($id, $name, $key, 1);", tx,
                ("$id", role), ("$name", name), ("$key", name.ToUpperInvariant()));
            foreach (var permission in BuiltInRoles.PermissionsOf(role))
                Exec(conn, "INSERT OR IGNORE INTO role_permissions (role_id, permission) VALUES ($id, $p);", tx,
                    ("$id", role), ("$p", permission));
        }

        // Review R13: the owner gets the Administrator role with its account, once. The seed runs at every process start, and
        // an administrator may have taken the role away since (another active administrator remaining): that stays.
        using var owner = conn.CreateCommand();
        owner.Transaction = tx;
        owner.CommandText = "INSERT OR IGNORE INTO users (id, username, username_key, display_name, created_utc) " +
                            "VALUES ('owner', 'owner', 'OWNER', 'Owner', $now);";
        owner.Parameters.AddWithValue("$now", now);
        if (owner.ExecuteNonQuery() == 1)
            Exec(conn, "INSERT OR IGNORE INTO user_roles (user_id, role_id) VALUES ('owner', 'administrator');", tx);
    }

    private void SetAside()
    {
        var stamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var path = Location.TeamDbPath + suffix;
            if (File.Exists(path)) File.Move(path, $"{Location.TeamDbPath}.corrupt.{stamp}{suffix}");
        }
    }

    private static bool IsCorruption(SqliteException ex) =>
        ex.SqliteErrorCode is 11 or 26
        || ex.Message.Contains("malformed", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("not a database", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("corrupt", StringComparison.OrdinalIgnoreCase);

    internal static void Exec(SqliteConnection conn, string sql, SqliteTransaction? tx = null, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Schema v1 — every table of data-model §1. Additive changes bump <see cref="SchemaVersion"/>.</summary>
    private static readonly string[] Schema =
    {
        "CREATE TABLE IF NOT EXISTS metadata (key TEXT PRIMARY KEY, value TEXT NOT NULL);",

        """
        CREATE TABLE IF NOT EXISTS team_state (
            id            INTEGER PRIMARY KEY CHECK (id = 1),
            state         TEXT    NOT NULL DEFAULT 'never' CHECK (state IN ('never', 'on', 'off')),
            owner_user_id TEXT    NOT NULL DEFAULT 'owner',
            activated_utc TEXT    NULL,
            store_epoch   INTEGER NOT NULL DEFAULT 0
        );
        """,

        """
        CREATE TABLE IF NOT EXISTS policy (
            id                   INTEGER PRIMARY KEY CHECK (id = 1),
            password_min_length  INTEGER NOT NULL DEFAULT 12,
            lockout_threshold    INTEGER NOT NULL DEFAULT 5,
            lockout_minutes      INTEGER NOT NULL DEFAULT 15,
            idle_minutes         INTEGER NOT NULL DEFAULT 120,
            max_session_hours    INTEGER NOT NULL DEFAULT 12,
            audit_retention_days INTEGER NOT NULL DEFAULT 365,
            row_version          INTEGER NOT NULL DEFAULT 1
        );
        """,

        """
        CREATE TABLE IF NOT EXISTS users (
            id                   TEXT    PRIMARY KEY,
            username             TEXT    NOT NULL,
            username_key         TEXT    NOT NULL,
            display_name         TEXT    NOT NULL,
            email                TEXT    NULL,
            password_hash        TEXT    NULL,
            must_change_password INTEGER NOT NULL DEFAULT 0,
            status               TEXT    NOT NULL DEFAULT 'active' CHECK (status IN ('active', 'disabled', 'deleted')),
            failed_count         INTEGER NOT NULL DEFAULT 0,
            locked_until_utc     TEXT    NULL,
            created_utc          TEXT    NOT NULL,
            created_by           TEXT    NULL,
            last_sign_in_utc     TEXT    NULL,
            row_version          INTEGER NOT NULL DEFAULT 1
        );
        """,
        "CREATE UNIQUE INDEX IF NOT EXISTS UX_users_username_live ON users (username_key) WHERE status <> 'deleted';",

        """
        CREATE TABLE IF NOT EXISTS roles (
            id          TEXT    PRIMARY KEY,
            name        TEXT    NOT NULL,
            name_key    TEXT    NOT NULL,
            is_built_in INTEGER NOT NULL DEFAULT 0,
            row_version INTEGER NOT NULL DEFAULT 1
        );
        """,
        "CREATE UNIQUE INDEX IF NOT EXISTS UX_roles_name ON roles (name_key);",
        """
        CREATE TABLE IF NOT EXISTS role_permissions (
            role_id    TEXT NOT NULL REFERENCES roles (id) ON DELETE CASCADE,
            permission TEXT NOT NULL,
            PRIMARY KEY (role_id, permission)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS user_roles (
            user_id TEXT NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            role_id TEXT NOT NULL REFERENCES roles (id),
            PRIMARY KEY (user_id, role_id)
        );
        """,

        """
        CREATE TABLE IF NOT EXISTS sessions (
            id                   TEXT PRIMARY KEY,
            token_hash           TEXT NOT NULL UNIQUE,
            user_id              TEXT NOT NULL REFERENCES users (id),
            created_utc          TEXT NOT NULL,
            last_activity_utc    TEXT NOT NULL,
            idle_expires_utc     TEXT NOT NULL,
            absolute_expires_utc TEXT NOT NULL,
            source_address       TEXT NULL,
            browser_label        TEXT NULL,
            ended_utc            TEXT NULL,
            end_reason           TEXT NULL
        );
        """,
        "CREATE INDEX IF NOT EXISTS IX_sessions_user ON sessions (user_id, ended_utc);",

        """
        CREATE TABLE IF NOT EXISTS shared_connections (
            id                TEXT    PRIMARY KEY,
            name              TEXT    NOT NULL,
            name_key          TEXT    NOT NULL UNIQUE,
            kind              TEXT    NOT NULL CHECK (kind IN ('sqlserver', 'postgresql')),
            server            TEXT    NOT NULL,
            port              INTEGER NULL,
            default_database  TEXT    NOT NULL,
            allowed_databases TEXT    NOT NULL DEFAULT '[]',
            auth_mode         TEXT    NOT NULL CHECK (auth_mode IN ('sql', 'engineWindows')),
            login             TEXT    NULL,
            secret            BLOB    NULL,
            options           TEXT    NULL,
            row_version       INTEGER NOT NULL DEFAULT 1
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS connection_grants (
            connection_id  TEXT NOT NULL REFERENCES shared_connections (id) ON DELETE CASCADE,
            principal_type TEXT NOT NULL CHECK (principal_type IN ('role', 'user')),
            principal_id   TEXT NOT NULL,
            level          TEXT NOT NULL CHECK (level IN ('read', 'readWrite', 'full')),
            PRIMARY KEY (connection_id, principal_type, principal_id)
        );
        """,
        """
        CREATE TABLE IF NOT EXISTS personal_connections (
            id            TEXT    PRIMARY KEY,
            user_id       TEXT    NOT NULL REFERENCES users (id) ON DELETE CASCADE,
            name          TEXT    NOT NULL,
            kind          TEXT    NOT NULL CHECK (kind IN ('sqlserver', 'postgresql')),
            server        TEXT    NOT NULL,
            port          INTEGER NULL,
            database_name TEXT    NOT NULL,
            windows_auth  INTEGER NOT NULL DEFAULT 0,
            login         TEXT    NULL,
            secret        BLOB    NULL,
            options       TEXT    NULL,
            row_version   INTEGER NOT NULL DEFAULT 1
        );
        """,
        "CREATE INDEX IF NOT EXISTS IX_personal_connections_user ON personal_connections (user_id);",

        """
        CREATE TABLE IF NOT EXISTS folders (
            id            TEXT    PRIMARY KEY,
            parent_id     TEXT    NULL REFERENCES folders (id),
            kind          TEXT    NOT NULL CHECK (kind IN ('private', 'shared')),
            owner_user_id TEXT    NOT NULL,
            name          TEXT    NOT NULL,
            created_utc   TEXT    NOT NULL,
            deleted_utc   TEXT    NULL,
            row_version   INTEGER NOT NULL DEFAULT 1
        );
        """,
        "CREATE INDEX IF NOT EXISTS IX_folders_parent ON folders (parent_id);",
        "CREATE INDEX IF NOT EXISTS IX_folders_owner ON folders (owner_user_id, kind);",
        """
        CREATE TABLE IF NOT EXISTS folder_grants (
            folder_id      TEXT NOT NULL REFERENCES folders (id) ON DELETE CASCADE,
            principal_type TEXT NOT NULL CHECK (principal_type IN ('role', 'user')),
            principal_id   TEXT NOT NULL,
            access         TEXT NOT NULL CHECK (access IN ('view', 'edit')),
            PRIMARY KEY (folder_id, principal_type, principal_id)
        );
        """,

        """
        CREATE TABLE IF NOT EXISTS queries (
            id             TEXT    PRIMARY KEY,
            folder_id      TEXT    NOT NULL REFERENCES folders (id),
            name           TEXT    NOT NULL,
            description    TEXT    NULL,
            sql_text       TEXT    NOT NULL,
            kind           TEXT    NOT NULL DEFAULT 'sqlserver',
            connection_ref TEXT    NULL,
            database_name  TEXT    NULL,
            version        INTEGER NOT NULL DEFAULT 1,
            created_utc    TEXT    NOT NULL,
            created_by     TEXT    NULL,
            modified_utc   TEXT    NOT NULL,
            modified_by    TEXT    NULL,
            deleted_utc    TEXT    NULL
        );
        """,
        "CREATE INDEX IF NOT EXISTS IX_queries_folder ON queries (folder_id);",
        """
        CREATE TABLE IF NOT EXISTS query_versions (
            query_id  TEXT    NOT NULL REFERENCES queries (id) ON DELETE CASCADE,
            version   INTEGER NOT NULL,
            name      TEXT    NOT NULL,
            sql_text  TEXT    NOT NULL,
            saved_utc TEXT    NOT NULL,
            saved_by  TEXT    NULL,
            PRIMARY KEY (query_id, version)
        );
        """,
        "CREATE VIRTUAL TABLE IF NOT EXISTS queries_fts USING fts5(name, description, sql_text, content='queries', content_rowid='rowid');",
        """
        CREATE TRIGGER IF NOT EXISTS queries_ai AFTER INSERT ON queries BEGIN
            INSERT INTO queries_fts (rowid, name, description, sql_text) VALUES (new.rowid, new.name, new.description, new.sql_text);
        END;
        """,
        """
        CREATE TRIGGER IF NOT EXISTS queries_ad AFTER DELETE ON queries BEGIN
            INSERT INTO queries_fts (queries_fts, rowid, name, description, sql_text)
            VALUES ('delete', old.rowid, old.name, old.description, old.sql_text);
        END;
        """,
        """
        CREATE TRIGGER IF NOT EXISTS queries_au AFTER UPDATE OF name, description, sql_text ON queries BEGIN
            INSERT INTO queries_fts (queries_fts, rowid, name, description, sql_text)
            VALUES ('delete', old.rowid, old.name, old.description, old.sql_text);
            INSERT INTO queries_fts (rowid, name, description, sql_text) VALUES (new.rowid, new.name, new.description, new.sql_text);
        END;
        """,

        """
        CREATE TABLE IF NOT EXISTS preferences (
            user_id     TEXT NOT NULL,
            key         TEXT NOT NULL,
            json        TEXT NOT NULL,
            updated_utc TEXT NOT NULL,
            PRIMARY KEY (user_id, key)
        );
        """,

        """
        CREATE TABLE IF NOT EXISTS backup_status (
            id                 INTEGER PRIMARY KEY CHECK (id = 1),
            folder             TEXT    NULL,
            last_success_utc   TEXT    NULL,
            last_scheduled_utc TEXT    NULL,
            last_failure_utc   TEXT    NULL,
            last_error         TEXT    NULL,
            next_due_utc       TEXT    NULL,
            row_version        INTEGER NOT NULL DEFAULT 1
        );
        """,
    };
}
