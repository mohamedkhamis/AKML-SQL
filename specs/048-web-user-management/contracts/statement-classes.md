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
| `INSERT`, `UPDATE`, `DELETE`, `MERGE`, `TRUNCATE TABLE`, `BULK INSERT`, `UPDATETEXT`/`WRITETEXT`, `SELECT NEXT VALUE FOR` | data change |
| `SELECT … INTO dbo.T` (permanent) | schema change + data change |
| `CREATE`/`ALTER`/`DROP` of table, view, procedure, function, trigger, type, synonym, sequence, index, statistics, schema, constraint, XML/fulltext index; `ENABLE`/`DISABLE TRIGGER`; `UPDATE STATISTICS`; `ALTER INDEX`; `sp_rename` as a procedure call is run procedures (named procedure) | schema change |
| `EXEC[UTE] schema.proc …`, `INSERT … EXEC proc` (also data change), the catalog-reading system procedures (`sp_help`, `sp_who`, `sp_columns`, … — `SystemProcedures.ReadOnly`) | run procedures |
| System procedures by what they do (live QA cycle 2, H2): `sp_rename`, `sp_changeobjectowner`, `sp_addextendedproperty`, `sp_refreshview`, … (`SystemProcedures.Schema`) | schema change |
| `xp_*`, and every other `sp_*` named without a schema or in `sys` (`sp_addrolemember`, `sp_configure`, `sp_MSforeachtable`, …) | administration |
| `INSERT`/`UPDATE`/`DELETE`/`MERGE` on scratch space with `OUTPUT … INTO` a permanent table (live QA cycle 2, H1) | data change |
| `EXEC('…')`, `EXEC (@sql)`, `sp_executesql` | administration (text not checked) |
| `OPENROWSET`, `OPENQUERY`, `OPENDATASOURCE`, `OPENXML` with a file, four-part names to linked servers | administration |
| `GRANT`, `DENY`, `REVOKE`, `CREATE`/`ALTER`/`DROP` `LOGIN`/`USER`/`ROLE`/`APPLICATION ROLE`/`CERTIFICATE`/`KEY`/`CREDENTIAL`, `ALTER ROLE … ADD MEMBER`, `ALTER AUTHORIZATION`, `EXECUTE AS`, `REVERT`, `SETUSER` | administration |
| `CREATE`/`ALTER`/`DROP DATABASE`, `BACKUP`, `RESTORE`, `DBCC`, `CHECKPOINT`, `KILL`, `SHUTDOWN`, `RECONFIGURE`, `ALTER SERVER CONFIGURATION`, server triggers, endpoints, Service Broker, `CREATE ASSEMBLY`, `ALTER DATABASE SCOPED CONFIGURATION` | administration |
| Anything else ScriptDom parses but the table does not name | administration |
| A batch that does not parse | the whole script is unclassifiable (§4) |

## 3. PostgreSQL (`PgStatementClassifier` in `AkmlSql.PostgreSql`)

Each top-level statement of `PgParser.Parse` is classed by its parse node.

| Parse node (libpg_query) | Class |
| --- | --- |
| `SelectStmt` (no `INTO`, no data-modifying CTE), `ExplainStmt` without `ANALYZE`, `ShowStmt`, `VariableSetStmt` (except the ones below), `TransactionStmt` (except `READ WRITE`), `DeclareCursorStmt`, `FetchStmt`, `ClosePortalStmt`, `ListenStmt`, `UnlistenStmt`, `PrepareStmt` and `DeallocateStmt` of a read statement | read |
| `SelectStmt` with a data-modifying CTE (`WITH x AS (DELETE …)`), `InsertStmt`, `UpdateStmt`, `DeleteStmt`, `MergeStmt`, `TruncateStmt`, `CopyStmt` FROM stdin, `NotifyStmt` | data change |
| `CreateTableAsStmt`, `SelectStmt … INTO`, every `Create*Stmt` / `Alter*Stmt` / `Drop*Stmt` / `RenameStmt` / `CommentStmt` / `IndexStmt` / `RefreshMatViewStmt` / `ReindexStmt` / `VacuumStmt` / `ClusterStmt` on objects of the database | schema change (plus data change for `CREATE TABLE AS`) |
| Temporary objects (`CREATE TEMP TABLE`, writes to temp tables) | read (scratch). On a read-only session the server itself refuses `CREATE` (R12). |
| `CallStmt`, `ExecuteStmt` of a prepared statement (classed by what it prepared) | run procedures |
| `DoStmt` | administration (anonymous code) |
| `GrantStmt`, `GrantRoleStmt`, `CreateRoleStmt`, `AlterRoleStmt`, `DropRoleStmt`, `AlterDefaultPrivilegesStmt`, `CreatedbStmt`, `DropdbStmt`, `AlterSystemStmt`, `CopyStmt` to or from a file or program, `LoadStmt`, `CreateExtensionStmt`, `CreateFdwStmt`, `CreateForeignServerStmt`, `CreateUserMappingStmt`, `CreateSubscriptionStmt`, `CreatePublicationStmt`, `CheckPointStmt` | administration |
| `VariableSetStmt` / `VariableShowStmt` setting `default_transaction_read_only`, `transaction_read_only`, `session_authorization` or `role`; `SET SESSION CHARACTERISTICS`; `RESET ALL`; `BEGIN`/`START TRANSACTION … READ WRITE`; `SET TRANSACTION READ WRITE` | administration (would lift R12) |
| Anything else | administration |
| A script that does not parse | unclassifiable (§4) |

## 4. Refusal texts

- **The rule.** Nothing in the script runs when anything is refused. Every refused statement is listed.
- **Where they appear.** The Messages tab, one Error line each, at the statement's batch and line, so the existing
  jump-to-line works.

| Case | Text |
| --- | --- |
| Missing permission | `Line {n}: {VERB} needs the "{permission label}" permission. Nothing in the script was run.` |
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

**`{VERB}`** is the statement's first one or two keywords, in capitals (`UPDATE`, `CREATE TABLE`, `EXEC`).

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
- **Several missing classes.** The refusal names the first missing class in the order read, data, schema, procedures,
  administration.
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
  - temporary objects;
  - dynamic SQL;
  - read-only lifting;
  - three-part names.
- **The gate.** `StatementClassCorpusTests` (Engine.Tests for T-SQL, PostgreSql.Tests for PostgreSQL) must match
  100%. A new row added to a table above lands with its corpus case.
