using System.Collections.Concurrent;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using MessagePack;
using Xunit;

namespace AkmlSql.Web.Tests.Bridge;

/// <summary>UI test 2026-12-29, LN-2: a line through which nothing comes any more is found out by the bridge, and only such a line.</summary>
public sealed class LineWatchTests
{
    // ── the rule ────────────────────────────────────────────────────────────────────────────────────────

    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);

    private static List<(int At, LineVerdict What)> Passes(LineWatch line, int passes, TimeSpan each)
    {
        var said = new List<(int, LineVerdict)>();
        for (var i = 1; i <= passes; i++)
            if (line.Pass(each) is not LineVerdict.Fine and var verdict) said.Add((i, verdict));
        return said;
    }

    [Fact]
    public void Ten_quiet_seconds_ask_and_ten_more_lose_the_line() =>
        Assert.Equal([(10, LineVerdict.Ask), (20, LineVerdict.Lost)], Passes(new LineWatch(), 20, Second));

    [Fact]
    public void Any_frame_starts_it_again()
    {
        var line = new LineWatch();
        Assert.Single(Passes(line, 19, Second));
        Assert.True(line.Asked);

        line.Heard();

        Assert.False(line.Asked);
        Assert.Empty(Passes(line, 9, Second));
    }

    /// <summary>A computer that slept for an hour, or a page whose timers ran once a minute, has not listened for that long.</summary>
    [Fact]
    public void Time_in_which_the_page_was_not_awake_hardly_counts()
    {
        var line = new LineWatch();
        Assert.Empty(Passes(line, 4, TimeSpan.FromHours(1)));
        Assert.Equal(LineVerdict.Ask, line.Pass(TimeSpan.FromHours(1)));
        Assert.Empty(Passes(line, 4, TimeSpan.FromHours(1)));
    }

    /// <summary>16 MB on the slowest line that counts: a frame is seen only when all of it is there.</summary>
    [Fact]
    public void A_big_frame_that_was_announced_has_its_time()
    {
        var line = new LineWatch();
        line.Heard(comingBytes: 16 * 1024 * 1024);

        Assert.Equal((522, LineVerdict.Ask), Passes(line, 522, Second).Single());
        line.Heard();
        Assert.Equal((10, LineVerdict.Ask), Passes(line, 10, Second).Single());
    }

    /// <summary>The last 600 KB of a save wait in the operating system, where the page cannot see them: 800 KB at 25 KB/s were cut after 31 s.</summary>
    [Fact]
    public void A_big_frame_that_was_sent_has_its_time_too()
    {
        var line = new LineWatch();
        line.Heard();
        line.Sent(800 * 1024);
        Assert.Empty(Passes(line, 12, Second));
        line.Moving();   // the page has handed over the last of it

        Assert.Equal([(35, LineVerdict.Ask), (45, LineVerdict.Lost)], Passes(line, 45, Second));
    }

    [Fact]
    public void Asking_again_is_no_sign_of_life()
    {
        var line = new LineWatch();
        Assert.Empty(Passes(line, 9, Second));
        line.Sent(200);

        Assert.Equal((2, LineVerdict.Ask), Passes(line, 2, Second).Single());
    }

    // ── the bridge ──────────────────────────────────────────────────────────────────────────────────────

    private const int Slow = MessageTypes.ExecuteQuery;

    private sealed class Engine
    {
        public ConcurrentQueue<int> Asked { get; } = new();
        public ConcurrentQueue<FakeBridgeWebSocket> Sockets { get; } = new();

        /// <summary>Nothing comes back any more; the socket stays open.</summary>
        public volatile bool Hole;
        public string? TeamMode { get; init; }
        public string Handshake { get; init; } = HandshakeStatus.Ok;

        /// <summary>What it answers to anything else than the slow request; null when it says nothing.</summary>
        public Func<RpcMessage, RpcMessage?> Answer { get; set; } = m => new RpcMessage { MessageType = m.MessageType + 1, RequestId = m.RequestId };

        public FakeBridgeWebSocket Connect()
        {
            var socket = new FakeBridgeWebSocket(frame =>
            {
                var message = MessagePackSerializer.Deserialize<RpcMessage>(frame);
                Asked.Enqueue(message.MessageType);
                if (Hole) return null;
                if (message.MessageType == MessageTypes.HandshakeRequest)
                    return MessagePackSerializer.Serialize(new RpcMessage
                    {
                        MessageType = MessageTypes.HandshakeResponse, RequestId = message.RequestId,
                        Payload = MessagePackSerializer.Serialize(new HandshakeResponse { Status = Handshake, TeamMode = TeamMode }),
                    });
                if (message.MessageType == Slow) return null;
                return Answer(message) is { } reply ? MessagePackSerializer.Serialize(reply) : null;
            });
            Sockets.Enqueue(socket);
            return socket;
        }
    }

    private static EngineBridge BridgeTo(Engine engine) =>
        new(engine.Connect, new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter()), null, null, (_, _) => TimeSpan.Zero)
        {
            Line = new LineWatch { Every = TimeSpan.FromMilliseconds(20), AskAfter = TimeSpan.FromMilliseconds(200), LostAfter = TimeSpan.FromMilliseconds(400) },
        };

    private static async Task<EngineBridge> ConnectedAsync(Engine engine)
    {
        var bridge = BridgeTo(engine);
        await bridge.ConnectAsync(new EngineConnection { Id = "c1", Name = "Engine", Host = "127.0.0.1", Port = 5081, IsLocalhost = true }, null, null, CancellationToken.None);
        return bridge;
    }

    private static Task<ExecuteQueryResult> AskAsync(EngineBridge bridge, CancellationToken ct = default) =>
        bridge.SendAsync<ExecuteQueryRequest, ExecuteQueryResult>(Slow, new ExecuteQueryRequest(), ct);

    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task A_dead_line_ends_what_waits_as_sent_and_is_dialled_again()
    {
        var engine = new Engine();
        await using var bridge = await ConnectedAsync(engine);
        var states = new ConcurrentQueue<BridgeState>();
        bridge.StateChanged += states.Enqueue;
        engine.Hole = true;

        var lost = await Assert.ThrowsAsync<EngineLinkLostException>(() => AskAsync(bridge).WaitAsync(Soon));

        Assert.True(lost.Sent);
        engine.Hole = false;
        for (var until = DateTime.UtcNow + Soon; bridge.State != BridgeState.Open && DateTime.UtcNow < until;) await Task.Delay(20);
        Assert.Equal(BridgeState.Open, bridge.State);
        Assert.Equal(BridgeState.Reconnecting, states.First());
        Assert.Equal(2, engine.Sockets.Count);
    }

    [Theory]
    [InlineData(null, HandshakeStatus.Ok, MessageTypes.Ping)]
    [InlineData(TeamStates.On, HandshakeStatus.Ok, MessageTypes.AccountGetRequest)]        // Ping says that somebody is at the page
    [InlineData(TeamStates.On, HandshakeStatus.SignInRequired, MessageTypes.AccountGetRequest)]
    public async Task An_engine_that_answers_anything_is_not_lost_however_long_the_request_takes(string? team, string handshake, int question)
    {
        var engine = new Engine
        {
            TeamMode = team, Handshake = handshake,
            Answer = m => new RpcMessage { MessageType = MessageTypes.Error, RequestId = m.RequestId, Payload = MessagePackSerializer.Serialize(new ErrorInfo { Message = "Unknown" }) },
        };
        await using var bridge = await ConnectedAsync(engine);

        var answer = AskAsync(bridge);
        for (var until = DateTime.UtcNow + Soon * 3; engine.Asked.Count < 6 && DateTime.UtcNow < until;) await Task.Delay(20);   // a busy computer counts slowly

        Assert.False(answer.IsCompleted);
        Assert.Single(engine.Sockets);
        Assert.Equal([MessageTypes.HandshakeRequest, Slow, question, question, question, question], engine.Asked.Take(6));
    }

    [Fact]
    public async Task Nothing_is_sent_while_nothing_waits()
    {
        var engine = new Engine();
        await using var bridge = await ConnectedAsync(engine);
        await bridge.SendAsync<EngineStatusInfo, EngineStatusInfo>(MessageTypes.Ping, new EngineStatusInfo(), CancellationToken.None);
        var sent = engine.Asked.Count;

        engine.Hole = true;
        await Task.Delay(1200);

        Assert.Equal(sent, engine.Asked.Count);
        Assert.Equal(BridgeState.Open, bridge.State);
    }

    /// <summary>A caller with a limit of its own (completion, the schema) gives up before the line is asked about. The next one must not wait again.</summary>
    [Fact]
    public async Task A_request_that_was_given_up_leaves_the_line_in_question()
    {
        var engine = new Engine();
        await using var bridge = await ConnectedAsync(engine);
        engine.Hole = true;
        using var limit = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AskAsync(bridge, limit.Token));

        for (var until = DateTime.UtcNow + Soon; engine.Sockets.Count < 2 && DateTime.UtcNow < until;) await Task.Delay(20);
        Assert.Equal(2, engine.Sockets.Count);
    }

    /// <summary>10 MB on their way to the engine: it cannot answer before it has them.</summary>
    [Fact]
    public async Task A_big_request_that_is_still_going_out_is_a_sign_of_life()
    {
        var engine = new Engine();
        await using var bridge = await ConnectedAsync(engine);
        long left = 10_000_000;
        engine.Sockets.Single().Unsent = () => Interlocked.Add(ref left, -1000);
        engine.Hole = true;

        var answer = AskAsync(bridge);
        await Task.Delay(1500);
        Assert.False(answer.IsCompleted);

        engine.Sockets.First().Unsent = () => 5000;   // it got stuck
        await Assert.ThrowsAsync<EngineLinkLostException>(() => answer.WaitAsync(Soon));
    }

    [Fact]
    public async Task A_big_answer_that_was_announced_is_waited_for()
    {
        var engine = new Engine();
        await using var bridge = await ConnectedAsync(engine);
        engine.Hole = true;
        var answer = AskAsync(bridge);
        engine.Sockets.Single().Push(MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = MessageTypes.AnswerComing, Payload = MessagePackSerializer.Serialize(new AnswerComingMessage { Bytes = 64 * 1024 }),   // two seconds
        }));

        await Task.Delay(1500);

        Assert.False(answer.IsCompleted);
        Assert.Equal(BridgeState.Open, bridge.State);
    }

    /// <summary>The engine never answers the handshake: the attempt ends by itself.</summary>
    [Fact]
    public async Task An_engine_that_takes_the_connection_and_says_nothing_is_a_failed_attempt()
    {
        var engine = new Engine { Hole = true };
        await using var bridge = BridgeTo(engine);

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => bridge.ConnectAsync(
            new EngineConnection { Id = "c1", Name = "Engine", Host = "127.0.0.1", Port = 5081, IsLocalhost = true }, null, null, CancellationToken.None).WaitAsync(Soon));

        Assert.NotEqual(BridgeState.Open, bridge.State);
        Assert.NotEqual(BridgeState.Connecting, bridge.State);
        Assert.All(engine.Asked, type => Assert.Equal(MessageTypes.HandshakeRequest, type));
    }
}
