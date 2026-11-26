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
