using AkmlSql.Core.Team;
using AkmlSql.Engine.Parser;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace AkmlSql.Engine.Team.Statements;

/// <summary>
/// Spec 048 (T103, contracts/statement-classes.md §2): what each statement of a T-SQL script needs to run. The script is split
/// on GO as Execute splits it (<see cref="TsqlParserService.SplitBatches"/>); each batch is parsed with ScriptDom; every
/// statement is listed with its script line, its verb, its classes and the databases it names. <c>IF</c>, <c>WHILE</c>,
/// <c>BEGIN…END</c> and <c>TRY…CATCH</c> are looked into; the body of a <c>CREATE PROCEDURE</c>, <c>FUNCTION</c>,
/// <c>TRIGGER</c> or <c>VIEW</c> is not — defining one is a schema change. A batch that does not parse makes the whole script
/// unclassifiable. Text in strings and comments is never read as SQL: the parse tree decides.
/// </summary>
public sealed class TsqlStatementClassifier
{
    private readonly TsqlParserService _parser;

    public TsqlStatementClassifier(TsqlParserService? parser = null) => _parser = parser ?? new TsqlParserService();

    public StatementClassification Classify(string? sql)
    {
        var split = _parser.SplitBatches(sql ?? string.Empty);
        if (split.SeparatorError != null) return StatementClassification.Unparseable;
        var statements = new List<ClassifiedStatement>();
        foreach (var batch in split.Batches)
        {
            if (string.IsNullOrWhiteSpace(batch.Text)) continue;
            var script = _parser.Parse(batch.Text, out var errors);
            if (script == null || errors.Count > 0) return StatementClassification.Unparseable;
            foreach (var parsed in script.Batches)
            foreach (var statement in parsed.Statements)
                Walk(statement, batch, statements);
        }
        return new StatementClassification(true, statements);
    }

    // ── the walk ─────────────────────────────────────────────────────────────────────────────────────────

    private static void Walk(TSqlStatement statement, AkmlSql.Engine.Parser.SqlBatchSpan batch, List<ClassifiedStatement> into)
    {
        switch (statement)
        {
            case BeginEndBlockStatement block:   // BEGIN ATOMIC … END too
                WalkAll(block.StatementList?.Statements, batch, into);
                return;
            case TryCatchStatement tryCatch:
                WalkAll(tryCatch.TryStatements?.Statements, batch, into);
                WalkAll(tryCatch.CatchStatements?.Statements, batch, into);
                return;
            case IfStatement ifStatement:
            {
                var found = new Found();
                found.Classes.Add(StatementClasses.Read);
                Scan(ifStatement.Predicate, found);
                into.Add(Make(ifStatement, batch, found));
                if (ifStatement.ThenStatement != null) Walk(ifStatement.ThenStatement, batch, into);
                if (ifStatement.ElseStatement != null) Walk(ifStatement.ElseStatement, batch, into);
                return;
            }
            case WhileStatement whileStatement:
            {
                var found = new Found();
                found.Classes.Add(StatementClasses.Read);
                Scan(whileStatement.Predicate, found);
                into.Add(Make(whileStatement, batch, found));
                if (whileStatement.Statement != null) Walk(whileStatement.Statement, batch, into);
                return;
            }
            default:
                into.Add(Make(statement, batch, ClassesOf(statement)));
                return;
        }
    }

    private static void WalkAll(IEnumerable<TSqlStatement>? statements, AkmlSql.Engine.Parser.SqlBatchSpan batch, List<ClassifiedStatement> into)
    {
        foreach (var s in statements ?? Array.Empty<TSqlStatement>()) Walk(s, batch, into);
    }

    private static ClassifiedStatement Make(TSqlStatement statement, AkmlSql.Engine.Parser.SqlBatchSpan batch, Found found)
    {
        var batchLine = Math.Max(1, statement.StartLine);
        return new ClassifiedStatement(batch.Index, batch.StartLine + batchLine - 1, batchLine, VerbOf(statement),
            StatementClassification.Order(found.Classes), found.Databases.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    private sealed class Found
    {
        public HashSet<string> Classes { get; } = new(StringComparer.Ordinal);
        public List<string> Databases { get; } = new();
    }

    // ── one statement ────────────────────────────────────────────────────────────────────────────────────

    private static Found ClassesOf(TSqlStatement statement)
    {
        var found = new Found();
        var c = found.Classes;
        var scan = true;
        var writesPermanent = Writes.ReachPermanent(statement);
        switch (statement)
        {
            case SelectStatement select:
                if (select.Into != null && !IsTemp(select.Into)) { c.Add(StatementClasses.Schema); c.Add(StatementClasses.Data); }
                else c.Add(StatementClasses.Read);
                break;
            case UseStatement use:
                c.Add(StatementClasses.Read);
                if (use.DatabaseName?.Value is { Length: > 0 } db) found.Databases.Add(db);
                break;
            case CreateTableStatement create when IsTemp(create.SchemaObjectName):
                c.Add(StatementClasses.Read);
                break;
            case DropTableStatement drop when drop.Objects.Count > 0 && drop.Objects.All(IsTemp):
                c.Add(StatementClasses.Read);
                break;
            case TruncateTableStatement truncate:
                c.Add(IsTemp(truncate.TableName) ? StatementClasses.Read : StatementClasses.Data);
                break;
            case InsertStatement or UpdateStatement or DeleteStatement or MergeStatement:
                c.Add(writesPermanent ? StatementClasses.Data : StatementClasses.Read);
                if (statement is InsertStatement { InsertSpecification.InsertSource: ExecuteInsertSource exec }) ExecClasses(exec.Execute, c);
                break;
            case WaitForStatement { Statement: not null }:
                // WAITFOR (RECEIVE …) takes messages off a Service Broker queue, as RECEIVE alone does.
                c.Add(StatementClasses.Admin);
                break;
            case BulkInsertStatement or InsertBulkStatement or UpdateTextStatement or WriteTextStatement:
                c.Add(StatementClasses.Data);
                break;
            case ExecuteStatement execute:
                ExecClasses(execute.ExecuteSpecification, c);
                break;
            case TriggerStatementBody trigger when trigger.TriggerObject?.TriggerScope == TriggerScope.AllServer:
                c.Add(StatementClasses.Admin);
                scan = false;
                break;
            case DropTriggerStatement dropTrigger when dropTrigger.TriggerScope == TriggerScope.AllServer:
                c.Add(StatementClasses.Admin);
                break;
            case ProcedureStatementBodyBase or TriggerStatementBody or ViewStatementBody:
                // A definition is a schema change; what its body does runs only when it is called.
                c.Add(StatementClasses.Schema);
                scan = false;
                break;
            default:
                c.Add(IsRead(statement) ? StatementClasses.Read : IsSchema(statement) ? StatementClasses.Schema : StatementClasses.Admin);
                break;
        }
        if (scan)
        {
            // A data change nested in any other statement is still a data change (the server refuses most of these shapes).
            if (writesPermanent) c.Add(StatementClasses.Data);
            Scan(statement, found);
        }
        return found;
    }

    /// <summary><c>EXEC proc</c> runs a procedure; <c>EXEC('…')</c>, <c>EXEC(@sql)</c>, <c>sp_executesql</c>, a procedure held in a
    /// variable and anything on a linked server are administration (their text is not checked).</summary>
    private static void ExecClasses(ExecuteSpecification? spec, HashSet<string> c)
    {
        if (spec == null) { c.Add(StatementClasses.Admin); return; }
        if (spec.LinkedServer != null) { c.Add(StatementClasses.Admin); return; }
        switch (spec.ExecutableEntity)
        {
            case ExecutableProcedureReference procedure:
            {
                var name = procedure.ProcedureReference?.ProcedureReference?.Name;
                if (procedure.AdHocDataSource != null || procedure.ProcedureReference?.ProcedureVariable != null || name == null
                    || name.ServerIdentifier != null
                    || string.Equals(name.BaseIdentifier?.Value, "sp_executesql", StringComparison.OrdinalIgnoreCase))
                    c.Add(StatementClasses.Admin);
                else
                    c.Add(StatementClasses.Procedures);
                break;
            }
            default:
                c.Add(StatementClasses.Admin);
                break;
        }
    }

    private static bool IsTemp(SchemaObjectName? name) =>
        name?.BaseIdentifier?.Value is { } table && table.StartsWith("#", StringComparison.Ordinal);

    /// <summary>
    /// Every table a statement writes: the target of its INSERT, UPDATE, DELETE or MERGE, the targets of the data changes nested
    /// in it (<c>INSERT … SELECT … FROM (DELETE … OUTPUT …) AS d</c>) and the tables of <c>OUTPUT … INTO</c>. A table variable is
    /// scratch space. A <c>#temp</c> name is scratch space only when no CTE and no alias of the statement carries that name:
    /// SQL Server resolves a target to those first, so <c>UPDATE [#a] … FROM dbo.T AS [#a]</c> and
    /// <c>WITH [#c] AS (SELECT … FROM dbo.T) DELETE FROM [#c]</c> change dbo.T. A doubt is a data change.
    /// </summary>
    private sealed class Writes : TSqlFragmentVisitor
    {
        private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference?> _targets = new();

        /// <summary>True when the statement writes anything other than scratch space.</summary>
        public static bool ReachPermanent(TSqlFragment statement)
        {
            var writes = new Writes();
            statement.Accept(writes);
            return writes._targets.Exists(t => !writes.IsScratch(t));
        }

        public override void Visit(TSqlFragment fragment)
        {
            switch (fragment)
            {
                case CommonTableExpression { ExpressionName.Value: { } cte }:
                    _taken.Add(cte);
                    break;
                case TableReferenceWithAlias { Alias.Value: { } alias }:
                    _taken.Add(alias);
                    break;
                case DataModificationSpecification write:
                    _targets.Add(write.Target);
                    if (write.OutputIntoClause != null) _targets.Add(write.OutputIntoClause.IntoTable);
                    break;
            }
            base.Visit(fragment);
        }

        private bool IsScratch(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? target) => target switch
        {
            VariableTableReference => true,
            NamedTableReference named => IsTemp(named.SchemaObject) && !_taken.Contains(named.SchemaObject.BaseIdentifier.Value),
            _ => false,
        };
    }

    private static readonly HashSet<Type> ReadStatements = new()
    {
        typeof(PrintStatement), typeof(RaiseErrorStatement), typeof(RaiseErrorLegacyStatement), typeof(ThrowStatement),
        typeof(DeclareVariableStatement), typeof(DeclareTableVariableStatement), typeof(SetVariableStatement),
        typeof(PredicateSetStatement), typeof(SetCommandStatement), typeof(SetTransactionIsolationLevelStatement),
        typeof(SetRowCountStatement), typeof(SetTextSizeStatement), typeof(SetStatisticsStatement), typeof(SetOffsetsStatement),
        typeof(SetErrorLevelStatement), typeof(SetIdentityInsertStatement), typeof(WaitForStatement), typeof(GoToStatement),
        typeof(LabelStatement), typeof(ReturnStatement), typeof(BreakStatement), typeof(ContinueStatement),
        typeof(BeginTransactionStatement), typeof(CommitTransactionStatement), typeof(RollbackTransactionStatement),
        typeof(SaveTransactionStatement), typeof(DeclareCursorStatement), typeof(OpenCursorStatement), typeof(FetchCursorStatement),
        typeof(CloseCursorStatement), typeof(DeallocateCursorStatement), typeof(ReadTextStatement),
    };

    private static bool IsRead(TSqlStatement statement) => ReadStatements.Contains(statement.GetType());

    /// <summary>The objects whose <c>CREATE</c>/<c>ALTER</c>/<c>DROP</c> is a schema change (§2); any other object is administration.</summary>
    private static readonly HashSet<string> SchemaObjects = new(StringComparer.Ordinal)
    {
        "Table", "View", "Procedure", "Function", "Trigger", "TypeTable", "TypeUddt", "TypeUdt", "Type", "Synonym", "Sequence",
        "Index", "ColumnStoreIndex", "XmlIndex", "SelectiveXmlIndex", "SpatialIndex", "JsonIndex", "VectorIndex", "FullTextIndex",
        "Statistics", "Schema", "Default", "Rule", "Aggregate", "XmlSchemaCollection",
    };

    private static bool IsSchema(TSqlStatement statement)
    {
        if (statement is EnableDisableTriggerStatement or UpdateStatisticsStatement or RenameEntityStatement) return true;
        var name = statement.GetType().Name;
        if (name.EndsWith("Statement", StringComparison.Ordinal)) name = name[..^"Statement".Length];
        foreach (var prefix in new[] { "CreateOrAlter", "Create", "Alter", "Drop" })
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var obj = name[prefix.Length..];
            return SchemaObjects.Contains(obj) || (prefix == "Alter" && obj.StartsWith("Table", StringComparison.Ordinal));
        }
        return false;
    }

    // ── what a statement reaches ─────────────────────────────────────────────────────────────────────────

    /// <summary>OPENROWSET, OPENQUERY, OPENDATASOURCE, OPENXML and four-part names reach outside: administration. Three-part names
    /// name a database. <c>NEXT VALUE FOR</c> moves a sequence: a data change.</summary>
    private static void Scan(TSqlFragment? fragment, Found found)
    {
        if (fragment == null) return;
        fragment.Accept(new Reach(found));
    }

    private sealed class Reach(Found found) : TSqlFragmentVisitor
    {
        public override void Visit(TSqlFragment fragment)
        {
            switch (fragment)
            {
                case OpenRowsetTableReference or BulkOpenRowset or OpenQueryTableReference or AdHocTableReference or AdHocDataSource
                    or OpenXmlTableReference:
                    found.Classes.Add(StatementClasses.Admin);
                    break;
                case SchemaObjectName name:
                    if (name.ServerIdentifier != null) found.Classes.Add(StatementClasses.Admin);
                    else if (name.DatabaseIdentifier?.Value is { Length: > 0 } db) found.Databases.Add(db);
                    break;
                case NextValueForExpression:
                    found.Classes.Add(StatementClasses.Data);
                    break;
                default:
                    if (fragment.GetType().Name.Contains("OpenRowset", StringComparison.Ordinal)) found.Classes.Add(StatementClasses.Admin);
                    break;
            }
            base.Visit(fragment);
        }
    }

    // ── the verb ─────────────────────────────────────────────────────────────────────────────────────────

    private static readonly HashSet<string> TwoWordVerbs = new(StringComparer.Ordinal)
    {
        "CREATE", "ALTER", "DROP", "BULK", "ENABLE", "DISABLE", "BACKUP", "RESTORE", "TRUNCATE",
    };

    /// <summary>The statement's first one or two keywords, in capitals: <c>UPDATE</c>, <c>CREATE TABLE</c>, <c>EXEC</c>.</summary>
    internal static string VerbOf(TSqlStatement statement)
    {
        var words = new List<string>();
        var tokens = statement.ScriptTokenStream;
        if (tokens != null && statement.FirstTokenIndex >= 0)
        {
            for (var i = statement.FirstTokenIndex; i <= statement.LastTokenIndex && i < tokens.Count && words.Count < 4; i++)
            {
                var token = tokens[i];
                if (token.TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment) continue;
                words.Add(token.Text.ToUpperInvariant());
            }
        }
        if (words.Count == 0) return string.Empty;
        // A SELECT that makes a table says so, so a refusal reads "SELECT INTO needs …" (UI review 2026-12-03, TM12).
        if (statement is SelectStatement { Into: not null }) return "SELECT INTO";
        var first = words[0];
        if (first == "WITH")
        {
            return statement switch
            {
                InsertStatement => "INSERT",
                UpdateStatement => "UPDATE",
                DeleteStatement => "DELETE",
                MergeStatement => "MERGE",
                _ => "SELECT",
            };
        }
        if (first is "EXEC" or "EXECUTE") return "EXEC";
        if (first == "UPDATE" && words.Count > 1 && words[1] == "STATISTICS") return "UPDATE STATISTICS";
        if (!TwoWordVerbs.Contains(first) || words.Count < 2) return first;
        // CREATE OR ALTER PROCEDURE reads as CREATE PROCEDURE.
        if (first == "CREATE" && words[1] == "OR" && words.Count > 3) return "CREATE " + words[3];
        return first + " " + words[1];
    }
}
