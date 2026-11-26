using AkmlSql.Core.Team;
using PgSqlParser;
using PgSqlParser.Utils;

namespace AkmlSql.PostgreSql.Language;

/// <summary>
/// Spec 048 (T104, contracts/statement-classes.md §3): what each statement of a PostgreSQL script needs to run, read from the
/// server's own grammar (<see cref="PgParser"/>). Each top-level statement is classed by its parse node; its line is the line
/// of its first token (parse-tree locations are UTF-8 byte offsets, mapped to the text here). Strings, dollar-quoted bodies and
/// comments are never read as SQL. A script that does not parse is unclassifiable.
/// <para>
/// Temporary objects are scratch space: <c>CREATE TEMP TABLE</c>, <c>SELECT … INTO TEMP</c>, and writes to a temp table the
/// script created (or one named in <c>pg_temp</c>). Statements that would lift a read-only session — setting
/// <c>transaction_read_only</c>, <c>default_transaction_read_only</c>, <c>session_authorization</c> or <c>role</c>,
/// <c>SET SESSION CHARACTERISTICS</c>, <c>RESET ALL</c>, <c>DISCARD</c>, a <c>READ WRITE</c> transaction — are administration.
/// </para>
/// </summary>
public static class PgStatementClassifier
{
    private const string R = StatementClasses.Read, D = StatementClasses.Data, S = StatementClasses.Schema,
        P = StatementClasses.Procedures, A = StatementClasses.Admin;

    public static StatementClassification Classify(string? sql)
    {
        var text = sql ?? string.Empty;
        var parsed = PgParser.Parse(text);
        if (!parsed.Success || parsed.Tree == null) return StatementClassification.Unparseable;

        var context = new Context();
        var statements = new List<ClassifiedStatement>();
        Utf8OffsetMapper? mapper = text.All(c => c < 0x80) ? null : new Utf8OffsetMapper(text);
        foreach (var raw in parsed.Tree.Stmts)
        {
            var location = Math.Max(0, raw.StmtLocation);
            var offset = mapper == null ? Math.Min(location, text.Length)
                : mapper.TryToCharOffset(location, out var chars) ? chars : text.Length;
            var (start, words) = FirstWords(text, offset);
            var (line, _) = PgPositions.ToLineColumn(text, start);
            var classes = ClassesOf(raw.Stmt, context, StatementText(text, raw, mapper, offset));
            statements.Add(new ClassifiedStatement(0, line, line, VerbOf(raw.Stmt, words), StatementClassification.Order(classes)));
        }
        return new StatementClassification(true, statements);
    }

    /// <summary>What the script has set up so far: temp tables it created, statements it prepared.</summary>
    private sealed class Context
    {
        public HashSet<string> TempTables { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, HashSet<string>> Prepared { get; } = new(StringComparer.Ordinal);
    }

    // ── one statement ────────────────────────────────────────────────────────────────────────────────────

    private static HashSet<string> ClassesOf(Node? node, Context context, string text)
    {
        var c = new HashSet<string>(StringComparer.Ordinal);
        if (node == null) { c.Add(A); return c; }
        switch (node.NodeCase)
        {
            case Node.NodeOneofCase.SelectStmt:
            {
                var select = node.SelectStmt;
                if (select.IntoClause is { } into)
                {
                    if (IsTempPersistence(into.Rel)) { c.Add(R); Remember(into.Rel, context); }
                    else { c.Add(S); c.Add(D); }
                }
                else c.Add(R);
                if (HasDataModifyingCte(select.WithClause)) c.Add(D);
                break;
            }
            case Node.NodeOneofCase.InsertStmt:
                c.Add(IsScratch(node.InsertStmt.Relation, context) ? R : D);
                if (HasDataModifyingCte(node.InsertStmt.WithClause)) c.Add(D);
                break;
            case Node.NodeOneofCase.UpdateStmt:
                c.Add(IsScratch(node.UpdateStmt.Relation, context) ? R : D);
                if (HasDataModifyingCte(node.UpdateStmt.WithClause)) c.Add(D);
                break;
            case Node.NodeOneofCase.DeleteStmt:
                c.Add(IsScratch(node.DeleteStmt.Relation, context) ? R : D);
                if (HasDataModifyingCte(node.DeleteStmt.WithClause)) c.Add(D);
                break;
            case Node.NodeOneofCase.MergeStmt:
                c.Add(IsScratch(node.MergeStmt.Relation, context) ? R : D);
                break;
            case Node.NodeOneofCase.TruncateStmt:
                c.Add(node.TruncateStmt.Relations.All(r => r.RangeVar != null && IsScratch(r.RangeVar, context)) ? R : D);
                break;
            case Node.NodeOneofCase.NotifyStmt:
                c.Add(D);
                break;
            case Node.NodeOneofCase.CopyStmt:
            {
                var copy = node.CopyStmt;
                if (copy.IsProgram || !string.IsNullOrEmpty(copy.Filename)) c.Add(A);
                else if (copy.IsFrom) c.Add(IsScratch(copy.Relation, context) ? R : D);
                else c.Add(R);   // COPY … TO STDOUT reads
                break;
            }
            case Node.NodeOneofCase.CreateStmt:
                if (IsTempPersistence(node.CreateStmt.Relation)) { c.Add(R); Remember(node.CreateStmt.Relation, context); }
                else c.Add(S);
                break;
            case Node.NodeOneofCase.CreateTableAsStmt:
            {
                var into = node.CreateTableAsStmt.Into;
                if (IsTempPersistence(into?.Rel)) { c.Add(R); Remember(into!.Rel, context); }
                else { c.Add(S); c.Add(D); }
                break;
            }
            case Node.NodeOneofCase.ExplainStmt:
            {
                var explain = node.ExplainStmt;
                var analyze = explain.Options.Any(o => o.DefElem is { } d && string.Equals(d.Defname, "analyze", StringComparison.OrdinalIgnoreCase));
                if (analyze) foreach (var inner in ClassesOf(explain.Query, context, text)) c.Add(inner);   // EXPLAIN ANALYZE runs it
                else c.Add(R);
                break;
            }
            case Node.NodeOneofCase.VariableSetStmt:
                c.Add(LiftsReadOnly(node.VariableSetStmt, text) ? A : R);
                break;
            case Node.NodeOneofCase.TransactionStmt:
                c.Add(ReadsWrite(text) ? A : R);
                break;
            case Node.NodeOneofCase.VariableShowStmt:
            case Node.NodeOneofCase.FetchStmt:
            case Node.NodeOneofCase.ClosePortalStmt:
            case Node.NodeOneofCase.ListenStmt:
            case Node.NodeOneofCase.UnlistenStmt:
            case Node.NodeOneofCase.DeallocateStmt:
                c.Add(R);
                break;
            case Node.NodeOneofCase.DeclareCursorStmt:
                c.Add(R);
                foreach (var inner in ClassesOf(node.DeclareCursorStmt.Query, context, text)) c.Add(inner);
                break;
            case Node.NodeOneofCase.PrepareStmt:
            {
                var prepared = ClassesOf(node.PrepareStmt.Query, context, text);
                context.Prepared[node.PrepareStmt.Name ?? string.Empty] = prepared;
                foreach (var inner in prepared) c.Add(inner);
                break;
            }
            case Node.NodeOneofCase.ExecuteStmt:
                if (context.Prepared.TryGetValue(node.ExecuteStmt.Name ?? string.Empty, out var known)) foreach (var k in known) c.Add(k);
                else c.Add(P);
                break;
            case Node.NodeOneofCase.CallStmt:
                c.Add(P);
                break;
            default:
            {
                var name = node.NodeCase.ToString();
                c.Add(AdminNodes.Contains(name) ? A : IsSchemaNode(name) ? S : A);
                break;
            }
        }
        return c;
    }

    /// <summary>Administration whatever its name says (statement-classes.md §3), checked before the CREATE/ALTER/DROP rule.</summary>
    private static readonly HashSet<string> AdminNodes = new(StringComparer.Ordinal)
    {
        "DoStmt", "GrantStmt", "GrantRoleStmt", "CreateRoleStmt", "AlterRoleStmt", "AlterRoleSetStmt", "DropRoleStmt",
        "AlterDefaultPrivilegesStmt", "CreatedbStmt", "DropdbStmt", "AlterDatabaseStmt", "AlterDatabaseSetStmt",
        "AlterDatabaseRefreshCollStmt", "AlterSystemStmt", "LoadStmt", "CreateExtensionStmt", "AlterExtensionStmt",
        "AlterExtensionContentsStmt", "CreateFdwStmt", "AlterFdwStmt", "CreateForeignServerStmt", "AlterForeignServerStmt",
        "CreateUserMappingStmt", "AlterUserMappingStmt", "DropUserMappingStmt", "CreateSubscriptionStmt",
        "AlterSubscriptionStmt", "DropSubscriptionStmt", "CreatePublicationStmt", "AlterPublicationStmt", "CheckPointStmt",
        "CreateTableSpaceStmt", "DropTableSpaceStmt", "AlterTableSpaceOptionsStmt", "ReassignOwnedStmt", "DropOwnedStmt",
        "CreateEventTrigStmt", "AlterEventTrigStmt", "CreatePlangStmt", "ImportForeignSchemaStmt", "AlterOwnerStmt",
        "SecLabelStmt", "DiscardStmt", "LockStmt",
    };

    private static readonly HashSet<string> SchemaNodes = new(StringComparer.Ordinal)
    {
        "RenameStmt", "CommentStmt", "IndexStmt", "RefreshMatViewStmt", "ReindexStmt", "VacuumStmt", "ClusterStmt", "ViewStmt",
        "DefineStmt", "CompositeTypeStmt", "RuleStmt", "AlterObjectSchemaStmt", "AlterObjectDependsStmt", "CreateCastStmt",
    };

    private static bool IsSchemaNode(string name) =>
        SchemaNodes.Contains(name)
        || name.StartsWith("Create", StringComparison.Ordinal)
        || name.StartsWith("Alter", StringComparison.Ordinal)
        || name.StartsWith("Drop", StringComparison.Ordinal);

    // ── scratch space ────────────────────────────────────────────────────────────────────────────────────

    private static bool IsTempPersistence(RangeVar? relation) =>
        relation != null && (relation.Relpersistence == "t" || string.Equals(relation.Schemaname, "pg_temp", StringComparison.OrdinalIgnoreCase));

    private static void Remember(RangeVar? relation, Context context)
    {
        if (relation?.Relname is { Length: > 0 } name) context.TempTables.Add(name);
    }

    /// <summary>A temp table: in <c>pg_temp</c>, or one the script created, named without a schema.</summary>
    private static bool IsScratch(RangeVar? relation, Context context) =>
        relation != null
        && (string.Equals(relation.Schemaname, "pg_temp", StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrEmpty(relation.Schemaname) && context.TempTables.Contains(relation.Relname ?? string.Empty)));

    private static bool HasDataModifyingCte(WithClause? with) =>
        with != null && with.Ctes.Any(cte => cte.CommonTableExpr?.Ctequery is { } q
            && q.NodeCase is Node.NodeOneofCase.InsertStmt or Node.NodeOneofCase.UpdateStmt or Node.NodeOneofCase.DeleteStmt
                or Node.NodeOneofCase.MergeStmt);

    // ── read-only lifting (R12) ──────────────────────────────────────────────────────────────────────────

    private static readonly HashSet<string> LiftingSettings = new(StringComparer.OrdinalIgnoreCase)
    {
        "default_transaction_read_only", "transaction_read_only", "session_authorization", "role", "SESSION CHARACTERISTICS",
    };

    private static bool LiftsReadOnly(VariableSetStmt set, string text)
    {
        if (set.Kind == VariableSetKind.VarResetAll) return true;
        if (LiftingSettings.Contains(set.Name ?? string.Empty)) return true;
        return ReadsWrite(text);
    }

    /// <summary><c>READ WRITE</c> in a transaction or <c>SET TRANSACTION</c> statement, read from its words (not inside a string).</summary>
    private static bool ReadsWrite(string text)
    {
        string? previous = null;
        foreach (var token in PgLexicalScanner.Scan(text))
        {
            if (token.Kind != PgTokenKind.Identifier) continue;
            var word = text[token.Start..token.End];
            if (string.Equals(word, "WRITE", StringComparison.OrdinalIgnoreCase) && string.Equals(previous, "READ", StringComparison.OrdinalIgnoreCase))
                return true;
            previous = word;
        }
        return false;
    }

    // ── text, lines and verbs ────────────────────────────────────────────────────────────────────────────

    private static string StatementText(string text, RawStmt raw, Utf8OffsetMapper? mapper, int start)
    {
        if (raw.StmtLen <= 0) return text[start..];
        var endByte = raw.StmtLocation + raw.StmtLen;
        var end = mapper == null ? Math.Min(endByte, text.Length) : mapper.TryToCharOffset(endByte, out var chars) ? chars : text.Length;
        return text[start..Math.Max(start, end)];
    }

    /// <summary>The offset of the statement's first token (a location includes the whitespace and comments after the previous
    /// statement) and its first words, upper-cased.</summary>
    private static (int Start, List<string> Words) FirstWords(string text, int from)
    {
        var words = new List<string>();
        var start = -1;
        foreach (var token in PgLexicalScanner.Scan(text[from..]))
        {
            if (token.Kind is PgTokenKind.Whitespace or PgTokenKind.LineComment or PgTokenKind.BlockComment) continue;
            if (start < 0) start = from + token.Start;
            if (token.Kind is PgTokenKind.Semicolon) break;
            if (token.Kind == PgTokenKind.Identifier) words.Add(text.Substring(from + token.Start, token.End - token.Start).ToUpperInvariant());
            else break;
            if (words.Count >= 4) break;
        }
        return (start < 0 ? from : start, words);
    }

    private static readonly HashSet<string> TwoWordVerbs = new(StringComparer.Ordinal) { "CREATE", "ALTER", "DROP" };

    /// <summary>The statement's first one or two keywords, in capitals: <c>UPDATE</c>, <c>CREATE TABLE</c>, <c>DO</c>.</summary>
    private static string VerbOf(Node? node, List<string> words)
    {
        if (words.Count == 0) return string.Empty;
        var first = words[0];
        if (first == "WITH")
        {
            return node?.NodeCase switch
            {
                Node.NodeOneofCase.InsertStmt => "INSERT",
                Node.NodeOneofCase.UpdateStmt => "UPDATE",
                Node.NodeOneofCase.DeleteStmt => "DELETE",
                Node.NodeOneofCase.MergeStmt => "MERGE",
                _ => "SELECT",
            };
        }
        if (!TwoWordVerbs.Contains(first) || words.Count < 2) return first;
        // CREATE OR REPLACE FUNCTION reads as CREATE FUNCTION.
        if (first == "CREATE" && words[1] == "OR" && words.Count > 3) return "CREATE " + words[3];
        return first + " " + words[1];
    }
}
