using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>
/// UI test 2026-12-29 (AI-9): an answer in Actions is shown as Chat shows it, and only its SQL can be put into the script. The
/// prompts ask for plain text (<c>FIXED SQL:</c>, or the bare query), models also answer in markdown: both have to work.
/// </summary>
public sealed class AiPanelAnswerTests : BunitContext
{
    private sealed class Answers : IAiPromptService
    {
        public string Text { get; set; } = string.Empty;
        public Task? Hold { get; set; }
        public Exception? Then { get; set; }

        private async IAsyncEnumerable<string> Run([EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            yield return Text;
            if (Hold != null) await Hold.WaitAsync(ct);
            if (Then != null) throw Then;
        }

        public Task<string> ExplainAsync(string s, CancellationToken ct) => Task.FromResult(Text);
        public Task<string> FixAsync(string s, string e, int n, CancellationToken ct) => Task.FromResult(Text);
        public Task<string> OptimizeAsync(string s, CancellationToken ct) => Task.FromResult(Text);
        public Task<string> TextToSqlAsync(string s, CancellationToken ct) => Task.FromResult(Text);
        public Task<string> IndexAnalysisAsync(string s, CancellationToken ct) => Task.FromResult(Text);
        public IAsyncEnumerable<string> ExplainStreamAsync(string s, CancellationToken ct) => Run(ct);
        public IAsyncEnumerable<string> FixStreamAsync(string s, string e, int n, CancellationToken ct) => Run(ct);
        public IAsyncEnumerable<string> OptimizeStreamAsync(string s, CancellationToken ct) => Run(ct);
        public IAsyncEnumerable<string> TextToSqlStreamAsync(string s, CancellationToken ct) => Run(ct);
        public IAsyncEnumerable<string> IndexAnalysisStreamAsync(string s, CancellationToken ct) => Run(ct);
    }

    private readonly Answers _answers = new();
    private readonly List<string> _inserted = new();

    public AiPanelAnswerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IAiPromptService>(_answers);
        Services.AddSingleton<IAiClientFactory>(new FakeAiClientFactory());
        Services.AddSingleton<IAiPreference>(new FakeAiPreference("ollama"));
        Services.AddSingleton<IAiFeatureSettings>(new FakeAiFeatureSettings());
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
    }

    private IRenderedComponent<AiPanel> Run(string action, string answer)
    {
        _answers.Text = answer;
        var cut = Render<AiPanel>(p => p
            .Add(x => x.SelectedSql, "SELECT 1")
            .Add(x => x.LastErrorProvider, () => new AiErrorInfo("Invalid object name.", 208))
            .Add(x => x.OnAcceptResult, _inserted.Add));
        cut.FindAll(".akml-ai-buttons button").Single(b => b.TextContent.Trim() == action).Click();
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=ai-discard]").HasAttribute("aria-disabled")));   // the answer has ended
        return cut;
    }

    private static IReadOnlyList<IElement> Inserts(IRenderedComponent<AiPanel> cut) =>
        cut.FindAll(".akml-ai-result button").Where(b => b.TextContent.Trim() == "Insert at caret").ToList();

    // Clicked on the renderer's own thread, so the insert has been made when this returns: the last render may still be on its way.
    private static Task InsertAsync(IRenderedComponent<AiPanel> cut, int block = 0) => cut.InvokeAsync(() => Inserts(cut)[block].Click());

    private static string[] Code(IRenderedComponent<AiPanel> cut) =>
        cut.FindAll(".akml-ai-result [data-testid=chat-code-block] pre code").Select(c => c.TextContent).ToArray();

    [Fact]
    public async Task A_markdown_answer_is_formatted_and_only_the_sql_of_a_block_goes_in()
    {
        var cut = Run("Explain", "Here are **two** ways.\n\n## Option 1\n\n```sql\nSELECT 1;\n```\n\n## Option 2\n\n```\nSELECT 2;\n```\n\n```python\nprint(1)\n```");

        var result = cut.Find(".akml-ai-result");
        Assert.DoesNotContain("```", result.TextContent);
        Assert.DoesNotContain("##", result.TextContent);
        Assert.Equal("two", result.QuerySelector("strong")!.TextContent);
        Assert.Equal(new[] { "SELECT 1;", "SELECT 2;", "print(1)" }, Code(cut));

        Assert.Equal(2, Inserts(cut).Count);   // one per SQL block, none for the whole answer or for other code
        await InsertAsync(cut, 1);
        Assert.Equal("SELECT 2;", Assert.Single(_inserted));
    }

    [Theory]
    [InlineData("Fix", "FIXED SQL: SELECT a,\n    b\nFROM t;\n\nEXPLANATION: The table name was wrong.", "Fixed SQL|Explanation")]
    [InlineData("Fix", "FIXED SQL:\nSELECT a,\n    b\nFROM t;\n\nEXPLANATION:\nThe table name was wrong.", "Fixed SQL|Explanation")]
    [InlineData("Fix", "**FIXED SQL:**\n\nSELECT a,\n    b\nFROM t;\n\n## EXPLANATION\nThe table name was wrong.", "Fixed SQL|Explanation")]
    [InlineData("Fix", "FIXED SQL:\n```sql\nSELECT a,\n    b\nFROM t;\n```\nEXPLANATION: The table name was wrong.", "Fixed SQL|Explanation")]
    [InlineData("Fix", "SELECT a,\n    b\nFROM t;\n\nEXPLANATION: The table name was wrong.", "Explanation")]
    [InlineData("Optimize", "OPTIMIZED SQL:\nSELECT a,\n    b\nFROM t;\n\nEXPLANATION:\nThe table name was wrong.\n\nANNOTATIONS:\n[SAFE] Line 1: x\n\nINDEX SUGGESTIONS:\nNone", "Optimized SQL|Explanation|Annotations|Index suggestions")]
    public async Task The_plain_answer_the_prompt_asks_for_gives_its_sql_a_block(string action, string answer, string headings)
    {
        var cut = Run(action, answer);

        Assert.Equal(new[] { "SELECT a,\n    b\nFROM t;" }, Code(cut));
        Assert.Equal(headings.Split('|'), cut.FindAll(".akml-ai-result .akml-chat-h").Select(h => h.TextContent));
        Assert.Contains(cut.FindAll(".akml-ai-result p"), p => p.TextContent.StartsWith("The table name was wrong.", StringComparison.Ordinal));
        Assert.Single(Inserts(cut));
        await InsertAsync(cut);
        Assert.Equal("SELECT a,\n    b\nFROM t;", Assert.Single(_inserted));
    }

    [Fact]
    public async Task The_bare_query_of_Text_to_SQL_keeps_every_character()
    {
        const string sql = "-- open orders\nSELECT\n    o.OrderID\n  * 2 AS Twice,\n\n    '**x**' AS Stars\nFROM dbo.Orders AS o;";
        var cut = Run("Text to SQL", sql);

        Assert.Equal(new[] { sql }, Code(cut));
        Assert.Single(Inserts(cut));
        await InsertAsync(cut);
        Assert.Equal(sql, Assert.Single(_inserted));
    }

    [Theory]
    [InlineData("SELECT 1;\n\nWith this query you get one row.", "SELECT 1;")]
    [InlineData("SELECT 1;\n\nNotes:\n- one row\n- one column", "SELECT 1;")]
    [InlineData("/* What it does.\n\nIt reads one row.\n\n*/\nSELECT 1;", "/* What it does.\n\nIt reads one row.\n\n*/\nSELECT 1;")]
    [InlineData("INSERT INTO t VALUES ('Hello,\n\nThis is a letter.\n\nBye');", "INSERT INTO t VALUES ('Hello,\n\nThis is a letter.\n\nBye');")]
    [InlineData("CREATE TABLE t (\na int,\n\nb int\n);", "CREATE TABLE t (\na int,\n\nb int\n);")]
    public void A_sentence_after_the_query_is_not_part_of_it(string answer, string sql)
    {
        Assert.Equal(new[] { sql }, Code(Run("Text to SQL", answer)));
    }

    [Theory]
    [InlineData("Text to SQL", "I cannot tell which table you mean.")]
    [InlineData("Text to SQL", "With the tables given, this is not possible.")]
    [InlineData("Explain", "PURPOSE: Lists orders.\nSTEP BY STEP:\n1. Reads Orders\nSUGGESTIONS: None")]
    [InlineData("Index Analysis", "SUMMARY:\nAll fine.\n\nINDEX SUGGESTIONS:\nNone — existing indexes are sufficient for this query")]
    public void An_answer_without_sql_has_nothing_to_insert(string action, string answer)
    {
        var cut = Run(action, answer);
        Assert.Empty(Code(cut));
        Assert.Empty(Inserts(cut));
        Assert.Contains("Discard", cut.Find(".akml-ai-result").TextContent);
    }

    // ── Second review: where the SQL is in an answer without fences ─────────────────

    private const string Q = "SELECT o.OrderID\nFROM dbo.Orders AS o;";
    private const string Ix = "CREATE INDEX [IX_a] ON [dbo].[Orders]([OrderDate]) -- Improvement: 80%";

    public static IEnumerable<object[]> PlainAnswers()
    {
        // An explanation is text, whatever word it starts with and however it ends.
        yield return Case("Optimize", $"OPTIMIZED SQL:\n{Q}\n\nEXPLANATION:\nUse a date range instead of YEAR(OrderDate), so the index on OrderDate can be used\n\nINDEX SUGGESTIONS:\nNone", Q);
        yield return Case("Optimize", $"OPTIMIZED SQL:\n{Q}\n\nEXPLANATION:\nWith the range the index can be used.\n- YEAR() removed\n- Fewer columns\n\nINDEX SUGGESTIONS:\nCreate a covering index on dbo.Orders(OrderDate) if this query runs often", Q);
        yield return Case("Optimize", $"OPTIMIZED SQL:\n{Q}\n\nEXPLANATION:\nSELECT * reads every column, WHERE filters late\n\nANNOTATIONS:\nSELECT list: narrowed", Q);
        yield return Case("Fix", "FIXED SQL:\nSELECT 1;\n\nEXPLANATION:\nSet the table name to dbo.Orders (it was misspelled as dbo.Orderz)", "SELECT 1;");
        yield return Case("Fix", "FIXED SQL:\nWith the tables given this query cannot be fixed\n\nEXPLANATION:\nThe table is missing");
        yield return Case("Index Analysis", $"SUMMARY:\nIf OrderDate is filtered often, one index would help (see below)\n\nINDEX SUGGESTIONS:\n{Ix}", Ix);
        yield return Case("Index Analysis", "SUMMARY:\nFine\n\nINDEX SUGGESTIONS:\nCreate a covering index on dbo.Orders(OrderDate)");

        // Text in front of the query, behind it, or on the line right below it.
        yield return Case("Text to SQL", $"Here is the query:\n\n{Q}", Q);
        yield return Case("Text to SQL", $"Here is the query:\n{Q}", Q);
        yield return Case("Text to SQL", $"**Query:**\n{Q}\n\n**Note:** one row per order", Q);
        yield return Case("Text to SQL", $"{Q}\nThis query returns every order.", Q);
        yield return Case("Text to SQL", "SELECT o.OrderID\nFROM dbo.Orders AS o\nThis query returns every order.", "SELECT o.OrderID\nFROM dbo.Orders AS o");
        yield return Case("Text to SQL", $"{Q}\n\nNote: Replace 1997 with the year you need (for example 1998)", Q);
        yield return Case("Text to SQL", $"{Q}\n\nThis returns one row per order (all years)", Q);
        yield return Case("Text to SQL", "SELECT o.OrderID\nFROM dbo.Orders AS o\n\nReturns one row per order (all years)", "SELECT o.OrderID\nFROM dbo.Orders AS o");
        yield return Case("Text to SQL", $"{Q}\n\nSELECT * would also return the other columns", Q);
        yield return Case("Text to SQL", $"{Q}\n- one row per order\n- newest first", Q);
        yield return Case("Text to SQL", $"{Q}\n\nهذا الاستعلام يعيد كل الطلبات", Q);
        yield return Case("Text to SQL", $"First, all of them:\n\n{Q}\n\nOr only the last one:\n\nSELECT MAX(OrderID) FROM dbo.Orders", Q, "SELECT MAX(OrderID) FROM dbo.Orders");
        yield return Case("Text to SQL", $"{Q}\n\nIt doesn't filter.\n\nSELECT 2;", Q, "SELECT 2;");

        // A list of statements: the numbers are not SQL.
        yield return Case("Index Analysis", $"SUMMARY:\nTwo indexes help.\n\nINDEX SUGGESTIONS:\n1. {Ix}\n2. CREATE INDEX b\n   ON t(b)", Ix, "CREATE INDEX b\n   ON t(b)");
        yield return Case("Index Analysis", $"SUMMARY:\nx\n\nINDEX SUGGESTIONS:\n- {Ix}", Ix);

        // What belongs to the query stays with it.
        yield return Case("Optimize", $"OPTIMIZED SQL:\n/*\n * EXPLANATION: faster\n */\n{Q}\n\nEXPLANATION:\nDone.", $"/*\n * EXPLANATION: faster\n */\n{Q}");
        yield return Case("Text to SQL", "CREATE VIEW dbo.v AS\nSELECT 1 AS a;\nGO\n\nSELECT a FROM dbo.v;\nGO", "CREATE VIEW dbo.v AS\nSELECT 1 AS a;\nGO\n\nSELECT a FROM dbo.v;\nGO");
        yield return Case("Text to SQL", "WITH t AS (\n    SELECT 1 AS a -- it's one\n\n)\n\nSELECT a\n\nFROM t\n\nWHERE a = 1\n\nORDER BY a", "WITH t AS (\n    SELECT 1 AS a -- it's one\n\n)\n\nSELECT a\n\nFROM t\n\nWHERE a = 1\n\nORDER BY a");
        yield return Case("Text to SQL", "SELECT a\n  - (SELECT 1)\n  * 2 AS b,\n\nCity\nFROM t", "SELECT a\n  - (SELECT 1)\n  * 2 AS b,\n\nCity\nFROM t");
        yield return Case("Text to SQL", "BEGIN TRY\n    EXEC dbo.p;\nEND TRY\nBEGIN CATCH\n    PRINT 'It failed. Try again.';\n    THROW;\nEND CATCH;\n\nretry:\nUPDATE t SET a = 1;", "BEGIN TRY\n    EXEC dbo.p;\nEND TRY\nBEGIN CATCH\n    PRINT 'It failed. Try again.';\n    THROW;\nEND CATCH;\n\nretry:\nUPDATE t SET a = 1;");
        yield return Case("Text to SQL", "CREATE FUNCTION f() RETURNS int AS $$\nBEGIN\n    x := 1;\n\n    RETURN x;\nEND;\n$$ LANGUAGE plpgsql;", "CREATE FUNCTION f() RETURNS int AS $$\nBEGIN\n    x := 1;\n\n    RETURN x;\nEND;\n$$ LANGUAGE plpgsql;");
        yield return Case("Text to SQL", "-- The tables' rows. All of them.\n;WITH [the one] AS (SELECT 1 AS a) SELECT a FROM [the one];", "-- The tables' rows. All of them.\n;WITH [the one] AS (SELECT 1 AS a) SELECT a FROM [the one];");
        yield return Case("Text to SQL", "select name, is_ms_shipped\nfrom sys.objects\nwhere parent_object_id is not null", "select name, is_ms_shipped\nfrom sys.objects\nwhere parent_object_id is not null");

        static object[] Case(string action, string answer, params string[] sql) => new object[] { action, answer, sql };
    }

    [Theory]
    [MemberData(nameof(PlainAnswers))]
    public void Only_the_sql_of_a_plain_answer_can_be_inserted_and_all_of_it(string action, string answer, string[] sql)
    {
        var cut = Run(action, answer);
        Assert.Equal(sql, Code(cut));
        Assert.Equal(sql.Length, Inserts(cut).Count);
    }

    [Theory]
    [InlineData("I'd use this one, SQL Server has it:\nQuery: SELECT a\n  * 2 AS b, '**x**' AS c\nFROM t")]
    [InlineData("The rest of it\nFROM t\n  * 2\nWHERE a = '**x**'")]
    public void Sql_whose_start_is_not_clear_is_shown_as_written_with_Copy_alone(string answer)
    {
        var cut = Run("Text to SQL", answer);
        Assert.Equal(new[] { answer }, Code(cut));
        Assert.Empty(Inserts(cut));
        Assert.Contains(cut.FindAll(".akml-ai-result button"), b => b.TextContent.Trim() == "Copy");
    }

    [Theory]
    [InlineData("SELECT a FROM t")]
    [InlineData("WITH t AS (SELECT 1 AS a) SELECT a FROM t")]
    [InlineData("INSERT INTO dbo.t (a) VALUES (1)")]
    [InlineData("INSERT dbo.t SELECT 1")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("UPDATE TOP (5) dbo.Orders WITH (ROWLOCK) SET Freight = 0")]
    [InlineData("DELETE FROM dbo.t WHERE a = 1")]
    [InlineData("DELETE o FROM dbo.Orders o WHERE o.a = 1")]
    [InlineData("MERGE INTO t AS x USING s ON x.a = s.a WHEN MATCHED THEN DELETE;")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.p AS SELECT 1")]
    [InlineData("CREATE UNIQUE NONCLUSTERED INDEX ix ON t(a)")]
    [InlineData("ALTER TABLE dbo.t ADD a int NULL")]
    [InlineData("DROP TABLE IF EXISTS dbo.t")]
    [InlineData("SET NOCOUNT ON;\nSELECT 1")]
    [InlineData("SET search_path TO sales, public;\nSELECT 1")]
    [InlineData("DECLARE @a int = 1;\nSELECT @a")]
    [InlineData("IF OBJECT_ID('dbo.t') IS NULL SELECT 1")]
    [InlineData("IF EXISTS (SELECT 1 FROM t) PRINT 'yes'")]
    [InlineData("WHILE @i < 5 SET @i += 1")]
    [InlineData("USE Northwind;\nGO\nSELECT 1")]
    [InlineData("EXEC sp_helpindex 'dbo.Orders'")]
    [InlineData("TRUNCATE TABLE dbo.t")]
    [InlineData("GRANT SELECT ON dbo.t TO bob")]
    [InlineData("EXPLAIN (ANALYZE) SELECT 1")]
    [InlineData("(SELECT 1) UNION (SELECT 2)")]
    [InlineData("DO $$ BEGIN PERFORM 1; END $$")]
    [InlineData("DBCC FREEPROCCACHE")]
    public void Every_kind_of_statement_is_known(string sql)
    {
        Assert.Equal(new[] { sql }, Code(Run("Text to SQL", sql)));
    }

    [Theory]
    [InlineData("Use dbo.Orders in place of dbo.Orderz")]
    [InlineData("With an index this runs faster")]
    [InlineData("If OrderDate is filtered often, add one")]
    [InlineData("Set OrderDate to a range (for example 1997)")]
    [InlineData("Create the table first")]
    [InlineData("Create a covering index on dbo.Orders(OrderDate)")]
    [InlineData("Select the rows you need")]
    [InlineData("Update the statistics, then set a new date")]
    [InlineData("Delete the duplicates first")]
    [InlineData("Execute it twice")]
    [InlineData("Grant access to bob")]
    [InlineData("Table names are missing")]
    [InlineData("SELECT is not enough here")]
    [InlineData("OK")]
    public void A_sentence_that_starts_like_a_statement_is_text(string text)
    {
        var cut = Run("Text to SQL", text);
        Assert.Empty(Code(cut));
        Assert.Contains(text, cut.Find(".akml-ai-result").TextContent);

        Assert.Equal(new[] { "SELECT 1;" }, Code(Run("Text to SQL", "SELECT 1;\n\n" + text + (text == "OK" ? "." : ""))));
    }

    [Fact]
    public void Index_suggestions_are_one_block()
    {
        const string two = "CREATE INDEX IX_a ON dbo.t(a) -- Improvement: 80%, Size: 12KB, Write Impact: Low\nCREATE INDEX IX_b ON dbo.t(b) INCLUDE (c)";
        var cut = Run("Index Analysis", "SUMMARY:\nTwo indexes help.\n\nINDEX SUGGESTIONS:\n" + two);
        Assert.Equal(new[] { two }, Code(cut));
    }

    [Fact]
    public void Half_a_query_cannot_be_inserted_while_the_answer_runs()
    {
        var hold = new TaskCompletionSource();
        _answers.Text = "SELECT a FR";
        _answers.Hold = hold.Task;
        var cut = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "x").Add(x => x.OnAcceptResult, _inserted.Add));
        cut.FindAll(".akml-ai-buttons button").Single(b => b.TextContent.Trim() == "Text to SQL").Click();
        cut.WaitForElement("[data-testid=ai-stop]");
        Assert.Empty(Inserts(cut));

        hold.SetResult();
        cut.WaitForAssertion(() => Assert.Single(Inserts(cut)));
    }

    /// <summary>UI test 2026-12-29: a look at Chat stopped the answer without a word and threw the result away.</summary>
    [Fact]
    public void An_answer_goes_on_and_stays_while_Chat_is_in_front()
    {
        var hold = new TaskCompletionSource();
        _answers.Text = "SELECT a FROM t";
        _answers.Hold = hold.Task;
        var cut = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "x").Add(x => x.OnAcceptResult, _inserted.Add));
        cut.FindAll(".akml-ai-buttons button").Single(b => b.TextContent.Trim() == "Text to SQL").Click();
        cut.WaitForElement("[data-testid=ai-stop]");

        cut.Render(p => p.Add(x => x.Shown, false));
        cut.Render(p => p.Add(x => x.Shown, true));   // back while it runs
        cut.Find("[data-testid=ai-stop]");
        cut.Render(p => p.Add(x => x.Shown, false));
        hold.SetResult();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=ai-stop]")));
        cut.Render(p => p.Add(x => x.Shown, true));

        Assert.Equal(new[] { "SELECT a FROM t" }, Code(cut));
        Assert.Empty(cut.FindAll("[data-testid=ai-stopped]"));
    }

    [Fact]
    public void The_headings_of_an_answer_follow_the_headings_of_the_panel()
    {
        // Result is an h3: a level left out reads as a missing section (axe heading-order).
        var cut = Run("Explain", "## First\n\ntext\n\n### Detail\n\ntext\n\n## Second");
        Assert.Equal(new[] { "H4", "H5", "H4" }, cut.FindAll(".akml-ai-result .akml-chat-h").Select(h => h.TagName));
    }

    // ── AI-20 ───────────────────────────────────────────────────────────────────────

    public static IEnumerable<object[]> BrokenOff() => new[]
    {
        new object[] { new AiStreamException(AiStreamFailure.Truncated) },
        new object[] { new System.Net.Http.HttpRequestException("network error") },
    };

    [Theory]
    [MemberData(nameof(BrokenOff))]
    public async Task A_broken_off_answer_is_called_incomplete_where_it_stands_and_only_while_it_does(Exception failure)
    {
        _answers.Then = failure;
        var cut = Run("Explain", "Half an ans");

        Assert.EndsWith(" The result below is incomplete.", cut.Find("[data-testid=ai-error]").TextContent);
        Assert.True(cut.Markup.IndexOf("result below is incomplete", StringComparison.Ordinal) < cut.Markup.IndexOf("Half an ans", StringComparison.Ordinal));

        await cut.InvokeAsync(() => cut.Find("[data-testid=ai-discard]").Click());
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".akml-ai-result")));
        Assert.DoesNotContain("incomplete", cut.Find("[data-testid=ai-error]").TextContent);
        Assert.Contains(JSInterop.Invocations, i => i.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));   // not left on the removed button
    }
}
