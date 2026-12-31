using System;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (T065, contracts/ipc-team.md §4.1–§4.3): typed calls for the account and administration pages. An engine refusal
/// (the access guard's "You don't have permission to …", a session that ended) comes back as the reply's <c>Message</c>, so a
/// page shows the engine's words and never throws.
/// </summary>
public interface ITeamAdminClient
{
    Task<SessionListResponse> ListSessionsAsync(string? userId = null);

    Task<SessionEndResponse> EndSessionsAsync(string[] sessionIds, string? userId = null);

    Task<TeamStatusResponse> TeamStatusAsync();

    Task<TeamEnableResponse> EnableTeamAsync(TeamEnableRequest request);

    Task<TeamDisableResponse> DisableTeamAsync(string confirm);

    Task<UserAdminResponse> UsersAsync(UserAdminRequest request);

    Task<RoleAdminResponse> RolesAsync();

    /// <summary>Spec 048 (US4): create, update, copy or delete a custom role (roles.manage).</summary>
    Task<RoleAdminResponse> RoleActionAsync(RoleAdminRequest request);

    Task<TeamPolicyResponse> GetPolicyAsync();

    Task<TeamPolicyResponse> SetPolicyAsync(TeamPolicyDto policy);

    Task<DirectoryResponse> DirectoryAsync(bool includeDeleted = false);

    Task<AuditSearchResponse> AuditAsync(AuditSearchRequest request);

    Task<PreferencesResponse> PreferencesAsync(PreferencesRequest request);
    Task<TeamContentResponse> ContentAsync(TeamContentRequest request);
    Task<BackupResponse> BackupsAsync(BackupRequest request);

    /// <summary>Spec 048 (US5): list, read, create, change, test or delete a shared connection, or read or set its grants (connections.manage).</summary>
    Task<SharedConnectionAdminResponse> ConnectionsAsync(SharedConnectionAdminRequest request);
}

public static class BackupResponses
{
    /// <summary>
    /// UI test 2026-12-29, AD-3: the whole <c>Message</c> of a backup request without an answer; the page adds what it means.
    /// </summary>
    public const string AnswerLost = LostAnswer.Text;
}

public static class DirectoryResponses
{
    /// <summary>
    /// UI test 2026-12-29, AD-50: the answer really came from the engine. The Directory has no Ok flag; a real one always holds
    /// the built-in roles, so an empty one means the request was refused or did not arrive, not that there is nobody.
    /// </summary>
    public static bool WasRead(this DirectoryResponse directory) => directory.Users.Length > 0 || directory.Roles.Length > 0;
}

internal sealed class TeamAdminClient(IEngineBridge bridge) : ITeamAdminClient
{
    public Task<BackupResponse> BackupsAsync(BackupRequest request) =>
        Send(MessageTypes.BackupRequest, request, m => new BackupResponse { Ok = false, Message = m },
            BackupResponses.AnswerLost);
    public Task<PreferencesResponse> PreferencesAsync(PreferencesRequest request) =>
        Send(MessageTypes.PreferencesRequest, request, _ => new PreferencesResponse { Ok = false });
    public Task<TeamContentResponse> ContentAsync(TeamContentRequest request) =>
        Send(MessageTypes.TeamContentRequest, request, m => new TeamContentResponse { Ok = false, Message = m }, LostAnswer.OfContent(request.Action));

    public Task<AuditSearchResponse> AuditAsync(AuditSearchRequest request) =>
        Send(MessageTypes.AuditSearchRequest, request, m => new AuditSearchResponse { Message = m });

    public Task<SessionListResponse> ListSessionsAsync(string? userId = null) =>
        Send(MessageTypes.SessionListRequest, new SessionListRequest { UserId = userId }, m => new SessionListResponse { Ok = false, Message = m });

    public Task<SessionEndResponse> EndSessionsAsync(string[] sessionIds, string? userId = null) =>
        Send(MessageTypes.SessionEndRequest, new SessionEndRequest { SessionIds = sessionIds, UserId = userId }, m => new SessionEndResponse { Ok = false, Message = m },
            LostAnswer.OfSessions);

    public Task<TeamStatusResponse> TeamStatusAsync() =>
        Send(MessageTypes.TeamStatusRequest, new TeamStatusRequest(), _ => new TeamStatusResponse { Ok = false });

    public Task<TeamEnableResponse> EnableTeamAsync(TeamEnableRequest request) =>
        Send(MessageTypes.TeamEnableRequest, request, m => new TeamEnableResponse { Ok = false, Message = m, Problems = new[] { m } }, LostAnswer.OfTeamOn);

    public Task<TeamDisableResponse> DisableTeamAsync(string confirm) =>
        Send(MessageTypes.TeamDisableRequest, new TeamDisableRequest { Confirm = confirm }, m => new TeamDisableResponse { Ok = false, Message = m }, LostAnswer.OfTeamOff);

    public Task<UserAdminResponse> UsersAsync(UserAdminRequest request) =>
        Send(MessageTypes.UserAdminRequest, request, m => new UserAdminResponse { Ok = false, Message = m, Problems = new[] { m } }, LostAnswer.OfUser(request.Action));

    public Task<RoleAdminResponse> RolesAsync() =>
        Send(MessageTypes.RoleAdminRequest, new RoleAdminRequest { Action = RoleAdminActions.List }, m => new RoleAdminResponse { Ok = false, Message = m });

    public Task<RoleAdminResponse> RoleActionAsync(RoleAdminRequest request) =>
        Send(MessageTypes.RoleAdminRequest, request, m => new RoleAdminResponse { Ok = false, Message = m, Problems = new[] { m } }, LostAnswer.OfRole(request.Action));

    public Task<TeamPolicyResponse> GetPolicyAsync() =>
        Send(MessageTypes.TeamPolicyRequest, new TeamPolicyRequest { Action = "get" }, m => new TeamPolicyResponse { Ok = false, Problems = new[] { m } });

    public Task<TeamPolicyResponse> SetPolicyAsync(TeamPolicyDto policy) =>
        Send(MessageTypes.TeamPolicyRequest, new TeamPolicyRequest { Action = "set", Policy = policy }, m => new TeamPolicyResponse { Ok = false, Problems = new[] { m } },
            LostAnswer.OfPolicy);

    public Task<DirectoryResponse> DirectoryAsync(bool includeDeleted = false) =>
        Send(MessageTypes.DirectoryRequest, new DirectoryRequest { IncludeDeleted = includeDeleted }, _ => new DirectoryResponse());

    public Task<SharedConnectionAdminResponse> ConnectionsAsync(SharedConnectionAdminRequest request) =>
        Send(MessageTypes.SharedConnectionAdminRequest, request, m => new SharedConnectionAdminResponse { Ok = false, Message = m, Problems = new[] { m } },
            LostAnswer.OfConnection(request.Action));

    /// <param name="lost">What is said when the request was sent and no answer came (<see cref="LostAnswer"/>); null for one that changes nothing.</param>
    private async Task<TResponse> Send<TRequest, TResponse>(int type, TRequest request, Func<string, TResponse> refused, string? lost = null)
        where TRequest : class
        where TResponse : class
    {
        var sent = bridge.State == BridgeState.Open;
        try
        {
            return await bridge.SendAsync<TRequest, TResponse>(type, request, CancellationToken.None).ConfigureAwait(false)
                   ?? refused(lost ?? "The AKML server did not answer.");
        }
        catch (EngineRefusedException ex)
        {
            return refused(ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return refused(sent && lost != null && !LostAnswer.NeverSent(ex) ? lost : "Can't reach the AKML server.");
        }
    }
}
