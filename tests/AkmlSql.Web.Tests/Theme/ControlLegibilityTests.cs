using System.Text.RegularExpressions;
using AkmlSql.Web.Tests.Shell;
using Xunit;

namespace AkmlSql.Web.Tests.Theme;

/// <summary>
/// UI review 2026-12-03 (TH1, TH3, TH5, TH9): a control can be seen and read in every theme. In the dark theme a field or a
/// button was outlined at 1.28:1 on a fill equal to its panel, a placeholder had the browser's grey (3.17:1), a disabled
/// primary button wrote grey on its blue fill (1.09:1), a Windows contrast theme blanked every highlighted control, and in
/// high contrast a string had the comment's colour. The values come from <c>docs/theme-tokens.json</c> through the generated
/// theme files, so the numbers are measured here, on what the browser is given.
/// </summary>
public sealed class ControlLegibilityTests
{
    private static string Web => Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web");

    private static Dictionary<string, string> Tokens(string theme)
    {
        var css = File.ReadAllText(Path.Combine(Web, "wwwroot", "css", "themes", theme + ".css"));
        return Regex.Matches(css, @"(--akml-[a-z0-9-]+)\s*:\s*([^;]+);").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value.Trim());
    }

    private static string ShellCss() =>
        Regex.Replace(File.ReadAllText(Path.Combine(Web, "wwwroot", "css", "components", "shell.css")), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    /// <summary>The declarations of every rule of the shell stylesheet that names <paramref name="selector"/>, in order.</summary>
    private static List<string> Rules(string selector) =>
        Regex.Matches(ShellCss(), @"([^{}]+)\{([^{}]*)\}")
            .Where(rule => rule.Groups[1].Value.Split(',').Any(s => Regex.Replace(s.Trim(), @"\s+", " ") == selector))
            .Select(rule => rule.Groups[2].Value)
            .ToList();

    /// <summary>The last value the shell stylesheet gives <paramref name="property"/> for <paramref name="selector"/>.</summary>
    private static string? Declared(string selector, string property) =>
        Rules(selector)
            .SelectMany(body => Regex.Matches(body, $@"(?:^|;|\s){Regex.Escape(property)}\s*:\s*([^;]+)").Select(m => m.Groups[1].Value.Trim()))
            .LastOrDefault();

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_control_boundary_reads_at_3_to_1_against_the_field_and_the_surfaces_around_it(string theme)
    {
        var tokens = Tokens(theme);
        Assert.True(tokens.TryGetValue("--akml-border-control", out var boundary), $"{theme}: --akml-border-control is not declared");

        foreach (var surface in new[] { "--akml-surface-input", "--akml-surface-panel", "--akml-surface-canvas" })
        {
            var ratio = Contrast(boundary!, tokens[surface]);
            Assert.True(ratio >= 3.0, $"{theme}: control boundary {boundary} on {surface} {tokens[surface]} = {ratio:F2}:1");
        }
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_placeholder_reads_at_4_5_to_1_on_a_field(string theme)
    {
        var tokens = Tokens(theme);
        Assert.True(tokens.TryGetValue("--akml-text-inputplaceholder", out var placeholder), $"{theme}: --akml-text-inputplaceholder is not declared");

        var ratio = Contrast(placeholder!, tokens["--akml-surface-input"]);
        Assert.True(ratio >= 4.5, $"{theme}: placeholder {placeholder} on the field {tokens["--akml-surface-input"]} = {ratio:F2}:1");
    }

    [Theory]
    [InlineData(".akml-input")]
    [InlineData(".akml-select")]
    [InlineData(".akml-textarea")]
    [InlineData(".akml-btn")]
    [InlineData(".akml-tool-button")]
    public void Fields_and_buttons_are_outlined_with_the_control_boundary(string selector)
    {
        Assert.Contains("var(--akml-border-control)", Declared(selector, "border") ?? string.Empty);
    }

    [Fact]
    public void Every_placeholder_takes_the_placeholder_colour_at_full_strength()
    {
        // Firefox draws a placeholder at 54% unless the opacity is stated.
        Assert.Equal("var(--akml-text-inputplaceholder)", Declared("::placeholder", "color"));
        Assert.Equal("1", Declared("::placeholder", "opacity"));
    }

    [Theory]
    [InlineData("light", ".akml-btn--primary:disabled", "--akml-accent-primary")]
    [InlineData("dark", ".akml-btn--primary:disabled", "--akml-accent-primary")]
    [InlineData("light", ".akml-btn--danger:disabled", "--akml-badge-error")]
    [InlineData("dark", ".akml-btn--danger:disabled", "--akml-badge-error")]
    public void A_disabled_filled_button_keeps_a_label_that_reads_on_its_fill(string theme, string selector, string fill)
    {
        var tokens = Tokens(theme);
        var colour = Declared(selector, "color");
        Assert.True(colour != null, $"{selector} sets no colour, so the label takes the disabled grey of a plain button");

        var token = Regex.Match(colour!, @"var\(\s*(--akml-[a-z0-9-]+)\s*\)").Groups[1].Value;
        var ratio = Contrast(tokens[token], tokens[fill]);
        Assert.True(ratio >= 4.5, $"{theme}: {selector} label {tokens[token]} on {tokens[fill]} = {ratio:F2}:1");
    }

    [Theory]
    [InlineData("light", ".akml-btn:disabled")]
    [InlineData("dark", ".akml-btn:disabled")]
    [InlineData("light", ".akml-tool-button:disabled")]
    [InlineData("dark", ".akml-tool-button:disabled")]
    public void A_disabled_button_is_dimmed_once_and_its_label_still_reads(string theme, string selector)
    {
        // TH14: the grey of disabled text and the 60% opacity together left "No database" at 2.3:1 (light) and 1.96:1 (dark).
        var tokens = Tokens(theme);
        var colour = Declared(selector, "color") is { } declared
            ? tokens[Regex.Match(declared, @"var\(\s*(--akml-[a-z0-9-]+)\s*\)").Groups[1].Value]
            : tokens["--akml-text-primary"];
        var opacity = double.Parse(Declared(selector, "opacity") ?? "1", System.Globalization.CultureInfo.InvariantCulture);
        var panel = tokens["--akml-surface-panel"];

        var ratio = Contrast(Mix(colour, panel, opacity), panel);

        Assert.True(opacity < 1, $"{selector} is not dimmed, so it looks enabled");
        Assert.True(ratio >= 4.5, $"{theme}: {selector} label {colour} at {opacity} on {panel} = {ratio:F2}:1");
    }

    [Fact]
    public void A_windows_contrast_theme_does_not_blank_the_highlighted_controls()
    {
        // The high-contrast theme shows a highlighted control as Canvas text on a CanvasText fill. Under forced colours the
        // browser paints a Canvas backplate behind text, which hides exactly that text, unless the adjustment is off.
        var block = Regex.Match(ShellCss(), @"@media\s*\(forced-colors:\s*active\)\s*\{(?<body>(?:[^{}]|\{[^{}]*\})*)\}");
        Assert.True(block.Success, "shell.css has no @media (forced-colors: active) block");

        var rule = Regex.Match(block.Groups["body"].Value, @"\[data-akml-theme=""high-contrast""\]\s*\{([^{}]*)\}");
        Assert.True(rule.Success, "the forced-colours block has no rule for the high-contrast theme");
        Assert.Matches(@"forced-color-adjust\s*:\s*none", rule.Groups[1].Value);
    }

    [Fact]
    public void In_high_contrast_an_open_dialog_leaves_the_page_visible_behind_it()
    {
        // TH8 (owner's choice 2026-12-03): the backdrop was the opaque system colour Canvas, so a dialog floated on an empty
        // page. It stays in system colours, but lets the page show through.
        var scrim = Tokens("high-contrast")["--akml-surface-scrim"];

        Assert.Matches(@"^color-mix\(in srgb,\s*Canvas\s+\d{1,2}%,\s*transparent\)$", scrim);
    }

    [Theory]
    [InlineData(".akml-table tbody tr:hover")]
    [InlineData(@".akml-table tbody tr[aria-selected=""true""]")]
    [InlineData(".akml-list-row:hover")]
    public void In_high_contrast_a_field_in_a_highlighted_row_keeps_its_own_text_colour(string row)
    {
        // R47: the highlighted row turns every descendant's text Canvas, but a select or input keeps its Field fill, so its
        // value read white on white. A field in such a row is written in the primary text colour.
        foreach (var field in new[] { "select", "option", "input", "textarea" })
            Assert.Equal("var(--akml-text-primary)", Declared($@"[data-akml-theme=""high-contrast""] {row} {field}", "color"));
    }

    [Fact]
    public void A_button_marked_busy_with_aria_disabled_looks_and_acts_disabled()
    {
        // A busy Save keeps focus by using aria-disabled instead of disabled; it must still read as disabled and take no click.
        const string busy = @".akml-btn[aria-disabled=""true""]";

        Assert.Equal(Declared(".akml-btn:disabled", "opacity"), Declared(busy, "opacity"));
        Assert.Equal("none", Declared(busy, "pointer-events"));
    }

    [Fact]
    public void In_high_contrast_a_field_error_is_marked_by_more_than_its_colour()
    {
        // In high contrast the danger text colour is CanvasText, the same as every other text; the message needs a mark.
        var border = Declared(@"[data-akml-theme=""high-contrast""] .akml-field-error", "border-left");

        Assert.NotNull(border);
        Assert.Contains("solid", border);
    }

    [Fact]
    public void The_style_picker_has_a_control_edge_and_the_notice_icon_keeps_its_width()
    {
        // EG6: a select's edge is a control boundary (3:1), not the faint divider. EG8/TH12: in a narrow row the notice's
        // "i" was squeezed to 5 px.
        static string Rule(string file, string selector)
        {
            var text = File.ReadAllText(Path.Combine(Web, "Shared", file));
            return Regex.Match(text, Regex.Escape(selector) + @"\s*\{([^{}]*)\}").Groups[1].Value;
        }

        Assert.Contains("var(--akml-border-control)", Rule("ProfilePickerComponent.razor", ".akml-profile-select"));
        Assert.Matches(@"flex\s*:\s*0 0 16px", Rule("CapabilityNotice.razor", ".akml-capability-notice-icon"));
    }

    [Fact]
    public void The_history_pickers_are_capped_and_have_a_control_edge()
    {
        // Final check 2026-12-03, D1: the user picker grew to a long display name (606 px) and /history scrolled sideways
        // at 800 px. EG6: a select's edge is a control boundary.
        var text = File.ReadAllText(Path.Combine(Web, "Pages", "History.razor"));
        var rule = Regex.Match(text, @"\.akml-hist-select\s*\{([^{}]*)\}").Groups[1].Value;

        Assert.Matches(@"max-width\s*:", rule);
        Assert.Contains("var(--akml-border-control)", rule);
    }

    [Fact]
    public void In_high_contrast_a_string_and_a_number_do_not_look_like_a_comment()
    {
        var tokens = Tokens("high-contrast");

        Assert.NotEqual(tokens["--akml-syntax-comment"], tokens["--akml-syntax-string"]);
        Assert.NotEqual(tokens["--akml-syntax-comment"], tokens["--akml-syntax-number"]);
    }

    /// <summary><paramref name="top"/> drawn at <paramref name="opacity"/> over <paramref name="under"/>.</summary>
    private static string Mix(string top, string under, double opacity)
    {
        int Channel(int i) => (int)Math.Round(
            Convert.ToInt32(top.Substring(1 + 2 * i, 2), 16) * opacity + Convert.ToInt32(under.Substring(1 + 2 * i, 2), 16) * (1 - opacity));
        return $"#{Channel(0):X2}{Channel(1):X2}{Channel(2):X2}";
    }

    private static double Contrast(string a, string b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        Assert.Matches("^#[0-9a-fA-F]{6}$", hex);
        double Channel(int i)
        {
            var v = Convert.ToInt32(hex.Substring(1 + 2 * i, 2), 16) / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(1) + 0.0722 * Channel(2);
    }
}
