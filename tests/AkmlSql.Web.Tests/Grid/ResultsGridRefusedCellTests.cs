using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using Bunit;
using Xunit;
using static AkmlSql.Web.Tests.Grid.GridTestHost;

namespace AkmlSql.Web.Tests.Grid;

/// <summary>
/// UI test 2026-12-29. GR-4: a value the engine sent only as its size opened for editing as "[text 70000 chars]", and Apply saved
/// that text over it. GR-13: a cell that cannot be edited did nothing and said nothing.
/// </summary>
public sealed class ResultsGridRefusedCellTests : IDisposable
{
    private const string Size = "[text 70000 chars]";

    private readonly GridTestHost _host = new();

    public void Dispose() => _host.Dispose();

    /// <summary>id (identity key), note nvarchar(max) NULL, body nvarchar(max) NOT NULL, total (computed), stamp (rowversion).</summary>
    private static ExecuteResultSet Set(string? note = Size, string? body = "text") => new()
    {
        ColumnNames = new[] { "id", "note", "body", "total", "stamp" },
        ColumnSqlTypes = new[] { "int", "nvarchar(max)", "nvarchar(max)", "money", "rowversion" },
        ClrTypeHints = new[] { ClrTypeHint.Int64, ClrTypeHint.String, ClrTypeHint.String, ClrTypeHint.Decimal, ClrTypeHint.Binary },
        Rows = new[] { new string?[] { "1", note, body, "12.5", "AAAAAAAAB9E=" }, new string?[] { "2", "short", "text", "1", "AAAAAAAAB9I=" } },
        IsEditable = true,
        DefaultsKnown = true,
        BaseSchema = "dbo",
        BaseTable = "demo",
        Provenance = new[]
        {
            new ColumnProvenanceDto { Ordinal = 0, BaseColumnName = "id", IsKey = true, IsTruePrimaryKey = true, IsAutoIncrement = true },
            new ColumnProvenanceDto { Ordinal = 1, BaseColumnName = "note", AllowDBNull = true },
            new ColumnProvenanceDto { Ordinal = 2, BaseColumnName = "body", AllowDBNull = false },
            new ColumnProvenanceDto { Ordinal = 3, BaseColumnName = "total", IsReadOnly = true },
            new ColumnProvenanceDto { Ordinal = 4, BaseColumnName = "stamp", IsReadOnly = true },
        },
    };

    private static bool Editing(IRenderedComponent<Shared.ResultSetGrid> cut) => cut.FindAll("[data-testid=results-cell-input]").Count > 0;

    private string LastNote() => Assert.Single(_host.Notes.Sent, n => n.Kind == NotificationKind.Info).Text;

    [Theory]
    [InlineData("double-click")]
    [InlineData("Enter")]
    [InlineData("F2")]
    [InlineData("!")]
    public void A_cell_that_holds_only_the_size_does_not_open_and_says_why(string how)
    {
        var cut = _host.Render(Set());
        if (how == "double-click") Cell(cut, 0, 1).DoubleClick();
        else
        {
            ClickCell(cut, 0, 1);
            Press(cut, how);
        }

        Assert.False(Editing(cut));
        Assert.StartsWith("The grid has only the size of this value", LastNote());
        Assert.Contains("Ctrl+0", LastNote());
        Assert.Contains("only the size", Cell(cut, 0, 1).GetAttribute("title"));
        Assert.Equal("true", Cell(cut, 0, 1).GetAttribute("aria-readonly"));
    }

    [Fact]
    public void A_not_null_column_is_sent_to_an_UPDATE_statement_and_not_to_NULL()
    {
        var cut = _host.Render(Set(body: Size));

        Cell(cut, 0, 2).DoubleClick();

        Assert.Contains("UPDATE statement", LastNote());
        Assert.DoesNotContain("NULL", LastNote());
    }

    [Fact]
    public void Tab_steps_over_a_cell_that_holds_only_the_size()
    {
        var cut = _host.Render(Set("short", Size));
        Cell(cut, 0, 1).DoubleClick();

        cut.Find("[data-testid=results-cell-input]").KeyDown("Tab");

        Assert.Contains("Edit note, row 2", cut.Find("[data-testid=results-cell-input]").GetAttribute("aria-label"));
    }

    [Fact]
    public void After_Set_to_NULL_a_whole_new_value_can_be_typed()
    {
        var cut = _host.Render(Set());
        ClickCell(cut, 0, 1);
        Press(cut, "0", ctrl: true);

        Cell(cut, 0, 1).DoubleClick();

        Assert.True(Editing(cut));
        Assert.Equal(string.Empty, cut.Find("[data-testid=results-cell-input]").GetAttribute("value") ?? string.Empty);
    }

    /// <summary>The engine sends a size only for more than 65,536 characters: a shorter "size" is a text somebody stored.</summary>
    [Fact]
    public void A_stored_text_that_only_looks_like_a_size_stays_editable()
    {
        var cut = _host.Render(Set("[text 5 chars]"));

        Cell(cut, 0, 1).DoubleClick();

        Assert.True(Editing(cut));
    }

    /// <summary>A column too short for such a value holds a text somebody stored. It was refused with "the grid has only the size".</summary>
    [Fact]
    public void A_stored_text_that_looks_like_a_size_stays_editable_where_no_such_value_fits()
    {
        var set = Set();
        set.ColumnSqlTypes[1] = "nvarchar(50)";
        var cut = _host.Render(set);
        Assert.DoesNotContain("akml-cell-cut", Cell(cut, 0, 1).ClassList);
        Assert.Null(Cell(cut, 0, 1).GetAttribute("aria-readonly"));

        Cell(cut, 0, 1).DoubleClick();

        Assert.True(Editing(cut));
        Assert.Equal(Size, cut.Find("[data-testid=results-cell-input]").GetAttribute("value"));
    }

    [Theory]
    [InlineData(0, "numbers id itself")]
    [InlineData(3, "total is computed")]
    [InlineData(4, "sets stamp itself")]
    public void A_column_that_cannot_be_written_says_why(int col, string words)
    {
        var cut = _host.Render(Set());

        Cell(cut, 0, col).DoubleClick();

        Assert.False(Editing(cut));
        Assert.Contains(words, LastNote());
        Assert.Contains(words, Cell(cut, 0, col).GetAttribute("title"));
        Assert.Equal("true", Cell(cut, 0, col).GetAttribute("aria-readonly"));
        Assert.Null(Cell(cut, 1, 1).GetAttribute("aria-readonly"));
    }

    [Fact]
    public void A_key_column_says_that_the_key_finds_the_row()
    {
        var set = Set();
        set.Provenance[0].IsAutoIncrement = false;
        var cut = _host.Render(set);

        Cell(cut, 0, 0).DoubleClick();

        Assert.Contains("part of the key", LastNote());
    }

    [Fact]
    public void An_expression_of_the_query_is_computed_too()
    {
        var set = Set();
        set.ColumnNames[3] = string.Empty;
        set.Provenance[3] = new ColumnProvenanceDto { Ordinal = 3, IsReadOnly = true, IsExpression = true };
        var cut = _host.Render(set);

        Cell(cut, 0, 3).DoubleClick();

        Assert.StartsWith("This column is computed", LastNote());
    }

    /// <summary>The line above the grid says why already, and nothing there says that a double-click edits.</summary>
    [Fact]
    public void A_read_only_result_stays_quiet()
    {
        var cut = _host.Render(ReadOnlySet());
        ClickCell(cut, 0, 1);

        Press(cut, "Enter");
        Press(cut, "x");

        Assert.Empty(_host.Notes.Sent);
        Assert.Null(Cell(cut, 0, 1).GetAttribute("aria-readonly"));
    }

    /// <summary>Selecting a key cell with two slow clicks is no wish to edit it.</summary>
    [Fact]
    public void A_second_click_alone_says_nothing()
    {
        var cut = _host.Render(Set());

        ClickCell(cut, 0, 0);
        ClickCell(cut, 0, 0);

        Assert.Empty(_host.Notes.Sent);
    }
}
