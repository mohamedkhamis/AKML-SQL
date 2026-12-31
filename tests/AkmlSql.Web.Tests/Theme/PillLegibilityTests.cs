using System.Globalization;
using System.Text.RegularExpressions;
using Xunit;
using static AkmlSql.Web.Tests.Theme.ControlLegibilityTests;

namespace AkmlSql.Web.Tests.Theme;

/// <summary>
/// UI test 2026-12-29, PO-3: a pill keeps its colour on a row that is hovered or selected, and that colour was chosen for a
/// panel. On the dark hover fill the grey, the blue and the red one read 4.04:1, 4.07:1 and 3.74:1.
/// </summary>
public sealed class PillLegibilityTests
{
    private static readonly string[] Kinds = ["ready", "failed", "warn", "neutral", "active"];

    /// <summary>Row, the fill it has (over the panel), the colour of its text.</summary>
    private static readonly (string Row, string Fill, string Text)[] Rows =
    [
        (".akml-table tbody tr:hover", "--akml-surface-hover", "--akml-text-primary"),
        (".akml-table tbody tr.is-selected", "--akml-surface-selectionstrong", "--akml-text-onaccent"),
        (@".akml-table tbody tr[aria-selected=""true""]", "--akml-surface-selectionstrong", "--akml-text-onaccent"),
        (".akml-agents__item:hover", "--akml-surface-hover", "--akml-text-primary"),
        (@".akml-agents__item[aria-current=""true""]", "--akml-surface-selection", "--akml-text-primary"),
    ];

    /// <summary>The colour the stylesheets, read in the order they are loaded, give a selector; the last one wins.</summary>
    private static string? Colour(string selector)
    {
        var css = string.Concat(new[] { "shell.css", "settings.css" }.Select(f => File.ReadAllText(Path.Combine(ControlLegibilityTests.Web, "wwwroot", "css", "components", f))));
        return Regex.Matches(Regex.Replace(css, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline), @"([^{}]+)\{([^{}]*)\}")
            .Where(rule => rule.Groups[1].Value.Split(',').Any(s => Regex.Replace(s.Trim(), @"\s+", " ") == selector))
            .Select(rule => Regex.Match(rule.Groups[2].Value, @"(?:^|;|\s)color\s*:\s*([^;]+)"))
            .LastOrDefault(m => m.Success)?.Groups[1].Value.Trim();
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void Every_pill_reads_at_4_5_to_1_on_a_hovered_and_on_a_selected_row(string theme)
    {
        var tokens = Tokens(theme);
        var bad = new List<string>();
        foreach (var (row, fill, text) in Rows)
            foreach (var kind in Kinds)
            {
                var pill = $".akml-pill--{kind}";
                var declared = Colour($"{row} {pill}") ?? Colour($"{row} .akml-pill") ?? Colour(pill)!;
                var colour = tokens[declared == "inherit" ? text : Regex.Match(declared, @"var\((--akml-[a-z0-9-]+)\)").Groups[1].Value];
                var under = Solid(tokens[fill], tokens["--akml-surface-panel"]);
                var ratio = Contrast(colour, under);
                if (ratio < 4.5) bad.Add($"{row} {pill}: {colour} on {under} = {ratio:F2}:1");
            }

        Assert.True(bad.Count == 0, theme + ":\n" + string.Join("\n", bad));
    }

    [Fact]
    public void A_pill_in_a_highlighted_table_row_takes_the_colour_of_the_row_in_high_contrast_too()
    {
        // The rule for every theme is as strong as high contrast's "tr:hover *" and is loaded after it: a colour of its own
        // would write CanvasText on CanvasText there.
        foreach (var (row, _, _) in Rows.Where(r => r.Row.StartsWith(".akml-table", StringComparison.Ordinal)))
            foreach (var pill in Kinds.Select(k => $".akml-pill--{k}").Append(".akml-pill"))
                Assert.Contains(Colour($"{row} {pill}"), new[] { null, "inherit" });
    }

    /// <summary>UI test 2026-12-29, WD-3: the quiet text of a row (a count, "(This session)", a code) was 4.04:1 on the dark hover fill.</summary>
    [Theory]
    [InlineData("shell.css", ".akml-list-row:hover")]
    [InlineData("shell.css", ".akml-table tbody tr:hover")]
    [InlineData("library.css", ".akml-library-node:hover")]
    [InlineData("results-grid.css", ".akml-results-row:not(.akml-results-headerrow):hover")]
    public void Quiet_text_of_a_hovered_row_takes_the_primary_colour(string file, string selector)
    {
        var css = Regex.Replace(File.ReadAllText(Path.Combine(ControlLegibilityTests.Web, "wwwroot", "css", "components", file)), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        Assert.Contains(Regex.Matches(css, @"([^{}]+)\{([^{}]*)\}"), rule =>
            rule.Groups[1].Value.Split(',').Any(s => s.Trim() == selector)
            && rule.Groups[2].Value.Contains("--akml-text-secondary: var(--akml-text-primary)", StringComparison.Ordinal));
        foreach (var theme in new[] { "light", "dark" })
        {
            var tokens = Tokens(theme);
            Assert.True(Contrast(tokens["--akml-text-primary"], Solid(tokens["--akml-surface-hover"], tokens["--akml-surface-panel"])) >= 4.5, theme);
        }
    }

    [Fact]
    public void The_rule_id_of_a_hovered_finding_takes_the_colour_of_the_row()
    {
        // The severity colours were chosen for a panel, like the pills': 3.74:1 for the red one on the dark hover fill.
        var source = File.ReadAllText(Path.Combine(ControlLegibilityTests.Web, "Shared", "ProblemsListComponent.razor"));
        Assert.Matches(@"\.akml-problems-row:hover \.akml-problems-rule \{ color: inherit; \}", source);
    }

    private static string Solid(string fill, string under)
    {
        var rgba = Regex.Match(fill, @"^rgba\((\d+), (\d+), (\d+), ([\d.]+)\)$");
        if (!rgba.Success) return fill;
        int Part(int i) => int.Parse(rgba.Groups[i].Value, CultureInfo.InvariantCulture);
        return Mix($"#{Part(1):X2}{Part(2):X2}{Part(3):X2}", under, double.Parse(rgba.Groups[4].Value, CultureInfo.InvariantCulture));
    }
}
