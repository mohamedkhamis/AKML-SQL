using System.Text.Json;
using AkmlSql.PostgreSql.Language;
using AkmlSql.PostgreSql.Tests.Formatting;
using Xunit;

namespace AkmlSql.PostgreSql.Tests.Language;

/// <summary>
/// Spec 048 (T098, SC-004, contracts/statement-classes.md §6): the PostgreSQL corpus gate. Every script in
/// <c>tests/fixtures/statement-classes/postgresql</c> is classified and must match its <c>.expected.json</c> exactly — the
/// line of every statement, its classes, and whether the script parses.
/// </summary>
[Trait("Category", "StatementClasses")]
public sealed class PgStatementClassCorpusTests
{
    private static string Folder => Path.Combine(PgFormatTestStyles.RepoRoot(), "tests", "fixtures", "statement-classes", "postgresql");

    public static IEnumerable<object[]> Cases() =>
        Directory.EnumerateFiles(Folder, "*.sql").OrderBy(f => f, StringComparer.Ordinal).Select(f => new object[] { Path.GetFileName(f) });

    private sealed record Expected(ExpectedStatement[] Statements, bool Parseable);

    private sealed record ExpectedStatement(int Line, string[] Classes);

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_statement_has_the_expected_line_and_classes(string file)
    {
        var sql = File.ReadAllText(Path.Combine(Folder, file));
        var expected = JsonSerializer.Deserialize<Expected>(
            File.ReadAllText(Path.Combine(Folder, Path.ChangeExtension(file, ".expected.json"))),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        var actual = PgStatementClassifier.Classify(sql);

        Assert.Equal(expected.Parseable, actual.Parseable);
        Assert.Equal(
            expected.Statements.Select(s => $"{s.Line}: {string.Join(",", s.Classes)}"),
            actual.Statements.Select(s => $"{s.Line}: {string.Join(",", s.Classes)}"));
    }

    [Fact]
    public void The_corpus_covers_every_file_the_contract_names()
    {
        var names = Directory.EnumerateFiles(Folder, "*.sql").Select(Path.GetFileNameWithoutExtension).ToHashSet();
        foreach (var name in new[]
                 {
                     "001-read", "002-data-modifying-cte", "003-dml-copy", "004-ddl", "005-temp-tables", "006-call-execute",
                     "007-do-block", "008-admin", "009-read-only-lifting", "010-dollar-quoted", "011-unparseable", "012-set-config", "013-scratch-by-name",
                     "014-server-functions",
                 })
            Assert.Contains(name, names);
    }

    [Theory]
    [InlineData("update orders set id = 1;", "UPDATE")]
    [InlineData("  -- note\n create table t (id int);", "CREATE TABLE")]
    [InlineData("CREATE OR REPLACE FUNCTION f() RETURNS int LANGUAGE sql AS 'SELECT 1';", "CREATE FUNCTION")]
    [InlineData("WITH x AS (SELECT 1 AS a) DELETE FROM orders;", "DELETE")]
    [InlineData("DO $$ BEGIN END $$;", "DO")]
    [InlineData("SELECT * INTO copy FROM orders;", "SELECT INTO")]                // UI review TM12: the refusal names it
    public void The_verb_is_the_first_one_or_two_keywords_in_capitals(string sql, string verb)
    {
        Assert.Equal(verb, Assert.Single(PgStatementClassifier.Classify(sql).Statements).Verb);
    }

    /// <summary>UI test 2026-12-29, GR-12: a script that does not parse says where and why, as the T-SQL classifier does.</summary>
    [Theory]
    [InlineData("SELECT * FRM orders;", 1, 10, "syntax error at or near \"FRM\"")]
    [InlineData("SELECT 1;\nSELECT '😀' AS a;\nSELEC 2;", 3, 1, "syntax error at or near \"SELEC\"")]
    [InlineData("SELECT (1", 1, 10, "syntax error at end of input")]
    public void A_script_that_does_not_parse_carries_the_parsers_error(string sql, int line, int column, string message)
    {
        var classification = PgStatementClassifier.Classify(sql);

        Assert.False(classification.Parseable);
        var error = Assert.Single(classification.SyntaxErrors);
        Assert.Equal((line, column, message), (error.Line, error.Column, error.Message));
    }

    [Fact]
    public void Lines_count_characters_outside_the_basic_plane_once()
    {
        // The emoji takes four UTF-8 bytes and two UTF-16 units; the second statement still starts on line 3.
        var statements = PgStatementClassifier.Classify("SELECT '😀😀';\n\nDELETE FROM orders;").Statements;

        Assert.Equal(new[] { 1, 3 }, statements.Select(s => s.Line));
        Assert.Equal("DELETE", statements[1].Verb);
    }
}
