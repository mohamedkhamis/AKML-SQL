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
/// Spec 048 (T061, data-model §1.2): <c>TeamPolicy</c> (255). <c>get</c> for any administrator permission (the guard),
/// <c>set</c> for <c>team.manage</c>. Every field has a range; a stale row version is a conflict.
/// </summary>
public sealed class TeamPolicyHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<TeamPolicyRequest, TeamPolicyResponse>
{
    public int RequestMessageType => MessageTypes.TeamPolicyRequest;
    public int ResponseMessageType => MessageTypes.TeamPolicyResponse;

    public Task<TeamPolicyResponse> HandleAsync(TeamPolicyRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new TeamPolicyResponse { Ok = false, Problems = new[] { NotSignedInText } });
        if (request.Action != "set") return Task.FromResult(new TeamPolicyResponse { Ok = true, Policy = Team.Policy.Get() });

        if (!Holds(me.UserId, TeamPermissions.TeamManage))
            return Task.FromResult(new TeamPolicyResponse { Ok = false, Problems = new[] { NoPermissionText("change the Team policy") }, Policy = Team.Policy.Get() });
        if (request.Policy == null)
            return Task.FromResult(new TeamPolicyResponse { Ok = false, Problems = new[] { "No policy was sent." }, Policy = Team.Policy.Get() });

        var before = Team.Policy.Get();
        var (ok, problems, conflict, now) = Team.Policy.Set(request.Policy);
        if (ok)
        {
            Team.Audit.Write(new AuditEvent
            {
                Event = AuditEvents.PolicyChanged,
                Outcome = AuditOutcomes.Succeeded,
                UserId = me.UserId,
                Details = JsonSerializer.Serialize(new { before, after = now }),
            });
            // Shorter timeouts end sessions at the next sweep (data-model §1.2); run it now.
            Team.Sessions.Sweep();
        }
        return Task.FromResult(new TeamPolicyResponse { Ok = ok, Problems = problems.ToArray(), Conflict = conflict, Policy = now });
    }
}
