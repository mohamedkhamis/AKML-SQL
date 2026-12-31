using System.Text.RegularExpressions;
using AkmlSql.Web.Tests.Shell;
using Xunit;

namespace AkmlSql.Web.Tests.Theme;

/// <summary>
/// UI test 2026-12-29, CN-18: a SQL Server that is away answers with about 380 characters. Three such messages ran out of the
/// window at the top, where one could not be dismissed, and pushed the Connect to database dialog away. The area has a limit
/// now, and a message that does not fit scrolls while its Dismiss button stays in place. The browser measures the result; this
/// keeps the rules it depends on.
/// </summary>
public sealed class ToastLayoutTests
{
    private static readonly string Css = Regex.Replace(
        File.ReadAllText(Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web", "wwwroot", "css", "components", "shell.css")),
        @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    /// <summary>The declarations of the rule with exactly this selector inside <paramref name="css"/>.</summary>
    private static string Rule(string css, string selector)
    {
        var rule = Regex.Match(css, @"(?<=^|[{}])\s*" + Regex.Escape(selector) + @"\s*\{([^{}]*)\}");
        Assert.True(rule.Success, $"shell.css has no rule for {selector}");
        return rule.Groups[1].Value;
    }

    private static string Narrow()
    {
        var at = Css.IndexOf("@media (max-width: 1247.98px)", StringComparison.Ordinal);
        Assert.True(at >= 0, "shell.css has no rules for a window too narrow to show the messages beside the dialog");
        return Css[at..];
    }

    [Fact]
    public void The_messages_never_grow_out_of_the_window()
    {
        Assert.Matches(@"max-height:\s*calc\(100vh - 40px", Rule(Css, ".akml-toast-stack"));
        // CN-5: above the grid's Discard and Apply while they are under it (js/akml-toasts.js says by how much).
        Assert.Matches(@"bottom:\s*calc\(40px \+ var\(--akml-toast-lift, 0px\)\)", Rule(Css, ".akml-toast-stack"));
        Assert.Matches(@"max-height:[^;]*var\(--akml-toast-lift, 0px\)", Rule(Css, ".akml-toast-stack"));

        var message = Rule(Css, ".akml-toast");
        Assert.Matches(@"overflow-y:\s*auto", message);
        Assert.Matches(@"flex:\s*0 1 auto", message);          // the long ones give way
        Assert.Matches(@"min-height:\s*\d+px", message);        // never below its first line and its button
        Assert.Matches(@"position:\s*sticky", Rule(Css, ".akml-toast > .akml-btn"));
    }

    [Fact]
    public void Above_the_Connect_dialog_they_leave_it_most_of_the_window() =>
        Assert.Matches(@"max-height:\s*max\(30vh, \d+px\)", Rule(Narrow(), "body:has(.akml-connmgr-panel) .akml-toast-stack"));
}
