using System.Text.RegularExpressions;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// UI test 2026-12-29, VA-4: the same thing has the same words on every page. Read from the source, so that a new page is held
/// to it too.
/// </summary>
public sealed class SiblingPagesTests
{
    private static string Web => Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web");

    internal static IEnumerable<(string File, string Text)> Razor() =>
        new[] { "Pages", "Shared" }.SelectMany(folder => Directory.EnumerateFiles(Path.Combine(Web, folder), "*.razor", SearchOption.AllDirectories))
            .Select(file => (Path.GetFileName(file), File.ReadAllText(file)));

    [Fact]
    public void Every_tab_title_names_the_page_first_and_the_product_last()
    {
        var titles = Razor().SelectMany(page => Regex.Matches(page.Text, "<PageTitle>(.*?)</PageTitle>", RegexOptions.Singleline).Select(m => (page.File, Title: m.Groups[1].Value.Trim()))).ToArray();

        Assert.True(titles.Length >= 9, "The pages were not found.");
        // The editor writes its own, below; a page that shows nothing but a refused browser store has the product's name alone.
        var wrong = titles.Where(t => t.Title != "AKML SQL" && !t.Title.Contains("EditorDocument.TitleFor") && !t.Title.EndsWith(" — AKML SQL")).ToArray();
        Assert.True(wrong.Length == 0, string.Join(Environment.NewLine, wrong));
        Assert.EndsWith(" — AKML SQL", AkmlSql.Web.Services.EditorDocument.TitleFor("SQLQuery1", false, null, null));
        Assert.Contains("<title>AKML SQL</title>", File.ReadAllText(Path.Combine(Web, "wwwroot", "index.html")));   // until the first page is there
    }

    /// <summary>The menu of the schema tree has words only, as every menu.</summary>
    [Fact]
    public void Every_refresh_button_has_its_icon()
    {
        var buttons = Razor().SelectMany(page => Regex.Matches(page.Text, @"<button\b(?:(?!</button>).)*?>\s*(<Icon Name=""refresh-cw""[^>]*/>)?\s*(?:<span>)?Refresh(?:</span>)?\s*</button>", RegexOptions.Singleline)
            .Where(m => !m.Value.Contains("menuitem")).Select(m => (page.File, Icon: m.Groups[1].Success))).ToArray();

        Assert.True(buttons.Length >= 7, "The buttons were not found.");
        Assert.All(buttons, b => Assert.True(b.Icon, b.File));
    }

    /// <summary>Rename and Delete always ask first, so their label ends in "…", as in the menus. The button in the dialog itself does not.</summary>
    [Fact]
    public void A_button_that_asks_before_it_deletes_or_renames_says_so()
    {
        var wrong = Razor().SelectMany(page => Regex.Matches(page.Text, @"data-testid=""([a-z-]+)""[^<]*>(Delete|Rename|Edit)</button>").Select(m => (page.File, Id: m.Groups[1].Value, Label: m.Groups[2].Value)))
            .Where(b => !b.Id.EndsWith("-confirm") && b.Id != "ai-agent-edit").ToArray();   // the agent's form opens in the page

        Assert.True(wrong.Length == 0, string.Join(Environment.NewLine, wrong));
    }
}
