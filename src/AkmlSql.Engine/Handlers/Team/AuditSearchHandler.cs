using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>
/// Spec 048 (ipc-team.md §4.3, authorization.md §3): <c>AuditSearch</c> (259), for <c>activity.review</c>. The access guard
/// refuses everyone else before this runs; the handler checks again before it reads an entry — a signed-in user of a Team
/// mode that is on, holding the permission — so the audit log never depends on the guard alone.
/// </summary>
public sealed class AuditSearchHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<AuditSearchRequest, AuditSearchResponse>
{
    public int RequestMessageType => MessageTypes.AuditSearchRequest;
    public int ResponseMessageType => MessageTypes.AuditSearchResponse;
    public Task<AuditSearchResponse> HandleAsync(AuditSearchRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new AuditSearchResponse { Message = NotSignedInReason });
        if (!Holds(me.UserId, TeamPermissions.ActivityReview))
            return Task.FromResult(new AuditSearchResponse { Message = NoPermissionText("review activity") });
        if (Team.Audit is not AuditLog log) return Task.FromResult(new AuditSearchResponse { Message = "The audit log is unavailable." });
        var result = log.Search(request);
        if (request.ForExport && request.Offset == 0 && request.SnapshotId == null)
            log.Write(new() { Event = AuditEvents.AuditExported, Outcome = AuditOutcomes.Succeeded, UserId = me.UserId,
                Details = System.Text.Json.JsonSerializer.Serialize(new { request.UserId, request.Events, request.ConnectionName, request.FromUtc, request.ToUtc, request.Text, request.FailedOnly, result.Total, result.SnapshotId }) });
        return Task.FromResult(result);
    }
}
