using AkmlSql.Core.Ipc.Messages;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Xunit;
using static AkmlSql.Web.Tests.Grid.GridTestHost;

namespace AkmlSql.Web.Tests.Grid;

/// <summary>
/// UI test 2026-12-29, GR-2 — a one-line input dropped the line breaks of a value, and Apply saved the joined text. A text cell is
/// edited in a text area: Enter keeps the value, Shift+Enter adds a line, and the breaks the user did not touch stay as stored.
/// </summary>
public sealed class ResultsGridMultiLineTests : IDisposable
{
    private const string Address = "12 Nile Street\r\nAlexandria\r\nEgypt";

    private readonly GridTestHost _host = new();

    public void Dispose() => _host.Dispose();

    private static AngleSharp.Dom.IElement Input(IRenderedComponent<Shared.ResultSetGrid> cut) =>
        cut.Find("[data-testid=results-cell-input]");

    private static ExecuteResultSet AddressSet() => EditableSet(new string?[] { "1", Address, "10", "1", null }, new string?[] { "2", "bravo", "2", "0", null });

    /// <summary>What a browser reports: a text area gives LF only.</summary>
    private static void Type(IRenderedComponent<Shared.ResultSetGrid> cut, string text) => Input(cut).Input(text.Replace("\r\n", "\n"));

    [Fact]
    public void A_text_cell_opens_in_a_text_area_that_holds_every_line()
    {
        var cut = _host.Render(AddressSet());

        Cell(cut, 0, 1).DoubleClick();

        Assert.Equal("TEXTAREA", Input(cut).NodeName);
        Assert.Equal(Address.Replace("\r\n", "\n"), Input(cut).GetAttribute("value"));   // a text area's own form
        Assert.Equal("3", Input(cut).GetAttribute("rows"));
        var hint = cut.Find("[data-testid=results-cell-input-hint]");
        Assert.Contains("Shift+Enter", hint.TextContent);
        Assert.Equal(hint.Id, Input(cut).GetAttribute("aria-describedby"));
    }

    [Fact]
    public void Changing_one_line_keeps_the_line_breaks_in_what_Apply_sends()
    {
        var cut = _host.Render(AddressSet());
        Cell(cut, 0, 1).DoubleClick();

        Type(cut, "14 Nile Street\r\nAlexandria\r\nEgypt");
        Input(cut).KeyDown(new KeyboardEventArgs { Key = "Enter" });
        cut.Find("[data-testid=results-apply]").Click();

        var set = Assert.Single(Assert.Single(_host.Exec.Applied).Edits).SetCells;
        Assert.Equal("14 Nile Street\r\nAlexandria\r\nEgypt", Assert.Single(set).Value);
    }

    [Theory]
    [InlineData("Enter")]
    [InlineData("Tab")]
    [InlineData("blur")]
    public void Opening_the_cell_and_leaving_it_is_no_change(string how)
    {
        var cut = _host.Render(AddressSet());
        Cell(cut, 0, 1).DoubleClick();

        Type(cut, Address);   // typed and taken back: the browser's text has LF only
        if (how == "blur") Input(cut).Blur();
        else Input(cut).KeyDown(new KeyboardEventArgs { Key = how });

        Assert.Empty(cut.FindAll("[data-testid=results-applybar]"));
    }

    [Fact]
    public void Shift_Enter_adds_a_line_and_Enter_keeps_the_value()
    {
        var cut = _host.Render(AddressSet());
        Cell(cut, 1, 1).DoubleClick();
        Assert.Equal("1", Input(cut).GetAttribute("rows"));
        Assert.Empty(cut.FindAll("[data-testid=results-cell-input-hint]"));

        Input(cut).KeyDown(new KeyboardEventArgs { Key = "Enter", ShiftKey = true });
        Assert.NotEmpty(cut.FindAll("[data-testid=results-cell-input]"));
        Type(cut, "bravo\nsecond");
        Assert.Equal("2", Input(cut).GetAttribute("rows"));

        Input(cut).KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Empty(cut.FindAll("[data-testid=results-cell-input]"));
        cut.Find("[data-testid=results-apply]").Click();
        Assert.Equal("bravo\nsecond", _host.Exec.Applied[0].Edits[0].SetCells[0].Value);
    }

    /// <summary>With several result sets the grid is a few rows high and cut the text area to a slit: it is placed over the page while it
    /// has several lines, and back in its cell with one.</summary>
    [Fact]
    public void The_editor_is_placed_over_the_page_when_it_gets_a_second_line_and_taken_back_with_one()
    {
        int Placed() => _host.Context.JSInterop.Invocations.Count(i => i.Identifier == "placeEditor");
        var cut = _host.Render(AddressSet());
        Cell(cut, 1, 1).DoubleClick();
        Assert.Equal(0, Placed());

        Type(cut, "bravo\nsecond");
        Assert.Equal(1, Placed());
        Type(cut, "bravo\nsecond line");
        Assert.Equal(1, Placed());
        Type(cut, "bravo");
        Assert.Equal(2, Placed());

        Input(cut).KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Cell(cut, 0, 1).DoubleClick();   // opens with three lines
        Assert.Equal(3, Placed());
    }

    [Fact]
    public void A_held_Enter_that_opened_the_cell_does_not_close_it_again()
    {
        var cut = _host.Render(AddressSet());
        Cell(cut, 0, 1).DoubleClick();

        Input(cut).KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = true });

        Assert.NotEmpty(cut.FindAll("[data-testid=results-cell-input]"));
    }

    [Fact]
    public void A_new_row_takes_several_lines_too_and_a_number_stays_a_one_line_input()
    {
        var cut = _host.Render(AddressSet());
        cut.Find("[data-testid=results-add-row]").Click();

        cut.Find("[data-testid=results-insert-cell-0-1]").Click();
        Assert.Equal("TEXTAREA", Input(cut).NodeName);
        Input(cut).KeyDown(new KeyboardEventArgs { Key = "Escape" });

        cut.Find("[data-testid=results-insert-cell-0-2]").Click();
        Assert.Equal("INPUT", Input(cut).NodeName);
        Input(cut).KeyDown(new KeyboardEventArgs { Key = "Enter", ShiftKey = true });
        Assert.Empty(cut.FindAll("[data-testid=results-cell-input]"));
    }

    /// <summary>xml, json, sql_variant: not a character column, but its value can hold lines.</summary>
    [Fact]
    public void A_value_with_line_breaks_gets_the_text_area_whatever_its_type()
    {
        var set = AddressSet();
        set.ColumnSqlTypes[1] = "xml";
        var cut = _host.Render(set);

        Cell(cut, 0, 1).DoubleClick();

        Assert.Equal("TEXTAREA", Input(cut).NodeName);
    }
}
