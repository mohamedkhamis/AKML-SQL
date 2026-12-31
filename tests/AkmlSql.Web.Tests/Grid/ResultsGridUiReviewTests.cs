using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Grid;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Xunit;
using static AkmlSql.Web.Tests.Grid.GridTestHost;

namespace AkmlSql.Web.Tests.Grid;

/// <summary>
/// UI review 2026-12-03 — the results grid: what Apply tells the page (EG1, EG11), changed cells marked as such (EG3), the grid's
/// names for assistive technology (EG7, TH7), the row count and cap in one number format (EG12), and an invalid or new-row value
/// shown whole (EG15).
/// </summary>
public sealed class ResultsGridUiReviewTests : IDisposable
{
    private readonly GridTestHost _host = new();

    public void Dispose() => _host.Dispose();

    private static void Edit(IRenderedComponent<ResultSetGrid> cut, int r, int c, string value)
    {
        Cell(cut, r, c).DoubleClick();
        var input = cut.Find("[data-testid=results-cell-input]");
        input.Input(value);
        input.KeyDown(new KeyboardEventArgs { Key = "Enter" });
    }

    // ── EG1 / EG11 ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_successful_Apply_hands_its_confirmation_to_the_page()
    {
        string? applied = null;
        var cut = _host.Context.Render<ResultSetGrid>(p => p
            .Add(x => x.Set, EditableSet())
            .Add(x => x.OnApplied, (string message) => applied = message));
        Edit(cut, 0, 1, "ALPHA");
        Edit(cut, 1, 1, "BRAVO");

        cut.Find("[data-testid=results-apply]").Click();

        cut.WaitForAssertion(() => Assert.Equal("Applied 2 changes.", applied));
    }

    [Fact]
    public void A_rejected_Apply_says_that_nothing_was_saved_and_tells_the_page()
    {
        string? failed = null;
        _host.Exec.ApplyReply = new ApplyChangesResult
        {
            Status = ExecuteStatus.Error,
            Results = new[]
            {
                new CrudEditResult { Index = 0, Ok = false, Error = "The UPDATE statement conflicted with the CHECK constraint \"CK_qty\".", Column = "qty" },
                new CrudEditResult { Index = 1, Ok = false, Error = "Rolled back — edit 1 failed." },
            },
        };
        var cut = _host.Context.Render<ResultSetGrid>(p => p
            .Add(x => x.Set, EditableSet())
            .Add(x => x.OnApplyFailed, (GridApplyFailure failure) => failed = failure.Message));
        Edit(cut, 0, 2, "-5");
        Edit(cut, 1, 1, "BRAVO");

        cut.Find("[data-testid=results-apply]").Click();

        cut.WaitForAssertion(() =>
        {
            var message = cut.Find("[data-testid=results-apply-message]").TextContent.Trim();
            Assert.StartsWith("Row 1, qty: The UPDATE statement conflicted", message);
            Assert.EndsWith(ResultSetGrid.NothingSavedNote, message);
        });
        Assert.NotNull(failed);
        Assert.Contains("2 pending changes", cut.Find("[data-testid=results-applybar]").TextContent);   // still there to correct
    }

    /// <summary>UI test 2026-12-29, RT-9: F5 pressed in an open cell ran the query again, and the typed value was gone without a question.</summary>
    [Fact]
    public async Task A_value_typed_in_a_cell_that_is_still_open_counts_as_a_change_before_a_run()
    {
        var pane = _host.Context.Render<ResultsPaneComponent>(p => p
            .Add(x => x.Result, new ExecuteQueryResult { Status = ExecuteStatus.Ok, ResultSets = new[] { EditableSet() } }));
        pane.Find("[data-testid=results-cell-0-1]").DoubleClick();
        pane.Find("[data-testid=results-cell-input]").Input("ALPHA");
        Assert.Equal(0, pane.Instance.PendingEditCount);

        await pane.InvokeAsync(() => pane.Instance.FinishEditingAsync());

        Assert.Equal(1, pane.Instance.PendingEditCount);
        Assert.Equal("ALPHA", pane.Find("[data-testid=results-cell-0-1]").TextContent.Trim());
        Assert.Empty(pane.FindAll("[data-testid=results-cell-input]"));

        // A cell that was only opened is not a change.
        pane.Find("[data-testid=results-cell-1-1]").DoubleClick();
        await pane.InvokeAsync(() => pane.Instance.FinishEditingAsync());

        Assert.Equal(1, pane.Instance.PendingEditCount);
        Assert.Empty(pane.FindAll("[data-testid=results-cell-input]"));
    }

    // ── EG3 ──────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_changed_cell_is_marked_and_the_cells_beside_it_are_not()
    {
        var cut = _host.Render(EditableSet());

        Edit(cut, 0, 1, "ALPHA");

        var changed = Cell(cut, 0, 1);
        Assert.Contains("akml-cell-edited", changed.ClassList);
        Assert.Contains("alpha", changed.GetAttribute("title"));               // the value it replaces is one hover away
        Assert.DoesNotContain("akml-cell-edited", Cell(cut, 0, 2).ClassList);
        Assert.DoesNotContain("akml-cell-edited", Cell(cut, 1, 1).ClassList);
    }

    [Fact]
    public void A_cell_changed_back_to_its_fetched_value_is_no_longer_marked()
    {
        var cut = _host.Render(EditableSet());
        Edit(cut, 0, 1, "ALPHA");

        Edit(cut, 0, 1, "alpha");

        Assert.DoesNotContain("akml-cell-edited", Cell(cut, 0, 1).ClassList);
    }

    // ── EG7 / TH7 ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_select_all_corner_header_has_text_for_assistive_technology()
    {
        var cut = _host.Render(ReadOnlySet());

        Assert.Equal("Select all", cut.Find("[data-testid=results-corner]").TextContent.Trim());
    }

    [Fact]
    public void The_grid_names_its_active_cell_for_the_script_that_drops_a_name_virtualisation_removed()
    {
        var cut = _host.Render(ReadOnlySet());
        ClickCell(cut, 1, 1);

        var root = Root(cut);
        Assert.Equal(root.GetAttribute("aria-activedescendant"), root.GetAttribute("data-active-id"));
        Assert.False(string.IsNullOrEmpty(root.GetAttribute("data-active-id")));
    }

    [Fact]
    public void Result_set_headers_are_level_2_headings_under_the_page_heading()
    {
        var result = new ExecuteQueryResult { Status = ExecuteStatus.Ok, ResultSets = new[] { ReadOnlySet(), ReadOnlySet() } };

        var cut = _host.Context.Render<ResultsPaneComponent>(p => p.Add(x => x.Result, result));

        Assert.Equal("H2", cut.Find("[data-testid=results-set-header-0]").TagName);
        Assert.Equal("H2", cut.Find("[data-testid=results-set-header-1]").TagName);
    }

    // ── EG12 ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_row_count_and_the_cap_read_in_one_number_format_with_an_exact_count_written_exactly()
    {
        var set = ReadOnlySet(Enumerable.Range(1, 1000).Select(i => new string?[] { i.ToString(), "x", null }).ToArray());
        set.Truncated = true;
        set.RowsOmitted = 3704;

        var cut = _host.Render(set);

        Assert.Equal("showing 1,000 rows", cut.Find("[data-testid=results-rowcount]").TextContent.Trim());
        var capped = cut.Find("[data-testid=results-truncated]").TextContent.Trim();
        Assert.Contains("3,704 more rows were not fetched", capped);
        Assert.DoesNotContain("~", capped);
        Assert.DoesNotContain("+", capped);
    }

    [Theory]
    [InlineData(10_000, "10,000 or more rows were not fetched")]
    [InlineData(1, "1 more row was not fetched")]
    [InlineData(0, "more rows were not fetched")]
    public void The_cap_says_a_lower_bound_or_an_unknown_count_in_words(int omitted, string expected)
    {
        Assert.StartsWith(expected, ResultsFooterText.Capped(new ExecuteResultSet { Truncated = true, RowsOmitted = omitted }));
    }

    // UI test 2026-12-29, ER-2: "raise rows in the toolbar" under a result that is cut by its size, which no row limit changes.
    [Fact]
    public void A_result_cut_by_its_size_says_so_under_the_grid_and_before_it_is_saved()
    {
        var set = ReadOnlySet();
        (set.Truncated, set.CutBySize, set.RowsOmitted) = (true, true, 409);
        var cut = _host.Render(set);

        var capped = cut.Find("[data-testid=results-truncated]").TextContent.Trim();
        Assert.Equal("409 more rows were not fetched: the result is too large to fetch whole, so select fewer or shorter columns", capped);
        Assert.StartsWith("The result was too large to fetch whole: only the ", ResultsFooterText.SavedPart(set));

        // Five short rows after a large result are cut too: the results of a run share the room.
        cut = _host.Context.Render<ResultSetGrid>(p => p.Add(x => x.Set, set).Add(x => x.SetIndex, 0).Add(x => x.OneOfSeveral, true));
        Assert.Equal("409 more rows were not fetched: the results of this run are together too large to fetch whole, so select fewer or shorter columns, "
            + "or run fewer statements at once", cut.Find("[data-testid=results-truncated]").TextContent.Trim());
        Assert.StartsWith("The results of the run were together too large to fetch whole: only the ", ResultsFooterText.SavedPart(set, oneOfSeveral: true));
        set.CutBySize = false;
        Assert.StartsWith("The result was cut at the row limit: only the ", ResultsFooterText.SavedPart(set));
    }

    // ── EG15 ─────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void An_invalid_value_widens_its_column_for_the_value_and_its_alert_mark()
    {
        var cut = _host.Render(EditableSet());

        Edit(cut, 0, 2, "99999999999");

        Assert.NotNull(cut.Find("[data-testid=results-cell-invalid-0-2]"));
        int needed = EstimatedFit("qty", "99999999999") + ResultSetGrid.InvalidGlyphPx;
        Assert.True(Tracks(cut)[3] >= needed, $"qty is {Tracks(cut)[3]} px; the value and its mark need {needed} px");
    }

    [Fact]
    public void A_new_row_widens_its_columns_so_their_placeholders_are_not_cut()
    {
        var set = EditableSet();
        set.DefaultsKnown = false;              // an unset NOT NULL column with no known default reads "(not set)"
        set.Provenance![3].AllowDBNull = false;
        var cut = _host.Render(set);

        cut.Find("[data-testid=results-add-row]").Click();

        // flag (bit) holds "1" / "0": the narrowest column, and "(not set)" is wider than its values.
        Assert.Equal("(not set)", cut.Find("[data-testid=results-insert-cell-0-3]").TextContent.Trim());
        Assert.True(Tracks(cut)[4] >= EstimatedFit("flag", "(not set)"), $"flag is {Tracks(cut)[4]} px");
    }
}
