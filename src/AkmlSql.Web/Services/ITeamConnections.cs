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

    /// <summary>UI test 2026-12-29, LN-3: the server has given the lists since the account signed in; until then they say nothing.</summary>
    bool Listed => false;

    /// <summary>The granted shared connection with this id, or null.</summary>
    SharedConnectionSummaryDto? FindShared(string? id);

    /// <summary>Reads the lists again; null when the engine could not be asked (the previous lists stay).</summary>
    Task<ConnectionsListResponse?> RefreshAsync();

    /// <summary>Adds, changes, removes a personal connection or forgets its password (<see cref="PersonalConnectionActions"/>).</summary>
    Task<PersonalConnectionResponse> SavePersonalAsync(string action, PersonalConnectionDto connection, string? password = null, bool remember = false);

    /// <summary>
    /// UI test 2026-12-29, LN-1: set while a change of an own connection was sent and nobody heard what became of it (the connection to the
    /// server broke). The list is read again when the connection is back, and this then says whether the change was made.
    /// </summary>
    Task<PersonalChangeOutcome>? Unsettled => null;

    /// <summary>An administrator took away a shared connection these engine sessions used: the text to show, and the sessions.</summary>
    event Action<string, IReadOnlyList<string>>? Revoked;

    /// <summary>The lists changed.</summary>
    event Action? Changed;
}

/// <param name="Now">The connection as it is saved now; null when there is none.</param>
public sealed record PersonalChangeOutcome(bool Made, PersonalConnectionDto? Now);

/// <summary>LN-1: a change of an own connection that was sent and got no answer. The message says what may have happened, and
/// <paramref name="settled"/> what did, once the list could be read again.</summary>
internal sealed class UnsettledChangeException(string message, Task<PersonalChangeOutcome> settled) : InvalidOperationException(message)
{
    public Task<PersonalChangeOutcome> Settled { get; } = settled;
}

internal sealed class TeamConnections : ITeamConnections, IDisposable
{
    /// <summary>A change without an answer. <paramref name="Known"/>: the own connections there were before it.</summary>
    private sealed record LostChange(string Action, PersonalConnectionDto Asked, IReadOnlySet<string> Known)
    {
        public TaskCompletionSource<PersonalChangeOutcome> Settled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private readonly IEngineBridge _bridge;
    private LostChange? _lost;
    private bool _readFailed;
    private ConnectionsListResponse _last = new();

    public TeamConnections(IEngineBridge bridge)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _bridge.NotificationReceived += OnNotification;
        _bridge.StateChanged += OnBridgeChanged;
    }

    public Task<PersonalChangeOutcome>? Unsettled => _lost?.Settled.Task;

    /// <summary>LN-1 and LN-3: a list that could not be read, or that a lost change left in doubt, is read again when the connection is back.</summary>
    private void OnBridgeChanged(BridgeState state)
    {
        if (state == BridgeState.SignInRequired) Listed = false;   // the next account's lists are others
        if (state == BridgeState.Open && (_readFailed || _lost != null)) _ = RefreshAsync();
    }

    public IReadOnlyList<SharedConnectionSummaryDto> Shared => _last.Shared;

    public IReadOnlyList<PersonalConnectionDto> Personal => _last.Personal;

    public bool CanAddPersonal => _last.CanAddPersonal;

    public bool Listed { get; private set; }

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
            _readFailed = reply == null;
            if (reply == null) return null;
            _last = reply;
            Listed = true;
            Changed?.Invoke();
            Settle();
            return reply;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException or EngineRefusedException)
        {
            _readFailed = ex is not EngineRefusedException;
            return null;
        }
    }

    /// <summary>What the list that was just read says about the change nobody heard of.</summary>
    private void Settle()
    {
        if (_lost is not { } lost) return;
        _lost = null;
        var now = lost.Action == PersonalConnectionActions.Add
            ? Personal.FirstOrDefault(p => !lost.Known.Contains(p.Id) && TeamSavedSqlConnectionStore.SameDefinition(p, lost.Asked))
            : Personal.FirstOrDefault(p => p.Id == lost.Asked.Id);
        var made = lost.Action switch
        {
            PersonalConnectionActions.Remove => now == null,
            PersonalConnectionActions.Update => now != null && now.RowVersion != lost.Asked.RowVersion && TeamSavedSqlConnectionStore.SameDefinition(now, lost.Asked),
            _ => now != null,
        };
        lost.Settled.TrySetResult(new PersonalChangeOutcome(made, now));
    }

    /// <summary>
    /// LN-1: a save pressed again before anybody knows what became of the first one finds that out, and goes on with the connection the first
    /// one made: there are not two of them, and it is not "changed in another window". False: the server cannot be asked.
    /// </summary>
    private async Task<bool> GoOnFromAsync(LostChange lost, PersonalConnectionRequest request)
    {
        if (await RefreshAsync().ConfigureAwait(false) == null) return false;
        if (await lost.Settled.Task.ConfigureAwait(false) is not { Made: true, Now: { } now }) return true;
        if (lost.Action == PersonalConnectionActions.Add && request.Action == PersonalConnectionActions.Add
            && string.Equals(now.Name, request.Connection.Name.Trim(), StringComparison.Ordinal))
        {
            request.Action = PersonalConnectionActions.Update;
            request.Connection.Id = now.Id;
            request.Connection.RowVersion = now.RowVersion;
        }
        else if (lost.Action == PersonalConnectionActions.Update && request.Connection.Id == now.Id && request.Connection.RowVersion == lost.Asked.RowVersion)
        {
            request.Connection.RowVersion = now.RowVersion;
        }
        return true;
    }

    public async Task<PersonalConnectionResponse> SavePersonalAsync(string action, PersonalConnectionDto connection, string? password = null, bool remember = false)
    {
        var request = new PersonalConnectionRequest
        {
            Action = action, Connection = connection, Password = string.IsNullOrEmpty(password) ? null : password, Remember = remember,
        };
        if (_lost is { } earlier && action != PersonalConnectionActions.Import && !await GoOnFromAsync(earlier, request).ConfigureAwait(false))
            return new PersonalConnectionResponse
            {
                Ok = false,
                Problems = new[] { action == earlier.Action && (action == PersonalConnectionActions.Add ? connection.Name == earlier.Asked.Name : connection.Id == earlier.Asked.Id) ? LostAnswer.OfOwnConnection(action) : "Can't reach the AKML server." },
            };
        var open = _bridge.State == BridgeState.Open;
        try
        {
            var reply = await _bridge.SendAsync<PersonalConnectionRequest, PersonalConnectionResponse>(MessageTypes.PersonalConnectionRequest,
                request, CancellationToken.None).ConfigureAwait(false)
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
            if (open && !LostAnswer.NeverSent(ex))
            {
                // A forgotten password is asked about where it is forgotten (TeamSavedSqlConnectionStore.ForgetPasswordAsync).
                if (request.Action is PersonalConnectionActions.Add or PersonalConnectionActions.Update or PersonalConnectionActions.Remove)
                    _lost = new LostChange(request.Action, request.Connection, Personal.Select(p => p.Id).ToHashSet());
                return new PersonalConnectionResponse { Ok = false, Problems = new[] { LostAnswer.OfOwnConnection(request.Action) } };
            }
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

    public void Dispose()
    {
        _bridge.NotificationReceived -= OnNotification;
        _bridge.StateChanged -= OnBridgeChanged;
    }
}
