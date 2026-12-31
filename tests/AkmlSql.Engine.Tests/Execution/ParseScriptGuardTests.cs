using System;
using System.Collections.Generic;
using System.Linq;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Execution;
using AkmlSql.Engine.Parser;
using Xunit;

namespace AkmlSql.Engine.Tests.Execution;

/// <summary>
/// Review of PR #262 (R03): which scripts Parse sends to SQL Server. The spellings and characters here are the ones the server
/// was seen to accept on 2026-12-03 (SQL Server 2019); <c>ExecuteQueryIntegrationTests</c> runs a sample of them against a
/// server and reads its separators again.
/// </summary>
public sealed class ParseScriptGuardTests
{
    private static readonly TsqlParserService Splitter = new();

    private static ExecuteQueryResult? Answer(string sql) => ParseScriptGuard.AnswerWithoutServer(Splitter.SplitBatches(sql).Batches);

    private static ExecuteMessageDto[] Errors(ExecuteQueryResult? result)
    {
        Assert.NotNull(result);
        return result!.MessageDetails.Where(m => m.Kind == ExecuteMessageKind.Error).ToArray();
    }

    /// <summary>Every UTF-16 code unit SQL Server 2019 takes for white space between <c>SET</c>, an option and <c>ON</c>.</summary>
    internal static IEnumerable<char> ServerSeparators()
    {
        for (int c = 0x01; c <= 0x20; c++) yield return (char)c;
        yield return '\u0085';
        yield return '\u00A0';
        yield return '\u1680';
        for (int c = 0x2000; c <= 0x200B; c++) yield return (char)c;
        yield return '\u2028';
        yield return '\u2029';
        yield return '\u202F';
        yield return '\u205F';
        yield return '\u3000';
    }

    [Theory]
    [InlineData("SELECT 1;")]
    [InlineData("SELECT 1;\nGO\nSELECT 2;\nGO 3")]
    [InlineData("SET NOEXEC ON;\nSELECT 1;\nSET NOEXEC OFF;")]
    [InlineData("SET FMTONLY ON;\nSELECT 1;")]
    [InlineData("SET NOCOUNT, XACT_ABORT ON;")]
    [InlineData("CREATE PROCEDURE dbo.p AS BEGIN SET NOCOUNT ON; SELECT 1; END")]
    [InlineData("sp_who")]
    [InlineData("EXEC(\"SELECT 1\")")]                                   // a string where QUOTED_IDENTIFIER is off
    [InlineData("SELECT N'\u0639\u0631\u0628\u064A \uD83D\uDE00' AS s; -- \u062A\u0639\u0644\u064A\u0642 \uD83D\uDE00\r\n/* block\r\n   comment */\r\nSELECT\t1\u00A0AS a;")]
    [InlineData("UPDATE dbo.t SET parse_only = 1 WHERE parse = 'only';")]
    [InlineData("SELECT TRY_PARSE('1' AS int) AS only_one;")]
    [InlineData("")]
    public void A_script_that_cannot_change_the_setting_is_sent(string sql)
    {
        Assert.Null(Answer(sql));
    }

    [Theory]
    [InlineData("SET PARSEONLY OFF", 1)]
    [InlineData("set parseonly off", 1)]
    [InlineData("SET PARSEONLY ON", 1)]
    [InlineData("SELECT 1;\nSET NOCOUNT, PARSEONLY OFF;", 2)]
    [InlineData("IF 1 = 0\n    SET PARSEONLY OFF;", 2)]
    [InlineData("BEGIN\n  BEGIN\n    SET PARSEONLY OFF\n  END\nEND", 3)]
    [InlineData("WHILE 1 = 0 BEGIN SET PARSEONLY OFF END", 1)]
    [InlineData("BEGIN TRY SELECT 1 END TRY BEGIN CATCH SET PARSEONLY OFF END CATCH", 1)]
    [InlineData("CREATE PROCEDURE dbo.p AS\nBEGIN\n    SET PARSEONLY OFF;\nEND", 3)]
    [InlineData("-- note\rSET PARSEONLY OFF", 0)]                        // the server ends the comment at a lone carriage return too
    [InlineData("/* a /* nested */ comment */ SET PARSEONLY OFF", 1)]
    [InlineData("SELECT 'it''s'; SET PARSEONLY OFF; SELECT [a]]b];", 1)]
    public void A_statement_that_sets_PARSEONLY_is_refused_wherever_it_stands(string sql, int line)
    {
        var result = Answer(sql);

        var error = Assert.Single(Errors(result));
        Assert.Equal(ParseScriptGuard.SetsParseOnly, error.Text);
        Assert.Equal(0, error.Number);
        if (line > 0) Assert.Equal(line, error.Line);
        Assert.Equal(ExecuteStatus.Error, result!.Status);
        Assert.Contains(result.MessageDetails, m => m.Kind == ExecuteMessageKind.System && m.Text == ParseScriptGuard.CheckedInEngine);
    }

    [Fact]
    public void Every_character_the_server_takes_for_white_space_is_white_space_to_the_guard()
    {
        Assert.Equal(52, ServerSeparators().Count());
        foreach (var c in ServerSeparators())
        {
            var result = Answer("SET" + c + "PARSEONLY" + c + "OFF");

            Assert.True(result != null && Errors(result).Any(e => e.Text == ParseScriptGuard.SetsParseOnly),
                $"U+{(int)c:X4} between the words hid SET PARSEONLY OFF from the guard.");
        }
    }

    [Theory]
    [InlineData("SET PARSE\u200DONLY OFF")]      // zero-width joiner: ignored by the server inside the name
    [InlineData("SET PARSE\u0640ONLY OFF")]      // Arabic tatweel: ignored
    [InlineData("SET PARSE\u0220ONLY OFF")]      // a letter newer than the server's sort table: ignored
    [InlineData("SET PARSEONLY\u034F OFF")]      // combining grapheme joiner: ignored
    [InlineData("SET PARSE\uFEFFONLY OFF")]      // byte-order mark: ignored
    [InlineData("SET PA\u0280SEONLY OFF")]       // small capital R: the server takes it for R
    public void A_spelling_only_the_server_reads_as_PARSEONLY_does_not_parse_here_and_is_not_sent(string sql)
    {
        var result = Answer(sql);

        var error = Assert.Single(Errors(result));
        Assert.Equal(102, error.Number);
        Assert.Equal(1, error.Line);
    }

    [Theory]
    [InlineData("SET PARSE\u200DONLY OFF")]
    [InlineData("SET PARSE\u0640ONLY OFF")]
    [InlineData("-- set PaRsE\u200Donly off")]
    [InlineData("SELECT 'PARSEONLY';")]
    [InlineData("SELECT 1 AS [parseonly];")]
    [InlineData("-- PARSE\u0000ONLY")]           // security review of 866f8008: a control character kept the word hidden
    [InlineData("-- PARSE\u007FONLY")]
    [InlineData("-- PARSE\u001FONLY")]
    public void The_word_is_found_whatever_stands_inside_it_and_wherever_it_is(string sql)
    {
        Assert.True(ParseScriptGuard.MentionsParseOnly(sql));
    }

    [Theory]
    [InlineData("SELECT 1;")]
    [InlineData("SELECT parse_only, parse only, PARSE ONLY FROM t;")]
    [InlineData("SELECT 'PPARSEONL', 'PARSEONL';")]
    [InlineData("SELECT N'\u0639\u0631\u0628\u064A';")]
    public void A_text_without_the_word_does_not_mention_it(string sql)
    {
        Assert.False(ParseScriptGuard.MentionsParseOnly(sql));
    }

    [Theory]
    [InlineData("SELECT 1; -- note\u0000", 1)]
    [InlineData("SELECT 1;\n/* a\u0000 */ SELECT 2;", 2)]
    public void A_batch_holding_U0000_is_not_sent(string sql, int line)
    {
        // The engine's parser and the server need not agree on where text holding U+0000 ends (like U+FFFF), so it is not sent.
        var error = Assert.Single(Errors(Answer(sql)));

        Assert.Equal(line, error.Line);
        Assert.Contains("U+0000", error.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_repeated_first_letter_does_not_hide_the_word()
    {
        Assert.True(ParseScriptGuard.MentionsParseOnly("SET PPARSEONLY OFF"));
        Assert.True(ParseScriptGuard.MentionsParseOnly("PARSEPARSEONLY"));
    }

    [Theory]
    [InlineData("-- \uFFFF\nSET PARSEONLY OFF\nDELETE FROM dbo.t;", 1)]
    [InlineData("SELECT 1;\nSELECT 2; \uFFFF SET PARSE\u200DONLY OFF", 2)]
    [InlineData("SELECT 1 \uFFFF", 1)]
    public void A_batch_the_parser_stops_reading_in_is_not_sent(string sql, int line)
    {
        // ScriptDom takes U+FFFF for the end of the text and reports a clean parse of what stands before it.
        var result = Answer(sql);

        var error = Assert.Single(Errors(result));
        Assert.Equal(ParseScriptGuard.StopsReading, error.Text);
        Assert.Equal(line, error.Line);
    }

    [Fact]
    public void A_script_that_only_holds_the_word_is_answered_as_parsed_with_a_line_that_says_why()
    {
        var result = Answer("-- SET PARSEONLY ON was here\nSELECT 1;\nGO\nSELECT 'parseonly';");

        Assert.NotNull(result);
        Assert.Equal(ExecuteStatus.Ok, result!.Status);
        Assert.Empty(Errors(result));
        Assert.Equal(new[] { ExecuteStatus.Ok, ExecuteStatus.Ok }, result.Batches.Select(b => b.Status));
        Assert.Equal(ParseScriptGuard.MentionsParseOnlyNote, Assert.Single(result.MessageDetails).Text);
    }

    [Fact]
    public void Errors_keep_their_batch_and_their_line_within_it()
    {
        var result = Answer("SELECT 1;\nGO\nSELECT 1;\nSELECT FROM;\nGO\n\nSET PARSEONLY OFF;");

        var errors = Errors(result);
        Assert.Equal(2, errors.Length);
        Assert.Equal((1, 2, 102), (errors[0].BatchIndex, errors[0].Line, errors[0].Number));
        Assert.Equal((2, 2, ParseScriptGuard.SetsParseOnly), (errors[1].BatchIndex, errors[1].Line, errors[1].Text));
        Assert.Equal(new[] { 1, 3, 6 }, result!.Batches.Select(b => b.StartLine));
        Assert.Equal(new[] { ExecuteStatus.Ok, ExecuteStatus.Error, ExecuteStatus.Error }, result.Batches.Select(b => b.Status));
    }
}
