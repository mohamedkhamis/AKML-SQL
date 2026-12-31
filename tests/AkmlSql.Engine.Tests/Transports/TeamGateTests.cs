using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Transports;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Transports;

/// <summary>
/// Spec 048 (T027, contracts/ipc-team.md §2.2): with Team mode on, a connection may send only <c>HandshakeRequest</c> and
/// <c>SignInRequest</c> until a handler marks it authenticated (<see cref="BridgeConnection.IsAuthenticated"/>); both are
/// answered on the read loop, so the gate is settled before the next frame. Everything else gets the existing
/// "Authentication required" envelope and never reaches the router. With Team mode not on, nothing changes.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamGateTests
{
    private const int PingType = 9201;
    private const int SlowType = 9202;
    private const int FastType = 9203;
    private const int ProbeType = 9204;

    private static readonly TeamPrincipal Alice = new("user-alice", "session-a1");

    private static int NextPort() => 55291 + Random.Shared.Next(1000, 8000);

    // --- Team mode on ------------------------------------------------------------------------

    [Fact]
    public async Task Before_sign_in_a_request_gets_authentication_required_and_is_never_routed()
    {
        var routed = new ConcurrentQueue<int>();
        await using var host = await GateHost.StartAsync(requireSignIn: true, (request, _) =>
        {
            routed.Enqueue(request.MessageType);
            return Task.FromResult<RpcMessage?>(Reply(request));
        });
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = PingType, RequestId = 7 });
        var reply = await ReceiveAsync(client);

        Assert.Equal(MessageTypes.Error, reply.MessageType);
        Assert.Equal(7, reply.RequestId);
        Assert.Contains("Authentication required", ErrorText(reply), StringComparison.Ordinal);
        Assert.Empty(routed);
    }

    [Theory]
    [InlineData(MessageTypes.HandshakeRequest)]
    [InlineData(MessageTypes.SignInRequest)]
    public async Task Handshake_and_sign_in_are_routed_before_authentication(int type)
    {
        var routed = new ConcurrentQueue<int>();
        await using var host = await GateHost.StartAsync(requireSignIn: true, (request, _) =>
        {
            routed.Enqueue(request.MessageType);
            return Task.FromResult<RpcMessage?>(Reply(request));
        });
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = type, RequestId = 1 });
        var reply = await ReceiveAsync(client);

        Assert.Equal(type + 1000, reply.MessageType);
        Assert.Equal(new[] { type }, routed.ToArray());
    }

    [Fact]
    public async Task An_ok_handshake_without_the_holder_flag_does_not_open_the_gate()
    {
        // In Team mode only the handler's verdict on the connection counts, not a reply that reads as "ok".
        await using var host = await GateHost.StartAsync(requireSignIn: true, (request, _) =>
            Task.FromResult<RpcMessage?>(request.MessageType == MessageTypes.HandshakeRequest
                ? HandshakeOk(request)
                : Reply(request)));
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.HandshakeRequest, RequestId = 1 });
        Assert.Equal(MessageTypes.HandshakeResponse, (await ReceiveAsync(client)).MessageType);

        await SendAsync(client, new RpcMessage { MessageType = PingType, RequestId = 2 });
        var reply = await ReceiveAsync(client);
        Assert.Equal(MessageTypes.Error, reply.MessageType);
        Assert.Contains("Authentication required", ErrorText(reply), StringComparison.Ordinal);
    }

    [Fact]
    public async Task After_sign_in_marks_the_connection_the_next_request_is_routed_and_answered_off_the_read_loop()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await GateHost.StartAsync(requireSignIn: true, async (request, _) =>
        {
            switch (request.MessageType)
            {
                case MessageTypes.SignInRequest:
                    await Task.Yield();   // a child async context, as the router's
                    BridgeConnection.SetPrincipal(Alice);
                    BridgeConnection.SetAuthenticated(true);
                    return Reply(request);
                case SlowType:
                    await release.Task;
                    return Reply(request);
                case ProbeType:
                    return Reply(request, TeamPrincipal.Current?.UserId ?? "(none)");
                default:
                    return Reply(request);
            }
        });
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.SignInRequest, RequestId = 1 });
        Assert.Equal(MessageTypes.SignInRequest + 1000, (await ReceiveAsync(client)).MessageType);

        // A slow request does not hold up the next one: requests are answered off the read loop once the gate is open.
        await SendAsync(client, new RpcMessage { MessageType = SlowType, RequestId = 2 });
        await SendAsync(client, new RpcMessage { MessageType = FastType, RequestId = 3 });
        var first = await ReceiveAsync(client);
        Assert.Equal(3, first.RequestId);

        release.SetResult();
        Assert.Equal(2, (await ReceiveAsync(client)).RequestId);

        await SendAsync(client, new RpcMessage { MessageType = ProbeType, RequestId = 4 });
        var probe = await ReceiveAsync(client);
        Assert.Equal("user-alice", MessagePackSerializer.Deserialize<string>(probe.Payload!));
    }

    [Fact]
    public async Task A_refused_sign_in_leaves_the_gate_closed()
    {
        await using var host = await GateHost.StartAsync(requireSignIn: true, (request, _) =>
            Task.FromResult<RpcMessage?>(Reply(request)));   // answers, but never marks the connection
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.SignInRequest, RequestId = 1 });
        await ReceiveAsync(client);
        await SendAsync(client, new RpcMessage { MessageType = PingType, RequestId = 2 });

        Assert.Equal(MessageTypes.Error, (await ReceiveAsync(client)).MessageType);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task On_server_comes_from_the_peer_address_through_the_local_address_source(bool local)
    {
        var seen = new ConcurrentQueue<IPAddress?>();
        var addresses = new FakeLocalAddresses(local, seen);
        await using var host = await GateHost.StartAsync(requireSignIn: true, (request, _) =>
            Task.FromResult<RpcMessage?>(Reply(request, BridgeConnection.IsOnServer)), addresses);
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.HandshakeRequest, RequestId = 1 });
        var reply = await ReceiveAsync(client);

        Assert.Equal(local, MessagePackSerializer.Deserialize<bool>(reply.Payload!));
        Assert.True(IPAddress.IsLoopback(Assert.Single(seen)!));
    }

    [Fact]
    public async Task Without_a_local_address_source_no_browser_is_on_the_server()
    {
        await using var host = await GateHost.StartAsync(requireSignIn: true, (request, _) =>
            Task.FromResult<RpcMessage?>(Reply(request, BridgeConnection.IsOnServer)), localAddresses: null);
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.HandshakeRequest, RequestId = 1 });

        Assert.False(MessagePackSerializer.Deserialize<bool>((await ReceiveAsync(client)).Payload!));
    }

    [Fact]
    public async Task A_notification_to_the_user_is_written_as_a_request_id_0_frame()
    {
        await using var host = await GateHost.StartAsync(requireSignIn: true, (request, _) =>
        {
            if (request.MessageType == MessageTypes.SignInRequest)
            {
                BridgeConnection.SetPrincipal(Alice);
                BridgeConnection.SetAuthenticated(true);
            }
            return Task.FromResult<RpcMessage?>(Reply(request));
        });
        using var client = await host.ConnectAsync();
        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.SignInRequest, RequestId = 1 });
        await ReceiveAsync(client);

        var notice = new RpcMessage
        {
            MessageType = MessageTypes.AccountNotice,
            RequestId = 0,
            Payload = MessagePackSerializer.Serialize(new AccountNoticeMessage { Kind = AccountNoticeKinds.PermissionsChanged }),
        };
        Assert.Equal(1, BridgeConnection.NotifyUser("user-alice", notice));

        var frame = await ReceiveAsync(client);
        Assert.Equal(MessageTypes.AccountNotice, frame.MessageType);
        Assert.Equal(0, frame.RequestId);
        Assert.Equal(AccountNoticeKinds.PermissionsChanged,
            MessagePackSerializer.Deserialize<AccountNoticeMessage>(frame.Payload!).Kind);
    }

    [Fact]
    public async Task A_close_by_sign_in_session_sends_1008_with_the_reason()
    {
        await using var host = await GateHost.StartAsync(requireSignIn: true, (request, _) =>
        {
            BridgeConnection.SetPrincipal(Alice);
            BridgeConnection.SetAuthenticated(true);
            return Task.FromResult<RpcMessage?>(Reply(request));
        });
        using var client = await host.ConnectAsync();
        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.SignInRequest, RequestId = 1 });
        await ReceiveAsync(client);

        Assert.Equal(1, BridgeConnection.CloseConnectionsForSignInSessions(new[] { "session-a1" }, "session ended: signed_out"));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var result = await client.ReceiveAsync(new ArraySegment<byte>(new byte[256]), cts.Token);
        Assert.Equal(WebSocketMessageType.Close, result.MessageType);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, client.CloseStatus);
        Assert.Equal("session ended: signed_out", client.CloseStatusDescription);
    }

    // --- Team mode not on: unchanged -----------------------------------------------------------

    [Fact]
    public async Task Without_team_mode_loopback_connections_are_open_at_once()
    {
        await using var host = await GateHost.StartAsync(requireSignIn: false, (request, _) =>
            Task.FromResult<RpcMessage?>(Reply(request)));
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = PingType, RequestId = 5 });
        var reply = await ReceiveAsync(client);

        Assert.Equal(PingType + 1000, reply.MessageType);
        Assert.Equal(5, reply.RequestId);
    }

    [Fact]
    public async Task Without_team_mode_a_sign_in_request_is_routed_like_any_other()
    {
        var routed = new ConcurrentQueue<int>();
        await using var host = await GateHost.StartAsync(requireSignIn: false, (request, _) =>
        {
            routed.Enqueue(request.MessageType);
            return Task.FromResult<RpcMessage?>(Reply(request));
        });
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.SignInRequest, RequestId = 1 });
        await ReceiveAsync(client);

        Assert.Equal(new[] { MessageTypes.SignInRequest }, routed.ToArray());
    }

    [Fact]
    public async Task With_pairing_required_and_no_team_mode_the_classic_handshake_gate_holds()
    {
        // The PIN gate: only HandshakeRequest is admitted (not SignInRequest), and an Ok reply opens it.
        await using var host = await GateHost.StartAsync(requireSignIn: false, (request, _) =>
            Task.FromResult<RpcMessage?>(request.MessageType == MessageTypes.HandshakeRequest
                ? HandshakeOk(request)
                : Reply(request)), requirePairing: true);
        using var client = await host.ConnectAsync();

        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.SignInRequest, RequestId = 1 });
        var refused = await ReceiveAsync(client);
        Assert.Equal(MessageTypes.Error, refused.MessageType);
        Assert.Contains("complete the pairing handshake", ErrorText(refused), StringComparison.Ordinal);

        await SendAsync(client, new RpcMessage { MessageType = MessageTypes.HandshakeRequest, RequestId = 2 });
        Assert.Equal(MessageTypes.HandshakeResponse, (await ReceiveAsync(client)).MessageType);

        await SendAsync(client, new RpcMessage { MessageType = PingType, RequestId = 3 });
        Assert.Equal(PingType + 1000, (await ReceiveAsync(client)).MessageType);
    }

    [Fact]
    public void A_lan_binding_without_a_certificate_still_refuses_to_start_with_sign_in_required()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new WebSocketTransport(new WebSocketTransportOptions
        {
            BindAddress = "0.0.0.0",
            Port = 53997,
            TlsCertPath = string.Empty,
            RequireSignIn = () => true,
        }));
        Assert.Contains("FR-013a", ex.Message, StringComparison.Ordinal);
    }

    // --- Harness -------------------------------------------------------------------------------

    private static RpcMessage Reply(RpcMessage request, object? payload = null) => new()
    {
        MessageType = request.MessageType + 1000,
        RequestId = request.RequestId,
        Payload = payload == null ? request.Payload : MessagePackSerializer.Serialize(payload),
    };

    private static RpcMessage HandshakeOk(RpcMessage request) => new()
    {
        MessageType = MessageTypes.HandshakeResponse,
        RequestId = request.RequestId,
        Payload = MessagePackSerializer.Serialize(new HandshakeResponse { Status = HandshakeStatus.Ok }),
    };

    private static string ErrorText(RpcMessage reply) =>
        MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message ?? string.Empty;

    private static Task SendAsync(ClientWebSocket client, RpcMessage message) =>
        client.SendAsync(new ArraySegment<byte>(MessagePackSerializer.Serialize(message)), WebSocketMessageType.Binary, true, CancellationToken.None);

    private static async Task<RpcMessage> ReceiveAsync(ClientWebSocket client)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var ms = new MemoryStream();
        var buffer = new byte[4096];
        WebSocketReceiveResult result;
        do
        {
            result = await client.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
            if (result.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("closed: " + client.CloseStatusDescription);
            ms.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);
        return MessagePackSerializer.Deserialize<RpcMessage>(ms.ToArray());
    }

    private sealed class FakeLocalAddresses(bool local, ConcurrentQueue<IPAddress?> seen) : ILocalAddresses
    {
        public bool IsLocal(IPAddress? address)
        {
            seen.Enqueue(address);
            return local;
        }
    }

    private sealed class GateHost : IAsyncDisposable
    {
        private GateHost(WebSocketTransport transport, int port)
        {
            Transport = transport;
            Port = port;
        }

        public WebSocketTransport Transport { get; }

        public int Port { get; }

        public static Task<GateHost> StartAsync(
            bool requireSignIn, Func<RpcMessage, CancellationToken, Task<RpcMessage?>> handler) =>
            StartAsync(requireSignIn, handler, new LocalAddresses(() => Array.Empty<IPAddress>()));

        public static async Task<GateHost> StartAsync(
            bool requireSignIn,
            Func<RpcMessage, CancellationToken, Task<RpcMessage?>> handler,
            ILocalAddresses? localAddresses,
            bool requirePairing = false)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var port = NextPort();
                var transport = new WebSocketTransport(new WebSocketTransportOptions
                {
                    BindAddress = "127.0.0.1",
                    Port = port,
                    RequirePairingToken = requirePairing,
                    RequireSignIn = () => requireSignIn,
                    LocalAddresses = localAddresses,
                    WindowsSignInAsBrowserUser = false,
                });
                transport.RequestReceived += handler;
                try
                {
                    await transport.StartAsync(CancellationToken.None);
                    return new GateHost(transport, port);
                }
                catch (InvalidOperationException)
                {
                    await transport.DisposeAsync();
                }
            }
            throw new InvalidOperationException("Could not bind a free localhost port for the test.");
        }

        public static Task<GateHost> StartAsync(
            bool requireSignIn, Func<RpcMessage, CancellationToken, Task<RpcMessage?>> handler, bool requirePairing) =>
            StartAsync(requireSignIn, handler, new LocalAddresses(() => Array.Empty<IPAddress>()), requirePairing);

        public async Task<ClientWebSocket> ConnectAsync()
        {
            var client = new ClientWebSocket();
            await client.ConnectAsync(new Uri($"ws://127.0.0.1:{Port}/"), CancellationToken.None);
            return client;
        }

        public ValueTask DisposeAsync() => Transport.DisposeAsync();
    }
}
