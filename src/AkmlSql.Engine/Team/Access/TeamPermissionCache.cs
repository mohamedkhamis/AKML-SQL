using System.Collections.Concurrent;
using AkmlSql.Core.Team;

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
    private readonly ConcurrentDictionary<string, Entry> _users = new(StringComparer.Ordinal);
    private long _generation;

    /// <summary>One load's result; compared by reference, so a load removes only what it added itself.</summary>
    private sealed class Entry(UserAccess? access)
    {
        public UserAccess? Access { get; } = access;
    }

    public TeamPermissionCache(TeamStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    public UserAccess? Get(string userId)
    {
        if (string.IsNullOrEmpty(userId)) return null;
        if (_users.TryGetValue(userId, out var cached)) return cached.Access;

        var generation = Interlocked.Read(ref _generation);
        var entry = new Entry(Load(userId));
        // An invalidation that ran while this load read the store wins: the value is returned but not kept. Code review of PR
        // #262: checked again after the add too — an Invalidate between the first check and the add removed nothing (the key was
        // not there yet) and the stale permissions stayed with no expiry. Invalidate counts first and removes after, so an
        // invalidation either removes this entry or is seen here.
        if (Interlocked.Read(ref _generation) != generation) return entry.Access;
        BeforeAddForTests?.Invoke(userId);
        if (_users.TryAdd(userId, entry) && Interlocked.Read(ref _generation) != generation)
            _users.TryRemove(new KeyValuePair<string, Entry>(userId, entry));
        return entry.Access;
    }

    /// <summary>Test seam: runs between a load's generation check and its add (the window of the code review finding).</summary>
    internal Action<string>? BeforeAddForTests { get; set; }

    public void Invalidate(string userId)
    {
        Interlocked.Increment(ref _generation);
        _users.TryRemove(userId, out _);
    }

    public void InvalidateAll()
    {
        Interlocked.Increment(ref _generation);
        _users.Clear();
    }

    private UserAccess? Load(string userId)
    {
        using var conn = _store.OpenIfExists();
        if (conn == null) return null;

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
