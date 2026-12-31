using System.Diagnostics;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Library;
using MessagePack;
using Xunit;
using Xunit.Abstractions;

namespace AkmlSql.Engine.Tests.Team.Library;

/// <summary>
/// Spec 048 (T074, SC-007): with 5,000 saved queries of realistic sizes, a search through the <c>Library</c> handler answers
/// within one second.
/// </summary>
public sealed class LibraryScaleTests(ITestOutputHelper output) : IDisposable
{
    private const int Count = 5_000;
    private readonly TeamTestKit _kit = new();

    public void Dispose() => _kit.Dispose();

    [Fact]
    public async Task A_search_over_5000_queries_comes_back_within_a_second()
    {
        Seed();
        var engine = EngineComposition.Build(team: _kit.Services);
        var request = new RpcMessage
        {
            MessageType = MessageTypes.LibraryRequest,
            RequestId = 1,
            Payload = MessagePackSerializer.Serialize(new LibraryRequest { Action = LibraryReadActions.Search, Text = "warehouse", Limit = 50 }),
        };

        // Warm once (the first query compiles the statements and pages the index in), then measure.
        await engine.Router.RouteAsync(request, engine.Context, CancellationToken.None);
        var clock = Stopwatch.StartNew();
        var reply = await engine.Router.RouteAsync(request, engine.Context, CancellationToken.None);
        clock.Stop();

        var response = MessagePackSerializer.Deserialize<LibraryResponse>(reply!.Payload!);
        output.WriteLine($"SC-007: a search over {Count} saved queries answered in {clock.ElapsedMilliseconds} ms ({response.Total} matches, first {response.Queries.Length}).");
        Assert.True(response.Ok, response.Message);
        Assert.Equal(50, response.Queries.Length);
        Assert.True(response.Total >= 50);
        Assert.True(clock.ElapsedMilliseconds < 1_000, $"search took {clock.ElapsedMilliseconds} ms (budget 1000 ms)");
    }

    private void Seed()
    {
        var library = new LibraryStore(_kit.Store, AkmlSql.Engine.Team.Audit.NullAuditLog.Instance);
        var root = library.Tree(new LibraryCaller(TeamStore.OwnerUserId, false), null).Folders.Single().Id;
        var random = new Random(48);
        var words = new[] { "customer", "orders", "invoice", "warehouse", "region", "product", "supplier", "payment", "shipment", "employee" };

        using var conn = _kit.Store.Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "INSERT INTO queries (id, folder_id, name, description, sql_text, kind, version, created_utc, created_by, modified_utc, modified_by) " +
            "VALUES ($id, $f, $n, $d, $s, 'sqlserver', 1, $t, 'owner', $t, 'owner')";
        var id = cmd.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Text);
        cmd.Parameters.AddWithValue("$f", root);
        var name = cmd.Parameters.Add("$n", Microsoft.Data.Sqlite.SqliteType.Text);
        var description = cmd.Parameters.Add("$d", Microsoft.Data.Sqlite.SqliteType.Text);
        var sql = cmd.Parameters.Add("$s", Microsoft.Data.Sqlite.SqliteType.Text);
        cmd.Parameters.AddWithValue("$t", TeamStore.Iso(_kit.Now));
        for (var i = 0; i < Count; i++)
        {
            var a = words[random.Next(words.Length)];
            var b = words[random.Next(words.Length)];
            id.Value = Guid.NewGuid().ToString("N");
            name.Value = $"{a} by {b} {i}";
            description.Value = $"Report of {a} grouped by {b}.";
            var lines = random.Next(5, 120);
            sql.Value = string.Join("\n", Enumerable.Range(0, lines).Select(l =>
                $"SELECT {words[random.Next(words.Length)]}_id, SUM(amount) FROM dbo.{words[random.Next(words.Length)]} WHERE created > '2026-0{l % 9 + 1}-01' GROUP BY {a}_id;"));
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }
}
