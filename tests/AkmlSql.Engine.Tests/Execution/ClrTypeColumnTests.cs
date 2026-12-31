using System.Data;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Text;
using AkmlSql.Engine.Execution;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AkmlSql.Engine.Tests.Execution;

/// <summary>
/// UI test 2026-12-29, PO-1: a SELECT with a hierarchyid, geography or geometry column failed as a whole, because the engine asked
/// for the .NET type of the column and does not ship its assembly. The bytes are read instead, as SSMS shows them.
/// </summary>
public sealed class ClrTypeColumnTests
{
    private const string Table = "#akml_uitest_po_clr";

    [SkippableFact]
    public async Task The_system_CLR_types_are_read_as_their_bytes()
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE {Table} (Id int NOT NULL PRIMARY KEY, H hierarchyid NULL, G geography NULL, M geometry NULL, N nvarchar(20) NULL); " +
            $"INSERT {Table} VALUES (1, '/1/2/', geography::Point(30, 31, 4326), geometry::Point(30, 31, 0), N'a'), (2, NULL, NULL, NULL, NULL), (3, '/', NULL, NULL, N'c');");

        var set = await FetchAsync(conn, $"SELECT Id, H, G, M, N FROM {Table} ORDER BY Id;");

        Assert.Equal(new[] { "int", "hierarchyid", "geography", "geometry", "nvarchar(20)" }, set.ColumnSqlTypes);
        Assert.Equal(new[] { "0x5B40", "0xE6100000010C0000000000003E400000000000003F40", "0x00000000010C0000000000003E400000000000003F40" },
            Enumerable.Range(1, 3).Select(c => Shown(set, 0, c)));
        Assert.Equal(new string?[] { "2", null, null, null, null }, set.Rows[1]);
        Assert.Equal("0x", Shown(set, 2, 1));   // the root of a hierarchy has no bytes, and is not NULL
        Assert.Equal("c", set.Rows[2][4]);
        Assert.True(set.IsEditable);
    }

    /// <summary>An alias type also has a name of its own in a schema; it stays the text it is.</summary>
    [SkippableFact]
    public async Task An_alias_type_is_not_taken_for_a_CLR_type()
    {
        await using var conn = await LocalSqlAsync();
        var set = await FetchAsync(conn, "SELECT TOP (1) name, CAST(N'x' AS sysname) AS S FROM sys.types WHERE name = N'geography';");

        Assert.Equal(new[] { "geography", "x" }, set.Rows[0]);
        Assert.Equal(new[] { "nvarchar(128)", "nvarchar(128)" }, set.ColumnSqlTypes);
    }

    [SkippableFact]
    public async Task A_very_long_shape_is_sent_as_its_size()
    {
        await using var conn = await LocalSqlAsync();
        var set = await FetchAsync(conn, "SELECT geometry::STGeomFromText('LINESTRING(0 0' + REPLICATE(CAST(',1 1,2 2' AS varchar(max)), 4000) + ')', 0) AS Shape;");

        Assert.True(EngineCutIndicator.TryParse(set.Rows[0][0], out var kind, out var size), set.Rows[0][0]);
        Assert.Equal(EngineCutKind.Binary, kind);
        Assert.True(size > ResultSetReader.BlobIndicatorThreshold);
    }

    [SkippableFact]
    public async Task Another_column_of_such_a_row_is_edited_and_a_row_keyed_by_a_hierarchyid_is_found()
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE {Table} (Node hierarchyid NOT NULL PRIMARY KEY, G geography NULL, N nvarchar(20) NULL); " +
            $"INSERT {Table} VALUES ('/', NULL, N'root'), ('/1/2/', geography::Point(30, 31, 4326), N'a');");
        var set = await FetchAsync(conn, $"SELECT Node, G, N FROM {Table} ORDER BY Node;");

        for (var row = 0; row < 2; row++)
        {
            var result = await ApplyAsync(conn, new CrudEditDto
            {
                Op = CrudOp.Update, SetCells = new[] { Cell(set, 2, "edited") }, KeyCells = new[] { Cell(set, 0, set.Rows[row][0]) },
                OriginalCells = new[] { Cell(set, 2, set.Rows[row][2]) },
            }, "Node", "G", "N");
            Assert.Null(result.Error);
            Assert.Equal(new[] { set.Rows[row][0], set.Rows[row][1], "edited" }, result.Row);
            Assert.True((await ApplyAsync(conn, new CrudEditDto { Op = CrudOp.Delete, KeyCells = new[] { Cell(set, 0, set.Rows[row][0]) } })).Ok);
        }
    }

    /// <summary>The new row is read back as the grid needs it, by its hierarchyid key or, without a key, from OUTPUT INSERTED.</summary>
    [SkippableTheory]
    [InlineData("hierarchyid NOT NULL PRIMARY KEY")]
    [InlineData("hierarchyid NOT NULL")]
    public async Task A_new_row_with_such_values_is_stored_and_read_back(string node)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE {Table} (Node {node}, G geography NULL, N nvarchar(max) NULL); INSERT {Table} VALUES ('/', NULL, NULL);");
        var set = await FetchAsync(conn, $"SELECT Node, G, N FROM {Table};");
        var point = Convert.ToBase64String(Convert.FromHexString("E6100000010C0000000000003E400000000000003F40"));

        var result = await ApplyAsync(conn, new CrudEditDto { Op = CrudOp.Insert, SetCells = new[] { Cell(set, 0, "W0A="), Cell(set, 1, point), Cell(set, 2, "n") } }, "Node", "G", "N");

        Assert.Null(result.Error);
        Assert.Equal(new[] { "W0A=", point, "n" }, result.Row);
        Assert.Equal("/1/2/ POINT (31 30)", (await FetchAsync(conn, $"SELECT Node.ToString() + ' ' + G.ToString() FROM {Table} WHERE N = N'n';")).Rows[0][0]);
    }

    /// <summary>SQL Server stores any bytes in a hierarchyid column and fails only when somebody reads the value.</summary>
    [SkippableTheory]
    [InlineData("hierarchyid", CrudOp.Update)]
    [InlineData("hierarchyid", CrudOp.Insert)]
    [InlineData("geography", CrudOp.Update)]
    [InlineData("geometry", CrudOp.Insert)]
    public async Task Bytes_that_are_no_value_of_the_type_are_refused_in_words(string type, int op)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE {Table} (Id int NOT NULL PRIMARY KEY, V {type} NULL); INSERT {Table} VALUES (1, NULL);");
        var set = await FetchAsync(conn, $"SELECT Id, V FROM {Table};");

        var result = await ApplyAsync(conn, op == CrudOp.Update
            ? new CrudEditDto { Op = op, SetCells = new[] { Cell(set, 1, "AQID") }, KeyCells = new[] { Cell(set, 0, "1") }, OriginalCells = new[] { Cell(set, 1, null) } }
            : new CrudEditDto { Op = op, SetCells = new[] { Cell(set, 0, "2"), Cell(set, 1, "AQID") } });

        Assert.False(result.Ok);
        Assert.Equal("V", result.Column);
        Assert.StartsWith($"SQL Server reports an invalid {type} value: ", result.Error);
        Assert.DoesNotContain("Exception", result.Error);
        Assert.DoesNotContain("\n", result.Error);
        Assert.Equal(new[] { "1", null }, Assert.Single((await FetchAsync(conn, $"SELECT Id, V FROM {Table};")).Rows));
    }

    /// <summary>A CLR type of the database itself: only its bytes are known here, and SQL Server may store any. NULL needs none.</summary>
    [Theory]
    [InlineData("AQID", false)]
    [InlineData(null, true)]
    public void A_value_of_a_type_of_the_database_is_not_written_from_its_bytes(string? value, bool written)
    {
        var edit = new CrudEditDto
        {
            Op = CrudOp.Update,
            SetCells = new[] { new CrudCellDto { BaseColumnName = "P", TypeName = "Shop.dbo.Point", ProviderType = (int)SqlDbType.Udt, Value = value } },
            KeyCells = new[] { new CrudCellDto { BaseColumnName = "Id", ProviderType = (int)SqlDbType.Int, Value = "1" } },
        };
        using var conn = new SqlConnection("Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true");
        var request = new ApplyChangesRequest { BaseSchema = "dbo", BaseTable = "Items" };

        if (written)
        {
            using var cmd = CrudWriteGenerator.BuildCommand(request, edit, conn, null);
            Assert.Equal(DBNull.Value, cmd.Parameters["@p0"].Value);
            return;
        }
        var refused = Assert.Throws<CrudCellException>(() => CrudWriteGenerator.BuildCommand(request, edit, conn, null));
        Assert.Equal("P", refused.ColumnName);
        Assert.Equal(CrudTexts.TypeOfTheDatabase("Shop.dbo.Point"), refused.Message);
    }

    private static string Shown(ExecuteResultSet set, int row, int column) =>
        SqlValueDisplay.Format(set.Rows[row][column], SqlTypeName.Parse(set.ColumnSqlTypes[column]), set.ClrTypeHints[column], fullText: true).Text;

    /// <summary>A cell as <c>ResultSetGrid.BuildApplyRequest</c> sends it.</summary>
    private static CrudCellDto Cell(ExecuteResultSet set, int c, string? value) => new()
    {
        BaseColumnName = set.Provenance[c].BaseColumnName!, TypeName = set.ColumnSqlTypes[c], ProviderType = set.Provenance[c].ProviderType,
        Size = set.Provenance[c].ColumnSize, Precision = set.Provenance[c].Precision, Scale = set.Provenance[c].Scale, Value = value,
    };

    private static async Task<CrudEditResult> ApplyAsync(SqlConnection conn, CrudEditDto edit, params string[] returned) =>
        Assert.Single((await ApplyChangesHandler.ApplyOnConnectionAsync(conn,
            new ApplyChangesRequest { BaseCatalog = "tempdb", BaseTable = Table, Edits = new[] { edit }, ReturnColumns = returned }, CancellationToken.None)).Results);

    private static async Task<SqlConnection> LocalSqlAsync()
    {
        var conn = new SqlConnection("Server=localhost;Database=tempdb;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=3");
        try { await conn.OpenAsync(); }
        catch (SqlException)
        {
            await conn.DisposeAsync();
            Skip.If(true, "No local SQL Server on this machine.");
        }
        return conn;
    }

    private static async Task ExecuteAsync(SqlConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<ExecuteResultSet> FetchAsync(SqlConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(CommandBehavior.KeyInfo);
        return Assert.Single(await new ResultSetReader(null).ReadAllAsync(reader, 100, includeProvenance: true, CancellationToken.None));
    }
}
