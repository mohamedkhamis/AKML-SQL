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
        if (split.SeparatorError != null)
            return StatementClassification.UnparseableWith(new[] { new StatementSyntaxError(1, 0, split.SeparatorError) });
        var statements = new List<ClassifiedStatement>();
        foreach (var batch in split.Batches)
        {
            if (string.IsNullOrWhiteSpace(batch.Text)) continue;
            var script = _parser.Parse(batch.Text, out var errors);
            // Live QA cycle 2 (M2): the parser's errors travel with the refusal, at their script lines.
            if (script == null || errors.Count > 0)
                return StatementClassification.UnparseableWith(errors
                    .Select(e => new StatementSyntaxError(batch.StartLine + Math.Max(1, e.Line) - 1, Math.Max(0, e.Column), e.Message))
                    .ToArray());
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
        var verb = VerbOf(statement);
        // A call without EXEC is named by its verb already ("EXEC dbo.sp_rename", not "EXEC dbo.sp_rename (sp_rename)").
        var called = verb == "EXEC" ? null : CalledProcedure(statement)?.ProcedureReference?.Name?.BaseIdentifier?.Value;
        var reason = string.Equals(called, found.Reason, StringComparison.OrdinalIgnoreCase) ? null : found.Reason;
        return new ClassifiedStatement(batch.Index, batch.StartLine + batchLine - 1, batchLine, verb,
            StatementClassification.Order(found.Classes), found.Databases.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), reason, found.Hint);
    }

    /// <summary>The procedure an EXEC, or a call without EXEC, names; null for anything else.</summary>
    private static ProcedureReferenceName? CalledProcedure(TSqlStatement statement) =>
        statement is ExecuteStatement { ExecuteSpecification.ExecutableEntity: ExecutableProcedureReference procedure } ? procedure.ProcedureReference : null;

    private sealed class Found
    {
        public HashSet<string> Classes { get; } = new(StringComparer.Ordinal);
        public List<string> Databases { get; } = new();

        /// <summary>What needs administration or a schema change when the verb doesn't say so (live QA cycle 2, M3).</summary>
        public string? Reason { get; set; }

        /// <summary>How to write a data change that may be meant for scratch space (UI test 2026-12-29, GR-8).</summary>
        public string? Hint { get; set; }

        public void Because(string @class, string reason)
        {
            Classes.Add(@class);
            Reason ??= reason;
        }
    }

    // ── one statement ────────────────────────────────────────────────────────────────────────────────────

    private static Found ClassesOf(TSqlStatement statement)
    {
        var found = new Found();
        var c = found.Classes;
        var scan = true;
        var writesPermanent = Writes.ReachPermanent(statement, out var hint);
        found.Hint = hint;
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
                // Live QA cycle 2 (H1) and review TM: Writes sees the target, nested data changes and OUTPUT … INTO.
                c.Add(writesPermanent ? StatementClasses.Data : StatementClasses.Read);
                if (statement is InsertStatement { InsertSpecification.InsertSource: ExecuteInsertSource exec }) ExecClasses(exec.Execute, found);
                break;
            case WaitForStatement { Statement: not null }:
                // WAITFOR (RECEIVE …) takes messages off a Service Broker queue, as RECEIVE alone does.
                c.Add(StatementClasses.Admin);
                break;
            case BulkInsertStatement or InsertBulkStatement or UpdateTextStatement or WriteTextStatement:
                c.Add(StatementClasses.Data);
                break;
            case ExecuteStatement execute:
                ExecClasses(execute.ExecuteSpecification, found);
                break;
            case TriggerStatementBody trigger when trigger.TriggerObject?.TriggerScope == TriggerScope.AllServer:
                c.Add(StatementClasses.Admin);
                scan = false;
                break;
            case DropTriggerStatement dropTrigger when dropTrigger.TriggerScope == TriggerScope.AllServer:
                c.Add(StatementClasses.Admin);
                break;
            case EnableDisableTriggerStatement toggle when toggle.TriggerObject?.TriggerScope == TriggerScope.AllServer:
                // Code review of PR #262: turning a server trigger (a logon or DDL audit) on or off is administration, as creating
                // or dropping one is.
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
    /// variable and anything on a linked server are administration (their text is not checked). Live QA cycle 2 (H2): a system
    /// procedure is classed by what it does (<see cref="SystemProcedures"/>), not as "run procedures".</summary>
    private static void ExecClasses(ExecuteSpecification? spec, Found found)
    {
        if (spec == null) { found.Because(StatementClasses.Admin, "dynamic SQL"); return; }
        if (spec.LinkedServer != null) { found.Because(StatementClasses.Admin, "a linked server"); return; }
        switch (spec.ExecutableEntity)
        {
            case ExecutableProcedureReference procedure:
            {
                var name = procedure.ProcedureReference?.ProcedureReference?.Name;
                if (procedure.AdHocDataSource != null) { found.Because(StatementClasses.Admin, "OPENDATASOURCE"); break; }
                if (procedure.ProcedureReference?.ProcedureVariable != null || name == null)
                {
                    found.Because(StatementClasses.Admin, "a procedure named in a variable");
                    break;
                }
                if (name.ServerIdentifier != null) { found.Because(StatementClasses.Admin, "a linked server"); break; }
                var system = SystemProcedures.ClassOf(name);
                if (system == null) found.Classes.Add(StatementClasses.Procedures);
                else found.Because(system, name.BaseIdentifier!.Value.ToLowerInvariant());
                break;
            }
            default:
                found.Because(StatementClasses.Admin, "dynamic SQL");
                break;
        }
    }

    /// <summary>
    /// Live QA cycle 2 (H2): system procedures by what they do. <c>xp_*</c>, <c>sp_executesql</c> and every <c>sp_*</c> that is not
    /// a known catalog reader or a known object change are administration: they change logins, users, roles or server settings,
    /// run SQL text, or do something not known here, and SQL Server resolves them in master first. The ones that rename or change
    /// objects (<see cref="Schema"/>) are a schema change; the catalog readers (<see cref="ReadOnly"/>) stay "run procedures".
    /// <para>Code review of PR #262: whatever schema or database names it. SQL Server runs the system procedure for
    /// <c>dbo.sp_configure</c> and <c>master.dbo.sp_addsrvrolemember</c>, so a user procedure named <c>sp_*</c> cannot be told
    /// from one by its name and is classed the same way (Microsoft reserves the prefix; such a procedure needs administration).</para>
    /// </summary>
    internal static class SystemProcedures
    {
        internal static readonly HashSet<string> ReadOnly = new(StringComparer.OrdinalIgnoreCase)
        {
            "sp_help", "sp_helptext", "sp_helpindex", "sp_helpconstraint", "sp_helpdb", "sp_helpfile", "sp_helpfilegroup",
            "sp_helpuser", "sp_helprole", "sp_helprolemember", "sp_helprotect", "sp_helpstats", "sp_helptrigger", "sp_helpsort",
            "sp_helplanguage", "sp_who", "sp_who2", "sp_lock", "sp_spaceused", "sp_columns", "sp_columns_ex", "sp_tables",
            "sp_stored_procedures", "sp_sproc_columns", "sp_pkeys", "sp_fkeys", "sp_statistics", "sp_special_columns",
            "sp_table_privileges", "sp_column_privileges", "sp_databases", "sp_datatype_info", "sp_server_info", "sp_depends",
            "sp_describe_first_result_set", "sp_describe_undeclared_parameters", "sp_monitor", "sp_set_session_context",
        };

        internal static readonly HashSet<string> Schema = new(StringComparer.OrdinalIgnoreCase)
        {
            "sp_rename", "sp_changeobjectowner", "sp_addtype", "sp_droptype", "sp_bindrule", "sp_unbindrule", "sp_bindefault",
            "sp_unbindefault", "sp_addextendedproperty", "sp_updateextendedproperty", "sp_dropextendedproperty", "sp_recompile",
            "sp_refreshview", "sp_refreshsqlmodule", "sp_createstats", "sp_updatestats", "sp_autostats", "sp_tableoption",
            "sp_indexoption", "sp_settriggerorder",
        };

        /// <summary>The class a system procedure needs, or null for a user procedure or a catalog reader ("run procedures").</summary>
        internal static string? ClassOf(SchemaObjectName name)
        {
            var proc = name.BaseIdentifier?.Value ?? string.Empty;
            if (proc.StartsWith("xp_", StringComparison.OrdinalIgnoreCase)) return StatementClasses.Admin;
            if (proc.Equals("sp_executesql", StringComparison.OrdinalIgnoreCase)) return StatementClasses.Admin;
            if (!proc.StartsWith("sp_", StringComparison.OrdinalIgnoreCase)) return null;
            if (ReadOnly.Contains(proc)) return null;
            return Schema.Contains(proc) ? StatementClasses.Schema : StatementClasses.Admin;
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
    /// <para>UI test 2026-12-29, GR-8: the target of an UPDATE or DELETE that names an alias of its own FROM clause is judged by
    /// the table that alias names, so <c>UPDATE w … FROM #work AS w JOIN …</c> is scratch space; one that names a CTE is judged by
    /// the tables the CTE reads (<c>WITH r AS (SELECT …, ROW_NUMBER() … FROM #work) DELETE FROM r</c>). Only there: the target of
    /// <c>OUTPUT … INTO</c> is never an alias or a CTE, and that of an INSERT or a MERGE is not looked up.</para>
    /// </summary>
    private sealed class Writes : TSqlFragmentVisitor
    {
        private readonly List<CommonTableExpression> _ctes = new();   // as WITH lists them: a CTE sees the ones before it
        private readonly List<string> _aliases = new();
        private readonly List<(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? Table, UpdateDeleteSpecificationBase? Write)> _targets = new();

        /// <summary>True when the statement writes anything other than scratch space.</summary>
        /// <param name="hint">The one permanent target may be a scratch table named in another letter case: how to write it.</param>
        public static bool ReachPermanent(TSqlFragment statement, out string? hint)
        {
            var writes = new Writes();
            statement.Accept(writes);
            var permanent = writes._targets.Where(t => !writes.IsScratch(t.Table, t.Write)).ToList();
            hint = permanent.Count == 1 ? writes.HintFor(permanent[0].Table, permanent[0].Write) : null;
            return permanent.Count > 0;
        }

        public override void Visit(TSqlFragment fragment)
        {
            switch (fragment)
            {
                case CommonTableExpression { ExpressionName.Value: not null } cte:
                    _ctes.Add(cte);
                    break;
                case TableReferenceWithAlias { Alias.Value: { } alias }:
                    _aliases.Add(alias);
                    break;
                case DataModificationSpecification write:
                    _targets.Add((write.Target, write as UpdateDeleteSpecificationBase));
                    if (write.OutputIntoClause != null) _targets.Add((write.OutputIntoClause.IntoTable, null));
                    break;
            }
            base.Visit(fragment);
        }

        private bool IsScratch(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? target, UpdateDeleteSpecificationBase? write)
        {
            if (write != null && OnePartName(target) is { } name)
            {
                // The exact spelling only: in a case-sensitive database another spelling is the name of a table.
                var from = Tables(write.FromClause?.TableReferences).ToList();
                var named = from.Where(t => t is TableReferenceWithAlias { Alias.Value: { } alias } && string.Equals(alias, name, StringComparison.Ordinal)).ToList();
                if (named.Count > 0) return named.TrueForAll(t => IsScratchTable(t, _ctes.Count));
                if (CteNamed(name, _ctes.Count) is var cte && cte >= 0 && IsNoOtherTable(name, from)) return IsScratchCte(cte);
            }
            return IsScratchTable(target, 0) && !_aliases.Exists(a => MayBeTheTempName(a, TempName(target)));
        }

        /// <summary>Whether a CTE's name can mean only the CTE. SQL Server takes a table of FROM with that name first, whatever its
        /// schema and also behind an alias: <c>WITH r AS (… #t) UPDATE r … FROM dbo.r AS x</c> writes dbo.r.</summary>
        private static bool IsNoOtherTable(string cte, List<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference> from) =>
            from.TrueForAll(t => string.Equals(OnePartName(t), cte, StringComparison.Ordinal) || !MayBeCalled(t, cte));

        /// <summary>A table variable, a <c>#temp</c> table no CTE may stand for, or one of the first <paramref name="ctes"/> CTEs
        /// when that reads only such tables.</summary>
        private bool IsScratchTable(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? table, int ctes)
        {
            if (table is VariableTableReference) return true;
            if (OnePartName(table) is { } name && CteNamed(name, ctes) is var cte && cte >= 0) return IsScratchCte(cte);
            return TempName(table) is { Length: > 0 } temp && !_ctes.Exists(c => MayBeTheTempName(c.ExpressionName.Value, temp));
        }

        /// <summary>A write through a CTE changes a table of its FROM clause: scratch space when every one of them is. A UNION, a
        /// derived table or a function in it is a doubt.</summary>
        private bool IsScratchCte(int cte)
        {
            var tables = Tables((_ctes[cte].QueryExpression as QuerySpecification)?.FromClause?.TableReferences).ToList();
            return tables.Count > 0 && tables.TrueForAll(t => IsScratchTable(t, cte));
        }

        private int CteNamed(string name, int count) =>
            _ctes.FindIndex(0, count, c => string.Equals(c.ExpressionName.Value, name, StringComparison.Ordinal));

        /// <summary>The name of a table written without a schema; null for anything else.</summary>
        private static string? OnePartName(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? table) =>
            table is NamedTableReference { SchemaObject: { SchemaIdentifier: null, DatabaseIdentifier: null, ServerIdentifier: null } name }
                ? name.BaseIdentifier?.Value : null;

        private static string TempName(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? table) =>
            table is NamedTableReference { SchemaObject: { } name } && IsTemp(name) ? name.BaseIdentifier.Value : string.Empty;

        /// <summary>Whether SQL Server may know a table of FROM by this name: its alias or its own name. Doubtful when it has neither,
        /// or when a name is not plain ASCII (an accent or a width that the collation ignores).</summary>
        private static bool MayBeCalled(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference table, string name)
        {
            var alias = (table as TableReferenceWithAlias)?.Alias?.Value;
            var own = table switch
            {
                NamedTableReference named => named.SchemaObject?.BaseIdentifier?.Value,
                SchemaObjectFunctionTableReference function => function.SchemaObject?.BaseIdentifier?.Value,
                VariableTableReference { Variable.Name: { } variable } => variable,
                _ => null,
            };
            return (alias == null && own == null) || MayBeThisName(alias) || MayBeThisName(own);

            bool MayBeThisName(string? called) => called != null && (!IsPlain(called) || !IsPlain(name) || SamePlainName(called, name));
        }

        /// <summary>UI test 2026-12-29, GR-8: the target is an alias or a CTE of scratch space in another letter case. AKML does not
        /// know the database's collation, so it stays a table; the refusal says what to write.</summary>
        private string? HintFor(Microsoft.SqlServer.TransactSql.ScriptDom.TableReference? target, UpdateDeleteSpecificationBase? write)
        {
            if (write == null || OnePartName(target) is not { } name) return null;
            var from = Tables(write.FromClause?.TableReferences).ToList();
            var alias = from.Find(t =>
                t is TableReferenceWithAlias { Alias.Value: { } a } && Misspelt(a) && IsScratchTable(t, _ctes.Count)) as TableReferenceWithAlias;
            if (alias != null) return AkmlSql.Core.Team.StatementRefusalTexts.ReadAsATable(name, alias.Alias.Value);
            var cte = _ctes.FindIndex(c => Misspelt(c.ExpressionName.Value));
            return cte >= 0 && IsScratchCte(cte) && IsNoOtherTable(_ctes[cte].ExpressionName.Value, from)
                ? AkmlSql.Core.Team.StatementRefusalTexts.ReadAsATable(name, _ctes[cte].ExpressionName.Value) : null;

            bool Misspelt(string other) => IsPlain(other) && IsPlain(name) && SamePlainName(other, name) && !string.Equals(other, name, StringComparison.Ordinal);
        }

        /// <summary>The tables a FROM clause joins, not those inside its subqueries.</summary>
        private static IEnumerable<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference> Tables(
            IEnumerable<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference>? references) => references == null
            ? Enumerable.Empty<Microsoft.SqlServer.TransactSql.ScriptDom.TableReference>() : references.SelectMany(r => r switch
        {
            JoinTableReference join => Tables(new[] { join.FirstTableReference, join.SecondTableReference }),
            JoinParenthesisTableReference parenthesis => Tables(new[] { parenthesis.Join }),
            OdbcQualifiedJoinTableReference odbc => Tables(new[] { odbc.TableReference }),
            _ => new[] { r },
        });

        /// <summary>
        /// Whether SQL Server may take a CTE or an alias for the <c>#temp</c> name. It compares names with the database's
        /// collation, where <c>[＃w]</c> (full width), <c>[#ẃ]</c>, <c>[#w ]</c> and a name with a character without a weight can
        /// all equal <c>#w</c>, and then writes the table behind it. Names in plain ASCII are compared; any other name is a doubt
        /// when it holds a character that some collation takes for the number sign (checked against all of them).
        /// </summary>
        private static bool MayBeTheTempName(string name, string temp) =>
            IsPlain(name) && IsPlain(temp)
                ? SamePlainName(name, temp)
                : name.IndexOfAny(NumberSigns) >= 0;

        private static bool SamePlainName(string one, string other) =>
            string.Equals(one.TrimEnd(' '), other.TrimEnd(' '), StringComparison.OrdinalIgnoreCase);

        private static readonly char[] NumberSigns = { '#', '\uFF03', '\u061E', '\u2057' };

        private static bool IsPlain(string name) => name.All(c => c is >= ' ' and <= '~');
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
                case OpenQueryTableReference:
                    found.Because(StatementClasses.Admin, "OPENQUERY");
                    break;
                case OpenXmlTableReference:
                    found.Because(StatementClasses.Admin, "OPENXML");
                    break;
                case AdHocTableReference or AdHocDataSource:
                    found.Because(StatementClasses.Admin, "OPENDATASOURCE");
                    break;
                case OpenRowsetTableReference or BulkOpenRowset:
                    found.Because(StatementClasses.Admin, "OPENROWSET");
                    break;
                case SchemaObjectName name:
                    if (name.ServerIdentifier != null) found.Because(StatementClasses.Admin, "a linked server");
                    else if (name.DatabaseIdentifier?.Value is { Length: > 0 } db) found.Databases.Add(db);
                    break;
                case NextValueForExpression:
                    found.Classes.Add(StatementClasses.Data);
                    break;
                default:
                    if (fragment.GetType().Name.Contains("OpenRowset", StringComparison.Ordinal)) found.Because(StatementClasses.Admin, "OPENROWSET");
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

    /// <summary>The statement's first one or two keywords, in capitals: <c>UPDATE</c>, <c>CREATE TABLE</c>, <c>EXEC</c>. A procedure
    /// called without EXEC has none: <c>EXEC</c> and its name as typed (UI test 2026-12-29, GR-16), so a mistyped keyword, which
    /// SQL Server reads as such a call, is named as well.</summary>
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
        // Live QA cycle 2 (M3): EXECUTE AS changes who the session is; it is not a procedure call.
        if (statement is ExecuteAsStatement) return "EXECUTE AS";
        if (first is "EXEC" or "EXECUTE") return "EXEC";
        if (CalledProcedure(statement) is { } called) return "EXEC " + TextOf(called);
        if (first == "UPDATE" && words.Count > 1 && words[1] == "STATISTICS") return "UPDATE STATISTICS";
        if (!TwoWordVerbs.Contains(first) || words.Count < 2) return first;
        // CREATE OR ALTER PROCEDURE reads as CREATE PROCEDURE.
        if (first == "CREATE" && words[1] == "OR" && words.Count > 3) return "CREATE " + words[3];
        return first + " " + words[1];
    }

    /// <summary>A fragment as it was typed, without spaces between its parts and without comments.</summary>
    private static string TextOf(TSqlFragment fragment) => string.Concat(fragment.ScriptTokenStream
        .Skip(fragment.FirstTokenIndex).Take(fragment.LastTokenIndex - fragment.FirstTokenIndex + 1)
        .Where(t => t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment))
        .Select(t => t.Text));
}
