using AkmlSql.Core.Team;

namespace AkmlSql.Engine.Team.Accounts;

/// <summary>One role with its permissions (data-model §1.4).</summary>
public sealed record RoleRecord(string Id, string Name, bool IsBuiltIn, IReadOnlyList<string> Permissions, long RowVersion, int UserCount);

/// <summary>The outcome of a role change: the role as stored, or why not (a conflict is a newer row version).</summary>
public sealed record RoleResult(bool Ok, IReadOnlyList<string> Problems, bool Conflict, RoleRecord? Role, IReadOnlyList<string> AffectedUsers)
{
    public static RoleResult Success(RoleRecord? role, IReadOnlyList<string> affected) => new(true, Array.Empty<string>(), false, role, affected);

    public static RoleResult Refused(params string[] problems) => new(false, problems, false, null, Array.Empty<string>());

    public static RoleResult ConflictResult() => new(false, new[] { RoleTexts.Conflict }, true, null, Array.Empty<string>());

    public string? Message => Problems.Count > 0 ? Problems[0] : null;
}

/// <summary>Spec 048 (US4): the words role changes are refused with.</summary>
public static class RoleTexts
{
    public const string NameRule = RoleNameTexts.Rule;
    public const string NameTaken = RoleNameTexts.Taken;
    public const string BuiltIn = "Built-in roles can't be changed or deleted. Copy one to make a custom role.";
    public const string NotFound = "This role no longer exists: it was deleted meanwhile.";
    public const string Conflict = "Someone else changed this role. Close this and open it again to see the change.";

    public static string UnknownPermission(string id) => $"Unknown permission: {id}.";

    /// <summary>A role still assigned cannot be deleted (data-model §1.4: every active user keeps at least one role).</summary>
    public static string InUse(int users) => users == 1 ? "Remove it from 1 user first." : $"Remove it from {users} users first.";
}

/// <summary>
/// Spec 048 (T053, T108, data-model §1.4): roles — listed with how many active accounts hold each; custom roles created,
/// changed, copied (from any role, a built-in one too) and deleted. The three built-in roles are fixed. A change reports the
/// users who hold the role, so their permissions are reloaded and they are told (FR-021).
/// </summary>
public sealed class RoleStore
{
    private readonly TeamStore _store;

    public RoleStore(TeamStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public const int MaxNameLength = 64;

    public RoleResult Create(string? name, IEnumerable<string>? permissions)
    {
        if (Validate(name, permissions) is { } problem) return RoleResult.Refused(problem);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        if (NameTaken(conn, tx, name!, null)) return RoleResult.Refused(RoleTexts.NameTaken);
        var id = Guid.NewGuid().ToString("N");
        TeamStore.Exec(conn, "INSERT INTO roles (id, name, name_key, is_built_in) VALUES ($id, $n, $k, 0)", tx,
            ("$id", id), ("$n", name!.Trim()), ("$k", Key(name)));
        WritePermissions(conn, tx, id, permissions ?? Array.Empty<string>());   // a request may send nil (code review of PR #262)
        tx.Commit();
        return RoleResult.Success(Get(id), Array.Empty<string>());
    }

    /// <summary>Changes a custom role's name and permissions from <paramref name="rowVersion"/>; a newer version is a conflict.</summary>
    public RoleResult Update(string id, string? name, IEnumerable<string>? permissions, long rowVersion)
    {
        if (IsBuiltIn(id)) return RoleResult.Refused(RoleTexts.BuiltIn);
        if (Validate(name, permissions) is { } problem) return RoleResult.Refused(problem);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        if (!Exists(conn, tx, id)) return RoleResult.Refused(RoleTexts.NotFound);
        if (NameTaken(conn, tx, name!, id)) return RoleResult.Refused(RoleTexts.NameTaken);
        using (var update = conn.CreateCommand())
        {
            update.Transaction = tx;
            update.CommandText =
                "UPDATE roles SET name = $n, name_key = $k, row_version = row_version + 1 WHERE id = $id AND row_version = $rv AND is_built_in = 0";
            update.Parameters.AddWithValue("$n", name!.Trim());
            update.Parameters.AddWithValue("$k", Key(name));
            update.Parameters.AddWithValue("$id", id);
            update.Parameters.AddWithValue("$rv", rowVersion);
            if (update.ExecuteNonQuery() == 0) return RoleResult.ConflictResult();
        }
        TeamStore.Exec(conn, "DELETE FROM role_permissions WHERE role_id = $id", tx, ("$id", id));
        WritePermissions(conn, tx, id, permissions ?? Array.Empty<string>());   // a request may send nil (code review of PR #262)
        var holders = Holders(conn, tx, id);
        tx.Commit();
        return RoleResult.Success(Get(id), holders);
    }

    /// <summary>A new custom role with <paramref name="fromRoleId"/>'s permissions, named <paramref name="name"/> (or "Copy of …").</summary>
    public RoleResult Copy(string fromRoleId, string? name)
    {
        var from = Get(fromRoleId);
        if (from == null) return RoleResult.Refused(RoleTexts.NotFound);
        var copyName = string.IsNullOrWhiteSpace(name) ? UniqueCopyName(from.Name) : name!;
        return Create(copyName, from.Permissions);
    }

    public RoleResult Delete(string id)
    {
        if (IsBuiltIn(id)) return RoleResult.Refused(RoleTexts.BuiltIn);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        if (!Exists(conn, tx, id)) return RoleResult.Refused(RoleTexts.NotFound);
        var holders = Holders(conn, tx, id);
        if (holders.Count > 0) return RoleResult.Refused(RoleTexts.InUse(holders.Count));
        // Tombstoned accounts keep their assignment rows for nothing: they go with the role.
        TeamStore.Exec(conn, "DELETE FROM user_roles WHERE role_id = $id", tx, ("$id", id));
        // Spec 048 (US5): its shared-connection grants go with it.
        TeamStore.Exec(conn, "DELETE FROM connection_grants WHERE principal_type = 'role' AND principal_id = $id", tx, ("$id", id));
        // Review R34: and its shared-folder grants, or the folder's next grants save is refused for a role that is gone.
        TeamStore.Exec(conn, "DELETE FROM folder_grants WHERE principal_type = 'role' AND principal_id = $id", tx, ("$id", id));
        TeamStore.Exec(conn, "DELETE FROM role_permissions WHERE role_id = $id", tx, ("$id", id));
        TeamStore.Exec(conn, "DELETE FROM roles WHERE id = $id", tx, ("$id", id));
        tx.Commit();
        return RoleResult.Success(null, Array.Empty<string>());
    }

    private static string? Validate(string? name, IEnumerable<string>? permissions)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaxNameLength) return RoleTexts.NameRule;
        foreach (var p in permissions ?? Array.Empty<string>())
            if (!TeamPermissions.IsKnown(p)) return RoleTexts.UnknownPermission(p);
        return null;
    }

    private static string Key(string? name) => (name ?? string.Empty).Trim().ToUpperInvariant();

    private static bool NameTaken(Microsoft.Data.Sqlite.SqliteConnection conn, Microsoft.Data.Sqlite.SqliteTransaction tx, string name, string? exceptId)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM roles WHERE name_key = $k AND ($id IS NULL OR id <> $id)";
        cmd.Parameters.AddWithValue("$k", Key(name));
        cmd.Parameters.AddWithValue("$id", (object?)exceptId ?? DBNull.Value);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    private static bool Exists(Microsoft.Data.Sqlite.SqliteConnection conn, Microsoft.Data.Sqlite.SqliteTransaction tx, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT COUNT(*) FROM roles WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    /// <summary>The accounts (not deleted) that hold the role.</summary>
    private static List<string> Holders(Microsoft.Data.Sqlite.SqliteConnection conn, Microsoft.Data.Sqlite.SqliteTransaction tx, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT ur.user_id FROM user_roles ur JOIN users u ON u.id = ur.user_id WHERE ur.role_id = $id AND u.status <> 'deleted'";
        cmd.Parameters.AddWithValue("$id", id);
        var users = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) users.Add(reader.GetString(0));
        return users;
    }

    private static void WritePermissions(Microsoft.Data.Sqlite.SqliteConnection conn, Microsoft.Data.Sqlite.SqliteTransaction tx, string id,
        IEnumerable<string> permissions)
    {
        foreach (var p in permissions.Distinct(StringComparer.Ordinal))
            TeamStore.Exec(conn, "INSERT INTO role_permissions (role_id, permission) VALUES ($id, $p)", tx, ("$id", id), ("$p", p));
    }

    private string UniqueCopyName(string name)
    {
        var taken = List().Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = Fitting($"Copy of {name}", string.Empty);
        for (var n = 2; taken.Contains(candidate); n++) candidate = Fitting($"Copy of {name}", $" ({n})");
        return candidate;
    }

    /// <summary>A long name is shortened before its number: cut off with it, the second copy had the name of the first and was refused.</summary>
    private static string Fitting(string name, string number)
    {
        var room = MaxNameLength - number.Length;
        if (name.Length <= room) return name + number;
        if (char.IsHighSurrogate(name[room - 1])) room--;
        return name[..room].TrimEnd() + number;
    }

    public IReadOnlyList<RoleRecord> List()
    {
        using var conn = _store.Open();
        var roles = new List<RoleRecord>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT r.id, r.name, r.is_built_in, r.row_version, " +
                "(SELECT COUNT(*) FROM user_roles ur JOIN users u ON u.id = ur.user_id WHERE ur.role_id = r.id AND u.status <> 'deleted') " +
                "FROM roles r";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                roles.Add(new RoleRecord(reader.GetString(0), reader.GetString(1), reader.GetInt64(2) != 0, Array.Empty<string>(),
                    reader.GetInt64(3), reader.GetInt32(4)));
        }

        for (var i = 0; i < roles.Count; i++)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT permission FROM role_permissions WHERE role_id = $id";
            cmd.Parameters.AddWithValue("$id", roles[i].Id);
            var permissions = new List<string>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var p = reader.GetString(0);
                if (TeamPermissions.IsKnown(p)) permissions.Add(p);
            }
            roles[i] = roles[i] with { Permissions = TeamPermissions.All.Where(permissions.Contains).ToList() };
        }

        // Built-in roles first, in their fixed order, then custom roles by name.
        var order = new[] { BuiltInRoles.Administrator, BuiltInRoles.Developer, BuiltInRoles.Analyst };
        return roles.OrderBy(r => r.IsBuiltIn ? Array.IndexOf(order, r.Id) : int.MaxValue)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public RoleRecord? Get(string id) => List().FirstOrDefault(r => r.Id == id);

    public static bool IsBuiltIn(string roleId) =>
        roleId is BuiltInRoles.Administrator or BuiltInRoles.Developer or BuiltInRoles.Analyst;
}
