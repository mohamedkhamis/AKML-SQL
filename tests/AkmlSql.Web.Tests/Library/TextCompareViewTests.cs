using AkmlSql.Web.Shared;
using Bunit;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// Spec 048 (T076, T081): the two-text comparison History used to render inline is <c>TextCompareView</c> now, and renders
/// what History rendered — the body of the dialog with the two texts side by side, in History's preview style — so History's
/// own tests pass unchanged. The versions dialog adds a caption above each side.
/// </summary>
public sealed class TextCompareViewTests : BunitContext
{
    [Fact]
    public void It_renders_the_two_texts_as_History_did()
    {
        var cut = Render<TextCompareView>(p => p
            .Add(c => c.Left, "SELECT 1;")
            .Add(c => c.Right, "SELECT 2;"));

        var body = cut.Find("div");
        Assert.Contains("akml-dialog-body", body.ClassList);
        Assert.Contains("akml-hist-compare-body", body.ClassList);
        var panes = cut.FindAll("pre.akml-hist-preview");
        Assert.Equal(new[] { "SELECT 1;", "SELECT 2;" }, panes.Select(p => p.TextContent));
        Assert.Empty(cut.FindAll(".akml-text-compare-label"));   // History shows no captions
    }

    [Fact]
    public void Captions_go_above_each_side_when_given()
    {
        var cut = Render<TextCompareView>(p => p
            .Add(c => c.Left, "a")
            .Add(c => c.Right, "b")
            .Add(c => c.LeftLabel, "Version 1")
            .Add(c => c.RightLabel, "Version 3")
            .Add(c => c.TestId, "library-versions-compare-view"));

        Assert.Equal("Version 1", cut.Find("[data-testid=text-compare-left-label]").TextContent);
        Assert.Equal("Version 3", cut.Find("[data-testid=text-compare-right-label]").TextContent);
        Assert.Contains("akml-text-compare--labelled", cut.Find("[data-testid=library-versions-compare-view]").ClassList);
    }

    /// <summary>UI test 2026-12-29 (LQ-31): a side that scrolls is reached with the keyboard and has a name.</summary>
    [Theory]
    [InlineData("Version 3", "Your tab", "Version 3", "Your tab")]
    [InlineData(null, null, "Older text", "Newer text")]
    public void Each_side_takes_the_focus_and_is_named(string? left, string? right, string expectedLeft, string expectedRight)
    {
        var cut = Render<TextCompareView>(p => p.Add(c => c.Left, "a").Add(c => c.Right, "b").Add(c => c.LeftLabel, left).Add(c => c.RightLabel, right));

        Assert.Equal(new[] { ("0", "group", expectedLeft), ("0", "group", expectedRight) },
            cut.FindAll("pre").Select(p => (p.GetAttribute("tabindex")!, p.GetAttribute("role")!, p.GetAttribute("aria-label")!)));
    }

    // UI review 2026-12-03, TM8: the lines that differ are marked, so a change in a long query can be found.

    private static string[] Kinds(IRenderedComponent<TextCompareView> cut, string side) =>
        cut.FindAll($"[data-testid=text-compare-{side}] [data-diff]").Select(e => e.GetAttribute("data-diff")!).ToArray();

    [Fact]
    public void An_added_line_is_marked_on_the_right_and_left_blank_on_the_left()
    {
        var cut = Render<TextCompareView>(p => p
            .Add(c => c.Left, "SELECT c, COUNT(*)\nFROM t\nGROUP BY c;")
            .Add(c => c.Right, "SELECT c, COUNT(*)\nFROM t\nGROUP BY c\nHAVING COUNT(*) > 2;"));

        Assert.Equal(new[] { "same", "same", "changed", "filler" }, Kinds(cut, "left"));
        Assert.Equal(new[] { "same", "same", "changed", "added" }, Kinds(cut, "right"));
        var added = cut.Find("[data-testid=text-compare-right] [data-diff=added]");
        Assert.Equal("HAVING COUNT(*) > 2;", added.TextContent);
    }

    [Fact]
    public void A_removed_line_is_marked_on_the_left()
    {
        var cut = Render<TextCompareView>(p => p
            .Add(c => c.Left, "a\nb\nc")
            .Add(c => c.Right, "a\nc"));

        Assert.Equal(new[] { "same", "removed", "same" }, Kinds(cut, "left"));
        Assert.Equal(new[] { "same", "filler", "same" }, Kinds(cut, "right"));
        Assert.Equal("b", cut.Find("[data-testid=text-compare-left] [data-diff=removed]").TextContent);
    }

    [Fact]
    public void The_texts_read_as_they_are_when_no_line_is_missing_on_either_side()
    {
        var cut = Render<TextCompareView>(p => p
            .Add(c => c.Left, "SELECT 1\nFROM t;")
            .Add(c => c.Right, "SELECT 2\nFROM t;"));

        Assert.Equal("SELECT 1\nFROM t;", cut.Find("[data-testid=text-compare-left]").TextContent);
        Assert.Equal("SELECT 2\nFROM t;", cut.Find("[data-testid=text-compare-right]").TextContent);
        Assert.Contains("1 line changed", cut.Find("[data-testid=text-compare-summary]").TextContent);
    }

    [Fact]
    public void Two_equal_texts_say_so()
    {
        var cut = Render<TextCompareView>(p => p.Add(c => c.Left, "SELECT 1;").Add(c => c.Right, "SELECT 1;"));

        Assert.Equal("The two texts are the same.", cut.Find("[data-testid=text-compare-summary]").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-diff=changed], [data-diff=added], [data-diff=removed]"));
    }

    [Fact]
    public void Text_is_shown_as_text_never_as_markup()
    {
        var cut = Render<TextCompareView>(p => p
            .Add(c => c.Left, "<b>not bold</b>")
            .Add(c => c.Right, string.Empty));

        Assert.Equal("<b>not bold</b>", cut.Find("[data-testid=text-compare-left]").TextContent);
        Assert.Empty(cut.FindAll("b"));
    }
}
