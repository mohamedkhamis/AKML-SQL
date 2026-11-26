using System.Net.WebSockets;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using MessagePack;

namespace AkmlSql.Web.E2E.Tests.Harness;

/// <summary>
/// Spec 048 (T049): a WebSocket client that speaks the engine's MessagePack <see cref="RpcMessage"/> protocol — handshake and
/// sign-in, then the administration calls — so a browser test can seed users, roles and policy without driving the UI.
/// It sends no Origin header, as a non-browser client may on loopback.
/// </summary>
public sealed class TeamTestClient : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();
    private int _nextId;

    private TeamTestClient()
    {
    }

    public AccountDto? Account { get; private set; }

    public string? SessionToken { get; private set; }

    /// <summary>Connects to the sandbox engine and signs in as <paramref name="username"/>.</summary>
    public static async Task<TeamTestClient> SignInAsync(int port, string username, string password)
    {
        var client = new TeamTestClient();
        await client._socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/"), CancellationToken.None);
        var handshake = await client.SendAsync<HandshakeRequest, HandshakeResponse>(MessageTypes.HandshakeRequest,
            new HandshakeRequest { ProtocolVersionMin = 1, ProtocolVersionMax = 1, ClientInstanceId = Guid.NewGuid().ToString("N"), BrowserLabel = "Test client" });
        if (handshake.Status != HandshakeStatus.SignInRequired)
            throw new InvalidOperationException($"Expected sign_in_required, got {handshake.Status}: {handshake.ErrorMessage}");
        var signIn = await client.SendAsync<SignInRequest, SignInResponse>(MessageTypes.SignInRequest,
            new SignInRequest { Username = username, Password = password, BrowserLabel = "Test client" });
        if (signIn.Status != SignInStatus.Ok) throw new InvalidOperationException($"Sign-in failed: {signIn.Status} {signIn.Message}");
        client.Account = signIn.Account;
        client.SessionToken = signIn.SessionToken;
        return client;
    }

    public Task<UserAdminResponse> UsersAsync(UserAdminRequest request) =>
        SendAsync<UserAdminRequest, UserAdminResponse>(MessageTypes.UserAdminRequest, request);

    /// <summary>Creates a user with <paramref name="temporaryPassword"/> (a change is due at the first sign-in).</summary>
    public async Task<UserDto> CreateUserAsync(string username, string temporaryPassword, params string[] roleIds)
    {
        var reply = await UsersAsync(new UserAdminRequest
        {
            Action = UserAdminActions.Create,
            User = new UserEditDto { Username = username, DisplayName = username, RoleIds = roleIds },
            TemporaryPassword = temporaryPassword,
        });
        if (!reply.Ok) throw new InvalidOperationException("Create failed: " + string.Join(" ", reply.Problems));
        return reply.Users.Single();
    }

    public Task<RoleAdminResponse> RolesAsync() =>
        SendAsync<RoleAdminRequest, RoleAdminResponse>(MessageTypes.RoleAdminRequest, new RoleAdminRequest { Action = RoleAdminActions.List });

    public Task<TeamPolicyResponse> PolicyAsync(TeamPolicyRequest request) =>
        SendAsync<TeamPolicyRequest, TeamPolicyResponse>(MessageTypes.TeamPolicyRequest, request);

    /// <summary>Spec 048 (US5): a notification (request id 0, no reply), such as <c>ConnectionChanged</c>.</summary>
    public async Task NotifyAsync<TPayload>(int type, TPayload payload)
    {
        var frame = MessagePackSerializer.Serialize(new RpcMessage { MessageType = type, RequestId = 0, Payload = MessagePackSerializer.Serialize(payload) });
        await _socket.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, CancellationToken.None);
    }

    /// <summary>Any request; the engine's error envelope becomes an exception with its text.</summary>
    public async Task<TResponse> SendAsync<TRequest, TResponse>(int type, TRequest request)
    {
        var id = Interlocked.Increment(ref _nextId);
        var frame = MessagePackSerializer.Serialize(new RpcMessage { MessageType = type, RequestId = id, Payload = MessagePackSerializer.Serialize(request) });
        await _socket.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, true, CancellationToken.None);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (true)
        {
            using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            WebSocketReceiveResult result;
            do
            {
                result = await _socket.ReceiveAsync(new ArraySegment<byte>(buffer), cts.Token);
                if (result.MessageType == WebSocketMessageType.Close) throw new InvalidOperationException("Closed: " + _socket.CloseStatusDescription);
                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            var reply = MessagePackSerializer.Deserialize<RpcMessage>(ms.ToArray());
            if (reply.RequestId != id) continue;   // a notice (request id 0)
            if (reply.MessageType == MessageTypes.Error)
                throw new InvalidOperationException(MessagePackSerializer.Deserialize<ErrorInfo>(reply.Payload!).Message);
            return MessagePackSerializer.Deserialize<TResponse>(reply.Payload!);
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket.State == WebSocketState.Open)
                await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
        }
        catch (WebSocketException)
        {
            // The engine closed first.
        }
        _socket.Dispose();
    }
}
