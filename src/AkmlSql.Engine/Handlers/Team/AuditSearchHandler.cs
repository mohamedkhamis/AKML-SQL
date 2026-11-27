using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>activity.review, enforced by the router before reading the audit.</summary>
public sealed class AuditSearchHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<AuditSearchRequest, AuditSearchResponse>
{
    public int RequestMessageType => MessageTypes.AuditSearchRequest;
    public int ResponseMessageType => MessageTypes.AuditSearchResponse;
    public Task<AuditSearchResponse> HandleAsync(AuditSearchRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (Team.Audit is not AuditLog log) return Task.FromResult(new AuditSearchResponse { Message = "The audit log is unavailable." });
        var result = log.Search(request);
        if (request.ForExport && request.Offset == 0 && request.SnapshotId == null)
            log.Write(new() { Event = AuditEvents.AuditExported, Outcome = AuditOutcomes.Succeeded, UserId = TeamPrincipal.Current?.UserId,
                Details = System.Text.Json.JsonSerializer.Serialize(new { request.UserId, request.Events, request.ConnectionName, request.FromUtc, request.ToUtc, request.Text, result.Total, result.SnapshotId }) });
        return Task.FromResult(result);
    }
}
