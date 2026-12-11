using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>
/// Spec 048 (T123, ipc-team.md §4.5, FR-030, FR-031): <c>ConnectionsList</c> (267) — the shared connections granted to the
/// signed-in account, each with its level, and its personal connections. No password, and no login of a shared connection.
/// </summary>
public sealed class ConnectionsListHandler(TeamServices team)
    : TeamHandlerBase(team), IRpcRequestHandler<ConnectionsListRequest, ConnectionsListResponse>
{
    public int RequestMessageType => MessageTypes.ConnectionsListRequest;
    public int ResponseMessageType => MessageTypes.ConnectionsListResponse;

    public Task<ConnectionsListResponse> HandleAsync(ConnectionsListRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new ConnectionsListResponse());
        var connections = Team.Connections;
        var shared = connections.Shared.LevelsFor(me.UserId)
            .Select(kv => (Record: connections.Shared.Get(kv.Key), Level: kv.Value))
            .Where(x => x.Record != null)
            .OrderBy(x => x.Record!.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => new SharedConnectionSummaryDto
            {
                Id = x.Record!.Id,
                Name = x.Record.Name,
                Kind = x.Record.Kind,
                Server = x.Record.Port is { } port ? $"{x.Record.Server},{port}" : x.Record.Server,
                DefaultDatabase = x.Record.DefaultDatabase,
                AllowedDatabases = x.Record.AllowedDatabases.ToArray(),
                Level = x.Level,
                UsesEngineWindowsAccount = x.Record.UsesEngineWindowsAccount,
            })
            .ToArray();
        return Task.FromResult(new ConnectionsListResponse
        {
            Shared = shared,
            Personal = connections.Personal.List(me.UserId).Select(c => c.ToDto()).ToArray(),
            CanAddPersonal = Holds(me.UserId, TeamPermissions.ConnectionsPersonal),
        });
    }
}

/// <summary>
/// Spec 048 (T123, ipc-team.md §4.5, FR-031): <c>PersonalConnection</c> (269). Adding and changing need
/// <c>connections.personal</c>; removing a connection and forgetting its password are always allowed for the account's own
/// rows. Another account's id is simply not there. The password is write-only and kept only with <c>Remember</c>.
/// </summary>
public sealed class PersonalConnectionHandler(TeamServices team)
    : TeamHandlerBase(team), IRpcRequestHandler<PersonalConnectionRequest, PersonalConnectionResponse>
{
    public int RequestMessageType => MessageTypes.PersonalConnectionRequest;
    public int ResponseMessageType => MessageTypes.PersonalConnectionResponse;

    public Task<PersonalConnectionResponse> HandleAsync(PersonalConnectionRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(Refused(NotSignedInText));
        var store = Team.Connections.Personal;
        var id = request.Connection?.Id ?? string.Empty;

        PersonalResult result;
        switch (request.Action)
        {
            case PersonalConnectionActions.Remove:
                result = store.Remove(me.UserId, id);
                break;
            case PersonalConnectionActions.ForgetPassword:
                result = store.ForgetPassword(me.UserId, id, request.Connection?.RowVersion is > 0 ? request.Connection.RowVersion : null);
                break;
            case PersonalConnectionActions.Add or PersonalConnectionActions.Update or PersonalConnectionActions.Import:
                if (!Holds(me.UserId, TeamPermissions.ConnectionsPersonal)) return Task.FromResult(Refused(ConnectionTexts.NeedsPersonal));
                if (request.Connection == null) return Task.FromResult(Refused(ConnectionTexts.NotFound));
                if (request.Action == PersonalConnectionActions.Import)
                {
                    if (!Guid.TryParseExact(id, "N", out var importId)) return Task.FromResult(Refused("Invalid import identifier."));
                    result = store.Add(me.UserId, request.Connection, null, false, importId);
                    break;
                }
                result = request.Action == PersonalConnectionActions.Add
                    ? store.Add(me.UserId, request.Connection, request.Password, request.Remember)
                    : store.Update(me.UserId, request.Connection, request.Password, request.Remember);
                break;
            default:
                return Task.FromResult(Refused("Unknown action."));
        }

        return Task.FromResult(result.Ok
            ? new PersonalConnectionResponse { Ok = true, Connection = result.Connection?.ToDto() }
            : Refused(result.Message ?? ConnectionTexts.NotFound, result.Problems.ToArray()));
    }

    private static PersonalConnectionResponse Refused(string message, string[]? problems = null) =>
        new() { Ok = false, Problems = problems is { Length: > 0 } ? problems : new[] { message } };
}
