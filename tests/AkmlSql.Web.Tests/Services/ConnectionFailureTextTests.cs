using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using MessagePack;
using Xunit;

namespace AkmlSql.Web.Tests.Services;

/// <summary>
/// UI test 2026-12-29, CB-1: "Could not reach the engine: " stood before every error of a connection, also before "Bridge disconnected."
/// and before what the server itself had refused. A request that never left, one that got no answer and a refusal are three things.
/// </summary>
public sealed class ConnectionFailureTextTests
{
    private sealed class FailingBridge(Exception failure, bool team) : IEngineBridge
    {
        public BridgeState State { get; set; } = BridgeState.Open;
        public string[] EngineCapabilities => new[] { SqlConnectionService.CapabilitySessionDatabase, SqlConnectionService.CapabilityPostgreSql };
        public string? EngineVersion => null;
        public string? TeamMode => team ? TeamStates.On : TeamStates.Off;
        public bool TestPasses { get; set; }
        public event Action<BridgeState>? StateChanged { add { } remove { } }
        public event Action<DateTimeOffset?>? RetryScheduled { add { } remove { } }
        public event Action<TlsFingerprintMismatch>? FingerprintMismatchDetected { add { } remove { } }

        public Task<HandshakeResponse> ConnectAsync(EngineConnection c, string? b, string? p, CancellationToken ct) => Task.FromResult(new HandshakeResponse());

        public Task<TResponse> SendAsync<TRequest, TResponse>(int type, TRequest request, CancellationToken ct) where TRequest : class where TResponse : class =>
            TestPasses && new TestSqlConnectionResponse { Ok = true } is TResponse passed ? Task.FromResult(passed) : Task.FromException<TResponse>(failure);

        public bool NotificationsPass { get; set; }
        public Task SendNotificationAsync<TPayload>(int type, TPayload payload, CancellationToken ct) where TPayload : class =>
            NotificationsPass ? Task.CompletedTask : Task.FromException(failure);

        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => default;
    }

    private sealed class NoDiagnostics : IDiagnosticsRingBuffer
    {
        public void Log(DiagnosticLevel level, string source, string message, object? data = null) { }
        public IReadOnlyList<DiagnosticEntry> Snapshot() => Array.Empty<DiagnosticEntry>();
        public void Clear() { }
        public Task FlushAsync() => Task.CompletedTask;
        public Task RestoreAsync() => Task.CompletedTask;
    }

    private static readonly ConnectionTarget Shared = new(DatabaseKind.SqlServer, "localhost", "Sales", WindowsAuth: true, SharedConnectionId: "s1");
    private static readonly ConnectionTarget Typed = new(DatabaseKind.SqlServer, "localhost", "Sales", WindowsAuth: true);
    private static readonly ConnectionTarget Postgres = new(DatabaseKind.PostgreSql, "localhost", "sales", WindowsAuth: false, User: "app", Password: "pw");

    private static SqlConnectionService Service(FailingBridge bridge) => new(bridge, new NoDiagnostics());

    public static TheoryData<Exception, bool, string> Failures => new()
    {
        { new EngineLinkLostException("Bridge disconnected.", sent: true), true, "The connection to the AKML server was lost before it answered. Try again." },
        { new EngineLinkLostException("Bridge disconnected.", sent: true), false, "The connection to the engine was lost before it answered. Try again." },
        { new EngineLinkLostException("Bridge is not open."), true, "Can't reach the AKML server." },
        { new RequestNotSentException(new InvalidOperationException("WebSocket is closing")), true, "Can't reach the AKML server." },
        { new RequestNotSentException(new InvalidOperationException("WebSocket is closing")), false, "Can't reach the engine." },
        { new EngineRefusedException("You don't have permission to connect to a database."), true, "You don't have permission to connect to a database." },
        { new OperationCanceledException(), true, "The AKML server did not answer in time. Try again." },
        { new MessagePackSerializationException("Unexpected msgpack code 194"), true, "The answer of the AKML server could not be read. Reload the page and try again." },
    };

    [Theory, MemberData(nameof(Failures))]
    public async Task Each_failure_of_a_connection_is_told_in_its_own_words(Exception failure, bool team, string expected)
    {
        foreach (var target in new[] { Shared, Typed, Postgres })
        {
            var sql = Service(new FailingBridge(failure, team));
            Assert.Equal(expected, (await sql.TestAsync(target, CancellationToken.None)).Error);
            Assert.Equal(expected, (await sql.ListDatabasesAsync(target, CancellationToken.None)).Error);
            Assert.Equal(expected, (await sql.ConnectAsync(target, CancellationToken.None)).Error);
        }
    }

    [Fact]
    public async Task A_connect_whose_last_message_could_not_leave_says_that_the_server_cannot_be_reached()
    {
        // A notification has no answer to wait for: whatever the socket says, it did not go.
        foreach (var failure in new Exception[] { new EngineLinkLostException("Bridge is not open."), new InvalidOperationException("The socket is closing") })
        foreach (var target in new[] { Shared, Typed, Postgres })
        {
            var sql = Service(new FailingBridge(failure, team: true) { TestPasses = true });
            var result = await sql.ConnectAsync(target, CancellationToken.None);
            Assert.False(result.Ok);
            Assert.Equal("Can't reach the AKML server.", result.Error);
        }
    }

    [Fact]
    public async Task The_database_list_of_the_toolbar_says_it_too()
    {
        var bridge = new FailingBridge(new EngineLinkLostException("Bridge disconnected.", sent: true), team: true) { TestPasses = true, NotificationsPass = true };
        var sql = Service(bridge);
        Assert.True((await sql.ConnectAsync(Typed, CancellationToken.None)).Ok);

        const string lost = "The connection to the AKML server was lost before it answered. Try again.";
        Assert.Equal(lost, (await sql.ListDatabasesForSessionAsync(CancellationToken.None)).Error);
        Assert.Equal(lost, (await sql.ChangeDatabaseAsync("Other", CancellationToken.None)).Error);
    }

    [Theory]
    [InlineData(true, BridgeState.Reconnecting, "Can't reach the AKML server.")]
    [InlineData(true, BridgeState.Failed, "Can't reach the AKML server.")]
    [InlineData(false, BridgeState.Reconnecting, "Can't reach the engine.")]
    public async Task Nobody_is_asked_to_pair_an_engine_that_is_only_away(bool team, BridgeState state, string expected)
    {
        foreach (var target in new[] { Typed, Postgres })
        {
            var sql = Service(new FailingBridge(new InvalidOperationException("not reached"), team) { State = state });
            Assert.Equal(expected, (await sql.TestAsync(target, CancellationToken.None)).Error);
            Assert.Equal(expected, (await sql.ListDatabasesAsync(target, CancellationToken.None)).Error);
            Assert.Equal(expected, (await sql.ConnectAsync(target, CancellationToken.None)).Error);
        }
    }

    private sealed class Dialler(EngineConnectFailureKind? kind) : IEngineAutoConnect
    {
        public EngineConnectFailure? LastFailure => kind is { } k ? new(k, "The engine speaks another version.", null) : null;
        public event Action? FailureChanged { add { } remove { } }
        public Task StartAsync() => Task.CompletedTask;
        public Task RetryNowAsync() => Task.CompletedTask;
    }

    /// <summary>The paired engine was stopped when the page opened: the status bar said that it does not respond, the dialog "Pair an engine first".</summary>
    [Theory]
    [InlineData(BridgeState.Failed, EngineConnectFailureKind.Unreachable, "Can't reach the engine.")]
    [InlineData(BridgeState.Connecting, EngineConnectFailureKind.Unreachable, "Can't reach the engine.")]
    [InlineData(BridgeState.Connecting, null, "Can't reach the engine.")]   // the first attempt runs
    [InlineData(BridgeState.Failed, EngineConnectFailureKind.Rejected, "The engine speaks another version.")]
    [InlineData(BridgeState.Disconnected, EngineConnectFailureKind.NotPaired, "Pair an engine first")]
    [InlineData(BridgeState.Failed, EngineConnectFailureKind.PairingRequired, "Pair an engine first")]
    [InlineData(BridgeState.Disconnected, null, "Pair an engine first")]
    public async Task Only_a_browser_without_a_pairing_is_told_to_pair_an_engine(BridgeState state, EngineConnectFailureKind? failure, string expected)
    {
        foreach (var target in new[] { Typed, Postgres })
        {
            var sql = new SqlConnectionService(new FailingBridge(new InvalidOperationException("not reached"), team: false) { State = state },
                new NoDiagnostics(), autoConnect: new Dialler(failure));
            Assert.StartsWith(expected, (await sql.TestAsync(target, CancellationToken.None)).Error);
            Assert.StartsWith(expected, (await sql.ListDatabasesAsync(target, CancellationToken.None)).Error);
            Assert.StartsWith(expected, (await sql.ConnectAsync(target, CancellationToken.None)).Error);
        }
    }
}
