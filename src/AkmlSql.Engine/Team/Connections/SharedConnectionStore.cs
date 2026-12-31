using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Secrets;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Connections;

/// <summary>The connection options a definition carries (data-model §1.6, the <c>options</c> JSON).</summary>
public sealed record ConnectionOptions(bool Encrypt = true, bool TrustServerCertificate = false, string? SslMode = null, string? RootCertificatePath = null)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static ConnectionOptions Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new ConnectionOptions();
        try { return JsonSerializer.Deserialize<ConnectionOptions>(json, Json) ?? new ConnectionOptions(); }
        catch (JsonException) { return new ConnectionOptions(); }
    }

    internal static string? ValidatePostgreSql(string? json)
    {
        try
        {
            var options = string.IsNullOrWhiteSpace(json) ? new ConnectionOptions() : JsonSerializer.Deserialize<ConnectionOptions>(json, Json);
            if (options == null) return "Invalid PostgreSQL connection options.";
            AkmlSql.Core.Connections.PgConnectionString.DriverSslMode(options.SslMode);
            if (!string.IsNullOrWhiteSpace(options.RootCertificatePath) && !AkmlSql.Engine.PostgreSql.PgTargetGuard.IsLocalCanonicalPath(options.RootCertificatePath))
                return AkmlSql.Engine.PostgreSql.PgTargetGuard.TeamCertificatePathRefused;
            return null;
        }
        catch (JsonException) { return "Invalid PostgreSQL connection options."; }
        catch (ArgumentException ex) { return ex.Message; }
    }

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

/// <summary>One shared connection as stored, without its password (it stays in the vault, <see cref="SharedConnectionStore.Password"/>).</summary>
public sealed record SharedConnectionRecord(
    string Id, string Name, string Kind, string Server, int? Port, string DefaultDatabase, IReadOnlyList<string> AllowedDatabases,
    string AuthMode, string? Login, bool HasPassword, ConnectionOptions Options, long RowVersion)
{
    internal StringComparer DatabaseComparer => ComparerFor(Kind);
    internal static StringComparer ComparerFor(string kind) => kind == ConnectionKinds.PostgreSql ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    public bool UsesEngineWindowsAccount => AuthMode == SharedConnectionAuthModes.EngineWindows;

    public SharedConnectionDto ToDto() => new()
    {
        Id = Id, Name = Name, Kind = Kind, Server = Server, Port = Port, DefaultDatabase = DefaultDatabase,
        AllowedDatabases = AllowedDatabases.ToArray(), AuthMode = AuthMode, Login = Login, HasPassword = HasPassword,
        Options = Options.ToJson(), RowVersion = (int)RowVersion,
        OnEngineComputer = Kind == ConnectionKinds.SqlServer && TeamConnectionStrings.OnEngineComputer(Server),
    };
}

/// <summary>The outcome of a change to a shared connection or its grants.</summary>
public sealed record ConnectionResult(bool Ok, IReadOnlyList<string> Problems, bool Conflict, SharedConnectionRecord? Connection)
{
    public static ConnectionResult Success(SharedConnectionRecord? c) => new(true, Array.Empty<string>(), false, c);

    public static ConnectionResult Refused(params string[] problems) => new(false, problems, false, null);

    public static ConnectionResult ConflictResult(string text = ConnectionTexts.Conflict) => new(false, new[] { text }, true, null);

    public string? Message => Problems.Count > 0 ? Problems[0] : null;
}

/// <summary>Spec 048 (US5): the words connection changes and connects are refused with.</summary>
public static class ConnectionTexts
{
    public const string NameRule = "A connection name has 1 to 100 characters.";
    public const string NameTaken = "A connection with this name already exists.";
    public const string ServerRequired = "Enter the server.";
    public const string DatabaseRequired = "Enter the default database.";
    public const string DefaultNotAllowed = "The default database must be one of the allowed databases.";
    public const string PortRule = "The port is a number from 1 to 65535.";
    public const string LoginRequired = "Enter the SQL login.";
    public const string PasswordRequired = "Enter the password.";
    public const string PasswordForChangedEndpoint = "Enter the password again: the server, port, login or encryption settings changed.";
    public const string EngineWindowsSqlServerOnly = "Only a SQL Server connection can sign in with the AKML server's Windows account.";
    public const string UnknownKind = "Choose SQL Server or PostgreSQL.";
    public const string NotFound = "The connection was not found.";
    public const string Conflict = "Someone else changed this connection. Reload it and try again.";

    /// <summary>UI test 2026-12-29, AD-8: the list of who can use a connection is saved whole, from the list that was read.</summary>
    public const string GrantsConflict =
        "Who can use this connection was changed after you opened this list, so nothing was saved. " +
        "Load the current list, then make your change again.";
    public const string NotGranted = "This shared connection is not available to you.";
    public const string NeedsPersonal = "You don't have permission to add your own connections. Ask an administrator.";

    /// <summary>FR-032.</summary>
    public const string WindowsFromAnotherComputer =
        "Windows authentication from another computer is available only through a connection your administrator shares.";

    /// <summary>Code review of PR #262: an Entra mode that signs in with an ambient identity, for a signed-in Team user.</summary>
    public const string EntraAmbientRefused =
        "This Microsoft Entra sign-in uses the AKML server's own identity, not yours, so it is not available here. " +
        "Use Windows authentication, a SQL login, or a connection your administrator shares.";

    public static string DatabaseNotAllowed(string name, string database, IEnumerable<string> allowed) =>
        $"{name} is limited to {string.Join(", ", allowed)}; {database} is not one of them.";

    public static string Revoked(string name) => $"Your access to {name} was removed.";

    /// <summary>Code review of PR #262: the definition the session was opened with changed (server, login, authentication,
    /// TLS options or password); it is reconnected with the new one by connecting again.</summary>
    public static string Changed(string name) => $"An administrator changed {name}. Connect again to use it.";

    /// <summary>UI test 2026-12-29, AD-17: what a run stopped by a change of the level says; the connection stays usable.</summary>
    public static string AccessChanged(string name) => $"Your access to {name} changed while it ran.";
}

/// <summary>
/// Spec 048 (T121, data-model §1.6, research R13): the administrator's shared connections and their grants. A password is kept
/// only in the vault (AES-GCM under the team master key, AAD <c>shared_connections:{id}:password</c>): the table holds the
/// sealed blob, no DTO carries it (only <c>HasPassword</c>), and an edit without a new password keeps the stored one.
/// </summary>
public sealed class SharedConnectionStore
{
    private readonly TeamStore _store;
    private readonly TeamSecretVault _vault;

    public SharedConnectionStore(TeamStore store, TeamSecretVault vault)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    }

    public const int MaxNameLength = 100;

    internal static string Aad(string id) => $"shared_connections:{id}:password";

    public IReadOnlyList<SharedConnectionRecord> List()
    {
        using var conn = _store.Open();
        return Read(conn, null, null).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // Code review of PR #262: one Execute on a shared session read the same row three or four times (the statement guard's
    // database list and name, the audit, the database check), each with its own SQLite open. Records are kept in memory until
    // this store changes one (Create, Update, Delete, SetGrants) or the store changes outside the engine (Invalidate). An id
    // that names no connection is not kept: a browser can send any id. A change that runs while a read is under way wins
    // (GenerationCache).
    private readonly GenerationCache<SharedConnectionRecord?> _records = new();

    public SharedConnectionRecord? Get(string id)
    {
        // Review of R31 (2026-12-03): Read lists every row for a null id, so without this "no id" was the first connection.
        if (string.IsNullOrEmpty(id)) return null;
        return _records.GetOrLoad(id, ReadRecord, keep: record => record != null);
    }

    private SharedConnectionRecord? ReadRecord(string id)
    {
        using var conn = _store.Open();
        return Read(conn, null, id).FirstOrDefault();
    }

    /// <summary>The next <see cref="Get"/> of every connection reads the store.</summary>
    public void Invalidate() => _records.InvalidateAll();

    /// <summary>The stored password, for the engine to open the connection; never for a reply.</summary>
    internal string? Password(string id, long? version = null)
    {
        using var conn = _store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT secret FROM shared_connections WHERE id = $id AND ($version IS NULL OR row_version = $version)";
        cmd.Parameters.AddWithValue("$version", (object?)version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is byte[] blob && blob.Length > 0 ? _vault.UnprotectString(blob, Aad(id)) : null;
    }

    public ConnectionResult Create(SharedConnectionDto dto, string? password)
    {
        var id = Guid.NewGuid().ToString("N");
        if (Validate(dto, password, isNew: true) is { } problem) return ConnectionResult.Refused(problem);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        if (NameTaken(conn, tx, dto.Name, null)) return ConnectionResult.Refused(ConnectionTexts.NameTaken);
        TeamStore.Exec(conn,
            "INSERT INTO shared_connections (id, name, name_key, kind, server, port, default_database, allowed_databases, auth_mode, login, secret, options) " +
            "VALUES ($id, $n, $k, $kind, $s, $p, $db, $allowed, $auth, $login, $secret, $options)", tx, Values(id, dto, Seal(id, dto, password)));
        tx.Commit();
        Invalidate();
        return ConnectionResult.Success(Get(id));
    }

    /// <summary>Changes a definition from its row version. A blank password keeps the stored one only for the same endpoint.</summary>
    public ConnectionResult Update(SharedConnectionDto dto, string? newPassword)
    {
        if (string.IsNullOrEmpty(dto.Id)) return ConnectionResult.Refused(ConnectionTexts.NotFound);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        var current = Read(conn, tx, dto.Id).FirstOrDefault();
        if (current == null) return ConnectionResult.Refused(ConnectionTexts.NotFound);
        if (current.RowVersion != dto.RowVersion) return ConnectionResult.ConflictResult();
        var keepsPassword = string.IsNullOrEmpty(newPassword);
        if (keepsPassword && current.HasPassword && dto.AuthMode == SharedConnectionAuthModes.Sql && !SameEndpoint(current, dto))
            return ConnectionResult.Refused(ConnectionTexts.PasswordForChangedEndpoint);
        if (Validate(dto, keepsPassword && current.HasPassword ? "(kept)" : newPassword, isNew: false) is { } problem) return ConnectionResult.Refused(problem);
        if (NameTaken(conn, tx, dto.Name, dto.Id)) return ConnectionResult.Refused(ConnectionTexts.NameTaken);
        var values = Values(dto.Id, dto, keepsPassword ? null : Seal(dto.Id, dto, newPassword)).ToList();
        values.Add(("$rv", (long)dto.RowVersion));
        var engineAccount = dto.AuthMode == SharedConnectionAuthModes.EngineWindows;
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText =
                "UPDATE shared_connections SET name = $n, name_key = $k, kind = $kind, server = $s, port = $p, default_database = $db, " +
                "allowed_databases = $allowed, auth_mode = $auth, login = $login, options = $options, " +
                (engineAccount ? "secret = NULL, " : keepsPassword ? string.Empty : "secret = $secret, ") +
                "row_version = row_version + 1 WHERE id = $id AND row_version = $rv";
            foreach (var (name, value) in values) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
            if (cmd.ExecuteNonQuery() == 0) return ConnectionResult.ConflictResult();
        }
        tx.Commit();
        Invalidate();
        // Code review of PR #262: a connection that stops signing in as the engine's account takes its strings with it.
        if (current.UsesEngineWindowsAccount && !engineAccount) EngineAccountConnections.Forget(dto.Id);
        return ConnectionResult.Success(Get(dto.Id));
    }

    /// <summary>
    /// Whether the form still names what the stored password was given for: the same kind, server, port and login, and the same
    /// encryption and certificate checks (code review of PR #262: an edit that turned TrustServerCertificate on, Encrypt off or
    /// PostgreSQL's SSL mode down kept the password, and the next Test or connect sent it to a server nobody verified). The name
    /// and the databases may differ — they do not decide who receives the password.
    /// </summary>
    internal static bool SameEndpoint(SharedConnectionRecord stored, SharedConnectionDto form) =>
        string.Equals(stored.Kind, form.Kind, StringComparison.Ordinal)
        && string.Equals(stored.Server.Trim(), (form.Server ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
        && stored.Port == form.Port
        && string.Equals((stored.Login ?? string.Empty).Trim(), (form.Login ?? string.Empty).Trim(), StringComparison.Ordinal)
        && stored.Options == ConnectionOptions.Parse(form.Options);

    public ConnectionResult Delete(string id)
    {
        if (string.IsNullOrEmpty(id)) return ConnectionResult.Refused(ConnectionTexts.NotFound);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        if (!Read(conn, tx, id).Any()) return ConnectionResult.Refused(ConnectionTexts.NotFound);
        TeamStore.Exec(conn, "DELETE FROM connection_grants WHERE connection_id = $id", tx, ("$id", id));
        TeamStore.Exec(conn, "DELETE FROM shared_connections WHERE id = $id", tx, ("$id", id));
        tx.Commit();
        Invalidate();
        EngineAccountConnections.Forget(id);
        return ConnectionResult.Success(null);
    }

    // ── grants ───────────────────────────────────────────────────────────────────────────────────────────

    public IReadOnlyList<ConnectionGrantDto> Grants(string connectionId)
    {
        using var conn = _store.Open();
        return ReadGrants(conn, null, connectionId);
    }

    /// <summary>Replaces a connection's grants. Unknown principals and levels are refused, and so is a change made from another
    /// list than the stored one, when <paramref name="opened"/> names it (<see cref="GrantList"/>).</summary>
    public ConnectionResult SetGrants(string connectionId, IEnumerable<ConnectionGrantDto> grants, string? opened = null)
    {
        var list = (grants ?? Array.Empty<ConnectionGrantDto>()).ToList();
        foreach (var g in list)
        {
            if (g.PrincipalType is not (PrincipalTypes.Role or PrincipalTypes.User)) return ConnectionResult.Refused("Grant to a role or a user.");
            if (!GrantLevels.IsKnown(g.Level)) return ConnectionResult.Refused("Choose read only, read and change data, or full access.");
        }
        list = list.GroupBy(g => (g.PrincipalType, g.PrincipalId)).Select(x => x.Last()).ToList();
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        if (!Read(conn, tx, connectionId).Any()) return ConnectionResult.Refused(ConnectionTexts.NotFound);
        if (GrantList.ChangedSince(opened, GrantList.Version(ReadGrants(conn, tx, connectionId)), GrantList.Version(list)))
            return ConnectionResult.ConflictResult(ConnectionTexts.GrantsConflict);
        foreach (var g in list)
        {
            var table = g.PrincipalType == PrincipalTypes.Role ? "roles" : "users";
            if (Scalar(conn, tx, $"SELECT COUNT(*) FROM {table} WHERE id = $id", ("$id", g.PrincipalId)) == 0)
                return ConnectionResult.Refused(g.PrincipalType == PrincipalTypes.Role ? "The role was not found." : "The user was not found.");
        }
        TeamStore.Exec(conn, "DELETE FROM connection_grants WHERE connection_id = $c", tx, ("$c", connectionId));
        foreach (var g in list)
            TeamStore.Exec(conn, "INSERT INTO connection_grants (connection_id, principal_type, principal_id, level) VALUES ($c, $t, $p, $l)", tx,
                ("$c", connectionId), ("$t", g.PrincipalType), ("$p", g.PrincipalId), ("$l", g.Level));
        tx.Commit();
        Invalidate();
        return ConnectionResult.Success(Get(connectionId));
    }

    /// <summary>A user's level on each shared connection they hold a grant on: the most generous of their own and their roles'.</summary>
    public IReadOnlyDictionary<string, string> LevelsFor(string userId)
    {
        using var conn = _store.Open();
        return LevelsFor(conn, null, userId);
    }

    /// <summary>The same for several users, read in one opening of the store (UI test 2026-12-29, LE-1).</summary>
    internal Dictionary<string, IReadOnlyDictionary<string, string>> LevelsFor(IEnumerable<string> userIds)
    {
        using var conn = _store.Open();
        return userIds.Distinct(StringComparer.Ordinal).ToDictionary(id => id, id => LevelsFor(conn, null, id), StringComparer.Ordinal);
    }

    internal static IReadOnlyDictionary<string, string> LevelsFor(SqliteConnection conn, SqliteTransaction? tx, string userId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT g.connection_id, g.level FROM connection_grants g WHERE (g.principal_type = 'user' AND g.principal_id = $u) " +
            "OR (g.principal_type = 'role' AND g.principal_id IN (SELECT role_id FROM user_roles WHERE user_id = $u))";
        cmd.Parameters.AddWithValue("$u", userId);
        var levels = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (!levels.TryGetValue(reader.GetString(0), out var list)) levels[reader.GetString(0)] = list = new List<string>();
            list.Add(reader.GetString(1));
        }
        return levels.ToDictionary(kv => kv.Key, kv => GrantLevels.MostGenerous(kv.Value)!, StringComparer.Ordinal);
    }

    /// <summary>The accounts that are not deleted and hold a grant on the connection, their own or a role's: everyone for whom
    /// <see cref="LevelsFor(string)"/> has it, in one query (UI test 2026-12-29, LE-1: asked account by account it took 13 s with 330).</summary>
    public IReadOnlyList<string> HoldersOf(string connectionId)
    {
        using var conn = _store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT u.id FROM users u WHERE u.status <> 'deleted' AND EXISTS (SELECT 1 FROM connection_grants g WHERE g.connection_id = $c AND (" +
            "(g.principal_type = 'user' AND g.principal_id = u.id) " +
            "OR (g.principal_type = 'role' AND g.principal_id IN (SELECT role_id FROM user_roles WHERE user_id = u.id))))";
        cmd.Parameters.AddWithValue("$c", connectionId);
        var users = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) users.Add(reader.GetString(0));
        return users;
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────────────

    private string? Validate(SharedConnectionDto dto, string? password, bool isNew)
    {
        var name = dto.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaxNameLength) return ConnectionTexts.NameRule;
        if (dto.Kind is not (ConnectionKinds.SqlServer or ConnectionKinds.PostgreSql)) return ConnectionTexts.UnknownKind;
        if (dto.Kind == ConnectionKinds.PostgreSql && ConnectionOptions.ValidatePostgreSql(dto.Options) is { } tlsProblem) return tlsProblem;
        if (string.IsNullOrWhiteSpace(dto.Server)) return ConnectionTexts.ServerRequired;
        if (dto.Port is { } port && (port < 1 || port > 65535)) return ConnectionTexts.PortRule;
        if (string.IsNullOrWhiteSpace(dto.DefaultDatabase)) return ConnectionTexts.DatabaseRequired;
        if (dto.AllowedDatabases is { Length: > 0 } allowed
            && !allowed.Any(d => SharedConnectionRecord.ComparerFor(dto.Kind).Equals(d?.Trim(), dto.DefaultDatabase.Trim())))
            return ConnectionTexts.DefaultNotAllowed;
        if (dto.AuthMode == SharedConnectionAuthModes.EngineWindows)
        {
            if (dto.Kind != ConnectionKinds.SqlServer) return ConnectionTexts.EngineWindowsSqlServerOnly;
            return null;
        }
        if (dto.AuthMode != SharedConnectionAuthModes.Sql) return "Choose a SQL login or the AKML server's Windows account.";
        if (string.IsNullOrWhiteSpace(dto.Login)) return ConnectionTexts.LoginRequired;
        if (isNew && string.IsNullOrEmpty(password)) return ConnectionTexts.PasswordRequired;
        if (!isNew && string.IsNullOrEmpty(password)) return ConnectionTexts.PasswordRequired;
        return null;
    }

    private byte[]? Seal(string id, SharedConnectionDto dto, string? password) =>
        dto.AuthMode == SharedConnectionAuthModes.EngineWindows || string.IsNullOrEmpty(password) ? null : _vault.ProtectString(password!, Aad(id));

    private static (string Name, object? Value)[] Values(string id, SharedConnectionDto dto, byte[]? secret) => new (string, object?)[]
    {
        ("$id", id), ("$n", dto.Name.Trim()), ("$k", Key(dto.Name)), ("$kind", dto.Kind), ("$s", dto.Server.Trim()), ("$p", dto.Port),
        ("$db", dto.DefaultDatabase.Trim()),
        ("$allowed", JsonSerializer.Serialize((dto.AllowedDatabases ?? Array.Empty<string>()).Select(d => d.Trim()).Where(d => d.Length > 0)
            .Distinct(SharedConnectionRecord.ComparerFor(dto.Kind)).ToArray())),
        ("$auth", dto.AuthMode), ("$login", dto.AuthMode == SharedConnectionAuthModes.EngineWindows ? null : dto.Login?.Trim()),
        ("$secret", secret), ("$options", ConnectionOptions.Parse(dto.Options).ToJson()),
    };

    private static string Key(string? name) => (name ?? string.Empty).Trim().ToUpperInvariant();

    private static bool NameTaken(SqliteConnection conn, SqliteTransaction tx, string name, string? exceptId) =>
        Scalar(conn, tx, "SELECT COUNT(*) FROM shared_connections WHERE name_key = $k AND ($id IS NULL OR id <> $id)",
            ("$k", Key(name)), ("$id", exceptId)) > 0;

    private static long Scalar(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static List<SharedConnectionRecord> Read(SqliteConnection conn, SqliteTransaction? tx, string? id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT id, name, kind, server, port, default_database, allowed_databases, auth_mode, login, secret IS NOT NULL, options, row_version " +
            "FROM shared_connections" + (id == null ? string.Empty : " WHERE id = $id");
        if (id != null) cmd.Parameters.AddWithValue("$id", id);
        var list = new List<SharedConnectionRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            string[] allowed;
            try { allowed = JsonSerializer.Deserialize<string[]>(r.GetString(6)) ?? Array.Empty<string>(); }
            catch (JsonException) { allowed = Array.Empty<string>(); }
            list.Add(new SharedConnectionRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.IsDBNull(4) ? null : r.GetInt32(4), r.GetString(5), allowed, r.GetString(7), r.IsDBNull(8) ? null : r.GetString(8),
                r.GetInt64(9) != 0, ConnectionOptions.Parse(r.IsDBNull(10) ? null : r.GetString(10)), r.GetInt64(11)));
        }
        return list;
    }

    private static List<ConnectionGrantDto> ReadGrants(SqliteConnection conn, SqliteTransaction? tx, string connectionId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT principal_type, principal_id, level FROM connection_grants WHERE connection_id = $c ORDER BY principal_type, principal_id";
        cmd.Parameters.AddWithValue("$c", connectionId);
        var list = new List<ConnectionGrantDto>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new ConnectionGrantDto { PrincipalType = r.GetString(0), PrincipalId = r.GetString(1), Level = r.GetString(2) });
        return list;
    }
}
