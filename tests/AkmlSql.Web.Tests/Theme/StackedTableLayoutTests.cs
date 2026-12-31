using System.Text.RegularExpressions;
using AkmlSql.Web.Tests.Shell;
using Xunit;

namespace AkmlSql.Web.Tests.Theme;

/// <summary>
/// UI test 2026-12-29, LE-4: a table that turns into cards hides its head where it stands. The head needs the table as its
/// positioned box; without one it was placed against the window, which could then scroll and took the menu off the top.
/// </summary>
public class StackedTableLayoutTests
{
    [Fact]
    public void The_hidden_head_of_a_stacked_table_is_positioned_in_the_table()
    {
        var css = File.ReadAllText(Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web", "wwwroot", "css", "components", "shell.css"));

        Assert.Matches(@"\.akml-table--stack thead \{\s*position: absolute;", css);
        Assert.Matches(new Regex(@"^\s*\.akml-table--stack \{ position: relative; \}", RegexOptions.Multiline), css);
    }

    // WD-3: in high contrast the labels had the colour of the hover fill, so nothing said what the values of the row were.
    [Fact]
    public void The_labels_of_a_card_take_the_colour_of_the_row_under_the_pointer()
    {
        var css = File.ReadAllText(Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web", "wwwroot", "css", "components", "shell.css"));

        Assert.Contains(".akml-table--stack tbody tr:is(:hover, .is-selected, [aria-selected=\"true\"]) td[data-label]::before { color: inherit; }", css);
    }
}
