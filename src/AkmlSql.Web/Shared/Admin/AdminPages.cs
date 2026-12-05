using System.Collections.Generic;
using System.Linq;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;

namespace AkmlSql.Web.Shared.Admin;

/// <summary>One page of Administration (contracts/web-ui.md §10) and the permissions that open it (any one is enough).</summary>
public sealed record AdminPageInfo(string Id, string Title, string Href, IReadOnlyList<string> Permissions);

/// <summary>
/// Spec 048 (T069): the Administration pages, in their order. A page is listed for a user who holds one of its permissions;
/// the pages of later stories join this list as they are built.
/// </summary>
public static class AdminPages
{
    public static IReadOnlyList<AdminPageInfo> All { get; } = new[]
    {
        new AdminPageInfo("users", "Users", "admin/users", new[] { TeamPermissions.UsersManage }),
        new AdminPageInfo("roles", "Roles", "admin/roles", new[] { TeamPermissions.RolesManage }),
        new AdminPageInfo("connections", "Connections", "admin/connections", new[] { TeamPermissions.ConnectionsManage }),
        new AdminPageInfo("folders", "Shared folders", "admin/folders", TeamPermissions.Administration),
        new AdminPageInfo("activity", "Activity", "admin/activity", new[] { TeamPermissions.ActivityReview }),
        new AdminPageInfo("backups", "Backups", "admin/backups", new[] { TeamPermissions.TeamManage }),
        new AdminPageInfo("security", "Security", "admin/security", new[] { TeamPermissions.TeamManage }),
        new AdminPageInfo("team-mode", "Team mode", "admin/team-mode", new[] { TeamPermissions.TeamManage }),
    };

    public static IEnumerable<AdminPageInfo> AllowedFor(ITeamAccount? team) =>
        team is { IsTeamOn: true } ? All.Where(p => p.Permissions.Any(team.HasPermission)) : Enumerable.Empty<AdminPageInfo>();

    /// <summary>
    /// The user may open <paramref name="pageId"/>. A page checks this before it loads anything, so someone without the
    /// permission sends no request at all (web-ui.md §10).
    /// </summary>
    public static bool Allows(ITeamAccount? team, string pageId) => AllowedFor(team).Any(p => p.Id == pageId);

    public static AdminPageInfo? Find(string? pageId) => pageId == null ? null : All.FirstOrDefault(p => p.Id == pageId);

    /// <summary>
    /// Live QA (QA-03): the permission a page needs, in the role editor's words — "Manage users", or for a page that any
    /// administration permission opens, "any administration permission".
    /// </summary>
    public static string PermissionText(AdminPageInfo page) =>
        page.Permissions.Count == 1 ? TeamPermissions.Label(page.Permissions[0])
        : page.Permissions.OrderBy(p => p, System.StringComparer.Ordinal).SequenceEqual(TeamPermissions.Administration.OrderBy(p => p, System.StringComparer.Ordinal))
            ? "any administration permission"
            : string.Join(" or ", page.Permissions.Select(TeamPermissions.Label));
}
