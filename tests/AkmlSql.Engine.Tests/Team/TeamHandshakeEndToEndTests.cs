using System.Net.WebSockets;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Access;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Transports;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T045, contracts/ipc-team.md §2, authorization.md §1/§3): Team mode end to end — a real WebSocket transport, the
/// router and the Team services over a temporary store with Team mode on. A browser without a token must sign in; a sign-in
/// gives a token that a reconnect is accepted with; every ✗ type is refused over the bridge; disabling a user closes its
/// socket with 1008 within 5 s; and a password change that is due holds.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public sealed class TeamHandshakeEndToEndTests : IAsyncLifetime
{
    private const string OwnerPassword = "owner violet harbor lamp";
    private const string UserPassword = "member tangerine river";

    private readonly TeamTestKit _kit = new();
    private EngineComposition _engine = null!;
    private WebSocketTransport _transport = null!;
    private int _port;

    public async Task InitializeAsync()
    {
        _engine = EngineComposition.Build(team: _kit.Services);
        var on = await _kit.Services.Mode.EnableAsync(new TeamEnableArgs("khamis", "Owner", OwnerPassword, "backup passphrase long", true));
        Assert.True(on.Ok, string.Join(" ", on.Problems));
        await _kit.Services.Mode.LastClearing;

        for (var attempt = 0; attempt < 5; attempt++)
        {
            _port = 56291 + Random.Shared.Next(1000, 8000);
            var transport = new WebSocketTransport(new WebSocketTransportOptions
            {
                BindAddress = "127.0.0.1",
                Port = _port,
                RequireSignIn = () => _kit.Services.Mode.IsOn,
                LocalAddresses = new LocalAddresses(),
                WindowsSignInAsBrowserUser = false,
            });
            transport.RequestReceived += (msg, ct) => _engine.Router.RouteAsync(msg, _engine.Context, ct);
            try
            {
                await transport.StartAsync(CancellationToken.None);
                _transport = transport;
                return;
            }
            catch (InvalidOperationException)
            {
                await transport.DisposeAsync();
            }
        }
        throw new InvalidOperationException("Could not bind a free localhost port for the test.");
    }

    public async Task DisposeAsync()
    {
        await _transport.DisposeAsync();
        _kit.Dispose();
    }

    [Fact]
    public async Task A_handshake_without_a_token_must_sign_in_and_may_manage_team_mode_on_loopback()
    {
        using var client = await ConnectAsync();

        var reply = await HandshakeAsync(client, token: null);

        Assert.Equal(HandshakeStatus.SignInRequired, reply.Status);
        Assert.Equal(TeamStates.On, reply.TeamMode);
        Assert.True(reply.CanManageTeamHere);
        Assert.Contains(Capabilities.TeamV1, reply.EngineCapabilities);

        // Nothing else is routed before the sign-in.
        var ping = await RoundTripAsync(client, MessageTypes.Ping, new object());
        Assert.Equal(MessageTypes.Error, ping.MessageType);
    }

    [Fact]
    public async Task A_sign_in_gives_a_token_that_a_reconnect_is_accepted_with()
    {
        CreateUser("alice", mustChange: false);
        string token;
        using (var first = await ConnectAsync())
        {
            await HandshakeAsync(first, token: null);
            var signIn = Parse<SignInResponse>(await RoundTripAsync(first, MessageTypes.SignInRequest,
                new SignInRequest { Username = "alice", Password = UserPassword, BrowserLabel = "Edge" }));
            Assert.Equal(SignInStatus.Ok, signIn.Status);
            token = signIn.SessionToken!;

            var account = Parse<AccountGetResponse>(await RoundTripAsync(first, MessageTypes.AccountGetRequest, new AccountGetRequest()));
            Assert.Equal("alice", account.Account!.Username);
        }

        using var second = await ConnectAsync();
        var reply = await HandshakeAsync(second, token);

        Assert.Equal(HandshakeStatus.Ok, reply.Status);
        Assert.Equal("alice", reply.Account!.Username);
        Assert.NotEqual(MessageTypes.Error, (await RoundTripAsync(second, MessageTypes.AccountGetRequest, new AccountGetRequest())).MessageType);
    }

    // UI test 2026-12-29, SI-21: a link that drops gave a session nobody used another idle period, by the page's own handshake
    // and the reads after it. A page that is opened, a Ping and what comes later still count.
    [Fact]
    public async Task A_page_that_connects_again_by_itself_is_no_activity()
    {
        CreateUser("alice", mustChange: false);
        var page = Guid.NewGuid().ToString("N");
        SignInResponse signIn;
        using (var first = await ConnectAsync())
        {
            await HandshakeAsync(first, token: null, page);
            signIn = Parse<SignInResponse>(await RoundTripAsync(first, MessageTypes.SignInRequest,
                new SignInRequest { Username = "alice", Password = UserPassword }));
        }
        var session = signIn.Account!.SignInSessionId;
        DateTimeOffset LastActivity() => _kit.Services.Sessions.Get(session)!.LastActivityUtc;
        var signedInAt = LastActivity();

        _kit.Advance(TimeSpan.FromMinutes(10));
        using (var again = await ConnectAsync())
        {
            Assert.Equal(HandshakeStatus.Ok, (await HandshakeAsync(again, signIn.SessionToken, page)).Status);
            await RoundTripAsync(again, MessageTypes.ProfileList, new object());
            Assert.Equal(signedInAt, LastActivity());

            await RoundTripAsync(again, MessageTypes.Ping, new object());
            Assert.Equal(_kit.Now, LastActivity());
        }

        _kit.Advance(TimeSpan.FromMinutes(10));
        using var opened = await ConnectAsync();
        await HandshakeAsync(opened, signIn.SessionToken);   // another page: somebody opened it
        Assert.Equal(_kit.Now, LastActivity());
    }

    [Fact]
    public async Task Every_refused_row_is_refused_over_the_bridge_even_for_the_owner()
    {
        using var client = await SignedInAsync("khamis", OwnerPassword);

        foreach (var (type, rule) in TeamAccessMap.Rules.Where(r => r.Value.Kind is TeamAccessKind.NotOverBridge or TeamAccessKind.NotWhileOn))
        {
            var reply = await RoundTripAsync(client, type, new object());
            Assert.True(reply.MessageType == MessageTypes.Error, $"type {type} was answered with {reply.MessageType}");
            Assert.Equal(AccessGuard.NotInTeamModeText, MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message);
        }
    }

    [Fact]
    public async Task An_unknown_type_is_refused_rather_than_left_unanswered()
    {
        using var client = await SignedInAsync("khamis", OwnerPassword);

        var reply = await RoundTripAsync(client, 9999, new object());

        Assert.Equal(MessageTypes.Error, reply.MessageType);
        Assert.Equal(AccessGuard.NoRuleText, MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message);
    }

    [Fact]
    public async Task Disabling_a_user_closes_its_socket_with_1008_within_5_seconds()
    {
        var userId = CreateUser("dan", mustChange: false);
        using var client = await SignedInAsync("dan", UserPassword);

        Assert.True(_kit.Services.Accounts.Disable(userId, TeamStore.OwnerUserId).Ok);
        _kit.Services.Sessions.EndAllOf(userId, "disabled");

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        WebSocketReceiveResult result;
        do
        {
            result = await client.ReceiveAsync(new ArraySegment<byte>(new byte[4096]), cts.Token);
        }
        while (result.MessageType != WebSocketMessageType.Close);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, client.CloseStatus);
        Assert.Equal("session ended: disabled", client.CloseStatusDescription);
    }

    [Fact]
    public async Task A_password_change_that_is_due_holds_end_to_end()
    {
        CreateUser("eve", mustChange: true);
        using var client = await SignedInAsync("eve", UserPassword);

        var refused = await RoundTripAsync(client, MessageTypes.SessionListRequest, new SessionListRequest());
        Assert.Equal(MessageTypes.Error, refused.MessageType);
        Assert.Equal(AccessGuard.PasswordChangeDueText, MessagePackSerializer.Deserialize<ErrorInfo>(refused.Payload!).Message);

        var change = Parse<PasswordChangeResponse>(await RoundTripAsync(client, MessageTypes.PasswordChangeRequest,
            new PasswordChangeRequest { CurrentPassword = UserPassword, NewPassword = "a fresh long passphrase" }));
        Assert.True(change.Ok, string.Join(" ", change.Problems));

        Assert.True(Parse<SessionListResponse>(await RoundTripAsync(client, MessageTypes.SessionListRequest, new SessionListRequest())).Ok);
    }

    // --- helpers ---------------------------------------------------------------------------------------

    private string CreateUser(string username, bool mustChange)
    {
        var created = _kit.Services.Accounts.Create(new UserEdit { Username = username, DisplayName = username, RoleIds = new[] { BuiltInRoles.Developer } },
            UserPassword, TeamStore.OwnerUserId);
        Assert.True(created.Ok, string.Join(" ", created.Problems));
        if (!mustChange)
        {
            _kit.Exec("UPDATE users SET must_change_password = 0 WHERE id = $u", ("$u", created.User!.Id));
            _kit.Services.Permissions.Invalidate(created.User.Id);
        }
        return created.User!.Id;
    }

    private async Task<ClientWebSocket> SignedInAsync(string username, string password)
    {
        var client = await ConnectAsync();
        await HandshakeAsync(client, token: null);
        var signIn = Parse<SignInResponse>(await RoundTripAsync(client, MessageTypes.SignInRequest,
            new SignInRequest { Username = username, Password = password }));
        Assert.Equal(SignInStatus.Ok, signIn.Status);
        return client;
    }

    private async Task<ClientWebSocket> ConnectAsync()
    {
        var client = new ClientWebSocket();
        await client.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}/"), CancellationToken.None);
        return client;
    }

    private async Task<HandshakeResponse> HandshakeAsync(ClientWebSocket client, string? token, string? page = null) =>
        Parse<HandshakeResponse>(await RoundTripAsync(client, MessageTypes.HandshakeRequest,
            new HandshakeRequest { ProtocolVersionMin = 1, ProtocolVersionMax = 1, SessionToken = token, ClientInstanceId = page ?? Guid.NewGuid().ToString("N") }));

    private int _nextId;

    private async Task<RpcMessage> RoundTripAsync(ClientWebSocket client, int type, object payload)
    {
        var id = Interlocked.Increment(ref _nextId);
        var frame = MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = type,
            RequestId = id,
            Payload = MessagePackSerializer.Serialize(payload.GetType(), payload),
        });
        await client.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, CancellationToken.None);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (true)
        {
            using var ms = new MemoryStream();
            var buffer = new byte[8192];
            WebSocketReceiveResult result;
            do
            {
                result = await client.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                if (result.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("closed: " + client.CloseStatusDescription);
                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);
            var reply = MessagePackSerializer.Deserialize<RpcMessage>(ms.ToArray());
            if (reply.RequestId == id) return reply;   // a notice (request id 0) may come in between
        }
    }

    private static T Parse<T>(RpcMessage reply)
    {
        Assert.NotEqual(MessageTypes.Error, reply.MessageType);
        return MessagePackSerializer.Deserialize<T>(reply.Payload!);
    }
}
