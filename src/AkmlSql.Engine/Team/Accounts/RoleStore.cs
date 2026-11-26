using AkmlSql.Core.Team;

namespace AkmlSql.Engine.Team.Accounts;

/// <summary>One role with its permissions (data-model §1.4).</summary>
public sealed record RoleRecord(string Id, string Name, bool IsBuiltIn, IReadOnlyList<string> Permissions, long RowVersion, int UserCount);

/// <summary>
/// Spec 048 (T053, data-model §1.4): roles. This story lists them (with how many active accounts hold each) and checks
/// assignments; the three built-in roles are fixed. Creating, changing, copying and deleting custom roles is US4.
/// </summary>
public sealed class RoleStore
{
    private readonly TeamStore _store;

    public RoleStore(TeamStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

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
