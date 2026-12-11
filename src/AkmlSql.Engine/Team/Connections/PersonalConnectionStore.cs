using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team.Secrets;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Connections;

/// <summary>One personal connection as stored, without its password.</summary>
public sealed record PersonalConnectionRecord(
    string Id, string UserId, string Name, string Kind, string Server, int? Port, string Database, bool WindowsAuth, string? Login,
    bool HasRememberedPassword, ConnectionOptions Options, long RowVersion)
{
    public PersonalConnectionDto ToDto() => new()
    {
        Id = Id, Name = Name, Kind = Kind, Server = Server, Port = Port, Database = Database, WindowsAuth = WindowsAuth, Login = Login,
        HasRememberedPassword = HasRememberedPassword, Options = Options.ToJson(), RowVersion = (int)RowVersion,
    };
}

/// <summary>The outcome of a change to a personal connection.</summary>
public sealed record PersonalResult(bool Ok, IReadOnlyList<string> Problems, PersonalConnectionRecord? Connection)
{
    public static PersonalResult Success(PersonalConnectionRecord? c) => new(true, Array.Empty<string>(), c);

    public static PersonalResult Refused(params string[] problems) => new(false, problems, null);

    public string? Message => Problems.Count > 0 ? Problems[0] : null;
}

/// <summary>
/// Spec 048 (T121, data-model §1.7, research R14, FR-031): an account's own connections. They follow the account to any browser
/// and only their owner sees or uses them: every read and change is by owner and id, so another user's id is simply not there.
/// A password is kept only when the owner chose to remember it, sealed in the vault (AAD <c>personal_connections:{id}:password</c>)
/// and usable only for that owner.
/// </summary>
public sealed class PersonalConnectionStore
{
    private readonly TeamStore _store;
    private readonly TeamSecretVault _vault;

    public PersonalConnectionStore(TeamStore store, TeamSecretVault vault)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
    }

    internal static string Aad(string id) => $"personal_connections:{id}:password";

    public IReadOnlyList<PersonalConnectionRecord> List(string userId)
    {
        using var conn = _store.Open();
        return Read(conn, null, userId, null).OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public PersonalConnectionRecord? Get(string userId, string id)
    {
        using var conn = _store.Open();
        return Read(conn, null, userId, id).FirstOrDefault();
    }

    /// <summary>The owner's remembered password, for the engine to open the connection; never for a reply.</summary>
    internal string? Password(string userId, string id, long? version = null)
    {
        using var conn = _store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT secret FROM personal_connections WHERE id = $id AND user_id = $u AND ($v IS NULL OR row_version=$v)";
        cmd.Parameters.AddWithValue("$v", (object?)version ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$u", userId);
        return cmd.ExecuteScalar() is byte[] blob && blob.Length > 0 ? _vault.UnprotectString(blob, Aad(id)) : null;
    }

    public PersonalResult Add(string userId, PersonalConnectionDto dto, string? password, bool remember, Guid? importId = null)
    {
        if (Validate(dto) is { } problem) return PersonalResult.Refused(problem);
        var id = (importId ?? Guid.NewGuid()).ToString("N");
        using var conn = _store.Open();
        TeamStore.Exec(conn,
            "INSERT INTO personal_connections (id, user_id, name, kind, server, port, database_name, windows_auth, login, secret, options) " +
            "VALUES ($id, $u, $n, $kind, $s, $p, $db, $w, $login, $secret, $options)" + (importId.HasValue ? " ON CONFLICT(id) DO NOTHING" : ""), null,
            Values(id, userId, dto, remember && !dto.WindowsAuth && !string.IsNullOrEmpty(password) ? _vault.ProtectString(password!, Aad(id)) : null));
        return Get(userId, id) is { } saved ? PersonalResult.Success(saved) : PersonalResult.Refused(ConnectionTexts.NotFound);
    }

    /// <summary>Changes a connection of the owner. A new password with <paramref name="remember"/> replaces the remembered one;
    /// a blank keeps it only for the same endpoint and login.</summary>
    public PersonalResult Update(string userId, PersonalConnectionDto dto, string? password, bool remember)
    {
        if (Validate(dto) is { } problem) return PersonalResult.Refused(problem);
        if (string.IsNullOrEmpty(dto.Id)) return PersonalResult.Refused(ConnectionTexts.NotFound);
        var replace = remember && !dto.WindowsAuth && !string.IsNullOrEmpty(password);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "UPDATE personal_connections SET name = $n, kind = $kind, server = $s, port = $p, database_name = $db, windows_auth = $w, login = $login, " +
            "options = $options, secret = CASE WHEN $w = 1 THEN NULL WHEN $secret IS NOT NULL THEN $secret " +
            "WHEN kind = $kind AND server = $s COLLATE NOCASE AND port IS $p AND login IS $login THEN secret END, " +
            "row_version = row_version + 1 WHERE id = $id AND user_id = $u AND row_version = $version";
        cmd.Parameters.AddWithValue("$version", dto.RowVersion);
        foreach (var (name, value) in Values(dto.Id, userId, dto, replace ? _vault.ProtectString(password!, Aad(dto.Id)) : null))
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var changed = cmd.ExecuteNonQuery();
        var saved = Read(conn, tx, userId, dto.Id).FirstOrDefault();
        tx.Commit();
        return changed == 1 ? PersonalResult.Success(saved)
            : PersonalResult.Refused(saved == null ? ConnectionTexts.NotFound : ConnectionTexts.Conflict);
    }

    /// <summary>Keeps a password the server accepted (a connect with Remember on).</summary>
    public bool Remember(string userId, string id, string password, long? version = null)
    {
        using var conn = _store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE personal_connections SET secret=$secret WHERE id=$id AND user_id=$u AND windows_auth=0 AND ($v IS NULL OR row_version=$v)";
        cmd.Parameters.AddWithValue("$secret", _vault.ProtectString(password, Aad(id)));
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$u", userId);
        cmd.Parameters.AddWithValue("$v", (object?)version ?? DBNull.Value);
        return cmd.ExecuteNonQuery() == 1;
    }

    public PersonalResult Remove(string userId, string id)
    {
        if (Get(userId, id) == null) return PersonalResult.Refused(ConnectionTexts.NotFound);
        using var conn = _store.Open();
        TeamStore.Exec(conn, "DELETE FROM personal_connections WHERE id = $id AND user_id = $u", null, ("$id", id), ("$u", userId));
        return PersonalResult.Success(null);
    }

    public PersonalResult ForgetPassword(string userId, string id, long? version = null)
    {
        if (string.IsNullOrEmpty(id)) return PersonalResult.Refused(ConnectionTexts.NotFound);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        var row = Read(conn, tx, userId, id).FirstOrDefault();
        if (row == null) return PersonalResult.Refused(ConnectionTexts.NotFound);
        if (version.HasValue && row.RowVersion != version) return PersonalResult.Refused(ConnectionTexts.Conflict);
        TeamStore.Exec(conn, "UPDATE personal_connections SET secret = NULL, row_version = row_version + 1 WHERE id = $id AND user_id = $u", tx,
            ("$id", id), ("$u", userId));
        tx.Commit();
        return PersonalResult.Success(row with { HasRememberedPassword = false, RowVersion = row.RowVersion + 1 });
    }

    /// <summary>Spec 048 (T127): a deleted account's connections and remembered passwords go with it.</summary>
    public int RemoveAllOf(string userId)
    {
        using var conn = _store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM personal_connections WHERE user_id = $u";
        cmd.Parameters.AddWithValue("$u", userId);
        return cmd.ExecuteNonQuery();
    }

    private static string? Validate(PersonalConnectionDto dto)
    {
        var name = dto.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > SharedConnectionStore.MaxNameLength) return ConnectionTexts.NameRule;
        if (dto.Kind is not (ConnectionKinds.SqlServer or ConnectionKinds.PostgreSql)) return ConnectionTexts.UnknownKind;
        if (dto.Kind == ConnectionKinds.PostgreSql && ConnectionOptions.ValidatePostgreSql(dto.Options) is { } tlsProblem) return tlsProblem;
        if (string.IsNullOrWhiteSpace(dto.Server)) return ConnectionTexts.ServerRequired;
        if (dto.Port is { } port && (port < 1 || port > 65535)) return ConnectionTexts.PortRule;
        if (dto.WindowsAuth && dto.Kind != ConnectionKinds.SqlServer) return "Windows authentication is for SQL Server.";
        if (!dto.WindowsAuth && string.IsNullOrWhiteSpace(dto.Login)) return ConnectionTexts.LoginRequired;
        return null;
    }

    private static (string Name, object? Value)[] Values(string id, string userId, PersonalConnectionDto dto, byte[]? secret) => new (string, object?)[]
    {
        ("$id", id), ("$u", userId), ("$n", dto.Name.Trim()), ("$kind", dto.Kind), ("$s", dto.Server.Trim()), ("$p", dto.Port),
        ("$db", string.IsNullOrWhiteSpace(dto.Database) ? (dto.Kind == ConnectionKinds.PostgreSql ? "postgres" : "master") : dto.Database.Trim()),
        ("$w", dto.WindowsAuth ? 1 : 0), ("$login", dto.WindowsAuth ? null : dto.Login?.Trim()), ("$secret", secret),
        ("$options", ConnectionOptions.Parse(dto.Options).ToJson()),
    };

    private static List<PersonalConnectionRecord> Read(SqliteConnection conn, SqliteTransaction? tx, string userId, string? id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT id, user_id, name, kind, server, port, database_name, windows_auth, login, secret IS NOT NULL, options, row_version " +
            "FROM personal_connections WHERE user_id = $u" + (id == null ? string.Empty : " AND id = $id");
        cmd.Parameters.AddWithValue("$u", userId);
        if (id != null) cmd.Parameters.AddWithValue("$id", id);
        var list = new List<PersonalConnectionRecord>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add(new PersonalConnectionRecord(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetInt32(5), r.GetString(6), r.GetInt64(7) != 0, r.IsDBNull(8) ? null : r.GetString(8),
                r.GetInt64(9) != 0, ConnectionOptions.Parse(r.IsDBNull(10) ? null : r.GetString(10)), r.GetInt64(11)));
        return list;
    }
}
