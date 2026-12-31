using System.Globalization;
using System.Text.RegularExpressions;
using AkmlSql.Web.Tests.Shell;
using Xunit;

namespace AkmlSql.Web.Tests.Theme;

/// <summary>
/// UI test 2026-12-29 (AI-19): the small text on the bubbles of the chat reads at 4.5:1. "You" was the link blue on the blue bubble
/// (4.23:1 in light), the agent's name the secondary grey on the grey one (4.03:1 in dark), and "Copied" the same grey at 80%.
/// </summary>
public sealed class AiChatContrastTests
{
    private static string Web => Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web");

    private static string Style(string file)
    {
        var text = File.ReadAllText(Path.Combine(Web, "Shared", file));
        var style = Regex.Match(text, "<style>(.*?)</style>", RegexOptions.Singleline).Groups[1].Value;
        return Regex.Replace(style, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
    }

    /// <summary>The declarations of the rules for exactly this selector.</summary>
    private static string Rule(string file, string selector) =>
        string.Join(";", Regex.Matches(Style(file), @"([^{}]+)\{([^{}]*)\}")
            .Where(m => m.Groups[1].Value.Split(',').Any(s => Regex.Replace(s.Trim(), @"\s+", " ") == selector))
            .Select(m => m.Groups[2].Value));

    private static string? Token(string body, string property)
    {
        var match = Regex.Match(body, $@"(?<![-\w]){property}\s*:\s*var\((--akml-[a-z0-9-]+)\)");
        return match.Success ? match.Groups[1].Value : null;
    }

    [Theory]
    [InlineData("light", "user", ".akml-chat-role-label")]
    [InlineData("dark", "user", ".akml-chat-role-label")]
    [InlineData("light", "assistant", ".akml-chat-role-label")]
    [InlineData("dark", "assistant", ".akml-chat-role-label")]
    [InlineData("light", "user", ".akml-chat-copy")]
    [InlineData("dark", "user", ".akml-chat-copy")]
    [InlineData("light", "assistant", ".akml-chat-copy")]
    [InlineData("dark", "assistant", ".akml-chat-copy")]
    [InlineData("light", "assistant", ".akml-chat-incomplete")]
    [InlineData("dark", "assistant", ".akml-chat-incomplete")]
    public void Small_text_on_a_bubble_reads(string theme, string role, string selector)
    {
        const string file = "AiChatPanel.razor";
        var css = File.ReadAllText(Path.Combine(Web, "wwwroot", "css", "themes", theme + ".css"));
        string Value(string token) => Regex.Match(css, Regex.Escape(token) + @"\s*:\s*(#[0-9a-fA-F]{6})").Groups[1].Value;

        var body = Rule(file, selector);
        var own = selector == ".akml-chat-role-label" ? Token(Rule(file, $".akml-chat-role-{role} .akml-chat-role-label > span"), "color") : null;
        var opacity = Regex.Match(body, @"(?<![-\w])opacity\s*:\s*([0-9.]+)") is { Success: true } o
            ? double.Parse(o.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
        var bubble = Value(Token(Rule(file, ".akml-chat-role-" + role), "background-color")!);
        var colour = Value(own ?? Token(body, "color")!);

        var ratio = Contrast(colour, bubble, opacity);
        Assert.True(ratio >= 4.5, $"{theme}: {selector} {colour} at {opacity} on the {role} bubble {bubble} = {ratio:F2}:1");
    }

    [Theory]
    [InlineData("AiChatPanel.razor", ".akml-chat-copy", "")]
    [InlineData("AiChatPanel.razor", ".akml-chat-starter", ":not(:disabled)")]
    [InlineData("ChatMessageView.razor", ".akml-chat-code-action", "")]
    public void The_label_of_a_button_under_the_pointer_reads(string file, string selector, string when)
    {
        foreach (var theme in new[] { "light", "dark" })
        {
            var css = File.ReadAllText(Path.Combine(Web, "wwwroot", "css", "themes", theme + ".css"));
            string Value(string token) => Regex.Match(css, Regex.Escape(token) + @"\s*:\s*(#[0-9a-fA-F]{6})").Groups[1].Value;
            var hover = Rule(file, selector + ":hover" + when);
            var colour = Value(Token(hover, "color") ?? Token(Rule(file, selector), "color")!);
            var ratio = Contrast(colour, Value(Token(hover, "background-color")!), 1);
            Assert.True(ratio >= 4.5, $"{theme}: {selector} under the pointer = {ratio:F2}:1");
        }
    }

    [Theory]
    [InlineData("AiChatPanel.razor", ".akml-chat-copy")]
    [InlineData("AiChatPanel.razor", ".akml-chat-starter")]
    [InlineData("ChatMessageView.razor", ".akml-chat-code-action")]
    public void In_high_contrast_the_button_under_the_pointer_keeps_a_label_that_reads(string file, string selector)
    {
        // The hover fill is CanvasText there, the colour of the label itself.
        var rule = Regex.Matches(Style(file), @"([^{}]+)\{([^{}]*)\}")
            .FirstOrDefault(m => m.Groups[1].Value.Contains($@"[data-akml-theme=""high-contrast""] {selector}:hover", StringComparison.Ordinal));
        Assert.True(rule != null, $"{file}: no high-contrast rule for {selector}:hover");
        Assert.Equal("--akml-text-onaccent", Token(rule!.Groups[2].Value, "color"));
    }

    private static double Contrast(string top, string under, double opacity)
    {
        double[] Rgb(string hex) => Enumerable.Range(0, 3).Select(i => (double)Convert.ToInt32(hex.Substring(1 + 2 * i, 2), 16)).ToArray();
        double Luminance(double[] c)
        {
            var l = c.Select(v => v / 255).Select(v => v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4)).ToArray();
            return 0.2126 * l[0] + 0.7152 * l[1] + 0.0722 * l[2];
        }
        var back = Rgb(under);
        var seen = Luminance(Rgb(top).Select((v, i) => v * opacity + back[i] * (1 - opacity)).ToArray());
        var behind = Luminance(back);
        return (Math.Max(seen, behind) + 0.05) / (Math.Min(seen, behind) + 0.05);
    }
}
