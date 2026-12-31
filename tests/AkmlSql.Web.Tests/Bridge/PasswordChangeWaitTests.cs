using System.Collections.Concurrent;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using MessagePack;
using Xunit;

namespace AkmlSql.Web.Tests.Bridge;

/// <summary>
/// UI test 2026-12-29, AD-2: an administrator asks for a new password while a page is reading its data. The engine refuses the
/// page's requests until it is chosen; the page took that for its answer and stayed empty or broken afterwards. The bridge keeps
/// such a request and sends it again once the change is done.
/// </summary>
public sealed class PasswordChangeWaitTests
{
    private readonly ConcurrentQueue<int> _sent = new();
    private volatile bool _due;
    private volatile bool _refuseAlways;
    private volatile bool _signedOut;
    private volatile bool _silent;
    private volatile bool _dropsNextHandshake;
    private FakeBridgeWebSocket? _socket;

    private EngineBridge Bridge() => new(() => _socket = new FakeBridgeWebSocket(Serve), new FakeDiagnosticsRingBuffer(),
        tokenVault: null, connections: null, jitterSource: (_, _) => TimeSpan.Zero);

    private AccountDto Account => new() { UserId = "u", Username = "dana", MustChangePassword = _due };

    private byte[]? Serve(byte[] frame)
    {
        var request = MessagePackSerializer.Deserialize<RpcMessage>(frame);
        if (request.MessageType != MessageTypes.HandshakeRequest) _sent.Enqueue(request.MessageType);
        else if (_dropsNextHandshake)   // a proxy took the connection while the engine restarts
        {
            _dropsNextHandshake = false;
            var socket = _socket!;
            _ = Task.Run(async () => { await Task.Delay(30); await socket.DisposeAsync(); });
            return null;
        }
        byte[] Reply<T>(int type, T payload) => MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = type, RequestId = request.RequestId, Payload = MessagePackSerializer.Serialize(payload),
        });
        return request.MessageType switch
        {
            MessageTypes.HandshakeRequest => Reply(MessageTypes.HandshakeResponse, _signedOut
                ? new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On }
                : new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, Account = Account }),
            MessageTypes.AccountGetRequest => Reply(MessageTypes.AccountGetResponse, new AccountGetResponse { Ok = true, Account = Account }),
            _ when _due || _refuseAlways => Reply(MessageTypes.Error, new ErrorInfo { Message = PasswordChangeTexts.Due }),
            _ when _silent => null,
            _ => Reply(MessageTypes.SnippetListResult, new SnippetListResponse()),
        };
    }

    private static Task ConnectAsync(EngineBridge bridge) =>
        bridge.ConnectAsync(new EngineConnection { Id = "e", Name = "Server", Host = "127.0.0.1", Port = 5081, IsLocalhost = true }, null, null, CancellationToken.None);

    private static Task<SnippetListResponse> ListAsync(EngineBridge bridge, CancellationToken ct = default) =>
        bridge.SendAsync<SnippetListRequest, SnippetListResponse>(MessageTypes.SnippetList, new SnippetListRequest(), ct);

    private static Task AskAccountAsync(EngineBridge bridge) =>
        bridge.SendAsync<AccountGetRequest, AccountGetResponse>(MessageTypes.AccountGetRequest, new AccountGetRequest(), CancellationToken.None);

    private int Lists => _sent.Count(t => t == MessageTypes.SnippetList);

    private static async Task Settle() => await Task.Delay(80);

    [Fact]
    public async Task A_request_that_a_due_password_change_stops_is_answered_after_the_change()
    {
        await using var bridge = Bridge();
        await ConnectAsync(bridge);
        var told = 0;
        bridge.PasswordChangeRequired += () => told++;
        _due = true;

        var list = ListAsync(bridge);
        await Settle();
        Assert.False(list.IsCompleted, "the page still waits for its answer");
        Assert.Equal(1, told);
        await AskAccountAsync(bridge);   // still due
        await Settle();
        Assert.False(list.IsCompleted);

        _due = false;
        await AskAccountAsync(bridge);   // what the page asks after the password was changed

        Assert.NotNull(await list.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, Lists);
    }

    [Theory]
    [InlineData(MessageTypes.ExecuteQuery)]
    [InlineData(MessageTypes.ExecuteParse)]
    [InlineData(MessageTypes.ApplyChanges)]
    public async Task A_statement_and_the_changes_of_a_grid_do_not_run_by_themselves_later(int type)
    {
        await using var bridge = Bridge();
        await ConnectAsync(bridge);
        _due = true;

        var refused = await Assert.ThrowsAsync<EngineRefusedException>(() =>
            bridge.SendAsync<SnippetListRequest, SnippetListResponse>(type, new SnippetListRequest(), CancellationToken.None));
        Assert.Equal(PasswordChangeTexts.Due, refused.Message);

        _due = false;
        await AskAccountAsync(bridge);
        await Settle();
        Assert.Equal(1, _sent.Count(t => t == type));
    }

    [Fact]
    public async Task A_link_drop_meanwhile_keeps_it_waiting_for_the_next_handshake()
    {
        await using var bridge = Bridge();
        await ConnectAsync(bridge);
        _due = true;
        var list = ListAsync(bridge);
        await Settle();
        _due = false;   // changed in another tab, whose notice this page missed

        await _socket!.DisposeAsync();

        Assert.NotNull(await list.WaitAsync(TimeSpan.FromSeconds(10)));
    }

    // Review of the merged change: an attempt whose connection was lost before the handshake counted as "the engine was left".
    [Fact]
    public async Task An_attempt_to_reconnect_that_is_lost_leaves_it_waiting()
    {
        await using var bridge = Bridge();
        await ConnectAsync(bridge);
        var states = new ConcurrentQueue<BridgeState>();
        var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bridge.StateChanged += s => { states.Enqueue(s); if (s == BridgeState.Open) open.TrySetResult(); };
        _due = true;
        var list = ListAsync(bridge);
        await Settle();

        _dropsNextHandshake = true;
        await _socket!.DisposeAsync();
        await open.Task.WaitAsync(TimeSpan.FromSeconds(15));
        await Settle();
        Assert.Equal(2, states.Count(s => s == BridgeState.Connecting));
        Assert.False(list.IsCompleted, "answered before the password was changed");

        _due = false;
        await AskAccountAsync(bridge);
        Assert.NotNull(await list.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    // The page that asked is gone with the session: an error handed to it had nobody to catch it, and the app's error bar came up
    // over the sign-in page. Blazor drops a cancelled task.
    [Fact]
    public async Task When_the_session_ends_it_is_cancelled_and_when_the_engine_is_left_it_is_refused()
    {
        await using var bridge = Bridge();
        await ConnectAsync(bridge);
        _due = true;
        var first = ListAsync(bridge);
        await Settle();
        _signedOut = true;
        await _socket!.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.True(first.IsCanceled);

        _signedOut = false;
        await ConnectAsync(bridge);
        var second = ListAsync(bridge);
        await Settle();
        await bridge.DisconnectAsync();
        await Assert.ThrowsAsync<EngineRefusedException>(() => second.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task A_caller_that_gives_up_stops_waiting()
    {
        await using var bridge = Bridge();
        await ConnectAsync(bridge);
        _due = true;
        using var cts = new CancellationTokenSource();
        var list = ListAsync(bridge, cts.Token);
        await Settle();

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => list.WaitAsync(TimeSpan.FromSeconds(5)));
        _due = false;
        await AskAccountAsync(bridge);
        await Settle();
        Assert.Equal(1, Lists);
    }

    /// <summary>The list of styles gives the engine 15 seconds; choosing a password takes longer.</summary>
    [Fact]
    public async Task The_time_for_the_answer_does_not_count_the_time_for_the_password()
    {
        await using var bridge = Bridge();
        await ConnectAsync(bridge);
        Task<SnippetListResponse> List() => ((IEngineBridge)bridge).SendAsync<SnippetListRequest, SnippetListResponse>(
            MessageTypes.SnippetList, new SnippetListRequest(), TimeSpan.FromMilliseconds(300), CancellationToken.None);
        _due = true;
        var list = List();
        await Task.Delay(700);
        Assert.False(list.IsCompleted);

        _due = false;
        await AskAccountAsync(bridge);
        Assert.NotNull(await list.WaitAsync(TimeSpan.FromSeconds(5)));

        _silent = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => List().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task An_engine_that_goes_on_refusing_is_not_asked_for_ever()
    {
        await using var bridge = Bridge();
        await ConnectAsync(bridge);
        bridge.PasswordChangeRequired += () => _ = AskAccountAsync(bridge);   // as the account service does; nothing is due
        _refuseAlways = true;

        await Assert.ThrowsAsync<EngineRefusedException>(() => ListAsync(bridge).WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.InRange(Lists, 2, 10);
    }
}
