using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (contracts/authorization.md, introduction; review R01, R05, R12): what every request that exists only for Team
/// mode answers while Team mode is <b>not</b> on — never activated (with and without a store) and turned off. The requests
/// are taken from what a Team web engine registers beyond a plain engine, so a new Team handler is in the table the moment it
/// is registered: unless it is added to <see cref="ServedWhileNotOn"/> on purpose it must be refused with "Team mode is
/// off." before its handler runs, whoever asks.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamOffStateAccessTests
{
    /// <summary>
    /// The Team requests the off state needs (authorization.md, introduction): the sign-in's own "Team mode is not on."
    /// answer, the status and the turn-on of Settings › Team mode, and the owner's saved-queries library (FR-033).
    /// </summary>
    private static readonly int[] ServedWhileNotOn =
    {
        MessageTypes.SignInRequest,
        MessageTypes.TeamStatusRequest,
        MessageTypes.TeamEnableRequest,
        MessageTypes.LibraryRequest,
        MessageTypes.LibraryActionRequest,
    };

    /// <summary>Every request a Team web engine routes that an engine without Team services does not.</summary>
    private static int[] TeamFamily()
    {
        using var kit = new TeamTestKit(webMode: true, create: false);
        var team = EngineComposition.Build(team: kit.Services).Router.RegisteredMessageTypes;
        var plain = EngineComposition.Build().Router.RegisteredMessageTypes;
        return team.Except(plain).Order().ToArray();
    }

    [Fact]
    public void The_team_family_is_what_a_team_engine_adds_and_it_is_not_empty()
    {
        var family = TeamFamily();

        Assert.Contains(MessageTypes.UserAdminRequest, family);
        Assert.Contains(MessageTypes.BackupRequest, family);
        Assert.Contains(MessageTypes.AuditSearchRequest, family);
        Assert.All(ServedWhileNotOn, type => Assert.Contains(type, family));
        Assert.DoesNotContain(MessageTypes.HandshakeRequest, family);
        Assert.DoesNotContain(MessageTypes.ExecuteQuery, family);
    }

    [Fact]
    public void Every_team_request_is_team_only_but_the_ones_the_off_state_serves()
    {
        var served = TeamFamily().Where(type => TeamAccessMap.For(type)?.TeamOnly != true);

        Assert.Equal(ServedWhileNotOn.Order(), served);
    }

    [Fact]
    public void No_classic_request_is_team_only()
    {
        var family = TeamFamily();

        var classic = TeamAccessMap.Rules.Where(r => r.Value.TeamOnly && !family.Contains(r.Key)).Select(r => r.Key).Order();

        Assert.Empty(classic);
    }

    [Theory]
    [InlineData("never, no store")]
    [InlineData("never")]
    [InlineData("off")]
    public void With_team_mode_not_on_every_team_request_gets_the_contracts_answer(string state)
    {
        using var world = World.In(state);
        var before = world.Snapshot();

        foreach (var (who, principal) in world.Callers)
        {
            foreach (var type in TeamFamily().Where(t => TeamAccessMap.For(t)?.TeamOnly == true))
            {
                var reply = world.Route(principal, type);

                Assert.True(reply != null && reply.MessageType == MessageTypes.Error,
                    $"{state}: type {type} sent by {who} was answered with {reply?.MessageType.ToString() ?? "nothing"}");
                Assert.Equal(AccessGuard.TeamModeOffText, MessagePackSerializer.Deserialize<ErrorInfo>(reply!.Payload!).Message);
            }
        }

        // Refused before anything read or changed the store.
        Assert.Equal(before, world.Snapshot());

        foreach (var (who, principal) in world.Callers)
        {
            foreach (var type in ServedWhileNotOn)
            {
                var reply = world.Route(principal, type);

                if (principal?.SessionId != null)
                {
                    // Review R06: a connection that still carries a Team sign-in is served nothing, not even the owner's
                    // library, and is closed ("team mode turned off").
                    Assert.True(reply != null && reply.MessageType == MessageTypes.Error, $"{state}: type {type} sent by {who} was served");
                    Assert.Equal(AccessGuard.SessionEndedText, MessagePackSerializer.Deserialize<ErrorInfo>(reply!.Payload!).Message);
                    continue;
                }

                Assert.True(reply != null && reply.MessageType != MessageTypes.Error,
                    $"{state}: type {type} sent by {who} was refused: " +
                    (reply?.MessageType == MessageTypes.Error ? MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message : "no reply"));
            }
        }
        Assert.Equal(world.ExpectedState, world.Team.Mode.State);
    }

    [Theory]
    [InlineData("never")]
    [InlineData("off")]
    public void With_team_mode_not_on_the_status_and_the_sign_in_keep_their_own_answers(string state)
    {
        using var world = World.In(state);

        var status = MessagePackSerializer.Deserialize<TeamStatusResponse>(world.Route(TeamPrincipal.Owner, MessageTypes.TeamStatusRequest)!.Payload!);
        var signIn = MessagePackSerializer.Deserialize<SignInResponse>(world.Route(null, MessageTypes.SignInRequest)!.Payload!);
        var enable = MessagePackSerializer.Deserialize<TeamEnableResponse>(world.Route(TeamPrincipal.Owner, MessageTypes.TeamEnableRequest)!.Payload!);

        Assert.True(status.Ok);
        Assert.Equal(world.ExpectedState, status.State);
        Assert.Equal(SignInStatus.Failed, signIn.Status);
        Assert.Equal("Team mode is not on.", signIn.Message);
        // Turning Team mode on stays reachable; from another computer it is the service's own refusal, not the guard's.
        Assert.False(enable.Ok);
        Assert.Equal(TeamModeTexts.NotOnServer, enable.Message);
    }

    /// <summary>One engine in one not-on state, the callers a bridge can have there, and what must not change.</summary>
    private sealed class World : IDisposable
    {
        private readonly TeamEngineHarness? _harness;
        private readonly TeamTestKit _kit;
        private readonly EngineComposition _engine;

        private World(TeamEngineHarness? harness, TeamTestKit kit, EngineComposition engine, string expectedState,
            params (string Who, TeamPrincipal? Principal)[] callers)
        {
            _harness = harness;
            _kit = kit;
            _engine = engine;
            ExpectedState = expectedState;
            Callers = callers;
        }

        public string ExpectedState { get; }

        public TeamServices Team => _kit.Services;

        /// <summary>No principal (a loopback socket before its handshake), the owner a classic handshake binds, and a session.</summary>
        public (string Who, TeamPrincipal? Principal)[] Callers { get; }

        public static World In(string state)
        {
            var madeUp = new TeamPrincipal(TeamStore.OwnerUserId, "0123456789abcdef0123456789abcdef");
            switch (state)
            {
                case "never, no store":
                {
                    var kit = new TeamTestKit(webMode: true, create: false);
                    return new World(null, kit, EngineComposition.Build(team: kit.Services), TeamStates.Never,
                        ("no principal", null), ("the classic owner", TeamPrincipal.Owner), ("a made-up session", madeUp));
                }
                case "never":
                {
                    var h = new TeamEngineHarness(on: false, captureAudit: false);
                    return new World(h, h.Kit, h.Engine, TeamStates.Never,
                        ("no principal", null), ("the classic owner", TeamPrincipal.Owner), ("a made-up session", madeUp));
                }
                default:
                {
                    // Turned on, used, turned off: the owner's and an administrator's sessions ended with it, and a
                    // connection that has not closed yet still carries them.
                    var h = new TeamEngineHarness(on: true, captureAudit: false);
                    var admin = h.SignedInUser("alice", BuiltInRoles.Administrator);
                    var off = h.Team.Mode.DisableAsync(new TeamDisableArgs(TeamStore.OwnerUserId, true, TeamDisableRequest.ConfirmText))
                        .GetAwaiter().GetResult();
                    Assert.True(off.Ok, off.Message);
                    h.Team.Mode.LastClearing.GetAwaiter().GetResult();
                    return new World(h, h.Kit, h.Engine, TeamStates.Off,
                        ("no principal", null), ("the classic owner", TeamPrincipal.Owner),
                        ("the owner's ended session", h.OwnerSession), ("an administrator's ended session", admin.Principal));
                }
            }
        }

        /// <summary>Routes one request with an empty body: the guard answers before the body is read.</summary>
        public RpcMessage? Route(TeamPrincipal? principal, int type)
        {
            using (BridgeConnection.Set("sock-" + Guid.NewGuid().ToString("N")))
            {
                // From another computer, so that TeamEnable (served while not on) can never turn this store on.
                BridgeConnection.SetOnServer(false);
                BridgeConnection.SetPrincipal(principal);
                if (principal != null) BridgeConnection.SetAuthenticated(true);
                return _engine.Router.RouteAsync(new RpcMessage
                {
                    MessageType = type,
                    RequestId = 7,
                    Payload = MessagePackSerializer.Serialize(Array.Empty<object>()),
                }, _engine.Context, CancellationToken.None).GetAwaiter().GetResult();
            }
        }

        /// <summary>The store as a refusal must leave it: the same state, key, archives, audit entries and accounts.</summary>
        public string Snapshot()
        {
            var location = _kit.Location;
            if (!File.Exists(location.TeamDbPath)) return "no store";
            var key = Path.Combine(location.KeysFolder, "backup.key");
            var archives = Directory.Exists(location.DefaultBackupFolder) ? Directory.GetFiles(location.DefaultBackupFolder).Length : 0;
            var audit = Team.Audit is AuditLog log ? log.Search(new AuditSearchRequest { Limit = 1 }).Total : -1;
            return string.Join("|",
                Team.Mode.State,
                File.Exists(key) ? Convert.ToHexString(File.ReadAllBytes(key)) : "no key",
                archives,
                audit,
                Team.Accounts.List(includeDeleted: true).Count,
                Team.Connections.Shared.List().Count);
        }

        public void Dispose()
        {
            if (_harness != null) _harness.Dispose();
            else _kit.Dispose();
        }
    }
}
