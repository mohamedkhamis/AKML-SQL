using System.Text.RegularExpressions;
using AkmlSql.Web.Tests.Shell;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Review R50, UI review 2026-12-03 TA6/TV5/TA8: every class an Administration page names has a rule that is loaded on that
/// page — in the app's stylesheets or in the page's own style block. <c>akml-form-row</c> (Activity) had no rule anywhere,
/// and <c>akml-account-facts</c> / <c>akml-account-heading</c> (Team mode) lived only in the style block of Settings ›
/// Account, which is not on the page, so the filters ran on as inline text and the section heading outgrew the page title.
/// </summary>
public sealed class AdminStylesheetTests
{
    private static readonly Regex ClassAttribute = new(@"\bclass=""([^""]*)""", RegexOptions.CultureInvariant);
    private static readonly Regex StyleBlock = new(@"<style>(.*?)</style>", RegexOptions.Singleline | RegexOptions.CultureInvariant);
    private static readonly Regex ClassSelector = new(@"\.(akml-[A-Za-z0-9_-]+)", RegexOptions.CultureInvariant);

    private static string WebRoot => Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web");

    public static IEnumerable<object[]> Pages()
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(WebRoot, "Pages", "Admin"), "*.razor").OrderBy(f => f, StringComparer.Ordinal))
            yield return new object[] { Path.GetFileName(file) };
        yield return new object[] { "../../Shared/Admin/AuditTable.razor" };
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void Every_class_an_administration_page_names_has_a_rule_on_that_page(string page)
    {
        var source = File.ReadAllText(Path.GetFullPath(Path.Combine(WebRoot, "Pages", "Admin", page)));
        var defined = Directory.EnumerateFiles(Path.Combine(WebRoot, "wwwroot", "css"), "*.css", SearchOption.AllDirectories)
            .SelectMany(css => ClassSelector.Matches(File.ReadAllText(css)).Select(m => m.Groups[1].Value))
            .Concat(StyleBlock.Matches(source).SelectMany(b => ClassSelector.Matches(b.Groups[1].Value).Select(m => m.Groups[1].Value)))
            .ToHashSet(StringComparer.Ordinal);

        var used = ClassAttribute.Matches(source)
            .SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(c => c.StartsWith("akml-", StringComparison.Ordinal) && !c.Contains('@') && !c.Contains('('))
            .Distinct(StringComparer.Ordinal);

        Assert.Empty(used.Where(c => !defined.Contains(c)));
    }
}
