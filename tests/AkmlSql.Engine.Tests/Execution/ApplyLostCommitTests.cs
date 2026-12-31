using System.Net;
using System.Net.Sockets;
using System.Text;
using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Execution;
using AkmlSql.Engine.PostgreSql;
using AkmlSql.Engine.Tests.PostgreSql;
using MessagePack;
using Microsoft.Data.SqlClient;
using Npgsql;
using Xunit;

namespace AkmlSql.Engine.Tests.Execution;

/// <summary>
/// UI test 2026-12-29 (GR-6, GR-7). The grid sends an Apply again when the engine answers <c>NoConnection</c>, so that answer must mean
/// "nothing ran". An Apply whose commit lost its connection may have been saved: it was an error, and the page said "Nothing was saved".
/// </summary>
[Collection("PostgreSqlLive")]
public sealed class ApplyLostCommitTests
{
    [Fact]
    public async Task No_connection_is_answered_before_anything_is_opened_and_a_connection_that_fails_is_another_answer()
    {
        async Task<ApplyChangesResult> ApplyAsync(string? connectionString)
        {
            var registry = new SessionConnectionRegistry();
            var request = new ApplyChangesRequest { SessionId = "s", BaseTable = "t", Edits = new[] { new CrudEditDto { Op = CrudOp.Insert } } };
            var reply = await new ApplyChangesHandler(registry).HandleAsync(
                new RpcMessage { MessageType = MessageTypes.ApplyChanges, RequestId = 1, Payload = MessagePackSerializer.Serialize(request) },
                _ => (connectionString, null), CancellationToken.None);
            return MessagePackSerializer.Deserialize<ApplyChangesResult>(reply!.Payload!);
        }

        var none = await ApplyAsync(null);
        Assert.Equal(ExecuteStatus.NoConnection, none.Status);
        Assert.Equal("There was no connection to the database.", none.ErrorMessage);   // past tense: it stays by Apply while the user connects again
        Assert.Equal(ExecuteStatus.Error, (await ApplyAsync("Server=127.0.0.1,1;Integrated Security=true;Connect Timeout=1;Encrypt=false")).Status);
    }

    [SkippableFact]
    public async Task A_SQL_Server_commit_that_loses_its_connection_may_have_been_saved()
    {
        const string direct = "Server=127.0.0.1,1433;Database=Northwind_AutoTest;Integrated Security=true;Encrypt=false;Pooling=false;Connect Timeout=5";
        await using var check = new SqlConnection(direct);
        try { await check.OpenAsync(); }
        catch (SqlException) { Skip.If(true, "No local SQL Server with Northwind_AutoTest on 127.0.0.1:1433."); }
        var table = "akml_uitest_gr_commit_" + Guid.NewGuid().ToString("N")[..8];
        async Task<object?> ScalarAsync(string sql) { await using var cmd = new SqlCommand(sql, check); return await cmd.ExecuteScalarAsync(); }
        await ScalarAsync($"CREATE TABLE dbo.{table} (id int IDENTITY PRIMARY KEY, name nvarchar(20) NULL)");
        try
        {
            // TDS: a transaction manager request (0x0E) of type 7 is the commit; the type follows the packet header and ALL_HEADERS.
            using var link = new CutAfter(1433, p => p.Length > 12 && p[0] == 0x0E && p[8 + BitConverter.ToInt32(p, 8)] == 7);
            await using var conn = new SqlConnection(direct.Replace("1433", link.Port.ToString()) + ";ConnectRetryCount=0");
            await conn.OpenAsync();

            var result = await ApplyChangesHandler.ApplyOnConnectionAsync(conn, new ApplyChangesRequest
            {
                BaseSchema = "dbo", BaseTable = table,
                Edits = new[]
                {
                    new CrudEditDto
                    {
                        Op = CrudOp.Insert,
                        SetCells = new[] { new CrudCellDto { BaseColumnName = "name", ProviderType = (int)System.Data.SqlDbType.NVarChar, Size = 20, Value = "new" } },
                    },
                },
            }, CancellationToken.None);

            Assert.True(link.WasCut);
            Assert.Equal((ExecuteStatus.Disconnected, ApplyChangesHandler.CommitUnknownText), (result.Status, result.ErrorMessage));
            Assert.Equal(1, await ScalarAsync($"SELECT COUNT(*) FROM dbo.{table}"));   // it was saved, indeed
        }
        finally { await ScalarAsync($"DROP TABLE dbo.{table}"); }
    }

    [SkippableFact]
    [Trait("Category", "PostgreSql")]
    public async Task A_PostgreSQL_commit_that_loses_its_connection_may_have_been_saved()
    {
        await using var database = await PgTestServer.CreateDatabaseAsync("CREATE TABLE people (id serial PRIMARY KEY, name text NOT NULL);");
        var direct = new NpgsqlConnectionStringBuilder(database.ConnectionString) { Pooling = false, SslMode = SslMode.Disable };
        using var link = new CutAfter(direct.Port, p => Encoding.ASCII.GetString(p).Contains("COMMIT"));
        await using var conn = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(direct.ConnectionString) { Host = "127.0.0.1", Port = link.Port }.ConnectionString);
        await conn.OpenAsync();

        var result = await new PgApplyRunner().RunAsync(conn, new ApplyChangesRequest
        {
            BaseSchema = "public", BaseTable = "people",
            Edits = new[] { new CrudEditDto { Op = CrudOp.Insert, SetCells = new[] { new CrudCellDto { BaseColumnName = "name", TypeName = "text", Value = "new" } } } },
        }, TransactionState.None, CancellationToken.None);

        Assert.True(link.WasCut);
        Assert.Equal(ExecuteStatus.Disconnected, result.Status);
        await using var check = new NpgsqlConnection(direct.ConnectionString);
        await check.OpenAsync();
        await using var count = new NpgsqlCommand("SELECT count(*) FROM people", check);
        Assert.Equal(1L, await count.ExecuteScalarAsync());
    }

    /// <summary>A local link to a server that forwards everything, and is cut when the client has sent the packet asked for: the
    /// server gets it, its answer never arrives.</summary>
    private sealed class CutAfter : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);

        public int Port { get; }
        public bool WasCut { get; private set; }

        public CutAfter(int serverPort, Func<byte[], bool> last)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(async () =>
            {
                using var client = await _listener.AcceptTcpClientAsync();
                using var server = new TcpClient();
                await server.ConnectAsync(IPAddress.Loopback, serverPort);
                var back = server.GetStream().CopyToAsync(client.GetStream());
                var buffer = new byte[64 * 1024];
                int n;
                while ((n = await client.GetStream().ReadAsync(buffer)) > 0)
                {
                    bool cut = last(buffer[..n]);
                    if (cut)
                    {
                        WasCut = true;
                        client.Client.Shutdown(SocketShutdown.Send);   // before the server hears of it, so no answer slips through
                    }
                    await server.GetStream().WriteAsync(buffer.AsMemory(0, n));
                    if (!cut) continue;
                    await Task.Delay(500);
                    return;
                }
            });
        }

        public void Dispose() => _listener.Stop();
    }
}
