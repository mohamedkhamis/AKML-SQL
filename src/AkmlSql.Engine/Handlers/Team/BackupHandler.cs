using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

public sealed class BackupHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<BackupRequest, BackupResponse>
{
    public int RequestMessageType => MessageTypes.BackupRequest;
    public int ResponseMessageType => MessageTypes.BackupResponse;
    public Task<BackupResponse> HandleAsync(BackupRequest request, RpcContext context, CancellationToken ct) =>
        TeamPrincipal.Current is { } me && Holds(me.UserId, TeamPermissions.TeamManage)
            ? Team.Backups.HandleAsync(request, me.UserId) : Task.FromResult(new BackupResponse { Ok = false });
}
