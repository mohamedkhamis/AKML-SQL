using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T101, T111, web-ui.md §7, ipc-team.md §5): a script refused before anything ran — Error, no result sets, every
/// error line one of the refusal texts — opens the Messages tab and the status bar says "Not run: permission". A server error,
/// or a refusal next to real results, is not mistaken for one.
/// </summary>
public sealed class RefusalStatusTests
{
    private static ExecuteQueryResult Refused(params string[] texts) => new()
    {
        Status = ExecuteStatus.Error,
        ErrorMessage = texts.FirstOrDefault(),
        ResultSets = Array.Empty<ExecuteResultSet>(),
        MessageDetails = texts.Select((t, i) => new ExecuteMessageDto { Kind = ExecuteMessageKind.Error, Text = t, Line = i + 1 }).ToArray(),
    };

    private static readonly string UpdateRefusal = StatementRefusalTexts.MissingPermission(3, "UPDATE", StatementClasses.Data);

    [Fact]
    public void A_refused_script_opens_messages_and_the_status_says_not_run_permission()
    {
        var result = Refused(UpdateRefusal, StatementRefusalTexts.MissingPermission(5, "EXEC", StatementClasses.Procedures));

        Assert.Equal(ResultsPaneComponent.MessagesTab, ResultsPaneComponent.TabFor(result));
        Assert.Equal("Not run: permission", RunSnapshot.Of(result).Outcome);

        var status = new WorkspaceStatus();
        status.Show(RunSnapshot.Of(result));
        Assert.Equal("Not run: permission", status.Outcome);
        status.Begin();
        status.Complete(result);
        Assert.Equal("Not run: permission", status.Outcome);
    }

    [Fact]
    public void An_unreadable_script_counts_as_a_refusal_and_says_syntax_error()
    {
        // Live QA cycle 2 (M2): a typo is a syntax problem, not a permission one; the engine names the line and the error.
        var typo = Refused(StatementRefusalTexts.SyntaxError(1, 7, "Incorrect syntax near 'FRM'."));
        Assert.True(StatementRefusalTexts.IsRefusal(typo));
        Assert.Equal("Not run: syntax error", RunSnapshot.Of(typo).Outcome);
        Assert.Equal("Line 1, column 7: Incorrect syntax near 'FRM'. AKML could not read this script to check it. Nothing in the script was run.",
            typo.MessageDetails![0].Text);

        // An older engine's text still counts, and reads the same way.
        Assert.True(StatementRefusalTexts.IsRefusal(Refused(StatementRefusalTexts.Unclassifiable)));
        Assert.Equal("Not run: syntax error", RunSnapshot.Of(Refused(StatementRefusalTexts.Unclassifiable)).Outcome);
    }

    [Fact]
    public void A_server_error_or_results_beside_it_are_not_a_refusal()
    {
        var serverError = Refused("Invalid object name 'dbo.Nope'.");
        var withResults = Refused(UpdateRefusal);
        withResults.ResultSets = new[] { new ExecuteResultSet() };

        Assert.Null(RunSnapshot.Of(serverError).Outcome);
        Assert.False(StatementRefusalTexts.IsRefusal(serverError));
        Assert.False(StatementRefusalTexts.IsRefusal(withResults));
        Assert.Equal(ResultsPaneComponent.MessagesTab, ResultsPaneComponent.TabFor(serverError));
    }

    [Fact]
    public void A_successful_run_with_sets_opens_results()
    {
        var ok = new ExecuteQueryResult { Status = ExecuteStatus.Ok, ResultSets = new[] { new ExecuteResultSet() } };

        Assert.Equal(ResultsPaneComponent.ResultsTab, ResultsPaneComponent.TabFor(ok));
        Assert.Null(RunSnapshot.Of(ok).Outcome);
    }
}
