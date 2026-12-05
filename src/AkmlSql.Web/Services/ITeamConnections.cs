using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using MessagePack;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 048 (T128, ipc-team.md §4.5, §4.7, FR-030, FR-031): the connections of the signed-in account in Team mode — the shared
/// connections granted to it (with its level and the allowed databases) and its personal connections, which live on the AKML
/// server and follow the account to any browser. No password ever comes back; one typed for a personal connection is sent once
/// and kept only with Remember. A <c>connectionRevoked</c> notice is raised as <see cref="Revoked"/>; a <c>permissionsChanged</c>
/// one reloads the list (a grant may have changed).
/// </summary>
public interface ITeamConnections
{
    /// <summary>The shared connections granted to the account, from the last <see cref="RefreshAsync"/>.</summary>
    IReadOnlyList<SharedConnectionSummaryDto> Shared { get; }

    /// <summary>The account's personal connections, from the last <see cref="RefreshAsync"/>.</summary>
    IReadOnlyList<PersonalConnectionDto> Personal { get; }

    /// <summary>The account holds <c>connections.personal</c>.</summary>
    bool CanAddPersonal { get; }

    /// <summary>The granted shared connection with this id, or null.</summary>
    SharedConnectionSummaryDto? FindShared(string? id);

    /// <summary>Reads the lists again; null when the engine could not be asked (the previous lists stay).</summary>
    Task<ConnectionsListResponse?> RefreshAsync();

    /// <summary>Adds, changes, removes a personal connection or forgets its password (<see cref="PersonalConnectionActions"/>).</summary>
    Task<PersonalConnectionResponse> SavePersonalAsync(string action, PersonalConnectionDto connection, string? password = null, bool remember = false);

    /// <summary>An administrator took away a shared connection these engine sessions used: the text to show, and the sessions.</summary>
    event Action<string, IReadOnlyList<string>>? Revoked;

    /// <summary>The lists changed.</summary>
    event Action? Changed;
}

internal sealed class TeamConnections : ITeamConnections, IDisposable
{
    private readonly IEngineBridge _bridge;
    private ConnectionsListResponse _last = new();

    public TeamConnections(IEngineBridge bridge)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _bridge.NotificationReceived += OnNotification;
    }

    public IReadOnlyList<SharedConnectionSummaryDto> Shared => _last.Shared;

    public IReadOnlyList<PersonalConnectionDto> Personal => _last.Personal;

    public bool CanAddPersonal => _last.CanAddPersonal;

    public event Action<string, IReadOnlyList<string>>? Revoked;

    public event Action? Changed;

    public SharedConnectionSummaryDto? FindShared(string? id) =>
        string.IsNullOrEmpty(id) ? null : _last.Shared.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.Ordinal));

    public async Task<ConnectionsListResponse?> RefreshAsync()
    {
        try
        {
            var reply = await _bridge.SendAsync<ConnectionsListRequest, ConnectionsListResponse>(MessageTypes.ConnectionsListRequest,
                new ConnectionsListRequest(), CancellationToken.None).ConfigureAwait(false);
            if (reply == null) return null;
            _last = reply;
            Changed?.Invoke();
            return reply;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or EngineRefusedException)
        {
            return null;
        }
    }

    public async Task<PersonalConnectionResponse> SavePersonalAsync(string action, PersonalConnectionDto connection, string? password = null, bool remember = false)
    {
        try
        {
            var reply = await _bridge.SendAsync<PersonalConnectionRequest, PersonalConnectionResponse>(MessageTypes.PersonalConnectionRequest,
                new PersonalConnectionRequest
                {
                    Action = action, Connection = connection, Password = string.IsNullOrEmpty(password) ? null : password, Remember = remember,
                }, CancellationToken.None).ConfigureAwait(false)
                ?? (action == PersonalConnectionActions.Import
                    ? throw new InvalidOperationException("The AKML server did not answer.")
                    : new PersonalConnectionResponse { Ok = false, Problems = new[] { "The AKML server did not answer." } });
            if (reply.Ok) await RefreshAsync().ConfigureAwait(false);
            return reply;
        }
        catch (EngineRefusedException ex) when (action != PersonalConnectionActions.Import)
        {
            return new PersonalConnectionResponse { Ok = false, Problems = new[] { ex.Message } };
        }
        catch (Exception ex) when (action != PersonalConnectionActions.Import && ex is (InvalidOperationException or OperationCanceledException))
        {
            return new PersonalConnectionResponse { Ok = false, Problems = new[] { "Can't reach the AKML server." } };
        }
    }

    private void OnNotification(RpcMessage message)
    {
        if (message.MessageType != MessageTypes.AccountNotice || message.Payload == null) return;
        AccountNoticeMessage notice;
        try { notice = MessagePackSerializer.Deserialize<AccountNoticeMessage>(message.Payload); }
        catch (MessagePackSerializationException) { return; }

        switch (notice.Kind)
        {
            case AccountNoticeKinds.ConnectionRevoked:
                Revoked?.Invoke(notice.Text ?? "Your access to this connection was removed.", notice.SessionIds ?? Array.Empty<string>());
                _ = RefreshAsync();
                break;
            case AccountNoticeKinds.PermissionsChanged:
                _ = RefreshAsync();
                break;
        }
    }

    public void Dispose() => _bridge.NotificationReceived -= OnNotification;
}
