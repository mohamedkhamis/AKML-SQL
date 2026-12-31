using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using MessagePack;
using Xunit;

namespace AkmlSql.Web.Tests.Bridge;

/// <summary>
/// Spec 025 (M3 bridge closure) US3 — exponential-backoff reconnect loop.
/// Contract reference: specs/025-m3-bridge-closure/contracts/backoff-schedule-contract.md.
///
/// Each test wires a queue-based socket factory that hands out a fresh
/// <see cref="FakeBridgeWebSocket"/> per <c>ConnectAsync</c> call (the production
/// pattern — each retry rebuilds the underlying transport from scratch). Jitter is
/// pinned to zero so the deterministic sequence 500 ms / 1 s / 2 s / … can be asserted.
/// </summary>
public sealed class ReconnectLoopTests
{
    // Jitter source pinned to zero — see BackoffSequenceMatchesContract.
    private static TimeSpan ZeroJitter(TimeSpan _, TimeSpan __) => TimeSpan.Zero;

    private static EngineConnection LocalhostConnection() => new()
    {
        Id = "c1", Name = "Local engine", Host = "127.0.0.1", Port = 5081, IsLocalhost = true,
    };

    private static FakeBridgeWebSocket OkHandshakeSocket() => new(frame =>
    {
        var env = MessagePackSerializer.Deserialize<RpcMessage>(frame);
        return MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = MessageTypes.HandshakeResponse,
            RequestId = env.RequestId,
            Payload = MessagePackSerializer.Serialize(new HandshakeResponse
            {
                Status = HandshakeStatus.Ok,
                EngineVersion = "1.0.0",
                EngineCapabilities = new[] { "core.format.v1" },
            }),
        });
    });

    private static FakeBridgeWebSocket PinRequiredSocket() => new(frame =>
    {
        var env = MessagePackSerializer.Deserialize<RpcMessage>(frame);
        return MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = MessageTypes.HandshakeResponse,
            RequestId = env.RequestId,
            Payload = MessagePackSerializer.Serialize(new HandshakeResponse
            {
                Status = HandshakeStatus.PinRequired,
                ErrorMessage = "Bearer revoked.",
            }),
        });
    });

    private static EngineBridge BuildBridge(
        Queue<FakeBridgeWebSocket> sockets,
        out FakePairingTokenVault vault,
        out FakeConnectionStore connections,
        Func<TimeSpan, TimeSpan, TimeSpan>? jitter = null)
    {
        var v = new FakePairingTokenVault();
        var c = new FakeConnectionStore();
        vault = v;
        connections = c;
        var diag = new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter());
        return new EngineBridge(() => sockets.Dequeue(), diag, v, c, jitter ?? ZeroJitter);
    }

    [Fact]
    public async Task SocketCloseTransitionsToReconnecting()
    {
        var socket1 = OkHandshakeSocket();
        var socket2 = OkHandshakeSocket();
        var queue = new Queue<FakeBridgeWebSocket>(new[] { socket1, socket2 });
        var bridge = BuildBridge(queue, out _, out _);

        var connection = LocalhostConnection();
        await bridge.ConnectAsync(connection, null, null, CancellationToken.None);
        Assert.Equal(BridgeState.Open, bridge.State);

        // Force-close the active socket. Receive loop sees null frame → finally fires →
        // State transitions to Reconnecting and the loop kicks off.
        await socket1.DisposeAsync();

        // Allow the receive loop's finally + Task.Run scheduling to land.
        await WaitForStateAsync(bridge, BridgeState.Reconnecting, TimeSpan.FromSeconds(1));
        Assert.Equal(BridgeState.Reconnecting, bridge.State);

        await bridge.DisconnectAsync();
    }

    /// <summary>A socket that answers the handshake and is closed at once: the page takes the answer after it has seen the close.</summary>
    private sealed class ClosesAfterTheHandshake(FakeBridgeWebSocket inner) : IBridgeWebSocket
    {
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _received;
        public BridgeWebSocketState State => inner.State;   // as the browser's: it learns of a close from the receive loop
        public Task ConnectAsync(string url, CancellationToken ct) => inner.ConnectAsync(url, ct);
        public Task SendAsync(byte[] frame, CancellationToken ct) => inner.SendAsync(frame, ct);
        public Task<byte[]?> ReceiveAsync(CancellationToken ct) => _received++ == 0 ? inner.ReceiveAsync(ct) : Task.FromResult<byte[]?>(null);
        public Task<string?> GetBrowserLabelAsync() => Task.FromResult<string?>(null);
        public ValueTask DisposeAsync() { _closed.TrySetResult(); return inner.DisposeAsync(); }
    }

    /// <summary>UI test 2026-12-29, GR-6: the engine went away right after it had answered the handshake. The page then called the link
    /// "Live" for good: nothing dialled again, and every request failed.</summary>
    [Fact]
    public async Task A_link_that_ends_while_the_handshake_is_read_is_no_open_link()
    {
        for (int i = 0; i < 50; i++)   // which of the two the page sees first differs from run to run
        {
            var diag = new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter());
            await using var bridge = new EngineBridge(() => new ClosesAfterTheHandshake(OkHandshakeSocket()), diag, null, null, ZeroJitter);

            try { await bridge.ConnectAsync(LocalhostConnection(), null, null, CancellationToken.None); }
            catch (InvalidOperationException) { }

            var state = BridgeState.Open;   // "Live" for good is the fault; for a moment it is right, also on the next try
            for (int look = 0; look < 150 && state == BridgeState.Open; look++) { await Task.Delay(20); state = bridge.State; }
            Assert.NotEqual(BridgeState.Open, state);
        }
    }

    [Fact]
    public async Task A_request_that_cannot_be_sent_says_that_it_was_not()
    {
        var socket = OkHandshakeSocket();
        await using var bridge = BuildBridge(new Queue<FakeBridgeWebSocket>(new[] { socket, OkHandshakeSocket() }), out _, out _);
        await bridge.ConnectAsync(LocalhostConnection(), null, null, CancellationToken.None);
        socket.FailSends = true;

        await Assert.ThrowsAsync<RequestNotSentException>(() =>
            bridge.SendAsync<ApplyChangesRequest, ApplyChangesResult>(MessageTypes.ApplyChanges, new ApplyChangesRequest(), CancellationToken.None));
    }

    [Fact]
    public async Task RetrySucceedsRestoresOpen()
    {
        var socket1 = OkHandshakeSocket();
        var socket2 = OkHandshakeSocket();
        var queue = new Queue<FakeBridgeWebSocket>(new[] { socket1, socket2 });
        var bridge = BuildBridge(queue, out _, out _);

        await bridge.ConnectAsync(LocalhostConnection(), null, null, CancellationToken.None);
        Assert.Equal(BridgeState.Open, bridge.State);

        // Drop the socket — the reconnect loop should pick up socket2 and reach Open.
        await socket1.DisposeAsync();

        await WaitForStateAsync(bridge, BridgeState.Open, TimeSpan.FromSeconds(3));
        Assert.Equal(BridgeState.Open, bridge.State);

        await bridge.DisconnectAsync();
    }

    [Fact]
    public void BackoffSequenceMatchesContract()
    {
        // Deterministic sequence: 500 ms, 1 s, 2 s, 4 s, 8 s, 16 s, 30 s, 30 s, …
        var schedule = new EngineBridge.BackoffSchedule(ZeroJitter);
        var observed = Enumerable.Range(0, 8).Select(_ => schedule.NextDelay().TotalMilliseconds).ToArray();
        Assert.Equal(new double[] { 500, 1_000, 2_000, 4_000, 8_000, 16_000, 30_000, 30_000 }, observed);
    }

    [Fact]
    public void JitterStaysInRange()
    {
        // 1000 iterations with a real random jitter source — every emitted delay lands
        // within ±100 ms of the deterministic base.
        var rng = new Random(1234);
        TimeSpan RandomJitter(TimeSpan min, TimeSpan max)
        {
            var rangeMs = (max - min).TotalMilliseconds;
            return TimeSpan.FromMilliseconds(rng.NextDouble() * rangeMs + min.TotalMilliseconds);
        }

        var schedule = new EngineBridge.BackoffSchedule(RandomJitter);
        double[] expected = { 500, 1_000, 2_000, 4_000, 8_000, 16_000, 30_000, 30_000 };
        for (var iter = 0; iter < 1000; iter++)
        {
            schedule.Reset();
            for (var step = 0; step < expected.Length; step++)
            {
                var delay = schedule.NextDelay().TotalMilliseconds;
                var diff = Math.Abs(delay - expected[step]);
                Assert.True(diff <= 100.001,
                    $"iter {iter} step {step}: delay {delay} ms, base {expected[step]} ms, |diff| {diff} ms");
            }
        }
    }

    [Fact]
    public async Task RevocationTerminatesLoop()
    {
        var openSocket = OkHandshakeSocket();
        var revokedSocket = PinRequiredSocket();
        var queue = new Queue<FakeBridgeWebSocket>(new[] { openSocket, revokedSocket });
        var bridge = BuildBridge(queue, out var vault, out var connections);

        var connection = LocalhostConnection();
        connection.IsLocalhost = false;     // exercise the non-loopback bearer-storage path
        connection.Host = "192.168.1.100";
        connection.BearerTokenWrappedRef = "wrap-ref-1";
        await vault.StoreAsync(connection.Id, "real-bearer", DateTimeOffset.UtcNow.AddDays(90));
        await connections.AddAsync(connection);

        await bridge.ConnectAsync(connection, "real-bearer", null, CancellationToken.None);
        Assert.Equal(BridgeState.Open, bridge.State);

        // Drop the socket — retry will land on revokedSocket and the engine says PinRequired.
        await openSocket.DisposeAsync();

        await WaitForStateAsync(bridge, BridgeState.Failed, TimeSpan.FromSeconds(3));
        Assert.Equal(BridgeState.Failed, bridge.State);
        // The failed handshake sets Failed before the loop clears the revoked token: wait for the clean-up itself.
        for (var waited = 0; waited < 3000 && (vault.Removed.Count == 0 || (await connections.GetAsync(connection.Id))!.BearerTokenWrappedRef != null); waited += 20)
            await Task.Delay(20);
        Assert.Contains(connection.Id, vault.Removed);
        var updated = await connections.GetAsync(connection.Id);
        Assert.Null(updated!.BearerTokenWrappedRef);

        await bridge.DisconnectAsync();
    }

    /// <summary>An engine socket that accepts only <paramref name="acceptedBearer"/>; everything else is asked for its PIN. The
    /// bearers it was offered are recorded.</summary>
    private static FakeBridgeWebSocket BearerCheckingSocket(string acceptedBearer, List<string?> offered) => new(frame =>
    {
        var env = MessagePackSerializer.Deserialize<RpcMessage>(frame);
        var request = MessagePackSerializer.Deserialize<HandshakeRequest>(env.Payload!);
        offered.Add(request.BearerToken);
        var ok = request.BearerToken == acceptedBearer;
        return MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = MessageTypes.HandshakeResponse,
            RequestId = env.RequestId,
            Payload = MessagePackSerializer.Serialize(new HandshakeResponse
            {
                Status = ok ? HandshakeStatus.Ok : HandshakeStatus.PinRequired,
                ErrorMessage = ok ? null : "LAN mode requires a pairing PIN or bearer token.",
            }),
        });
    });

    /// <summary>Review WEB-05: first pairing with a PIN, then the socket drops — the reconnect offers the token that pairing
    /// minted (it used to offer null, take the PinRequired answer for a revocation and delete the stored token).</summary>
    [Fact]
    public async Task A_reconnect_after_a_PIN_pairing_uses_the_token_that_pairing_issued()
    {
        var pairing = new FakeBridgeWebSocket(frame =>
        {
            var env = MessagePackSerializer.Deserialize<RpcMessage>(frame);
            return MessagePackSerializer.Serialize(new RpcMessage
            {
                MessageType = MessageTypes.HandshakeResponse,
                RequestId = env.RequestId,
                Payload = MessagePackSerializer.Serialize(new HandshakeResponse { Status = HandshakeStatus.Ok, NewBearerToken = "minted" }),
            });
        });
        var offered = new List<string?>();
        var queue = new Queue<FakeBridgeWebSocket>(new[] { pairing, BearerCheckingSocket("minted", offered) });
        var bridge = BuildBridge(queue, out var vault, out var connections);
        var connection = LocalhostConnection();
        connection.Host = "192.168.1.100";
        connection.IsLocalhost = false;
        await bridge.ConnectAsync(connection, bearerToken: null, pairingPin: "123456", CancellationToken.None);
        // What the picker does with the minted token.
        connection.BearerTokenWrappedRef = await vault.StoreAsync(connection.Id, "minted", DateTimeOffset.UtcNow.AddDays(60));
        await connections.AddAsync(connection);

        await pairing.DisposeAsync();
        await WaitForStateAsync(bridge, BridgeState.Reconnecting, TimeSpan.FromSeconds(1));
        await WaitForStateAsync(bridge, BridgeState.Open, TimeSpan.FromSeconds(3));

        Assert.Equal(BridgeState.Open, bridge.State);
        Assert.Equal(new string?[] { "minted" }, offered.ToArray());
        Assert.Empty(vault.Removed);
        Assert.NotNull((await connections.GetAsync(connection.Id))!.BearerTokenWrappedRef);
        await bridge.DisconnectAsync();
    }

    /// <summary>Review WEB-05: with no token offered, PinRequired says nothing about a stored pairing — it is not deleted.</summary>
    [Fact]
    public async Task PinRequired_without_a_token_offered_is_not_treated_as_a_revocation()
    {
        var offered = new List<string?>();
        var first = OkHandshakeSocket();
        var queue = new Queue<FakeBridgeWebSocket>(new[] { first, BearerCheckingSocket("never-sent", offered) });
        var bridge = BuildBridge(queue, out var vault, out _);

        await bridge.ConnectAsync(LocalhostConnection(), null, null, CancellationToken.None);
        await first.DisposeAsync();

        await WaitForStateAsync(bridge, BridgeState.Failed, TimeSpan.FromSeconds(3));
        Assert.Equal(BridgeState.Failed, bridge.State);
        Assert.Equal(new string?[] { null }, offered.ToArray());
        Assert.Empty(vault.Removed);
        await bridge.DisconnectAsync();
    }

    [Fact]
    public async Task DisconnectAsyncBypassesRetry()
    {
        var socket1 = OkHandshakeSocket();
        // socket2 won't be dequeued because we'll bail out via DisconnectAsync.
        var queue = new Queue<FakeBridgeWebSocket>(new[] { socket1, OkHandshakeSocket() });
        // Make the backoff long enough to stay in Reconnecting for the duration of the test.
        TimeSpan LongJitter(TimeSpan _, TimeSpan __) => TimeSpan.FromSeconds(5);
        var bridge = BuildBridge(queue, out _, out _, LongJitter);

        await bridge.ConnectAsync(LocalhostConnection(), null, null, CancellationToken.None);
        await socket1.DisposeAsync();
        await WaitForStateAsync(bridge, BridgeState.Reconnecting, TimeSpan.FromSeconds(1));

        // Mid-Reconnecting: user disconnects. Expected end state = Disconnected.
        await bridge.DisconnectAsync();
        Assert.Equal(BridgeState.Disconnected, bridge.State);
    }

    [Fact]
    public async Task InBrowserWorkSurvivesReconnect()
    {
        // FR-015: the formatter / analyser run in-browser even while Reconnecting.
        // This test asserts the closed-bridge path of CompletionService — which is the
        // bridge-routed surface — returns an empty result rather than throwing,
        // matching the offline contract used by FormatterService / AnalyserService.
        var socket1 = OkHandshakeSocket();
        var queue = new Queue<FakeBridgeWebSocket>(new[] { socket1, OkHandshakeSocket() });
        var bridge = BuildBridge(queue, out _, out _, jitter: (_, __) => TimeSpan.FromSeconds(5));

        await bridge.ConnectAsync(LocalhostConnection(), null, null, CancellationToken.None);
        await socket1.DisposeAsync();
        await WaitForStateAsync(bridge, BridgeState.Reconnecting, TimeSpan.FromSeconds(1));

        var completion = new CompletionService(bridge);
        var response = await completion.CompleteAsync(new CompletionRequest(), CancellationToken.None);
        Assert.NotNull(response);
        Assert.Empty(response.Items ?? Array.Empty<CompletionItem>());

        await bridge.DisconnectAsync();
    }

    /// <summary>UI test 2026-12-29, CN-9: Try now makes the attempt that was seconds away, and nobody else has to dial.</summary>
    [Fact]
    public async Task RetryNow_cuts_the_wait_short_and_the_loop_says_when_it_tries_next()
    {
        var first = OkHandshakeSocket();
        var queue = new Queue<FakeBridgeWebSocket>(new[] { first, OkHandshakeSocket() });
        var bridge = BuildBridge(queue, out _, out _, jitter: (_, __) => TimeSpan.FromMinutes(5));
        await bridge.ConnectAsync(LocalhostConnection(), null, null, CancellationToken.None);
        Assert.False(bridge.IsReconnecting);

        await first.DisposeAsync();
        await WaitAsync(() => bridge.IsReconnecting && bridge.NextRetryAt != null);
        Assert.True(bridge.NextRetryAt > DateTimeOffset.UtcNow.AddMinutes(4));

        bridge.RetryNow();

        await WaitForStateAsync(bridge, BridgeState.Open, TimeSpan.FromSeconds(3));
        Assert.Equal(BridgeState.Open, bridge.State);
        await WaitAsync(() => !bridge.IsReconnecting);
        Assert.Null(bridge.NextRetryAt);
        await bridge.DisconnectAsync();
    }

    /// <summary>CN-9: a failed attempt says Failed for a moment; the bridge is still the one that dials.</summary>
    [Fact]
    public async Task Between_two_attempts_the_bridge_still_says_that_it_is_reconnecting()
    {
        var first = OkHandshakeSocket();
        var queue = new Queue<FakeBridgeWebSocket>(new[] { first, new FakeBridgeWebSocket(_ => throw new InvalidOperationException("down")), OkHandshakeSocket() });
        var bridge = BuildBridge(queue, out _, out _);
        await bridge.ConnectAsync(LocalhostConnection(), null, null, CancellationToken.None);
        var seen = new List<(BridgeState State, bool Dials)>();
        bridge.StateChanged += s => seen.Add((s, bridge.IsReconnecting));

        await first.DisposeAsync();
        await WaitForStateAsync(bridge, BridgeState.Reconnecting, TimeSpan.FromSeconds(1));
        await WaitForStateAsync(bridge, BridgeState.Open, TimeSpan.FromSeconds(5));

        Assert.Equal(BridgeState.Open, bridge.State);
        Assert.Contains((BridgeState.Failed, true), seen);
        Assert.DoesNotContain(seen.Where(s => s.State == BridgeState.Failed), s => !s.Dials);
        await bridge.DisconnectAsync();
    }

    /// <summary>CN-9: a server that takes the connection and never answers held the page on "connecting" for good.</summary>
    [Fact]
    public async Task A_handshake_without_an_answer_ends_as_failed()
    {
        var bridge = BuildBridge(new Queue<FakeBridgeWebSocket>(new[] { new FakeBridgeWebSocket(_ => null) }), out _, out _);
        using var attempt = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => bridge.ConnectAsync(LocalhostConnection(), null, null, attempt.Token));

        Assert.Equal(BridgeState.Failed, bridge.State);
        Assert.False(bridge.IsReconnecting);
    }

    /// <summary>CN-9: an attempt at another engine (Settings › Connections) that fails while the lost one is dialled does not
    /// send the loop to that other engine.</summary>
    [Fact]
    public async Task The_loop_keeps_dialling_the_engine_that_was_lost()
    {
        var first = OkHandshakeSocket();
        var queue = new Queue<FakeBridgeWebSocket>(new[] { first, new FakeBridgeWebSocket(_ => throw new InvalidOperationException("down")), OkHandshakeSocket() });
        var bridge = BuildBridge(queue, out _, out _, jitter: (_, __) => TimeSpan.FromMinutes(5));
        var lost = LocalhostConnection();
        await bridge.ConnectAsync(lost, null, null, CancellationToken.None);
        await first.DisposeAsync();
        await WaitAsync(() => bridge.NextRetryAt != null);

        var other = new EngineConnection { Id = "c2", Name = "Other", Host = "127.0.0.1", Port = 5099, IsLocalhost = true };
        await Assert.ThrowsAnyAsync<Exception>(() => bridge.ConnectAsync(other, null, null, CancellationToken.None));
        bridge.RetryNow();

        await WaitForStateAsync(bridge, BridgeState.Open, TimeSpan.FromSeconds(3));
        Assert.Equal(BridgeState.Open, bridge.State);
        Assert.Same(lost, bridge.ConnectedEngine);
        await bridge.DisconnectAsync();
    }

    /// <summary>CN-9: the loop closed the socket of an engine the person was adding at that moment.</summary>
    [Fact]
    public async Task The_loop_does_not_cut_an_attempt_at_another_engine_short()
    {
        var first = OkHandshakeSocket();
        var silent = new FakeBridgeWebSocket(_ => null);
        var queue = new Queue<FakeBridgeWebSocket>(new[] { first, silent, OkHandshakeSocket() });
        var bridge = BuildBridge(queue, out _, out _, jitter: (_, __) => TimeSpan.FromMilliseconds(500));   // a second to start the other attempt in
        await bridge.ConnectAsync(LocalhostConnection(), null, null, CancellationToken.None);
        await first.DisposeAsync();
        await WaitAsync(() => bridge.NextRetryAt != null);

        var other = new EngineConnection { Id = "c2", Name = "Other", Host = "127.0.0.1", Port = 5099, IsLocalhost = true };
        using var stop = new CancellationTokenSource();
        var attempt = bridge.ConnectAsync(other, null, null, stop.Token);
        await Task.Delay(2500);
        Assert.False(attempt.IsCompleted);
        Assert.Single(queue);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);

        await WaitForStateAsync(bridge, BridgeState.Open, TimeSpan.FromSeconds(5));   // and then it goes on with its own
        Assert.Equal(BridgeState.Open, bridge.State);
        await bridge.DisconnectAsync();
    }

    private static async Task WaitAsync(Func<bool> done)
    {
        for (var i = 0; i < 150 && !done(); i++) await Task.Delay(20);
        Assert.True(done());
    }

    private static async Task WaitForStateAsync(IEngineBridge bridge, BridgeState target, TimeSpan timeout)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            if (bridge.State == target) return;
            await Task.Delay(20);
        }
    }
}

// ── Test doubles ────────────────────────────────────────────────────────────────

internal sealed class FakePairingTokenVault : IPairingTokenVault
{
    private readonly Dictionary<string, string> _store = new();
    public List<string> Removed { get; } = new();

    public Task<string> RetrieveAsync(string connectionId) =>
        _store.TryGetValue(connectionId, out var token)
            ? Task.FromResult(token)
            : Task.FromException<string>(new InvalidOperationException("missing"));

    public Task<string> StoreAsync(string connectionId, string plainToken, DateTimeOffset ttlExpiresAt)
    {
        _store[connectionId] = plainToken;
        return Task.FromResult("wrap-ref-" + connectionId);
    }

    public Task RemoveAsync(string connectionId)
    {
        Removed.Add(connectionId);
        _store.Remove(connectionId);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string connectionId) =>
        Task.FromResult(_store.ContainsKey(connectionId));
}

internal sealed class FakeConnectionStore : IConnectionStore
{
    public List<string?> ActiveChanges { get; } = new();
    private readonly Dictionary<string, EngineConnection> _conns = new();
    private string? _activeId;

    public Task<IReadOnlyList<EngineConnection>> ListAsync() =>
        Task.FromResult<IReadOnlyList<EngineConnection>>(_conns.Values.OrderBy(c => c.Name).ToList());

    public Task<EngineConnection?> GetAsync(string id) =>
        Task.FromResult(_conns.TryGetValue(id, out var c) ? c : null);

    public Task AddAsync(EngineConnection connection)
    {
        if (_conns.ContainsKey(connection.Id))
            throw new InvalidOperationException($"Connection '{connection.Id}' already exists.");
        _conns[connection.Id] = connection;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(EngineConnection connection)
    {
        if (!_conns.ContainsKey(connection.Id))
            throw new InvalidOperationException($"Connection '{connection.Id}' does not exist.");
        _conns[connection.Id] = connection;
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string id)
    {
        _conns.Remove(id);
        if (_activeId == id) _activeId = null;
        return Task.CompletedTask;
    }

    public Task<string?> GetActiveIdAsync() => Task.FromResult(_activeId);
    public Task SetActiveIdAsync(string? id) { ActiveChanges.Add(id); _activeId = id; return Task.CompletedTask; }
}
