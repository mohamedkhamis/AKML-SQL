# Implementation Plan: Team Mode — Users, Roles and Saved Queries for the Web Edition

**Branch**: `048-web-user-management` | **Date**: 2026-11-25 | **Spec**: [spec.md](./spec.md)
**Input**: Feature specification from `/specs/048-web-user-management/spec.md` (clarified 2026-11-25: 12 answers before
the spec, 5 in `/speckit.clarify`)

## Summary

Add **Team mode** to the web-mode engine (the `AkmlSqlWebEngine` service): AKML accounts, roles, shared connections,
a saved-queries library, per-user history, settings, styles and snippets, an audit log and encrypted backups. Team
mode is off by default; single-user installs behave as before, and gain only the library.

Research ([research.md](./research.md) R1–R26) builds it on seams the engine already has:

| Need | Approach (research) |
| --- | --- |
| Who is asking | A Team principal on the per-connection holder `BridgeConnection` already shares between the transport and its handlers. Three Team states: `never` / `on` / `off` (R4). |
| Signing in | The handshake carries a session token. A Team-mode engine answers `sign_in_required` and admits only `SignIn` (231) until then, in the existing pre-handshake gate. PBKDF2-SHA256 at 600k; lockout plus per-address throttling. Sessions are stored rows with an in-memory cache and a sweeper. (R5–R8) |
| Enforcing permissions on the server | A new `RpcRouter.AccessGuard` hook beside `DialectGuard`. A fail-closed `TeamAccessMap` covers every message type, with a ratchet test. Engine sessions are owned per user (`ISessionScoped`). Handlers that touch the server's own files are closed to the bridge in Team mode. (R9, R10) |
| Statement permissions | `StatementGuard` classifies each statement before the run: ScriptDom for T-SQL, the libpg_query tree for PostgreSQL. A refusal reuses `ExecuteOutcome.RefuseScript` (nothing runs; one line per refused statement). PostgreSQL read-only sessions also get `default_transaction_read_only`. (R11, R12) |
| Shared connections | Stored definitions with AES-GCM secrets under a DPAPI (LocalMachine) team master key. The browser sends only an id; the engine builds the connection string. Grants are made with levels. Windows-authentication rules per FR-032. (R13, R14) |
| Saved queries | SQLite tables with FTS5, versions (100), optimistic conflicts, a 30-day recycle and shared folders with grants (R15). |
| History, audit | The Team store's own `history.db` (schema v5, `user_id`, stamped by the engine). `audit.db` written by the engine before each run. (R16) |
| Following the user | The settings export envelope (5 sections) is synced per user. Per-user `ProfileManager` / `SnippetRequestHandler` instances over per-user folders. Team publishing. A one-time import of pre-Team browser data. (R18) |
| Browser separation | One IndexedDB database per Team user, with the global database for pre-sign-in state. Signing in or out reloads the app. A `TeamGate` shows only the sign-in page until a session exists. (R19, R20) |
| Backups, recovery | A chunked AES-256-GCM archive of the Team store, made daily and on demand, keeping 14. Engine CLI verbs `team on/off/reset-password/unlock/restore/status` serve as the support tool. (R21–R23) |

**MVP**: Foundation + User Stories 1–3 (all P1). Then P2 (roles and statement permissions, shared connections), then
P3 (shared folders, audit, follow-the-user), with backups and polish.

**Spec amendments made at plan time** (recorded in spec.md):

- **A1 (FR-026)**: AI provider calls go from the browser straight to the provider, with the user's key (spec 028),
  so the server cannot refuse them. FR-026 now covers every permission whose action passes through the AKML server.
  AI is enforced in the browser (FR-025), and the server refuses its own AI services (redaction, engine-side AI) to
  users without `ai.use`.
- **A2 (Edge Cases, Assumptions)**: the grace period for running statements when Team mode is turned on or off is
  30 seconds. The turn-on and turn-off confirmations say so (analysis finding I2).

## Technical Context

**Language/Version**:

- C# (LangVersion latest) on .NET 10 for the engine, the web edition (Blazor WebAssembly), `AkmlSql.PostgreSql` and
  every test project.
- netstandard2.0 + net10.0 for `AkmlSql.Core` (the new DTOs and permission ids).
- JavaScript ES modules for the web helpers (`akml-indexeddb.js`).
- No shell (net472) code changes.

**Primary Dependencies**:

- Existing only: `Microsoft.Data.Sqlite` `10.*` (+ FTS5), `System.Security.Cryptography` (PBKDF2, AES-GCM,
  `RandomNumberGenerator`), `System.Security.Cryptography.ProtectedData` `10.*` (DPAPI), `System.IO.Compression`,
  ScriptDom `TSql170Parser`, `pgsqlparser` 2.1 (libpg_query), Npgsql 10, Microsoft.Data.SqlClient `7.*`, MessagePack
  3.1.9, Serilog, xunit 2.x, bUnit, Playwright `1.*`, Deque.AxeCore.Playwright (spec 047).
- **New data, not a package**: the SecLists 10k common-password list (MIT), embedded gzip, about 30 KB (R6).

**Storage**:

- **New Team store**, `%ProgramData%\AKML SQL Web\team\` (derived from `--config`):
  - `team.db` (accounts, roles, sessions, policy, connections and grants, library, preferences);
  - `audit.db`;
  - `history.db` (HistoryDatabase schema v5);
  - `keys\` (DPAPI-protected master and backup keys);
  - `users\{id}\styles|snippets`, `shared\styles|snippets`, `backups\`.
- **Classic history databases** migrate to schema v5: an added nullable column, behaviour unchanged.
- **Browser**: IndexedDB version 5 → 6 (new global store `teamAuth`), and one `AkmlSqlWeb.u.{h}` database per Team
  user.
- **Page manifest** `{app}\Web\akml-engine.json` (IIS and "Don't host"): gains `teamMode`, which the engine keeps
  up to date and setup preserves (ipc-team.md §2.4).
- **Unchanged**: `config.json`, `tokens.json` (emptied when Team mode turns on).

**Testing**:

- Engine.Tests: Team store, sessions, guard and ratchets, statement-class corpus, library, history v5, audit,
  backups, connections, transport gate; the opt-in `TeamLoad` category.
- PostgreSql.Tests (`Category=StatementClasses`); Core.Tests (DTO round trips, the `ISessionScoped` ratchet).
- Web.Tests: bUnit and node, including `akml-indexeddb.userdb`.
- Web.E2E.Tests: Playwright, serial, Debug builds, `SandboxEngine.StartTeamAsync` plus `TeamTestClient`; axe gate
  extended.
- E2E.Tests: the published engine's `team status` verb.

**Target Platform**: Windows x64, with the engine as the `AkmlSqlWebEngine` service (Service or IIS hosting,
localhost or LAN over HTTPS). Chromium, Edge and Firefox for the web edition.

**Project Type**: out-of-process engine + Blazor WASM web app (with the existing installer and docs site). The SSMS
extension is untouched.

**Performance Goals**:

- SC-007: library search ≤ 1 s over 5,000 queries (FTS5).
- SC-008: with 50 signed-in users running queries, sign-in and opening a saved query p95 ≤ 2 s. PBKDF2 is about
  0.2 s, bounded by a `ProcessorCount` semaphore.
- SC-005: revoke, disable and sign-out-everywhere take effect in ≤ 5 s (an immediate socket close plus
  `SessionConnection.CloseAsync`).
- SC-011: settings on a second browser ≤ 5 s after sign-in.
- The guard is an in-memory lookup per request. Audit adds one about-1 ms insert before each run.

**Constraints**:

- IPC is append-only: new types 231–277; new keys on Handshake (7; 10–12), ConnectionInfo (8–9), TestSqlConnection
  (request 4–5, response 5), ListDatabases (4) and HistorySearch (16); one new handshake status.
- No secret ever reaches a browser, a log, an export or the audit log (FR-010, FR-028, SC-006).
- Named-pipe behaviour is unchanged (FR-053). With Team mode never on, every existing test passes unchanged (SC-010).
- Theme changes go only through `docs/theme-tokens.json` (Principle II). The parity and completion ratchets do not
  move.

**Scale/Scope**:

- Up to 200 accounts and 50 concurrent sessions per server (spec Assumptions).
- About 75 new source files (engine about 45, web about 30) and about 35 changed.
- About 45 new test classes, 2 corpus folders, 1 new public docs topic and 9 updated doc files.

## Constitution Check

*GATE: passed before Phase 0; re-checked after Phase 1 (end of file).*

| Principle | Status | Evidence |
| --- | --- | --- |
| I. Process isolation & host safety | PASS | Every Team capability is in the out-of-process engine or a shared library: the store, sign-in, the guard, classification, backups. The PostgreSQL classifier is in `AkmlSql.PostgreSql`; permission ids and DTOs are in `AkmlSql.Core`. The web edition holds UI and client state only. The SSMS shell is not touched; named-pipe requests never see a Team principal. |
| II. Build integrity | PASS | No new package, no toolchain change, no project added. Shell projects are untouched, so the MSBuild rule holds unchanged. Any new colour need goes through `docs/theme-tokens.json` and the generator (`-CheckOnly` stays green). |
| III. Tests & corpora non-regressible | PASS | Every story lands with tests (quickstart §3). There are new ratchets: `TeamAccessMap` covers every registered type; every session DTO is `ISessionScoped`; the statement-class corpus is at 100%; the axe gate gets new routes. Existing parity and completion corpora are untouched. All existing E2E classes must pass with Team mode never on (SC-010). |
| IV. Git consent | PASS | The plan makes no git mutation. The branch was created by `/speckit.specify` at the owner's command. Implementation delivers uncommitted changes. |
| V. Simplicity & convention fidelity | PASS (justified additions in Complexity Tracking) | Reuse first: `DialectGuard`'s hook shape (AccessGuard), the `BridgeConnection` holder and closer (principal, revoke), `BearerTokenStore`'s hash-only tokens and `PairingTokenVault`'s browser wrap (sessions), `PairingService`'s attempt windows (throttle), `ExecuteOutcome.RefuseScript` (refusals), `HistoryDatabase`'s SQLite pattern (stores), `SecureDirectory` (ACL), the `ProfileManager` / `SnippetRequestHandler` folder constructors and team-folder support (per-user content), `SettingsPortabilityService`'s envelope (sync), the `HistoryAction` request style (admin IPC), `IDialogService`, `SettingRow` and `TabStrip` (UI). |

**Additional constraints**:

- **Path checks**: the backup folder and the support tool's `--file` / `--config` are absolute, pass the
  `Path.GetFullPath` canonical check, and are test-written where they are written to.
- **Size limits** are kept: saved queries respect the 10 MB editor limit in characters and UTF-8 bytes; snippet
  JSON stays at 1 MB; IPC requests stay under 16 MB through 12 MB import batches and 4 MB download chunks.
- **Atomic writes**: SQLite transactions for the store; the backup is written to a temporary name and renamed.
- **Network exposure** (constitution 1.1.1; amended 2026-11-25 for this feature's analysis findings C1 and M3):
  - Everything rides the sanctioned WebSocket bridge: TLS whenever it is reachable from another computer, and an
    authenticated handshake before any handler. Team mode adds sign-in on loopback too.
  - This feature adds no listener and no HTTP route.
  - The page manifest `akml-engine.json` that the engine now keeps up to date is a file in the public web bundle,
    not a new surface.
- **Secrets**: wrapped at rest (DPAPI master key + AES-GCM), never logged. A test scans every artefact after a full
  run (SC-006).
- **Documentation currency**: the new public topic `doc/topics/team-mode.md`; updates to `doc/ipc-api.md`,
  `architecture.md`, `configuration.md`, `deployment.md`, `m3-security.md` (threat model), `topics/sql-history.md`,
  `topics/connecting.md`, `topics/browser-setup.md`, `progress.md` and `CLAUDE.md` in the same change.

## Project Structure

### Documentation (this feature)

```text
specs/048-web-user-management/
├── plan.md                       # this file
├── spec.md                       # clarified 2026-11-25; plan-time amendment A1 (FR-026)
├── research.md                   # Phase 0 — R1–R26
├── data-model.md                 # Phase 1 — team.db, audit.db, history v5, keys, in-memory state, browser storage
├── quickstart.md                 # Phase 1 — build, sandbox, tests per story, validation scenarios V1–V26
├── contracts/
│   ├── ipc-team.md               # capabilities, handshake and gate, messages 231–277, changed keys, close codes, audit catalogue
│   ├── authorization.md          # check order, TeamAccessMap (every message type), session ownership, history, connections
│   ├── statement-classes.md      # T-SQL and PostgreSQL class tables, refusal texts, allowed databases, corpus format
│   ├── storage-and-backup.md     # Team store layout, activation, secrets, backup format and schedule, support tool, restore
│   └── web-ui.md                 # gate, sign-in, account, navigation, Saved queries, editor, Administration, storage, sync
├── checklists/requirements.md
└── tasks.md                      # /speckit.tasks output (not created here)
```

### Source Code (repository root)

```text
src/AkmlSql.Core/
├── Ipc/RpcMessage.cs                                  # 231–277
├── Ipc/Messages/
│   ├── TeamAccountMessages.cs                         # NEW SignIn, SignOut, AccountGet, PasswordChange, SessionList/End, AccountDto, SessionDto, AccountNotice
│   ├── TeamAdminMessages.cs                           # NEW TeamStatus/Enable/Disable, UserAdmin, RoleAdmin, SharedConnectionAdmin, TeamPolicy, Backup, AuditSearch, Directory
│   ├── LibraryMessages.cs                             # NEW Library, LibraryAction, FolderGrants
│   ├── TeamConnectionMessages.cs                      # NEW ConnectionsList, PersonalConnection
│   ├── PreferencesMessages.cs                         # NEW Preferences, TeamContent
│   ├── ISessionScoped.cs                              # NEW marker; implemented by every DTO with a SessionId
│   ├── HandshakeRequest.cs · HandshakeResponse.cs     # keys 7 / 10–12, SignInRequired
│   ├── ConnectionInfo.cs · TestSqlConnectionMessages.cs · ListDatabasesMessages.cs · HistorySearchRequest.cs
└── Team/TeamPermissions.cs                            # NEW permission ids + labels, built-in roles, grant levels → classes (shared with the web)

src/AkmlSql.Engine/
├── Program.cs                                         # `team <verb>` support tool
├── EngineHost.cs · EngineComposition.cs · EngineHandlerRegistry.cs · Capabilities.cs · RpcRouter.cs · RpcContext.cs
├── Team/                                              # NEW
│   ├── TeamServices.cs · TeamStore.cs · TeamStoreLocator.cs · TeamModeService.cs · TeamActivation.cs · TeamUserDeletion.cs
│   ├── Accounts/  PasswordHasher.cs · PasswordPolicy.cs · CommonPasswords.cs (+ common-passwords.txt.gz) · AccountStore.cs · RoleStore.cs · SignInService.cs · SignInThrottle.cs
│   ├── Sessions/  TeamSessions.cs · TeamPrincipal.cs · TeamNotifier.cs
│   ├── Access/    AccessGuard.cs · TeamAccessMap.cs · SessionAccess.cs · LocalAddresses.cs · TeamPermissionCache.cs
│   ├── Secrets/   TeamSecretVault.cs
│   ├── Connections/ SharedConnectionStore.cs · PersonalConnectionStore.cs · SharedConnectionResolver.cs
│   ├── Statements/  StatementGuard.cs · TsqlStatementClassifier.cs
│   ├── Library/   LibraryStore.cs
│   ├── Audit/     IAuditLog.cs · AuditLog.cs · AuditSanitizer.cs
│   ├── Content/   PreferenceStore.cs · UserContent.cs · TeamContentService.cs
│   ├── Backup/    BackupKeyStore.cs · BackupArchive.cs · BackupService.cs · RestoreOperation.cs
│   └── Support/   TeamSupportCommand.cs
├── Handlers/Team/                                     # NEW, grouped by area as ControlHandlers.cs is:
│                  AccountHandlers.cs · TeamModeHandlers.cs · UserAdminHandler.cs · RoleAdminHandler.cs · TeamPolicyHandler.cs · DirectoryHandler.cs
│                  LibraryHandlers.cs · SharedConnectionAdminHandler.cs · ConnectionHandlers.cs · AuditSearchHandler.cs · BackupHandler.cs · ContentHandlers.cs
├── Handlers/Handshake/HandshakeHandler.cs             # Team path; owner principal while Team mode is off
├── Handlers/Formatting/* · Handlers/Snippets/*        # take a per-principal provider (US8)
├── Transports/WebSocketTransport.cs                   # holder-flag gate; SignIn inline; IsOnServer; notifier
├── Pairing/  BridgeConnection.cs · BridgeSqlTargetGuard.cs · BridgeSqlPassword.cs · SessionPasswordCopy.cs · PairingPinFile.cs · LoopbackCaller.cs
├── Server/SessionManager.cs                           # OwnerUserId, SharedConnectionId, GrantLevel, ownership checks
├── Execution/ ExecuteQueryHandler.cs · ApplyChangesHandler.cs · ExecuteCancelHandler.cs · SessionConnection.cs · SqlOpen.cs
├── Handlers/Control/ ConnectionChangedHandler.cs · TestSqlConnectionHandler.cs · ListDatabasesHandler.cs · ChangeDatabaseHandler.cs
├── PostgreSql/ PgConnectionFactory.cs · CredentialHandler.cs
└── History/  HistoryDatabase.cs (v5, public path ctor) · HistoryRequestHandler.cs (principal, ownership, review)

src/AkmlSql.PostgreSql/Language/PgStatementClassifier.cs   # NEW

src/AkmlSql.Web/
├── Services/  ITeamAccount.cs · ITeamAdminClient.cs · ILibraryService.cs · ITeamConnections.cs · IPreferencesSync.cs · IBrowserUserData.cs · ILegacyImport.cs   # NEW
├── Services/  IEngineBridge.cs · IEngineAutoConnect.cs · PageEngine.cs · JsIndexedDbAdapter.cs · ISqlConnectionService.cs · ISavedSqlConnectionStore.cs · IHistoryService.cs · QueryTabs.cs · EditorDocumentFlow.cs · WorkspaceKeyMap.cs · IProfileStore.cs · ISnippetStore.cs · IExecutionSettingsStore.cs · IAnalysisSettingsStore.cs · IAiGhostTextService.cs · IAiClientFactory.cs · Settings/SettingsCatalog.cs · Settings/SettingsPortabilityService.cs · Program.cs
├── Pages/     SignIn.razor · ChangePassword.razor · SavedQueries.razor   # NEW
├── Pages/Admin/ AdminHome · AdminUsers · AdminRoles · AdminConnections · AdminFolders · AdminActivity · AdminBackups · AdminSecurity · AdminTeamMode (.razor)   # NEW
├── Pages/     Editor.razor · History.razor · Snippets.razor · Styles.razor · Settings.razor
├── Shared/    TeamGate.razor · AccountMenu.razor · FirstSignInNotice.razor · LegacyImportDialog.razor · TextCompareView.razor · Settings/{AccountSection,TeamModeSection}.razor   # NEW
├── Shared/Library/ LibraryTree · LibrarySaveDialog · LibraryVersionsDialog · LibraryConflictDialog · FolderGrantsEditor (.razor)   # NEW
├── Shared/Admin/   AdminPage · AdminNav · UserEditorDialog · RoleEditor · ConnectionEditor · ConnectionGrantsEditor · AuditTable (.razor)   # NEW
├── Shared/    MainLayout.razor · NavMenu.razor · StatusBar.razor · ConnectionManagerModal.razor · DatabaseSelectorComponent.razor · ResultSetGrid.razor · ResultsPaneComponent.razor · AiPanel.razor · AiChatPanel.razor · Settings/ConnectionsSection.razor · Settings/AiAssistanceSection.razor
└── wwwroot/js/ akml-indexeddb.js (version 6, global/user routing, delete) · akml-download.js (downloadBytes) · akml-page-engine.js (manifest read without cache)

src/AkmlSql.Engine/AkmlSql.Engine.csproj · THIRD-PARTY-NOTICES.txt     # embedded common-password list and its notice
src/AkmlSql.Installer/web-installer.iss · web-engine-manifest.ps1     # summary lines; the manifest keeps teamMode

tests/
├── AkmlSql.Engine.Tests/Team/{Accounts,Sessions,Handlers,Support,Library,Statements,Connections,Audit,Content,Backup}/** · Team/*.cs
│   · History/{HistorySchemaV5Tests,TeamHistoryTests}.cs · Transports/TeamGateTests.cs · Pairing/BridgeConnectionPrincipalTests.cs
│   · PostgreSql/PgReadOnlySessionTests.cs · InProcess/AllMessageTypesInProcessTests.cs (ExpectedUnwired)
├── AkmlSql.PostgreSql.Tests/Language/PgStatementClassCorpusTests.cs
├── AkmlSql.Core.Tests/Ipc/{TeamMessagesRoundTripTests,SessionScopedRatchetTests}.cs · Team/TeamPermissionsTests.cs
├── AkmlSql.Web.Tests/{Team,Library,History,Bridge}/** · js/akml-indexeddb.userdb.test.mjs
├── AkmlSql.Web.E2E.Tests/Team{Mode,Library,History,Permissions,Connections,Folders,Audit,Sync,Backup}Tests.cs · SingleUserLibraryTests.cs · Harness/{SandboxEngine.cs, TeamTestClient.cs} · AxeAccessibilityTests.cs
├── AkmlSql.E2E.Tests/Engine/PublishedEngineTeamVerbTests.cs
└── fixtures/statement-classes/{tsql,postgresql}/*.sql + *.expected.json

doc/  topics/team-mode.md (NEW) · topics/{sql-history,connecting,browser-setup,troubleshooting}.md · ipc-api.md · architecture.md · configuration.md · deployment.md · m3-security.md · progress.md ;  CLAUDE.md
```

**Structure Decision**: no new project. The engine gains one feature folder, `Team/`, plus a `Handlers/Team/` folder,
matching its per-area layout (`Pairing/`, `Execution/`, `History/`). The PostgreSQL classifier sits beside the other
`Language/` services of `AkmlSql.PostgreSql`, which is engine-only. Shared ids and DTOs are in `AkmlSql.Core`.
Web pages follow `Pages/` and `Shared/`, with `Admin/` and `Library/` subfolders.

## Phase outline for `/speckit.tasks`

1. **Foundation**, which blocks every story:
   - Core DTOs and permission ids;
   - the Team store, locator and secrets vault;
   - the principal on `BridgeConnection`;
   - the transport gate, Team handshake and sign-in skeleton;
   - `AccessGuard` + `TeamAccessMap` + both ratchets;
   - session ownership;
   - per-user browser storage and the `TeamGate` skeleton.
2. **US1 (P1)**: accounts, policy, lockout, sessions, enable and disable, support verbs, Users and Account pages,
   change password.
3. **US2 (P1)**: library store and IPC, the Saved queries page, editor save, linking and conflicts, import, and the
   owner library with Team mode off.
4. **US3 (P1)**: history v5, the Team history database and activation copy, stamping and ownership, review, notices.
5. **US4 (P2)**: roles UI, classifiers and corpus, `StatementGuard`, grid and AI gating, permission notices.
6. **US5 (P2)**: shared and personal connections, grants, the connect dialog, Windows-authentication rules,
   PostgreSQL read-only, revoke.
7. **US6 (P3)**: shared folders, grants, directory, owner transfer.
8. **US7 (P3)**: audit log, review events, Activity page, export.
9. **US8 (P3)**: preferences sync, per-user styles and snippets, team publishing, legacy import.
10. **Backups**: archive, schedule, download, restore verb.
11. **Polish**: docs, axe routes, load and scale tests, compatibility checks, `baseline.md` timings, the manual
    two-computer row.

## Risks

| Risk | Mitigation |
| --- | --- |
| The transport gate rework touches the spec 026 C1 security fix | Keep the PIN path's response check; add the holder flag only for Team; run the existing `WebSocketTransportLanTests`, `BridgeAccessTests` and `WebSocketTransportTests` unchanged, plus the new `TeamGateTests` |
| Ownership checks in `SessionManager` alter classic flows | They are active only when a Team principal is present; the full Engine suite and every E2E class run with Team mode never on (SC-010) |
| False refusals from the classifier annoy users | The corpus covers common statements; *administration* applies only to genuinely uninspectable text; a refusal is safe because nothing runs; administrators can grant `run.admin` |
| Library disk growth (no per-user quota in the spec) | The 10 MB per query and 100 versions caps; the backup size is shown on the Backups page; a quota is recorded as a follow-up |
| DPAPI LocalMachine lets any administrator process use the master key | This is the stated threat model (administrators own the server); the folder ACL excludes everyone else; documented in `m3-security.md` |
| Two IndexedDB databases and version-change races | The node test for routing and version change; the existing N26 reopen logic is reused per database |

## Complexity Tracking

| Addition | Why needed | Simpler alternative rejected because |
| --- | --- | --- |
| Two new SQLite files (`team.db`, `audit.db`) and the Team store folder | Relational, concurrent, searchable records with retention and versions (FR-007–FR-049); backup and restore as one folder (FR-006a–c) | `config.json` or JSON files have no transactions or search; the existing history database sits in the service account's AppData, which the support tool cannot address |
| A second router hook (`AccessGuard`) plus a complete access map | FR-026 needs one choke point that a modified client cannot skip; a ratchet proves completeness | Per-handler checks are easy to miss and impossible to prove complete |
| A custom chunked AES-GCM backup format | FR-006a–d: one encrypted file that carries the master key, restorable on new hardware; large history databases need flat memory | Zip encryption is weak or unsupported in `System.IO.Compression`; one-shot `AesGcm` would hold the whole archive in memory |
| Engine CLI verbs (`team …`) | FR-006: recovery without signing in | A PowerShell support script would reimplement hashing, the store and the backup format |
| An embedded common-password list (about 30 KB of data) | FR-009 | An online breached-password check needs outbound access and leaks hash prefixes |
| Per-user IndexedDB databases and a reload on account change | FR-018 and SC-003: total separation without touching each of about 20 store services or about 40 singletons | A key prefix per user in one database means every store changes and one miss leaks |
| 47 new IPC message numbers (231–277) | One action-style request per administration surface, as `HistoryAction` already does | A single generic "admin" message would make the access map coarser and the contracts harder to test |

## Constitution re-check after Phase 1

The design artefacts change no verdict above.

- **I**: everything is still in the engine and shared libraries.
- **II**: no packages; theme changes only through tokens.
- **III**: three new ratchets plus the corpus; no corpus lowered.
- **IV**: no git action.
- **V**: every addition in Complexity Tracking is required by a numbered FR, and the rejected simpler options are
  recorded.

**Gate: PASS.**
