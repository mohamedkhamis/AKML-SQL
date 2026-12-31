using System;
using System.Collections.Generic;
using System.Linq;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Core.Team
{
    /// <summary>Spec 048 live QA cycle 2 (C1–C3): the words of delegation refusals, shown as they are.</summary>
    public static class DelegationTexts
    {
        public const string OwnerOnly = "Only the owner can change the owner's account.";
        public const string OwnRoles = "You can't change your own roles. Ask another administrator.";
        public const string DisableSelf = "You can't disable your own account.";
        public const string DeleteSelf = "You can't delete your own account.";
        public const string ResetSelf = "To change your own password, use Settings › Account.";
        public const string RoleAbove = "This role has permissions you don't have, so you can't change or delete it.";

        public static string AccountAbove(string name) =>
            $"{name} has permissions you don't have, so you can't change this account. Ask an administrator.";

        public static string RoleBeyond(string role, IEnumerable<string> missing) =>
            $"You can't give the role {role}: it has permissions you don't have ({Labels(missing)}).";

        public static string PermissionsBeyond(IEnumerable<string> missing) =>
            $"You can only give a role permissions you have yourself. You don't have: {Labels(missing)}.";

        private static string Labels(IEnumerable<string> permissions) => string.Join(", ", permissions.Select(TeamPermissions.Label));
    }

    /// <summary>An account as the delegation rules see it.</summary>
    public sealed class DelegationTarget
    {
        public DelegationTarget(string id, string name, bool isOwner, IReadOnlyList<string> roleIds)
        {
            Id = id ?? string.Empty;
            Name = name ?? string.Empty;
            IsOwner = isOwner;
            RoleIds = roleIds ?? Array.Empty<string>();
        }

        public string Id { get; }

        /// <summary>The display name, or the username when it has none.</summary>
        public string Name { get; }

        public bool IsOwner { get; }

        public IReadOnlyList<string> RoleIds { get; }
    }

    /// <summary>A role as the delegation rules see it.</summary>
    public sealed class DelegationRole
    {
        public DelegationRole(string name, IEnumerable<string>? permissions)
        {
            Name = name ?? string.Empty;
            Permissions = (permissions ?? Array.Empty<string>()).ToArray();
        }

        public string Name { get; }

        public IReadOnlyList<string> Permissions { get; }
    }

    /// <summary>
    /// Spec 048 live QA cycle 2 (C1–C3): a delegated administrator can't hand out, or act on, more than they hold. An actor may
    /// give a role only when they hold every permission in it, may change, reset, disable, sign out or delete an account only when
    /// they hold every permission that account holds, and may create, change or delete a role only when they hold every permission
    /// it has before and after. Nobody changes their own roles, disables or deletes themselves, or resets their own password here,
    /// and only the owner acts on the owner's account (the support tool on the server stays the way back). Enable and Unlock are
    /// checked like every other action (code review of PR #262): an account the owner disabled because it was compromised, or the
    /// owner's own lockout, is not a delegate's to undo. The engine enforces this (UserAdmin, RoleAdmin, SessionEnd); the web
    /// edition asks the same questions to hide what would be refused.
    /// </summary>
    public static class TeamDelegation
    {
        /// <summary>The permissions a set of roles grants; an unknown role grants nothing.</summary>
        public static HashSet<string> PermissionsOf(IEnumerable<string>? roleIds, Func<string, DelegationRole?> role)
        {
            if (role == null) throw new ArgumentNullException(nameof(role));
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in roleIds ?? Array.Empty<string>())
                if (role(id) is { } r) set.UnionWith(r.Permissions);
            return set;
        }

        /// <summary>The refusal for <paramref name="action"/> (a <see cref="UserAdminActions"/> id) on <paramref name="target"/> by
        /// the actor, or null when it may run.</summary>
        /// <param name="newRoleIds">For create and update: the roles the account will hold; null when unchanged.</param>
        public static string? CheckUserAction(
            string action,
            string actorId,
            ICollection<string> actorPermissions,
            DelegationTarget? target,
            IReadOnlyList<string>? newRoleIds,
            Func<string, DelegationRole?> role)
        {
            if (actorPermissions == null) throw new ArgumentNullException(nameof(actorPermissions));
            if (role == null) throw new ArgumentNullException(nameof(role));
            if (action == UserAdminActions.List || action == UserAdminActions.Get) return null;

            if (action == UserAdminActions.Create) return RolesBeyond(newRoleIds, actorPermissions, role);
            if (target == null) return null; // the store answers "does not exist"

            var self = string.Equals(target.Id, actorId, StringComparison.Ordinal);
            if (target.IsOwner && !self) return DelegationTexts.OwnerOnly;
            if (self)
            {
                if (action == UserAdminActions.Disable) return DelegationTexts.DisableSelf;
                if (action == UserAdminActions.Delete) return DelegationTexts.DeleteSelf;
                if (action == UserAdminActions.ResetPassword) return DelegationTexts.ResetSelf;
                if (action == UserAdminActions.Update && newRoleIds != null && !SameSet(newRoleIds, target.RoleIds))
                    return DelegationTexts.OwnRoles;
                return null;
            }

            var held = PermissionsOf(target.RoleIds, role);
            if (!held.All(actorPermissions.Contains)) return DelegationTexts.AccountAbove(target.Name);

            if (action == UserAdminActions.Update && newRoleIds != null)
            {
                var added = newRoleIds.Where(id => !target.RoleIds.Contains(id, StringComparer.Ordinal)).ToArray();
                return RolesBeyond(added, actorPermissions, role);
            }
            return null;
        }

        /// <summary>Why the actor can't act on <paramref name="target"/> at all (owner, or holds more), or null. Self is not refused
        /// here: the actor still edits their own name.</summary>
        public static string? ReachOf(string actorId, ICollection<string> actorPermissions, DelegationTarget target, Func<string, DelegationRole?> role) =>
            CheckUserAction(UserAdminActions.RequirePasswordChange, actorId, actorPermissions, target, null, role);

        /// <summary>The refusal for giving <paramref name="roleId"/> to someone, or null.</summary>
        public static string? CheckRoleGrant(string roleId, ICollection<string> actorPermissions, Func<string, DelegationRole?> role) =>
            RolesBeyond(new[] { roleId }, actorPermissions, role);

        /// <summary>The refusal for creating, changing, copying or deleting a role, or null. <paramref name="before"/> is the role's
        /// permissions today (null for a new role); <paramref name="after"/> what it will have (null for a delete).</summary>
        public static string? CheckRoleChange(ICollection<string> actorPermissions, IEnumerable<string>? before, IEnumerable<string>? after)
        {
            if (actorPermissions == null) throw new ArgumentNullException(nameof(actorPermissions));
            if (before != null && !before.All(actorPermissions.Contains)) return DelegationTexts.RoleAbove;
            if (after == null) return null;
            // An unknown id is the store's to answer ("Unknown permission: …").
            var missing = after.Where(p => TeamPermissions.IsKnown(p) && !actorPermissions.Contains(p)).Distinct(StringComparer.Ordinal).ToArray();
            return missing.Length == 0 ? null : DelegationTexts.PermissionsBeyond(Ordered(missing));
        }

        private static string? RolesBeyond(IEnumerable<string>? roleIds, ICollection<string> actorPermissions, Func<string, DelegationRole?> role)
        {
            foreach (var id in roleIds ?? Array.Empty<string>())
            {
                if (!(role(id) is { } r)) continue; // the store answers "one of the roles does not exist"
                var missing = r.Permissions.Where(p => !actorPermissions.Contains(p)).ToArray();
                if (missing.Length > 0) return DelegationTexts.RoleBeyond(r.Name, Ordered(missing));
            }
            return null;
        }

        private static IEnumerable<string> Ordered(IEnumerable<string> permissions)
        {
            var order = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i < TeamPermissions.All.Count; i++) order[TeamPermissions.All[i]] = i;
            return permissions.OrderBy(p => order.TryGetValue(p, out var i) ? i : int.MaxValue);
        }

        private static bool SameSet(IReadOnlyList<string> a, IReadOnlyList<string> b) =>
            new HashSet<string>(a, StringComparer.Ordinal).SetEquals(b);
    }
}
