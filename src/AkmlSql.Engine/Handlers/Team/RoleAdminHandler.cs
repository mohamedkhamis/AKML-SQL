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
/// Spec 048 (T061): <c>RoleAdmin</c> (251). This story lists the roles (for the user form; the guard admits <c>roles.manage</c>,
/// <c>users.manage</c>, <c>connections.manage</c> and <c>folders.share</c>). Custom roles are created and changed in US4.
/// </summary>
public sealed class RoleAdminHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<RoleAdminRequest, RoleAdminResponse>
{
    public int RequestMessageType => MessageTypes.RoleAdminRequest;
    public int ResponseMessageType => MessageTypes.RoleAdminResponse;

    public Task<RoleAdminResponse> HandleAsync(RoleAdminRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new RoleAdminResponse { Ok = false, Message = NotSignedInText });
        if (request.Action != RoleAdminActions.List)
        {
            return Task.FromResult(!Holds(me.UserId, TeamPermissions.RolesManage)
                ? new RoleAdminResponse { Ok = false, Message = NoPermissionText("manage roles") }
                : new RoleAdminResponse { Ok = false, Message = "Custom roles are not available in this version." });
        }
        return Task.FromResult(new RoleAdminResponse { Ok = true, Roles = Team.Roles.List().Select(Role).ToArray() });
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
