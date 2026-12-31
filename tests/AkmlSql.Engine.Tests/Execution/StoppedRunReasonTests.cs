using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Execution;
using AkmlSql.Engine.Schema;
using MessagePack;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AkmlSql.Engine.Tests.Execution;

/// <summary>
/// UI test 2026-12-29, AD-17: a run the engine stopped, because its connection was taken away or changed, says so in its reply.
/// It read "Query was cancelled by user." to a person who cancelled nothing.
/// </summary>
[Collection("ExecuteQueryIntegration")]
public sealed class StoppedRunReasonTests
{
    private const string ConnString =
        "Server=(local);Database=master;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=15";

    private const string Reason = "An administrator changed Sales (prod). Connect again to use it.";

    private static bool TryReachLocalSql()
    {
        try
        {
            using var conn = new SqlConnection(ConnString);
            conn.Open();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static RpcMessage Execute(string sessionId, string sql, string queryId) => new()
    {
        MessageType = MessageTypes.ExecuteQuery,
        RequestId = 1,
        Payload = MessagePackSerializer.Serialize(new ExecuteQueryRequest
        {
            SessionId = sessionId, Sql = sql, MaxRows = 100, CommandTimeoutSeconds = 60, QueryId = queryId,
        }),
    };

    [Fact]
    public async Task A_close_gives_its_reason_to_the_runs_it_stops_but_not_to_one_the_user_cancelled()
    {
        var connection = new SessionConnection("s");
        using var cancelled = new CancellationTokenSource();
        using var running = new CancellationTokenSource();
        connection.RegisterQuery("by-user", cancelled);
        connection.RegisterQuery("running", running);

        Assert.True(connection.TryCancel("by-user"));
        await connection.CloseAsync(TimeSpan.FromSeconds(1), CancellationToken.None, Reason);

        Assert.True(cancelled.IsCancellationRequested && running.IsCancellationRequested);
        Assert.Null(connection.StoppedReasonOf("by-user"));
        Assert.Equal(Reason, connection.StoppedReasonOf("running"));
        connection.CompleteQuery("running");
        Assert.Null(connection.StoppedReasonOf("running"));
    }

    [Fact]
    public async Task A_close_without_a_reason_still_says_that_the_connection_was_closed()
    {
        var connection = new SessionConnection("s");
        using var running = new CancellationTokenSource();
        connection.RegisterQuery("running", running);

        await connection.CloseAsync(TimeSpan.FromSeconds(1), CancellationToken.None);

        Assert.Equal(SessionConnection.ClosedReason, connection.StoppedReasonOf("running"));
    }

    [SkippableFact]
    public async Task A_run_stopped_by_the_engine_replies_with_why()
    {
        Skip.IfNot(TryReachLocalSql(), "No local SQL Server.");
        var registry = new SessionConnectionRegistry();
        var handler = new ExecuteQueryHandler(registry, new SchemaCacheManager());

        var run = handler.HandleAsync(Execute("s-stopped", "WAITFOR DELAY '00:00:20'; SELECT 1 AS never;", "q"), _ => (ConnString, "master"), CancellationToken.None);
        await Task.Delay(1_000);
        await registry.CloseAsync("s-stopped", TimeSpan.FromSeconds(5), CancellationToken.None, Reason);
        var result = MessagePackSerializer.Deserialize<ExecuteQueryResult>((await run)!.Payload!);

        Assert.Equal((ExecuteStatus.Cancelled, Reason, Reason), (result.Status, result.StoppedReason, result.ErrorMessage));
    }

    [SkippableFact]
    public async Task A_run_the_user_cancels_gives_no_reason()
    {
        Skip.IfNot(TryReachLocalSql(), "No local SQL Server.");
        var registry = new SessionConnectionRegistry();
        var handler = new ExecuteQueryHandler(registry, new SchemaCacheManager());

        var run = handler.HandleAsync(Execute("s-user", "WAITFOR DELAY '00:00:20'; SELECT 1 AS never;", "q"), _ => (ConnString, "master"), CancellationToken.None);
        await Task.Delay(1_000);
        registry.TryGet("s-user")!.TryCancel("q");
        var result = MessagePackSerializer.Deserialize<ExecuteQueryResult>((await run)!.Payload!);

        Assert.Equal((ExecuteStatus.Cancelled, (string?)null), (result.Status, result.StoppedReason));
        await registry.CloseAsync("s-user", TimeSpan.FromSeconds(5), CancellationToken.None);
    }
}
