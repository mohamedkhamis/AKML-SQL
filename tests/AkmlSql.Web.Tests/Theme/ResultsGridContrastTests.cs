using System.Text.RegularExpressions;
using AkmlSql.Web.Tests.Shell;
using Xunit;

namespace AkmlSql.Web.Tests.Theme;

/// <summary>
/// UI test 2026-12-29 (VA-6, VA-7): the results grid's delete mark was white on almost white in a selected row header of the high
/// contrast theme, and black on black under the pointer; the results of the last run faded below 4.5:1 while a query ran.
/// </summary>
public sealed class ResultsGridContrastTests
{
    private const string HighContrast = "[data-akml-theme=\"high-contrast\"] ";

    private static string Css => Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web", "wwwroot", "css");

    private static Dictionary<string, string> Tokens(string theme) =>
        Regex.Matches(File.ReadAllText(Path.Combine(Css, "themes", theme + ".css")), @"(--akml-[a-z0-9-]+)\s*:\s*([^;]+);")
            .ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim());

    /// <summary>The value the last rule for exactly <paramref name="selector"/> gives <paramref name="property"/>.</summary>
    private static string? Declared(string selector, string property)
    {
        var css = Regex.Replace(File.ReadAllText(Path.Combine(Css, "components", "results-grid.css")), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}")
            .Where(rule => rule.Groups[1].Value.Split(',').Any(s => Regex.Replace(s.Trim(), @"\s+", " ") == selector))
            .SelectMany(rule => Regex.Matches(rule.Groups[2].Value, $@"(?:^|;|\s){Regex.Escape(property)}\s*:\s*([^;]+)").Select(m => m.Groups[1].Value.Trim()))
            .LastOrDefault();
    }

    private static string Token(string? value) => Regex.Match(value ?? string.Empty, @"--akml-[a-z0-9-]+").Value;

    /// <summary>High contrast has two colours, the text's and the canvas': the mark takes the one its button does not have.</summary>
    [Theory]
    [InlineData(".akml-rowmarker-btn:hover")]
    [InlineData(".akml-cell-selected .akml-rowmarker-btn")]
    [InlineData(".akml-cell-selected .akml-rowmarker-btn:hover")]
    public void In_high_contrast_the_delete_mark_stands_out_from_its_button(string state)
    {
        var tokens = Tokens("high-contrast");
        var colour = tokens.GetValueOrDefault(Token(Declared(HighContrast + state, "color")));
        var fill = tokens.GetValueOrDefault(Token(Declared(HighContrast + state, "background-color")));

        Assert.Equal(new[] { "Canvas", "CanvasText" }, new[] { colour, fill }.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void The_rows_of_the_last_run_stay_readable_while_a_query_runs(string theme)
    {
        Assert.Null(Declared(".akml-results-stale", "opacity"));
        var tokens = Tokens(theme);
        var colour = tokens.GetValueOrDefault(Token(Declared(".akml-results-stale .akml-results-grid", "color")));

        Assert.NotNull(colour);
        foreach (var surface in new[] { "--akml-surface-canvas", "--akml-surface-panel" })
        {
            var ratio = ControlLegibilityTests.Contrast(colour!, tokens[surface]);
            Assert.True(ratio >= 4.5, $"{theme}: {colour} on {surface} {tokens[surface]} = {ratio:F2}:1");
        }
    }
}
