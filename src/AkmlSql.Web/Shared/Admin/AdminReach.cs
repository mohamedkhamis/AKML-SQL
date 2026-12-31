using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;

namespace AkmlSql.Web.Shared.Admin;

/// <summary>
/// Spec 048 live QA cycle 2 (C1–C3): what the signed-in administrator may do to an account or with a role, asked of the same
/// rules the engine enforces (<see cref="TeamDelegation"/>), so the Users and Roles pages offer only what would be accepted.
/// The engine's refusal stays the authority; this only keeps people from clicking into it.
/// </summary>
public sealed class AdminReach
{
    private readonly Dictionary<string, DelegationRole> _roles;

    public AdminReach(ITeamAccount team, IEnumerable<RoleDto> roles)
    {
        ArgumentNullException.ThrowIfNull(team);
        ActorId = team.Account?.UserId ?? string.Empty;
        Held = new HashSet<string>(team.Account?.Permissions ?? Array.Empty<string>(), StringComparer.Ordinal);
        _roles = (roles ?? Array.Empty<RoleDto>()).ToDictionary(r => r.Id, r => new DelegationRole(r.Name, r.Permissions), StringComparer.Ordinal);
    }

    public string ActorId { get; }

    public HashSet<string> Held { get; }

    public bool IsSelf(UserDto user) => string.Equals(user.Id, ActorId, StringComparison.Ordinal);

    /// <summary>Why this account is out of reach (the owner's, or it holds more), or null. Never set for the actor's own account.</summary>
    public string? Refusal(UserDto user) =>
        IsSelf(user) ? null : TeamDelegation.ReachOf(ActorId, Held, Target(user), Role);

    /// <summary>The short words for an out-of-reach row; the full refusal is its tooltip.</summary>
    public string? RowNote(UserDto user) => Refusal(user) switch
    {
        null => null,
        DelegationTexts.OwnerOnly => "Only the owner can change this account.",
        _ => "Has permissions you don't have.",
    };

    /// <summary>Why <paramref name="role"/> can't be given by this administrator, or null.</summary>
    public string? GrantRefusal(RoleDto role) => TeamDelegation.CheckRoleGrant(role.Id, Held, Role);

    /// <summary>Why <paramref name="role"/> can't be changed or deleted by this administrator, or null.</summary>
    public string? RoleRefusal(RoleDto role) => role.IsBuiltIn ? null : TeamDelegation.CheckRoleChange(Held, role.Permissions, null);

    /// <summary>The permissions this administrator can't put into a role.</summary>
    public bool CanGivePermission(string permission) => Held.Contains(permission);

    private DelegationRole? Role(string id) => _roles.TryGetValue(id, out var r) ? r : null;

    private static DelegationTarget Target(UserDto u) =>
        new(u.Id, u.DisplayName.Length > 0 ? u.DisplayName : u.Username, u.IsOwner, u.RoleIds);
}
