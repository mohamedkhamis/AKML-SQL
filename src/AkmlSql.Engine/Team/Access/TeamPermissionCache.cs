using AkmlSql.Core.Team;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Access;

/// <summary>What the access guard needs to know about a user: their effective permissions and whether a password change is due.</summary>
public sealed record UserAccess(IReadOnlySet<string> Permissions, bool MustChangePassword);

/// <summary>Spec 048: a user's <see cref="UserAccess"/>, or null when the user is not active (disabled, deleted or unknown).</summary>
public interface ITeamPermissionSource
{
    UserAccess? Get(string userId);
}

/// <summary>
/// Spec 048 (T030, authorization.md §2, FR-021): each user's effective permissions — the union over their roles, from
/// <c>user_roles</c> and <c>role_permissions</c> — and their <c>must_change_password</c> flag, read once and kept until a change
/// invalidates them. Every change to a user's roles, a role's permissions, a user's status or password calls
/// <see cref="Invalidate"/> or <see cref="InvalidateAll"/>, so the next request sees it. Unknown permission ids are ignored.
/// </summary>
public sealed class TeamPermissionCache : ITeamPermissionSource
{
    private readonly TeamStore _store;
    // An invalidation that runs while a load reads the store wins (GenerationCache); code review of PR #262: it was once lost
    // between the load's check and its add, and the stale permissions stayed with no expiry.
    private readonly GenerationCache<UserAccess?> _users = new();

    public TeamPermissionCache(TeamStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public UserAccess? Get(string userId) => string.IsNullOrEmpty(userId) ? null : _users.GetOrLoad(userId, Load);

    /// <summary>Reads what is not kept yet for these users in one opening of the store, so that asking for each costs none
    /// (UI test 2026-12-29, LE-1: a changed role is asked about for everyone who holds it).</summary>
    public void Preload(IEnumerable<string> userIds)
    {
        using var conn = _store.OpenIfExists();
        if (conn == null) return;
        foreach (var userId in userIds.Where(id => !string.IsNullOrEmpty(id))) _users.GetOrLoad(userId, id => Load(conn, id));
    }

    /// <summary>Test seam: runs between a load's generation check and its add (the window of the code review finding).</summary>
    internal Action<string>? BeforeAddForTests
    {
        get => _users.BeforeAddForTests;
        set => _users.BeforeAddForTests = value;
    }

    public void Invalidate(string userId) => _users.Invalidate(userId);

    public void InvalidateAll() => _users.InvalidateAll();

    private UserAccess? Load(string userId)
    {
        using var conn = _store.OpenIfExists();
        return conn == null ? null : Load(conn, userId);
    }

    private static UserAccess? Load(SqliteConnection conn, string userId)
    {
        bool mustChange;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT must_change_password, status FROM users WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", userId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read() || reader.GetString(1) != "active") return null;
            mustChange = reader.GetInt64(0) != 0;
        }

        var permissions = new HashSet<string>(StringComparer.Ordinal);
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT DISTINCT rp.permission FROM user_roles ur JOIN role_permissions rp ON rp.role_id = ur.role_id WHERE ur.user_id = $id";
            cmd.Parameters.AddWithValue("$id", userId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var permission = reader.GetString(0);
                if (TeamPermissions.IsKnown(permission)) permissions.Add(permission);
            }
        }

        return new UserAccess(permissions, mustChange);
    }
}
