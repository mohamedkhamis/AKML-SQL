using System;
using System.Linq;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Core.Text;
using Xunit;

namespace AkmlSql.Core.Tests.Team;

/// <summary>
/// UI review 2026-12-03, TM12: a refused SELECT … INTO is named as such, so the message does not read as if plain SELECT
/// were not allowed.
/// </summary>
public sealed class StatementRefusalTextsTests
{
    [Fact]
    public void A_select_refused_for_creating_a_table_is_named_select_into()
    {
        var text = StatementRefusalTexts.MissingPermission(1, "SELECT", StatementClasses.Schema);

        Assert.StartsWith("Line 1: SELECT INTO needs the \"", text);
        Assert.True(StatementRefusalTexts.IsRefusalText(text));
    }

    [Fact]
    public void A_select_refused_for_changing_data_says_it_writes_data()
    {
        // SELECT … INTO, or a PostgreSQL SELECT whose WITH deletes or updates: both are classed Data with the verb SELECT.
        var text = StatementRefusalTexts.MissingPermission(1, "SELECT", StatementClasses.Data);

        Assert.StartsWith("Line 1: A SELECT that writes data needs the \"Run data-change statements\" permission.", text);
        Assert.True(StatementRefusalTexts.IsRefusalText(text));
    }

    /// <summary>UI test 2026-12-29, GR-16: on the wire every line stands alone (an older page recognises it by its ending); a list of
    /// them says the ending once, above them, with whom to ask.</summary>
    [Fact]
    public void A_list_of_refusals_says_what_they_share_once()
    {
        var result = Refused(StatementRefusalTexts.MissingPermission(1, "INSERT", StatementClasses.Data),
            StatementRefusalTexts.NotOnConnection(2, "UPDATE", "Sales", GrantLevels.Read));

        Assert.Equal("Line 1: INSERT needs the \"Run data-change statements\" permission.", StatementRefusalTexts.InAList(result.MessageDetails[0].Text));
        Assert.Equal("Line 2: UPDATE is not allowed on Sales, which is shared with you as read only.", StatementRefusalTexts.InAList(result.MessageDetails[1].Text));
        Assert.Equal("Nothing in the script was run. An administrator can change your access.", StatementRefusalTexts.AboveTheList(result));
    }

    [Fact]
    public void A_script_that_could_not_be_read_ends_without_whom_to_ask()
    {
        var result = Refused(StatementRefusalTexts.SyntaxError(1, 8, "Incorrect syntax near 'FROM'."), StatementRefusalTexts.SyntaxError(2, 1, "syntax error at end of input"));

        Assert.Equal("Line 1, column 8: Incorrect syntax near 'FROM'.", StatementRefusalTexts.InAList(result.MessageDetails[0].Text));
        Assert.Equal("Line 2, column 1: syntax error at end of input.", StatementRefusalTexts.InAList(result.MessageDetails[1].Text));
        Assert.Equal("AKML could not read this script to check it. Nothing in the script was run.", StatementRefusalTexts.AboveTheList(result));
    }

    [Fact]
    public void The_text_without_a_parser_error_stays_whole_and_only_a_refusal_has_a_line_above_it()
    {
        Assert.Equal(StatementRefusalTexts.Unclassifiable, StatementRefusalTexts.InAList(StatementRefusalTexts.Unclassifiable));
        Assert.Null(StatementRefusalTexts.AboveTheList(Refused(StatementRefusalTexts.Unclassifiable)));
        Assert.Null(StatementRefusalTexts.AboveTheList(Refused("Invalid object name 'dbo.Nope'.")));
        Assert.Null(StatementRefusalTexts.AboveTheList(null));
    }

    /// <summary>UI test 2026-12-29, GR-16: only the ending says which refusal it is. A procedure named with the words of the other one
    /// turned a missing permission into "Not run: syntax error".</summary>
    [Fact]
    public void A_name_in_the_statement_does_not_make_it_a_syntax_error()
    {
        var text = StatementRefusalTexts.MissingPermission(1, "EXEC [AKML could not read this script to check it.]", StatementClasses.Procedures);

        Assert.False(StatementRefusalTexts.IsSyntaxText(text));
        Assert.Equal("Nothing in the script was run. An administrator can change your access.", StatementRefusalTexts.AboveTheList(Refused(text)));
        Assert.True(StatementRefusalTexts.IsSyntaxText(StatementRefusalTexts.SyntaxError(1, 7, "Incorrect syntax near 'FRM'.")));
        Assert.True(StatementRefusalTexts.IsSyntaxText(StatementRefusalTexts.Unclassifiable));
    }

    /// <summary>UI test 2026-12-29, GR-8: what to write stands before the ending, so an older page still knows the refusal.</summary>
    [Fact]
    public void A_hint_stands_before_the_ending()
    {
        var hint = StatementRefusalTexts.ReadAsATable("T", "t");

        Assert.Equal("Line 1: UPDATE needs the \"Run data-change statements\" permission. AKML takes T for a table: if you mean t, write it the same way. Nothing in the script was run.",
            StatementRefusalTexts.MissingPermission(1, "UPDATE", StatementClasses.Data, hint));
        Assert.Equal("Line 1: UPDATE is not allowed on Sales, which is shared with you as read only. AKML takes T for a table: if you mean t, write it the same way. Nothing in the script was run.",
            StatementRefusalTexts.NotOnConnection(1, "UPDATE", "Sales", GrantLevels.Read, hint));
    }

    /// <summary>UI test 2026-12-29, GR-12 and GR-16: AKML refused it, not the server, so the line has no SQLSTATE of the server's.</summary>
    [Fact]
    public void A_refusal_on_PostgreSQL_reads_without_a_SQLSTATE()
    {
        var text = StatementRefusalTexts.MissingPermission(2, "UPDATE", StatementClasses.Data);

        Assert.Equal(text, SqlMessageText.Format(new ExecuteMessageDto { Kind = ExecuteMessageKind.Error, SqlState = "42501", Line = 2, Text = text }));
        Assert.Equal("SQLSTATE 42501: permission denied for table t",
            SqlMessageText.Format(new ExecuteMessageDto { Kind = ExecuteMessageKind.Error, SqlState = "42501", Line = 2, Text = "permission denied for table t" }));
    }

    /// <summary>UI test 2026-12-29, ER-1: an administrator who grants what the text names has granted all of it.</summary>
    [Fact]
    public void Every_missing_permission_is_named_in_one_sentence()
    {
        Assert.Equal("Line 1: SELECT INTO needs the \"Run data-change statements\" and \"Run schema-change statements\" permissions. Nothing in the script was run.",
            StatementRefusalTexts.MissingPermissions(1, "SELECT INTO", new[] { StatementClasses.Data, StatementClasses.Schema }));
        Assert.Equal("Line 2: INSERT (dynamic SQL) needs the \"Run data-change statements\", \"Run procedures\" and \"Run administration statements\" permissions. Nothing in the script was run.",
            StatementRefusalTexts.MissingPermissions(2, "INSERT (dynamic SQL)", new[] { StatementClasses.Data, StatementClasses.Procedures, StatementClasses.Admin }));
        var one = StatementRefusalTexts.MissingPermissions(3, "UPDATE", new[] { StatementClasses.Data });
        Assert.Equal(StatementRefusalTexts.MissingPermission(3, "UPDATE", StatementClasses.Data), one);
        Assert.True(StatementRefusalTexts.IsRefusalText(one));
    }

    private static ExecuteQueryResult Refused(params string[] texts) => new()
    {
        Status = ExecuteStatus.Error,
        ResultSets = Array.Empty<ExecuteResultSet>(),
        MessageDetails = texts.Select(t => new ExecuteMessageDto { Kind = ExecuteMessageKind.Error, Text = t }).ToArray(),
    };

    [Fact]
    public void Other_verbs_keep_their_name()
    {
        Assert.StartsWith("Line 3: UPDATE needs the \"", StatementRefusalTexts.MissingPermission(3, "UPDATE", StatementClasses.Data));
        Assert.StartsWith("Line 2: SELECT needs the \"", StatementRefusalTexts.MissingPermission(2, "SELECT", StatementClasses.Procedures));
    }
}
