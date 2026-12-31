using AkmlSql.Core.Team;
using AkmlSql.PostgreSql.Analysis;
using Google.Protobuf;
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
/// script created (or one named in <c>pg_temp</c>). A name stays scratch space only while it can mean nothing but the temp
/// table: a table dropped at commit outside a transaction of the script, a DROP, a rename, a rollback and code the check does
/// not read all end it. A data change nested in a statement (a WITH query at any depth, the query of COPY or CREATE TABLE AS)
/// counts whatever the statement's own target is.
/// </para>
/// <para>
/// Statements that would lift a read-only session — setting <c>transaction_read_only</c>,
/// <c>default_transaction_read_only</c>, <c>session_authorization</c> or <c>role</c>, by <c>SET</c> or by <c>set_config</c>,
/// <c>SET SESSION CHARACTERISTICS</c>, <c>RESET ALL</c>, <c>DISCARD</c>, a <c>READ WRITE</c> transaction — are administration.
/// So are a <c>search_path</c> that puts <c>pg_temp</c> behind another schema, and a function that runs text as SQL.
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
        // UI test 2026-12-29, GR-12: the parser's error travels with the refusal, so a typo reads as a typo.
        if (parsed.Error is { } error)
            return StatementClassification.UnparseableWith(new[] { new StatementSyntaxError(error.Line, error.Column, error.Message) });
        if (parsed.Tree == null) return StatementClassification.Unparseable;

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
            Settle(raw.Stmt, classes, context);
            statements.Add(new ClassifiedStatement(0, line, line, VerbOf(raw.Stmt, words), StatementClassification.Order(classes)));
        }
        return new StatementClassification(true, statements);
    }

    /// <summary>What the script has set up so far: temp tables it created, statements it prepared, the transaction it opened.</summary>
    private sealed class Context
    {
        /// <summary>Names that mean a temp table of this script and nothing else.</summary>
        public HashSet<string> TempTables { get; } = new(StringComparer.Ordinal);

        /// <summary>The ones of <see cref="TempTables"/> created <c>ON COMMIT DROP</c>: gone when the transaction ends.</summary>
        public HashSet<string> DroppedAtCommit { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, HashSet<string>> Prepared { get; } = new(StringComparer.Ordinal);

        /// <summary>The script opened a transaction block and has not ended it. Outside one, every statement is its own
        /// transaction (the engine sends one command per statement).</summary>
        public bool InTransaction { get; set; }

        /// <summary>The same facts for a statement that may not run: what it would set up is not kept.</summary>
        public Context Copy()
        {
            var copy = new Context { InTransaction = InTransaction };
            copy.TempTables.UnionWith(TempTables);
            copy.DroppedAtCommit.UnionWith(DroppedAtCommit);
            foreach (var p in Prepared) copy.Prepared[p.Key] = p.Value;
            return copy;
        }

        /// <summary>No name is scratch space any more. A prepared statement is planned again against the names of the moment,
        /// so what was prepared is no longer known either.</summary>
        public void Forget()
        {
            TempTables.Clear();
            DroppedAtCommit.Clear();
            Prepared.Clear();
        }

        public void ForgetDroppedAtCommit()
        {
            if (DroppedAtCommit.Count == 0) return;
            TempTables.ExceptWith(DroppedAtCommit);
            DroppedAtCommit.Clear();
            Prepared.Clear();
        }
    }

    /// <summary>What a statement leaves behind for the ones after it.</summary>
    private static void Settle(Node? node, HashSet<string> classes, Context context)
    {
        if (node?.NodeCase == Node.NodeOneofCase.TransactionStmt)
        {
            var transaction = node.TransactionStmt;
            switch (transaction.Kind)
            {
                case TransactionStmtKind.TransStmtBegin or TransactionStmtKind.TransStmtStart:
                    context.InTransaction = true;
                    break;
                case TransactionStmtKind.TransStmtCommit or TransactionStmtKind.TransStmtPrepare:
                    context.ForgetDroppedAtCommit();
                    context.InTransaction = transaction.Kind == TransactionStmtKind.TransStmtCommit && transaction.Chain;
                    break;
                case TransactionStmtKind.TransStmtRollback:
                    context.Forget();   // what the transaction created is undone
                    context.InTransaction = transaction.Chain;
                    break;
                case TransactionStmtKind.TransStmtRollbackTo:
                    context.Forget();
                    break;
            }
        }
        // A DROP, a rename, a rule or a trigger, and code the check does not read can take a temp table away or change what a
        // write to it does: after a statement that is more than read and data change, no name is scratch space.
        if (classes.Contains(S) || classes.Contains(P) || classes.Contains(A)) context.Forget();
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
                    if (IsTempPersistence(into.Rel)) { c.Add(R); Remember(into.Rel, context, into.OnCommit == OnCommitAction.OncommitDrop); }
                    else { c.Add(S); c.Add(D); }
                }
                else c.Add(R);
                if (HasNestedWrite(select)) c.Add(D);
                break;
            }
            case Node.NodeOneofCase.InsertStmt:
                c.Add(IsScratch(node.InsertStmt.Relation, context) ? R : D);
                if (HasNestedWrite(node.InsertStmt)) c.Add(D);
                break;
            case Node.NodeOneofCase.UpdateStmt:
                c.Add(IsScratch(node.UpdateStmt.Relation, context) ? R : D);
                if (HasNestedWrite(node.UpdateStmt)) c.Add(D);
                break;
            case Node.NodeOneofCase.DeleteStmt:
                c.Add(IsScratch(node.DeleteStmt.Relation, context) ? R : D);
                if (HasNestedWrite(node.DeleteStmt)) c.Add(D);
                break;
            case Node.NodeOneofCase.MergeStmt:
                c.Add(IsScratch(node.MergeStmt.Relation, context) ? R : D);
                if (HasNestedWrite(node.MergeStmt)) c.Add(D);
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
                else if (copy.Query == null) c.Add(R);   // COPY table TO STDOUT reads
                // COPY (query) TO … runs the query: DELETE … RETURNING is a data change there too.
                if (copy.Query != null) foreach (var inner in ClassesOf(copy.Query, context, text)) c.Add(inner);
                break;
            }
            case Node.NodeOneofCase.CreateStmt:
            {
                var create = node.CreateStmt;
                if (IsTempPersistence(create.Relation)) { c.Add(R); Remember(create.Relation, context, create.Oncommit == OnCommitAction.OncommitDrop); }
                else c.Add(S);
                break;
            }
            case Node.NodeOneofCase.CreateTableAsStmt:
            {
                var into = node.CreateTableAsStmt.Into;
                if (IsTempPersistence(into?.Rel)) { c.Add(R); Remember(into!.Rel, context, into.OnCommit == OnCommitAction.OncommitDrop); }
                else { c.Add(S); c.Add(D); }
                // Its query runs: a data change in it, or the prepared statement it executes, counts as well.
                foreach (var inner in ClassesOf(node.CreateTableAsStmt.Query, context, text))
                    if (inner != R) c.Add(inner);
                break;
            }
            case Node.NodeOneofCase.ExplainStmt:
            {
                var explain = node.ExplainStmt;
                var analyze = explain.Options.Select(o => o.DefElem)
                    .Where(d => d != null && string.Equals(d.Defname, "analyze", StringComparison.OrdinalIgnoreCase)).ToList();
                if (analyze.Count == 0) { c.Add(R); break; }
                // EXPLAIN ANALYZE runs it. ANALYZE with a value (ANALYZE false; the last one wins) may not: it is classed as if it
                // ran, and what it would create is not remembered.
                var runs = analyze.All(d => d!.Arg == null);
                foreach (var inner in ClassesOf(explain.Query, runs ? context : context.Copy(), text)) c.Add(inner);
                break;
            }
            case Node.NodeOneofCase.VariableSetStmt:
                c.Add(LiftsReadOnly(node.VariableSetStmt, text) || HidesTempTables(node.VariableSetStmt) ? A : R);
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
        if (CallsAdministration(node)) c.Add(A);
        if (CallsDataChange(node)) c.Add(D);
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

    private static void Remember(RangeVar? relation, Context context, bool droppedAtCommit)
    {
        if (relation?.Relname is not { Length: > 0 } name) return;
        // Outside a transaction block the statement is its own transaction: a table dropped at commit is gone at once, and
        // the name means whatever permanent table carries it.
        if (droppedAtCommit && !context.InTransaction) return;
        context.TempTables.Add(name);
        if (droppedAtCommit) context.DroppedAtCommit.Add(name);
    }

    /// <summary>A temp table: in <c>pg_temp</c>, or one the script created, named without a schema.</summary>
    private static bool IsScratch(RangeVar? relation, Context context) =>
        relation != null
        && (string.Equals(relation.Schemaname, "pg_temp", StringComparison.OrdinalIgnoreCase)
            || (string.IsNullOrEmpty(relation.Schemaname) && context.TempTables.Contains(relation.Relname ?? string.Empty)));

    /// <summary>A data change below the statement's own node: a WITH query at any depth, also the one of the SELECT an INSERT
    /// takes its rows from (the server lifts that WITH to the INSERT). It counts whatever the statement's own target is.</summary>
    private static bool HasNestedWrite(IMessage statement) =>
        statement.Descendants().Any(d => d is InsertStmt or UpdateStmt or DeleteStmt or MergeStmt);

    // ── what a statement calls ───────────────────────────────────────────────────────────────────────────

    /// <summary>Functions that run their text argument as SQL, or run it in another session. The text is not checked, so a
    /// call is administration, as <c>DO</c> is.</summary>
    private static readonly HashSet<string> TextRunners = new(StringComparer.Ordinal)
    {
        "query_to_xml", "query_to_xmlschema", "query_to_xml_and_xmlschema", "ts_stat", "ts_rewrite",
    };

    /// <summary>
    /// Code review of PR #262: functions that act on the server rather than on data — other sessions (<c>pg_terminate_backend</c>,
    /// the KILL of T-SQL), its configuration, WAL, backups and statistics, its files (<c>pg_read_file</c>, <c>lo_export</c>), and
    /// replication. A SELECT that calls one is administration; a read-only transaction stops none of them.
    /// </summary>
    private static readonly HashSet<string> ServerFunctions = new(StringComparer.Ordinal)
    {
        "pg_cancel_backend", "pg_terminate_backend", "pg_reload_conf", "pg_rotate_logfile", "pg_log_backend_memory_contexts",
        "pg_promote", "pg_wal_replay_pause", "pg_wal_replay_resume", "pg_switch_wal", "pg_switch_xlog", "pg_create_restore_point",
        "pg_backup_start", "pg_backup_stop", "pg_start_backup", "pg_stop_backup", "pg_import_system_collations",
        "pg_stat_statements_reset", "pg_set_relation_stats", "pg_clear_relation_stats", "pg_restore_relation_stats",
        "pg_set_attribute_stats", "pg_clear_attribute_stats", "pg_restore_attribute_stats",
        "pg_read_file", "pg_read_binary_file", "pg_stat_file", "pg_logdir_ls", "pg_current_logfile", "lo_import", "lo_export",
        "pg_create_physical_replication_slot", "pg_create_logical_replication_slot", "pg_drop_replication_slot",
        "pg_replication_slot_advance", "pg_copy_physical_replication_slot", "pg_copy_logical_replication_slot",
        "pg_logical_emit_message", "pg_sync_replication_slots",
    };

    /// <summary>Families of the same: <c>pg_ls_dir</c>, <c>pg_ls_waldir</c>…, the adminpack <c>pg_file_*</c> writers, the
    /// <c>pg_stat_reset*</c> functions, the replication-origin ones, and every logical slot reader — <c>get</c> and, code review of
    /// PR #262 (second round), <c>peek</c>: both return the decoded changes of every table in the database.</summary>
    private static readonly string[] ServerFunctionPrefixes = { "pg_ls_", "pg_file_", "pg_stat_reset", "pg_replication_origin_", "pg_logical_slot_" };

    /// <summary>Code review of PR #262: functions that change data although a SELECT calls them — a sequence, a large object —
    /// and (second round) <c>pg_notify</c>, the function form of <c>NOTIFY</c>, which is a data change as a statement.</summary>
    private static readonly HashSet<string> DataFunctions = new(StringComparer.Ordinal)
    {
        "nextval", "setval", "lo_create", "lo_creat", "lo_unlink", "lo_put", "lo_from_bytea", "lowrite", "lo_truncate", "lo_truncate64",
        "pg_notify",
    };

    /// <summary>Whether the statement calls a function of <see cref="DataFunctions"/>.</summary>
    private static bool CallsDataChange(Node node) =>
        PgTreeFacts.SelfAndDescendants<FuncCall>(node).Any(call => DataFunctions.Contains(PgTreeFacts.FunctionName(call)));

    /// <summary>
    /// A call anywhere in the statement that is administration by what it does: <c>set_config</c> of a setting whose
    /// <c>SET</c> is administration (the function form must not be a way round the statement form), of a setting the check
    /// cannot read, a function that runs text as SQL, <c>dblink</c>, and a function that acts on the server
    /// (<see cref="ServerFunctions"/>). A call is judged by its name: a function of the same name in another schema is refused
    /// with it.
    /// </summary>
    private static bool CallsAdministration(Node node)
    {
        foreach (var call in PgTreeFacts.SelfAndDescendants<FuncCall>(node))
        {
            var name = PgTreeFacts.FunctionName(call);
            if (TextRunners.Contains(name) || name.StartsWith("dblink", StringComparison.Ordinal)) return true;
            if (ServerFunctions.Contains(name) || ServerFunctionPrefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal))) return true;
            if (name != "set_config") continue;
            if (call.Args.Count < 2 || PgTreeFacts.StringConstant(call.Args[0]) is not { } setting) return true;
            if (LiftingSettings.Contains(setting.Trim())) return true;
            if (IsSearchPath(setting) && HidesTempTables(new[] { PgTreeFacts.StringConstant(call.Args[1]) })) return true;
        }
        return false;
    }

    private static bool IsSearchPath(string? setting) => string.Equals(setting?.Trim(), "search_path", StringComparison.OrdinalIgnoreCase);

    private static bool HidesTempTables(VariableSetStmt set) =>
        IsSearchPath(set.Name) && HidesTempTables(set.Args.Select(PgTreeFacts.StringConstant));

    /// <summary>
    /// A <c>search_path</c> that names <c>pg_temp</c> behind another schema. Left out, or named first, the temp schema is
    /// searched first and a temp table hides a permanent one of its name; behind another schema it is the other way round,
    /// and a write to "the temp table" lands on the permanent one. A value that is not a constant cannot be read: the same.
    /// </summary>
    private static bool HidesTempTables(IEnumerable<string?> values)
    {
        var position = 0;
        foreach (var value in values)
        {
            if (value == null) return true;
            foreach (var part in value.Split(','))
            {
                var schema = part.Trim().Trim('"').Trim();
                if (position > 0 && schema.StartsWith("pg_temp", StringComparison.OrdinalIgnoreCase)) return true;
                position++;
            }
        }
        return false;
    }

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
        // A SELECT that makes a table says so, so a refusal reads "SELECT INTO needs …" (UI review 2026-12-03, TM12).
        if (node?.SelectStmt?.IntoClause != null) return "SELECT INTO";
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
