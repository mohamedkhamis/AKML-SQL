using System.Collections.Concurrent;
using AkmlSql.Core.Ipc;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Sessions;
using Xunit;

namespace AkmlSql.Engine.Tests.Pairing;

/// <summary>
/// Spec 048 (T024): the bridge connection carries who its requests act for (<see cref="TeamPrincipal"/>), whether it has
/// passed the Team gate and whether its browser runs on this computer. A handler sets them in a child async context (the
/// router's), and the next request on the same connection must see them. The engine closes connections by sign-in session
/// and notifies a user's connections.
/// </summary>
[Collection(BridgeConnectionCollection.Name)]
public class BridgeConnectionPrincipalTests
{
    private static readonly TeamPrincipal Alice = new("user-alice", "session-a1");
    private static readonly TeamPrincipal Bob = new("user-bob", "session-b1");

    [Fact]
    public void Outside_a_connection_there_is_no_principal_and_setting_one_does_nothing()
    {
        Assert.Null(TeamPrincipal.Current);

        BridgeConnection.SetPrincipal(Alice);
        BridgeConnection.SetAuthenticated(true);
        BridgeConnection.SetOnServer(true);

        Assert.Null(TeamPrincipal.Current);
        Assert.False(BridgeConnection.IsAuthenticated);
        Assert.False(BridgeConnection.IsOnServer);
    }

    [Fact]
    public async Task A_principal_set_in_a_child_async_context_reaches_the_next_request()
    {
        using (BridgeConnection.Set("sock-1"))
        {
            // The sign-in handler runs inside the router's async method: an AsyncLocal assigned there would not flow back.
            await Task.Run(async () =>
            {
                await Task.Yield();
                BridgeConnection.SetPrincipal(Alice);
                BridgeConnection.SetAuthenticated(true);
            });

            Assert.Equal(Alice, TeamPrincipal.Current);
            Assert.True(BridgeConnection.IsAuthenticated);
            Assert.Equal(Alice, await Task.Run(() => TeamPrincipal.Current));   // a request answered on the pool
        }

        Assert.Null(TeamPrincipal.Current);
    }

    [Fact]
    public void Authentication_and_on_server_are_per_connection()
    {
        using (BridgeConnection.Set("sock-1"))
        {
            BridgeConnection.SetAuthenticated(true);
            BridgeConnection.SetOnServer(true);
            BridgeConnection.SetPrincipal(Alice);

            using (BridgeConnection.Set("sock-2"))
            {
                Assert.False(BridgeConnection.IsAuthenticated);
                Assert.False(BridgeConnection.IsOnServer);
                Assert.Null(TeamPrincipal.Current);
                BridgeConnection.SetPrincipal(Bob);
                Assert.Equal(Bob, TeamPrincipal.Current);
            }

            Assert.True(BridgeConnection.IsAuthenticated);
            Assert.True(BridgeConnection.IsOnServer);
            Assert.Equal(Alice, TeamPrincipal.Current);
        }
    }

    [Fact]
    public void Signing_out_clears_the_principal()
    {
        using (BridgeConnection.Set("sock-1"))
        {
            BridgeConnection.SetPrincipal(Alice);
            BridgeConnection.SetPrincipal(null);
            Assert.Null(TeamPrincipal.Current);
        }
    }

    [Fact]
    public void The_owner_principal_is_the_fixed_owner_id_with_no_sign_in_session()
    {
        Assert.Equal("owner", TeamPrincipal.Owner.UserId);
        Assert.Null(TeamPrincipal.Owner.SessionId);
        Assert.True(TeamPrincipal.Owner.IsOwner);
        Assert.False(Alice.IsOwner);
    }

    [Fact]
    public async Task Closing_by_sign_in_session_closes_only_the_matching_connections_with_the_reason()
    {
        var reasons = new ConcurrentDictionary<string, string>();
        using var a1 = Connection("sock-a1", Alice, reasons);
        using var a2 = Connection("sock-a2", new TeamPrincipal("user-alice", "session-a2"), reasons);
        using var b1 = Connection("sock-b1", Bob, reasons);
        using var anon = Connection("sock-anon", null, reasons);

        var closed = BridgeConnection.CloseConnectionsForSignInSessions(new[] { "session-a1", "session-b1" }, "session ended: signed_out");

        Assert.Equal(2, closed);
        await WaitForAsync(() => reasons.Count == 2);
        Assert.Equal("session ended: signed_out", reasons["sock-a1"]);
        Assert.Equal("session ended: signed_out", reasons["sock-b1"]);
        Assert.False(reasons.ContainsKey("sock-a2"));
        Assert.False(reasons.ContainsKey("sock-anon"));
    }

    [Fact]
    public void Closing_by_an_empty_session_list_closes_nothing()
    {
        var reasons = new ConcurrentDictionary<string, string>();
        using var a1 = Connection("sock-a1", Alice, reasons);

        Assert.Equal(0, BridgeConnection.CloseConnectionsForSignInSessions(Array.Empty<string>(), "session ended: expired"));
        Assert.Empty(reasons);
    }

    [Fact]
    public async Task Close_all_except_current_spares_the_caller()
    {
        var reasons = new ConcurrentDictionary<string, string>();
        using var other1 = Connection("sock-other-1", Bob, reasons);
        using var other2 = Connection("sock-other-2", null, reasons);

        using (BridgeConnection.Set("sock-enabler"))
        {
            BridgeConnection.SetCloser(reason => { reasons["sock-enabler"] = reason; return Task.CompletedTask; });

            var closed = BridgeConnection.CloseAll("team mode turned on", exceptCurrent: true);

            Assert.True(closed >= 2);
        }

        await WaitForAsync(() => reasons.ContainsKey("sock-other-1") && reasons.ContainsKey("sock-other-2"));
        Assert.Equal("team mode turned on", reasons["sock-other-1"]);
        Assert.Equal("team mode turned on", reasons["sock-other-2"]);
        Assert.False(reasons.ContainsKey("sock-enabler"));
    }

    [Fact]
    public async Task Close_all_including_current_closes_the_caller_too()
    {
        var reasons = new ConcurrentDictionary<string, string>();
        using (BridgeConnection.Set("sock-caller"))
        {
            BridgeConnection.SetCloser(reason => { reasons["sock-caller"] = reason; return Task.CompletedTask; });
            BridgeConnection.CloseAll("team mode turned off", exceptCurrent: false);
        }

        await WaitForAsync(() => reasons.ContainsKey("sock-caller"));
        Assert.Equal("team mode turned off", reasons["sock-caller"]);
    }

    [Fact]
    public async Task Notify_user_reaches_only_that_users_connections()
    {
        var received = new ConcurrentDictionary<string, RpcMessage>();
        using var a1 = Notifiable("sock-a1", Alice, received);
        using var a2 = Notifiable("sock-a2", new TeamPrincipal("user-alice", "session-a2"), received);
        using var b1 = Notifiable("sock-b1", Bob, received);

        var notice = new RpcMessage { MessageType = MessageTypes.AccountNotice, RequestId = 0, Payload = new byte[] { 1 } };
        var sent = BridgeConnection.NotifyUser("user-alice", notice);

        Assert.Equal(2, sent);
        await WaitForAsync(() => received.Count == 2);
        Assert.Same(notice, received["sock-a1"]);
        Assert.Same(notice, received["sock-a2"]);
        Assert.False(received.ContainsKey("sock-b1"));
    }

    [Fact]
    public void A_failing_closer_or_notifier_is_counted_and_does_not_stop_the_others()
    {
        var reasons = new ConcurrentDictionary<string, string>();
        using var bad = Connection("sock-bad", Alice, reasons, throws: true);
        using var good = Connection("sock-good", new TeamPrincipal("user-alice", "session-a2"), reasons);

        var closed = BridgeConnection.CloseConnectionsForSignInSessions(new[] { "session-a1", "session-a2" }, "session ended: disabled");

        Assert.Equal(2, closed);
        Assert.Equal("session ended: disabled", reasons["sock-good"]);
    }

    [Fact]
    public void A_scope_restores_the_previous_connection_and_unlists_its_own()
    {
        var reasons = new ConcurrentDictionary<string, string>();
        using (BridgeConnection.Set("sock-outer"))
        {
            BridgeConnection.SetPrincipal(Alice);
            using (BridgeConnection.Set("sock-inner"))
            {
                BridgeConnection.SetPrincipal(Bob);
                BridgeConnection.SetCloser(reason => { reasons["sock-inner"] = reason; return Task.CompletedTask; });
            }

            Assert.Equal(Alice, TeamPrincipal.Current);
        }

        // The inner connection's scope ended: it is no longer listed, so it is not closed.
        Assert.Equal(0, BridgeConnection.CloseConnectionsForSignInSessions(new[] { "session-b1" }, "session ended: expired"));
        Assert.Empty(reasons);
    }

    [Fact]
    public async Task The_pairing_revoke_still_closes_with_its_own_reason()
    {
        var reasons = new ConcurrentDictionary<string, string>();
        using (BridgeConnection.Set("sock-paired"))
        {
            BridgeConnection.SetTokenHash("hash-1");
            BridgeConnection.SetCloser(reason => { reasons["sock-paired"] = reason; return Task.CompletedTask; });

            Assert.Equal(1, BridgeConnection.CloseConnectionsWithToken("hash-1"));
        }

        await WaitForAsync(() => reasons.ContainsKey("sock-paired"));
        Assert.Equal(BridgeConnection.PairingRevokedReason, reasons["sock-paired"]);
    }

    /// <summary>
    /// A connection held open on another async flow until disposed, as the transport holds one for a socket's life. Its
    /// closer records the reason; <paramref name="throws"/> makes it throw instead.
    /// </summary>
    private static OpenConnection Connection(
        string socketId, TeamPrincipal? principal, ConcurrentDictionary<string, string> reasons, bool throws = false) =>
        new(socketId, () =>
        {
            BridgeConnection.SetPrincipal(principal);
            BridgeConnection.SetCloser(reason =>
            {
                if (throws) throw new InvalidOperationException("closer failed");
                reasons[socketId] = reason;
                return Task.CompletedTask;
            });
        });

    private static OpenConnection Notifiable(string socketId, TeamPrincipal principal, ConcurrentDictionary<string, RpcMessage> received) =>
        new(socketId, () =>
        {
            BridgeConnection.SetPrincipal(principal);
            BridgeConnection.SetNotifier(message => { received[socketId] = message; return Task.CompletedTask; });
        });

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    private sealed class OpenConnection : IDisposable
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Task _flow;

        public OpenConnection(string socketId, Action configure)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _flow = Task.Run(async () =>
            {
                using (BridgeConnection.Set(socketId))
                {
                    configure();
                    ready.SetResult();
                    await _release.Task;
                }
            });
            ready.Task.Wait(TimeSpan.FromSeconds(5));
        }

        public void Dispose()
        {
            _release.TrySetResult();
            _flow.Wait(TimeSpan.FromSeconds(5));
        }
    }
}

/// <summary>
/// The live-connection list is process-wide: tests that close "all" connections must not run beside tests that hold some.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BridgeConnectionCollection
{
    public const string Name = "Bridge connections (process-wide list)";
}
