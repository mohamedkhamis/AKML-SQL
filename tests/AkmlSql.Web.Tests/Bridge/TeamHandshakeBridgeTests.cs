using System.Collections.Concurrent;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using MessagePack;
using Xunit;

namespace AkmlSql.Web.Tests.Bridge;

/// <summary>
/// Spec 048 (T038, contracts/ipc-team.md §2): the browser's side of the Team handshake. The bridge sends the remembered
/// session token (key 7); an engine that answers <c>sign_in_required</c> leaves the socket open for the sign-in, with no
/// reconnect loop; the handshake's Team values are exposed; engine-to-browser notices (request id 0) are raised; and the
/// auto-connect loop treats "sign in required" as a state of its own, not a failure.
/// </summary>
public sealed class TeamHandshakeBridgeTests
{
    private static readonly AccountDto Alice = new() { UserId = "user-alice", Username = "alice", DisplayName = "Alice" };

    private sealed class ScriptedEngine
    {
        public ConcurrentQueue<HandshakeRequest> Handshakes { get; } = new();

        public Func<HandshakeRequest, HandshakeResponse> Answer { get; set; } = _ => new HandshakeResponse { Status = HandshakeStatus.Ok };

        public FakeBridgeWebSocket? Socket { get; private set; }

        public FakeBridgeWebSocket NewSocket()
        {
            Socket = new FakeBridgeWebSocket(frame =>
            {
                var envelope = MessagePackSerializer.Deserialize<RpcMessage>(frame);
                if (envelope.MessageType != MessageTypes.HandshakeRequest)
                    return MessagePackSerializer.Serialize(new RpcMessage { MessageType = envelope.MessageType + 1, RequestId = envelope.RequestId });
                var request = MessagePackSerializer.Deserialize<HandshakeRequest>(envelope.Payload!);
                Handshakes.Enqueue(request);
                return MessagePackSerializer.Serialize(new RpcMessage
                {
                    MessageType = MessageTypes.HandshakeResponse,
                    RequestId = envelope.RequestId,
                    Payload = MessagePackSerializer.Serialize(Answer(request)),
                });
            });
            return Socket;
        }
    }

    private static EngineConnection Localhost() => new() { Id = "engine-1", Name = "This computer", Host = "127.0.0.1", Port = 5081, IsLocalhost = true };

    private static HandshakeResponse SignInRequired() => new()
    {
        Status = HandshakeStatus.SignInRequired,
        ErrorMessage = "Sign in to continue.",
        TeamMode = TeamStates.On,
        EngineVersion = "1.26",
        EngineCapabilities = new[] { "team.v1" },
    };

    [Fact]
    public async Task The_session_token_is_sent_on_the_handshake()
    {
        var engine = new ScriptedEngine();
        var bridge = new EngineBridge(engine.NewSocket, new FakeDiagnosticsRingBuffer());

        await bridge.ConnectAsync(Localhost(), null, null, "raw-token", CancellationToken.None);

        Assert.Equal("raw-token", Assert.Single(engine.Handshakes).SessionToken);
    }

    [Fact]
    public async Task The_four_argument_connect_sends_no_token()
    {
        var engine = new ScriptedEngine();
        var bridge = new EngineBridge(engine.NewSocket, new FakeDiagnosticsRingBuffer());

        await bridge.ConnectAsync(Localhost(), null, null, CancellationToken.None);

        Assert.Null(Assert.Single(engine.Handshakes).SessionToken);
    }

    [Fact]
    public async Task Sign_in_required_keeps_the_socket_open_for_the_sign_in()
    {
        var engine = new ScriptedEngine { Answer = _ => SignInRequired() };
        var bridge = new EngineBridge(engine.NewSocket, new FakeDiagnosticsRingBuffer());
        var states = new List<BridgeState>();
        bridge.StateChanged += states.Add;

        var response = await bridge.ConnectAsync(Localhost(), null, null, CancellationToken.None);

        Assert.Equal(HandshakeStatus.SignInRequired, response.Status);
        Assert.Equal(BridgeState.SignInRequired, bridge.State);
        Assert.DoesNotContain(BridgeState.Failed, states);
        Assert.Equal(BridgeWebSocketState.Open, engine.Socket!.State);

        // The sign-in goes over the same socket.
        await bridge.SendAsync<SignInRequest, SignInResponse>(MessageTypes.SignInRequest, new SignInRequest(), CancellationToken.None);
        Assert.Single(engine.Handshakes);
    }

    // Review R43: this test used to pin "Disconnected, one socket, no retry" for a socket lost on the sign-in page, which left
    // the page with a disabled form and nothing dialling the engine again. The socket is kept while it is open; a lost one is
    // dialled again like an open bridge's, and the engine's answer puts the bridge back to waiting for the sign-in.
    [Fact]
    public async Task A_socket_lost_while_waiting_for_the_sign_in_is_dialled_again_and_waits_for_the_sign_in_again()
    {
        var engine = new ScriptedEngine { Answer = _ => SignInRequired() };
        var sockets = 0;
        await using var bridge = new EngineBridge(() => { sockets++; return engine.NewSocket(); }, new FakeDiagnosticsRingBuffer(),
            tokenVault: null, connections: null, jitterSource: (_, _) => TimeSpan.Zero);
        var states = new List<BridgeState>();
        bridge.StateChanged += states.Add;
        await bridge.ConnectAsync(Localhost(), null, null, "ended-token", CancellationToken.None);

        await engine.Socket!.DisposeAsync();   // the engine restarts: the socket closes under the sign-in page
        await WaitForAsync(() => sockets == 2 && bridge.State == BridgeState.SignInRequired);

        Assert.Contains(BridgeState.Reconnecting, states);
        Assert.DoesNotContain(BridgeState.Disconnected, states);
        Assert.Equal(2, engine.Handshakes.Count);
        Assert.Equal("ended-token", engine.Handshakes.Last().SessionToken);
        Assert.Equal(BridgeWebSocketState.Open, engine.Socket!.State);

        // The sign-in goes over the new socket, and nothing dials a third time.
        await bridge.SendAsync<SignInRequest, SignInResponse>(MessageTypes.SignInRequest, new SignInRequest(), CancellationToken.None);
        await Task.Delay(700);
        Assert.Equal(2, sockets);
    }

    [Fact]
    public async Task A_disconnect_asked_for_while_waiting_for_the_sign_in_dials_nothing_again()
    {
        var engine = new ScriptedEngine { Answer = _ => SignInRequired() };
        var sockets = 0;
        var bridge = new EngineBridge(() => { sockets++; return engine.NewSocket(); }, new FakeDiagnosticsRingBuffer(),
            tokenVault: null, connections: null, jitterSource: (_, _) => TimeSpan.Zero);
        await bridge.ConnectAsync(Localhost(), null, null, CancellationToken.None);

        await bridge.DisconnectAsync();
        await Task.Delay(700);

        Assert.Equal(BridgeState.Disconnected, bridge.State);
        Assert.Equal(1, sockets);
    }

    [Fact]
    public async Task The_team_values_of_the_handshake_are_exposed_and_cleared_on_disconnect()
    {
        var engine = new ScriptedEngine
        {
            Answer = _ => new HandshakeResponse
            {
                Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, Account = Alice, CanManageTeamHere = true,
            },
        };
        var bridge = new EngineBridge(engine.NewSocket, new FakeDiagnosticsRingBuffer());

        await bridge.ConnectAsync(Localhost(), null, null, "raw-token", CancellationToken.None);

        Assert.Equal(TeamStates.On, bridge.TeamMode);
        Assert.Equal("alice", bridge.Account!.Username);
        Assert.True(bridge.CanManageTeamHere);
        Assert.NotNull(bridge.LastHandshake);

        await bridge.DisconnectAsync();

        Assert.Null(bridge.LastHandshake);
        Assert.Null(bridge.TeamMode);
        Assert.Null(bridge.Account);
        Assert.False(bridge.CanManageTeamHere);
    }

    [Fact]
    public async Task A_sign_in_required_handshake_still_tells_the_team_mode()
    {
        var engine = new ScriptedEngine { Answer = _ => SignInRequired() };
        var bridge = new EngineBridge(engine.NewSocket, new FakeDiagnosticsRingBuffer());

        await bridge.ConnectAsync(Localhost(), null, null, CancellationToken.None);

        Assert.Equal(TeamStates.On, bridge.TeamMode);
        Assert.Null(bridge.Account);
    }

    [Fact]
    public async Task A_notice_frame_raises_notification_received()
    {
        var engine = new ScriptedEngine();
        var bridge = new EngineBridge(engine.NewSocket, new FakeDiagnosticsRingBuffer());
        var received = new TaskCompletionSource<RpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge.NotificationReceived += m => received.TrySetResult(m);
        await bridge.ConnectAsync(Localhost(), null, null, CancellationToken.None);

        engine.Socket!.Push(MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = MessageTypes.AccountNotice,
            RequestId = 0,
            Payload = MessagePackSerializer.Serialize(new AccountNoticeMessage { Kind = AccountNoticeKinds.PermissionsChanged }),
        }));

        var notice = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MessageTypes.AccountNotice, notice.MessageType);
        Assert.Equal(AccountNoticeKinds.PermissionsChanged, MessagePackSerializer.Deserialize<AccountNoticeMessage>(notice.Payload!).Kind);
    }

    [Fact]
    public async Task Auto_connect_reports_sign_in_required_as_its_own_state_not_a_failure()
    {
        var engine = new ScriptedEngine { Answer = _ => SignInRequired() };
        var store = new FakeConnectionStore();
        var vault = new FakePairingTokenVault();
        var diagnostics = new FakeDiagnosticsRingBuffer();
        await store.AddAsync(Localhost());
        await store.SetActiveIdAsync("engine-1");
        var userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), store, new InMemoryWebCryptoWrapper());
        await using var bridge = new EngineBridge(engine.NewSocket, diagnostics, vault, store);
        await using var auto = new EngineAutoConnect(bridge, store, vault, diagnostics, pageEngine: null, userData: userData);
        var changes = 0;
        auto.FailureChanged += () => changes++;

        await auto.StartAsync();
        await WaitForAsync(() => auto.SignInRequired);

        Assert.True(auto.SignInRequired);
        Assert.Null(auto.LastFailure);
        Assert.Equal(BridgeState.SignInRequired, bridge.State);
        Assert.Single(engine.Handshakes);
        // The state flips when the bridge answers; the record is written a moment later by the same attempt.
        for (var i = 0; i < 300 && (await userData.GetRecordAsync("engine-1"))?.TeamMode != true; i++) await Task.Delay(10);
        Assert.True((await userData.GetRecordAsync("engine-1"))!.TeamMode, "the handshake's Team mode is remembered");
        Assert.True(changes > 0, "the status bar is told");
    }

    [Fact]
    public async Task Auto_connect_sends_the_remembered_token_of_the_active_engine()
    {
        var engine = new ScriptedEngine
        {
            Answer = r => r.SessionToken == "remembered"
                ? new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, Account = Alice }
                : SignInRequired(),
        };
        var store = new FakeConnectionStore();
        var vault = new FakePairingTokenVault();
        var diagnostics = new FakeDiagnosticsRingBuffer();
        await store.AddAsync(Localhost());
        await store.SetActiveIdAsync("engine-1");
        var userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), store, new InMemoryWebCryptoWrapper());
        await userData.SaveSignInAsync("engine-1", "user-alice", "alice", "remembered");
        await userData.InitializeAsync();
        await using var bridge = new EngineBridge(engine.NewSocket, diagnostics, vault, store);
        await using var auto = new EngineAutoConnect(bridge, store, vault, diagnostics, pageEngine: null, userData: userData);

        await auto.StartAsync();
        await WaitForAsync(() => bridge.State == BridgeState.Open);

        Assert.Equal("remembered", Assert.Single(engine.Handshakes).SessionToken);
        Assert.False(auto.SignInRequired);
        Assert.Equal("alice", bridge.Account!.Username);
    }

    [Fact]
    public async Task Without_team_mode_the_handshake_is_unchanged()
    {
        var engine = new ScriptedEngine();
        var store = new FakeConnectionStore();
        var vault = new FakePairingTokenVault();
        var diagnostics = new FakeDiagnosticsRingBuffer();
        await store.AddAsync(Localhost());
        await store.SetActiveIdAsync("engine-1");
        var userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), store, new InMemoryWebCryptoWrapper());
        await using var bridge = new EngineBridge(engine.NewSocket, diagnostics, vault, store);
        await using var auto = new EngineAutoConnect(bridge, store, vault, diagnostics, pageEngine: null, userData: userData);

        await auto.StartAsync();
        await WaitForAsync(() => bridge.State == BridgeState.Open);

        Assert.Null(Assert.Single(engine.Handshakes).SessionToken);
        Assert.False(auto.SignInRequired);
        Assert.Null(bridge.TeamMode);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
