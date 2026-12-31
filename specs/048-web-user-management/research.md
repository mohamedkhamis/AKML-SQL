# Research: Team Mode — Users, Roles and Saved Queries for the Web Edition

**Feature**: [spec.md](./spec.md) · **Plan**: [plan.md](./plan.md) · **Date**: 2026-11-25

Each entry gives the decision, the reason, and what else was considered. Code references point at the tree as of
`master` af0057ed. Nothing in the Technical Context was left as NEEDS CLARIFICATION: the 17 answers in the spec's
Clarifications section and the code reading below settle every point.

---

## R1 — Where Team mode runs

**Decision**:

- Team mode exists only in the **web-mode engine** (`AkmlSql.Engine.exe --web --config …`, normally the
  `AkmlSqlWebEngine` Windows service, `EngineHost.RunWebAsync`). Such an engine advertises a new capability,
  `team.v1`.
- The engine SSMS starts (`EngineHost.RunAsync`, named pipe plus an optional bridge) never offers Team mode.
- Every engine with a bridge advertises `library.v1` (saved queries). On an SSMS-started engine the library belongs
  to the local owner.

**Rationale**:

- A team server has to outlive any one Windows session. The SSMS-started engine is per user and ends with SSMS
  (parent-PID watch).
- The service already holds machine state in `%ProgramData%\AKML SQL Web\`, behind an ACL limited to
  Administrators and SYSTEM (`SecureDirectory`).
- Named-pipe requests (SSMS) never carry a Team principal, so SSMS behaves exactly as before (FR-053).

**Alternatives**:

- *Team mode in both engines*: rejected. It would make a per-user, short-lived process a multi-user server.
- *A separate "team server" executable*: rejected under Principle V. The web-mode engine already is the server,
  with the transport, the TLS rule and the service registration.

## R2 — The Team store: location and layout

**Decision**:

- One folder, `<directory of the engine's --config>\team\`. For the installed service that is
  `%ProgramData%\AKML SQL Web\team\`. For an engine started without `--config` it is `Constants.AppDataPath\team\`.
- It inherits its parent's ACL. For the installed service the parent is `%ProgramData%\AKML SQL Web\`, which the
  installer hardens to Administrators and SYSTEM. When that default parent does not exist yet (a service started
  outside the installer), it is first created through `SecureDirectory.EnsureSecured`, as the PIN file's folder
  already is.
- A sandbox engine started by a test inherits its temporary folder's ACL, so it runs without elevation.

```text
team\
  team.db                     accounts, roles, sessions, policy, shared & personal connections, grants, library, preferences, team state
  audit.db                    the audit log (append-only API)
  history.db                  Team-mode query history (HistoryDatabase schema v5); created at the first activation
  keys\master.key             the team master key, DPAPI (LocalMachine) protected
  keys\backup.key             the passphrase-derived backup key + salt, DPAPI protected (scheduled backups)
  users\{userId}\styles\      the user's own format styles (a per-user ProfileManager's custom folder)
  users\{userId}\snippets\    the user's own snippets (a per-user SnippetRequestHandler's personal folder)
  shared\styles\              team styles (every ProfileManager's team folder)
  shared\snippets\            team snippets (every SnippetRequestHandler's team source)
  backups\                    the default backup folder
```

**Rationale**:

- Deriving the folder from `--config` isolates every sandbox engine the tests start (each has its own config
  directory) with no new setting.
- Keeping everything in one folder makes backup and restore one operation: archive the folder, replace the folder
  (R21).

**Alternatives**:

- *Tables inside the existing history database*: rejected. That database sits in the service account's roaming
  AppData, which the support tool, running as an administrator, cannot locate reliably. It is also shared with
  SSMS when an engine is run by hand.
- *`config.json` keys*: rejected. These are relational, concurrent records that need search, versions and
  retention.

## R3 — Storage engine

**Decision**:

- SQLite through `Microsoft.Data.Sqlite` 10.*, which the engine already references.
- The same pragmas as `HistoryDatabase`: `journal_mode=WAL`, `busy_timeout=5000`, `foreign_keys=ON`. Plus the
  same `metadata(schema_version)` upsert, the same corruption handling and one connection per operation.
- FTS5 for library search, as history already does.
- `team.db` and `audit.db` are separate files. The audit log grows with every statement, so a separate file gets
  its own retention and vacuum and never slows the account tables.

**Rationale**: no new dependency (Principle II pins), and a proven pattern in this repository: history scale tests
and corruption recovery already exist.

**Alternatives**:

- *LiteDB or JSON files*: rejected. LiteDB would be a new package; JSON files have no transactions.
- *One file for everything*: rejected. Audit growth and vacuum would affect sign-in latency.

## R4 — Who a request acts for (the principal)

**Decision**: every bridge request carries an ambient principal, kept on the per-connection holder that
`BridgeConnection` already shares between the transport loop and its handlers. A new `TeamPrincipal.Current` reads
it. Three Team states, stored in `team.db`:

| State | Team mode | Bridge principal | Where per-user data lives |
| --- | --- | --- | --- |
| **Never** (no activation yet) | off | the *local owner* (fixed id `owner`, no credentials) | Classic places: the engine's history database, styles and snippets folders. Library in `team.db`. |
| **On** | on | the signed-in user | Team store: `history.db`, `users\{id}\…`, `team.db` |
| **Off** (after an activation) | off | the owner account (no sign-in) | Team store, as the owner (FR-005) |

- Named-pipe requests (SSMS) have no principal; every handler then behaves exactly as today.
- The first activation migrates the single-user data to the owner:
  - classic web history is copied into `history.db`;
  - the engine's custom styles and personal snippets are copied into `users\owner\…`.
- Browser-held data is offered per browser at first sign-in (FR-052, R18).

**Rationale**:

- The library exists in both modes (FR-033) and belongs to an owner who may not have credentials yet.
- Once Team mode has been used, "off" must show the owner's data (FR-005).
- Before activation nothing about the classic stores changes (SC-010).

**Alternatives**:

- *Migrate classic history on upgrade for every install*: rejected. It is an upgrade-time migration for installs
  that may never use Team mode, and SC-010 asks for no change.

## R5 — Signing in over the bridge

**Decision**:

- **Handshake.** `HandshakeRequest` gains key 7, `SessionToken`. A Team-mode engine answers:
  - `Ok` (with `TeamMode=on` and the account) for a valid token;
  - otherwise the new status `sign_in_required`, with the reason (expired, signed out, ended by an administrator).
- **Before sign-in.** The connection stays open but **pre-authenticated**. The transport admits only
  `HandshakeRequest` and the new `SignInRequest` (231). Both are answered inline on the read loop, as the
  handshake is today, so the gate state is settled before the next frame is read.
- **Opening the gate.** The gate opens on a flag the handshake and sign-in handlers set on the connection holder.
  This replaces parsing the response (`TryReadHandshakeOk`) for the Team path; the PIN path is unchanged.
- **Tokens.**
  - A session token is 32 random bytes, base64url. The engine stores only its SHA-256, as `BearerTokenStore` does
    for pairing tokens.
  - The browser keeps the token wrapped with its non-extractable AES-GCM key, in a new global IndexedDB store
    `teamAuth`, the same way `PairingTokenVault` keeps pairing tokens.
- **Turning Team mode on** revokes every pairing token, stops publishing `pairing-pin.txt` (the file says sign-in
  is required) and closes every other bridge connection with close code 1008 "team mode turned on".
- **Sessions ending.** A session that ends closes its sockets with 1008 "session ended: {reason}". The browser
  shows the sign-in page with the reason.

**Rationale**:

- It keeps one socket per browser and one handshake.
- It reuses the transport's existing pre-handshake gate (spec 026 C1), the token-hash store pattern and the
  browser vault. No new HTTP endpoint and no cookie, so there is no CSRF surface.
- The bridge already runs over TLS whenever it is reachable from another computer (FR-013a of spec 021), which
  covers FR-017.

**Alternatives**:

- *HTTP cookie sign-in on the static page*: rejected. IIS hosting serves the page without the engine, and the
  bridge port is a different origin.
- *Reuse pairing tokens as sessions*: rejected. They are device credentials with 90-day lifetimes and no user.

## R6 — Passwords

**Decision**:

- **Hashing.** PBKDF2-HMAC-SHA256 (`Rfc2898DeriveBytes.Pbkdf2`) with 600,000 iterations, a 16-byte salt and a
  32-byte hash. The stored form is versioned: `pbkdf2-sha256$600000${salt}${hash}`.
- **Verification** uses `CryptographicOperations.FixedTimeEquals`.
- **Upgrades.** A hash with fewer iterations than current is re-hashed at the next successful sign-in.
- **Unknown usernames.** Sign-in still runs a full PBKDF2 against a fixed dummy hash, so timing does not reveal
  whether the username exists.
- **Policy (FR-009):**
  - at least 12 characters, configurable from 8 to 128;
  - must not contain the username (case-insensitive);
  - must not be on a list of common passwords: the 10,000-entry list from SecLists (MIT licence), embedded as a
    gzip resource of about 30 KB and compared case-insensitively. Only 10 of its entries reach the default 12
    characters, so an entry with digits, spaces or symbols added before or after it (`password12345`, `Password123!`)
    is refused too; an entry inside other words is not, and a password with no letters is compared only as a whole
    (UI review 2026-12-03, TM5). A larger list was the alternative; it would grow the engine;
  - no composition rules and no expiry, as NIST SP 800-63B advises;
  - an administrator can require a change at next sign-in.
- **Temporary passwords** (create and reset) must also pass the policy. They set `must_change_password`. The
  web administrator and support tool generate 16 characters from an unambiguous alphabet, or the configured minimum when it is longer.

**Rationale**:

- PBKDF2-SHA256 at 600k is the OWASP 2023 figure for PBKDF2, and it is built into .NET 10. Argon2id would need a
  new package.
- About 0.2 s per verification keeps sign-in within SC-008's 2 s.
- The versioned format allows a later move to Argon2id without a migration.

**Alternatives**:

- *Argon2id (Konscious, Isopoh)*: rejected for now (new dependency, Principle II); the hash format leaves room.
- *An online breached-password check (k-anonymity)*: rejected. It needs network access from the server and
  discloses a hash prefix.

## R7 — Failed sign-ins, lockout and throttling

**Decision**:

- **Per account.** Consecutive failures are stored on the user (`failed_count`, `locked_until`). At the policy
  threshold (default 5) the account is locked for the policy period (default 15 minutes).
  - The account unlocks on expiry, by an administrator, or by the support tool.
  - A success resets the count.
- **Per source address.** A sliding window, kept in memory in the same shape as `PairingService`'s
  `AttemptHistory`: after 10 failures in 5 minutes, that address gets `throttled` for 5 minutes.
- **Attempts in flight (review R07, R22, 2026-12-03).** One address's sign-ins take turns: at most half the derivation
  slots at once, the rest wait asynchronously and are judged against the throttle when their turn comes. One account
  never has more attempts tested at once than its failures left before the lock (an excess attempt costs the same
  derivation and fails, reason `attempts_in_flight`), and an attempt is judged on the account row as it is after the
  derivation. Counting a failure never removes a lock. Derivations leave one processor free.
- **Other password checks (review R24, 2026-12-03).** The current password of a password change and the owner's
  password when Team mode is turned on again count like failed sign-ins: the account lock, the address throttle, and a
  failed audit entry (`password.changed` / `team.enabled`). A locked account is refused before the check.
- **No global breaker.** A global breaker would let one source lock everyone out (denial of service), and the
  per-account lockout already protects each account.
- **One message for every failure:** "The username or password is not correct, or the account cannot sign in now."
  The audit log records the real reason (R16).

**Rationale**: FR-011 as specified, with the existing PIN rate-limit idea and no denial-of-service lever.

**Alternatives**:

- *Exponential delay instead of lockout*: rejected, because the spec fixes lockout.
- *A CAPTCHA*: out of scope for an internal tool.

## R8 — Sessions

**Decision**:

- **Record.** A session row in `team.db` holds id, token hash, user, created, last activity, idle and absolute
  expiry, source address, browser label, and ended-at with a reason.
- **Cache.** An in-memory cache (`TeamSessions`) serves every request. Activity is bumped in memory and flushed
  every 60 s and at shutdown.
- **Sweeper.** Every 15 s it ends sessions past their idle or maximum time.
- **Running statements count as activity.** A session with a running statement is not idle (FR-012). The sweeper
  asks the connection registry whether any engine session owned by that sign-in session has a running query.
- **What the page sends by itself does not** (as built after the UI test of 2026-12-29, SI-21). The schema check every 30 s
  kept a connected session alive for its whole maximum time. The page reports keys and clicks with `Ping` instead, and the
  sweeper warns a minute before the end (ipc-team.md §4.7). Nor does what an open page reads anew after an administrator's
  change (CD-4): the engine goes by the 15 seconds after its notice, not by a list of requests.
- **Ending a session** (sign-out, revoke, disable, delete, password change by an administrator or the user, policy
  change) does two things:
  1. It closes that session's bridge connections. `BridgeConnection` gains a lookup by sign-in session id, next to
     its token-hash lookup from spec 047.
  2. It closes the user's engine sessions bound to it: it disposes their `SessionConnection`s, whose `CloseAsync`
     cancels a running command.

  Both happen at once; the 5-second budget of SC-005 is for the browser to notice.
- **Restarts.** Sessions survive an engine restart because they are stored rows (FR-016).
- **Support-tool changes** bump a `store_epoch` row. The engine polls it every 5 s, reloads its caches, and applies a
  changed Team state with the same side effects as an in-app transition (R22).

**Alternatives**:

- *Write every request's activity to SQLite*: rejected; too much write traffic.
- *JWT-style stateless tokens*: rejected. They cannot be revoked within 5 s without a store anyway.

## R9 — Authorization: one gate before dispatch

**Decision**:

- **Where.** A new `RpcRouter.AccessGuard` hook runs before the existing `DialectGuard`, in the same pattern. It is
  active only for bridge requests.
- **What it applies.** A static table, `TeamAccessMap`, gives each message type a rule:
  - *Public*: handshake and sign-in only.
  - *Signed in*: any user with a valid session.
  - *Permission X*.
  - *Owner or admin rule in the handler*, for the library, history and sessions.
  - *Not over the bridge in Team mode*, for requests that touch the server's own files or process: `Shutdown`,
    `BulkFormat`/`Cancel`, `ProfileExportSqlPrompt`, `GridExport`, `AnalysisSettingsChanged`, `SessionSuppression`,
    the engine-side AI types, the spec-014 stubs, `PairingList`/`Revoke`.
- **Fail-closed.** A message type with no entry is refused in Team mode. A test asserts that every type registered
  in `EngineHandlerRegistry` has an entry, so a new handler cannot slip through (a ratchet in the style of
  Principle III).
- **Password change pending.** A principal that must change its password may send only `AccountGet`,
  `PasswordChange` and `SignOut`.
- **Fresh permissions.** Permissions are read from an in-memory snapshot per user, rebuilt when roles, assignments
  or grants change. A change applies to the next request with no sign-in (FR-021).
- **Telling the browser.** The engine pushes a notification (`AccountNotice`, 277, request id 0), so the browser
  refreshes its account and hides what is no longer allowed.

**Rationale**:

- FR-026 (server-side enforcement) needs one choke point that cannot be skipped by a modified client.
- The router already has exactly such a hook (spec 042 FR-092).
- Several existing handlers write files on the server: `GridExport` takes an `OutputPath`; `ProfileExportSqlPrompt`
  writes to a path; `BulkFormat` walks folders. A paired browser can reach them today ("a paired browser already
  holds the engine account's power", spec 047). In Team mode they must be closed to users.

**Alternatives**:

- *Checks inside each handler*: rejected. It is easy to miss one, and there is nothing to prove completeness.
- *A browser-only gate*: rejected by FR-026.

## R10 — One user can never reach another's engine session

**Decision**:

- **Owner stamp.** `SessionState` gains `OwnerUserId`, stamped when a Team principal first creates the session.
- **Lookups refuse foreign sessions.**
  - `SessionManager`: `GetSession`, `UpdateSession`, `UpdateDocument`, `Disconnect`, `RemoveSession`.
  - `ExecuteCancelHandler` and `SessionPasswordCopy`.
  - The schema handlers check `SessionManager.GetSession` before reading `SchemaCacheManager`.

  A foreign session reads as "no such session"; the caller learns nothing about it.
- **Marker interface.** `ISessionScoped` (Core, `string SessionId { get; }`) is added to every request DTO that
  carries a session id. The router's typed adapter refuses a foreign session id before the handler runs. The raw
  handlers (execute, parse, apply, cancel, crud, script-as, find-invalid, navigation) check through the same
  helper.
- **Ratchet test.** Every request DTO with a `SessionId` property implements `ISessionScoped`.
- **History and library ids.** Rows are checked against the principal in their stores: mutations need ownership;
  administrator reads follow R15/R17.
- **Copying a password** (`CopyPasswordFromSessionId`) also requires the same owner, besides today's same-page
  rule.

**Rationale**:

- Session ids are random and unguessable, but SC-003 asks for 100% refusal, and ids appear in logs.
- Ownership in the session registries is one rule in a few places, instead of rewriting payloads.

**Alternatives**:

- *Prefixing session ids per user at the transport*: rejected. The transport cannot rewrite MessagePack payloads
  generically.

## R11 — Statement classes and the pre-run check

**Decision**:

- **Where.** `StatementGuard` runs in `ExecuteQueryHandler` after the existing GO split and before
  `RunExclusiveAsync`, only for a Team principal. A refusal reuses `ExecuteOutcome.RefuseScript`: one Error message
  per refused statement, each with its `BatchIndex` and `Line`, so the existing Messages view jumps to it. Nothing
  runs (FR-022). No reply key changes.
- **T-SQL.** A ScriptDom `TSqlFragmentVisitor` over each batch's parsed statements, recursing into
  `IF`/`WHILE`/`BEGIN…END`/`TRY…CATCH`. The class table is [contracts/statement-classes.md](./contracts/statement-classes.md):
  - temporary tables and table variables are scratch space, so read;
  - `EXEC proc` is *run procedures*, while `EXEC('…')` and `sp_executesql` are *administration* (their text is not
    checked);
  - `OPENROWSET`/`OPENQUERY`/`OPENDATASOURCE` are *administration*;
  - `SELECT … INTO` a permanent table is a schema change plus a data change;
  - `USE` is read, plus an allowed-databases check.
- **PostgreSQL.** A new `PgStatementClassifier` in `AkmlSql.PostgreSql` switches on each top-level parse node of
  `PgParser.Parse`. `CALL` is run procedures. `DO` is administration. These are also administration because they
  would lift the read-only guard of R12: `SET` / `RESET` of `default_transaction_read_only` or
  `transaction_read_only`, `SET SESSION CHARACTERISTICS`, and `BEGIN`/`START TRANSACTION READ WRITE`.
- **Unparseable scripts.** A script that does not parse cannot be classified, so for a user without
  administration it is refused with "AKML could not read this script, so it cannot check it" (FR-022's
  unclassifiable rule).
- **Effective rights.** The classes a session may run are the user's role permissions, intersected with the
  session's grant level for a shared connection (R13).
- **Other paths.**
  - Grid Apply needs `grid.edit` plus *data change* on the session.
  - Refactorings and generated scripts are text until run, so the same guard covers them at Execute (FR-023).
  - Parse (219) runs nothing, so it needs only sign-in. That is the engine's to keep: a script that could switch
    `PARSEONLY` off is answered without the server (`ParseScriptGuard`; spec 041 `contracts/ipc.md` › ExecuteParse).
- **The corpus** (`tests/fixtures/statement-classes/`, T-SQL and PostgreSQL) is the SC-004 gate at 100%.

**Rationale**:

- It reuses the two parsers the engine already runs and the existing whole-script refusal.
- The table errs to *administration* wherever text escapes inspection.

**Alternatives**:

- *Keyword scanning*: rejected. Strings, comments and dollar quotes defeat it.
- *Server-side `SET PARSEONLY` checks*: these do not classify.

## R12 — Defence in depth for read-only access

**Decision**:

- **PostgreSQL.** A session whose effective rights are read-only (a read-only grant, or a role with only *read*)
  opens with `Options=-c default_transaction_read_only=on`. The server then refuses writes the guard could not see,
  for example a volatile function called from `SELECT`. R11 makes lifting that setting an administration statement.
  The setting is a session default, so code the guard cannot read (a function whose body calls `set_config`) could
  switch it off for the statements after it. The runner therefore sends `SET default_transaction_read_only = on`
  before every statement of such a session (review 2026-12-03, S3): each statement outside a transaction block starts
  its own transaction, and a transaction takes its mode from the default when it starts. Inside a block the mode is
  already fixed and cannot be changed after the block's first query.
- **SQL Server.** SQL Server has no session read-only switch (`ApplicationIntent=ReadOnly` only routes to
  secondaries). The administrator is guided instead (FR-024):
  - Test connection reports whether the login can change data, with one query using `HAS_PERMS_BY_NAME` on the
    default database for INSERT, UPDATE, DELETE and ALTER.
  - The grants editor warns when such a login is granted "read only".
  - **Amended (live QA 2026-12-02, QA-05).** A database-scope check missed a login granted UPDATE on one table. When
    the database answer is no, a second query asks `HAS_PERMS_BY_NAME` on each visible user table and view (schema
    grants and role membership included) and stops at the first hit; the reply names the scope (`database` or
    `objects`). If that query fails or times out (20 s), the answer is unknown (`null`), and the editor says so
    rather than saying nothing. A login checked and found without write permission gets a note that procedures are not
    part of the check.

**Rationale**: the spec states that the check in the app is a guardrail, not a boundary. This adds a real boundary
where the server offers one, at no cost.

**Alternatives**:

- *Wrapping every run in a transaction and rolling it back*: rejected. It breaks reads that need commits (temp
  tables across batches, `SET` state) and gives false safety for non-transactional actions.

## R13 — Shared connections, grants and secrets

**Decision**:

- **Definitions.** A shared connection is stored in `team.db`: kind, server, port, default database, allowed
  databases (empty means every database the login can open), options (encrypt, trust certificate), and an auth mode
  of `sql` (login plus secret) or `engineWindows`.
- **Grants** go to a role or a user, each with a level: read only `{read}`, read and change data
  `{read, data, procedures}`, or full `{all five}`. A user's level on a connection is the most generous grant they
  hold.
- **Connecting.** The browser sends `ConnectionInfo.SharedConnectionId` (new key 8) with the database. The engine:
  1. checks the grant and the allowed databases;
  2. builds the connection string itself, ignoring any string from the browser;
  3. stamps the session with the shared id and its level (R11, R12).

  `TestSqlConnection`, `ListDatabases` and `ChangeDatabase` take the same id. `ListDatabases` filters to the allowed
  databases.
- **`engineWindows` connections** open as the engine's account even for a browser on the server: `SqlOpen` skips
  the `BridgeCaller` impersonation for them. Such a connection may name a remote server because the administrator
  fixed the target. `BridgeSqlTargetGuard`'s confused-deputy refusal is about targets the browser chooses.
- **Key hierarchy for secrets.**
  - A random 256-bit *team master key* in `keys\master.key`, protected with DPAPI `LocalMachine` plus fixed
    entropy. The folder ACL keeps non-administrators out.
  - Every secret (shared-connection passwords, personal remembered passwords) is AES-256-GCM under the master key,
    with AAD `{table}:{row id}:{purpose}`.
  - Backups carry the master key inside their encrypted body (R21), so a restore on another computer keeps every
    secret working (FR-006c).
- **Never sent.** No secret goes to a browser. An edit with an empty password keeps the stored one.

**Rationale**:

- `LocalMachine` DPAPI lets both the service (LocalSystem) and the support tool (an elevated administrator) use
  the key on that machine.
- The master key lets secrets move with a backup, which DPAPI alone cannot do.

**Alternatives**:

- *DPAPI `CurrentUser` per secret* (as `SqlCredentialStore` does): rejected. It cannot be restored on another
  computer, and the support tool cannot open it.
- *Storing secrets in Windows Credential Manager*: same problem.

## R14 — Personal connections and Windows authentication

**Decision**:

- **Storage.** In Team mode, personal connections are rows in `team.db` owned by the user, listed with the granted
  shared connections by `ConnectionsList` (267). They need `connections.personal`.
- **Remembered passwords** are the user's own (R13 vault). They replace `SqlCredentialStore` and the PostgreSQL
  credential resolver for Team principals only. Classic mode is unchanged.
- **Windows authentication** (FR-032):
  - Ambient identity (Integrated Security, Entra integrated/default) is allowed only when `BridgeCaller.Current` is
    set: a browser on the server whose Windows user was resolved. It then signs in as that user, as today.
  - **LAN-address connections from the server.** `LoopbackCaller` resolves only loopback peers today. In LAN mode,
    a browser on the server usually connects through the server's own LAN address (`https://COMPUTERNAME:port`). So
    in Team mode `WebSocketTransport.ResolveCaller` also resolves a peer whose address is one of this computer's own
    addresses (`ILocalAddresses`). It uses the same TCP-table lookup, which only finds processes on this machine.
    Classic mode keeps the loopback-only rule, so its behaviour does not change.
  - Every other personal connection with ambient identity is refused, **including a SQL Server on the engine's own
    machine**, which classic mode allows as the engine account.
  - When the browser's user cannot be resolved, the result is a refusal, never the engine account.

**Rationale**: the spec's rule. Today a remote paired browser signing in to a local SQL Server with Windows
authentication gets LocalSystem's rights (`BridgeSqlTargetGuard` allows local targets).

## R15 — The library

**Decision**:

- **Tables** in `team.db`: `folders`, `queries`, `query_versions`, `folder_grants`, plus an FTS5 table over
  name, description and SQL text.
  - Private roots: one per user, created on demand.
  - Shared roots: owned by the creator, with grants on the root only. Subfolders inherit (FR-040).
- **Saving and conflicts.** A save carries `BaseVersion`. If the current version differs, the reply is `conflict`
  with the current version, and the browser offers the three choices of FR-038.
  - *Save as newest* writes with `Force`. The other change stays as a version.
  - *Save as copy* writes a new query.
- **Versions.** Each save appends a `query_versions` row. At most 100 are kept per query, oldest dropped (FR-036).
  Restoring a version saves it as the newest.
- **Deletion** is soft (`deleted_at`). It is purged after 30 days by a daily job, and restorable before that
  (FR-039).
- **Limits.** Text is at most 10 MB in characters and in UTF-8 bytes, the editor's own limit, so a save fits one
  16 MB frame. An import is sent in batches of at most 12 MB per request.
- **Administrator review** (FR-041): `Library` reads take `ForUserId`. Each opening of another user's private
  query writes an audit entry; browsing writes one entry per administrator and target user per 10 minutes.
- **Linked connection**: `connection_ref` is `shared:{id}`, `personal:{id}` or null, plus a database. Opening a
  query whose connection the user can no longer use opens it unconnected, with the reason.

**Rationale**: SQLite FTS5 answers 5,000 rows far below SC-007's second. Optimistic concurrency matches the
editor's text-with-baseline model (spec 041).

**Alternatives**:

- *Library as `.sql` files in folders*: rejected. Sharing, grants, versions and search would all be rebuilt over a
  file system.

## R16 — Team-mode history, audit and review

**Decision**:

- **History.**
  - `HistoryDatabase` gets a public path constructor, so the Team store opens `team\history.db`.
  - Schema v5 adds a nullable `user_id` to `history` and `query_sessions`, with an index on
    `(user_id, executed_at)`. The same migration runs on classic databases, where the column stays null.
  - `HistoryRecord` is stamped with the principal on the engine. The browser never supplies a user.
  - `HistorySearch` filters by the principal. An administrator may pass `ForUserId` (key 16) to review read-only.
  - `HistoryAction` mutations require ownership of every entry id.
  - The first activation copies the classic web history in with the owner's id, through `ATTACH DATABASE`. The
    classic database is not modified.
- **Audit.**
  - `audit.db`, one table, with these columns: id, time, event, user id, username snapshot, source address,
    outcome, target, details JSON, connection, server, database, statement text (≤ 64 KB, flagged if shortened),
    rows and duration.
  - Statement runs are written **before** they execute, with outcome `started`. The engine completes the outcome
    once afterwards; nothing else changes an entry. An engine that stops mid-run leaves "outcome unknown".
  - Refused scripts write one `statement.refused` entry listing the refusals.
  - Retention is purged daily (default 365 days, 30–3650).
  - Search is paged, with filters on user, event, connection and dates. The export is CSV, built in the browser
    from paged searches and labelled as personal data (FR-049). Each export is itself audited.
- **No secrets.** Details never hold passwords, tokens or connection strings. A sanitizer removes the value after a password name
  from anything recorded as text; statement text keeps all SQL around it (review 2026-12-03, R09; contracts/ipc-team.md §6).

**Rationale**:

- The browser reports history for its own convenience (it sends `HistoryRecord` today), so history cannot be the
  record of accountability. The engine-written audit is that record (FR-046), and it does not depend on the client.
- Writing before the run means a crash cannot hide a statement that ran.

**Alternatives**:

- *Recording history on the engine instead of the browser*: not needed. Stamping the user fixes isolation, and
  audit covers accountability.
- *A hash chain for tamper evidence*: rejected under Principle V. The spec asks for "nobody can change" through the
  product; a Windows administrator with file access is outside that threat model.

## R17 — Account, review and directory reads

**Decision**:

- **`AccountGet`** returns the user's id, username, display name, roles, permissions, owner flag, whether a
  password change is due, whether this is the first sign-in, and the policy's minimum password length.
- **`Directory`** (275) lists active users (id, username, display name) and roles. Users who may share folders or
  manage need it for grant pickers. It exposes no email, status or sign-in data.
- **Administrator reviews** of history and libraries are read-only and audited (R15, R16).

## R18 — Settings, styles and snippets that follow the user

**Decision**:

- **Settings.**
  - The synced document is the existing settings export envelope (`SettingsPortabilityService`). It holds only the
    sections FR-050 names: General, Editor, Format, Queries and Code analysis. AI and Layout stay per browser.
  - It is stored with `Preferences` (271) under the key `settings`, with `updatedUtc`.
  - At sign-in the browser pulls it and imports it when it is newer than its last sync.
  - On any change it pushes after 2 s of quiet: only the settings that were changed, which the engine merges into the
    stored document, so the last writer wins per setting (owner decision 2026-12-30 after the UI test of 2026-12-29,
    ST-1; before, the whole document was last-writer-wins and a page left open put old values back).
- **Styles and snippets** stay on the engine, where they already live. In Team mode the engine keeps one
  `ProfileManager` and one `SnippetRequestHandler` per user, cached in an LRU of 50. Each has the user's own folder
  as its personal or custom folder and `team\shared\…` as its team folder. The existing profile and snippet
  messages then act per user with no change on the wire.
- **Team content.**
  - Publishing (`TeamContent`, 273) copies a user's style or snippet into the shared folder.
  - Removing deletes it. Both need `team.publish`.
  - The team sources are read-only to everyone else, as `SnippetSourceType.Team` already is.
- **Pre-Team browser data.** At the first sign-in on a browser that holds data from before Team mode, the user is
  offered it once (FR-052):
  - settings are imported into the user's database and pushed;
  - styles go through `ProfileImport`/`ProfileSave`;
  - snippets go through `SnippetSave`;
  - saved connections become personal connections when allowed, and are otherwise listed as skipped.

  The choice is recorded in the global browser database, whatever it was.

**Rationale**: it reuses the export envelope (built so it holds no keys or connections), the existing per-folder
constructors, and the team folder support of spec 040.

**Alternatives**:

- *A generic key-value sync of every IndexedDB store*: rejected. It would sync caches, keys and tabs, which the
  spec keeps per browser.

## R19 — Separating users in the browser

**Decision**:

- **Two kinds of database.** The global database `AkmlSqlWeb` keeps what is needed before anyone signs in:
  engines, pairing tokens, the wrap key and the new `teamAuth` store (Team flag, wrapped session token, user, the
  user's database name, the import choice). `DB_VERSION` goes 5 → 6.
- **One database per Team user.** Every other store lives in `AkmlSqlWeb.u.{h}`, where `h` is the first 16 hex
  digits of SHA-256(engine record id + "/" + user id).
  - The store list and version are the same as the global database.
  - `akml-indexeddb.js` routes each store to the global or the selected user database.
  - `selectUserDatabase(name)` is called at start-up before any store is read.
- **Changing user reloads the app.** Signing in, signing out and switching users reload the page, so every
  singleton service starts clean against the right database. No cached record of one user can reach another
  (SC-003).
- **"Sign out and remove this browser's data"** deletes the user's database and clears their `teamAuth` entry.
- **Threat model**, stated in the docs: this separates users who share a browser in the app's own UI. A person who
  controls the browser profile, for example with developer tools, can read any of it, as with any web page.
  Shared computers should use separate profiles or "remove data" at sign-out.

**Rationale**:

- Per-database partitioning is total by construction and needs no change to any of the twenty-odd store services.
- The reload removes in-memory leaks.

**Alternatives**:

- *A per-user key prefix inside one database*: rejected. Every store would need changes, and one missed key leaks.
- *Re-creating services in place on sign-in*: rejected. It is fragile across 40 singletons.

## R20 — The sign-in gate in the web app

**Decision**:

- **`TeamGate`.** A new component in `MainLayout` wraps the header, `@Body` and the status bar.
- **The page manifest knows Team mode.** IIS and "Don't host" installs serve the page from `{app}\Web`, and setup
  writes `akml-engine.json` there (spec 047). The engine now keeps a `teamMode` field in that file (`true` / `false`)
  up to date:
  - at start-up and on every Team transition;
  - by an atomic rewrite that keeps the other fields;
  - only when the file exists beside its own install, `{app}\Engine\..\Web\akml-engine.json`.

  Setup and repair (`web-engine-manifest.ps1`) keep an existing `teamMode` value when they rewrite the file. With
  Service hosting the engine serves the page itself, so a page that loads came from a running engine.
- **Waiting for the engine.** While the bridge has not answered its first handshake, it renders a neutral
  "Connecting to the AKML server…" panel, up to 2 s, when any of these holds:
  - the page was served by or for an engine (`IPageEngine`);
  - the manifest says `teamMode: true`;
  - `teamAuth` says this engine is in Team mode.

  Then:
  - In Team mode with no valid session, it shows the **sign-in page** only. That page has only the sign-in form and
    links to the public help, and nothing of the workspace is mounted (FR-003).
  - When the engine cannot be reached but Team mode is known (from the manifest or `teamAuth`), it shows the sign-in
    page with "cannot reach the AKML server". This holds even for a browser that has never reached the server.
  - Otherwise it renders the workspace exactly as today.
- **A password change due** shows the change-password page only.
- **First sign-in** shows a one-time notice with the administrator-visibility text (FR-044).
- **Administration routes** (`/admin/*`) render only for administrators. A non-administrator gets "not available"
  and no request is sent. Every request is refused on the engine anyway.
- **Remaining limit.** It applies only to a copy of the bundle served from somewhere other than the AKML install,
  such as a developer's `dotnet run`, which has no manifest. A browser that has never reached the engine cannot
  know Team mode is on there, and sees only its own browser-local tools until it reaches the engine. No server data
  is reachable without sign-in in any case.

**Rationale**: FR-003 and FR-006e, with no cost to single-user installs. Their manifest says `teamMode: false`, so
pages load at once from the browser's own data, or after one handshake (about 100 ms) when engine-served.

**Alternative rejected**: never showing the workspace before a handshake whenever a page engine is known. A
single-user IIS install whose engine is down would then lose its offline formatter, which SC-010 forbids.

## R21 — Backups

**Decision**:

- **The file** is `AKML-Team-{yyyyMMdd-HHmmss}-{scheduled|manual}.akmlbackup`. It has:
  - a plain header: magic `AKMLTB01`, then JSON with the format version, time, AKML version, store schema version,
    kind, KDF (PBKDF2-SHA256, iterations, salt) and cipher (AES-256-GCM, 1 MB chunks, nonce prefix);
  - a body that is a ZIP encrypted in chunks. The ZIP holds:
    - consistent copies of `team.db`, `audit.db` and `history.db` from the SQLite online backup API
      (`SqliteConnection.BackupDatabase`);
    - `users\**` and `shared\**`;
    - the raw master key;
    - a manifest with a SHA-256 per file.
- **The chunked encryption.**
  - Each chunk is AES-GCM with the nonce `prefix(8) ‖ index(4, big-endian)`.
  - The AAD is the header bytes plus a final-chunk flag, so truncation or reordering fails.
- **The key.**
  - The passphrase is set when Team mode is turned on, or later.
  - It is never stored. The engine keeps the derived key with its salt under DPAPI (`keys\backup.key`) so
    scheduled backups run unattended.
  - Restore asks for the passphrase.
- **The schedule.**
  - Daily, the first time the engine runs after 02:00 local, or 24 h after the last success, whichever is later.
  - On demand (`Backup` 257, `backupNow`).
  - The last 14 files of either kind are kept in the chosen folder: absolute, canonical, written to as a test,
    and outside the web root.
- **Failures** are shown in the Administration area until the next success, and audited (FR-006d).
- **Download.** `Backup download` sends 4 MB chunks over the authenticated bridge. The browser assembles and saves
  them. No new HTTP route.
- **Restore** (support tool only): decrypt and verify every chunk and the manifest, then confirm. Then it:
  1. stops the service;
  2. moves the current `team\` aside to `team.before-restore-{time}`;
  3. extracts the backup and re-protects the master key with this machine's DPAPI;
  4. clears the sessions, so all sessions end;
  5. writes `backup.restored` as the first new audit entry;
  6. starts the service.

  A backup from a newer store schema is refused.

**Rationale**:

- .NET's `AesGcm` is one-shot, so chunking keeps memory flat for large history databases.
- The online backup API gives consistent copies while the engine runs.
- Carrying the master key inside the encrypted body is what makes restore on new hardware work (SC-013).

**Alternatives**:

- *Zip with a password (ZipCrypto/AES-zip)*: rejected. It is weak or not supported by `System.IO.Compression`.
- *Copying the folder with the engine running*: rejected. It gives inconsistent SQLite files.
- *A download over a one-time HTTP URL*: rejected as a new HTTP surface on the bridge port.

## R22 — The support tool

**Decision**:

- **Form.** Verbs on the engine executable, so nothing new is installed:
  `AkmlSql.Engine.exe team <verb> [--config <path>]`. The default config is
  `%ProgramData%\AKML SQL Web\config.json`.
- **Verbs.**
  - `status`
  - `on --owner <name> [--display <name>]`: reads the password and the passphrase from standard input. Used by the
    tests and by owners without a browser on the server.
  - `reset-password --user <name>`: prints a temporary password and ends that user's sessions.
  - `unlock --user <name>`
  - `off`
  - `restore --file <path>`
- **Checks.** Each verb opens the Team store. When Windows denies access, the tool exits with code 5 and says to run
  it from an elevated prompt. The folder ACL is the gate: on the installed server only an elevated administrator
  gets through, while a test sandbox needs no elevation. Each verb writes its audit entry (`support.{verb}`) and
  bumps `store_epoch`.
- **Applying changes.** `on`, `off`, `reset-password` and `unlock` only write the store and bump `store_epoch`. A
  running engine applies them at its next poll (≤ 5 s), with the same side effects as a transition made in the
  browser, the 30-second grace included. The tool writes the audit entries (`support.{verb}`, and `team.enabled` /
  `team.disabled` by `support`), and the engine adds none, so each event is recorded once. A first `on` leaves the R4
  copies (classic history, styles, snippets) to the engine: they read the profile of the account that runs them, and
  the tool runs as whoever started it (contracts/storage-and-backup.md §1).
- **Restarts.** Only `restore` stops and starts the `AkmlSqlWebEngine` service, and only when `--config` resolves to
  the service's own config (`%ProgramData%\AKML SQL Web\config.json`, compared canonically). A sandbox store never
  touches an installed service.
- **Documentation**: [contracts/storage-and-backup.md](./contracts/storage-and-backup.md) §4 and the new public
  topic.

**Rationale**:

- FR-006 needs recovery without signing in.
- The engine executable already reads the store's code and runs on every server.
- The folder ACL means only an administrator can open the store at all.

**Alternatives**:

- *A PowerShell script in `{app}\Support`*: rejected. It would reimplement the store, hashing and backup format.

## R23 — Turning Team mode on and off

**Decision**:

- **"On the AKML server"** means the TCP peer of the connection is one of this computer's addresses: loopback or
  any unicast address of its network interfaces. This is decided when the connection opens, through an injectable
  address source so tests can simulate a remote peer. The handshake publishes it as `CanManageTeamHere` (key 12).
- **`TeamEnable` (245)** needs that check, a web-mode engine, and an authenticated classic connection.
  - **Never → On**:
    1. The request carries the owner's username, display name and password, and the backup passphrase.
    2. Create the store.
    3. Run the R4 migrations.
    4. Revoke the pairings and close the other connections (R5).
    5. Audit `team.enabled`.
    6. Return a session for the caller as the owner.
  - **Off → On** requires the owner's password.
- **`TeamDisable` (247)** needs an administrator with `team.manage` on the server, or the support tool. It ends
  every session and closes every connection. On LAN it regenerates and republishes the PIN.

**Rationale**: FR-002 and FR-004. A peer address cannot be forged on an established TCP connection. LAN-bound
browsers on the server itself connect from the machine's LAN address, so loopback alone would wrongly refuse them.

## R24 — Performance and scale

**Decision and evidence**:

- **Sign-in** costs one PBKDF2 of about 0.2 s. Hashing is bounded by a semaphore of `Environment.ProcessorCount`,
  so a burst queues instead of starving the query threads.
- **The per-request guard** is a dictionary lookup against an in-memory snapshot, with no database read.
- **Session activity** is in memory.
- **Library search**: FTS5 over 5,000 queries takes milliseconds. A seeded scale test, in the style of the
  existing `HistoryScaleTests`, asserts at most 1 s through the handler (SC-007).
- **Load**: 50 signed-in WebSocket clients each run `SELECT 1` in a loop while sign-in and saved-query opening are
  timed. p95 must be at most 2 s (SC-008). It is an opt-in category, `TeamLoad`, run against the PostgreSQL test
  server or a local SQL Server.
- **Audit write**: one SQLite insert of about 1 ms before each run, and one update after.

## R25 — Tests and harness

**Decision**:

- Engine unit and integration tests run with `TestAppDataRoot` and temporary store folders. The WebSocket tests
  use the existing transport test pattern (`WebSocketTransportTests`).
- **E2E.** `SandboxEngine` gains `StartTeamAsync(owner, password)`, which runs the support verb
  `team on --config <sandbox config>` before the start. A `TeamTestClient` (a MessagePack WebSocket client in the
  E2E harness) seeds users, roles, connections and grants without the UI.
- **Two browser contexts** prove isolation on one machine: users in two contexts, and two users in one context.
- **Remote callers** are simulated through the injectable address source of R23. The quickstart keeps one manual
  two-computer row.
- **Ratchets** (Principle III):
  - every registered message type is in `TeamAccessMap`;
  - every session-carrying DTO is `ISessionScoped`;
  - the statement-class corpus passes at 100%;
  - the axe gate extends to the new routes.

## R26 — Compatibility and upgrade

**Decision**:

- All IPC changes are append-only: new types 231–277, new keys on existing DTOs, one new handshake status.
- An engine that does not advertise `team.v1` / `library.v1` gets no Team or library interface.
- A web build older than this feature, talking to a Team-mode engine, sees an unknown handshake status and reports
  "Failed". Both ship in one installer, so the only way to see this is a stale browser cache. A reload fixes it.
- With Team mode never turned on, nothing about pairing, history, styles, snippets or browser storage changes,
  except that IndexedDB version 6 adds one empty store (SC-010).

---

## Plan-time spec amendments

**A2 (Edge Cases and Assumptions: the grace period).** The spec promised running statements "a stated grace
period" (Edge Cases) and "a short grace period" (Assumptions) when Team mode is turned on, but never gave a number.

- **Decision**: 30 seconds, for turning Team mode on and for turning it off.
  - For an engine session with a running statement, the engine waits up to 30 s for `SessionConnection.IsRunning`
    (T055) to turn false.
  - Only then does it call `SessionConnectionRegistry.CloseAsync(id, 2 s)`. That call cancels whatever still runs
    (its existing behaviour: it cancels first, then waits for the cancel to complete).
  - Idle engine sessions are cleared at once.
  - The browsers' sockets close at once in either case; only the server-side statement gets the grace.
  - The clearing runs in the background after the transition commits, so the TeamEnable or TeamDisable reply is not
    delayed.
  - A transition applied from a support-tool change (R22) gets the same grace.
  - The turn-on form and the turn-off confirmation say "Running statements get 30 seconds to finish."
- **Why**: a long data change cut at an arbitrary moment rolls back work the owner may not expect. 30 s covers
  ordinary statements without holding the transition open.

Recorded in spec.md (Edge Cases, Assumptions).

**A1 (FR-026, AI permission).** The web edition calls AI providers directly from the browser with the user's own
key (spec 028, M6). The AKML server never sees those calls, so it cannot refuse them.

- **Decision**: FR-026 now covers every permission whose action passes through the AKML server. AI assistance is
  enforced in the browser, as FR-025 already states. The server refuses the AI services it does provide:
  PostgreSQL redaction (`RedactRequest`) and the engine-side AI message types.
- **Why this is enough**: what a user could send to a provider is text they can already see and copy, and the
  spec's Out of Scope excludes preventing that.
- **Alternative rejected**: proxying every AI call through the engine. It is a new AI gateway with per-user key
  handling, for no protection the spec asks for.

Recorded in spec.md (FR-026).
