using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Pairing;
using MessagePack;

namespace AkmlSql.Engine.Team.Sessions;

/// <summary>
/// Spec 048 (T055, contracts/ipc-team.md §4.7): sends a user's open browsers an <c>AccountNotice</c> (277, request id 0) —
/// their permissions changed, a grant their tabs used was revoked, or their session is about to end.
/// </summary>
public sealed class TeamNotifier
{
    private readonly Func<string, RpcMessage, int> _notify;

    /// <param name="notify">Sends to every connection of a user; <see cref="BridgeConnection.NotifyUser"/> by default.</param>
    public TeamNotifier(Func<string, RpcMessage, int>? notify = null) => _notify = notify ?? BridgeConnection.NotifyUser;

    /// <summary>Sends the notice to every open connection of <paramref name="userId"/>; returns how many it reached.</summary>
    public int Notify(string userId, string kind, string? text = null, IReadOnlyList<string>? sessionIds = null)
    {
        if (string.IsNullOrEmpty(userId)) return 0;
        return _notify(userId, Frame(kind, text, sessionIds));
    }

    internal static RpcMessage Frame(string kind, string? text, IReadOnlyList<string>? sessionIds = null) => new()
    {
        MessageType = MessageTypes.AccountNotice,
        RequestId = 0,
        Payload = MessagePackSerializer.Serialize(new AccountNoticeMessage
        {
            Kind = kind,
            Text = text,
            SessionIds = sessionIds?.ToArray() ?? Array.Empty<string>(),
        }),
    };

    public int PermissionsChanged(string userId) => Notify(userId, AccountNoticeKinds.PermissionsChanged);

    public int ConnectionRevoked(string userId, string text, IReadOnlyList<string> engineSessionIds) =>
        Notify(userId, AccountNoticeKinds.ConnectionRevoked, text, engineSessionIds);
}
