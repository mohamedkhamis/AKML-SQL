using AkmlSql.Engine.Pairing;

namespace AkmlSql.Engine.Team.Sessions;

/// <summary>
/// Spec 048 (T025, data-model §1.1 "Who a bridge request acts for"): the account a bridge request acts for and, in Team
/// mode, the sign-in session it came through. With Team mode <c>never</c> or <c>off</c> every browser acts for
/// <see cref="Owner"/>, bound at the handshake; with Team mode <c>on</c> it is the signed-in user. A named-pipe request (SSMS)
/// acts for nobody: <see cref="Current"/> is null.
/// </summary>
public sealed record TeamPrincipal(string UserId, string? SessionId)
{
    /// <summary>The owner: the fixed user id <c>owner</c>, with no sign-in session.</summary>
    public static TeamPrincipal Owner { get; } = new(TeamStore.OwnerUserId, null);

    /// <summary>The principal of the bridge connection this request came through; null outside the bridge or before it is bound.</summary>
    public static TeamPrincipal? Current => BridgeConnection.CurrentPrincipal;

    public bool IsOwner => string.Equals(UserId, TeamStore.OwnerUserId, StringComparison.Ordinal);
}
