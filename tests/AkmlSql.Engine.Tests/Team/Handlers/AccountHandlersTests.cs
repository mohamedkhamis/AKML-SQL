using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Handlers;

/// <summary>
/// A web-mode engine over a temporary Team store, with requests routed through the real router (and so the access guard) on
/// a bridge connection the test holds. Shared by the Team handler tests.
/// </summary>
public sealed class TeamEngineHarness : IDisposable
{
    public const string OwnerPassword = "owner violet harbor lamp";
    public const string UserPassword = "member tangerine river";

    public TeamEngineHarness(bool on = true, bool captureAudit = true)
    {
        Kit = new TeamTestKit();
        if (captureAudit) Kit.Services.Audit = Audit;
        Engine = EngineComposition.Build(team: Kit.Services);
        if (on)
        {
            var result = Kit.Services.Mode.EnableAsync(new TeamEnableArgs("khamis", "Owner", OwnerPassword, "backup passphrase long", true))
                .GetAwaiter().GetResult();
            Assert.True(result.Ok, string.Join(" ", result.Problems));
            OwnerSession = new TeamPrincipal(TeamStore.OwnerUserId, result.SessionId);
            OwnerToken = result.SessionToken!;
            Kit.Services.Mode.LastClearing.GetAwaiter().GetResult();
        }
    }

    public TeamTestKit Kit { get; }

    public TeamTestKit.CapturingAuditLog Audit { get; } = new();

    public EngineComposition Engine { get; }

    public TeamServices Team => Kit.Services;

    public TeamPrincipal? OwnerSession { get; }

    public string? OwnerToken { get; }

    /// <summary>Creates a user with <see cref="UserPassword"/> already chosen (no change due) and signs them in.</summary>
    public (string UserId, TeamPrincipal Principal, string Token) SignedInUser(string username, params string[] roles)
    {
        var created = Team.Accounts.Create(new UserEdit { Username = username, DisplayName = username, RoleIds = roles }, UserPassword, TeamStore.OwnerUserId);
        Assert.True(created.Ok, string.Join(" ", created.Problems));
        Kit.Exec("UPDATE users SET must_change_password = 0 WHERE id = $u", ("$u", created.User!.Id));
        Team.Permissions.Invalidate(created.User.Id);
        var (sessionId, token) = Team.Sessions.Create(created.User.Id, "10.0.0.9", "Test browser");
        return (created.User.Id, new TeamPrincipal(created.User.Id, sessionId), token);
    }

    /// <summary>Routes one request on a connection acting for <paramref name="principal"/> (null: a connection with none).</summary>
    public TResponse? Send<TRequest, TResponse>(TeamPrincipal? principal, int type, TRequest request, bool onServer = true,
        Action? afterBind = null)
        where TResponse : class
    {
        var reply = SendRaw(principal, type, request, onServer, afterBind);
        if (reply == null) return null;
        if (reply.MessageType == MessageTypes.Error)
            throw new RefusedException(MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message ?? string.Empty);
        return MessagePackSerializer.Deserialize<TResponse>(reply.Payload!);
    }

    public RpcMessage? SendRaw<TRequest>(TeamPrincipal? principal, int type, TRequest request, bool onServer = true, Action? afterBind = null)
    {
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetOnServer(onServer);
            BridgeConnection.SetPrincipal(principal);
            if (principal != null) BridgeConnection.SetAuthenticated(true);
            afterBind?.Invoke();
            return Engine.Router.RouteAsync(new RpcMessage
            {
                MessageType = type,
                RequestId = 5,
                Payload = MessagePackSerializer.Serialize(request),
            }, Engine.Context, CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    /// <summary>Routes a request and returns what the connection holds afterwards (its principal and gate).</summary>
    public (TResponse? Reply, TeamPrincipal? Principal, bool Authenticated) SendAndInspect<TRequest, TResponse>(
        TeamPrincipal? principal, int type, TRequest request, bool onServer = true)
        where TResponse : class
    {
        using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
        {
            BridgeConnection.SetOnServer(onServer);
            BridgeConnection.SetPrincipal(principal);
            var reply = Engine.Router.RouteAsync(new RpcMessage
            {
                MessageType = type,
                RequestId = 5,
                Payload = MessagePackSerializer.Serialize(request),
            }, Engine.Context, CancellationToken.None).GetAwaiter().GetResult();
            var parsed = reply?.MessageType == MessageTypes.Error || reply?.Payload == null
                ? null
                : MessagePackSerializer.Deserialize<TResponse>(reply.Payload);
            return (parsed, BridgeConnection.CurrentPrincipal, BridgeConnection.IsAuthenticated);
        }
    }

    public void Dispose() => Kit.Dispose();

    public sealed class RefusedException(string message) : Exception(message);
}

/// <summary>
/// Spec 048 (T044, ipc-team.md §4.1, data-model §1.1): sign-in binds the user and session to the connection; sign-out ends
/// this session or all of them; the account can be read while a password change is due; a password change ends the user's
/// other sessions; sessions are listed and ended (another user's with <c>users.manage</c>). The handshake binds the owner while
/// Team mode is not on, and only a valid token while it is.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class AccountHandlersTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();

    public void Dispose() => _h.Dispose();

    // --- SignIn ---------------------------------------------------------------------------------------

    [Fact]
    public void A_sign_in_ok_binds_the_user_and_its_session_and_opens_the_gate()
    {
        var (userId, _, _) = _h.SignedInUser("alice", BuiltInRoles.Developer);

        var (reply, principal, authenticated) = _h.SendAndInspect<SignInRequest, SignInResponse>(null, MessageTypes.SignInRequest,
            new SignInRequest { Username = "alice", Password = TeamEngineHarness.UserPassword, BrowserLabel = "Edge" });

        Assert.Equal(SignInStatus.Ok, reply!.Status);
        Assert.NotNull(reply.SessionToken);
        Assert.Equal(userId, reply.Account!.UserId);
        Assert.Contains(TeamPermissions.RunData, reply.Account.Permissions);
        Assert.Equal(userId, principal!.UserId);
        Assert.Equal(reply.Account.SignInSessionId, principal.SessionId);
        Assert.True(authenticated);
        Assert.Equal(principal.SessionId, _h.Team.Sessions.Validate(reply.SessionToken)!.SessionId);
    }

    // UI test 2026-12-29, SI-6: the owner's list called this session "Turned Team mode on"; a page from before still gets that.
    [Theory]
    [InlineData("Edge on Windows", "Edge on Windows")]
    [InlineData(null, "Turned Team mode on")]
    public void Turning_team_mode_on_names_the_browser_of_the_owners_session(string? sent, string kept)
    {
        using var classic = new TeamEngineHarness(on: false);

        var reply = classic.Send<TeamEnableRequest, TeamEnableResponse>(null, MessageTypes.TeamEnableRequest, new TeamEnableRequest
        {
            OwnerUsername = "khamis", OwnerDisplayName = "Owner", OwnerPassword = "violet river lantern", BackupPassphrase = "backup passphrase long",
            BrowserLabel = sent,
        });

        Assert.True(reply!.Ok, string.Join(" ", reply.Problems));
        Assert.Equal(kept, Assert.Single(classic.Team.Sessions.ListOf(AkmlSql.Engine.Team.TeamStore.OwnerUserId)).BrowserLabel);
        classic.Team.Mode.LastClearing.GetAwaiter().GetResult();
    }

    [Fact]
    public void A_failed_sign_in_binds_nothing()
    {
        _h.SignedInUser("bob", BuiltInRoles.Analyst);

        var (reply, principal, authenticated) = _h.SendAndInspect<SignInRequest, SignInResponse>(null, MessageTypes.SignInRequest,
            new SignInRequest { Username = "bob", Password = "wrong" });

        Assert.Equal(SignInStatus.Failed, reply!.Status);
        Assert.Equal(SignInService.FailureText, reply.Message);
        Assert.Null(reply.SessionToken);
        Assert.Null(principal);
        Assert.False(authenticated);
    }

    // --- SignOut --------------------------------------------------------------------------------------

    [Fact]
    public void Sign_out_ends_this_session_only()
    {
        var (userId, me, _) = _h.SignedInUser("carl", BuiltInRoles.Developer);
        var (other, _) = _h.Team.Sessions.Create(userId, null, null);

        var reply = _h.Send<SignOutRequest, SignOutResponse>(me, MessageTypes.SignOutRequest, new SignOutRequest());

        Assert.Equal(1, reply!.SessionsEnded);
        Assert.False(_h.Team.Sessions.Check(me.SessionId!, userId).IsValid);
        Assert.True(_h.Team.Sessions.Check(other, userId).IsValid);
    }

    [Fact]
    public void Sign_out_everywhere_ends_every_session_of_the_user()
    {
        var (userId, me, _) = _h.SignedInUser("dina", BuiltInRoles.Developer);
        _h.Team.Sessions.Create(userId, null, null);

        var reply = _h.Send<SignOutRequest, SignOutResponse>(me, MessageTypes.SignOutRequest, new SignOutRequest { Everywhere = true });

        Assert.Equal(2, reply!.SessionsEnded);
        Assert.Equal(0, _h.Team.Sessions.CountOf(userId));
    }

    // --- AccountGet and PasswordChange ----------------------------------------------------------------

    [Fact]
    public void The_account_can_be_read_while_a_change_is_due_and_nothing_else_can()
    {
        var (userId, me, _) = _h.SignedInUser("ella", BuiltInRoles.Developer);
        _h.Team.Accounts.RequirePasswordChange(userId, TeamStore.OwnerUserId);

        var account = _h.Send<AccountGetRequest, AccountGetResponse>(me, MessageTypes.AccountGetRequest, new AccountGetRequest());
        Assert.True(account!.Account!.MustChangePassword);
        Assert.Equal(TeamStates.On, account.TeamMode);

        var refused = Assert.Throws<TeamEngineHarness.RefusedException>(() =>
            _h.Send<SessionListRequest, SessionListResponse>(me, MessageTypes.SessionListRequest, new SessionListRequest()));
        Assert.Equal(AkmlSql.Engine.Team.Access.AccessGuard.PasswordChangeDueText, refused.Message);
    }

    [Fact]
    public void A_password_change_reports_its_problems()
    {
        var (_, me, _) = _h.SignedInUser("fred", BuiltInRoles.Developer);

        var reply = _h.Send<PasswordChangeRequest, PasswordChangeResponse>(me, MessageTypes.PasswordChangeRequest,
            new PasswordChangeRequest { CurrentPassword = TeamEngineHarness.UserPassword, NewPassword = "short" });

        Assert.False(reply!.Ok);
        Assert.Contains(PasswordPolicy.TooShortText(12), reply.Problems);
        Assert.False(reply.CurrentPasswordRefused);
    }

    // UI test 2026-12-29, SI-5: the page puts the focus in the box the refusal is about, so the reply says which one it is.
    [Fact]
    public void A_refused_current_password_is_told_apart_from_a_refused_new_one()
    {
        var (userId, me, _) = _h.SignedInUser("freya", BuiltInRoles.Developer);
        PasswordChangeResponse Change(string current) => _h.Send<PasswordChangeRequest, PasswordChangeResponse>(me, MessageTypes.PasswordChangeRequest,
            new PasswordChangeRequest { CurrentPassword = current, NewPassword = "a brand new long phrase" })!;

        // More than the throttle's ten failures: an empty box counts for neither the account nor the address.
        for (var i = 0; i < 12; i++)
        {
            var missing = Change(string.Empty);
            Assert.Equal(AccountTexts.CurrentPasswordMissing, missing.Message);
            Assert.True(missing.CurrentPasswordRefused);
        }

        var wrong = Change("not it");
        Assert.Equal(new[] { AccountTexts.CurrentPasswordWrong }, wrong.Problems);
        Assert.True(wrong.CurrentPasswordRefused);

        for (var i = 0; i < 4; i++) Change("not it either");
        Assert.NotNull(_h.Team.Accounts.Get(userId)!.LockedUntilUtc);
        var locked = Change(TeamEngineHarness.UserPassword);
        Assert.Equal(AccountTexts.TooManyWrongPasswords, locked.Message);
        Assert.True(locked.CurrentPasswordRefused);
    }

    /// <summary>
    /// Review R24: wrong current passwords in password changes count towards the sign-in throttle of the caller's address,
    /// so a stolen session is not an unlimited password oracle; a throttled address's change checks nothing.
    /// </summary>
    [Fact]
    public void Wrong_current_passwords_throttle_the_address_like_failed_sign_ins()
    {
        var (_, guesser, _) = _h.SignedInUser("hugo", BuiltInRoles.Developer);
        var (victimId, victim, _) = _h.SignedInUser("hilda", BuiltInRoles.Developer);
        for (var i = 0; i < 10; i++)
            Assert.False(_h.Send<PasswordChangeRequest, PasswordChangeResponse>(guesser, MessageTypes.PasswordChangeRequest,
                new PasswordChangeRequest { CurrentPassword = "guess number " + i, NewPassword = "a brand new long phrase" })!.Ok);
        var hash = _h.Team.Accounts.Get(victimId)!.PasswordHash;

        var reply = _h.Send<PasswordChangeRequest, PasswordChangeResponse>(victim, MessageTypes.PasswordChangeRequest,
            new PasswordChangeRequest { CurrentPassword = TeamEngineHarness.UserPassword, NewPassword = "a brand new long phrase" });

        Assert.False(reply!.Ok);
        Assert.Equal(SignInService.ThrottledText, reply.Message);
        Assert.True(reply.CurrentPasswordRefused);
        Assert.Equal(hash, _h.Team.Accounts.Get(victimId)!.PasswordHash);
    }

    [Fact]
    public void A_password_change_ends_the_other_sessions_and_keeps_this_one()
    {
        var (userId, me, _) = _h.SignedInUser("gwen", BuiltInRoles.Developer);
        _h.Team.Accounts.RequirePasswordChange(userId, TeamStore.OwnerUserId);
        var (other, _) = _h.Team.Sessions.Create(userId, null, null);

        var reply = _h.Send<PasswordChangeRequest, PasswordChangeResponse>(me, MessageTypes.PasswordChangeRequest,
            new PasswordChangeRequest { CurrentPassword = TeamEngineHarness.UserPassword, NewPassword = "a brand new long phrase" });

        Assert.True(reply!.Ok);
        Assert.True(_h.Team.Sessions.Check(me.SessionId!, userId).IsValid);
        Assert.False(_h.Team.Sessions.Check(other, userId).IsValid);
        Assert.False(_h.Team.Accounts.Get(userId)!.MustChangePassword);
        // The change is due no more: the next request passes the guard.
        Assert.NotNull(_h.Send<SessionListRequest, SessionListResponse>(me, MessageTypes.SessionListRequest, new SessionListRequest()));
    }

    // --- SessionList and SessionEnd -------------------------------------------------------------------

    [Fact]
    public void Session_list_gives_the_callers_sessions_and_marks_the_current_one()
    {
        var (userId, me, _) = _h.SignedInUser("hugo", BuiltInRoles.Developer);
        _h.Team.Sessions.Create(userId, "10.0.0.20", "Firefox");

        var reply = _h.Send<SessionListRequest, SessionListResponse>(me, MessageTypes.SessionListRequest, new SessionListRequest());

        Assert.Equal(2, reply!.Sessions.Length);
        Assert.Single(reply.Sessions, s => s.IsCurrent && s.Id == me.SessionId);
    }

    [Fact]
    public void Another_users_sessions_need_users_manage()
    {
        var (_, analyst, _) = _h.SignedInUser("ivy", BuiltInRoles.Analyst);
        var (jackId, _, _) = _h.SignedInUser("jack", BuiltInRoles.Developer);

        var refused = _h.Send<SessionListRequest, SessionListResponse>(analyst, MessageTypes.SessionListRequest, new SessionListRequest { UserId = jackId });
        Assert.False(refused!.Ok);

        var byOwner = _h.Send<SessionListRequest, SessionListResponse>(_h.OwnerSession, MessageTypes.SessionListRequest, new SessionListRequest { UserId = jackId });
        Assert.True(byOwner!.Ok);
        Assert.Single(byOwner.Sessions);
    }

    [Fact]
    public void Session_end_ends_the_callers_own_sessions_and_ignores_others_ids()
    {
        var (userId, me, _) = _h.SignedInUser("kira", BuiltInRoles.Developer);
        var (mine, _) = _h.Team.Sessions.Create(userId, null, null);
        var (otherUser, otherPrincipal, _) = _h.SignedInUser("liam", BuiltInRoles.Developer);

        var reply = _h.Send<SessionEndRequest, SessionEndResponse>(me, MessageTypes.SessionEndRequest,
            new SessionEndRequest { SessionIds = new[] { mine, otherPrincipal.SessionId! } });

        Assert.Equal(1, reply!.Ended);
        Assert.False(_h.Team.Sessions.Check(mine, userId).IsValid);
        Assert.True(_h.Team.Sessions.Check(otherPrincipal.SessionId!, otherUser).IsValid);
    }

    [Fact]
    public void An_administrator_ends_all_of_another_users_sessions()
    {
        var (userId, principal, _) = _h.SignedInUser("mia", BuiltInRoles.Developer);

        var reply = _h.Send<SessionEndRequest, SessionEndResponse>(_h.OwnerSession, MessageTypes.SessionEndRequest,
            new SessionEndRequest { UserId = userId });

        Assert.Equal(1, reply!.Ended);
        Assert.Equal("ended_by_admin", EndReason(principal.SessionId!));
    }

    private string? EndReason(string sessionId)
    {
        using var conn = _h.Team.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT end_reason FROM sessions WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", sessionId);
        return cmd.ExecuteScalar() as string;
    }

    // --- Handshake principal ---------------------------------------------------------------------------

    [Fact]
    public void With_team_mode_on_a_valid_token_binds_its_user_and_opens_the_gate()
    {
        var (userId, principal, token) = _h.SignedInUser("nora", BuiltInRoles.Developer);

        var (reply, bound, authenticated) = _h.SendAndInspect<HandshakeRequest, HandshakeResponse>(null, MessageTypes.HandshakeRequest,
            new HandshakeRequest { SessionToken = token, ProtocolVersionMin = 1, ProtocolVersionMax = 1 });

        Assert.Equal(HandshakeStatus.Ok, reply!.Status);
        Assert.Equal(TeamStates.On, reply.TeamMode);
        Assert.True(reply.CanManageTeamHere);
        Assert.Equal("nora", reply.Account!.Username);
        Assert.Contains(Capabilities.TeamV1, reply.EngineCapabilities);
        Assert.Equal(principal, bound);
        Assert.True(authenticated);
        Assert.Equal(userId, bound!.UserId);
    }

    [Theory]
    [InlineData(null, "Sign in to continue.")]
    // UI test 2026-12-29, AD-22: nobody signed out; the engine does not know why it does not know the token.
    [InlineData("not-a-token", "Your session has ended. Sign in again.")]
    public void With_team_mode_on_no_valid_token_is_sign_in_required_and_binds_nothing(string? token, string text)
    {
        var (reply, bound, authenticated) = _h.SendAndInspect<HandshakeRequest, HandshakeResponse>(null, MessageTypes.HandshakeRequest,
            new HandshakeRequest { SessionToken = token, ProtocolVersionMin = 1, ProtocolVersionMax = 1 });

        Assert.Equal(HandshakeStatus.SignInRequired, reply!.Status);
        Assert.Equal(text, reply.ErrorMessage);
        Assert.Equal(TeamStates.On, reply.TeamMode);
        Assert.Contains(Capabilities.TeamV1, reply.EngineCapabilities);
        Assert.Null(bound);
        Assert.False(authenticated);
    }

    [Fact]
    public void An_ended_session_says_why()
    {
        var (_, principal, token) = _h.SignedInUser("omar", BuiltInRoles.Developer);
        _h.Team.Sessions.End(new[] { principal.SessionId! }, "ended_by_admin");

        var (reply, _, _) = _h.SendAndInspect<HandshakeRequest, HandshakeResponse>(null, MessageTypes.HandshakeRequest,
            new HandshakeRequest { SessionToken = token, ProtocolVersionMin = 1, ProtocolVersionMax = 1 });

        Assert.Equal("Your session has ended because an administrator ended it. Sign in again.", reply!.ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void With_team_mode_never_or_off_an_accepted_handshake_binds_the_owner(bool turnedOff)
    {
        using var h = new TeamEngineHarness(on: turnedOff);
        if (turnedOff)
            Assert.True(h.Team.Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText)).GetAwaiter().GetResult().Ok);

        var (reply, bound, _) = h.SendAndInspect<HandshakeRequest, HandshakeResponse>(null, MessageTypes.HandshakeRequest,
            new HandshakeRequest { ProtocolVersionMin = 1, ProtocolVersionMax = 1 }, onServer: false);

        Assert.Equal(HandshakeStatus.Ok, reply!.Status);
        Assert.Equal(turnedOff ? TeamStates.Off : TeamStates.Never, reply.TeamMode);
        Assert.False(reply.CanManageTeamHere);
        Assert.Equal(TeamPrincipal.Owner, bound);
    }

    [Fact]
    public void A_desktop_engine_says_nothing_about_team_mode()
    {
        using var kit = new TeamTestKit(webMode: false);
        var engine = EngineComposition.Build(team: kit.Services);
        using (BridgeConnection.Set("sock-desktop"))
        {
            var reply = engine.Router.RouteAsync(new RpcMessage
            {
                MessageType = MessageTypes.HandshakeRequest,
                RequestId = 1,
                Payload = MessagePackSerializer.Serialize(new HandshakeRequest { ProtocolVersionMin = 1, ProtocolVersionMax = 1 }),
            }, engine.Context, CancellationToken.None).GetAwaiter().GetResult();
            var response = MessagePackSerializer.Deserialize<HandshakeResponse>(reply!.Payload!);

            Assert.Null(response.TeamMode);
            Assert.DoesNotContain(Capabilities.TeamV1, response.EngineCapabilities);
            Assert.False(engine.Router.IsRegistered(MessageTypes.SignInRequest));
        }
    }
}
