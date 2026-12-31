using AkmlSql.Core.Team;

namespace AkmlSql.Engine.Team.Accounts;

/// <summary>
/// Spec 048 live QA cycle 2 (C1–C3): the engine's side of <see cref="TeamDelegation"/>. It reads the actor's permissions, the
/// target account and the roles from the Team store and asks the shared rules, so the handlers refuse a delegated administrator
/// who would hand out, or act on, more than they hold.
/// </summary>
public static class DelegationGuard
{
    /// <summary>The refusal for <paramref name="action"/> on the account <paramref name="targetId"/>, or null.</summary>
    public static string? CheckUserAction(TeamServices team, string action, string actorId, string targetId, IReadOnlyList<string>? newRoleIds)
    {
        ArgumentNullException.ThrowIfNull(team);
        var roles = Roles(team);
        var target = action == Core.Ipc.Messages.UserAdminActions.Create ? null : team.Accounts.Get(targetId);
        return TeamDelegation.CheckUserAction(action, actorId, Held(team, actorId), target == null ? null : Target(target), newRoleIds,
            r => roles.GetValueOrDefault(r));
    }

    /// <summary>The refusal for a role change (see <see cref="TeamDelegation.CheckRoleChange"/>), or null.</summary>
    public static string? CheckRoleChange(TeamServices team, string actorId, IEnumerable<string>? before, IEnumerable<string>? after) =>
        TeamDelegation.CheckRoleChange(Held(team, actorId), before, after);

    private static ICollection<string> Held(TeamServices team, string userId) =>
        team.Permissions.Get(userId)?.Permissions.ToHashSet(StringComparer.Ordinal) ?? new HashSet<string>(StringComparer.Ordinal);

    private static Dictionary<string, DelegationRole> Roles(TeamServices team) =>
        team.Roles.List().ToDictionary(r => r.Id, r => new DelegationRole(r.Name, r.Permissions), StringComparer.Ordinal);

    private static DelegationTarget Target(UserRecord user) =>
        new(user.Id, user.DisplayName.Length > 0 ? user.DisplayName : user.Username, user.IsOwner, user.RoleIds);
}
