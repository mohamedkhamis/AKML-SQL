using AkmlSql.Engine.Refactoring.Operations.Lightweight;
using Xunit;

namespace AkmlSql.Engine.Tests.Refactoring.Operations.Lightweight;

/// <summary>
/// T036 — Unit tests for ConvertOldStyleJoinsOperation.
/// </summary>
public sealed class ConvertOldStyleJoinsTests
{
    private readonly ConvertOldStyleJoinsOperation _op = new();

    [Fact]
    public void ConvertOldStyleJoins_SimpleEquiJoin_ConvertsToInnerJoin()
    {
        const string sql =
            "SELECT o.Id, c.Name FROM dbo.Orders o, dbo.Customers c " +
            "WHERE o.CustomerId = c.CustomerId";

        var ctx = LightweightOperationTestHelper.CreateContext(sql);
        var (result, warnings) = _op.Apply(ctx);

        Assert.Contains("INNER JOIN", result);
        Assert.Contains("ON", result);
        Assert.Contains("o.CustomerId = c.CustomerId", result);
        // The equi-join condition should no longer appear in WHERE
        Assert.DoesNotContain("WHERE", result);
        Assert.Empty(warnings);
    }

    [Fact]
    public void ConvertOldStyleJoins_NonEquiCondition_LeftInWhereWithWarning()
    {
        const string sql =
            "SELECT o.Id FROM dbo.Orders o, dbo.Customers c " +
            "WHERE o.CustomerId = c.CustomerId AND o.OrderDate > '2024-01-01'";

        var ctx = LightweightOperationTestHelper.CreateContext(sql);
        var (result, warnings) = _op.Apply(ctx);

        Assert.Contains("INNER JOIN", result);
        // Non-equi predicate stays in WHERE
        Assert.Contains("WHERE", result);
        Assert.Contains("2024-01-01", result);
        Assert.Equal(new[] { "Condition left in WHERE: o.OrderDate > '2024-01-01'" }, warnings);
    }

    /// <summary>UI test 2026-12-29, GR-9: a condition belongs to the join at which both of its tables are there, and is written once.</summary>
    [Theory]
    [InlineData("three tables",
        "SELECT c.N FROM dbo.Customers c, dbo.Orders o, dbo.OrderDetails d WHERE c.CustomerID = o.CustomerID AND o.OrderID = d.OrderID AND d.Quantity > 50;",
        "SELECT c.N FROM dbo.Customers c|INNER JOIN dbo.Orders o ON c.CustomerID = o.CustomerID|INNER JOIN dbo.OrderDetails d ON o.OrderID = d.OrderID|WHERE d.Quantity > 50;")]
    [InlineData("four tables, the conditions in another order, two for one join",
        "SELECT * FROM A, B, C, D WHERE D.c = C.c AND C.a = A.a AND C.b = B.b AND A.a = B.a",
        "SELECT * FROM A|INNER JOIN B ON A.a = B.a|INNER JOIN C ON C.a = A.a AND C.b = B.b|INNER JOIN D ON D.c = C.c")]
    [InlineData("a table joined only to a later one keeps its place, so SELECT * keeps its columns",
        "SELECT * FROM A a, D d, B b WHERE a.x = b.x AND b.y = d.y",
        "SELECT * FROM A a|CROSS JOIN D d|INNER JOIN B b ON a.x = b.x AND b.y = d.y")]
    [InlineData("no equality at all",
        "SELECT * FROM A a, B b WHERE a.x > b.x",
        "SELECT * FROM A a|CROSS JOIN B b|WHERE a.x > b.x")]
    [InlineData("no WHERE",
        "SELECT * FROM A a, B b ORDER BY a.x",
        "SELECT * FROM A a|CROSS JOIN B b ORDER BY a.x")]
    [InlineData("a query inside the WHERE of another",
        "SELECT 1 FROM A a, B b WHERE a.x = b.x AND EXISTS (SELECT 1 FROM C c, D d WHERE c.y = d.y AND c.z = a.z) ORDER BY a.x",
        "SELECT 1 FROM A a|INNER JOIN B b ON a.x = b.x|WHERE EXISTS (SELECT 1 FROM C c|INNER JOIN D d ON c.y = d.y|WHERE c.z = a.z) ORDER BY a.x")]
    [InlineData("a query in the SELECT list of another",
        "SELECT (SELECT MAX(c.q) FROM C c, D d WHERE c.y = d.y) FROM A a, B b WHERE a.x = b.x",
        "SELECT (SELECT MAX(c.q) FROM C c|INNER JOIN D d ON c.y = d.y) FROM A a|INNER JOIN B b ON a.x = b.x")]
    [InlineData("every kind of condition stays as it was written",
        "SELECT 1 FROM A a, B b WHERE NOT EXISTS (SELECT 1) AND a.i IN (1, 2) AND a.x = b.x AND a.d BETWEEN 1 AND 2 AND a.s LIKE 'x!%' ESCAPE '!' AND a.n IS NOT NULL AND a.y >= ALL (SELECT 1) AND (a.p = 1 OR b.q = 2) AND EXISTS (SELECT 2)",
        "SELECT 1 FROM A a|INNER JOIN B b ON a.x = b.x|WHERE NOT EXISTS (SELECT 1) AND a.i IN (1, 2) AND a.d BETWEEN 1 AND 2 AND a.s LIKE 'x!%' ESCAPE '!' AND a.n IS NOT NULL AND a.y >= ALL (SELECT 1) AND (a.p = 1 OR b.q = 2) AND EXISTS (SELECT 2)")]
    [InlineData("each condition in parentheses",
        "SELECT 1 FROM A a, B b, C c WHERE (a.x = b.x) AND ((b.y = c.y)) AND (a.q > 1)",
        "SELECT 1 FROM A a|INNER JOIN B b ON (a.x = b.x)|INNER JOIN C c ON ((b.y = c.y))|WHERE (a.q > 1)")]
    [InlineData("the conditions in one pair of parentheses",
        "SELECT 1 FROM A a, B b WHERE ( /* link */ a.x = b.x AND (b.q > 2 AND EXISTS (SELECT 1)) -- end|) AND (a.p = 1 OR a.p = 2) ORDER BY 1",
        "SELECT 1 FROM A a|INNER JOIN B b ON a.x = b.x|WHERE b.q > 2 AND EXISTS (SELECT 1) AND (a.p = 1 OR a.p = 2) ORDER BY 1")]
    [InlineData("OR and NOT keep their parentheses",
        "SELECT 1 FROM A a, B b WHERE NOT (a.x = b.x AND a.y = b.y) AND ((a.x = b.x) OR a.z = 1)",
        "SELECT 1 FROM A a|CROSS JOIN B b|WHERE NOT (a.x = b.x AND a.y = b.y) AND ((a.x = b.x) OR a.z = 1)")]
    [InlineData("columns with the schema or the database",
        "SELECT * FROM dbo.A, dbo.B, db.dbo.C WHERE dbo.A.id = dbo.B.id AND db.dbo.C.id = B.id",
        "SELECT * FROM dbo.A|INNER JOIN dbo.B ON dbo.A.id = dbo.B.id|INNER JOIN db.dbo.C ON db.dbo.C.id = B.id")]
    [InlineData("two tables of one name in two schemas",
        "SELECT * FROM dbo.A, sales.A, B WHERE dbo.A.id = sales.A.id AND sales.A.id = B.id",
        "SELECT * FROM dbo.A|INNER JOIN sales.A ON dbo.A.id = sales.A.id|INNER JOIN B ON sales.A.id = B.id")]
    [InlineData("a schema that is called like an alias",
        "SELECT * FROM A AS dbo, dbo.B, C AS c WHERE dbo.B.id = c.id",
        "SELECT * FROM A AS dbo|CROSS JOIN dbo.B|INNER JOIN C AS c ON dbo.B.id = c.id")]
    [InlineData("two statements",
        "SELECT 1 FROM A a, B b WHERE a.x = b.x; SELECT 2 FROM C c, D d WHERE c.y = d.y;",
        "SELECT 1 FROM A a|INNER JOIN B b ON a.x = b.x; SELECT 2 FROM C c|INNER JOIN D d ON c.y = d.y;")]
    public void Every_condition_goes_to_the_join_where_both_tables_are_there(string what, string sql, string expected)
    {
        var (result, _) = _op.Apply(LightweightOperationTestHelper.CreateContext(sql.Replace("|", "\r\n")));

        Assert.True(expected.Replace("|", "\r\n") == result, what + ":\n" + result);
        new Microsoft.SqlServer.TransactSql.ScriptDom.TSql170Parser(true).Parse(new StringReader(result), out var errors);
        Assert.Empty(errors);
    }

    [Fact]
    public void A_table_without_an_equality_is_named_in_the_warnings()
    {
        var (_, warnings) = _op.Apply(LightweightOperationTestHelper.CreateContext("SELECT * FROM A a, B b WHERE a.x > b.x"));

        Assert.Equal(new[] { "Condition left in WHERE: a.x > b.x",
            "No join condition was recognised between B b and the tables before it: written as CROSS JOIN, which returns the same rows." }, warnings);
    }

    /// <summary>FROM and WHERE are written anew: a comment that stood between two conditions is named, not lost in silence.</summary>
    [Fact]
    public void A_comment_that_has_no_place_in_the_joins_is_named_in_the_warnings()
    {
        var (result, warnings) = _op.Apply(LightweightOperationTestHelper.CreateContext(
            "SELECT 1 FROM A /* kept */ a, -- the orders\r\n B b WHERE a.x /* kept too */ = b.x /* only open ones */ AND a.q = 1"));

        Assert.Equal("SELECT 1 FROM A /* kept */ a\r\nINNER JOIN B b ON a.x /* kept too */ = b.x\r\nWHERE a.q = 1", result);
        Assert.Equal(new[] { "Condition left in WHERE: a.q = 1", "Comment not kept: -- the orders", "Comment not kept: /* only open ones */" }, warnings);
    }

    /// <summary>The conversion does not know which table an unqualified column is in; the preview says so.</summary>
    [Fact]
    public void An_equality_without_table_names_stays_and_the_warning_says_why()
    {
        var (result, warnings) = _op.Apply(LightweightOperationTestHelper.CreateContext("SELECT * FROM A a, B b WHERE (id = b.cid) AND kind = 3"));

        Assert.Equal("SELECT * FROM A a\r\nCROSS JOIN B b\r\nWHERE (id = b.cid) AND kind = 3", result);
        Assert.Equal(new[]
        {
            "Condition left in WHERE: (id = b.cid). Write the table's name or alias before both columns to get an INNER JOIN.",
            "Condition left in WHERE: kind = 3",
            "No join condition was recognised between B b and the tables before it: written as CROSS JOIN, which returns the same rows.",
        }, warnings);
    }

    [Fact]
    public void ConvertOldStyleJoins_AnsiJoinInput_ReturnsUnchanged()
    {
        const string sql =
            "SELECT o.Id, c.Name FROM dbo.Orders o " +
            "INNER JOIN dbo.Customers c ON o.CustomerId = c.CustomerId";

        var ctx = LightweightOperationTestHelper.CreateContext(sql);
        var (result, warnings) = _op.Apply(ctx);

        // Already ANSI join — no change
        Assert.Equal(sql, result);
        Assert.Empty(warnings);
    }

    [Fact]
    public void ConvertOldStyleJoins_SingleTable_ReturnsUnchanged()
    {
        const string sql = "SELECT Id, Name FROM dbo.Orders WHERE Id = 1";
        var ctx = LightweightOperationTestHelper.CreateContext(sql);

        var (result, warnings) = _op.Apply(ctx);

        Assert.Equal(sql, result);
        Assert.Empty(warnings);
    }

    [Fact]
    public void ConvertOldStyleJoins_EmptyInput_ReturnsEmpty()
    {
        var ctx = LightweightOperationTestHelper.CreateContext(string.Empty);

        var (result, warnings) = _op.Apply(ctx);

        Assert.Equal(string.Empty, result);
        Assert.Empty(warnings);
    }
}
