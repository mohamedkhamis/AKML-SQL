using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>Spec 048 (T060, ipc-team.md §4.2): <c>TeamStatus</c> (243) — feeds Settings › Team mode while it is off.</summary>
public sealed class TeamStatusHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<TeamStatusRequest, TeamStatusResponse>
{
    public int RequestMessageType => MessageTypes.TeamStatusRequest;
    public int ResponseMessageType => MessageTypes.TeamStatusResponse;
    public bool AllowsEmptyPayload => true;

    public Task<TeamStatusResponse> HandleAsync(TeamStatusRequest request, RpcContext ctx, CancellationToken ct)
    {
        var state = Team.Mode.State;
        return Task.FromResult(new TeamStatusResponse
        {
            Ok = true,
            State = state,
            CanManageHere = BridgeConnection.IsOnServer,
            Supported = Team.WebMode,
            // Before the first turn-on the owner has no sign-in name of their own yet.
            OwnerUsername = state == TeamStates.Never || !Team.Store.Exists ? null : Team.Accounts.Get(AkmlSql.Engine.Team.TeamStore.OwnerUserId)?.Username,
        });
    }
}

/// <summary>
/// Spec 048 (T060): <c>TeamEnable</c> (245). From a browser on the server only. On success the caller's connection is rebound
/// to the owner's new session, so it stays open while every other connection closes.
/// </summary>
public sealed class TeamEnableHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<TeamEnableRequest, TeamEnableResponse>
{
    public int RequestMessageType => MessageTypes.TeamEnableRequest;
    public int ResponseMessageType => MessageTypes.TeamEnableResponse;

    public async Task<TeamEnableResponse> HandleAsync(TeamEnableRequest request, RpcContext ctx, CancellationToken ct)
    {
        var result = await Team.Mode.EnableAsync(new TeamEnableArgs(
            request.OwnerUsername, request.OwnerDisplayName, request.OwnerPassword, request.BackupPassphrase,
            BridgeConnection.IsOnServer, BridgeSourceIp.Current?.ToString(), BrowserLabel: string.IsNullOrWhiteSpace(request.BrowserLabel) ? "Turned Team mode on" : request.BrowserLabel)).ConfigureAwait(false);
        if (!result.Ok)
            return new TeamEnableResponse
            {
                Ok = false, Problems = result.Problems.ToArray(), Message = result.Message, ProblemFields = result.ProblemFields?.ToArray(),
            };

        BridgeConnection.SetPrincipal(new TeamPrincipal(AkmlSql.Engine.Team.TeamStore.OwnerUserId, result.SessionId));
        BridgeConnection.SetAuthenticated(true);
        return new TeamEnableResponse
        {
            Ok = true,
            SessionToken = result.SessionToken,
            Account = result.Account == null ? null : TeamDtos.Account(Team, result.Account, result.SessionId),
            Message = result.Message,
        };
    }
}

/// <summary>Spec 048 (T060): <c>TeamDisable</c> (247) — <c>team.manage</c>, on the server, confirmed with "TURN OFF".</summary>
public sealed class TeamDisableHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<TeamDisableRequest, TeamDisableResponse>
{
    public int RequestMessageType => MessageTypes.TeamDisableRequest;
    public int ResponseMessageType => MessageTypes.TeamDisableResponse;

    public async Task<TeamDisableResponse> HandleAsync(TeamDisableRequest request, RpcContext ctx, CancellationToken ct)
    {
        var caller = SignedIn;
        var result = await Team.Mode.DisableAsync(new TeamDisableArgs(caller?.UserId, BridgeConnection.IsOnServer, request.Confirm, CallerSessionId: caller?.SessionId))
            .ConfigureAwait(false);
        return new TeamDisableResponse { Ok = result.Ok, Message = result.Message };
    }
}
