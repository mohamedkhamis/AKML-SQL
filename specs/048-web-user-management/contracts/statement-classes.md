# Contract: Statement classes and the pre-run check

**Feature**: [../spec.md](../spec.md) FR-022–FR-024, SC-004 · **Research**: R11, R12

## 1. Classes and permissions

| Class | Permission | Grant levels that include it |
| --- | --- | --- |
| read | `run.read` | read · readWrite · full |
| data change | `run.data` | readWrite · full |
| schema change | `run.schema` | full |
| run procedures | `run.procedures` | readWrite · full |
| administration | `run.admin` | full |

- **Which classes a session may run.** On a shared connection it is the user's permitted classes ∩ the grant
  level's classes. On a personal connection it is the user's permitted classes.
- **Several classes.** A statement can need several classes (`INSERT … EXEC p` needs data change and run
  procedures). It is allowed only when every class it needs is allowed.

## 2. T-SQL (ScriptDom, `TsqlStatementClassifier` in the engine)

The check runs on every statement of every batch the existing GO split produced. It recurses into `IF`, `WHILE`,
`BEGIN…END`, `TRY…CATCH`, and the bodies of `CREATE PROCEDURE`/`FUNCTION`/`TRIGGER`. A body is classed by its
`CREATE`, not by its contents: defining a procedure is a schema change.

| Statement | Class |
| --- | --- |
| `SELECT` (no `INTO`), `WITH … SELECT`, `PRINT`, `RAISERROR`, `THROW`, `DECLARE`, `SET @var`, `SET` session options, `WAITFOR`, `GOTO`, `RETURN`, `BREAK`, `CONTINUE`, `BEGIN/COMMIT/ROLLBACK/SAVE TRANSACTION`, `DECLARE CURSOR` / `OPEN` / `FETCH` / `CLOSE` / `DEALLOCATE` | read |
| `USE db` | read, and the database must be allowed (§5) |
| Any statement whose only targets are `#temp` tables or table variables (`CREATE TABLE #t`, `INSERT/UPDATE/DELETE` on `#t` / `@t`, `SELECT … INTO #t`, `DROP TABLE #t`, `TRUNCATE TABLE #t`) | read (scratch space) |
| A write whose target only looks like a temp table: the `#` name is also an alias or a CTE of the statement (`UPDATE [#a] … FROM dbo.T AS [#a]`, `WITH [#c] AS (SELECT … FROM dbo.T) DELETE FROM [#c]`). SQL Server resolves the target to the alias or the CTE first. A doubt is a data change | data change |
| `UPDATE a …` / `DELETE a …` whose one-part target is, letter for letter, the alias of a table in the statement's own `FROM`: the class of that table (`UPDATE x SET … FROM #t AS x` is scratch space, `… FROM dbo.T AS x` is not). The target of `OUTPUT … INTO` is never an alias, and the target of an `INSERT` or a `MERGE` is not looked up (GR-8) | read, or data change |
| `UPDATE c …` / `DELETE c …` whose one-part target is, letter for letter, a CTE of the statement: scratch space when every table in the CTE's `FROM` is a `#temp` table, a table variable or an earlier CTE that is scratch space itself (`WITH r AS (SELECT …, ROW_NUMBER() OVER (…) AS n FROM #t) DELETE FROM r WHERE n > 1`). A CTE with a permanent table, a `UNION`, a derived table or a function, and a target that a table of the statement's `FROM` may be called by too (`FROM dbo.c`, also as `dbo.c AS x`: SQL Server then writes the table), is not (GR-8) | read, or data change |
| The same with the alias or the CTE in another letter case (`UPDATE T … FROM #t AS t`): AKML does not know the database's collation, and in a case-sensitive one `T` is a table. The refusal says how to write it (§4, GR-8) | data change |
| A CTE or an alias with a name SQL Server reads as the `#` name although it is spelled differently (`[＃c]` with U+FF03, U+061E or U+2057, an accent, a trailing space, a full-width letter): the write is not scratch space (GR-8) | data change |
| `OUTPUT … INTO` a table that is not scratch space, from a statement on any target; a data change nested in a statement (`INSERT INTO #t SELECT … FROM (DELETE FROM dbo.T OUTPUT deleted.id) AS d`) | data change |
| `INSERT`, `UPDATE`, `DELETE`, `MERGE`, `TRUNCATE TABLE`, `BULK INSERT`, `UPDATETEXT`/`WRITETEXT`, `SELECT NEXT VALUE FOR` | data change |
| `SELECT … INTO dbo.T` (permanent) | schema change + data change |
| `CREATE`/`ALTER`/`DROP` of table, view, procedure, function, trigger, type, synonym, sequence, index, statistics, schema, constraint, XML/fulltext index; `ENABLE`/`DISABLE TRIGGER` (`… ON ALL SERVER` is administration, as `CREATE`/`DROP TRIGGER … ON ALL SERVER` are); `UPDATE STATISTICS`; `ALTER INDEX` | schema change |
| `EXEC[UTE] schema.proc …`, `INSERT … EXEC proc` (also data change), the catalog-reading system procedures (`sp_help`, `sp_who`, `sp_columns`, … — `SystemProcedures.ReadOnly`) | run procedures |
| System procedures by what they do (live QA cycle 2, H2): `sp_rename`, `sp_changeobjectowner`, `sp_addextendedproperty`, `sp_refreshview`, … (`SystemProcedures.Schema`) | schema change |
| `xp_*`, and every other `sp_*`, whatever schema or database names it (`sp_addrolemember`, `dbo.sp_configure`, `master.dbo.sp_addsrvrolemember`, `sp_MSforeachtable`, …). Code review of PR #262: SQL Server runs the system procedure for a schema-qualified `sp_` name, so a user procedure named `sp_*` cannot be told from one and needs administration too | administration |
| `INSERT`/`UPDATE`/`DELETE`/`MERGE` on scratch space with `OUTPUT … INTO` a permanent table (live QA cycle 2, H1) | data change |
| `EXEC('…')`, `EXEC (@sql)`, `sp_executesql` | administration (text not checked) |
| `OPENROWSET`, `OPENQUERY`, `OPENDATASOURCE`, `OPENXML` with a file, four-part names to linked servers | administration |
| `WAITFOR (RECEIVE …)` and `WAITFOR (GET CONVERSATION GROUP …)` (Service Broker, as `RECEIVE` alone) | administration |
| `GRANT`, `DENY`, `REVOKE`, `CREATE`/`ALTER`/`DROP` `LOGIN`/`USER`/`ROLE`/`APPLICATION ROLE`/`CERTIFICATE`/`KEY`/`CREDENTIAL`, `ALTER ROLE … ADD MEMBER`, `ALTER AUTHORIZATION`, `EXECUTE AS`, `REVERT`, `SETUSER` | administration |
| `CREATE`/`ALTER`/`DROP DATABASE`, `BACKUP`, `RESTORE`, `DBCC`, `CHECKPOINT`, `KILL`, `SHUTDOWN`, `RECONFIGURE`, `ALTER SERVER CONFIGURATION`, server triggers, endpoints, Service Broker, `CREATE ASSEMBLY`, `ALTER DATABASE SCOPED CONFIGURATION` | administration |
| Anything else ScriptDom parses but the table does not name | administration |
| A batch that does not parse | the whole script is unclassifiable (§4) |

## 3. PostgreSQL (`PgStatementClassifier` in `AkmlSql.PostgreSql`)

Each top-level statement of `PgParser.Parse` is classed by its parse node.

| Parse node (libpg_query) | Class |
| --- | --- |
| `SelectStmt` (no `INTO`, no data change nested in it), `ExplainStmt` without `ANALYZE`, `ShowStmt`, `VariableSetStmt` (except the ones below), `TransactionStmt` (except `READ WRITE`), `DeclareCursorStmt`, `FetchStmt`, `ClosePortalStmt`, `ListenStmt`, `UnlistenStmt`, `PrepareStmt` and `DeallocateStmt` of a read statement | read |
| `SelectStmt` with a data-modifying CTE (`WITH x AS (DELETE …)`), `InsertStmt`, `UpdateStmt`, `DeleteStmt`, `MergeStmt`, `TruncateStmt`, `CopyStmt` FROM stdin, `NotifyStmt` | data change |
| A data change nested in any statement, whatever its own target: a `WITH` query at any depth (also on `MERGE`, and on the `SELECT` an `INSERT` or a `CREATE TABLE AS` takes its rows from). `COPY (query) TO …` has the classes of its query (`COPY (DELETE … RETURNING …) TO STDOUT`) | data change |
| `CreateTableAsStmt`, `SelectStmt … INTO`, every `Create*Stmt` / `Alter*Stmt` / `Drop*Stmt` / `RenameStmt` / `CommentStmt` / `IndexStmt` / `RefreshMatViewStmt` / `ReindexStmt` / `VacuumStmt` / `ClusterStmt` on objects of the database | schema change (plus data change for `CREATE TABLE AS`) |
| Temporary objects (`CREATE TEMP TABLE`, writes to temp tables) | read (scratch). On a read-only session the server itself refuses `CREATE` (R12). |
| A write to a name the script created as a temp table, once the name can mean something else: the table was created `ON COMMIT DROP` outside a `BEGIN … COMMIT` of the script (one command per statement, so it is gone at once) or its transaction has ended; a `ROLLBACK`; any statement after it that is a schema change, run procedures or administration (a `DROP`, a rename, a rule or a trigger, code the check does not read). `pg_temp.name` is always scratch. `EXPLAIN (ANALYZE false)` creates nothing. A prepared statement is forgotten with the names | data change (the `EXECUTE`: run procedures) |
| `CallStmt`, `ExecuteStmt` of a prepared statement (classed by what it prepared) | run procedures |
| `DoStmt` | administration (anonymous code) |
| `GrantStmt`, `GrantRoleStmt`, `CreateRoleStmt`, `AlterRoleStmt`, `DropRoleStmt`, `AlterDefaultPrivilegesStmt`, `CreatedbStmt`, `DropdbStmt`, `AlterSystemStmt`, `CopyStmt` to or from a file or program, `LoadStmt`, `CreateExtensionStmt`, `CreateFdwStmt`, `CreateForeignServerStmt`, `CreateUserMappingStmt`, `CreateSubscriptionStmt`, `CreatePublicationStmt`, `CheckPointStmt` | administration |
| `VariableSetStmt` / `VariableShowStmt` setting `default_transaction_read_only`, `transaction_read_only`, `session_authorization` or `role`; `SET SESSION CHARACTERISTICS`; `RESET ALL`; `BEGIN`/`START TRANSACTION … READ WRITE`; `SET TRANSACTION READ WRITE` | administration (would lift R12) |
| A call anywhere in a statement of `set_config` for one of those settings, or with a setting name that is not a constant (the function form of `SET`); of a function that runs its text argument as SQL (`query_to_xml`, `query_to_xmlschema`, `query_to_xml_and_xmlschema`, `ts_stat`, `ts_rewrite`); of `dblink…` (another session). Judged by the function's name, whatever its schema | administration |
| A call anywhere in a statement of a function that acts on the server rather than on data (code review of PR #262): other sessions (`pg_cancel_backend`, `pg_terminate_backend`), configuration and logs (`pg_reload_conf`, `pg_rotate_logfile`, `pg_current_logfile`), WAL and backups (`pg_switch_wal`, `pg_backup_start`…), statistics (`pg_stat_reset*`, `pg_stat_statements_reset`, `pg_set_/clear_/restore_relation_stats`…), the server's files (`pg_read_file`, `pg_read_binary_file`, `pg_stat_file`, `pg_ls_*`, `pg_file_*`, `lo_import`, `lo_export`) and replication (slots, `pg_logical_slot_*` — `get` and `peek` alike — `pg_logical_emit_message`, `pg_replication_origin_*`). A read-only transaction stops none of them. Judged by name, whatever its schema | administration |
| A call of a function that changes data although a SELECT calls it: `nextval`, `setval`, `pg_notify` (`NOTIFY` as a function), and the large-object writers (`lo_create`, `lo_creat`, `lo_unlink`, `lo_put`, `lo_from_bytea`, `lowrite`, `lo_truncate`, `lo_truncate64`) | data change |
| `SET search_path` (or `set_config('search_path', …)`) that names `pg_temp` behind another schema, or with a value that is not a constant: a permanent table would then hide a temp table of its name | administration |
| Anything else | administration |
| A script that does not parse | unclassifiable (§4) |

## 4. Refusal texts

- **The rule.** Nothing in the script runs when anything is refused. Every refused statement is listed.
- **Where they appear.** The Messages tab, one Error line each, at the statement's batch and line, so the existing
  jump-to-line works.

| Case | Text |
| --- | --- |
| Missing permission | `Line {n}: {VERB} needs the "{permission label}" permission. Nothing in the script was run.` Several missing: `needs the "{label}" and "{label}" permissions.`, in the order of §1 (ER-1) |
| Allowed for the role, not on this connection | `Line {n}: {VERB} is not allowed on {connection name}, which is shared with you as {level label}. Nothing in the script was run.` |
| Unclassifiable script (live QA cycle 2, M2) | `Line {n}, column {c}: {parser message} AKML could not read this script to check it. Nothing in the script was run.` — one line per parse error (up to 3); the status bar says "Not run: syntax error". The old text is kept for a script without errors to report. |
| A three-part name outside the list (live QA cycle 2, M3) | `Line {n}: {VERB} reaches the database {db} — {connection name} is limited to {list}. Nothing in the script was run.` |
| A class the verb doesn't show (M3) | `{VERB} ({reason})`: `INSERT (dynamic SQL)`, `EXEC (sp_addrolemember)`, `SELECT (OPENROWSET)`; `EXECUTE AS` is its own verb. |
| Database not allowed | `Line {n}: USE {db} — {connection name} is limited to {list}. Nothing in the script was run.` |

**Labels**:

| Kind | Id | Label |
| --- | --- | --- |
| Permission | `run.read` | Run read statements |
| Permission | `run.data` | Run data-change statements |
| Permission | `run.schema` | Run schema-change statements |
| Permission | `run.procedures` | Run procedures |
| Permission | `run.admin` | Run administration statements |
| Level | `read` | read only |
| Level | `readWrite` | read and change data |
| Level | `full` | full access |

**`{VERB}`** is the statement's first one or two keywords, in capitals (`UPDATE`, `CREATE TABLE`, `EXEC`). A procedure
called without `EXEC` is `EXEC` and its name as typed (`EXEC dbo.[Month End]`, `EXEC SELEC`), so a mistyped keyword that
SQL Server reads as such a call is named in the text.

**As built after the UI test of 2026-12-29.**

- **The list says the common part once (GR-16).** The wire texts are the ones above, each with its ending, so an older
  page still recognises a refusal. Messages shows each line without the ending (`StatementRefusalTexts.InAList`) and
  opens the list with one line that is not an error (`AboveTheList`, `messages-refusal-summary`), so a long list cannot push
  it out of sight: "Nothing in the script was run. An administrator can change your access.", or for a syntax error "AKML
  could not read this script to check it. Nothing in the script was run."
- **Every missing permission (ER-1).** A statement that needs several classes names each permission the role lacks, on both
  servers: `SELECT INTO needs the "Run data-change statements" and "Run schema-change statements" permissions.` When the
  connection's level does not allow the statement either, that stands in a sentence of its own ("It is also not allowed on
  {connection name}, which is shared with you as {level label}."), whichever permissions the role lacks: with those granted alone
  the statement would still be refused. So does a database outside the list ("It also reaches the database {db} —
  …"). `SELECT … INTO` is called `SELECT INTO` in each of these texts. The activity log keeps the first missing class.
- **Another letter case (GR-8).** A data change refused because its target is an alias or a CTE of scratch space in another
  letter case says so before the ending: "Line 1: UPDATE needs the "Run data-change statements" permission. AKML takes T for
  a table: if you mean t, write it the same way. Nothing in the script was run."
- **A system procedure called without `EXEC`** is named once, as typed: `EXEC dbo.sp_rename`, not `EXEC dbo.sp_rename
  (sp_rename)` (GR-16).
- **A PostgreSQL syntax error (GR-12)** is refused with the parser's line, column and message, like a T-SQL one. It carries
  SQLSTATE `42601` and `Column`; a permission refusal keeps `42501`. Neither shows a `SQLSTATE` header, because the
  script never reached the server.
- **The activity log (AD-19)** names a refusal's place as it names a run's: the shared connection's name, the server and
  the database (`ExecutionAudit.PlaceOf`). Events written before keep the connection's id.

## 5. Allowed databases

When the shared connection lists allowed databases:

- `USE db` (T-SQL) and `ChangeDatabase` must name a listed database. PostgreSQL has no `USE`; its database is fixed
  per connection.
- A three-part name naming an unlisted database (`otherdb.dbo.t`) is **administration**, because it reaches
  outside the list.

## 5a. As built (US4, 2026-11-26)

- **T-SQL.** A statement keeps its own class and adds what it reaches: `SELECT … FROM OPENQUERY(…)` is read and
  administration, `SELECT NEXT VALUE FOR` read and data change, `INSERT … EXEC p` data change and run procedures. `IF` and
  `WHILE` are listed as read statements (with what their condition reaches) and their bodies are classed statement by
  statement; `BEGIN…END` and `TRY…CATCH` are not listed themselves. A procedure named in a variable (`EXEC @p`) is
  administration. `SELEC 1;` is not unparseable in T-SQL: it calls a procedure named `SELEC`.
- **PostgreSQL.** `EXPLAIN ANALYZE` is classed by the statement it runs; `COPY … TO STDOUT` is read; `DISCARD` and
  `LOCK` are administration; `PREPARE` is classed by its query and `EXECUTE` by what the script prepared (run procedures
  when the script did not prepare it). Temp tables are scratch when created by the script or named in `pg_temp`.
- **Several missing classes.** In the order read, data, schema, procedures, administration. The text names every permission
  that is missing (§4, ER-1); the activity log records the first class.
- **Where the check runs.** Execute (T-SQL after the GO split, PostgreSQL before the runner) for a signed-in user with
  Team mode on; a refusal opens no connection. The reply is recognised in the browser by its texts
  (`StatementRefusalTexts.IsRefusal`), so there is no wire change; a PostgreSQL refusal line carries SQLSTATE `42501`
  so the browser reads its line as a script line.

## 6. Corpus (SC-004 gate)

- **Files.** `tests/fixtures/statement-classes/tsql/*.sql` and `tests/fixtures/statement-classes/postgresql/*.sql`.
  Each file holds one script.
- **Expectations.** Each is paired with `*.expected.json`:
  `{ "statements": [ { "line": 3, "classes": ["data"] } ], "parseable": true }`.
- **Coverage.** At least one case for every row of §2 and §3. That includes the traps:
  - strings and comments that contain keywords;
  - dollar-quoted bodies;
  - nested blocks;
  - temporary objects, and names that only look like one (aliases, CTEs, a temp table that is gone, `search_path`);
  - `OUTPUT … INTO` and data changes nested in another statement;
  - dynamic SQL;
  - read-only lifting, by statement and by function call;
  - three-part names.
- **The gate.** `StatementClassCorpusTests` (Engine.Tests for T-SQL, PostgreSql.Tests for PostgreSQL) must match
  100%. A new row added to a table above lands with its corpus case.
