using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Xunit;

namespace AkmlSql.Web.Tests.Results;

/// <summary>
/// UI review 2026-12-03 (IT6, TH4) — each row of the Problems list is a tab stop, and Enter on it goes to its line as a
/// click does; the keys of its own buttons stay theirs. A warning's rule id is written in the readable warning
/// text colour, not the warning fill (3.56:1 in light).
/// </summary>
public sealed class ProblemsListKeyboardTests : BunitContext
{
    private static CodeAnalysisResponse Findings(params CodeIssueInfo[] issues) => new() { Issues = issues };

    private static readonly CodeIssueInfo Warning = new() { RuleId = "ST003", Message = "Old-style join", Line = 2, Column = 9, Severity = 2 };

    [Fact]
    public void A_finding_row_is_a_tab_stop_with_a_name()
    {
        var cut = Render<ProblemsListComponent>(p => p.Add(c => c.Findings, Findings(Warning)));

        var row = cut.Find("[data-testid=problem-item]");
        Assert.Equal("0", row.GetAttribute("tabindex"));
        Assert.Contains("ST003", row.GetAttribute("aria-label"));
        Assert.Contains("line 2", row.GetAttribute("aria-label"));
    }

    [Fact]
    public void Enter_on_a_finding_row_goes_to_its_line()
    {
        ProblemsListComponent.IssueLocation? target = null;
        var cut = Render<ProblemsListComponent>(p => p
            .Add(c => c.Findings, Findings(Warning))
            .Add(c => c.OnJumpToIssue, location => target = location));

        cut.Find("[data-testid=problem-item]").KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(new ProblemsListComponent.IssueLocation(2, 9, "ST003"), target);
    }

    [Fact]
    public void Other_keys_on_a_row_do_nothing()
    {
        ProblemsListComponent.IssueLocation? target = null;
        var cut = Render<ProblemsListComponent>(p => p
            .Add(c => c.Findings, Findings(Warning))
            .Add(c => c.OnJumpToIssue, location => target = location));

        cut.Find("[data-testid=problem-item]").KeyDown(new KeyboardEventArgs { Key = "a" });
        cut.Find("[data-testid=problem-item]").KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = true });

        Assert.Null(target);
    }

    [Fact]
    public void The_keys_of_a_rows_own_buttons_do_not_reach_the_row()
    {
        var cut = Render<ProblemsListComponent>(p => p.Add(c => c.Findings, Findings(Warning)));

        foreach (var button in cut.FindAll("[data-testid=problem-item] button"))
            Assert.Contains("blazor:onkeydown:stoppropagation", button.OuterHtml, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_execution_error_row_is_a_tab_stop_and_Enter_goes_to_it()
    {
        var run = new ExecuteQueryResult
        {
            Status = ExecuteStatus.Error,
            MessageDetails = new[] { new ExecuteMessageDto { Kind = ExecuteMessageKind.Error, SqlState = "42601", Text = "syntax error", Severity = 16, Line = 1, Column = 3 } },
        };
        AkmlSql.Web.Services.DocumentPosition? target = null;
        var cut = Render<ProblemsListComponent>(p => p
            .Add(c => c.ExecutionResult, run)
            .Add(c => c.OnJumpToPosition, position => target = position));

        var row = cut.Find("[data-testid=problem-execution]");
        Assert.Equal("0", row.GetAttribute("tabindex"));
        row.KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(new AkmlSql.Web.Services.DocumentPosition(1, 3), target);
    }

    [Fact]
    public void A_warning_rule_id_uses_the_warning_text_colour()
    {
        var cut = Render<ProblemsListComponent>(p => p.Add(c => c.Findings, Findings(Warning)));

        var css = cut.Find("style").TextContent;
        Assert.Contains(".akml-severity-warning .akml-problems-rule { color: var(--akml-statustext-warning);", css);
        Assert.DoesNotContain("color: var(--akml-status-warning)", css);
    }
}
