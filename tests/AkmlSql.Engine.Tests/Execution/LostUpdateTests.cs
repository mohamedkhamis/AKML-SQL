using System.Data;
using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Execution;
using AkmlSql.Engine.PostgreSql;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AkmlSql.Engine.Tests.Execution;

/// <summary>
/// Live QA cycle 2 (H3, specs/048-web-user-management/live-playwright-qa-2026-12-02-cycle2.md): two people edited the same row
/// and the second Apply silently overwrote the first. An UPDATE now also matches the values the grid fetched for the columns it
/// sets, so a row changed in between touches no row and the edit fails with <see cref="CrudTexts.RowChanged"/>.
/// </summary>
public sealed class LostUpdateTests
{
    private static CrudCellDto Cell(string col, SqlDbType type, string? value) => new() { BaseColumnName = col, ProviderType = (int)type, Value = value };

    private static CrudEditDto Edit(string? fetchedQty, string newQty) => new()
    {
        Op = CrudOp.Update,
        SetCells = new[] { Cell("Qty", SqlDbType.Int, newQty) },
        KeyCells = new[] { Cell("Id", SqlDbType.Int, "2") },
        OriginalCells = new[] { Cell("Qty", SqlDbType.Int, fetchedQty) },
    };

    [Fact]
    public void An_update_also_matches_the_fetched_values_of_the_columns_it_sets()
    {
        using var conn = new SqlConnection("Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true");
        using var cmd = CrudWriteGenerator.BuildCommand(new ApplyChangesRequest { BaseSchema = "dbo", BaseTable = "Items" }, Edit("20", "202"), conn, null);

        Assert.Equal("UPDATE [dbo].[Items] SET [Qty] = @p0 WHERE [Id] = @k0 AND [Qty] = @o0; SELECT @@ROWCOUNT;", cmd.CommandText);
        Assert.Equal(20, cmd.Parameters["@o0"].Value);
    }

    [Fact]
    public void A_fetched_NULL_is_IS_NULL_and_uncomparable_types_are_left_out()
    {
        var edit = Edit(null, "1");
        edit.OriginalCells = new[] { Cell("Qty", SqlDbType.Int, null), Cell("Notes", SqlDbType.NText, "x"), Cell("Doc", SqlDbType.Xml, "<a/>") };
        using var conn = new SqlConnection("Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true");
        using var cmd = CrudWriteGenerator.BuildCommand(new ApplyChangesRequest { BaseSchema = "dbo", BaseTable = "Items" }, edit, conn, null);

        Assert.Equal("UPDATE [dbo].[Items] SET [Qty] = @p0 WHERE [Id] = @k0 AND [Qty] IS NULL; SELECT @@ROWCOUNT;", cmd.CommandText);
    }

    private const string SameText = " AND CONVERT(varbinary(max), CONVERT(nvarchar(max), [C])) = CONVERT(varbinary(max), CONVERT(nvarchar(max), @o0))";

    /// <summary>UI test 2026-12-29, GR-5: the parameter type is read off the CLR type and says NVarChar; the declared type decides.</summary>
    [Theory]
    [InlineData("xml", "")]
    [InlineData("sql_variant", "")]
    [InlineData("json", "")]
    [InlineData("vector", "")]
    [InlineData("geography", "")]
    [InlineData("Northwind.sys.geography", "")]
    [InlineData("text", SameText)]
    [InlineData("ntext", SameText)]
    [InlineData("nvarchar(50)", SameText)]
    [InlineData("varchar(max)", SameText)]
    [InlineData(null, SameText)]
    public void The_declared_type_decides_how_a_fetched_value_is_compared(string? declared, string expected)
    {
        var edit = Edit("20", "1");
        var cell = Cell("C", SqlDbType.NVarChar, "x");
        cell.TypeName = declared;
        edit.OriginalCells = new[] { cell };
        using var conn = new SqlConnection("Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true");
        using var cmd = CrudWriteGenerator.BuildCommand(new ApplyChangesRequest { BaseSchema = "dbo", BaseTable = "Items" }, edit, conn, null);

        Assert.Equal($"UPDATE [dbo].[Items] SET [Qty] = @p0 WHERE [Id] = @k0{expected}; SELECT @@ROWCOUNT;", cmd.CommandText);
    }

    [Fact]
    public void An_older_bundle_without_originals_is_keyed_only()
    {
        var edit = Edit("20", "202");
        edit.OriginalCells = null;
        using var conn = new SqlConnection("Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true");
        using var cmd = CrudWriteGenerator.BuildCommand(new ApplyChangesRequest { BaseSchema = "dbo", BaseTable = "Items" }, edit, conn, null);

        Assert.Equal("UPDATE [dbo].[Items] SET [Qty] = @p0 WHERE [Id] = @k0; SELECT @@ROWCOUNT;", cmd.CommandText);
    }

    [Fact]
    public void PostgreSQL_compares_with_IS_NOT_DISTINCT_FROM_and_json_by_its_text()
    {
        static CrudCellDto Pg(string col, string? value, string type) => new() { BaseColumnName = col, Value = value, TypeName = type };
        var edit = new CrudEditDto
        {
            Op = CrudOp.Update,
            SetCells = new[] { Pg("qty", "202", "integer") },
            KeyCells = new[] { Pg("id", "2", "integer") },
            OriginalCells = new[] { Pg("qty", "20", "integer"), Pg("doc", "{}", "json"), Pg("Old", null, "xml") },
        };

        var statement = PgCrudWriteGenerator.Build(new ApplyChangesRequest { BaseSchema = "public", BaseTable = "items" }, edit);

        Assert.Equal("UPDATE public.items SET qty = $1::integer WHERE id = $2::integer AND qty IS NOT DISTINCT FROM $3::integer"
            + " AND doc IS NOT NULL AND pg_catalog.format('%s', doc) = $4::text AND \"Old\" IS NULL", statement.Sql);
        Assert.Equal(new PgCrudParameter("{}", "text"), statement.Parameters[3]);
    }

    /// <summary>Code review of PR #262: a cell the result set carried only as its size was compared as if the indicator were the
    /// value, so every edit of a large cell failed as "changed" (or could not even be bound, for binary).</summary>
    [Fact]
    public void A_cell_fetched_only_as_its_size_compares_its_size_where_it_is_exact()
    {
        var edit = Edit("20", "1");
        edit.OriginalCells = new[]
        {
            Cell("Body", SqlDbType.NVarChar, "[text 70000 chars]"),
            Cell("Blob", SqlDbType.VarBinary, "[binary 90000 bytes]"),
            Cell("Ansi", SqlDbType.VarChar, "[text 80000 chars]"),     // bytes per character depend on the collation: measured as nvarchar
            Cell("Doc", SqlDbType.Xml, "[text 99999 chars]"),
        };
        using var conn = new SqlConnection("Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true");
        using var cmd = CrudWriteGenerator.BuildCommand(new ApplyChangesRequest { BaseSchema = "dbo", BaseTable = "Items" }, edit, conn, null);

        Assert.Equal("UPDATE [dbo].[Items] SET [Qty] = @p0 WHERE [Id] = @k0 AND DATALENGTH([Body]) = 140000 AND DATALENGTH([Blob]) = 90000 " +
            "AND DATALENGTH(CONVERT(nvarchar(max), [Ansi])) = 160000; SELECT @@ROWCOUNT;", cmd.CommandText);
        Assert.DoesNotContain(cmd.Parameters.Cast<SqlParameter>(), p => p.ParameterName.StartsWith("@o", StringComparison.Ordinal));
    }

    [Fact]
    public void An_update_reads_its_row_back_by_the_new_key()
    {
        var edit = new CrudEditDto
        {
            Op = CrudOp.Update,
            SetCells = new[] { Cell("Id", SqlDbType.Int, "7"), Cell("Qty", SqlDbType.Int, "1") },
            KeyCells = new[] { Cell("Id", SqlDbType.Int, "2"), Cell("Region", SqlDbType.NVarChar, null) },
        };
        var request = new ApplyChangesRequest { BaseSchema = "dbo", BaseTable = "Items", ReturnColumns = new[] { "Id", "Qty", "Note" } };
        using var conn = new SqlConnection("Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true");

        using var readBack = CrudWriteGenerator.BuildUpdateReadBack(request, edit, conn, null)!;

        Assert.Equal("SELECT [Id], [Qty], [Note] FROM [dbo].[Items] WHERE [Id] = @k0 AND [Region] IS NULL;", readBack.CommandText);
        Assert.Equal(7, readBack.Parameters["@k0"].Value);
        Assert.Null(CrudWriteGenerator.BuildUpdateReadBack(new ApplyChangesRequest { BaseTable = "Items" }, edit, conn, null));
    }

    /// <summary>Live: a large cell is edited (its original is the size indicator), a trigger changes the value it was given, and
    /// the next edit compares with the value read back. Skipped without a local SQL Server.</summary>
    [Fact]
    public async Task A_large_cell_and_a_trigger_changed_value_can_be_edited_again()
    {
        const string server = "Server=localhost;Database=tempdb;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=3";
        await using var conn = new SqlConnection(server);
        try { await conn.OpenAsync(); }
        catch (SqlException) { return; }   // no local SQL Server on this machine

        var table = "akml_readback_" + Guid.NewGuid().ToString("N")[..8];
        await using (var setup = conn.CreateCommand())
        {
            setup.CommandText = $"CREATE TABLE dbo.{table} (Id int PRIMARY KEY, Body nvarchar(max) NOT NULL, Qty int NOT NULL); " +
                $"INSERT dbo.{table} VALUES (2, REPLICATE(CONVERT(nvarchar(max), N'x'), 70000), 20);";
            await setup.ExecuteNonQueryAsync();
            setup.CommandText = $"CREATE TRIGGER dbo.{table}_t ON dbo.{table} AFTER UPDATE AS IF UPDATE(Qty) UPDATE t SET Qty = i.Qty * 10 " +
                $"FROM dbo.{table} t JOIN inserted i ON i.Id = t.Id WHERE i.Qty < 100;";
            await setup.ExecuteNonQueryAsync();
        }
        try
        {
            var request = new ApplyChangesRequest { BaseSchema = "dbo", BaseTable = table, ReturnColumns = new[] { "Id", "Body", "Qty" } };
            var large = new CrudEditDto
            {
                Op = CrudOp.Update,
                SetCells = new[] { Cell("Body", SqlDbType.NVarChar, "short now") },
                KeyCells = new[] { Cell("Id", SqlDbType.Int, "2") },
                OriginalCells = new[] { Cell("Body", SqlDbType.NVarChar, "[text 70000 chars]") },
            };
            await using (var cmd = CrudWriteGenerator.BuildCommand(request, large, conn, null))
                Assert.Equal(1, Convert.ToInt32(await cmd.ExecuteScalarAsync()));

            await using (var cmd = CrudWriteGenerator.BuildCommand(request, Edit("20", "5"), conn, null))
                Assert.Equal(1, Convert.ToInt32(await cmd.ExecuteScalarAsync()));
            string? stored;
            await using (var readBack = CrudWriteGenerator.BuildUpdateReadBack(request, Edit("20", "5"), conn, null)!)
            await using (var reader = await readBack.ExecuteReaderAsync())
            {
                Assert.True(await reader.ReadAsync());
                stored = ResultSetReader.EncodeCellAsFetched(reader, 2);
            }
            Assert.Equal("50", stored);   // the trigger's value, not the 5 that was sent

            await using (var again = CrudWriteGenerator.BuildCommand(request, Edit(stored, "60"), conn, null))
                Assert.Equal(1, Convert.ToInt32(await again.ExecuteScalarAsync()));
        }
        finally
        {
            await using var drop = conn.CreateCommand();
            drop.CommandText = $"DROP TABLE dbo.{table}";
            await drop.ExecuteNonQueryAsync();
        }
    }

    /// <summary>
    /// UI test 2026-12-29, GR-3, GR-5 and GR-11: what the grid sends back is what the result set said — the parameter type the
    /// reader took from the CLR type and the declared type beside it. Every column type is read, edited and edited again that
    /// way: an unchanged row takes the edit, and a value another user changed in between is still noticed.
    /// </summary>
    [SkippableTheory]
    [InlineData("datetime", "'2026-03-04T10:01:36.003'", "'2026-03-04T10:01:36.007'", "2026-07-01T00:00:00.0000000")]
    [InlineData("datetime", "'2026-03-04T10:01:36.827'", "'2026-03-04T10:01:36.823'", null)]
    [InlineData("datetime", "'2026-03-04T10:01:36.820'", "'2026-03-04'", "2026-07-01T00:00:00.0000000")]
    [InlineData("smalldatetime", "'2026-03-04T10:01:00'", "'2026-03-04T10:02:00'", "2026-07-01T00:00:00.0000000")]
    [InlineData("date", "'2026-03-04'", "'2026-03-05'", "2026-07-01T00:00:00.0000000")]
    [InlineData("datetime2(7)", "'2026-03-04T10:01:36.1234567'", "'2026-03-04T10:01:36.1234568'", "2026-07-01T00:00:00.0000000")]
    [InlineData("datetime2(3)", "'2026-03-04T10:01:36.827'", "'2026-03-04T10:01:36.828'", "2026-07-01T00:00:00.0000000")]
    [InlineData("datetimeoffset(7)", "'2026-03-04T10:01:36.1234567+02:00'", "'2026-03-04T10:01:36+02:00'", null)]
    [InlineData("time(7)", "'10:01:36.1234567'", "'10:01:36'", "11:00:00")]
    [InlineData("money", "1234.5678", "1234.5679", "1.5")]
    [InlineData("smallmoney", "12.3456", "12.3457", "1.5")]
    [InlineData("float", "1.0E/3", "0.3333", "1.5")]
    [InlineData("real", "0.1", "0.2", "1.5")]
    [InlineData("decimal(38,18)", "1.123456789012345678", "1.123456789012345679", "1.5")]
    [InlineData("numeric(10,2)", "1.50", "1.51", "2.5")]
    [InlineData("bit", "1", "0", "0")]
    [InlineData("uniqueidentifier", "'6F9619FF-8B86-D011-B42D-00C04FC964FF'", "'6F9619FF-8B86-D011-B42D-00C04FC964FE'", null)]
    [InlineData("char(10)", "'abc'", "'abd'", "x")]
    [InlineData("nchar(10)", "N'abc'", "N'abd'", "x")]
    [InlineData("varchar(50) COLLATE Arabic_CI_AS", "N'\u0633\u0644\u0627\u0645'", "N'\u0633\u0644\u0645'", "x")]
    [InlineData("nvarchar(50)", "N'\u0633\u0644\u0627\u0645'", "N'\u0633\u0644\u0645'", "x")]
    [InlineData("nvarchar(50)", "N'Smith'", "N'SMITH'", "x")]                  // = would call these the same value
    [InlineData("nvarchar(50)", "N'Smith'", "N'Smith  '", "x")]
    [InlineData("varchar(50) COLLATE Latin1_General_CI_AI", "'resume'", "N'r\u00E9sum\u00E9'", null)]
    [InlineData("char(10)", "'abc'", "'ABC'", "x")]
    [InlineData("text", "'old text'", "'Old Text'", "new text")]
    [InlineData("nvarchar(50)", "N''", "N' '", "x")]
    [InlineData("nchar(10)", "N''", "N'x'", "y")]
    [InlineData("char(5)", "''", "'x'", null)]
    [InlineData("varchar(20)", "'abc  '", "'abc'", "x")]
    [InlineData("nvarchar(50)", "N'a' + NCHAR(13) + NCHAR(10) + N'b' + NCHAR(9)", "N'a' + NCHAR(10) + N'b' + NCHAR(9)", "x")]
    [InlineData("nvarchar(50)", "N'\U0001F600 a'", "N'\U0001F601 a'", "x")]
    [InlineData("varchar(max) COLLATE Latin1_General_100_CI_AS_SC_UTF8", "N'\u0633\u0644\u0627\u0645'", "N'\u0633\u0644\u0645'", "x")]
    [InlineData("nvarchar(max)", "REPLICATE(CAST(N'a' AS nvarchar(max)), 9000)", "REPLICATE(CAST(N'A' AS nvarchar(max)), 9000)", "x")]
    [InlineData("varbinary(20)", "0x0102", "0x0103", "AQID")]
    [InlineData("binary(4)", "0x01020304", "0x01020305", "AQIDBA==")]
    [InlineData("text", "'old text'", "'their text'", "new text")]
    [InlineData("text", "'old text'", "'their text'", null)]
    [InlineData("ntext", "N'\u0633\u0644\u0627\u0645'", "N'their text'", "new text")]
    [InlineData("image", "0x0A0B", "0x0A0C", "AQID")]
    [InlineData("xml", "'<a/>'", "'<b/>'", "<c/>")]
    [InlineData("xml", "'<a/>'", "'<A/>'", null)]
    [InlineData("xml", "CONVERT(xml, '<a>  <b/>' + CHAR(10) + ' </a>', 1)", "'<a><b/></a>'", "<c/>")]
    [InlineData("xml", "'<a t=\"&quot;&#13;&#9;\">&#13;x &lt;&amp;&gt; <![CDATA[<z>]]></a>'", "'<a/>'", "<c/>")]
    [InlineData("xml", "N'<?xml version=\"1.0\"?><!-- c --><?p i?><n:a xmlns:n=\"u\" xmlns=\"v\"><b/></n:a>'", "'<a/>'", "<c/>")]
    [InlineData("xml", "N'\u0633\u0644\u0627\u0645 <a/>\u0645<b/>'", "N'\u0633\u0644\u0645 <a/>\u0645<b/>'", "<c/>")]
    [InlineData("xml", "''", "'<a/>'", "<c/>")]
    [InlineData("sql_variant", "CAST(5 AS int)", "CAST(6 AS int)", "7")]
    [InlineData("hierarchyid", "'/1/2/'", "'/1/3/'", "WsA=")]
    [InlineData("hierarchyid", "'/'", "'/1/'", null)]
    [InlineData("geography", "geography::Point(30, 31, 4326)", "geography::Point(30, 32, 4326)", "5hAAAAEMAAAAAAAAPkAAAAAAAAA/QA==")]
    [InlineData("geometry", "geometry::Point(30, 31, 0)", "geometry::Point(30, 32, 0)", "AAAAAAEMAAAAAAAAPkAAAAAAAAA/QA==")]
    [InlineData("geography", "geography::STGeomFromText('LINESTRING(0 0' + REPLICATE(CAST(',1 1,2 2' AS varchar(max)), 4000) + ')', 4326)", "geography::Point(30, 32, 4326)", "5hAAAAEMAAAAAAAAPkAAAAAAAAA/QA==")]
    [InlineData("sql_variant", "CAST('2026-03-04T10:01:36.827' AS datetime)", "CAST('2026-03-04T10:01:36.823' AS datetime)", "2026-03-05")]
    [InlineData("varchar(max)", "REPLICATE(CAST('a' AS varchar(max)), 70000)", "REPLICATE(CAST('a' AS varchar(max)), 70001)", "short now")]
    [InlineData("varchar(max)", "REPLICATE(CAST('a' AS varchar(max)), 70000)", "REPLICATE(CAST('a' AS varchar(max)), 70001)", null)]
    [InlineData("varchar(max) COLLATE Latin1_General_100_CI_AS_SC_UTF8", "REPLICATE(CAST(N'\u0633' AS nvarchar(max)), 70000)", "'short'", "x")]
    [InlineData("nvarchar(max)", "REPLICATE(CAST(N'a' AS nvarchar(max)), 70000)", "N'short'", "x")]
    [InlineData("varbinary(max)", "CAST(REPLICATE(CAST('a' AS varchar(max)), 70000) AS varbinary(max))", "0x01", "AQID")]
    [InlineData("text", "REPLICATE(CAST('a' AS varchar(max)), 70000)", "'short'", "x")]
    [InlineData("ntext", "REPLICATE(CAST(N'a' AS nvarchar(max)), 70000)", "N'short'", "x")]
    [InlineData("image", "CAST(REPLICATE(CAST('a' AS varchar(max)), 70000) AS varbinary(max))", "0x01", "AQID")]
    [InlineData("xml", "'<a>' + REPLICATE(CAST('a' AS varchar(max)), 70000) + '</a>'", "'<b/>'", "<c/>")]
    [InlineData("varchar(50)", "'[text 5 chars]'", "'[text 6 chars]'", "x")]
    [InlineData("nvarchar(50)", "'[binary 5 bytes]'", "'their text'", "x")]
    [InlineData("nvarchar(50)", "'[text 70000 chars]'", "'their text'", "[text 70000 chars]!")]   // too short a column for such a value: a stored text
    [InlineData("sql_variant", "'[text 70000 chars]'", "'their text'", "x")]
    public async Task A_cell_of_every_type_can_be_edited_as_it_was_fetched(string type, string stored, string theirs, string? edited)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V {type} NULL); " +
            $"INSERT #akml_uitest_en_types VALUES (1, {stored}), (2, {stored}), (3, NULL);");
        var set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types ORDER BY Id;");

        Assert.Equal(1, await ApplyAsync(conn, GridEdit(set, row: 0, column: 1, edited)));

        await ExecuteAsync(conn, $"UPDATE #akml_uitest_en_types SET V = {theirs} WHERE Id = 2; UPDATE #akml_uitest_en_types SET V = {theirs} WHERE Id = 3;");
        Assert.Equal(0, await ApplyAsync(conn, GridEdit(set, row: 1, column: 1, edited)));
        // A cell fetched as NULL compares whatever its type.
        Assert.Equal(0, await ApplyAsync(conn, GridEdit(set, row: 2, column: 1, edited)));
    }

    /// <summary>UI test 2026-12-29, FS-6: a number changed in a sql_variant cell was stored as nvarchar, and nobody was told. The cell
    /// keeps the type of its value: base type, precision, scale, length and collation, where the new value fits them.</summary>
    [SkippableTheory]
    [InlineData("CAST(5 AS int)", "6", "6")]
    [InlineData("CAST(5 AS int)", " -7 ", "-7")]
    [InlineData("CAST(5 AS tinyint)", "255", "255")]
    [InlineData("CAST(5 AS smallint)", "300", "300")]
    [InlineData("CAST(5 AS bigint)", "9223372036854775807", "9223372036854775807")]
    [InlineData("CAST(0 AS bit)", "true", "1")]
    [InlineData("CAST(12.5 AS decimal(7,3))", "1234.5", "1234.500")]
    [InlineData("12.5", "99.1", "99.1")]                                       // a literal is a numeric(3,1)
    [InlineData("CAST(12.5 AS money)", "922337203685477.5807", "922337203685477.5807")]
    [InlineData("CAST(12.5 AS smallmoney)", "3.25", "3.2500")]
    [InlineData("CAST(1.5 AS float)", "1.5E+300", "1.5E+300")]
    [InlineData("CAST(1.5 AS real)", "2.25", "2.25")]
    [InlineData("CAST('2026-03-04' AS date)", "2026-03-05", "2026-03-05T00:00:00.0000000")]
    [InlineData("CAST('2026-03-04T10:01:36.827' AS datetime)", "2026-03-05T10:01:36.8270000", "2026-03-05T10:01:36.8270000")]
    [InlineData("CAST('2026-03-04T10:01:00' AS smalldatetime)", "2026-03-05 10:02", "2026-03-05T10:02:00.0000000")]
    [InlineData("CAST('2026-03-04T10:01:36.827' AS datetime2(3))", "0001-01-01", "0001-01-01T00:00:00.0000000")]
    [InlineData("CAST('2026-03-04 10:01:36 +02:00' AS datetimeoffset(0))", "2026-03-05 10:01:36 +03:00", "2026-03-05T10:01:36.0000000+03:00")]
    [InlineData("CAST('10:01:36.8' AS time(1))", "11:01:36.9", "11:01:36.9000000")]
    [InlineData("CAST('0E984725-C51C-4BF4-9960-E1C80E27ABA0' AS uniqueidentifier)", "1e984725-c51c-4bf4-9960-e1c80e27aba0", "1e984725-c51c-4bf4-9960-e1c80e27aba0")]
    [InlineData("CAST(0x0A0B AS varbinary(4))", "0x0A0B0C", "CgsM")]
    [InlineData("CAST('abc' AS varchar(9))", "6", "6")]
    [InlineData("CAST('abc' AS varchar(9))", "", "")]
    [InlineData("CAST('abc' AS char(5))", "abcd", "abcd ")]
    [InlineData("CAST(N'abc' AS nchar(5))", "\u0633\u0644\u0627\u0645", "\u0633\u0644\u0627\u0645 ")]
    [InlineData("CAST(N'\u0633\u0644\u0627\u0645' COLLATE Arabic_CI_AS AS varchar(9))", "\u0633\u0644\u0645", "\u0633\u0644\u0645")]
    [InlineData("CAST(N'\u0633\u0644\u0627\u0645' AS nvarchar(9))", "\u0633\u0644\u0645", "\u0633\u0644\u0645")]
    [InlineData("CAST(N'abc' COLLATE Latin1_General_CI_AS AS varchar(9))", "caf\u00e9 \u20ac ", "caf\u00e9 \u20ac ")]
    [InlineData("CAST(N'abc' COLLATE Arabic_CI_AS AS varchar(9))", "\u0633\u0644\u0627\u0645", "\u0633\u0644\u0627\u0645")]
    public async Task A_sql_variant_cell_keeps_the_type_of_its_value(string stored, string typed, string expected)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V sql_variant NULL); INSERT #akml_uitest_en_types VALUES (1, {stored});");
        var before = await HeldTypeAsync(conn);
        var set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;");

        Assert.Equal(1, await ApplyAsync(conn, GridEdit(set, row: 0, column: 1, typed)));

        Assert.Equal(before, await HeldTypeAsync(conn));
        Assert.Equal(expected, (await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;")).Rows[0][1]);
    }

    /// <summary>FS-6: length, precision and scale belong to the value of a sql_variant. The literal 1.5 is a numeric(2,1): 1.55 would be
    /// stored as 1.6 and 12.5 refused, and 'abc' could not become 'abcd'.</summary>
    [SkippableTheory]
    [InlineData("1.5", "1.55", "1.55", "numeric 3 2")]
    [InlineData("1.5", "12.5", "12.5", "numeric 3 1")]
    [InlineData("1.5", "7.00", "7.0", "numeric 2 1")]                         // no more places than it needs
    [InlineData("CAST(12.5 AS decimal(7,3))", "-123456.7", "-123456.700", "decimal 9 3")]
    [InlineData("CAST(5 AS numeric(38,0))", "1.5", "1.5", "numeric 38 1")]    // 39 digits would be too many
    [InlineData("CAST(0.5 AS numeric(38,38))", "79228162514264337593543950335", "79228162514264337593543950335", "numeric 38 0")]
    [InlineData("'abc'", "abcd", "abcd", "varchar 0 0 4 ")]
    [InlineData("N'abc'", "abcd", "abcd", "nvarchar 0 0 8 ")]
    [InlineData("N''", "\u0633\u0644\u0627\u0645", "\u0633\u0644\u0627\u0645", "nvarchar 0 0 8 ")]
    [InlineData("CAST('abc' AS char(3))", "abcd", "abcd", "char 0 0 4 ")]
    [InlineData("0x0A0B", "0x0A0B0C", "CgsM", "varbinary 0 0 3")]
    public async Task A_longer_value_of_the_same_type_gets_the_room_it_needs(string stored, string typed, string expected, string type)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V sql_variant NULL); INSERT #akml_uitest_en_types VALUES (1, {stored});");
        var set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;");

        Assert.Equal(1, await ApplyAsync(conn, GridEdit(set, row: 0, column: 1, typed)));

        Assert.StartsWith(type, await HeldTypeAsync(conn));
        Assert.Equal(expected, (await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;")).Rows[0][1]);
    }

    /// <summary>FS-6: more than a sql_variant holds at all is refused with its column.</summary>
    [SkippableFact]
    public async Task A_text_longer_than_a_sql_variant_is_refused()
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, "CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V sql_variant NULL); INSERT #akml_uitest_en_types VALUES (1, N'abc');");
        var set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;");

        async Task<CrudEditResult> EditAsync(string typed) => (await ApplyChangesHandler.ApplyOnConnectionAsync(conn, new ApplyChangesRequest
        {
            BaseTable = "#akml_uitest_en_types", Edits = new[] { GridEdit(set, row: 0, column: 1, typed) },
        }, CancellationToken.None)).Results[0];

        var refused = await EditAsync(new string('x', 4001));
        Assert.Equal((VariantTypes.TooLong, "V"), (refused.Error, refused.Column));
        Assert.Null((await EditAsync(new string('x', 4000))).Error);
    }

    /// <summary>FS-6: a text the held type cannot take is refused with its column, and nothing of the Apply is saved.</summary>
    [SkippableTheory]
    [InlineData("CAST(5 AS int)", "six", "Not a valid int value (a whole number)", "int")]
    [InlineData("CAST(5 AS int)", "6.5", "Not a valid int value (a whole number)", "int")]
    [InlineData("CAST(5 AS int)", "", "Not a valid int value (a whole number)", "int")]
    [InlineData("CAST(5 AS int)", "[text 5 chars]", "Not a valid int value", "int")]
    [InlineData("CAST(5 AS tinyint)", "256", "Out of range for tinyint (0 to 255)", "tinyint")]
    [InlineData("CAST(12.5 AS smallmoney)", "300000", "Too large for smallmoney", "smallmoney")]
    [InlineData("CAST(1.5 AS real)", "1e300", "Too large for real", "real")]
    [InlineData("CAST('2026-03-04' AS datetime)", "7", "Not a valid datetime value (yyyy-MM-dd HH:mm:ss)", "datetime")]
    [InlineData("CAST('2026-03-04' AS datetime)", "0001-01-01", "Out of range for datetime", "datetime")]
    [InlineData("CAST(0x0A0B AS varbinary(2))", "", "Not a valid binary value (0x and hex digits)", "varbinary(2)")]
    [InlineData("12.5", "1e40", "Not a valid decimal value (a number such as 12.50)", "numeric(3,1)")]
    [InlineData("CAST(N'abc' COLLATE Latin1_General_CI_AS AS varchar(30))", "\u0633\u0644\u0627\u0645", "Contains characters that this varchar(30) cannot store", "varchar(30)")]
    [InlineData("CAST(N'abc' COLLATE Latin1_General_CI_AS AS varchar(30))", "\u0101", "Contains characters that this varchar(30) cannot store", "varchar(30)")]
    [InlineData("CAST(N'abc' COLLATE Latin1_General_CI_AS AS char(30))", "ok \U0001F600", "Contains characters that this char(30) cannot store", "char(30)")]
    public async Task A_sql_variant_cell_refuses_a_text_its_type_cannot_take(string stored, string typed, string reason, string type)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, "CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V sql_variant NULL); " +
            $"INSERT #akml_uitest_en_types VALUES (1, CAST(1 AS int)); INSERT #akml_uitest_en_types VALUES (2, {stored});");
        var set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types ORDER BY Id;");

        var result = await ApplyChangesHandler.ApplyOnConnectionAsync(conn, new ApplyChangesRequest
        {
            BaseTable = "#akml_uitest_en_types", Edits = new[] { GridEdit(set, row: 0, column: 1, "2"), GridEdit(set, row: 1, column: 1, typed) },
        }, CancellationToken.None);

        Assert.Equal(ExecuteStatus.Error, result.Status);
        Assert.Equal(VariantTypes.Refused(reason, type), result.Results[1].Error);
        Assert.Equal("V", result.Results[1].Column);
        Assert.Equal(set.Rows, (await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types ORDER BY Id;")).Rows);
    }

    /// <summary>FS-6: a UTF-8 varchar holds every character. Read at the server: SqlClient takes the bytes of such a variant for Latin ones.</summary>
    [SkippableFact]
    public async Task A_sql_variant_cell_that_holds_a_UTF8_varchar_takes_every_character()
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, "CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V sql_variant NULL); " +
            "INSERT #akml_uitest_en_types VALUES (1, CAST(N'abc' COLLATE Latin1_General_100_CI_AS_SC_UTF8 AS varchar(9)));");
        var before = await HeldTypeAsync(conn);

        Assert.Equal(1, await ApplyAsync(conn, GridEdit(await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;"), row: 0, column: 1, "\u0633\u0644\u0627\u0645")));

        Assert.Equal(before, await HeldTypeAsync(conn));
        Assert.Equal("\u0633\u0644\u0627\u0645", (await FetchAsync(conn, "SELECT Id, CONVERT(nvarchar(9), V) FROM #akml_uitest_en_types;")).Rows[0][1]);
    }

    /// <summary>FS-6: without a stored value there is no type to keep: the text is written as text, as before.</summary>
    [SkippableFact]
    public async Task A_NULL_sql_variant_and_a_new_row_are_written_as_text()
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, "CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V sql_variant NULL); INSERT #akml_uitest_en_types VALUES (1, NULL);");
        var set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;");

        Assert.Equal(1, await ApplyAsync(conn, GridEdit(set, row: 0, column: 1, "6")));
        Assert.StartsWith("nvarchar 0 0 2 ", await HeldTypeAsync(conn));
        // The first text's length is no limit for the next one.
        set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;");
        Assert.Equal(1, await ApplyAsync(conn, GridEdit(set, row: 0, column: 1, "10")));

        var added = GridEdit(set, row: 0, column: 1, "7");
        added.Op = CrudOp.Insert;
        added.SetCells = new[] { Cell("Id", SqlDbType.Int, "2"), added.SetCells[0] };
        added.KeyCells = Array.Empty<CrudCellDto>();
        added.OriginalCells = null;
        Assert.Equal(1, await ApplyAsync(conn, added));
        await ExecuteAsync(conn, "DELETE #akml_uitest_en_types WHERE Id = 1;");
        Assert.StartsWith("nvarchar", await HeldTypeAsync(conn));
    }

    /// <summary>What the sql_variant of the only row holds: "numeric 3 1 5 " (base type, precision, scale, length, collation).</summary>
    private static async Task<string> HeldTypeAsync(SqlConnection conn)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT CONCAT_WS(' ', " + string.Join(", ", new[] { "BaseType", "Precision", "Scale", "MaxLength", "Collation" }
            .Select(p => $"CONVERT(nvarchar(128), SQL_VARIANT_PROPERTY(V, '{p}'))")) + ") FROM #akml_uitest_en_types;";
        return (string)(await cmd.ExecuteScalarAsync())!;
    }

    /// <summary>LEFT(…) can cut a surrogate pair in half. The wire carries U+FFFD for the half, so its bytes are never those of the
    /// row: such a value is compared with the column's collation, and the row stays editable.</summary>
    [SkippableTheory]
    [InlineData("nvarchar(20) COLLATE SQL_Latin1_General_CP1_CI_AS")]
    [InlineData("ntext COLLATE SQL_Latin1_General_CP1_CI_AS")]
    public async Task A_text_with_half_a_character_can_be_edited(string type)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V {type} NULL); " +
            "INSERT #akml_uitest_en_types VALUES (1, N'a' + NCHAR(0xD83D)), (2, N'a' + NCHAR(0xD83D));");
        var set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types ORDER BY Id;");
        foreach (var row in set.Rows) row[1] = "a\uFFFD";

        Assert.Equal(1, await ApplyAsync(conn, GridEdit(set, row: 0, column: 1, "x")));
        await ExecuteAsync(conn, "UPDATE #akml_uitest_en_types SET V = N'theirs' WHERE Id = 2;");
        Assert.Equal(0, await ApplyAsync(conn, GridEdit(set, row: 1, column: 1, "x")));
    }

    /// <summary>UI test 2026-12-29, GR-3 (xgrid+1): a datetime key ending in 3 or 7 ms found no row, for an edit and for a delete.</summary>
    [SkippableFact]
    public async Task A_row_whose_key_is_a_datetime_can_be_edited_read_back_and_deleted()
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, "CREATE TABLE #akml_uitest_en_types (At datetime NOT NULL PRIMARY KEY, V nvarchar(30) NULL); " +
            "INSERT #akml_uitest_en_types VALUES ('2026-03-04T10:01:36.820', N'a'), ('2026-03-04T10:01:36.823', N'b'), ('2026-03-04T10:01:36.827', N'c');");
        var set = await FetchAsync(conn, "SELECT At, V FROM #akml_uitest_en_types ORDER BY At;");

        for (var row = 0; row < 3; row++)
        {
            var edit = GridEdit(set, row, column: 1, "edited");
            Assert.Equal(1, await ApplyAsync(conn, edit));
            var request = new ApplyChangesRequest { BaseTable = "#akml_uitest_en_types", ReturnColumns = new[] { "V" } };
            await using (var readBack = CrudWriteGenerator.BuildUpdateReadBack(request, edit, conn, null)!)
                Assert.Equal("edited", await readBack.ExecuteScalarAsync());
            Assert.Equal(1, await ApplyAsync(conn, new CrudEditDto { Op = CrudOp.Delete, KeyCells = edit.KeyCells }));
        }
    }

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

    /// <summary>The cells as <c>ResultSetGrid.BuildApplyRequest</c> sends them: the column's metadata with the fetched or the new value.</summary>
    private static CrudEditDto GridEdit(ExecuteResultSet set, int row, int column, string? value)
    {
        CrudCellDto Of(int c, string? v) => new()
        {
            BaseColumnName = set.Provenance[c].BaseColumnName!, TypeName = set.ColumnSqlTypes[c], ProviderType = set.Provenance[c].ProviderType,
            Size = set.Provenance[c].ColumnSize, Precision = set.Provenance[c].Precision, Scale = set.Provenance[c].Scale, Value = v,
        };
        return new CrudEditDto
        {
            Op = CrudOp.Update,
            SetCells = new[] { Of(column, value) },
            KeyCells = new[] { Of(0, set.Rows[row][0]) },
            OriginalCells = new[] { Of(column, set.Rows[row][column]) },
        };
    }

    private static async Task<int> ApplyAsync(SqlConnection conn, CrudEditDto edit)
    {
        var result = await ApplyChangesHandler.ApplyOnConnectionAsync(conn,
            new ApplyChangesRequest { BaseTable = "#akml_uitest_en_types", Edits = new[] { edit } }, CancellationToken.None);
        if (result.Status == ExecuteStatus.Ok) return Assert.Single(result.Results).RowsAffected;
        Assert.Equal(CrudTexts.RowChanged, Assert.Single(result.Results).Error);
        return 0;
    }

    /// <summary>UI test 2026-12-29, RT-25: Arabic text typed into a Latin varchar column was saved as "????", with "Applied 1 change.".</summary>
    [SkippableTheory]
    [InlineData("varchar(30)", "\u0633\u0644\u0627\u0645", "varchar(30)")]
    [InlineData("varchar(max)", "\u0633\u0644\u0627\u0645", "varchar(max)")]
    [InlineData("char(8)", "a\u0101", "char(8)")]                               // SQL Server would write "aa"
    [InlineData("text", "ok \U0001F600", "text")]
    public async Task A_varchar_column_refuses_letters_it_cannot_store(string type, string typed, string named)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, N int NULL, V {type} COLLATE Latin1_General_CI_AS NULL); " +
            "INSERT #akml_uitest_en_types VALUES (1, 1, 'abc'), (2, 2, 'abc');");
        var set = await FetchAsync(conn, "SELECT Id, N, V FROM #akml_uitest_en_types ORDER BY Id;");
        var added = GridEdit(set, row: 0, column: 2, typed);
        (added.Op, added.KeyCells, added.OriginalCells) = (CrudOp.Insert, Array.Empty<CrudCellDto>(), null);
        added.SetCells = new[] { GridEdit(set, row: 0, column: 0, "3").SetCells[0], added.SetCells[0] };

        foreach (var lost in new[] { GridEdit(set, row: 1, column: 2, typed), added })
        {
            var result = await ApplyChangesHandler.ApplyOnConnectionAsync(conn, new ApplyChangesRequest
            {
                BaseTable = "#akml_uitest_en_types", Edits = new[] { GridEdit(set, row: 0, column: 1, "7"), lost },
            }, CancellationToken.None);

            Assert.Equal((ExecuteStatus.Error, VarcharLetters.Refused(named), "V"), (result.Status, result.Results[1].Error, result.Results[1].Column));
            Assert.Equal(set.Rows, (await FetchAsync(conn, "SELECT Id, N, V FROM #akml_uitest_en_types ORDER BY Id;")).Rows);
        }
    }

    /// <summary>RT-25: the collation of the column decides, not the one of the database; letters it has are saved.</summary>
    [SkippableTheory]
    [InlineData("Latin1_General_CI_AS", "caf\u00E9 \u201Cok\u201D \u20AC5")]
    [InlineData("Arabic_CI_AS", "\u0633\u0644\u0627\u0645")]
    [InlineData("Latin1_General_100_CI_AS_SC_UTF8", "\u0633\u0644\u0627\u0645 \U0001F600")]
    public async Task A_varchar_column_takes_the_letters_of_its_collation(string collation, string typed)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V varchar(30) COLLATE {collation} NULL); INSERT #akml_uitest_en_types VALUES (1, 'abc');");

        Assert.Equal(1, await ApplyAsync(conn, GridEdit(await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;"), row: 0, column: 1, typed)));

        var set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;");
        Assert.Equal(typed, set.Rows[0][1]);
        Assert.Equal(1, await ApplyAsync(conn, GridEdit(set, row: 0, column: 1, typed + "!")));   // and the next edit finds the value it replaces
    }

    /// <summary>
    /// UI test 2026-12-29, GR-11 and GR-4: the cell of a very long value holds its size, "[text 70000 chars]". Text typed around that
    /// was saved over the value, and the value was lost. A whole new value and NULL are saved.
    /// </summary>
    [SkippableTheory]
    [InlineData("varchar(max)", "[text 70000 chars]!", false)]
    [InlineData("varchar(max)", "!!  [text 70000 chars]", false)]
    [InlineData("nvarchar(max)", "[text 70000 chars", false)]
    [InlineData("nvarchar(max)", "[text 70 and more", false)]
    [InlineData("text", "a note before 70000 chars]", false)]
    [InlineData("xml", "[text 70007 chars]<a/>", false)]
    [InlineData("varbinary(max)", "[binary 70000 bytes]!", false)]
    [InlineData("varchar(max)", "a new value [text of 70 chars]", true)]
    [InlineData("varchar(max)", "", true)]
    [InlineData("varchar(max)", null, true)]
    public async Task The_size_of_a_long_value_is_never_saved_over_the_value(string type, string? typed, bool saved)
    {
        await using var conn = await LocalSqlAsync();
        await ExecuteAsync(conn, $"CREATE TABLE #akml_uitest_en_types (Id int NOT NULL PRIMARY KEY, V {type} NULL); INSERT #akml_uitest_en_types " +
            (type == "xml" ? "VALUES (1, '<a>' + REPLICATE(CAST('a' AS varchar(max)), 70000) + '</a>');"
                : $"VALUES (1, CONVERT({type}, REPLICATE(CAST('a' AS varchar(max)), 70000)));"));
        var set = await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;");
        Assert.True(AkmlSql.Core.Text.EngineCutIndicator.IsIndicator(set.Rows[0][1]), set.Rows[0][1]);

        var result = await ApplyChangesHandler.ApplyOnConnectionAsync(conn, new ApplyChangesRequest
        {
            BaseTable = "#akml_uitest_en_types", Edits = new[] { GridEdit(set, row: 0, column: 1, typed) },
        }, CancellationToken.None);

        var edit = Assert.Single(result.Results);
        Assert.Equal(saved, edit.Ok);
        if (saved) return;
        Assert.Equal(CrudTexts.OnlyTheSize(set.Rows[0][1]!), edit.Error);
        Assert.Equal("V", edit.Column);   // the grid marks the cell
        Assert.Equal(set.Rows[0][1], (await FetchAsync(conn, "SELECT Id, V FROM #akml_uitest_en_types;")).Rows[0][1]);
    }

    /// <summary>The scenario of the live run, against the local SQL Server when there is one (skipped otherwise).</summary>
    [Fact]
    public async Task The_second_of_two_editors_is_told_the_row_changed_and_the_first_value_stays()
    {
        const string server = "Server=localhost;Database=tempdb;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=3";
        await using var conn = new SqlConnection(server);
        try { await conn.OpenAsync(); }
        catch (SqlException) { return; }   // no local SQL Server on this machine

        var table = "##akml_lost_update_" + Guid.NewGuid().ToString("N")[..8];
        await using (var setup = conn.CreateCommand())
        {
            setup.CommandText = $"CREATE TABLE {table} (Id int PRIMARY KEY, Qty int NOT NULL); INSERT {table} VALUES (2, 20);";
            await setup.ExecuteNonQueryAsync();
        }
        try
        {
            var request = new ApplyChangesRequest { BaseTable = table };
            await using (var first = CrudWriteGenerator.BuildCommand(request, Edit("20", "201"), conn, null))
                Assert.Equal(1, Convert.ToInt32(await first.ExecuteScalarAsync()));
            await using (var second = CrudWriteGenerator.BuildCommand(request, Edit("20", "202"), conn, null))
                Assert.Equal(0, Convert.ToInt32(await second.ExecuteScalarAsync()));

            await using var read = conn.CreateCommand();
            read.CommandText = $"SELECT Qty FROM {table} WHERE Id = 2";
            Assert.Equal(201, await read.ExecuteScalarAsync());
        }
        finally
        {
            await using var drop = conn.CreateCommand();
            drop.CommandText = $"DROP TABLE {table}";
            await drop.ExecuteNonQueryAsync();
        }
    }
}
