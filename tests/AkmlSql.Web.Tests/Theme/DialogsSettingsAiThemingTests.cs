using System.Text.RegularExpressions;
using AkmlSql.Web.Tests.Shell;
using Xunit;

namespace AkmlSql.Web.Tests.Theme;

/// <summary>
/// UI review 2026-12-03 — the stylesheets of the AI panel, the Problems list, the Refactor preview, Settings, Format
/// styles and the top navigation, read as the browser gets them:
/// <list type="bullet">
/// <item>TH4 / IT8: text is never written in a status FILL colour (#ea580c read 3.2–3.6:1 in light); the StatusText
/// tokens are the readable ones.</item>
/// <item>PS2 / TH2 / TH6: in high contrast a hovered or selected row is filled with CanvasText, so its text must take
/// --akml-text-onaccent, as the Settings navigation does (black on black before).</item>
/// <item>IT2: the Refactor preview's two panes share the dialog; a 1fr track grew to its longest line.</item>
/// <item>TH7: a link inside a sentence is underlined, not told apart by colour alone (axe link-in-text-block).</item>
/// <item>Controls draw their boundary with --akml-border-control and placeholders use --akml-text-inputplaceholder.</item>
/// </list>
/// </summary>
public sealed class DialogsSettingsAiThemingTests
{
    private static string Web => Path.Combine(IconSpriteCoverageTests.RepoRoot(), "src", "AkmlSql.Web");

    private static string Css(string relativePath)
    {
        var text = File.ReadAllText(Path.Combine(Web, relativePath));
        if (relativePath.EndsWith(".razor", StringComparison.Ordinal))
        {
            var start = text.IndexOf("<style>", StringComparison.Ordinal);
            var end = text.IndexOf("</style>", StringComparison.Ordinal);
            text = start < 0 ? string.Empty : text.Substring(start + 7, end - start - 7);
        }
        return Regex.Replace(text, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
    }

    /// <summary>(selector list, declarations) of every rule; nested @media blocks are flattened.</summary>
    private static List<(string Selector, string Body)> Rules(string css) =>
        Regex.Matches(css.Replace("@@media", "@media"), @"([^{}]+)\{([^{}]*)\}")
            .Select(m => (Regex.Replace(m.Groups[1].Value.Trim(), @"\s+", " "), m.Groups[2].Value))
            .ToList();

    private static bool SetsColour(string body, string token) =>
        Regex.IsMatch(body, $@"(?<![-\w])color\s*:\s*var\({Regex.Escape(token)}\)");

    /// <summary>True when one rule names every selector in <paramref name="selectors"/> and sets the text colour to the token.</summary>
    private static bool Covered(string css, string token, params string[] selectors) =>
        selectors.All(selector => Rules(css).Any(r =>
            r.Selector.Split(',').Select(s => s.Trim()).Contains(selector) && SetsColour(r.Body, token)));

    public static TheoryData<string> TextFiles => new()
    {
        "Shared/AiChatPanel.razor",
        "Shared/AiPanel.razor",
        "Shared/ProblemsListComponent.razor",
        "Shared/RefactorPreviewPanel.razor",
        "Shared/Settings/DiagnosticsSection.razor",
        "Pages/Styles.razor",
    };

    [Theory]
    [MemberData(nameof(TextFiles))]
    public void Text_is_never_written_in_a_status_fill_colour(string file)
    {
        var offenders = Rules(Css(file))
            .Where(r => Regex.IsMatch(r.Body, @"(?<![-\w])color\s*:\s*var\(--akml-status-(warning|danger|success)\)"))
            .Select(r => r.Selector)
            .ToList();
        Assert.True(offenders.Count == 0, $"{file}: text in a status fill colour: {string.Join(" | ", offenders)}");
    }

    [Fact]
    public void Format_styles_selected_and_hovered_rows_invert_their_text_in_high_contrast()
    {
        var css = Css("Pages/Styles.razor");
        const string hc = "[data-akml-theme=\"high-contrast\"] ";
        Assert.True(Covered(css, "--akml-text-onaccent",
            hc + ".akml-styles-row.selected", hc + ".akml-styles-row:hover",
            hc + ".akml-styles-page.selected", hc + ".akml-styles-page:hover"));
    }

    [Fact]
    public void The_selected_and_hovered_AI_agent_inverts_its_name_meta_and_pills_in_high_contrast()
    {
        var css = Css("wwwroot/css/components/settings.css");
        const string hc = "[data-akml-theme=\"high-contrast\"] ";
        Assert.True(Covered(css, "--akml-text-onaccent",
            hc + ".akml-agents__item:hover", hc + ".akml-agents__item[aria-current=\"true\"]",
            hc + ".akml-agents__item:hover *", hc + ".akml-agents__item[aria-current=\"true\"] *"));
    }

    [Fact]
    public void The_chosen_and_hovered_AI_template_inverts_its_name_in_high_contrast()
    {
        // UI test 2026-12-29 (AI-2): CanvasText on CanvasText, a black pill without a word.
        var css = Css("wwwroot/css/components/settings.css");
        const string hc = "[data-akml-theme=\"high-contrast\"] ";
        Assert.True(Covered(css, "--akml-text-onaccent",
            hc + ".akml-agents__template:hover", hc + ".akml-agents__template.is-on",
            hc + ".akml-agents__template:hover *", hc + ".akml-agents__template.is-on *"));
    }

    [Fact]
    public void A_hovered_finding_inverts_its_text_in_high_contrast()
    {
        // The browser check measured the hovered warning's rule id at 1:1 (CanvasText on CanvasText).
        const string hc = "[data-akml-theme=\"high-contrast\"] ";
        Assert.True(Covered(Css("Shared/ProblemsListComponent.razor"), "--akml-text-onaccent",
            hc + ".akml-problems-row:hover", hc + ".akml-problems-row:hover *"));
    }

    [Fact]
    public void A_hovered_or_selected_AI_agent_writes_its_meta_and_quiet_pills_in_the_primary_text_colour()
    {
        // Dark: the secondary text and the link blue on the hover fill (#334155) read 4.04:1 and 4.07:1.
        var css = Css("wwwroot/css/components/settings.css");
        Assert.True(Covered(css, "--akml-text-primary",
            ".akml-agents__item:hover .akml-agents__meta", ".akml-agents__item[aria-current=\"true\"] .akml-agents__meta",
            ".akml-agents__item:hover .akml-pill--neutral", ".akml-agents__item[aria-current=\"true\"] .akml-pill--neutral",
            ".akml-agents__item:hover .akml-pill--active", ".akml-agents__item[aria-current=\"true\"] .akml-pill--active"));
    }

    [Fact]
    public void A_hovered_nav_link_inverts_its_text_in_high_contrast_and_keeps_readable_text_elsewhere()
    {
        var css = Css("Shared/NavMenu.razor");
        Assert.True(Covered(css, "--akml-text-onaccent", "[data-akml-theme=\"high-contrast\"] .akml-nav-link:hover"));
        // The link blue on the hover fill read 4.07:1 in dark and 3.77:1 (LinkText on CanvasText) in high contrast.
        var hover = Rules(css).Single(r => r.Selector == ".akml-nav-link:hover").Body;
        Assert.False(SetsColour(hover, "--akml-text-link"));
    }

    [Fact]
    public void The_refactor_preview_panes_share_the_dialog_whatever_the_line_length()
    {
        var diff = Rules(Css("Shared/RefactorPreviewPanel.razor")).Single(r => r.Selector == ".akml-rpv-diff").Body;
        Assert.Matches(@"grid-template-columns\s*:\s*minmax\(0,\s*1fr\)\s+minmax\(0,\s*1fr\)", diff);
    }

    [Theory]
    [InlineData("Shared/AiPanel.razor", ".akml-ai-panel .akml-empty a")]
    [InlineData("Shared/AiChatPanel.razor", ".akml-chat .akml-empty a")]
    public void A_link_in_the_empty_state_sentence_is_underlined(string file, string selector)
    {
        var rule = Rules(Css(file)).Single(r => r.Selector.Split(',').Select(s => s.Trim()).Contains(selector));
        Assert.Matches(@"text-decoration\s*:\s*underline", rule.Body);
    }

    [Theory]
    [InlineData("Shared/AiAgentSelector.razor", ".akml-chat-agent-select")]
    [InlineData("Pages/Styles.razor", ".akml-option-control select")]
    [InlineData("Pages/Styles.razor", ".akml-preview-input")]
    public void Controls_draw_their_boundary_with_the_control_border_token(string file, string selector)
    {
        var bodies = Rules(Css(file)).Where(r => r.Selector.Split(',').Select(s => s.Trim()).Contains(selector)).Select(r => r.Body).ToList();
        Assert.NotEmpty(bodies);
        Assert.Contains(bodies, b => Regex.IsMatch(b, @"(?<![-\w])border\s*:[^;]*var\(--akml-border-control\)"));
        Assert.DoesNotContain(bodies, b => Regex.IsMatch(b, @"(?<![-\w])border\s*:[^;]*var\(--akml-border-default\)"));
    }

    [Fact]
    public void The_preview_input_placeholder_uses_the_input_placeholder_token()
    {
        Assert.True(Covered(Css("Pages/Styles.razor"), "--akml-text-inputplaceholder", ".akml-preview-input::placeholder"));
    }
}
