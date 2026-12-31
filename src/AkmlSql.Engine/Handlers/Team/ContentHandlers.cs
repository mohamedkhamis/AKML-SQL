using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>Spec 048 (US8): <c>Preferences</c> (271) — the signed-in user's own settings document; nobody's while Team mode is not on.</summary>
public sealed class PreferencesHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<PreferencesRequest,PreferencesResponse>
{
    public int RequestMessageType => MessageTypes.PreferencesRequest;
    public int ResponseMessageType => MessageTypes.PreferencesResponse;
    public Task<PreferencesResponse> HandleAsync(PreferencesRequest request, RpcContext context, CancellationToken ct) =>
        Task.FromResult(SignedIn is not { } me ? new() { Ok = false } : request.Action switch {
            "get" => Team.Preferences.Get(me.UserId, request.Key), "set" => Team.Preferences.Set(me.UserId, request.Key, request.Json, request.Patch), _ => new() { Ok = false } });
}
/// <summary>Spec 048 (US8): <c>TeamContent</c> (273) — the team's styles and snippets, for a signed-in user (publishing: <c>team.publish</c>).</summary>
public sealed class TeamContentHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<TeamContentRequest,TeamContentResponse>
{
    public int RequestMessageType => MessageTypes.TeamContentRequest;
    public int ResponseMessageType => MessageTypes.TeamContentResponse;
    public Task<TeamContentResponse> HandleAsync(TeamContentRequest request, RpcContext context, CancellationToken ct) =>
        Task.FromResult(SignedIn is not { } me ? new() { Ok = false, Message = NotSignedInReason } : Team.TeamContent.Act(me.UserId, request));
}
