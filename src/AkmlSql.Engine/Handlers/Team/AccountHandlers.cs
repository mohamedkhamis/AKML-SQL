using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Team;

/// <summary>Spec 048: what every Team handler needs — the services and the caller.</summary>
public abstract class TeamHandlerBase
{
    protected TeamHandlerBase(TeamServices team) => Team = team ?? throw new ArgumentNullException(nameof(team));

    protected TeamServices Team { get; }

    /// <summary>
    /// The caller's principal with a sign-in session, while Team mode is on; null over the named pipe, before sign-in, for
    /// the owner a classic handshake binds, and — Team mode not being on — for a connection that still carries the session
    /// it had before the turn-off (authorization.md, introduction). A handler checks this itself and does not lean on the
    /// access guard having run.
    /// </summary>
    protected TeamPrincipal? SignedIn => Team.Mode.IsOn && TeamPrincipal.Current is { SessionId: not null } p ? p : null;

    protected bool Holds(string userId, string permission) =>
        Team.Permissions.Get(userId)?.Permissions.Contains(permission) == true;

    protected const string NotSignedInText = "Your session has ended. Sign in again.";

    /// <summary>Why <see cref="SignedIn"/> is null, in the words the caller is shown.</summary>
    protected string NotSignedInReason => Team.Mode.IsOn ? NotSignedInText : AkmlSql.Engine.Team.Access.AccessGuard.TeamModeOffText;

    protected static string NoPermissionText(string action) => $"You don't have permission to {action}. Ask an administrator.";
}

/// <summary>
/// Spec 048 (T059, ipc-team.md §4.1, FR-010): <c>SignIn</c> (231). Answered on the transport's read loop before the gate opens;
/// an <c>ok</c> binds the user and the new sign-in session to the connection and opens the gate. Every failure has one text.
/// </summary>
public sealed class SignInHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<SignInRequest, SignInResponse>
{
    public int RequestMessageType => MessageTypes.SignInRequest;
    public int ResponseMessageType => MessageTypes.SignInResponse;

    /// <remarks>Review R22: awaits its turn and its derivation slot, so a queued sign-in holds no thread-pool thread.</remarks>
    public async Task<SignInResponse> HandleAsync(SignInRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (!Team.Mode.IsOn)
            return new SignInResponse { Status = SignInStatus.Failed, Message = "Team mode is not on." };

        var source = BridgeSourceIp.Current?.ToString();
        var outcome = await Team.SignIn.SignInAsync(request.Username, request.Password, source).ConfigureAwait(false);
        if (outcome.Status != SignInStatus.Ok || outcome.User == null)
            return new SignInResponse { Status = outcome.Status, Message = outcome.Message };

        var (sessionId, token) = Team.Sessions.Create(outcome.User.Id, source, request.BrowserLabel);
        Team.Sessions.RememberPage(sessionId, BridgeConnection.SignInPage);
        BridgeConnection.SetPrincipal(new TeamPrincipal(outcome.User.Id, sessionId));
        BridgeConnection.SetAuthenticated(true);
        return new SignInResponse
        {
            Status = SignInStatus.Ok,
            SessionToken = token,
            Account = TeamDtos.Account(Team, outcome.User, sessionId, outcome.IsFirstSignIn),
        };
    }
}

/// <summary>Spec 048 (T059): <c>SignOut</c> (233) — this session, or every session of the user.</summary>
public sealed class SignOutHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<SignOutRequest, SignOutResponse>
{
    public int RequestMessageType => MessageTypes.SignOutRequest;
    public int ResponseMessageType => MessageTypes.SignOutResponse;
    public bool AllowsEmptyPayload => true;

    public Task<SignOutResponse> HandleAsync(SignOutRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new SignOutResponse { Ok = false });
        var ended = request?.Everywhere == true
            ? Team.Sessions.EndAllOf(me.UserId, "signed_out")
            : Team.Sessions.End(new[] { me.SessionId! }, "signed_out");
        if (ended > 0) Team.Audit.Write(new AkmlSql.Engine.Team.Audit.AuditEvent
        {
            Event = AkmlSql.Engine.Team.Audit.AuditEvents.SignOut, Outcome = AkmlSql.Engine.Team.Audit.AuditOutcomes.Succeeded,
            UserId = me.UserId, Details = System.Text.Json.JsonSerializer.Serialize(new { everywhere = request?.Everywhere == true, ended }),
        });
        return Task.FromResult(new SignOutResponse { Ok = true, SessionsEnded = ended });
    }
}

/// <summary>Spec 048 (T059): <c>AccountGet</c> (235) — allowed while a password change is due.</summary>
public sealed class AccountGetHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<AccountGetRequest, AccountGetResponse>
{
    public int RequestMessageType => MessageTypes.AccountGetRequest;
    public int ResponseMessageType => MessageTypes.AccountGetResponse;
    public bool AllowsEmptyPayload => true;

    public Task<AccountGetResponse> HandleAsync(AccountGetRequest request, RpcContext ctx, CancellationToken ct)
    {
        var me = SignedIn;
        var user = me == null ? null : Team.Accounts.Get(me.UserId);
        return Task.FromResult(user == null
            ? new AccountGetResponse { Ok = false, TeamMode = Team.Mode.State }
            : new AccountGetResponse { Ok = true, Account = TeamDtos.Account(Team, user, me!.SessionId), TeamMode = Team.Mode.State });
    }
}

/// <summary>
/// Spec 048 (T059, ipc-team.md §4.1): <c>PasswordChange</c> (237). The current password must be right; the new one must meet
/// the policy and differ from it. A change ends the user's other sessions and keeps this one.
/// </summary>
public sealed class PasswordChangeHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<PasswordChangeRequest, PasswordChangeResponse>
{
    public int RequestMessageType => MessageTypes.PasswordChangeRequest;
    public int ResponseMessageType => MessageTypes.PasswordChangeResponse;

    public Task<PasswordChangeResponse> HandleAsync(PasswordChangeRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new PasswordChangeResponse { Ok = false, Message = NotSignedInText });
        // Review R24: the current password is checked under the sign-in throttle of the caller's address, and a wrong one (or
        // an attempt on a locked account) counts towards it, as a failed sign-in does.
        var source = BridgeSourceIp.Current?.ToString();
        if (Team.Throttle.IsThrottled(source))
            return Task.FromResult(new PasswordChangeResponse { Ok = false, Message = SignInService.ThrottledText, CurrentPasswordRefused = true });
        var result = Team.Accounts.ChangeOwnPassword(me.UserId, request.CurrentPassword, request.NewPassword, source);
        if (!result.Ok)
        {
            var failedAttempt = result.Message is AccountTexts.CurrentPasswordWrong or AccountTexts.TooManyWrongPasswords;
            if (failedAttempt) Team.Throttle.RecordFailure(source);
            return Task.FromResult(new PasswordChangeResponse
            {
                Ok = false,
                Problems = result.Problems.ToArray(),
                Message = result.Message,
                CurrentPasswordRefused = failedAttempt || result.Message == AccountTexts.CurrentPasswordMissing,
            });
        }

        Team.Sessions.EndAllOf(me.UserId, "password_changed", exceptSessionId: me.SessionId);
        // The other tabs of this browser share the session and may be asking for the new password too (UI test 2026-12-29, AD-2).
        Team.Notifier.PermissionsChanged(me.UserId);
        return Task.FromResult(new PasswordChangeResponse { Ok = true, Message = "Your password was changed." });
    }
}

/// <summary>Spec 048 (T059): <c>SessionList</c> (239) — the caller's sessions, or another user's with <c>users.manage</c>.</summary>
public sealed class SessionListHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<SessionListRequest, SessionListResponse>
{
    public int RequestMessageType => MessageTypes.SessionListRequest;
    public int ResponseMessageType => MessageTypes.SessionListResponse;
    public bool AllowsEmptyPayload => true;

    public Task<SessionListResponse> HandleAsync(SessionListRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new SessionListResponse { Ok = false, Message = NotSignedInText });
        var target = string.IsNullOrEmpty(request?.UserId) ? me.UserId : request!.UserId!;
        if (target != me.UserId && !Holds(me.UserId, TeamPermissions.UsersManage))
            return Task.FromResult(new SessionListResponse { Ok = false, Message = NoPermissionText("see another user's sessions") });

        var policy = Team.Policy.Get();
        var sessions = Team.Sessions.ListOf(target).Select(s => new SessionDto
        {
            Id = s.SessionId,
            BrowserLabel = s.BrowserLabel ?? string.Empty,
            SourceAddress = s.SourceAddress ?? string.Empty,
            SignedInUtc = s.CreatedUtc,
            LastActiveUtc = s.LastActivityUtc,
            ExpiresUtc = Min(s.CreatedUtc.AddHours(policy.MaxSessionHours), s.LastActivityUtc.AddMinutes(policy.IdleMinutes)),
            IsCurrent = s.SessionId == me.SessionId,
        }).ToArray();
        return Task.FromResult(new SessionListResponse { Ok = true, Sessions = sessions });
    }

    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;
}

/// <summary>
/// Spec 048 (T059): <c>SessionEnd</c> (241) — some of the caller's sessions, or (with <c>users.manage</c>) some or all of
/// another user's. Ids that are not the target's are ignored, so nobody can end a session by guessing its id.
/// </summary>
public sealed class SessionEndHandler(TeamServices team) : TeamHandlerBase(team), IRpcRequestHandler<SessionEndRequest, SessionEndResponse>
{
    public int RequestMessageType => MessageTypes.SessionEndRequest;
    public int ResponseMessageType => MessageTypes.SessionEndResponse;

    public Task<SessionEndResponse> HandleAsync(SessionEndRequest request, RpcContext ctx, CancellationToken ct)
    {
        if (SignedIn is not { } me) return Task.FromResult(new SessionEndResponse { Ok = false, Message = NotSignedInText });
        var target = string.IsNullOrEmpty(request.UserId) ? me.UserId : request.UserId!;
        var byAdmin = target != me.UserId;
        if (byAdmin && !Holds(me.UserId, TeamPermissions.UsersManage))
            return Task.FromResult(new SessionEndResponse { Ok = false, Message = NoPermissionText("end another user's sessions") });
        // Live QA cycle 2 (C2): the same reach as Users › Sign out everywhere.
        if (byAdmin && AkmlSql.Engine.Team.Accounts.DelegationGuard.CheckUserAction(Team, UserAdminActions.SignOutEverywhere, me.UserId,
                target, null) is { } refusal)
            return Task.FromResult(new SessionEndResponse { Ok = false, Message = refusal });

        var reason = byAdmin ? "ended_by_admin" : "signed_out";
        var own = Team.Sessions.ListOf(target).Select(s => s.SessionId).ToHashSet(StringComparer.Ordinal);
        var ids = request.SessionIds is { Length: > 0 }
            ? request.SessionIds.Where(own.Contains).ToList()
            : (byAdmin ? own.ToList() : new List<string>());
        var ended = Team.Sessions.End(ids, reason);
        return Task.FromResult(new SessionEndResponse { Ok = true, Ended = ended });
    }
}
