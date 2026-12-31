using System.Text.Json;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>
/// Spec 048 (T123, ipc-team.md §4.3, FR-027–FR-030): <c>SharedConnectionAdmin</c> (253), for <c>connections.manage</c>. The
/// stored password is write-only: no reply carries it (only <c>HasPassword</c>), an update without a new one keeps it, a
/// <c>test</c> uses it only for the server, port and login it was stored for (<see cref="RetypePasswordText"/> otherwise), and
/// the audit entries say only whether it was replaced. Changing the grants or deleting a connection disconnects, within the call,
/// the engine sessions of the users who lost it and tells them why (<c>connectionRevoked</c>); everyone whose grants changed
/// is told to refresh (<c>permissionsChanged</c>).
/// </summary>
public sealed class SharedConnectionAdminHandler(TeamServices team)
    : TeamHandlerBase(team), IRpcRequestHandler<SharedConnectionAdminRequest, SharedConnectionAdminResponse>
{
    public int RequestMessageType => MessageTypes.SharedConnectionAdminRequest;
    public int ResponseMessageType => MessageTypes.SharedConnectionAdminResponse;

    /// <summary>What <c>test</c> answers when the form names another kind, server, port, login or encryption setting than the stored one and no password was typed.</summary>
    public const string RetypePasswordText = "Type the password again to test a changed server, port, login or encryption setting.";

    private SharedConnectionStore Store => Team.Connections.Shared;

    public async Task<SharedConnectionAdminResponse> HandleAsync(SharedConnectionAdminRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return new SharedConnectionAdminResponse { Ok = false, Message = NotSignedInText };
        if (!Holds(me.UserId, TeamPermissions.ConnectionsManage))
            return new SharedConnectionAdminResponse { Ok = false, Message = NoPermissionText("manage shared connections") };

        switch (request.Action)
        {
            case SharedConnectionAdminActions.List:
                return new SharedConnectionAdminResponse { Ok = true, Connections = Store.List().Select(c => c.ToDto()).ToArray() };

            case SharedConnectionAdminActions.Get:
            {
                var record = Store.Get(request.ConnectionId ?? string.Empty);
                return record == null ? Refused(ConnectionTexts.NotFound) : WithGrants(record.Id, record);
            }

            case SharedConnectionAdminActions.GetGrants:
                return Store.Get(request.ConnectionId ?? string.Empty) == null
                    ? Refused(ConnectionTexts.NotFound)
                    : WithGrants(request.ConnectionId!);

            case SharedConnectionAdminActions.Test:
            {
                var dto = request.Connection ?? Store.Get(request.ConnectionId ?? string.Empty)?.ToDto();
                if (dto == null) return Refused(ConnectionTexts.NotFound);
                // FR-027: the stored password goes only where it was stored for. A form that names another server, port,
                // login or kind is tested with a password typed for it (the resolver would take the stored one of the form's id).
                // A form without an id has no stored password to use (and the store reads any row for a null id).
                var wouldUseStored = !string.IsNullOrEmpty(dto.Id) && string.IsNullOrEmpty(request.NewPassword)
                                     && dto.AuthMode != SharedConnectionAuthModes.EngineWindows;
                if (wouldUseStored)
                {
                    // UI test 2026-12-29 (AD-10): a form from before someone else's change is not a form its user changed.
                    if (Store.Get(dto.Id) is not { } stored) return Refused(ConnectionTexts.NotFound);
                    if (stored.RowVersion != dto.RowVersion) return Reply(ConnectionResult.ConflictResult());
                    if (stored.HasPassword && !SharedConnectionStore.SameEndpoint(stored, dto)) return Refused(RetypePasswordText);
                }
                var test = await Team.Connections.Resolver.TestAsync(dto, request.NewPassword, ct).ConfigureAwait(false);
                return new SharedConnectionAdminResponse { Ok = test.Ok, Test = test, Message = test.Ok ? null : test.Message };
            }

            case SharedConnectionAdminActions.Create:
            {
                if (request.Connection == null) return Refused(ConnectionTexts.NotFound);
                var result = Store.Create(request.Connection, request.NewPassword);
                Audit(me.UserId, AuditEvents.ConnectionCreated, result, before: null, passwordReplaced: !string.IsNullOrEmpty(request.NewPassword));
                return Reply(result);
            }

            case SharedConnectionAdminActions.Update:
            {
                if (request.Connection == null) return Refused(ConnectionTexts.NotFound);
                if (!string.IsNullOrEmpty(request.ConnectionId)) request.Connection.Id = request.ConnectionId!;
                var before = Store.Get(request.Connection.Id);
                var result = Store.Update(request.Connection, request.NewPassword);
                Audit(me.UserId, AuditEvents.ConnectionUpdated, result, before, passwordReplaced: result.Ok && !string.IsNullOrEmpty(request.NewPassword),
                    targetId: request.Connection.Id);
                if (result.Ok) Team.Connections.Recheck(connectionId: request.Connection.Id);
                return Reply(result);
            }

            case SharedConnectionAdminActions.Delete:
            {
                var id = request.ConnectionId ?? string.Empty;
                var before = Store.Get(id);
                var holders = before == null ? Array.Empty<string>() : Store.HoldersOf(id);
                var result = Store.Delete(id);
                Audit(me.UserId, AuditEvents.ConnectionDeleted, result, before, passwordReplaced: false, targetId: id);
                if (result.Ok)
                {
                    Team.Connections.Recheck(connectionId: id);
                    foreach (var userId in holders) Team.Notifier.PermissionsChanged(userId);
                }
                return Reply(result);
            }

            case SharedConnectionAdminActions.SetGrants:
            {
                var id = request.ConnectionId ?? string.Empty;
                var beforeGrants = Store.Get(id) == null ? Array.Empty<ConnectionGrantDto>() : Store.Grants(id).ToArray();
                var holdersBefore = Store.Get(id) == null ? Array.Empty<string>() : Store.HoldersOf(id);
                var result = Store.SetGrants(id, request.Grants ?? Array.Empty<ConnectionGrantDto>(), request.GrantsVersion);
                Team.Audit.Write(new AuditEvent
                {
                    Event = AuditEvents.ConnectionGrantsChanged,
                    Outcome = result.Ok ? AuditOutcomes.Succeeded : AuditOutcomes.Refused,
                    UserId = me.UserId,
                    Target = "connection:" + id,
                    ConnectionName = result.Connection?.Name,
                    Details = JsonSerializer.Serialize(new
                    {
                        before = beforeGrants.Select(Grant),
                        after = result.Ok ? Store.Grants(id).Select(Grant) : null,
                        reason = result.Ok ? null : result.Message,
                    }),
                });
                if (!result.Ok) return Reply(result);

                // FR-030: who lost it is disconnected and told within the call; everyone whose grants changed refreshes.
                Team.Connections.Recheck(connectionId: id);
                foreach (var userId in holdersBefore.Union(Store.HoldersOf(id), StringComparer.Ordinal)) Team.Notifier.PermissionsChanged(userId);
                return WithGrants(id, result.Connection);
            }

            default:
                return Refused("Unknown action.");
        }
    }

    /// <summary>The connection's grants with the version of that very list (UI test 2026-12-29, AD-8).</summary>
    private SharedConnectionAdminResponse WithGrants(string id, SharedConnectionRecord? connection = null)
    {
        var grants = Store.Grants(id).ToArray();
        return new SharedConnectionAdminResponse
        {
            Ok = true, Grants = grants, GrantsVersion = GrantList.Version(grants),
            Connections = connection == null ? Array.Empty<SharedConnectionDto>() : new[] { connection.ToDto() },
        };
    }

    private static object Grant(ConnectionGrantDto g) => new { type = g.PrincipalType, id = g.PrincipalId, level = g.Level };

    private static object? Definition(SharedConnectionRecord? c) => c == null ? null : new
    {
        c.Name, c.Kind, c.Server, c.Port, c.DefaultDatabase, c.AllowedDatabases, c.AuthMode, c.Login, c.HasPassword,
        options = c.Options.ToJson(),
    };

    private void Audit(string actor, string auditEvent, ConnectionResult result, SharedConnectionRecord? before, bool passwordReplaced, string? targetId = null) =>
        Team.Audit.Write(new AuditEvent
        {
            Event = auditEvent,
            Outcome = result.Ok ? AuditOutcomes.Succeeded : AuditOutcomes.Refused,
            UserId = actor,
            Target = "connection:" + (result.Connection?.Id ?? targetId ?? before?.Id),
            ConnectionName = result.Connection?.Name ?? before?.Name,
            Server = result.Connection?.Server ?? before?.Server,
            // Never the password: only whether a new one was stored.
            Details = JsonSerializer.Serialize(new
            {
                before = Definition(before),
                after = Definition(result.Connection),
                credentialsReplaced = passwordReplaced,
                reason = result.Ok ? null : result.Message,
            }),
        });

    private static SharedConnectionAdminResponse Reply(ConnectionResult result) => result.Ok
        ? new SharedConnectionAdminResponse
        {
            Ok = true,
            Connections = result.Connection == null ? Array.Empty<SharedConnectionDto>() : new[] { result.Connection.ToDto() },
        }
        : new SharedConnectionAdminResponse
        {
            Ok = false, Problems = result.Problems.ToArray(), Conflict = result.Conflict, Message = result.Message,
        };

    private static SharedConnectionAdminResponse Refused(string message) =>
        new() { Ok = false, Message = message, Problems = new[] { message } };
}
