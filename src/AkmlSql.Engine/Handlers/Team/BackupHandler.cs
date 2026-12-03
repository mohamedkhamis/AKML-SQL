using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>
/// Spec 048 (ipc-team.md §4.3, storage-and-backup.md §2): <c>Backup</c> (257), for <c>team.manage</c>. The handler checks the
/// caller itself — a signed-in user of a Team mode that is on, holding the permission — before the passphrase, the folder or
/// an archive is touched: the owner a classic handshake binds while Team mode is off is not that user.
/// </summary>
public sealed class BackupHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<BackupRequest, BackupResponse>
{
    public int RequestMessageType => MessageTypes.BackupRequest;
    public int ResponseMessageType => MessageTypes.BackupResponse;
    public Task<BackupResponse> HandleAsync(BackupRequest request, RpcContext context, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new BackupResponse { Ok = false, Message = NotSignedInReason });
        if (!Holds(me.UserId, TeamPermissions.TeamManage))
            return Task.FromResult(new BackupResponse { Ok = false, Message = NoPermissionText("manage backups") });
        return Team.Backups.HandleAsync(request, me.UserId);
    }
}
