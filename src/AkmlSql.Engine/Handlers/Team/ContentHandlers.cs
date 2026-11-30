using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

public sealed class PreferencesHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<PreferencesRequest,PreferencesResponse>
{
    public int RequestMessageType => MessageTypes.PreferencesRequest;
    public int ResponseMessageType => MessageTypes.PreferencesResponse;
    public Task<PreferencesResponse> HandleAsync(PreferencesRequest request, RpcContext context, CancellationToken ct) =>
        Task.FromResult(TeamPrincipal.Current is not { } me ? new() { Ok = false } : request.Action switch {
            "get" => Team.Preferences.Get(me.UserId, request.Key), "set" => Team.Preferences.Set(me.UserId, request.Key, request.Json), _ => new() { Ok = false } });
}
public sealed class TeamContentHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<TeamContentRequest,TeamContentResponse>
{
    public int RequestMessageType => MessageTypes.TeamContentRequest;
    public int ResponseMessageType => MessageTypes.TeamContentResponse;
    public Task<TeamContentResponse> HandleAsync(TeamContentRequest request, RpcContext context, CancellationToken ct) =>
        Task.FromResult(TeamPrincipal.Current is not { } me ? new() { Ok = false } : Team.TeamContent.Act(me.UserId, request));
}
