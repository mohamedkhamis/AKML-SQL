using AkmlSql.Core.Text;
using Xunit;

namespace AkmlSql.Core.Tests.Text;

/// <summary>UI test 2026-12-29 (LQ-10, LQ-31): what the web editor and the engine's library both use on a saved query.</summary>
public class SavedQueryTextTests
{
    [Theory]
    [InlineData("SELECT 1;\r\nGO\r\n", "SELECT 1;\nGO\n", true)]
    [InlineData("SELECT 1;\rGO", "SELECT 1;\r\nGO", true)]
    [InlineData("a\r\n\r\nb", "a\n\nb", true)]
    [InlineData("", "", true)]
    [InlineData("a\r\n", "a", false)]
    [InlineData("a", "a\n", false)]
    [InlineData("a\r\n\r\nb", "a\nb", false)]
    [InlineData("a\r\nb", "a b", false)]
    [InlineData("SELECT 1", "select 1", false)]
    public void Only_line_ends_are_ignored(string a, string b, bool same)
    {
        Assert.Equal(same, SavedQueryText.SameText(a, b));
        Assert.Equal(same, SavedQueryText.SameText(b, a));
    }

    [Fact]
    public void A_copy_keeps_its_ending_within_the_longest_name()
    {
        Assert.Equal("Daily orders (copy)", SavedQueryText.CopyName("Daily orders"));
        Assert.Equal(new string('x', 193) + " (copy)", SavedQueryText.CopyName(new string('x', 193)));
        Assert.Equal(new string('x', 193) + " (copy)", SavedQueryText.CopyName(new string('x', 200)));
        Assert.Equal(new string('x', 192) + " (copy)", SavedQueryText.CopyName(new string('x', 192) + "\U0001F600"));
    }
}
