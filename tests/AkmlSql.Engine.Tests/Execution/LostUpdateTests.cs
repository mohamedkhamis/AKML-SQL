using System.Data;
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
    public void PostgreSQL_compares_with_IS_NOT_DISTINCT_FROM_and_skips_json()
    {
        static CrudCellDto Pg(string col, string? value, string type) => new() { BaseColumnName = col, Value = value, TypeName = type };
        var edit = new CrudEditDto
        {
            Op = CrudOp.Update,
            SetCells = new[] { Pg("qty", "202", "integer") },
            KeyCells = new[] { Pg("id", "2", "integer") },
            OriginalCells = new[] { Pg("qty", "20", "integer"), Pg("doc", "{}", "json") },
        };

        var statement = PgCrudWriteGenerator.Build(new ApplyChangesRequest { BaseSchema = "public", BaseTable = "items" }, edit);

        Assert.Equal("UPDATE public.items SET qty = $1::integer WHERE id = $2::integer AND qty IS NOT DISTINCT FROM $3::integer", statement.Sql);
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
            Cell("Ansi", SqlDbType.VarChar, "[text 80000 chars]"),     // bytes per character depend on the collation: not compared
            Cell("Doc", SqlDbType.Xml, "[text 99999 chars]"),
        };
        using var conn = new SqlConnection("Server=(local);Database=tempdb;Integrated Security=true;TrustServerCertificate=true");
        using var cmd = CrudWriteGenerator.BuildCommand(new ApplyChangesRequest { BaseSchema = "dbo", BaseTable = "Items" }, edit, conn, null);

        Assert.Equal("UPDATE [dbo].[Items] SET [Qty] = @p0 WHERE [Id] = @k0 AND DATALENGTH([Body]) = 140000 AND DATALENGTH([Blob]) = 90000; SELECT @@ROWCOUNT;",
            cmd.CommandText);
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
