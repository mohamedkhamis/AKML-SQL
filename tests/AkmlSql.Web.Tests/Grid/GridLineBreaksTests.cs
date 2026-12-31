using AkmlSql.Web.Shared.Grid;
using Xunit;

namespace AkmlSql.Web.Tests.Grid;

/// <summary>UI test 2026-12-29, GR-2: a browser's text area gives every line break back as LF; the value keeps its own.</summary>
public sealed class GridLineBreaksTests
{
    [Theory]
    [InlineData("a\r\nb\r\nc", "a\nb\nc", "a\r\nb\r\nc")]                     // opened and left again
    [InlineData("a\r\nb\nc\rd", "a\nb\nc\nd", "a\r\nb\nc\rd")]                // mixed
    [InlineData("a\r\nb\nc\rd", "A\nB\nC\nD", "A\r\nB\nC\rD")]                // every line changed, none added
    [InlineData("a\r\nb\r\nc", "a\nx\nb\nc", "a\r\nx\r\nb\r\nc")]             // a line added: like the others
    [InlineData("a\nb\r\nc\r\nd", "a\nx\nb\nc\nd", "a\nx\r\nb\r\nc\r\nd")]    // the untouched ones keep theirs
    [InlineData("a\r\nb\nc", "a\nc", "a\r\nc")]                               // a line removed
    [InlineData("a\r\nb\r\n", "a\nb\n", "a\r\nb\r\n")]                        // a break at the end
    [InlineData("a\r\nb", "ab", "ab")]                                        // joined on purpose
    [InlineData("ab", "a\nb", "a\nb")]                                        // the value had none: LF, as the query editor writes
    [InlineData("", "a\nb", "a\nb")]
    [InlineData("a\r\n\r\nb", "a\n\n\nb", "a\r\n\r\n\r\nb")]
    [InlineData("plain", "plain!", "plain!")]
    public void The_line_breaks_of_the_value_come_back(string original, string edited, string expected) =>
        Assert.Equal(expected, GridLineBreaks.Restore(original, edited));

    [Theory]
    [InlineData(null, 1)]
    [InlineData("a", 1)]
    [InlineData("a\r\nb", 2)]
    [InlineData("a\rb\nc\r\n", 4)]
    public void Lines_are_counted_whatever_ends_them(string? text, int lines) => Assert.Equal(lines, GridLineBreaks.Count(text));
}
