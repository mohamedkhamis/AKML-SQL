# Contract: Authorization in Team mode

**Feature**: [../spec.md](../spec.md) FR-019–FR-026, FR-029–FR-032, FR-040–FR-043 · **Research**: R9–R14

This applies only to **bridge** requests while Team mode is **on**. With Team mode off (states `never` and `off`),
every bridge request behaves as today, with three exceptions:

- `TeamEnable` needs the caller to be on the server.
- The account, session and administration messages answer "Team mode is off".
- The library serves the owner.

**As built (review of PR #262, R01/R05/R12).** "Team mode is off." is the access guard's answer, given before the
handler runs and before anything reads the store, as the router's error envelope. It is given to every caller: a
browser that has not shaken hands, the owner a classic handshake binds, and a connection that still carries a
session from before the turn-off. Which requests get it is a mark on the access map's row (`TeamOnly`), not a
range of numbers:

| While Team mode is `never` or `off` | Requests |
| --- | --- |
| Served | `SignIn` 231 (its own typed answer, status `failed`, "Team mode is not on."), `TeamStatus` 243, `TeamEnable` 245 (from the server only), `Library` 261 and `LibraryAction` 263 (the owner's library) |
| Refused with "Team mode is off." | every other request that exists only for Team mode: 233–241 (account and sessions), 247 `TeamDisable`, 249–259 (administration, backups, audit), 265 `FolderGrants`, 267 `ConnectionsList`, 269 `PersonalConnection`, 271 `Preferences`, 273 `TeamContent`, 275 `Directory` |
| As before Team mode existed | every other request, including the ones a permission guards in Team mode (206, 215, 223) — except on a connection that still carries a Team sign-in session (the moment between the turn-off and the engine closing it): that request gets the session-ended text and the connection closes with `1008 team mode turned off` (review R06, 2026-12-03) |

A new Team request is refused in these states unless its row is left unmarked on purpose
(`TeamOffStateAccessTests` lists the served ones and fails otherwise). The handlers do not lean on the guard:
each checks for itself that the caller is signed in to a Team mode that is on (and holds the permission), so
`Backup` and `AuditSearch` answer nobody else even when called directly.

Named-pipe (SSMS) requests never pass through any of this (FR-053).

## 1. Order of checks for one bridge request (Team mode on)

1. **Transport gate** ([ipc-team.md](./ipc-team.md) §2.2): before authentication, only 200 and 231.
2. **Access guard** (`RpcRouter.AccessGuard`, before `DialectGuard`):
   1. The connection has a principal, and its sign-in session is still valid. Otherwise the error is "Your session
      has ended. Sign in again." and the socket closes with 1008. The text that tells a browser why its session ended
      says "Ask an administrator." instead when the account was disabled or deleted (UI review 2026-12-03, TM12).
   2. If a password change is due, only 235, 237 and 233 are allowed.
   3. The message type's rule (§3) is checked against the principal's effective permissions. A type with no rule
      is refused.
3. **Session ownership** (§5): requests that name an engine session must name one of the principal's sessions.
4. **Handler rules** where the rule depends on the data:
   - the library and folder access (data-model §1.8);
   - history ownership (§6);
   - the connection grant and allowed databases (§7);
   - statement classes ([statement-classes.md](./statement-classes.md)).

**What a refusal looks like.**

- A typed request gets the router's error envelope with a person-readable text: "You don't have permission to
  {action}. Ask an administrator." A raw handler gets its usual failure shape with the same text.
- Refusals change nothing.
- They are logged at Information level. The audit log records refused statements, administration attempts
  (`*.refused` outcomes) and failed sign-ins.

## 2. Permissions and built-in roles

Permission ids and the three built-in roles are in [data-model.md](../data-model.md) §1.4. Effective permissions are
the union over a user's roles, read from an in-memory snapshot rebuilt on any change (FR-021).

### 2a. Delegation: nobody hands out more than they hold (live QA cycle 2, C1–C3)

`TeamDelegation` (Core) holds the rules; the engine enforces them in `UserAdmin`, `RoleAdmin` and `SessionEnd`
(`DelegationGuard`), and the Users and Roles pages ask the same questions to offer only what would be accepted
(`AdminReach`). A refusal is audited with the outcome `refused`.

- **Giving a role** (create, update): the actor must hold every permission of each role added. The text names the role and
  the missing permissions: "You can't give the role Analyst: it has permissions you don't have (Run read statements, Use AI
  assistance)." So a user-management delegate who creates Analyst accounts holds Manage users plus the Analyst's permissions.
- **Acting on an account** (update, reset password, require a change, sign out everywhere, disable, enable, unlock, delete):
  the actor must hold every permission the account holds ("… has permissions you don't have, so you can't change this
  account."). Enable and Unlock were once exempt as "giving back access the account already had"; the PR #262 code review
  showed a helpdesk delegate could then re-enable an administrator the owner had disabled, or unlock the owner after a
  brute-force lockout, so they are checked like the rest and the Users page offers them only on accounts within reach.
- **The owner's account**: only the owner acts on it ("Only the owner can change the owner's account."). The support tool on
  the server stays the way back.
- **One's own account**: no change of one's own roles, no disable, delete or reset of oneself here (Settings › Account changes
  one's own password). A rename is allowed.
- **Roles** (create, update, copy, delete): the actor must hold every permission the role has before and after ("You can only
  give a role permissions you have yourself. You don't have: …"; "This role has permissions you don't have, so you can't change
  or delete it."). An unknown permission id is still the store's to answer.

## 3. TeamAccessMap: the rule for every message type

**The rules:**

- **P**: public (pre-auth).
- **S**: signed in.
- **S+**: signed in, plus the handler rules of §1.4.
- A permission id: that permission.
- **✗**: refused over the bridge in Team mode. These touch the server's files or process, use the server's own AI
  configuration, or have no meaning in Team mode.

| # | Message | Rule | Note |
| --- | --- | --- | --- |
| 1 | ConnectionChanged | S+ | §7 decides the target; a refused target leaves the session disconnected |
| 2 | DocumentChanged | S+ | own session |
| 3 · 4 · 5 | Completion · SignatureHelp · QuickInfo | S+ | own session |
| 6 | SchemaRefreshRequest | S+ | own session |
| 7 | Ping | S | |
| 8 | Shutdown | ✗ | |
| 10–13 | FormatDocument · FormatSelection · FormatPreview · FormatAction | S | |
| 14 · 28 · 34 | ProfileList · RequestStyleEditorSchema · ProfileGet | S | per-user + team + built-in styles (R18) |
| 15 · 16 · 17 · 32 · 35 · 37 | ProfileSave · Delete · Import (content) · Duplicate · Rename · Reset | S | own styles only; team and built-in styles are read-only |
| 18 · 19 | BulkFormat · BulkFormatCancel | ✗ | walks server folders |
| 20 · 21 | SnippetExpand · SnippetList | S | own + team + built-in |
| 22 · 23 · 24 | SnippetSave · Delete · Import (content) | S | own snippets only |
| 25 · 33 | RequestAnalyze · ListAnalysisRules | S | |
| 26 | AnalysisSettingsChanged | ✗ | reloads the server's config; the web does not send it |
| 27 | WildcardExpansion | S+ | own session |
| 29 | ProfileExportSqlPrompt | ✗ | writes to a server path |
| 30 · 31 | RefactorPreview · RefactorApply | S+ | own session; returns text only (FR-023 is enforced at Execute) |
| 36 | SessionSuppression | ✗ | process-wide store; the web keeps its suppressions in the browser |
| 40 · 41 · 42 | HistoryRecord · HistorySearch · HistoryAction | S+ | §6 |
| 55 | SafetyCheck | S | |
| 60 · 61 · 62 | GetObjectDefinition · FindReferences · ObjectSearch | S+ | own session |
| 64 · 65 | DocumentOutline · StatementBoundary | S | |
| 66 · 67 | CrudGeneration · ScriptAs | S+ | own session; text only |
| 68 | GridExport | ✗ | `OutputPath` on the server; the web downloads in the browser |
| 70–76 | engine-side AI (TextToSql, Explain, Fix, Optimize, IndexAnalysis, Chat, GhostText) | ✗ | the web calls providers from the browser (amendment A1) |
| 77 · 78 | AiProviderTest · AiStreamCancel | ✗ | engine-side AI configuration |
| 80 | SchemaStatusRequest | S+ | own session |
| 90 | FindInvalidObjects | S+ | own session; reads only; on a shared connection the database it names must be one the connection allows, and the grant must still be there (the check of ChangeDatabase) |
| 91 · 92 | FindUnusedVariables · EncryptedObjectDecryption | ✗ | stubs |
| 93 | TestSqlConnection | S+ | §7 (shared: grant; personal: `connections.personal`) |
| 94 | ListDatabases | S+ | §7; filtered to the allowed databases |
| 200 | Handshake | P | |
| 202 · 204 · 208 · 210 | SchemaIdentify · SchemaChecksum · SchemaPhaseA · SchemaPhaseB | S+ | own session |
| 206 | EngineLogTail | `team.manage` | the log names every user's activity |
| 212 | ExecuteQuery | S+ | own session; statement classes |
| 214 | ExecuteCancel | S+ | own session |
| 215 | ApplyChanges | `grid.edit` + S+ | own session, and `run.data` effective on it; on a shared connection the database the grid names (`BaseCatalog`) must be an allowed one (§7) |
| 217 | ChangeDatabase | S+ | own session; allowed databases |
| 219 | ExecuteParse | S+ | own session; runs nothing (a script that sets `PARSEONLY` is not sent: `ParseScriptGuard`) |
| 221 | CredentialRequest | S+ | the user's own remembered PostgreSQL passwords (Team vault) |
| 223 | RedactRequest | `ai.use` | amendment A1 |
| 225 | SessionDisconnect | S+ | own session |
| 227 · 229 | PairingList · PairingRevoke | ✗ | no pairings exist in Team mode |
| 231 | SignIn | P | |
| 233 · 235 · 237 | SignOut · AccountGet · PasswordChange | S (allowed while a change is due) | |
| 239 · 241 | SessionList · SessionEnd | S (another user's: `users.manage`) | |
| 243 | TeamStatus | S | |
| 245 | TeamEnable | — | not reachable while on |
| 247 | TeamDisable | `team.manage` + on the server | |
| 249 | UserAdmin | `users.manage` | |
| 251 | RoleAdmin | `roles.manage` (`list`: §4.3 of ipc-team) | |
| 253 | SharedConnectionAdmin | `connections.manage` | |
| 255 | TeamPolicy | `team.manage` (`get`: any administrator permission) | |
| 257 | Backup | `team.manage` | |
| 259 | AuditSearch | `activity.review` | |
| 261 | Library | S+ | `ForUserId`: `activity.review` (read-only) |
| 263 · 265 | LibraryAction · FolderGrants | S+ | creating a shared root: `folders.share` |
| 267 · 269 | ConnectionsList · PersonalConnection | S / `connections.personal` | |
| 271 · 273 | Preferences · TeamContent | S / `team.publish` (`list`: S) | |
| 275 | Directory | `folders.share`, any administrator permission, or ownership of a live shared root | `IncludeDeleted` needs `activity.review` (checked in the handler); the root-owner exception is checked by AccessGuard |

**Ratchet test (Engine.Tests):** every message type registered by `EngineHandlerRegistry.RegisterAll` has a row in
`TeamAccessMap`, and every ✗ row is refused end to end over a Team-mode bridge.

## 4. Library and folder access

Library and folder access follows the table in data-model §1.8.

- **Private queries of another user**: a user without `activity.review` gets `notFound`. One with it gets
  read-only access, and every opening is audited (`review.query`).
- **Changing another user's private query**: refused for everyone.
- **Creating a shared root**: needs `folders.share`.
- **Grants on a shared folder**: changed by its owner and by administrators (any administration permission).
- **Removing a shared folder for good** (`purge` of a recycled root or subfolder): its root's owner and administrators.
  A user with only an `edit` grant is refused with a reason; they delete it into Recently deleted and restore it
  (review R14, 2026-12-03).

**As built (US6, 2026-11-27).** The owner explicitly chose the spec's broader administrator rule: every permission
in `TeamPermissions.Administration` grants full shared-folder management. A private-library review remains read-only.
Search includes the caller's private library and all shared folders they can read; a `ForUserId` review is confined
to that user's private library. Missing shared grants give no tree/search hit and `notFound` on an individual read.
Viewers get a reason on writes and may duplicate a readable shared query into My queries. Shared recycle entries
are listed and restored only for writers, before the 30-day expiry (even if the daily purge has not run yet).
Owners may still use Directory to edit their existing grants after losing `folders.share`; it grants no right to
create another shared root.

## 5. Engine-session ownership (R10)

- **Stamp.** `SessionState.OwnerUserId` is set when a Team principal first creates a session (`ConnectionChanged`,
  `DocumentChanged`).
- **What a foreign session id gets.** For every request that names an engine session, a session owned by someone
  else is treated as **absent**:
  - `GetSession` returns null;
  - updates are ignored and logged;
  - Execute answers `NoConnection`;
  - schema requests answer empty.

  The message implements Core `ISessionScoped`, or the raw handler calls `SessionAccess.Allows`. A foreign session
  is never named or confirmed.
- **Copying a password** (`CopyPasswordFromSessionId`, keys in `ConnectionInfo`, `TestSqlConnectionRequest` and
  `ListDatabasesRequest`) also needs the same owner, besides the existing same-page rule. A session on a shared
  connection is never a source (`SessionPasswordCopy.MayCopyFrom`): its password is the one the engine stored, and
  another session would run on it without the grant's level, the allowed databases and the revocation of §7. A new
  tab opened from such a tab sends the shared connection's id and is resolved again.
- **Ratchet test:** every request DTO in `AkmlSql.Core.Ipc.Messages` with a `SessionId` property implements
  `ISessionScoped`.
- **Cross-user matrix test (SC-003):** user B sends every S+ message type with user A's session id and is refused
  or gets nothing each time. The test is data-driven: it iterates the S+ rows of `TeamAccessMap`, so a session-scoped
  handler added later is covered without editing the test.

## 6. History (R16)

| Action | Rule |
| --- | --- |
| Record | stamped with the principal; a browser-supplied user is ignored (none exists on the wire) |
| Search | `user_id = principal`; `ForUserId` needs `activity.review` (read-only, audited `review.history`) |
| GetFullSql · GetVersions · GetDiff | own entries; other users' with `activity.review` |
| ToggleFavorite · Rename · Delete · RemoveOlderThan · CountOlder · session rename and close | own entries only, every id checked; one foreign id refuses the whole action |
| CountDeletion | own entries only. When none of the ids is the caller's the answer is 0 runs and 0 versions, whether the entry was deleted or is another user's; own and other ids together are refused. A reviewer is told "Another user's history is read-only." |

An entry that does not exist and one that is another user's get the same answer, to the byte, from every action of a caller without `activity.review`
(`TeamHistoryTests.An_entry_that_is_gone_and_another_persons_get_the_same_answer`; UI test 2026-12-29, HS-3).

## 7. Connections (R13, R14)

**Shared connection** (`SharedConnectionId`):

1. The user must hold a grant on it, directly or through a role.
2. The requested database must be in `allowed_databases`, unless that list is empty.
3. The engine builds the connection string. With `engineWindows` it opens as the engine's own account, never as
   the browser's Windows user.
4. The session's statement classes are the user's permitted classes ∩ the grant level's classes.

**Personal connection** (`PersonalConnectionId`, or a plain connection string):

1. It needs `connections.personal`.
2. **Ambient identity** (Integrated Security, Entra integrated, default or managed identity) is allowed only when
   the browser is on the server and its Windows user was resolved (`BridgeCaller.Current`). It then signs in as that
   user. Otherwise it is refused with: "Windows authentication from another computer is available only through a
   connection your administrator shares." This applies to a SQL Server on the engine's own machine too.
   - **"On the server"** means a loopback peer or one of the server's own addresses. In LAN mode a browser on the
     server often connects through the server's LAN address.
   - **In Team mode** the browser's Windows user is resolved for both kinds of peer, through the same TCP-table
     lookup. Classic mode keeps the loopback-only rule (research R14).
3. The classic `BridgeSqlTargetGuard` rules still apply (TCP only for remote servers).
4. The session's statement classes are the user's permitted classes.
5. **As built after the UI test of 2026-12-29 (CN-3, CN-12).** The row version a tab names must be the stored one; that is
   unchanged. The browser gives its open tabs the new version when the connection is saved, or after a refusal, only while the
   connection still names the same kind, server, sign-in and security options. The test before a connect names the tab New query
   was opened from (`CopyPasswordFromSessionId`) as the connect does.

**Revoking a grant or deleting a connection**:

1. The engine sessions using it disconnect (`SessionManager.Disconnect` plus `SessionConnections.CloseAsync`).
2. `AccountNotice{connectionRevoked}` is pushed (FR-030).
3. **As built after the UI test of 2026-12-29 (AD-17).** A query that runs at that moment ends with
   `ExecuteQueryResult.StoppedReason` (key 16): the text of the notice. The same goes for a connection an administrator changed
   and for a PostgreSQL session opened again because its rights changed.

**Read-only PostgreSQL sessions** open with `default_transaction_read_only=on` (R12).

**As built (US5, 2026-11-26).**

- **One gate.** `Team/Connections/TeamConnections.Decide` decides `ConnectionChanged`, `TestSqlConnection`, `ListDatabases`
  and `ChangeDatabase` for a signed-in user; the classic guards and password helpers serve everyone else unchanged.
- **Strings the engine builds.** A shared connection, and a personal one named by id, are built from the stored definition;
  the browser's string gives only the database and, for a personal connection, a typed password. So a remembered password
  only ever goes to its own server. A server on the engine's own computer is not certificate-validated, as for every web
  connection.
- **The engine's account.** An `engineWindows` string carries the application name
  `AKML SQL (shared connection, engine account)` and is registered by its server; `SqlOpen` opens it without
  impersonation. A browser string with that name is refused by `BridgeSqlTargetGuard`.
- **"Resolved".** The browser's Windows user counts as resolved when `BridgeCaller` holds its token or the browser runs as
  the engine's own user (a hand-started engine cannot read another session's token). A signed-in user's own Windows
  connection opened from anywhere else is refused by `SqlOpen` too, never opened as the engine's account.
- **No machine store for Team users.** Their passwords are never filled from, or remembered in, the engine's own
  credential store; `CredentialRequest` answers from their personal connections.
- **Revocation** (`TeamConnections.Recheck`) also runs when a user's roles change or a role's grants are recomputed, and a
  changed level is taken at once (a PostgreSQL session switches its read-only option on its next run).

## 8. On the server (R23)

- **How it is decided.** `IsOnServer` is fixed when the connection opens: is the TCP peer address loopback or one of
  this computer's unicast addresses? It comes from an `ILocalAddresses` source that tests replace.
- **Where it is required**:
  - `TeamEnable` (both transitions);
  - `TeamDisable`;
  - a personal Windows-authentication connection (together with a resolved `BridgeCaller`).
