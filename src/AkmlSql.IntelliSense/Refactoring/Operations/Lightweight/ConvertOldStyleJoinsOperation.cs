using System.Text;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace AkmlSql.Engine.Refactoring.Operations.Lightweight;

/// <summary>
/// Converts old-style comma-separated joins in the FROM clause to explicit INNER JOIN ... ON syntax.
/// Any other condition is left in the WHERE clause with a warning. The tables keep their order (SELECT * keeps its columns):
/// an equality goes to the first join at which both of its tables are there, and is written once; a table for which none was
/// recognised becomes a CROSS JOIN (UI test 2026-12-29, GR-9).
/// </summary>
public class ConvertOldStyleJoinsOperation : ILightweightOperation
{
    public (string modifiedText, string[] warnings) Apply(RefactoringContext context)
    {
        try
        {
            if (string.IsNullOrEmpty(context.DocumentText))
                return (context.DocumentText, []);

            var script = context.Script;
            if (script == null)
                return (context.DocumentText, []);

            var collector = new QuerySpecCollector();
            script.Accept(collector);

            if (collector.Specs.Count == 0)
                return (context.DocumentText, []);

            var warnings = new List<string>();
            var oldStyleSpecs = collector.Specs
                .Where(IsOldStyleJoin)
                .Where(spec => !context.HasSelection ||
                    (spec.StartOffset >= context.SelectionStart &&
                     spec.StartOffset < context.SelectionStart + context.SelectionLength))
                .OrderBy(spec => spec.FromClause!.StartOffset)
                .ToList();

            if (oldStyleSpecs.Count == 0)
                return (context.DocumentText, []);

            var text = Render(0, context.DocumentText.Length, context.DocumentText, oldStyleSpecs, warnings);

            return (text, [.. warnings]);
        }
        catch (Exception)
        {
            return (context.DocumentText, []);
        }
    }

    private static bool IsOldStyleJoin(QuerySpecification spec)
    {
        if (spec.FromClause == null) return false;
        var refs = spec.FromClause.TableReferences;
        // Old-style = multiple NamedTableReference items at top level (no JoinTableReference)
        return refs != null &&
               refs.Count >= 2 &&
               refs.All(r => r is NamedTableReference) &&
               !refs.Any(r => r is JoinTableReference);
    }

    /// <summary>A range of the original text with the queries in it rewritten. A query can hold another one (in its WHERE or
    /// its SELECT list), so every offset is one of the original text and nothing is spliced into text already changed.</summary>
    private static string Render(int start, int end, string text, List<QuerySpecification> specs, List<string> warnings)
    {
        var sb = new StringBuilder();
        var position = start;
        foreach (var spec in specs)
        {
            var from = spec.FromClause!.StartOffset;
            var until = EndOf((TSqlFragment?)spec.WhereClause ?? spec.FromClause);
            if (from < position || until > end) continue; // outside the range, or inside a query already written
            sb.Append(text, position, from - position);
            sb.Append(RewriteJoins(spec, text, specs, warnings));
            position = until;
        }
        return sb.Append(text, position, end - position).ToString();
    }

    private static int EndOf(TSqlFragment fragment) => fragment.StartOffset + fragment.FragmentLength;

    /// <summary>The FROM and WHERE clauses of one query with explicit joins.</summary>
    private static string RewriteJoins(
        QuerySpecification spec,
        string originalText,
        List<QuerySpecification> specs,
        List<string> warnings)
    {
        var tableRefs = spec.FromClause!.TableReferences.Cast<NamedTableReference>().ToList();

        // Each condition of WHERE goes to the join at which its last table arrives, or stays.
        var on = tableRefs.Select(_ => new List<string>()).ToList();
        var left = new List<string>();
        foreach (var (predicate, start, end) in Conditions(spec.WhereClause))
        {
            if (JoinPlace(predicate, tableRefs) is { } place)
            {
                on[place].Add(originalText[start..end]);
                continue;
            }
            warnings.Add($"Condition left in WHERE: {originalText[start..end]}" + (NeedsTableNames(predicate)
                ? ". Write the table's name or alias before both columns to get an INNER JOIN." : string.Empty));
            left.Add(Render(start, end, originalText, specs, warnings));
        }

        var sb = new StringBuilder("FROM ").Append(GetTableRefText(tableRefs[0], originalText));
        for (int i = 1; i < tableRefs.Count; i++)
        {
            var table = GetTableRefText(tableRefs[i], originalText);
            if (on[i].Count > 0)
            {
                sb.Append("\r\nINNER JOIN ").Append(table).Append(" ON ").Append(string.Join(" AND ", on[i]));
                continue;
            }
            sb.Append("\r\nCROSS JOIN ").Append(table);
            warnings.Add($"No join condition was recognised between {table} and the tables before it: written as CROSS JOIN, which returns the same rows.");
        }

        if (left.Count > 0) sb.Append("\r\nWHERE ").Append(string.Join(" AND ", left));

        // The clauses are written anew: a comment between two tables or two conditions has no place in them.
        var rewritten = sb.ToString();
        var last = ((TSqlFragment?)spec.WhereClause ?? spec.FromClause).LastTokenIndex;
        for (int i = spec.FromClause.FirstTokenIndex; i <= last; i++)
            if (spec.ScriptTokenStream[i] is { TokenType: TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment } comment
                && !rewritten.Contains(comment.Text, StringComparison.Ordinal))
                warnings.Add($"Comment not kept: {comment.Text.Trim()}");
        return rewritten;
    }

    private static string GetTableRefText(NamedTableReference tr, string text)
    {
        return text.Substring(tr.StartOffset, tr.FragmentLength);
    }

    /// <summary>
    /// The conditions AND connects in a WHERE clause, also those in parentheses (UI test 2026-12-29, GR-9), each with its range in
    /// the text: from the token after WHERE or AND to the token before the next AND. A fragment's own range is not enough:
    /// ScriptDom's EXISTS predicate starts at its parenthesis.
    /// </summary>
    private static List<(BooleanExpression Predicate, int Start, int End)> Conditions(WhereClause? where)
    {
        var found = new List<(BooleanExpression, int, int)>();
        if (where?.SearchCondition == null) return found;
        var tokens = where.ScriptTokenStream;
        Split(where.SearchCondition, where.FirstTokenIndex + 1, where.LastTokenIndex); // after WHERE
        return found;

        void Split(BooleanExpression expression, int first, int last)
        {
            while (IsTrivia(tokens[first])) first++;
            while (IsTrivia(tokens[last])) last--;
            if (IsAnd(expression))
            {
                var both = (BooleanBinaryExpression)expression;
                var and = both.FirstExpression.LastTokenIndex + 1;
                while (tokens[and].TokenType != TSqlTokenType.And) and++;
                Split(both.FirstExpression, first, and - 1);
                Split(both.SecondExpression, and + 1, last);
            }
            else if (expression is BooleanParenthesisExpression parenthesis && IsAnd(WithoutParentheses(parenthesis)))
                Split(parenthesis.Expression, first + 1, last - 1);
            else
                found.Add((expression, tokens[first].Offset, tokens[last].Offset + tokens[last].Text.Length));
        }

        static bool IsAnd(BooleanExpression expression) =>
            expression is BooleanBinaryExpression { BinaryExpressionType: BooleanBinaryExpressionType.And };

        static bool IsTrivia(TSqlParserToken token) =>
            token.TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment;
    }

    private static BooleanExpression WithoutParentheses(BooleanExpression expression)
    {
        while (expression is BooleanParenthesisExpression parenthesis) expression = parenthesis.Expression;
        return expression;
    }

    /// <summary>The columns of <c>column = column</c>; null for any other condition.</summary>
    private static (IList<Identifier> First, IList<Identifier> Second)? ColumnEquality(BooleanExpression predicate) =>
        WithoutParentheses(predicate) is BooleanComparisonExpression
        {
            ComparisonType: BooleanComparisonType.Equals,
            FirstExpression: ColumnReferenceExpression { MultiPartIdentifier.Identifiers: { } first },
            SecondExpression: ColumnReferenceExpression { MultiPartIdentifier.Identifiers: { } second },
        } ? (first, second) : null;

    /// <summary>For an equality between columns of two tables of FROM: the place of the later one. Null for anything else.</summary>
    private static int? JoinPlace(BooleanExpression predicate, List<NamedTableReference> tables) =>
        ColumnEquality(predicate) is { } columns && TableOf(columns.First, tables) is { } one && TableOf(columns.Second, tables) is { } other
        && one != other ? Math.Max(one, other) : null;

    private static bool NeedsTableNames(BooleanExpression predicate) =>
        ColumnEquality(predicate) is { } columns && (columns.First.Count == 1 || columns.Second.Count == 1);

    /// <summary>The place in FROM of the table a column is written with: <c>alias.Column</c>, <c>Table.Column</c>, or
    /// <c>dbo.Table.Column</c> (a table with an alias has no other name). Null when none, or more than one, has that name.</summary>
    private static int? TableOf(IList<Identifier> column, List<NamedTableReference> tables)
    {
        if (column.Count < 2) return null;
        var found = Enumerable.Range(0, tables.Count).Where(i => IsCalled(tables[i], column)).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    private static bool IsCalled(NamedTableReference table, IList<Identifier> column)
    {
        var name = column[^2].Value;
        if (table.Alias != null) return column.Count == 2 && Same(table.Alias.Value, name);
        var own = table.SchemaObject;
        return Same(own?.BaseIdentifier?.Value, name)
            && (column.Count < 3 || Fits(own!.SchemaIdentifier, column[^3]))
            && (column.Count < 4 || Fits(own!.DatabaseIdentifier, column[^4]));

        static bool Same(string? one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

        // FROM may leave the schema out, and the column may (Db..Table.Column).
        static bool Fits(Identifier? inFrom, Identifier? written) =>
            string.IsNullOrEmpty(inFrom?.Value) || string.IsNullOrEmpty(written?.Value) || Same(inFrom.Value, written.Value);
    }

    private sealed class QuerySpecCollector : TSqlFragmentVisitor
    {
        public List<QuerySpecification> Specs { get; } = [];
        public override void Visit(QuerySpecification node)
        {
            Specs.Add(node);
        }
    }
}
