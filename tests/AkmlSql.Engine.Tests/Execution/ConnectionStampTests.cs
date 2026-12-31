using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Execution;
using MessagePack;
using Xunit;

namespace AkmlSql.Engine.Tests.Execution;

/// <summary>
/// Review finding WEB-01: an edit read through one connection must never be written through another. The execute reply stamps
/// the connection; Apply refuses a stamp that is not the session's current one, before it opens anything.
/// </summary>
public class ConnectionStampTests
{
    private const string ServerA = "Server=a.example;Database=Shop;User ID=u;Password=p";
    private const string ServerB = "Server=b.example;Database=Shop;User ID=u;Password=p";

    [Fact]
    public void The_stamp_follows_server_login_database_and_kind()
    {
        var a = ConnectionStamp.Of(DatabaseKind.SqlServer, ServerA);
        Assert.Equal(a, ConnectionStamp.Of(DatabaseKind.SqlServer, ServerA));
        Assert.NotEqual(a, ConnectionStamp.Of(DatabaseKind.SqlServer, ServerB));
        Assert.NotEqual(a, ConnectionStamp.Of(DatabaseKind.SqlServer, ServerA.Replace("Database=Shop", "Database=Other")));
        Assert.NotEqual(a, ConnectionStamp.Of(DatabaseKind.SqlServer, ServerA.Replace("User ID=u", "User ID=v")));
        Assert.NotEqual(a, ConnectionStamp.Of(DatabaseKind.PostgreSql, ServerA));
        Assert.Null(ConnectionStamp.Of(DatabaseKind.SqlServer, null));
    }

    // As the web page writes them, and as the engine writes them when it moves the session to another database.
    private const string TypedSqlServer = "Server=localhost;Database=Shop;Integrated Security=true;TrustServerCertificate=true;Application Name=AKML SQL";
    private const string TypedPostgres = "Host=pg.example;Port=5433;Database=shop;Username=u;Password=p;SSL Mode=prefer";

    /// <summary>UI test 2026-12-29, GR-7: a switch of database (or a USE) rewrites the session's connection string. After an engine restart
    /// the page connects with its own spelling again, so the stamp has to come from what the string says.</summary>
    [Fact]
    public void The_stamp_does_not_depend_on_how_the_connection_string_is_written()
    {
        var moved = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(TypedSqlServer.Replace("Database=Shop", "Database=master")) { InitialCatalog = "Shop" }.ConnectionString;
        Assert.NotEqual(TypedSqlServer, moved);
        Assert.Equal(ConnectionStamp.Of(DatabaseKind.SqlServer, TypedSqlServer), ConnectionStamp.Of(DatabaseKind.SqlServer, moved));

        var movedPg = new Npgsql.NpgsqlConnectionStringBuilder(TypedPostgres.Replace("Database=shop", "Database=postgres")) { Database = "shop" }.ConnectionString;
        Assert.NotEqual(TypedPostgres, movedPg);
        Assert.Equal(ConnectionStamp.Of(DatabaseKind.PostgreSql, TypedPostgres), ConnectionStamp.Of(DatabaseKind.PostgreSql, movedPg));

        Assert.Equal(ConnectionStamp.Of(DatabaseKind.SqlServer, "Database=Shop;Data Source=localhost;User ID=u;Password=p"),
            ConnectionStamp.Of(DatabaseKind.SqlServer, "server=localhost;uid=u;pwd=p;Initial Catalog=Shop;"));
    }

    [Theory]
    [InlineData(DatabaseKind.SqlServer, TypedSqlServer, "Database=Shop", "Database=Shop_Test")]
    [InlineData(DatabaseKind.SqlServer, TypedSqlServer, "Server=localhost", "Server=localhost,1444")]
    [InlineData(DatabaseKind.SqlServer, TypedSqlServer, "Integrated Security=true", "User ID=u;Password=p")]
    [InlineData(DatabaseKind.PostgreSql, TypedPostgres, "Database=shop", "Database=Shop")]
    [InlineData(DatabaseKind.PostgreSql, TypedPostgres, "Port=5433", "Port=5432")]
    [InlineData(DatabaseKind.PostgreSql, TypedPostgres, "Username=u", "Username=v")]
    [InlineData(DatabaseKind.PostgreSql, TypedPostgres, "SSL Mode=prefer", "SSL Mode=prefer;Options=-c default_transaction_read_only=on")]
    public void Another_place_or_login_is_another_stamp(DatabaseKind kind, string connection, string part, string other)
    {
        Assert.Contains(part, connection);
        Assert.NotEqual(ConnectionStamp.Of(kind, connection), ConnectionStamp.Of(kind, connection.Replace(part, other)));
    }

    [Fact]
    public void A_connection_string_nobody_can_read_is_stamped_as_it_is()
    {
        var stamp = ConnectionStamp.Of(DatabaseKind.SqlServer, "not a connection string");
        Assert.NotNull(stamp);
        Assert.NotEqual(stamp, ConnectionStamp.Of(DatabaseKind.SqlServer, "another"));
    }

    [Fact]
    public void The_stamp_does_not_carry_the_connection_string()
    {
        var stamp = ConnectionStamp.Of(DatabaseKind.SqlServer, ServerA)!;
        Assert.DoesNotContain("a.example", stamp);
        Assert.DoesNotContain("Password", stamp);
    }

    [Fact]
    public void An_unstamped_request_from_an_older_web_bundle_is_not_checked() =>
        Assert.True(ConnectionStamp.Allows(null, DatabaseKind.SqlServer, ServerB));

    /// <summary>UI test 2026-12-29, GR-7: the stamp of a result outlives an engine restart, so edits pending meanwhile can be applied.</summary>
    [Fact]
    public void The_key_is_kept_for_the_next_engine_process_and_not_in_clear()
    {
        var folder = Directory.CreateTempSubdirectory("akml-stamp-");
        try
        {
            var path = Path.Combine(folder.FullName, "new", "connection-stamp.key");

            var first = ConnectionStamp.LoadOrCreateKey(path);
            var next = ConnectionStamp.LoadOrCreateKey(path);

            Assert.Equal(32, first.Length);
            Assert.Equal(first, next);
            Assert.False(File.ReadAllBytes(path).AsSpan().IndexOf(first) >= 0);
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void A_damaged_key_file_is_replaced()
    {
        var folder = Directory.CreateTempSubdirectory("akml-stamp-");
        try
        {
            var path = Path.Combine(folder.FullName, "connection-stamp.key");
            File.WriteAllText(path, "not a key");

            var key = ConnectionStamp.LoadOrCreateKey(path);

            Assert.Equal(key, ConnectionStamp.LoadOrCreateKey(path));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void Where_no_key_can_be_kept_the_engine_still_stamps()
    {
        var folder = Directory.CreateTempSubdirectory("akml-stamp-");
        try
        {
            var asFile = Path.Combine(folder.FullName, "file");
            File.WriteAllText(asFile, string.Empty);

            Assert.Equal(32, ConnectionStamp.LoadOrCreateKey(Path.Combine(asFile, "connection-stamp.key")).Length);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData(DatabaseKind.SqlServer)]
    [InlineData(DatabaseKind.PostgreSql)]
    public async Task Apply_refuses_rows_read_through_another_connection(DatabaseKind kind)
    {
        // Rows fetched from A; the session has since been switched to B, whose table has the same name and keys.
        var handler = new ApplyChangesHandler(new SessionConnectionRegistry(), _ => kind);
        var apply = new ApplyChangesRequest
        {
            SessionId = "s",
            BaseSchema = "dbo",
            BaseTable = "People",
            ConnectionStamp = ConnectionStamp.Of(kind, ServerA),
            Edits = new[]
            {
                new CrudEditDto
                {
                    Op = CrudOp.Update,
                    SetCells = new[] { new CrudCellDto { BaseColumnName = "Name", Value = "x" } },
                    KeyCells = new[] { new CrudCellDto { BaseColumnName = "Id", Value = "1" } },
                },
            },
        };
        var request = new RpcMessage { MessageType = MessageTypes.ApplyChanges, RequestId = 7, Payload = MessagePackSerializer.Serialize(apply) };

        var reply = await handler.HandleAsync(request, _ => (ServerB, "Shop"), CancellationToken.None);
        var result = MessagePackSerializer.Deserialize<ApplyChangesResult>(reply!.Payload!);

        Assert.Equal(ExecuteStatus.Error, result.Status);
        Assert.Equal(ConnectionStamp.StaleMessage, result.ErrorMessage);
        Assert.True(result.OtherConnection);   // UI test 2026-12-29, GR-7: the grid locks the result instead of offering Apply again
        Assert.Empty(result.Results);
        Assert.Equal(7, reply.RequestId);
    }
}
