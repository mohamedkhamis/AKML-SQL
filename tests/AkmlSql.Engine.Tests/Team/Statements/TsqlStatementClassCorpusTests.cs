using System.Text.Json;
using AkmlSql.Engine.Team.Statements;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Statements;

/// <summary>
/// Spec 048 (T097, SC-004, contracts/statement-classes.md §6): the T-SQL corpus gate. Every script in
/// <c>tests/fixtures/statement-classes/tsql</c> is classified and must match its <c>.expected.json</c> exactly — the line of
/// every statement, its classes, and whether the script could be read at all.
/// </summary>
public sealed class TsqlStatementClassCorpusTests
{
    private static readonly TsqlStatementClassifier Classifier = new();

    internal static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AKML-SQL.slnx"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root (AKML-SQL.slnx) not found.");
    }

    private static string Folder => Path.Combine(RepoRoot(), "tests", "fixtures", "statement-classes", "tsql");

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

        var actual = Classifier.Classify(sql);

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
                     "001-read", "002-temp-objects", "003-dml", "004-select-into", "005-ddl", "006-exec-proc", "007-dynamic-sql",
                     "008-openrowset", "009-security", "010-server-admin", "011-use", "012-three-part-names", "013-nested-blocks",
                     "014-keywords-in-strings-and-comments", "015-unparseable", "016-insert-exec", "017-create-procedure-body",
                     "018-go-batches", "019-temp-named-aliases", "020-output-into-and-nested-dml", "021-output-into",
                     "022-system-procedures", "023-aliases-of-temp-tables", "024-names-that-equal-a-temp-name",
                     "025-ctes-over-temp-tables",
                 })
            Assert.Contains(name, names);
    }

    [Theory]
    [InlineData("UPDATE dbo.T SET a = 1;", "UPDATE")]
    [InlineData("  -- note\r\n create table dbo.T (id int);", "CREATE TABLE")]
    [InlineData("EXECUTE dbo.p;", "EXEC")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.p AS SELECT 1;", "CREATE PROCEDURE")]
    [InlineData("WITH x AS (SELECT 1 AS a) DELETE FROM x;", "DELETE")]
    [InlineData("UPDATE STATISTICS dbo.T;", "UPDATE STATISTICS")]
    [InlineData("TRUNCATE TABLE dbo.T;", "TRUNCATE TABLE")]
    [InlineData("EXECUTE AS USER = 'dbo';", "EXECUTE AS")]
    [InlineData("SELECT * INTO dbo.Copy FROM dbo.T;", "SELECT INTO")]            // UI review TM12: the refusal names it
    [InlineData("WITH x AS (SELECT 1 AS a) SELECT a INTO dbo.Copy FROM x;", "SELECT INTO")]
    public void The_verb_is_the_first_one_or_two_keywords_in_capitals(string sql, string verb)
    {
        Assert.Equal(verb, Assert.Single(Classifier.Classify(sql).Statements).Verb);
    }

    [Fact]
    public void Use_and_three_part_names_report_the_databases_they_name()
    {
        var statements = Classifier.Classify("USE Sales;\nSELECT * FROM Archive.dbo.Orders o JOIN dbo.T t ON 1 = 1;").Statements;

        Assert.Equal(new[] { "Sales" }, statements[0].Databases);
        Assert.Equal(new[] { "Archive" }, statements[1].Databases);
    }

    [Fact]
    public void A_statement_in_a_later_batch_carries_its_batch_and_its_line_in_that_batch()
    {
        var statements = Classifier.Classify("SELECT 1;\nGO\n\nDELETE FROM dbo.T;").Statements;

        Assert.Equal((1, 4, 2), (statements[1].BatchIndex, statements[1].Line, statements[1].BatchLine));
    }
}
