using System.Text.Json;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>
/// Spec 048 (T061, T108): <c>RoleAdmin</c> (251). <c>list</c> serves the user form too (the guard admits <c>roles.manage</c>,
/// <c>users.manage</c>, <c>connections.manage</c> and <c>folders.share</c>); <c>create</c>, <c>update</c>, <c>copy</c> and
/// <c>delete</c> need <c>roles.manage</c>. A change reloads the permissions of everyone holding the role, tells them
/// (<c>permissionsChanged</c>, FR-021) and is audited (<c>role.created</c>, <c>role.updated</c>, <c>role.deleted</c>).
/// </summary>
public sealed class RoleAdminHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<RoleAdminRequest, RoleAdminResponse>
{
    public int RequestMessageType => MessageTypes.RoleAdminRequest;
    public int ResponseMessageType => MessageTypes.RoleAdminResponse;

    public Task<RoleAdminResponse> HandleAsync(RoleAdminRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new RoleAdminResponse { Ok = false, Message = NotSignedInText });
        if (request.Action == RoleAdminActions.List)
            return Task.FromResult(new RoleAdminResponse { Ok = true, Roles = Team.Roles.List().Select(Role).ToArray() });
        if (!Holds(me.UserId, TeamPermissions.RolesManage))
            return Task.FromResult(new RoleAdminResponse { Ok = false, Message = NoPermissionText("manage roles") });

        // The delegation check reads the very role the action writes: an update that names its role only in Role.Id was once
        // checked against nothing and could give any role every permission (code review of PR #262).
        var targetId = TargetRoleId(request);
        var before = targetId.Length > 0 ? Team.Roles.Get(targetId) : null;
        var refusal = Delegation(request, me.UserId, before);
        var result = refusal != null ? RoleResult.Refused(refusal) : request.Action switch
        {
            RoleAdminActions.Create => Team.Roles.Create(request.Role?.Name, request.Role?.Permissions),
            RoleAdminActions.Update => Team.Roles.Update(targetId, request.Role?.Name, request.Role?.Permissions, request.Role?.RowVersion ?? 0),
            RoleAdminActions.Copy => Team.Roles.Copy(targetId, request.Role?.Name),
            RoleAdminActions.Delete => Team.Roles.Delete(targetId),
            _ => RoleResult.Refused("Unknown action."),
        };
        var auditEvent = request.Action switch
        {
            RoleAdminActions.Update => AuditEvents.RoleUpdated,
            RoleAdminActions.Delete => AuditEvents.RoleDeleted,
            _ => AuditEvents.RoleCreated,
        };
        Team.Audit.Write(new AuditEvent
        {
            Event = auditEvent,
            Outcome = result.Ok ? AuditOutcomes.Succeeded : AuditOutcomes.Refused,
            UserId = me.UserId,
            Target = "role:" + (result.Role?.Id ?? (targetId.Length > 0 ? targetId : request.Role?.Name)),
            Details = JsonSerializer.Serialize(new
            {
                before = before == null || request.Action == RoleAdminActions.Copy ? null : new { before.Name, before.Permissions },
                after = result.Role == null ? null : new { result.Role.Name, result.Role.Permissions },
                copiedFrom = request.Action == RoleAdminActions.Copy ? request.CopyFromRoleId ?? request.RoleId : null,
                reason = result.Ok ? null : result.Message,
            }),
        });

        if (!result.Ok)
            return Task.FromResult(new RoleAdminResponse { Ok = false, Message = result.Message, Problems = result.Problems.ToArray(), Conflict = result.Conflict });

        // FR-021: the next request of everyone holding the role follows the new permissions, and their browsers are told.
        foreach (var userId in result.AffectedUsers)
        {
            Team.Permissions.Invalidate(userId);
            Team.Notifier.PermissionsChanged(userId);
        }
        // A role's grants and permissions decide its holders' shared connections and their levels (FR-030).
        if (result.AffectedUsers.Count > 0) Team.Connections.Recheck(userIds: result.AffectedUsers.ToArray());
        return Task.FromResult(new RoleAdminResponse
        {
            Ok = true,
            Roles = result.Role == null ? Array.Empty<RoleDto>() : new[] { Role(result.Role) },
        });
    }

    /// <summary>The role an update, copy or delete acts on — the one id both the check and the store use.</summary>
    internal static string TargetRoleId(RoleAdminRequest request) => request.Action switch
    {
        RoleAdminActions.Update => FirstId(request.RoleId, request.Role?.Id),
        RoleAdminActions.Copy => FirstId(request.CopyFromRoleId, request.RoleId),
        RoleAdminActions.Delete => FirstId(request.RoleId, null),
        _ => string.Empty,
    };

    private static string FirstId(string? first, string? second) =>
        first is { Length: > 0 } ? first : second is { Length: > 0 } ? second : string.Empty;

    /// <summary>Live QA cycle 2 (C3): an actor creates, changes, copies or deletes only roles within their own permissions.</summary>
    private string? Delegation(RoleAdminRequest request, string actorId, RoleRecord? before)
    {
        switch (request.Action)
        {
            case RoleAdminActions.Create:
                return DelegationGuard.CheckRoleChange(Team, actorId, null, request.Role?.Permissions ?? Array.Empty<string>());
            case RoleAdminActions.Update:
                // A built-in role is refused by the store; an unknown one still has its new permissions checked.
                return before is { IsBuiltIn: true } ? null
                    : DelegationGuard.CheckRoleChange(Team, actorId, before?.Permissions, request.Role?.Permissions ?? Array.Empty<string>());
            case RoleAdminActions.Copy:
                return before == null ? null : DelegationGuard.CheckRoleChange(Team, actorId, null, before.Permissions);
            case RoleAdminActions.Delete:
                return before == null || before.IsBuiltIn ? null : DelegationGuard.CheckRoleChange(Team, actorId, before.Permissions, null);
            default:
                return null;
        }
    }

    internal static RoleDto Role(RoleRecord r) => new()
    {
        Id = r.Id,
        Name = r.Name,
        Permissions = r.Permissions.ToArray(),
        IsBuiltIn = r.IsBuiltIn,
        RowVersion = (int)r.RowVersion,
        MemberCount = r.UserCount,
    };
}
