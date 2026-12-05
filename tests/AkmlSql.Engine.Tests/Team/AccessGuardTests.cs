using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Sessions;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T029, contracts/authorization.md §1): the access guard runs before every handler. It refuses nothing that did
/// not come over the bridge. With Team mode not on it refuses the Team-only requests ("Team mode is off.") and nothing else;
/// with Team mode on it needs a principal with a valid sign-in session, allows only the account requests while a password
/// change is due, and checks the message type's rule against the principal's permissions. A refusal is the router's error
/// envelope; an ended session also asks for the connection to close.
/// </summary>
public class AccessGuardTests
{
    private static readonly TeamPrincipal Alice = new("user-alice", "session-a1");

    private readonly FakeSessions _sessions = new();
    private readonly FakePermissions _permissions = new();
    private readonly List<string> _closes = new();
    private bool _teamOn = true;
    private bool _overBridge = true;
    private TeamPrincipal? _principal = Alice;

    public AccessGuardTests()
    {
        _sessions.Valid.Add("session-a1");
        _permissions.Users["user-alice"] = new UserAccess(new HashSet<string> { TeamPermissions.RunRead }, MustChangePassword: false);
    }

    private AccessGuard Guard() => new(
        isTeamOn: () => _teamOn,
        sessions: _sessions,
        permissions: _permissions,
        isBridgeRequest: () => _overBridge,
        currentPrincipal: () => _principal,
        closeCurrent: reason => _closes.Add(reason));

    private static RpcMessage Request(int type, int id = 9) => new() { MessageType = type, RequestId = id };

    private static string? RefusalText(RpcMessage? reply) =>
        reply == null ? null : MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message;

    /// <summary>Review R01: the classic requests keep their classic behavior, also the ones a permission guards in Team mode.</summary>
    [Theory]
    [InlineData(MessageTypes.Ping)]
    [InlineData(MessageTypes.Shutdown)]
    [InlineData(MessageTypes.ExecuteQuery)]
    [InlineData(MessageTypes.ApplyChanges)]
    [InlineData(MessageTypes.EngineLogTailRequest)]
    [InlineData(MessageTypes.RedactRequest)]
    [InlineData(MessageTypes.PairingListRequest)]
    [InlineData(999)]
    public void With_team_mode_not_on_a_classic_request_is_not_refused(int type)
    {
        _teamOn = false;
        foreach (var principal in new[] { null, TeamPrincipal.Owner })
        {
            _principal = principal;

            Assert.Null(Guard().Check(Request(type)));
        }
        Assert.Empty(_closes);
    }

    /// <summary>
    /// Review R01, R05, R12 (authorization.md, introduction): the account, session and administration requests answer
    /// "Team mode is off." — to a browser with no principal, to a classic browser bound to the owner, and to a connection
    /// that still carries the session it had while Team mode was on. Nobody is closed for asking.
    /// </summary>
    [Theory]
    [InlineData(MessageTypes.SignOutRequest)]
    [InlineData(MessageTypes.SessionListRequest)]
    [InlineData(MessageTypes.TeamDisableRequest)]
    [InlineData(MessageTypes.UserAdminRequest)]
    [InlineData(MessageTypes.RoleAdminRequest)]
    [InlineData(MessageTypes.SharedConnectionAdminRequest)]
    [InlineData(MessageTypes.TeamPolicyRequest)]
    [InlineData(MessageTypes.BackupRequest)]
    [InlineData(MessageTypes.AuditSearchRequest)]
    [InlineData(MessageTypes.PreferencesRequest)]
    [InlineData(MessageTypes.TeamContentRequest)]
    [InlineData(MessageTypes.DirectoryRequest)]
    public void With_team_mode_not_on_a_team_only_request_is_refused_whoever_asks(int type)
    {
        _teamOn = false;
        _permissions.Users["user-alice"] = new UserAccess(new HashSet<string>(TeamPermissions.All), MustChangePassword: false);
        _permissions.Users[TeamPrincipal.Owner.UserId] = new UserAccess(new HashSet<string>(TeamPermissions.All), MustChangePassword: false);
        foreach (var principal in new[] { null, TeamPrincipal.Owner, Alice })
        {
            _principal = principal;

            var reply = Guard().Check(Request(type, id: 4));

            Assert.NotNull(reply);
            Assert.Equal(MessageTypes.Error, reply!.MessageType);
            Assert.Equal(4, reply.RequestId);
            Assert.Equal(AccessGuard.TeamModeOffText, RefusalText(reply));
        }
        Assert.Empty(_closes);
    }

    /// <summary>
    /// Review R06: after Team mode is turned off, a connection that still carries its Team sign-in (in the moment before the
    /// engine closes it) is not the owner's classic browser: it gets nothing classic either — no query run without the Team
    /// statement checks, no grid edit, no log — and the connection is closed with "team mode turned off".
    /// </summary>
    [Theory]
    [InlineData(MessageTypes.Ping)]
    [InlineData(MessageTypes.ExecuteQuery)]
    [InlineData(MessageTypes.ApplyChanges)]
    [InlineData(MessageTypes.EngineLogTailRequest)]
    [InlineData(MessageTypes.LibraryRequest)]
    public void With_team_mode_not_on_a_request_over_a_team_sign_in_ends_it(int type)
    {
        _teamOn = false;
        _principal = Alice;

        var reply = Guard().Check(Request(type, id: 6));

        Assert.Equal(AccessGuard.SessionEndedText, RefusalText(reply));
        Assert.Equal(6, reply!.RequestId);
        Assert.Equal(new[] { "team mode turned off" }, _closes);
    }

    /// <summary>What the off state needs: the sign-in's own answer, the status, turning Team mode on, and the owner's library.</summary>
    [Theory]
    [InlineData(MessageTypes.HandshakeRequest)]
    [InlineData(MessageTypes.SignInRequest)]
    [InlineData(MessageTypes.TeamStatusRequest)]
    [InlineData(MessageTypes.TeamEnableRequest)]
    [InlineData(MessageTypes.LibraryRequest)]
    [InlineData(MessageTypes.LibraryActionRequest)]
    public void With_team_mode_not_on_the_requests_the_off_state_serves_pass(int type)
    {
        _teamOn = false;
        foreach (var principal in new[] { null, TeamPrincipal.Owner })
        {
            _principal = principal;

            Assert.Null(Guard().Check(Request(type)));
        }
        Assert.Empty(_closes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_request_that_did_not_come_over_the_bridge_is_never_refused(bool teamOn)
    {
        _teamOn = teamOn;
        _overBridge = false;
        _principal = null;

        Assert.Null(Guard().Check(Request(MessageTypes.Shutdown)));
        Assert.Null(Guard().Check(Request(MessageTypes.BulkFormat)));
        Assert.Null(Guard().Check(Request(MessageTypes.UserAdminRequest)));
    }

    [Theory]
    [InlineData(MessageTypes.HandshakeRequest)]
    [InlineData(MessageTypes.SignInRequest)]
    public void Public_types_pass_without_a_principal(int type)
    {
        _principal = null;

        Assert.Null(Guard().Check(Request(type)));
    }

    [Fact]
    public void No_principal_is_refused_with_the_session_text_and_the_connection_closes()
    {
        _principal = null;

        var reply = Guard().Check(Request(MessageTypes.Ping, id: 4));

        Assert.NotNull(reply);
        Assert.Equal(MessageTypes.Error, reply!.MessageType);
        Assert.Equal(4, reply.RequestId);
        Assert.Equal(AccessGuard.SessionEndedText, RefusalText(reply));
        Assert.Equal(new[] { "team mode turned on" }, _closes);
    }

    [Fact]
    public void The_owner_principal_of_a_classic_connection_is_refused_once_team_mode_is_on()
    {
        _principal = TeamPrincipal.Owner;

        Assert.Equal(AccessGuard.SessionEndedText, RefusalText(Guard().Check(Request(MessageTypes.Ping))));
        Assert.Equal(new[] { "team mode turned on" }, _closes);
    }

    [Fact]
    public void An_ended_session_is_refused_and_closes_with_its_reason()
    {
        _sessions.Valid.Clear();
        _sessions.EndReasons["session-a1"] = "ended_by_admin";

        Assert.Equal(AccessGuard.SessionEndedText, RefusalText(Guard().Check(Request(MessageTypes.Ping))));
        Assert.Equal(new[] { "session ended: ended_by_admin" }, _closes);
    }

    [Fact]
    public void A_user_who_is_gone_is_refused_as_an_ended_session()
    {
        _permissions.Users.Clear();

        Assert.Equal(AccessGuard.SessionEndedText, RefusalText(Guard().Check(Request(MessageTypes.Ping))));
        Assert.Single(_closes);
    }

    [Theory]
    [InlineData(MessageTypes.SignOutRequest)]
    [InlineData(MessageTypes.AccountGetRequest)]
    [InlineData(MessageTypes.PasswordChangeRequest)]
    public void While_a_password_change_is_due_the_account_requests_pass(int type)
    {
        _permissions.Users["user-alice"] = new UserAccess(new HashSet<string>(TeamPermissions.All), MustChangePassword: true);

        Assert.Null(Guard().Check(Request(type)));
    }

    [Theory]
    [InlineData(MessageTypes.Ping)]
    [InlineData(MessageTypes.ExecuteQuery)]
    [InlineData(MessageTypes.UserAdminRequest)]
    [InlineData(MessageTypes.SessionListRequest)]
    public void While_a_password_change_is_due_everything_else_is_refused(int type)
    {
        _permissions.Users["user-alice"] = new UserAccess(new HashSet<string>(TeamPermissions.All), MustChangePassword: true);

        Assert.Equal(AccessGuard.PasswordChangeDueText, RefusalText(Guard().Check(Request(type))));
        Assert.Empty(_closes);
    }

    [Theory]
    [InlineData(MessageTypes.Ping)]
    [InlineData(MessageTypes.ExecuteQuery)]
    [InlineData(MessageTypes.FormatDocument)]
    [InlineData(MessageTypes.LibraryRequest)]
    [InlineData(MessageTypes.TeamStatusRequest)]
    public void Signed_in_types_pass_for_any_valid_principal(int type)
    {
        Assert.Null(Guard().Check(Request(type)));
    }

    [Theory]
    [InlineData(MessageTypes.UserAdminRequest, "manage users")]
    [InlineData(MessageTypes.SharedConnectionAdminRequest, "manage shared connections")]   // review R38
    [InlineData(MessageTypes.BackupRequest, "manage backups")]
    [InlineData(MessageTypes.AuditSearchRequest, "review activity")]
    [InlineData(MessageTypes.ApplyChanges, "edit data in the results grid")]
    [InlineData(MessageTypes.EngineLogTailRequest, "read the engine log")]
    public void A_missing_permission_is_refused_with_the_action_in_words(int type, string action)
    {
        var text = RefusalText(Guard().Check(Request(type)));

        Assert.Equal($"You don't have permission to {action}. Ask an administrator.", text);
        Assert.Empty(_closes);
    }

    [Fact]
    public void A_held_permission_lets_the_request_through()
    {
        _permissions.Users["user-alice"] = new UserAccess(new HashSet<string> { TeamPermissions.UsersManage }, false);

        Assert.Null(Guard().Check(Request(MessageTypes.UserAdminRequest)));
    }

    [Theory]
    [InlineData(TeamPermissions.RolesManage)]
    [InlineData(TeamPermissions.UsersManage)]
    [InlineData(TeamPermissions.ConnectionsManage)]
    [InlineData(TeamPermissions.FoldersShare)]
    public void A_rule_with_several_permissions_needs_any_one_of_them(string permission)
    {
        _permissions.Users["user-alice"] = new UserAccess(new HashSet<string> { permission }, false);

        Assert.Null(Guard().Check(Request(MessageTypes.RoleAdminRequest)));
    }

    [Theory]
    [InlineData(MessageTypes.Shutdown)]
    [InlineData(MessageTypes.BulkFormat)]
    [InlineData(MessageTypes.AiChat)]
    [InlineData(MessageTypes.GridExport)]
    [InlineData(MessageTypes.PairingRevokeRequest)]
    [InlineData(MessageTypes.TeamEnableRequest)]
    public void Refused_rows_are_refused_even_for_an_administrator(int type)
    {
        _permissions.Users["user-alice"] = new UserAccess(new HashSet<string>(TeamPermissions.All), false);

        Assert.Equal(AccessGuard.NotInTeamModeText, RefusalText(Guard().Check(Request(type))));
    }

    [Fact]
    public void A_type_with_no_rule_is_refused()
    {
        _permissions.Users["user-alice"] = new UserAccess(new HashSet<string>(TeamPermissions.All), false);

        Assert.Equal(AccessGuard.NoRuleText, RefusalText(Guard().Check(Request(9999))));
    }

    [Fact]
    public void The_router_asks_the_guard_before_the_dialect_guard_and_the_handler()
    {
        var order = new List<string>();
        var router = new RpcRouter
        {
            AccessGuard = (msg, _) => { order.Add("access"); return RpcResponseFactory.CreateErrorResponse("no", msg.RequestId); },
            DialectGuard = (_, _) => { order.Add("dialect"); return null; },
        };
        router.RegisterRaw(MessageTypes.Ping, (_, _) => { order.Add("handler"); return Task.FromResult<RpcMessage?>(null); });
        var ctx = new RpcContext
        {
            Sessions = new AkmlSql.Engine.Server.SessionManager(),
            SchemaCache = new AkmlSql.Engine.Schema.SchemaCacheManager(),
            Logger = Serilog.Log.Logger,
            SettingsLoader = () => new AkmlSql.Core.Config.AppSettings(),
        };

        var reply = router.RouteAsync(Request(MessageTypes.Ping), ctx, CancellationToken.None).GetAwaiter().GetResult();

        Assert.Equal(MessageTypes.Error, reply!.MessageType);
        Assert.Equal(new[] { "access" }, order);
    }

    private sealed class FakeSessions : ISignInSessionCheck
    {
        public HashSet<string> Valid { get; } = new();

        public Dictionary<string, string> EndReasons { get; } = new();

        public SignInSessionCheck Check(string sessionId, string userId) =>
            Valid.Contains(sessionId)
                ? SignInSessionCheck.ValidSession
                : SignInSessionCheck.Ended(EndReasons.TryGetValue(sessionId, out var r) ? r : "expired");
    }

    private sealed class FakePermissions : ITeamPermissionSource
    {
        public Dictionary<string, UserAccess> Users { get; } = new();

        public UserAccess? Get(string userId) => Users.TryGetValue(userId, out var access) ? access : null;
    }
}
