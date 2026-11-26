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
/// Spec 048 (T061, ipc-team.md §4.3 "Directory"): <c>Directory</c> (275) — who can be named in grants and filters. Active and
/// disabled accounts with name and display name only (no email); deleted accounts, marked, only with <c>activity.review</c>.
/// </summary>
public sealed class DirectoryHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<DirectoryRequest, DirectoryResponse>
{
    public int RequestMessageType => MessageTypes.DirectoryRequest;
    public int ResponseMessageType => MessageTypes.DirectoryResponse;
    public bool AllowsEmptyPayload => true;

    public Task<DirectoryResponse> HandleAsync(DirectoryRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new DirectoryResponse());
        var withDeleted = request?.IncludeDeleted == true && Holds(me.UserId, TeamPermissions.ActivityReview);
        var users = Team.Accounts.List(includeDeleted: withDeleted).Select(u => new DirectoryUserDto
        {
            Id = u.Id,
            Username = u.Username,
            DisplayName = u.DisplayName,
            IsDeleted = u.Status == UserStatuses.Deleted,
        }).ToArray();
        var roles = Team.Roles.List().Select(r => new RoleDto { Id = r.Id, Name = r.Name, IsBuiltIn = r.IsBuiltIn }).ToArray();
        return Task.FromResult(new DirectoryResponse { Users = users, Roles = roles });
    }
}
