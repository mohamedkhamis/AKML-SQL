using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Execution;
using AkmlSql.Engine.Schema;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Execution;

/// <summary>
/// Review of PR #262 (R03): a script Parse will not send is answered before the session's connection is touched. The lookup
/// names a server nothing listens on, so a reply that needed the server would be the driver's error, and the registry would
/// hold a connection for the session.
/// </summary>
public sealed class ParseWithoutServerTests
{
    private const string Session = "s1";

    private static (string? ConnectionString, string? DatabaseName) Unreachable(string _) =>
        ("Server=127.0.0.1,1;Database=x;User ID=u;Password=p;Encrypt=false;Connect Timeout=5", "x");

    private static async Task<(ExecuteQueryResult Result, SessionConnectionRegistry Registry)> ParseAsync(string sql)
    {
        var registry = new SessionConnectionRegistry();
        var handler = new ExecuteQueryHandler(registry, new SchemaCacheManager());
        var request = new RpcMessage
        {
            MessageType = MessageTypes.ExecuteParse,
            RequestId = 7,
            Payload = MessagePackSerializer.Serialize(new ExecuteQueryRequest { SessionId = Session, Sql = sql, QueryId = "q1" }),
        };

        var reply = await handler.HandleAsync(request, Unreachable, parseOnly: true, CancellationToken.None);

        Assert.NotNull(reply);
        Assert.Equal(MessageTypes.ExecuteParseResult, reply!.MessageType);
        Assert.Equal(7, reply.RequestId);
        return (MessagePackSerializer.Deserialize<ExecuteQueryResult>(reply.Payload!), registry);
    }

    [Fact]
    public async Task A_script_that_sets_PARSEONLY_is_refused_on_its_line_and_nothing_is_sent()
    {
        var (result, registry) = await ParseAsync("SELECT 1;\nGO\nSELECT 2;\nIF 1 = 0\n    SET PARSEONLY OFF;\nGO\nDELETE FROM dbo.t;");

        Assert.Null(registry.TryGet(Session));
        Assert.Equal("q1", result.QueryId);
        Assert.Equal(ExecuteStatus.Error, result.Status);
        var error = Assert.Single(result.MessageDetails, m => m.Kind == ExecuteMessageKind.Error);
        Assert.Equal(ParseScriptGuard.SetsParseOnly, error.Text);
        Assert.Equal(1, error.BatchIndex);
        Assert.Equal(3, error.Line);                 // within its batch, as a server message's line is
        Assert.Equal(3, result.Batches[1].StartLine);
        Assert.Equal(new[] { ExecuteStatus.Ok, ExecuteStatus.Error, ExecuteStatus.Ok }, result.Batches.Select(b => b.Status));
        Assert.Contains(result.MessageDetails, m => m.Kind == ExecuteMessageKind.System && m.Text == ParseScriptGuard.CheckedInEngine);
        Assert.Empty(result.ResultSets);
    }

    [Fact]
    public async Task A_batch_the_engine_cannot_parse_is_answered_from_its_own_errors_and_nothing_is_sent()
    {
        var (result, registry) = await ParseAsync("SELECT 1;\nGO\nSELECT 1;\nSELECT 2;\nSELEC 3;");

        Assert.Null(registry.TryGet(Session));
        Assert.Equal(ExecuteStatus.Error, result.Status);
        var error = Assert.Single(result.MessageDetails, m => m.Kind == ExecuteMessageKind.Error);
        Assert.Equal(1, error.BatchIndex);
        Assert.Equal(3, error.Line);
        Assert.Equal(102, error.Number);             // worded as the server words a syntax error, as the browser's own check does
        Assert.Contains("SELEC", error.Text, StringComparison.Ordinal);
        Assert.Contains(result.MessageDetails, m => m.Kind == ExecuteMessageKind.System && m.Text == ParseScriptGuard.CheckedInEngine);
    }

    [Fact]
    public async Task A_script_that_only_mentions_the_word_is_checked_in_the_engine_and_passes()
    {
        var (result, registry) = await ParseAsync("-- run this with SET PARSEONLY ON first\nSELECT 'parseonly' AS word;");

        Assert.Null(registry.TryGet(Session));
        Assert.Equal(ExecuteStatus.Ok, result.Status);
        Assert.DoesNotContain(result.MessageDetails, m => m.Kind == ExecuteMessageKind.Error);
        Assert.Contains(result.MessageDetails, m => m.Kind == ExecuteMessageKind.System && m.Text == ParseScriptGuard.MentionsParseOnlyNote);
    }

    [Fact]
    public async Task Any_other_script_still_goes_to_the_server()
    {
        var (result, registry) = await ParseAsync("SET NOEXEC ON;\nGO\nSELECT 1;");

        Assert.NotNull(registry.TryGet(Session));    // the session's connection was asked for
        Assert.Equal(ExecuteStatus.Error, result.Status);   // and nothing listens there
        Assert.DoesNotContain(result.MessageDetails ?? Array.Empty<ExecuteMessageDto>(), m => m.Kind == ExecuteMessageKind.System);
    }
}
