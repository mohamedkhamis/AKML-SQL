using AkmlSql.Core.Ipc;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Sessions;
using Serilog;

namespace AkmlSql.Engine.Team.Access;

/// <summary>Whether a sign-in session may still be used, and if not, why it ended (data-model §1.5).</summary>
public readonly record struct SignInSessionCheck(bool IsValid, string? EndReason)
{
    public static SignInSessionCheck ValidSession { get; } = new(true, null);

    public static SignInSessionCheck Ended(string reason) => new(false, reason);
}

/// <summary>
/// Spec 048: tells the access guard whether a principal's sign-in session is valid. <c>TeamSessions</c> (US1) answers from
/// memory; <see cref="StoreSessionCheck"/> reads the store.
/// </summary>
public interface ISignInSessionCheck
{
    SignInSessionCheck Check(string sessionId, string userId);

    /// <summary>
    /// The same for a request that is no activity (<paramref name="isActivity"/> false): it does not keep the session from going
    /// idle (UI test 2026-12-29, SI-21).
    /// </summary>
    SignInSessionCheck Check(string sessionId, string userId, bool isActivity) => Check(sessionId, userId);
}

/// <summary>
/// Spec 048 (T030, contracts/authorization.md §1): the access guard, asked by <see cref="RpcRouter"/> before every handler
/// (and before the dialect guard). It refuses nothing that did not come over the bridge.
/// <para>
/// With Team mode <b>not</b> on (never activated, or off) it refuses the requests that exist only for Team mode
/// (<see cref="TeamAccessRule.TeamOnly"/>) with <see cref="TeamModeOffText"/> — whoever asks, and before anything reads the
/// store — and lets every other request through as before Team mode existed (authorization.md, introduction), except on a
/// connection that still carries a Team sign-in session: that one is refused and closed with "team mode turned off" (review R06).
/// </para>
/// <para>
/// With Team mode on, in order: the connection's principal must have a valid sign-in session (otherwise the session-ended
/// text, and the connection is closed with <c>1008 session ended: {reason}</c>); while a password change is due only
/// sign-out, account and password change pass; and the message type's <see cref="TeamAccessMap"/> rule must allow the call.
/// A type with no rule is refused.
/// </para>
/// Refusals change nothing and are logged at Information.
/// </summary>
public sealed class AccessGuard
{
    public const string SessionEndedText = TeamAccessTexts.SessionEnded;
    public const string PasswordChangeDueText = PasswordChangeTexts.Due;
    public const string NotInTeamModeText = "This isn't available while Team mode is on.";
    public const string NoRuleText = "You don't have permission to do this. Ask an administrator.";

    /// <summary>What a Team-only request answers while Team mode is never activated or off (authorization.md, introduction).</summary>
    public const string TeamModeOffText = "Team mode is off.";

    private readonly Func<bool> _isTeamOn;
    private readonly ISignInSessionCheck _sessions;
    private readonly ITeamPermissionSource _permissions;
    private readonly Func<bool> _isBridgeRequest;
    private readonly Func<TeamPrincipal?> _currentPrincipal;
    private readonly Action<string> _closeCurrent;
    private readonly Func<string, bool> _ownsSharedFolder;

    public AccessGuard(
        Func<bool> isTeamOn,
        ISignInSessionCheck sessions,
        ITeamPermissionSource permissions,
        Func<bool>? isBridgeRequest = null,
        Func<TeamPrincipal?>? currentPrincipal = null,
        Action<string>? closeCurrent = null,
        Func<string, bool>? ownsSharedFolder = null)
    {
        _isTeamOn = isTeamOn ?? throw new ArgumentNullException(nameof(isTeamOn));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _isBridgeRequest = isBridgeRequest ?? (() => BridgeConnection.Current != null);
        _currentPrincipal = currentPrincipal ?? (() => TeamPrincipal.Current);
        _closeCurrent = closeCurrent ?? (reason => BridgeConnection.CloseCurrent(reason));
        _ownsSharedFolder = ownsSharedFolder ?? (_ => false);
    }

    /// <summary>The guard over an engine's Team services.</summary>
    public static AccessGuard For(TeamServices team) =>
        new(() => team.Mode.IsOn, team.SessionCheck, team.Permissions, ownsSharedFolder: team.Library.OwnsSharedRoot);

    /// <summary>The router's hook.</summary>
    public RpcMessage? Check(RpcMessage msg, RpcContext ctx) => Check(msg);

    /// <summary>Returns the refusal envelope, or null to let the request through.</summary>
    public RpcMessage? Check(RpcMessage msg)
    {
        if (msg == null) throw new ArgumentNullException(nameof(msg));
        if (!_isBridgeRequest()) return null;   // the named pipe and in-process calls act for nobody (research R4)

        bool on;
        try
        {
            on = _isTeamOn();
        }
        catch (Exception ex)
        {
            // Not knowing the state must not open the bridge: refuse as if on, without a principal check result.
            Log.Error(ex, "AccessGuard: could not read the Team state; refusing MessageType={Type}", msg.MessageType);
            return Refuse(msg, NoRuleText);
        }

        var rule = TeamAccessMap.For(msg.MessageType);
        if (!on)
        {
            // Classic behavior for everything but the Team-only requests. Those have nobody to answer: the browser's owner
            // principal is not an administrator's sign-in, and a session from before the turn-off has ended.
            var current = _currentPrincipal();
            if (rule?.TeamOnly == true) return Refuse(msg, TeamModeOffText, current);
            // Review R06: a connection that still carries a Team sign-in, in the moment before the transition closes it, is
            // not the owner's classic browser. It gets nothing classic either (a query without the statement checks, a grid
            // edit, the log) and is closed now.
            return current?.SessionId != null ? EndSession(msg, "team mode turned off") : null;
        }

        if (rule?.Kind == TeamAccessKind.Public) return null;

        // 1. A principal with a valid sign-in session.
        var principal = _currentPrincipal();
        if (principal?.SessionId is not { } sessionId)
        {
            // A classic connection (the owner, bound before Team mode went on) or none at all.
            return EndSession(msg, "team mode turned on");
        }

        // UI test 2026-12-29, SI-21: what a page does by itself, also when it connects again after a link drop, does not keep its
        // session. CD-4: nor does what it reads anew after the engine told it of a change. Ping is somebody at the page.
        var isActivity = msg.MessageType == MessageTypes.Ping
            || !(TeamAccessMap.IsSentByThePageItself(msg.MessageType) || BridgeConnection.IsReconnecting || BridgeConnection.IsReadingAfterNotice);
        var check = _sessions.Check(sessionId, principal.UserId, isActivity);
        if (!check.IsValid) return EndSession(msg, "session ended: " + (check.EndReason ?? "expired"));

        var access = _permissions.Get(principal.UserId);
        if (access == null) return EndSession(msg, "session ended: disabled");

        // 2. A password change that is due allows only the account requests.
        if (access.MustChangePassword && rule?.AllowedWhilePasswordChangeDue != true)
            return Refuse(msg, PasswordChangeDueText, principal);

        // 3. The type's rule.
        switch (rule?.Kind)
        {
            case TeamAccessKind.SignedIn:
            case TeamAccessKind.SignedInScoped:
                return null;
            case TeamAccessKind.Permission:
                foreach (var permission in rule.Permissions)
                {
                    if (access.Permissions.Contains(permission)) return null;
                }
                // A folder's owner still manages its grants after losing folders.share (which controls creation only).
                if (msg.MessageType == MessageTypes.DirectoryRequest && _ownsSharedFolder(principal.UserId)) return null;
                return Refuse(msg, $"You don't have permission to {rule.Action}. Ask an administrator.", principal);
            case TeamAccessKind.NotOverBridge:
            case TeamAccessKind.NotWhileOn:
                return Refuse(msg, NotInTeamModeText, principal);
            default:
                return Refuse(msg, NoRuleText, principal);
        }
    }

    private RpcMessage EndSession(RpcMessage msg, string closeReason)
    {
        Log.Information("AccessGuard: refused MessageType={Type}: no valid sign-in session ({Reason})", msg.MessageType, closeReason);
        try
        {
            _closeCurrent(closeReason);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "AccessGuard: could not close the connection");
        }
        return RpcResponseFactory.CreateErrorResponse(SessionEndedText, msg.RequestId);
    }

    private static RpcMessage Refuse(RpcMessage msg, string text, TeamPrincipal? principal = null)
    {
        Log.Information("AccessGuard: refused MessageType={Type} for user {User}: {Text}", msg.MessageType, principal?.UserId, text);
        return RpcResponseFactory.CreateErrorResponse(text, msg.RequestId);
    }
}
