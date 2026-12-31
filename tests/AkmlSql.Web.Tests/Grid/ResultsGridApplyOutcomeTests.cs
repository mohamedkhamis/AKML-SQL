using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Grid;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Xunit;
using static AkmlSql.Web.Tests.Grid.GridTestHost;

namespace AkmlSql.Web.Tests.Grid;

/// <summary>
/// UI test 2026-12-29. GR-6: an Apply whose answer was lost said "Nothing was saved" and could be pressed again, which added its new
/// rows twice. GR-7: an Apply the engine did not run, because it had been restarted and forgot the connection, lost the pending edits.
/// </summary>
public sealed class ResultsGridApplyOutcomeTests : IDisposable
{
    private readonly GridTestHost _host = new();
    private readonly List<GridApplyFailure> _failures = new();
    private readonly List<string> _applied = new();

    public void Dispose() => _host.Dispose();

    private static readonly ApplyChangesResult NoConnection = new() { Status = ExecuteStatus.NoConnection, ErrorMessage = "There was no connection to the database." };

    private IRenderedComponent<ResultSetGrid> Render(ExecuteResultSet set, Func<Task<bool>>? reconnect = null, Func<Task<bool>>? before = null) =>
        _host.Context.Render<ResultSetGrid>(p => p.Add(x => x.Set, set).Add(x => x.OnReconnect, reconnect).Add(x => x.BeforeApply, before)
            .Add(x => x.OnApplyFailed, (GridApplyFailure f) => _failures.Add(f)).Add(x => x.OnApplied, (string m) => _applied.Add(m)));

    private static void AddRow(IRenderedComponent<ResultSetGrid> cut)
    {
        cut.Find("[data-testid=results-add-row]").Click();
        cut.Find("[data-testid=results-insert-cell-0-2]").DoubleClick();
        var input = cut.Find("[data-testid=results-cell-input]");
        input.Input("5");
        input.KeyDown(new KeyboardEventArgs { Key = "Enter" });
    }

    private static string Message(IRenderedComponent<ResultSetGrid> cut) => cut.Find("[data-testid=results-apply-message]").TextContent.Trim();

    [Theory]
    [InlineData(ExecuteStatus.Disconnected)]
    [InlineData(ExecuteStatus.NoReply)]
    public void A_lost_answer_never_says_that_nothing_was_saved_and_cannot_be_applied_again(int status)
    {
        _host.Exec.ApplyReply = new() { Status = status, ErrorMessage = "The connection dropped, so the changes may have been saved." };
        var cut = Render(EditableSet());
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.DoesNotContain("Nothing was saved", Message(cut));
        Assert.Equal(GridApplyFailureKind.Unknown, Assert.Single(_failures).Kind);
        Assert.Contains("Run the query again", cut.Find("[data-testid=results-frozen-reason]").TextContent);
        Assert.True(cut.Find("[data-testid=results-apply]").HasAttribute("disabled"));
        cut.Find("[data-testid=results-apply]").Click();
        Assert.Single(_host.Exec.Applied);
        Assert.Contains("1 pending change", cut.Find("[data-testid=results-applybar]").TextContent);   // still there to read
    }

    [Fact]
    public void The_block_stays_with_the_result_when_its_grid_is_made_anew_and_ends_with_the_next_run()
    {
        _host.Exec.ApplyReply = new() { Status = ExecuteStatus.Disconnected, ErrorMessage = "lost" };
        var set = EditableSet();
        var cut = Render(set);
        AddRow(cut);
        cut.Find("[data-testid=results-apply]").Click();

        var again = Render(set);
        Assert.NotEmpty(again.FindAll("[data-testid=results-frozen-reason]"));
        Assert.True(again.Find("[data-testid=results-add-row]").HasAttribute("disabled"));

        again.Render(p => p.Add(x => x.Set, EditableSet()));
        Assert.Empty(again.FindAll("[data-testid=results-frozen-reason]"));
    }

    [Fact]
    public void Discarding_changes_without_an_answer_does_not_say_they_were_not_applied()
    {
        _host.Exec.ApplyReply = new() { Status = ExecuteStatus.Disconnected, ErrorMessage = "lost" };
        var cut = Render(EditableSet());
        AddRow(cut);
        cut.Find("[data-testid=results-apply]").Click();

        cut.Find("[data-testid=results-discard]").Click();

        Assert.Contains("may already be saved", _host.Dialogs.Confirms.Last().Message);
    }

    [Fact]
    public void An_Apply_the_engine_did_not_run_is_sent_once_more_on_a_new_connection()
    {
        _host.Exec.FirstReplies.Enqueue(NoConnection);
        int reconnects = 0;
        var cut = Render(EditableSet(), () => { reconnects++; return Task.FromResult(true); });
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Equal(1, reconnects);
        Assert.Equal(2, _host.Exec.Applied.Count);
        Assert.Same(_host.Exec.Applied[0], _host.Exec.Applied[1]);
        Assert.Empty(_failures);
        Assert.StartsWith("Applied 1 change on a new connection: the old one was lost.", Assert.Single(_applied));
        Assert.Empty(cut.FindAll("[data-testid=results-applybar]"));
    }

    /// <summary>The link was down: connecting the tab again would end a connection the engine still holds.</summary>
    [Fact]
    public void An_Apply_that_was_not_sent_leaves_the_tabs_connection_alone()
    {
        _host.Exec.ApplyReply = new() { Status = ExecuteStatus.NoConnection, ErrorMessage = QueryExecutionService.ApplyUnreachableMessage };
        int reconnects = 0;
        var cut = Render(EditableSet(), () => { reconnects++; return Task.FromResult(true); });
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Equal((0, 1), (reconnects, _host.Exec.Applied.Count));
        Assert.EndsWith(ResultSetGrid.NotSentNote, Message(cut));
        Assert.False(cut.Find("[data-testid=results-apply]").HasAttribute("disabled"));
    }

    [Fact]
    public void It_is_not_sent_a_third_time()
    {
        _host.Exec.ApplyReply = NoConnection;
        int reconnects = 0;
        var cut = Render(EditableSet(), () => { reconnects++; return Task.FromResult(true); });
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Equal((1, 2), (reconnects, _host.Exec.Applied.Count));
        Assert.Equal(GridApplyFailureKind.NoConnection, Assert.Single(_failures).Kind);
    }

    [Fact]
    public void Without_a_new_connection_the_edits_stay_and_Apply_can_be_pressed_again()
    {
        _host.Exec.FirstReplies.Enqueue(NoConnection);
        var cut = Render(EditableSet(), () => Task.FromResult(false));
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.EndsWith(ResultSetGrid.NotSentNote, Message(cut));
        Assert.Single(_host.Exec.Applied);
        cut.Find("[data-testid=results-apply]").Click();
        Assert.StartsWith("Applied 1 change.", Assert.Single(_applied));
    }

    /// <summary>Another database was chosen in the dialog: these rows cannot be applied there, so "click Apply again" would be untrue. So was
    /// "No active database connection": the tab has one (RT-2).</summary>
    [Fact]
    public void Connected_elsewhere_it_says_that_the_connection_of_the_rows_has_ended()
    {
        _host.Exec.FirstReplies.Enqueue(NoConnection);
        IRenderedComponent<ResultSetGrid> cut = null!;
        cut = Render(EditableSet(), () =>
        {
            cut.Render(p => p.Add(x => x.FrozenReason, "These results came from an earlier connection."));
            return Task.FromResult(false);
        });
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Equal("Nothing was saved: the connection these rows were read on has ended.", Message(cut));
        Assert.Equal(GridApplyFailureKind.ConnectionEnded, Assert.Single(_failures).Kind);
        Assert.Single(_host.Exec.Applied);
        Assert.Contains("1 pending change", cut.Find("[data-testid=results-applybar]").TextContent);
    }

    /// <summary>After a switch of database and an engine restart every Apply was refused as "a different connection", with nothing on the
    /// result to say so and the button still on.</summary>
    [Fact]
    public void Rows_the_engine_calls_another_connections_are_locked_until_the_query_is_run_again()
    {
        _host.Exec.ApplyReply = new() { Status = ExecuteStatus.Error, ErrorMessage = "These results came from a different connection.", OtherConnection = true };
        var set = EditableSet();
        var cut = Render(set);
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Equal(ResultSetGrid.OtherConnectionReason, cut.Find("[data-testid=results-frozen-reason]").TextContent.Trim());
        Assert.True(cut.Find("[data-testid=results-apply]").HasAttribute("disabled"));
        Assert.Equal("These results came from a different connection.", Message(cut));
        Assert.Equal(GridApplyFailureKind.Refused, Assert.Single(_failures).Kind);
        cut.Find("[data-testid=results-discard]").Click();
        Assert.Contains("have not been applied", _host.Dialogs.Confirms.Last().Message);   // known, unlike a lost answer
    }

    [Fact]
    public void Changes_the_user_decides_not_to_send_stay_and_nothing_is_called_a_failure()
    {
        int asked = 0;
        var cut = Render(EditableSet(), before: () => { asked++; return Task.FromResult(false); });
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Equal((1, 0, 0), (asked, _host.Exec.Applied.Count, _failures.Count));
        Assert.Equal(ResultSetGrid.NotAppliedNote, Message(cut));
        Assert.Contains("1 pending change", cut.Find("[data-testid=results-applybar]").TextContent);
        Assert.False(cut.Find("[data-testid=results-apply]").HasAttribute("disabled"));
    }

    /// <summary>The connection was opened again for this Apply: the question comes before the edits go there.</summary>
    [Fact]
    public void The_question_comes_again_after_the_connection_was_opened_again()
    {
        _host.Exec.FirstReplies.Enqueue(NoConnection);
        var answers = new Queue<bool>(new[] { true, false });
        var cut = Render(EditableSet(), () => Task.FromResult(true), () => Task.FromResult(answers.Dequeue()));
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Empty(answers);
        Assert.Single(_host.Exec.Applied);   // the one that found no connection
        Assert.Equal(ResultSetGrid.NotAppliedNote, Message(cut));
        Assert.Empty(_failures);
    }

    /// <summary>The new connection worked, but the second answer was lost: that Apply may have been saved.</summary>
    [Fact]
    public void A_lost_answer_after_the_new_connection_is_unknown_too()
    {
        _host.Exec.FirstReplies.Enqueue(NoConnection);
        _host.Exec.FirstReplies.Enqueue(new() { Status = ExecuteStatus.Disconnected, ErrorMessage = "lost" });
        var cut = Render(EditableSet(), () => Task.FromResult(true));
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Equal(GridApplyFailureKind.Unknown, Assert.Single(_failures).Kind);
        Assert.True(cut.Find("[data-testid=results-apply]").HasAttribute("disabled"));
    }

    [Fact]
    public void A_whole_Apply_that_was_refused_names_no_change()
    {
        _host.Exec.ApplyReply = new() { Status = ExecuteStatus.Error, ErrorMessage = "Your role does not include editing data." };
        var cut = Render(EditableSet());
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Equal(GridApplyFailureKind.Refused, Assert.Single(_failures).Kind);
        Assert.EndsWith(ResultSetGrid.NothingSavedNote, Message(cut));
    }

    // UI test 2026-12-29, FS-5: "… violates not-null constraint Nothing was saved: …" read as one sentence.
    [Theory]
    [InlineData("null value in column \"name\" violates not-null constraint", false, "null value in column \"name\" violates not-null constraint. ")]
    [InlineData("Is that a date? ", false, "Is that a date? ")]
    [InlineData("The statement has been terminated", true, "The statement has been terminated (connection was reset — #temp/SET state lost.) ")]
    public void What_is_said_after_the_reason_of_the_server_is_a_sentence_of_its_own(string reason, bool reset, string expected)
    {
        _host.Exec.ApplyReply = new() { Status = ExecuteStatus.Error, ErrorMessage = reason, ConnectionWasReset = reset };
        var cut = Render(EditableSet());
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();

        Assert.Equal(expected + ResultSetGrid.NothingSavedNote, Message(cut));
    }

    /// <summary>The pressed button kept no focus: it was turned off while it waited, and gone when the changes were saved.</summary>
    [Fact]
    public async Task Apply_keeps_its_focus_while_it_waits_and_hands_it_to_the_grid_afterwards()
    {
        var gate = new TaskCompletionSource<bool>();
        _host.Exec.FirstReplies.Enqueue(NoConnection);
        var cut = Render(EditableSet(), () => gate.Task);
        AddRow(cut);

        cut.Find("[data-testid=results-apply]").Click();
        foreach (var id in new[] { "results-apply", "results-discard" })
        {
            Assert.Equal("true", cut.Find($"[data-testid={id}]").GetAttribute("aria-disabled"));
            Assert.False(cut.Find($"[data-testid={id}]").HasAttribute("disabled"));
        }
        cut.Find("[data-testid=results-apply]").Click();
        Assert.Single(_host.Exec.Applied);

        await cut.InvokeAsync(() => gate.SetResult(true));
        cut.WaitForAssertion(() => Assert.Contains(_host.Context.JSInterop.Invocations, i => i.Identifier == "focusRootIfLost"));
    }
}
