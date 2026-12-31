---
description: "Task list for spec 048 — Team mode: users, roles and saved queries for the web edition"
---

# Tasks: Team Mode — Users, Roles and Saved Queries for the Web Edition

**Input**: design documents in `/specs/048-web-user-management/`:

- [plan.md](./plan.md);
- [spec.md](./spec.md) (clarified 2026-11-25; plan-time amendment A1);
- [research.md](./research.md) R1–R26;
- [data-model.md](./data-model.md);
- [contracts/](./contracts/) — `ipc-team.md`, `authorization.md`, `statement-classes.md`, `storage-and-backup.md`,
  `web-ui.md`;
- [quickstart.md](./quickstart.md) (validation scenarios V1–V26).

**Tests**: REQUIRED. Constitution Principle III says new behaviour lands with tests covering it. The spec's
measurable criteria also need permanent tests: SC-003 (isolation), SC-004 (classification corpus), SC-005 (revoke
time), SC-006 (no secrets), SC-009 (audit completeness) and SC-010 (no regression).

- **Order.** Every story lists its tests first. Write them, run them, see them fail for the stated reason, and log
  the failure in `baseline.md` (Fails-before log).
- **New types.** When a test needs a type that does not exist yet (a store, a handler, a component), first add it
  with a stub body (`throw new NotImplementedException()` or defaults), so the test fails on behaviour, not on
  compilation.
- **Isolation.** Engine tests use temporary Team stores (`Directory.CreateTempSubdirectory`) and `TestAppDataRoot`.
  They never touch `%ProgramData%` or the installed `AkmlSqlWebEngine` service.

**Organization**:

- Setup and Foundational come first.
- Then one phase per spec user story, in priority order: US1–US3 (P1), US4–US5 (P2), US6–US8 (P3).
- Then Backups (FR-006a–FR-006d), then Polish.

**Git**: never stage, commit or push (constitution IV, CLAUDE.md). Changes stay uncommitted until the owner asks.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: can run in parallel (a different file, and no dependency on an unfinished task).
- **[Story]**: US1…US8, as in spec.md. Setup, Foundational, Backups and Polish tasks have no story label.
- Paths are relative to the repository root `C:\Repos\AKML\AKML-SQL`.

## Rules that apply to every task

- **Shell projects** build only with full MSBuild. This feature changes no shell code.
- **Before any `tests/AkmlSql.Web.E2E.Tests` run**:
  1. Run `dotnet build src/AkmlSql.Web/AkmlSql.Web.csproj -c Debug` and
     `dotnet build src/AkmlSql.Engine/AkmlSql.Engine.csproj -c Debug`.
  2. Run the suite serially: `dotnet test tests/AkmlSql.Web.E2E.Tests -- xUnit.ParallelizeTestCollections=false`.
- **Stop a running `dotnet run` web dev server** before `dotnet test tests/AkmlSql.Web.Tests`, because it locks the
  bin folder.
- **Theme CSS** is generated from `docs/theme-tokens.json` and never hand-edited
  (`scripts/generate-theme-css.ps1 -CheckOnly` stays green).
- **Access rules for new message types.** Every new message type gets its row in `TeamAccessMap` in the same change
  as its handler. The Team ratchets (T029, T184) fail otherwise.
- **`ISessionScoped`.** Every request DTO with a `SessionId` property implements `ISessionScoped` (ratchet T015).
- **Logging.** No password, token, passphrase or connection string with a password is ever logged, audited, exported
  or returned to a browser (FR-010, FR-028).

---

## Phase 1: Setup

**Purpose**: the place results are recorded, the green reference point, and the one data file the feature ships.

- [X] T001 Create `specs/048-web-user-management/baseline.md` with these tables:
  - **Validation:** rows V1–V26, copied from quickstart.md §4, with the columns *Before*, *After (date, observed)*,
    *Result (Pass/Fail/Not Run + reason)* and *Evidence*.
  - **Ratchets:**
    - `TeamAccessMap` coverage;
    - `ISessionScoped` coverage;
    - the statement-class corpus % (T-SQL and PostgreSQL);
    - `FormatParityTests` count, `CorpusGateTests` score and the PostgreSQL corpus gates;
    - the axe routes.
  - **Timings:** SC-001, SC-002, SC-005, SC-007, SC-008 and SC-011, each with its target.
  - **Fails-before log:** the columns *Test*, *Story*, *Failure seen before the change*.
  - **Manual checks:** V24 (two computers) and SC-012 (hallway study).
- [X] T002 Build the branch as it is and record the result in `specs/048-web-user-management/baseline.md`.
  - Run `"$MSBUILD" AKML-SQL.slnx -t:Restore -v:quiet`, then
    `"$MSBUILD" AKML-SQL.slnx -t:Build -p:Configuration=Release -m -v:minimal`, then
    `powershell -ExecutionPolicy Bypass -File scripts/generate-theme-css.ps1 -CheckOnly`.
  - Then the two Debug builds listed under "Rules".
  - Record "green" or the exact errors.
- [X] T003 Run the regression suites and record, in `specs/048-web-user-management/baseline.md`, the pass and fail
  counts per suite.
  - **Suites:** `tests/AkmlSql.Core.Tests`, `tests/AkmlSql.Engine.Tests`, `tests/AkmlSql.PostgreSql.Tests`,
    `tests/AkmlSql.Web.Tests` (plus `node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"`), and
    `tests/AkmlSql.Web.E2E.Tests` (serial).
  - **Known pre-existing reds:**
    - `PerformanceBaselineTests` drift;
    - the load-sensitive `AiChatPanelCopyButtonTests` and `NotificationHostTests`;
    - `QuerySessionStoreTests.Concurrent_creation_with_same_key_returns_one_session`.

    Record them, so later runs can tell a regression from an existing red.
- [X] T004 [P] Add the common-password list (research R6) to `src/AkmlSql.Engine/Team/Accounts/common-passwords.txt.gz`.
  1. Download `https://raw.githubusercontent.com/danielmiessler/SecLists/master/Passwords/Common-Credentials/10k-most-common.txt`
     with `curl -L`. If the machine has no internet access, stop and ask the owner to place the file.
  2. Normalise: trim, lower-invariant, drop empty lines, keep distinct, one per line, UTF-8 without BOM.
  3. Gzip it to `src/AkmlSql.Engine/Team/Accounts/common-passwords.txt.gz`.
  4. In `src/AkmlSql.Engine/AkmlSql.Engine.csproj`, add
     `<EmbeddedResource Include="Team\Accounts\common-passwords.txt.gz" LogicalName="AkmlSql.Engine.Team.common-passwords.txt.gz" />`.
  5. Append to `THIRD-PARTY-NOTICES.txt` a "SecLists (10k-most-common.txt)" section with its MIT licence text and
     copyright line (Daniel Miessler and contributors).

**Checkpoint**: baseline recorded; the reference point for "fails before / passes after" exists.

---

## Phase 2: Foundational (blocking prerequisites)

**Purpose**: the contracts, the Team store, secrets, the principal on the connection, the transport gate, the
access guard, session ownership, browser storage partitioning and the bridge handshake plumbing. Every story builds
on them.

**⚠️ CRITICAL**: no story work starts before this phase is complete and green.

### Contracts (Core)

- [X] T005 Add the message-type constants 231–277 to `src/AkmlSql.Core/Ipc/RpcMessage.cs` (class `MessageTypes`).
  - **Placement:** after `PairingRevokeResponse = 230`, as a commented block headed "Spec 048 (team.v1,
    library.v1)", with one doc line per pair taken from contracts/ipc-team.md §4.
  - **Names:** follow the newest convention, `XxxRequest` / `XxxResponse`: `SignInRequest = 231`,
    `SignInResponse = 232`, `SignOutRequest = 233` … `DirectoryRequest = 275`, `DirectoryResponse = 276`, and
    `AccountNotice = 277` (engine → web, request id 0).
- [X] T006 [P] Create `src/AkmlSql.Core/Team/TeamPermissions.cs` (netstandard2.0-safe):
  - `TeamPermissions`: the 15 permission ids of data-model §1.4 as constants, plus `All`, `Administration`, `Work`,
    `IsAdministration(id)` and `Label(id)` (the wording of data-model §1.4 and statement-classes.md §4).
  - `BuiltInRoles`: `Administrator = "administrator"`, `Developer = "developer"`, `Analyst = "analyst"` and
    `PermissionsOf(roleId)`.
  - `StatementClasses`: `Read = "read"`, `Data = "data"`, `Schema = "schema"`, `Procedures = "procedures"`,
    `Admin = "admin"` and `PermissionFor(cls)`.
  - `GrantLevels`: `Read = "read"`, `ReadWrite = "readWrite"`, `Full = "full"`, `ClassesOf(level)` (statement-classes
    §1), `Label(level)` and `MostGenerous(IEnumerable<string>)`.
- [X] T007 [P] Create `src/AkmlSql.Core/Ipc/Messages/TeamAccountMessages.cs`.
  - **Types** (`[MessagePackObject]`, keys exactly as contracts/ipc-team.md §3, §4.1 and §4.7): the request and
    response DTOs for SignIn, SignOut, AccountGet, PasswordChange, SessionList and SessionEnd, plus `AccountDto`,
    `SessionDto` and `AccountNoticeMessage`.
  - **Constants:** `SignInStatus { Ok, Failed, Throttled }` and `AccountNoticeKinds`.
- [X] T008 [P] Create `src/AkmlSql.Core/Ipc/Messages/TeamAdminMessages.cs` with the DTOs of ipc-team.md §4.2–§4.3:
  - TeamStatus, TeamEnable, TeamDisable;
  - UserAdmin (`UserDto`, `UserEditDto`);
  - RoleAdmin (`RoleDto`);
  - SharedConnectionAdmin (`SharedConnectionDto`, `ConnectionGrantDto`, `ConnectionTestDto`);
  - TeamPolicy (`TeamPolicyDto`);
  - Backup (`BackupStatusDto`, `BackupFileDto`);
  - AuditSearch (`AuditEntryDto`);
  - Directory (`DirectoryUserDto`);
  - string constants classes for the `Action` values of each request.
- [X] T009 [P] Create `src/AkmlSql.Core/Ipc/Messages/LibraryMessages.cs` with the DTOs of ipc-team.md §4.4: Library,
  LibraryAction, FolderGrants, `FolderDto`, `QueryHeaderDto`, `QueryDto`, `VersionDto`, `ImportFileDto`,
  `FolderGrantDto`, plus the action and status constants.
- [X] T010 [P] Create `src/AkmlSql.Core/Ipc/Messages/TeamConnectionMessages.cs` and
  `src/AkmlSql.Core/Ipc/Messages/PreferencesMessages.cs`:
  - `TeamConnectionMessages.cs`: ConnectionsList, PersonalConnection, `SharedConnectionSummaryDto`,
    `PersonalConnectionDto` (§4.5);
  - `PreferencesMessages.cs`: Preferences and TeamContent (§4.6).
- [X] T011 Append the new keys to the existing DTOs (ipc-team.md §2.1 and §4.5). Keep every existing key as it is.
  - `src/AkmlSql.Core/Ipc/Messages/HandshakeRequest.cs`: key 7 `SessionToken`.
  - `src/AkmlSql.Core/Ipc/Messages/HandshakeResponse.cs`: keys 10 `TeamMode`, 11 `Account` (`AccountDto?`),
    12 `CanManageTeamHere`, and `HandshakeStatus.SignInRequired = "sign_in_required"`.
  - `src/AkmlSql.Core/Ipc/Messages/ConnectionInfo.cs`: keys 8 `SharedConnectionId`, 9 `PersonalConnectionId`.
  - `src/AkmlSql.Core/Ipc/Messages/TestSqlConnectionMessages.cs`: request keys 4–5, response key 5 `LoginCanWrite`.
  - `src/AkmlSql.Core/Ipc/Messages/ListDatabasesMessages.cs`: request key 4 `SharedConnectionId`.
  - `src/AkmlSql.Core/Ipc/Messages/HistorySearchRequest.cs`: key 16 `ForUserId`.
- [X] T012 Create `src/AkmlSql.Core/Ipc/Messages/ISessionScoped.cs` (`public interface ISessionScoped { string SessionId { get; } }`).
  Implement it on every request DTO under `src/AkmlSql.Core/Ipc/Messages/` that has a public `SessionId` property;
  find them with `grep -rn "public string SessionId" src/AkmlSql.Core/Ipc/Messages`. Implementing it changes no
  MessagePack key.
- [X] T013 Keep the desktop-composition matrix green in
  `tests/AkmlSql.Engine.Tests/InProcess/AllMessageTypesInProcessTests.cs`. Without this, the new constants break CI
  until each story registers its handler, and the Team handlers are registered only in web-mode compositions.
  - Put `AccountNotice` in `EngineToShellExplicit`, because it is an engine → web notification.
  - Add every new request constant to `ExpectedUnwired`:
    - the Team types: "Spec 048 — web-mode engine only (team.v1); registered when the composition has web-mode
      TeamServices; covered by the Team suites";
    - `LibraryRequest` and `LibraryActionRequest`: "Spec 048 — registered by US2 (library.v1)". US2 removes these
      two lines.

### Tests for the contracts ⚠️ (write first)

- [X] T014 [P] Create `tests/AkmlSql.Core.Tests/Ipc/TeamMessagesRoundTripTests.cs`:
  - every new DTO round-trips through MessagePack with all fields set;
  - payloads serialised from private copies of the *old* shapes of `HandshakeRequest`, `HandshakeResponse`,
    `ConnectionInfo`, `TestSqlConnectionRequest/Response`, `ListDatabasesRequest` and `HistorySearchRequest` (without
    the new keys) deserialise with the new fields at their defaults;
  - a new-shape payload deserialises into the old copy, so an older peer ignores the new keys.
- [X] T015 [P] Create `tests/AkmlSql.Core.Tests/Ipc/SessionScopedRatchetTests.cs`. It reflects over every type in
  namespace `AkmlSql.Core.Ipc.Messages` with a public string `SessionId` property and asserts it implements
  `ISessionScoped` (authorization.md §5 ratchet).
- [X] T016 [P] Create `tests/AkmlSql.Core.Tests/Team/TeamPermissionsTests.cs`:
  - the 15 ids are unique and split 6 administration / 9 work;
  - the built-in sets match data-model §1.4;
  - `ClassesOf` matches statement-classes.md §1;
  - `MostGenerous` orders `full > readWrite > read`;
  - the labels equal the texts of statement-classes.md §4.

### Team store, secrets and audit seam (Engine)

- [X] T017 Create `tests/AkmlSql.Engine.Tests/Team/TeamStoreTests.cs` (write first). It covers:
  - **Locator rules:** a `--config` path gives `<config dir>\team`; null gives `Constants.AppDataPath\team` under
    `TestAppDataRoot`.
  - **Laziness:** nothing is created by reading the state of a store that does not exist (state `never`).
  - **Creation:** the first write creates `team.db` with every table of data-model §1, the FTS5 table and its
    triggers, WAL and `foreign_keys=ON`.
  - **Seeds:** `team_state = never`; the policy defaults of data-model §1.2; the three built-in roles with their
    permissions; the `owner` user with no password.
  - **Idempotence:** re-opening changes nothing.
  - **Corruption:** a corrupt file is renamed and recreated, as `HistoryDatabase` does.
- [X] T018 [P] Create `tests/AkmlSql.Engine.Tests/Team/TeamSecretVaultTests.cs` (write first):
  - the master key is created once and reused across vault instances;
  - protect and unprotect round-trip;
  - an AAD mismatch, a flipped byte and a truncated blob all fail;
  - an injected `IKeyProtector` test double is used for the key file;
  - with the DPAPI protector the key file never contains the raw 32 bytes.
- [X] T019 Implement `src/AkmlSql.Engine/Team/TeamStoreLocator.cs`. `TeamStoreLocation Resolve(string? configPath)`
  returns `Root`, `ConfigPath` and `IsServiceDefault` (the config resolves canonically to
  `%ProgramData%\AKML SQL Web\config.json`).
  - The root inherits its parent's ACL.
  - When the parent is that default folder and missing, the parent is first created with
    `Pairing.SecureDirectory.EnsureSecured` (research R2, storage-and-backup.md §1).
- [X] T020 Implement `src/AkmlSql.Engine/Team/TeamStore.cs` (schema v1, data-model §1).
  - It follows `HistoryDatabase`: integrity check, pragmas, `metadata(schema_version)` upsert, corruption rename,
    one connection per operation, `OpenConnection()`.
  - Create every table now (the stories fill them):
    - `team_state`, `policy`, `users`, `roles`, `role_permissions`, `user_roles`, `sessions`;
    - `shared_connections`, `connection_grants`, `personal_connections`;
    - `folders`, `folder_grants`, `queries`, `query_versions`, `queries_fts` + triggers;
    - `preferences`, `backup_status`.
  - The file is created on the first write only. Run T017.
- [X] T021 [P] Implement `src/AkmlSql.Engine/Team/Secrets/TeamSecretVault.cs` per storage-and-backup.md §2:
  - `IKeyProtector`, and `DpapiMachineKeyProtector` (DPAPI `LocalMachine`, entropy `"AKML SQL Team master key v1"`);
  - `byte[] Protect(byte[] plain, string aad)` / `byte[] Unprotect(byte[] blob, string aad)` with AES-256-GCM and the
    layout `nonce(12) ‖ ciphertext ‖ tag(16)`;
  - `ExportMasterKey()` / `ImportMasterKey()` for the backups phase.

  Run T018.
- [X] T022 [P] Create `src/AkmlSql.Engine/Team/Audit/IAuditLog.cs` with:
  - `IAuditLog { long Write(AuditEvent e); void Complete(long id, string outcome, long? rows, long? durationMs, string? details); }`;
  - `AuditEvent`, a record with the fields of data-model §2;
  - `NullAuditLog`, which returns 0 and does nothing.

  Stories write their events through `IAuditLog` from the start; US7 supplies the real log.

### Principal, mode and composition (Engine)

- [X] T023 Implement `src/AkmlSql.Engine/Team/TeamModeService.cs` and `src/AkmlSql.Engine/Team/TeamServices.cs` (skeletons).
  - **`TeamModeService`** reads `team_state` (`TeamState { Never, On, Off }`, `IsOn`). It polls `store_epoch` every 5 s
    and raises `Reloaded` when it changes. The transitions come in US1.
  - **`TeamServices`** is the composition holder: `Location`, `WebMode`, `Store`, `Secrets`, `Mode`, `Audit`
    (`NullAuditLog`), and `Create(TeamStoreLocation, bool webMode, Pairing.BearerTokenStore? pairingTokens)`.
  - In `src/AkmlSql.Engine/RpcContext.cs`, add an optional `public Team.TeamServices? Team { get; init; }`.
  - In `src/AkmlSql.Engine/EngineComposition.cs`, accept `TeamServices? team = null` and assign it.
  - In `src/AkmlSql.Engine/EngineHost.cs`:
    - `RunWebAsync` creates `TeamServices` with `webMode: true` from `--config`;
    - `RunAsync` creates it with `webMode: false` (library only, created lazily).
- [X] T024 Create `tests/AkmlSql.Engine.Tests/Pairing/BridgeConnectionPrincipalTests.cs` (write first):
  - a principal set inside a child async context (as a handler runs) is visible to the next request on the same
    connection;
  - `IsAuthenticated` and `IsOnServer` are per connection;
  - `CloseConnectionsForSignInSessions` closes only the matching connections, with the given reason;
  - `CloseAll(reason, exceptCurrent: true)` spares the caller;
  - `NotifyUser` invokes only that user's notifiers;
  - scopes restore the previous value.
- [X] T025 Extend `src/AkmlSql.Engine/Pairing/BridgeConnection.cs` and create `src/AkmlSql.Engine/Team/Sessions/TeamPrincipal.cs`.
  - `TeamPrincipal(string UserId, string SessionId)`, a record, with static `Current` and `Owner` (user id `owner`,
    no sign-in session; data-model §1.1).
  - Holder fields `Principal`, `IsAuthenticated`, `IsOnServer` and `Notifier`, with setters that follow the existing
    holder pattern (Volatile).
  - `CloseConnectionsForSignInSessions(IReadOnlyCollection<string>, string reason)`,
    `CloseAll(string reason, bool exceptCurrent)` and `NotifyUser(string userId, RpcMessage message)`.
  - The closer delegate takes the reason text. The spec 047 path keeps sending "pairing revoked".

  Run T024 and the existing `tests/AkmlSql.Engine.Tests/Pairing/BridgeConnectionTests.cs`.
- [X] T026 [P] Implement `src/AkmlSql.Engine/Team/Access/LocalAddresses.cs` and test it in
  `tests/AkmlSql.Engine.Tests/Team/LocalAddressesTests.cs` (research R23).
  - `ILocalAddresses.IsLocal(IPAddress)` is true for loopback and every unicast address of this computer's
    interfaces, and false otherwise.
  - When the environment variable `AKML_TEST_PEERS_ARE_REMOTE=1` is set at start-up, it is always false. This seam
    only ever restricts.

### Transport gate and access guard (Engine)

- [X] T027 Create `tests/AkmlSql.Engine.Tests/Transports/TeamGateTests.cs` (write first), with the real-listener
  pattern of `WebSocketTransportTests`. With `RequireSignIn = () => true`:
  - a pre-auth `Ping` gets "Authentication required" and is never routed;
  - `HandshakeRequest` and `SignInRequest` are routed inline;
  - after a handler marks the holder authenticated, the next request is routed and answered off the read loop;
  - `IsOnServer` comes from the remote address through `ILocalAddresses`;
  - a holder notifier writes a request-id-0 frame under the send lock.

  With `RequireSignIn = () => false`, the loopback and LAN (PIN) behaviour is byte-for-byte unchanged. A non-loopback
  binding without a certificate still refuses to start when `RequireSignIn` is set (FR-017; the spec 021 TLS guard).
- [X] T028 Change `src/AkmlSql.Engine/Transports/WebSocketTransport.cs` and
  `src/AkmlSql.Engine/Transports/WebSocketTransportOptions.cs` per contracts/ipc-team.md §2.2.
  - **Options:** `Func<bool>? RequireSignIn` and `ILocalAddresses? LocalAddresses`.
  - **At accept:** set the holder's `IsOnServer`.
  - **Initial state:** the connection starts unauthenticated when the classic rule says so **or**
    `RequireSignIn()` is true.
  - **Before authentication:** admit `HandshakeRequest` and `SignInRequest`, both answered inline.
  - **After each inline answer:** open the gate when the holder's `IsAuthenticated` is set. Keep
    `TryReadHandshakeOk` for the PIN path.
  - **Notifier:** register a holder notifier that sends under the send lock.
  - **Closer:** pass the reason through to `CloseOutputAsync(PolicyViolation, reason)`.

  Run T027, `WebSocketTransportTests`, `WebSocketTransportLanTests`, `WebSocketTransportConcurrencyTests` and
  `BridgeAccessTests`, all unchanged.
- [X] T029 Create `tests/AkmlSql.Engine.Tests/Team/TeamAccessMapRatchetTests.cs` and
  `tests/AkmlSql.Engine.Tests/Team/AccessGuardTests.cs` (write first).
  - **Ratchet:**
    - every type registered by `EngineComposition.Build(...)` has a `TeamAccessMap` row, in both the desktop and a
      web-mode composition over a temporary store;
    - every row's type is a request constant;
    - the ✗ rows equal the list of authorization.md §3 exactly.
  - **Guard**, with a fake permission source and principal:
    - Team mode not on → never refuses;
    - no bridge connection (named pipe) → never refuses;
    - Team mode on with no principal or an ended session → the authorization.md §1 text, and a close is requested;
    - must-change-password → only 233, 235 and 237 pass;
    - a missing permission → the refusal text;
    - ✗ → refused;
    - an unmapped type → refused.
- [X] T030 Implement `src/AkmlSql.Engine/Team/Access/TeamAccessMap.cs`, `src/AkmlSql.Engine/Team/Access/AccessGuard.cs`
  and `src/AkmlSql.Engine/Team/Access/TeamPermissionCache.cs`.
  - **The map** is every row of authorization.md §3 (`TeamAccessRule`: Public, SignedIn, SignedInScoped,
    Permission(id), NotOverBridge).
  - **The guard** is `Func<RpcMessage, RpcContext, RpcMessage?>`, built per §1 and returning
    `RpcResponseFactory.CreateErrorResponse(text, requestId)`.
  - **The permission cache** holds per-user effective permissions, read from `user_roles` and `role_permissions`
    (`Invalidate(userId)`, `InvalidateAll()`).
  - In `src/AkmlSql.Engine/RpcRouter.cs`, add `AccessGuard`, evaluated before `DialectGuard`.
  - In `src/AkmlSql.Engine/EngineComposition.cs`, wire the guard when `TeamServices` is present.

  Run T029.

### Engine-session ownership

- [X] T031 Create `tests/AkmlSql.Engine.Tests/Team/SessionOwnershipTests.cs` (write first), with ambient principals A
  and B over a Team-mode-on fake:
  - `ConnectionChanged` from A creates a session stamped with A's user and sign-in session.
  - For B:
    - `GetSession` returns null;
    - `UpdateSession`, `UpdateDocument`, `Disconnect` and `RemoveSession` are ignored and logged;
    - a typed `ISessionScoped` request naming A's session gets "The session is not available.";
    - the raw execute, parse, apply, cancel, crud, script-as, find-invalid, object-definition and find-references
      paths answer their empty or no-connection shapes;
    - `CopyPasswordFromSessionId` from A's session is refused.
  - A named-pipe request (no principal) is unaffected.
  - **Data-driven matrix:** for every S+ row of `TeamAccessMap` whose request DTO implements `ISessionScoped`, B sends
    a minimal request naming A's session and gets a refusal or nothing (authorization.md §5). The raw paths above are
    listed explicitly because they have no typed DTO check.
- [X] T032 Implement engine-session ownership in `src/AkmlSql.Engine/Server/SessionManager.cs`, `src/AkmlSql.Engine/Team/Access/SessionAccess.cs` and the paths below.
  - **`src/AkmlSql.Engine/Server/SessionManager.cs`:**
    - add `OwnerUserId`, `SignInSessionId`, `SharedConnectionId` and `GrantLevel` to `SessionState`;
    - take an owner provider (`Func<TeamPrincipal?>`);
    - stamp on creation and check in `GetSession` / `UpdateSession` / `UpdateDocument` / `Disconnect` /
      `RemoveSession`;
    - add `IEnumerable<SessionState> SessionsOf(string userId)` and `ClearAll()`.
  - **`src/AkmlSql.Engine/Team/Access/SessionAccess.cs`:** `Allows(SessionManager, string? sessionId)`.
  - **`src/AkmlSql.Engine/RpcRouter.cs`** (typed adapter): refuse an `ISessionScoped` request whose session is not
    allowed.
  - **Raw paths**, using the same helper:
    - `src/AkmlSql.Engine/Execution/ExecuteQueryHandler.cs`, `ApplyChangesHandler.cs`, `ExecuteCancelHandler.cs`;
    - the raw registrations in `src/AkmlSql.Engine/EngineHandlerRegistry.cs` for CrudGeneration, ScriptAs,
      FindInvalidObjects, GetObjectDefinition and FindReferences.
  - **`src/AkmlSql.Engine/Pairing/SessionPasswordCopy.cs`:** add the same-owner rule.
  - **`TeamServices.ClearEngineSessions()`:** clears `SessionManager`, `SessionConnectionRegistry` and
    `SchemaCacheManager`. US1 uses it on Team mode transitions.

  Run T031 and the full Engine suite.

### Browser storage and handshake plumbing (Web)

- [X] T033 Create `tests/AkmlSql.Web.Tests/js/akml-indexeddb.userdb.test.mjs` (write first), with the same IndexedDB
  stand-in `akml-indexeddb.versionchange.test.mjs` uses:
  - `DB_VERSION` is 6 and `teamAuth` is in `STORES`;
  - with no user database selected, every store is in `AkmlSqlWeb`;
  - after `selectUserDatabase('AkmlSqlWeb.u.0123456789abcdef')`, non-global stores read and write the user database,
    while `connections`, `pairingTokens`, `keyMaterial` and `teamAuth` stay global;
  - an invalid name throws;
  - `deleteUserDatabase` removes it;
  - a version change on one database reopens only that one;
  - a database created at version 5 with records in every store opens at version 6 with every record intact and
    `teamAuth` added (the upgrade half of SC-010).
- [X] T034 Change `src/AkmlSql.Web/wwwroot/js/akml-indexeddb.js` per contracts/web-ui.md §11:
  - `DB_VERSION = 6` and `'teamAuth'` added to `STORES`;
  - `GLOBAL_STORES`;
  - a per-database open-promise cache, reusing the N26 reopen logic per database;
  - `selectUserDatabase(name)` validated against `^AkmlSqlWeb\.u\.[0-9a-f]{16}$`;
  - `deleteUserDatabase(name)`;
  - routing of get/set/del/list/clear by store.

  Run T033 and all `node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"`.
- [X] T035 Extend `src/AkmlSql.Web/Services/IIndexedDbAdapter.cs`, `src/AkmlSql.Web/Services/JsIndexedDbAdapter.cs`
  (including `StoreNames.TeamAuth = "teamAuth"`) and `src/AkmlSql.Web/Services/InMemoryIndexedDbAdapter.cs` with:
  - `string? SelectedUserDatabase { get; }`;
  - `Task SelectUserDatabaseAsync(string name)`;
  - `Task DeleteUserDatabaseAsync(string name)`.

  The in-memory adapter mirrors the global and user routing, so bUnit tests see the same partitioning.
- [X] T036 Create `tests/AkmlSql.Web.Tests/Team/BrowserUserDataTests.cs` (write first):
  - with no `teamAuth` record for the active engine, no user database is selected;
  - with a record, the selected name is `AkmlSqlWeb.u.` plus the first 16 hex digits of
    SHA-256(engine record id + "/" + user id);
  - the token is wrapped and unwrapped through a fake `IWebCryptoWrapper`;
  - `RemoveThisBrowsersDataAsync` deletes the user database and clears the user fields of the record;
  - the `legacyImport` record can be read and written.
- [X] T037 Implement `src/AkmlSql.Web/Services/IBrowserUserData.cs`: `IBrowserUserData`, `BrowserUserData` and
  `TeamAuthRecord` (data-model §6).
  - `InitializeAsync()` reads the active engine record id from `IConnectionStore`, then its `teamAuth/engine:{id}`
    record, and selects the user database.
  - It also provides `GetSessionTokenAsync()`, `SaveSignInAsync(engineId, userId, username, token)`,
    `ClearSignInAsync()`, `RemoveThisBrowsersDataAsync()`, `RememberTeamModeAsync(engineId, bool)`, and the
    legacy-import choice.
  - Register it, and in `src/AkmlSql.Web/Program.cs` replace `await builder.Build().RunAsync();` with: build the host,
    `await host.Services.GetRequiredService<IBrowserUserData>().InitializeAsync()`, then `await host.RunAsync()`.

  Run T036.
- [X] T038 Create `tests/AkmlSql.Web.Tests/Bridge/TeamHandshakeBridgeTests.cs` (write first), with the existing
  bridge fakes:
  - `ConnectAsync` sends `SessionToken` (key 7);
  - `sign_in_required` gives `BridgeState.SignInRequired`, with the socket kept and no reconnect loop or backoff;
    (review R43, 2026-12-03: that is the open socket. When it is lost in that state the bridge dials again on its usual
    backoff and ends in `SignInRequired` again; the test that pinned "no retry" was replaced.)
  - `TeamMode`, `Account` and `CanManageTeamHere` from the handshake are exposed;
  - a frame of type 277 raises `NotificationReceived`;
  - `EngineAutoConnect` reports `SignInRequired` as its own non-failure state, with no "Failed" pill.
- [X] T039 Change `src/AkmlSql.Web/Services/IEngineBridge.cs` (EngineBridge) and
  `src/AkmlSql.Web/Services/IEngineAutoConnect.cs`.
  - **Bridge:**
    - `BridgeState.SignInRequired`;
    - an optional `sessionToken` parameter on `ConnectAsync`;
    - `HandshakeResponse? LastHandshake` plus the Team values derived from it;
    - `event Action<RpcMessage>? NotificationReceived` for request-id-0 frames other than the existing stream chunks.
  - **Auto-connect:** gets the token from `IBrowserUserData` for the engine record, and remembers Team mode from the
    handshake (`RememberTeamModeAsync`).
  - **`src/AkmlSql.Web/Shared/StatusBar.razor`:** words the state "Sign in required".

  Run T038 and the existing `tests/AkmlSql.Web.Tests/Bridge` tests.

**Checkpoint**: contracts compile; the store, vault, guard, gate, ownership, browser partitioning and handshake
plumbing pass their tests. The full regression set of T003 is still green, because Team mode is never on.

---

## Phase 3: User Story 1 — The owner turns on Team mode, creates users, and they sign in (Priority: P1) 🎯 MVP

**Goal**: AKML accounts, sign-in replacing the PIN, sessions, lockout, the password policy, turning Team mode on and
off, the support tool, the Users / Security / Team mode administration pages and the Account settings (FR-001–FR-018,
FR-006e).

**Independent Test**: from a Team-mode-off sandbox, turn it on from a browser on the server and create a user. Then
sign in as that user from a simulated remote browser, change the password, disable the user, and check what each step
allows (quickstart V1–V11).

### Tests for User Story 1 ⚠️ (write first, see them fail)

- [X] T040 [P] [US1] Create `tests/AkmlSql.Engine.Tests/Team/Accounts/PasswordHasherTests.cs` and
  `tests/AkmlSql.Engine.Tests/Team/Accounts/PasswordPolicyTests.cs`.
  - **Hasher:** the format is `pbkdf2-sha256$600000$<salt>$<hash>`; verify succeeds and fails as expected; a hash with
    fewer iterations reports `NeedsRehash`; the dummy verification takes the same path.
  - **Policy:**
    - the default minimum is 12 and the configured minimum cannot go below 8;
    - at most 128 characters;
    - "contains the username" is case-insensitive;
    - entries of the embedded list (for example `unbelievable`, and `password` with a minimum of 8) are refused;
    - the problem texts equal T052's.
- [X] T041 [P] [US1] Create `tests/AkmlSql.Engine.Tests/Team/Accounts/AccountStoreTests.cs` and
  `tests/AkmlSql.Engine.Tests/Team/Accounts/SignInServiceTests.cs`. They use a fake clock and a capturing
  `IAuditLog`.
  - **Usernames:** 3–64 characters from `[A-Za-z0-9._@-]`, unique case-insensitively among non-deleted users; a
    tombstone frees its name.
  - **Temporary passwords:** create with one → must change.
  - **Lockout:** the threshold locks (`locked_until`); a success resets the count; expiry unlocks.
  - **Generic failure:** the text is identical for an unknown user, a wrong password, a locked account and a disabled
    account. The audit log gets the real reason.
  - **Timing:** an unknown username still runs one PBKDF2 (hasher call count).
  - **Throttle:** 10 failures from one address within 5 minutes give `throttled` for 5 minutes.
  - **First sign-in:** `IsFirstSignIn` is true only on the first success.
- [X] T042 [P] [US1] Create `tests/AkmlSql.Engine.Tests/Team/Sessions/TeamSessionsTests.cs`, with a fake clock, a fake
  closer and a fake connection registry. It covers:
  - **Tokens:** a session stores only the SHA-256 of its token; validate by token.
  - **Expiry:** idle and absolute expiry from the policy; activity is bumped in memory and flushed every 60 s.
  - **Restarts:** a new `TeamSessions` over the same store keeps sessions valid (FR-016).
  - **Ending:** `End(ids, reason)` closes the bridge connections and closes the engine sessions bound to those
    sign-in sessions within the call (SC-005).
  - **Running queries:** a query running on a bound engine session prevents idle expiry.
  - **Policy changes:** a shorter timeout ends sessions at the next sweep.
  - **Password change:** it ends the user's other sessions and keeps the current one.
- [X] T043 [P] [US1] Create `tests/AkmlSql.Engine.Tests/Team/TeamModeServiceTests.cs`.
  - **`never → on`:**
    - it requires `IsOnServer`, an owner password that meets the policy, and a passphrase of 12 or more characters
      (stored by `BackupKeyStore`);
    - it revokes every `BearerTokenStore` token;
    - `pairing-pin.txt` then holds the Team text;
    - `ClearEngineSessions` runs: an idle engine session is cleared at once; a statement running at that moment
      finishes if it ends within 30 s and is cancelled at 30 s otherwise (fake clock and connection; amendment A2);
    - every other connection closes with "team mode turned on";
    - the caller gets an owner session;
    - the activation steps run once, and a re-run is a no-op.
  - **`on → off`:** needs `team.manage` and `IsOnServer`; sessions end; connections close with "team mode turned
    off"; on LAN a new PIN is minted and published.
  - **`off → on`:** needs the owner password.
  - **Refusals:** a remote caller, already on, and a weak password.
  - **Page manifest:** with a temporary install folder holding `Web\akml-engine.json`, every transition rewrites its
    `teamMode` and keeps the other fields; no file is created when none exists (ipc-team.md §2.4).
  - **Reply timing:** the TeamEnable and TeamDisable replies return before the 30-second grace ends; the clearing
    finishes in the background.
  - **Support-tool changes**, with `team_state` and `store_epoch` changed underneath the running engine as the tool
    does:
    - the next poll runs the transition's side effects;
    - sessions ended in the store are refused, and their connections close within one poll (≤ 5 s);
    - the engine writes no extra audit entry;
    - a start-up in state `on` publishes the Team text in `pairing-pin.txt`, never a PIN.
- [X] T044 [P] [US1] Create `tests/AkmlSql.Engine.Tests/Team/Handlers/AccountHandlersTests.cs`,
  `tests/AkmlSql.Engine.Tests/Team/Handlers/UserAdminHandlerTests.cs` and
  `tests/AkmlSql.Engine.Tests/Team/Handlers/TeamPolicyHandlerTests.cs`.
  - **Account handlers:**
    - SignIn `ok` sets the holder principal and `IsAuthenticated`;
    - SignOut, with and without `Everywhere`;
    - AccountGet while a change is due;
    - PasswordChange: its problems; it ends the other sessions;
    - SessionList: own sessions, or another user's with `users.manage`;
    - SessionEnd.
  - **UserAdmin**, every action:
    - the last-administrator refusals (FR-015);
    - a row-version conflict returns the current record;
    - `resetPassword` requires a change and ends sessions;
    - `signOutEverywhere` and `disable` end sessions and cancel a running query within the call;
    - `delete` leaves a tombstone and runs the deletion steps.
  - **RoleAdmin `list`**, and **Directory**: active users only, no email; `IncludeDeleted` adds tombstones marked
    `IsDeleted`, and only for `activity.review`.
  - **Handshake principal:** in states `never` and `off` an accepted handshake binds `TeamPrincipal.Owner` to the
    holder; in `on`, only a valid token or a sign-in binds a principal (data-model §1.1).
  - **TeamPolicy:** get, set, the ranges of data-model §1.2, and conflicts.
- [X] T045 [P] [US1] Create `tests/AkmlSql.Engine.Tests/Team/TeamHandshakeEndToEndTests.cs`. It uses a real
  `WebSocketTransport`, the router and `TeamServices` over a temporary store with Team mode on.
  - A handshake without a token gets `sign_in_required` (`TeamMode = "on"`, `CanManageTeamHere = true` on loopback).
  - SignIn gives `ok` and a token; a reconnect with that token gives `Ok` and the account.
  - Every ✗ row of authorization.md §3 is refused over the bridge.
  - Disabling the user closes its socket with 1008 "session ended: disabled" within 5 s.
  - The must-change-password restriction holds end to end.
- [X] T046 [P] [US1] Create `tests/AkmlSql.Engine.Tests/Team/Support/TeamSupportCommandTests.cs`, with an injected
  store opener and a fake `IServiceControl`.
  - **`on`** reads the password and the passphrase from standard input.
  - **`status`** prints state, owner, users, administrators and store path.
  - **`reset-password`** prints a 16-character temporary password once, requires a change and ends sessions.
  - **`unlock`** and **`off`** work.
  - **Exit codes:** 2, 3 and 4 as in storage-and-backup.md §4; access denied gives 5 with the elevation text.
  - **Service control:** `restore` stops and starts the service, only when `IsServiceDefault`. `on`, `off`,
    `reset-password` and `unlock` never restart it.
  - **Audit:** `support.{verb}` is written, plus `team.enabled` / `team.disabled` (by `support`) for `on` / `off`.
- [X] T047 [P] [US1] Create `tests/AkmlSql.Web.Tests/Team/TeamGateTests.cs`, `tests/AkmlSql.Web.Tests/Team/SignInPageTests.cs`,
  `tests/AkmlSql.Web.Tests/Team/ChangePasswordPageTests.cs` and `tests/AkmlSql.Web.Tests/Team/AccountUiTests.cs` (bUnit).
  - **Gate:** each row of web-ui.md §1, with its test ids; the workspace components are not rendered while signed
    out.
  - **Page manifest:** `teamMode: true` with an unreachable engine shows `signin-unreachable` even with no `teamAuth`
    record; `teamMode: false` or no manifest keeps today's behaviour. `tests/AkmlSql.Web.Tests/js/akml-page-engine.test.mjs`
    asserts that `readManifest` fetches with `cache: 'no-store'` and returns `teamMode`.
  - **Sign-in page:** submit; disabled while waiting; `signin-error` has `role="alert"`; the ended-session reason is
    shown.
  - **Change password:** the rules and problems.
  - **Account UI:**
    - the account menu items;
    - the Account section's sessions list and ending;
    - the Team mode section's form versus `team-enable-unavailable`;
    - the `admin` navigation place shown only with an administrator permission;
    - the Connections section hides paired browsers in Team mode.
- [X] T048 [P] [US1] Create `tests/AkmlSql.Web.Tests/Team/AdminUsersPageTests.cs`,
  `tests/AkmlSql.Web.Tests/Team/AdminSecurityPageTests.cs`, `tests/AkmlSql.Web.Tests/Team/AdminTeamModePageTests.cs`
  and `tests/AkmlSql.Web.Tests/Team/AdminPageGuardTests.cs`.
  - **Users:** the table and its actions; the temporary password shown once with Copy; the delete dialog's choices;
    the last-administrator refusal shown inline.
  - **Security:** the ranges.
  - **Team mode:** turning off needs the typed `TURN OFF` and is disabled when not on the server.
  - **Guard:** a non-administrator at any `/admin/*` address sees `admin-not-available`, and no IPC is sent.
- [X] T049 [US1] Extend `tests/AkmlSql.Web.E2E.Tests/Harness/SandboxEngine.cs` and create
  `tests/AkmlSql.Web.E2E.Tests/Harness/TeamTestClient.cs`.
  - **`SandboxEngine.StartTeamAsync(owner, password, passphrase, bool remote = false)`** writes the sandbox config as
    `StartAsync` does, then runs `AkmlSql.Engine.exe team on --owner <owner> --config <config>` with the password and
    passphrase on standard input, then starts the engine. `remote: true` sets `AKML_TEST_PEERS_ARE_REMOTE=1` in the
    engine's environment.
  - **`SandboxEngine.StartAsync`** gains the same `remote` option, for V1's remote view while Team mode was never on.
  - **`TeamTestClient`** is a MessagePack `RpcMessage` WebSocket client that runs the handshake and SignIn and wraps
    the admin calls (UserAdmin, RoleAdmin, SharedConnectionAdmin, TeamPolicy, Library, FolderGrants), so tests seed
    data without the UI.
- [X] T050 [US1] Create `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` covering quickstart V1–V11.
  - **V7:** instead of waiting for idle expiry (covered by T042), end the session with the administrator's "Sign out
    everywhere". Then check that the tabs and unsaved text come back after signing in again.
  - **V10:** uses the CLI against the sandbox config.

### Implementation for User Story 1

- [X] T051 [P] [US1] Implement `src/AkmlSql.Engine/Team/Accounts/PasswordHasher.cs` per research R6:
  - PBKDF2-HMAC-SHA256, 600,000 iterations, 16-byte salt, 32-byte hash;
  - the versioned format;
  - `FixedTimeEquals`;
  - `NeedsRehash`;
  - a static dummy hash;
  - a `SemaphoreSlim(Environment.ProcessorCount)` around the derivation.
- [X] T052 [P] [US1] Implement `src/AkmlSql.Engine/Team/Accounts/PasswordPolicy.cs` and
  `src/AkmlSql.Engine/Team/Accounts/CommonPasswords.cs`.
  - **Common passwords:** a lazy `HashSet<string>` (OrdinalIgnoreCase) from the embedded resource of T004.
  - **Problem texts**, exactly:
    - "Use at least {n} characters."
    - "Use at most 128 characters."
    - "Don't include your username."
    - "This password is too common. Choose another one."
    - "Choose a password different from the current one."

  Run T040.
- [X] T053 [US1] Implement `src/AkmlSql.Engine/Team/Accounts/AccountStore.cs` and
  `src/AkmlSql.Engine/Team/Accounts/RoleStore.cs`.
  - **AccountStore** (data-model §1.3): users, role assignments, tombstones, row versions, the last-administrator
    rule.
  - **RoleStore** (data-model §1.4): list and assignments only in this story. The built-in roles are immutable.

  Write audit events through `IAuditLog`: `user.*` and `password.*`.
- [X] T054 [US1] Implement `src/AkmlSql.Engine/Team/Accounts/SignInThrottle.cs` and
  `src/AkmlSql.Engine/Team/Accounts/SignInService.cs` per research R7.
  - Per-account lockout; a per-address window of 10 failures in 5 minutes; the generic failure text.
  - Audit `sign_in` with the reason, and `account.locked`.

  Run T041.
- [X] T055 [US1] Implement sessions: `src/AkmlSql.Engine/Team/Sessions/TeamSessions.cs` and
  `src/AkmlSql.Engine/Team/Sessions/TeamNotifier.cs`, plus `bool IsRunning` in
  `src/AkmlSql.Engine/Execution/SessionConnection.cs` (true between `RegisterQuery` and `CompleteQuery`).
  - **Creating:** `Create(user, sourceAddress, browserLabel)` returns `(SessionId, Token)`. Then `Validate(token)` and
    `Touch(sessionId)`.
  - **Ending:** `End(ids, reason)` does both of these:
    1. calls `BridgeConnection.CloseConnectionsForSignInSessions`;
    2. for each engine session whose `SignInSessionId` is in the set, calls
       `SessionConnectionRegistry.CloseAsync(id, 2 s)` and `SessionManager.Disconnect`.
  - **Background work:** a 15-second sweeper (skipping sessions with a running query) and a 60-second activity flush,
    also on dispose.
  - **Audit:** `session.ended`.
  - **`TeamNotifier`** pushes `AccountNotice` (277) to a user through `BridgeConnection.NotifyUser`.

  Run T042.
- [X] T056 [US1] Implement `src/AkmlSql.Engine/Team/Backup/BackupKeyStore.cs` per storage-and-backup.md §2:
  - `SetPassphrase` (at least 12 characters; PBKDF2 at 600k with a fresh salt; DPAPI `LocalMachine` with entropy
    `"AKML SQL Team backup key v1"`; `keys\backup.key` written atomically);
  - `HasPassphrase`;
  - `TryGetKey(out key, out salt, out iterations)`, used by the Backups phase.
- [X] T057 [US1] Implement the transitions in `src/AkmlSql.Engine/Team/TeamModeService.cs`, plus
  `src/AkmlSql.Engine/Team/TeamActivation.cs` and `src/AkmlSql.Engine/Team/TeamUserDeletion.cs` (research R23,
  data-model §1.1).
  - **`EnableAsync` and `DisableAsync`.**
  - **`ITeamActivationStep`:** idempotent steps, with this story's step "revoke every pairing token".
  - **`ITeamUserDeletionStep`:** this story covers sessions and role assignments.
  - **On every transition:** close every bridge connection except the caller's with `BridgeConnection.CloseAll` and
    the reasons of ipc-team.md §2.3, then run `ClearEngineSessions` with the 30-second grace of amendment A2:
    - idle engine sessions are cleared at once;
    - for a session whose `SessionConnection.IsRunning` (T055) is true, wait until it turns false or 30 s pass;
    - then call `SessionConnectionRegistry.CloseAsync(id, 2 s)`, which cancels whatever still runs.

    The transition commits and the request is answered at once. This clearing runs in the background and logs its
    outcome, so the TeamEnable or TeamDisable reply is never delayed by the grace.
  - **Changes made by the support tool:** handle `TeamModeService.Reloaded` (T023).
    - Reload `TeamSessions` and `TeamPermissionCache`, and close the connections of sessions the store now marks
      ended (for example after `reset-password`).
    - When `team_state` changed, run the same side effects as `EnableAsync` / `DisableAsync`: connections closed, the
      background grace clearing, the PIN file and the page manifest.
    - Write no audit entry here. The support tool already wrote `support.{verb}`, and `team.enabled` /
      `team.disabled` by `support`, so each event is recorded once (SC-009).
  - **Page manifest:** create `src/AkmlSql.Engine/Team/PageManifest.cs`. On every transition it rewrites `teamMode` in
    `<engine folder>\..\Web\akml-engine.json` when that file exists: atomic temp file + rename, other fields kept,
    never created (ipc-team.md §2.4).
  - **`src/AkmlSql.Engine/Pairing/PairingPinFile.cs`:** publish the Team text "Team mode is on: sign in with your AKML
    account." While Team mode is on, no PIN is published. On `DisableAsync`, call `PairingService.RegeneratePin()`
    and publish when a pairing service exists.
  - **Audit:** `team.enabled` and `team.disabled`.

  Run T043.
- [X] T058 [US1] Add the Team path to `src/AkmlSql.Engine/Handlers/Handshake/HandshakeHandler.cs`, and change
  `src/AkmlSql.Engine/Capabilities.cs`.
  - **Every response** carries `TeamMode` (null without `TeamServices`) and `CanManageTeamHere` (the holder's
    `IsOnServer`).
  - **When Team mode is on:**
    - a valid `SessionToken` gives `Ok` with `Account`, and the holder's principal and `IsAuthenticated` are set;
    - otherwise the answer is `SignInRequired` with "Sign in to continue." or "Your session has ended. Sign in
      again." (with the end reason).
  - **When Team mode is not on** (states `never` and `off`): every accepted handshake binds `TeamPrincipal.Owner` to
    the holder, so the library, history, styles and snippets act for the owner (FR-005, research R4). The classic PIN
    and loopback rules still decide whether the handshake is accepted. The named pipe never gets a principal.
  - **Capabilities:** add `TeamV1 = "team.v1"` and `LibraryV1 = "library.v1"`, and change `Capabilities.For` to
    `For(AppSettings?, bool team, bool library)`. `team.v1` is advertised when `TeamServices.WebMode`; library comes
    in US2.
- [X] T059 [US1] Create `src/AkmlSql.Engine/Handlers/Team/AccountHandlers.cs` with SignIn, SignOut, AccountGet,
  PasswordChange, SessionList and SessionEnd, per ipc-team.md §4.1 and authorization.md.
  - SignIn binds the holder principal and marks it authenticated.
  - Register them in `src/AkmlSql.Engine/EngineHandlerRegistry.cs` when `ctx.Team?.WebMode == true`.
- [X] T060 [US1] Create `src/AkmlSql.Engine/Handlers/Team/TeamModeHandlers.cs` with TeamStatus, TeamEnable and
  TeamDisable, per ipc-team.md §4.2.
  - TeamEnable returns the owner's session token and rebinds the caller's holder to the owner.
  - Register them for web-mode engines.
- [X] T061 [US1] Create the administration handlers in `src/AkmlSql.Engine/Handlers/Team/`, per ipc-team.md §4.3:
  - `UserAdminHandler.cs`, every action;
  - `RoleAdminHandler.cs`, `list` only;
  - `TeamPolicyHandler.cs`;
  - `DirectoryHandler.cs`, including `IncludeDeleted` for `activity.review` (ipc-team.md §4.3).

  A change of role assignment invalidates `TeamPermissionCache` and pushes `permissionsChanged`. Register them for
  web-mode engines. Run T044.
- [X] T062 [US1] Complete the composition in `src/AkmlSql.Engine/EngineHost.cs` and
  `src/AkmlSql.Engine/EngineComposition.cs`.
  - **`RunWebAsync`:**
    - pass `bridgeAuth.Tokens` and the pairing service to `TeamServices`;
    - before `StartAsync`, set `wsTransport` options `RequireSignIn = () => team.Mode.IsOn` and `LocalAddresses`;
    - start the session sweeper and the `store_epoch` poll;
    - write the page manifest's `teamMode` once at start-up (`PageManifest`, T057);
    - at start-up, publish `pairing-pin.txt` for the current state: the Team text while Team mode is on, never a PIN;
    - dispose the Team services on stop (flushing sessions);
    - pass `TeamServices` to `HandshakeHandler` and the access guard.
  - **`RunAsync`:** keeps library-only Team services and no sign-in.

  Run T045.
- [X] T063 [US1] Implement the support tool: `src/AkmlSql.Engine/Team/Support/TeamSupportCommand.cs`, and change
  `src/AkmlSql.Engine/Program.cs` to dispatch `team <verb>` before the web and pipe modes.
  - **Verbs:** `status`, `on`, `off`, `reset-password` and `unlock`, per storage-and-backup.md §4. `restore` comes in
    the Backups phase.
  - **`IServiceControl`** wraps `sc.exe stop/start AkmlSqlWebEngine`, waiting up to 30 s. Only `restore` uses it
    (Backups phase), and only when `IsServiceDefault`. The other verbs write the store and bump `store_epoch`; a
    running engine applies them at its next poll (T057).
  - **Access denied** gives exit code 5.
  - **Audit and epoch:** `support.{verb}`, plus `team.enabled` / `team.disabled` (by `support`) for `on` / `off`;
    then `store_epoch` is bumped.
  - **Usage text** is added to `Program.Main`'s message.

  Run T046.
- [X] T064 [P] [US1] Implement `src/AkmlSql.Web/Services/ITeamAccount.cs` (`TeamAccount`) and register it in
  `src/AkmlSql.Web/Program.cs`.
  - **State** from the bridge handshake: Team mode, account, `CanManageTeamHere`, the sign-in-required reason.
  - **`SignInAsync`:**
    1. send `SignInRequest` on the pre-authenticated socket;
    2. on `ok`, save the wrapped token, the user and the user database name through `IBrowserUserData`;
    3. reload with `NavigationManager.NavigateTo(Nav.Uri, forceLoad: true)`.
  - **`SignOutAsync(everywhere, removeData)`** and **`ChangePasswordAsync`**.
  - **Permissions:** `HasPermission(id)`, `IsAdministrator`.
  - **Notices:**
    - `permissionsChanged` → refresh with AccountGet and raise `Changed`;
    - `sessionEnding` → keep the reason for the sign-in page.
- [X] T065 [P] [US1] Implement `src/AkmlSql.Web/Services/ITeamAdminClient.cs` (`TeamAdminClient`), with typed calls
  for 239, 241, 243, 245, 247, 249, 251 (`list`), 255 and 275. Engine refusals come back as `Message` texts. Register
  it.
- [X] T066 [US1] Create the gate and sign-in screens in `src/AkmlSql.Web/Shared/` and `src/AkmlSql.Web/Pages/`:
  - `src/AkmlSql.Web/Shared/TeamGate.razor`;
  - `src/AkmlSql.Web/Pages/SignIn.razor` (also routed at `/signin`);
  - `src/AkmlSql.Web/Pages/ChangePassword.razor`;
  - `src/AkmlSql.Web/Shared/FirstSignInNotice.razor`.

  `TeamGate` wraps the header, `@Body` and the footer of `src/AkmlSql.Web/Shared/MainLayout.razor`, per web-ui.md §1:
  2-second connecting panel, test ids, page title "AKML SQL — Sign in". The gate reads the page manifest's `teamMode`
  through `src/AkmlSql.Web/Services/PageEngine.cs`, and `readManifest` in `src/AkmlSql.Web/wwwroot/js/akml-page-engine.js`
  fetches with `cache: 'no-store'` (ipc-team.md §2.4). Run the gate, sign-in and change-password tests of T047.
- [X] T067 [US1] Create `src/AkmlSql.Web/Shared/AccountMenu.razor` and add the account segment to
  `src/AkmlSql.Web/Shared/StatusBar.razor`, per web-ui.md §2.
  - It shrinks after the message and before the versions.
  - "Sign out and remove this browser's data" asks first, through `IDialogService`.
- [X] T068 [US1] Create the two Settings sections in `src/AkmlSql.Web/Shared/Settings/`:
  - `src/AkmlSql.Web/Shared/Settings/AccountSection.razor`;
  - `src/AkmlSql.Web/Shared/Settings/TeamModeSection.razor` (the turn-on form, or `team-enable-unavailable`).

  Add the section ids `account` and `team` to `src/AkmlSql.Web/Services/Settings/SettingsCatalog.cs` with the
  visibility rules of web-ui.md §4, and route them in `src/AkmlSql.Web/Pages/Settings.razor`. Hide
  `PairedBrowsersList` in Team mode in `src/AkmlSql.Web/Shared/Settings/ConnectionsSection.razor`.
- [X] T069 [US1] Create the Administration shell in `src/AkmlSql.Web/Shared/Admin/` and `src/AkmlSql.Web/Pages/Admin/`:
  - add the `admin` place to `src/AkmlSql.Web/Shared/NavMenu.razor` (`PlaceOf` handles `admin`);
  - `src/AkmlSql.Web/Shared/Admin/AdminPage.razor`: the permission wrapper that shows `admin-not-available` and sends
    no request;
  - `src/AkmlSql.Web/Shared/Admin/AdminNav.razor`: the pages allowed by the permissions;
  - `src/AkmlSql.Web/Pages/Admin/AdminHome.razor`: `/admin` redirects to the first allowed page.
- [X] T070 [US1] Create `src/AkmlSql.Web/Pages/Admin/AdminUsers.razor` and
  `src/AkmlSql.Web/Shared/Admin/UserEditorDialog.razor`, per the Users row of web-ui.md §10.
  - Roles come from RoleAdmin `list`.
  - The temporary password is shown once, with Copy through `akml-ui.js` `copyText`.
  - The delete dialog offers "Transfer private queries to…" only when the engine advertises `library.v1`.
- [X] T071 [US1] Create `src/AkmlSql.Web/Pages/Admin/AdminSecurity.razor` and
  `src/AkmlSql.Web/Pages/Admin/AdminTeamMode.razor`, per web-ui.md §10. Run T047 and T048.
- [X] T072 [US1] Run `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` (T050) serially after both Debug builds and fix
  what fails. In `specs/048-web-user-management/baseline.md`, record:
  - V1–V11 in the *After* column;
  - the measured close time for SC-005;
  - SC-001 and SC-002 timings.

**Checkpoint**: US1 complete. Team mode can be turned on and off, accounts sign in, sessions and lockout work, and
administrators manage users and policy. With Team mode off, everything behaves as before (T003 suites green).

---

## Phase 4: User Story 2 — Each user keeps a personal library of saved queries (Priority: P1)

**Goal**: My queries: folders, save and link, versions (100), conflicts, Recently deleted (30 days), search, import,
administrator review read-only. It also works for the owner with Team mode off (FR-033–FR-039, FR-041, SC-007).

**Independent Test**: save, search, open, change, re-save, compare, restore, delete and import as one user. Confirm
another non-administrator sees nothing and an administrator sees read-only. Repeat with Team mode never on
(quickstart V12–V13).

### Tests for User Story 2 ⚠️ (write first, see them fail)

- [X] T073 [P] [US2] Create `tests/AkmlSql.Engine.Tests/Team/Library/LibraryStoreTests.cs`, with a fake clock and a
  capturing `IAuditLog`.
  - **Folders:** the private root is created on demand; create, rename, move and delete, with sibling names unique.
  - **Saving:**
    - a save creates version 1;
    - `BaseVersion` equal to the current version adds one and keeps the prior text in `query_versions`;
    - a mismatch gives `conflict` with the current version;
    - `Force` saves as the newest and keeps the other change;
    - versions are capped at 100, oldest dropped;
    - `restoreVersion` saves as the newest.
  - **Deleting:** soft delete, restore, and purge after 30 days.
  - **Limits:** 10 MB in characters and in UTF-8 bytes, refused with a text.
  - **Import:** names come from the files; duplicates get " (2)"; oversize files are skipped with the reason.
  - **Search:** FTS over name, description and text, with an excerpt.
  - **Isolation:** another user's private query gives `notFound`. `ForUserId` with `activity.review` is read-only:
    writes are refused, `review.query` is written per opening and `review.library` per browse.
- [X] T074 [P] [US2] Create `tests/AkmlSql.Engine.Tests/Team/Library/LibraryScaleTests.cs`, in the style of
  `HistoryScaleTests`: seed 5,000 queries of realistic sizes; a `Library` `search` through the handler returns within
  1 s (SC-007).
- [X] T075 [P] [US2] Create `tests/AkmlSql.Engine.Tests/Team/Library/LibraryHandlersTests.cs`:
  - every Library and LibraryAction action maps to the store, with the `refused` and `notFound` statuses;
  - Team mode never on: a bridge request without a principal acts as the owner;
  - `library.v1` is advertised by desktop and web compositions;
  - shared-folder actions answer `refused` until US6.
- [X] T076 [P] [US2] Create `tests/AkmlSql.Web.Tests/Library/SavedQueriesPageTests.cs`,
  `tests/AkmlSql.Web.Tests/Library/LibraryEditorFlowTests.cs` and `tests/AkmlSql.Web.Tests/Library/TextCompareViewTests.cs`.
  - **The page**, per web-ui.md §5–§6:
    - tree, search, actions and test ids;
    - the review picker and banner only with `activity.review`;
    - the notice for non-administrators in Team mode.
  - **The editor flow:**
    - the save dialog's defaults;
    - a linked tab's title, and Ctrl+S sending `save` with `BaseVersion`;
    - the conflict dialog, whose default and focus are Cancel, and its three outcomes;
    - Ctrl+S on an unlinked tab still downloads;
    - opening a query whose connection is unusable shows the notice.
  - **TextCompareView** renders what History's comparison rendered.
- [X] T077 [US2] Create `tests/AkmlSql.Web.E2E.Tests/TeamLibraryTests.cs` and
  `tests/AkmlSql.Web.E2E.Tests/SingleUserLibraryTests.cs`:
  - V12 and V13;
  - with Team mode never on, the owner's save, open and versions work and survive an engine restart.

### Implementation for User Story 2

- [X] T078 [US2] Implement `src/AkmlSql.Engine/Team/Library/LibraryStore.cs` per data-model §1.8–§1.9, for private
  folders and queries.
  - The access evaluator returns a `FolderAccess` enum (`None`, `Review`, `View`, `Edit`, `Owner`, `Admin`), which
    US6 extends to shared roots.
  - Add a daily purge job to `TeamServices` for Recently deleted older than 30 days.

  Run T073 and T074.
- [X] T079 [US2] Create `src/AkmlSql.Engine/Handlers/Team/LibraryHandlers.cs`: `LibraryHandler` (261) and
  `LibraryActionHandler` (263), per ipc-team.md §4.4.
  - **Principal:** the signed-in user when Team mode is on, otherwise `owner`.
  - **Registration:** in every composition, in `src/AkmlSql.Engine/EngineHandlerRegistry.cs`.
  - **Capability:** advertise `library.v1` in `src/AkmlSql.Engine/Capabilities.cs`.
  - **The ExpectedUnwired lines** for 261 and 263 are removed from
    `tests/AkmlSql.Engine.Tests/InProcess/AllMessageTypesInProcessTests.cs`.
  - **The deletion step** in `src/AkmlSql.Engine/Team/TeamUserDeletion.cs` transfers or deletes the private library.

  Run T075.
- [X] T080 [P] [US2] Implement `src/AkmlSql.Web/Services/ILibraryService.cs` (`LibraryService`), wrapping 261 and 263
  with the import batching (at most 12 MB per request). Register it.
- [X] T081 [P] [US2] Extract `src/AkmlSql.Web/Shared/TextCompareView.razor` from the version comparison in
  `src/AkmlSql.Web/Pages/History.razor`, and make History use it. The existing History tests must pass unchanged.
- [X] T082 [US2] Create the library components in `src/AkmlSql.Web/Shared/Library/`, per web-ui.md §5–§6:
  - `LibraryTree.razor` (My queries, Shared folders placeholder, Recently deleted);
  - `LibrarySaveDialog.razor`;
  - `LibraryVersionsDialog.razor` (list, compare through `TextCompareView`, restore);
  - `LibraryConflictDialog.razor` (Cancel is the default).
- [X] T083 [US2] Create `src/AkmlSql.Web/Pages/SavedQueries.razor` (`/saved-queries`), and add the `saved` place to
  `src/AkmlSql.Web/Shared/NavMenu.razor`, shown with `library.v1`. Import `.sql` files through a file input; download
  through `IFileDownloader`; empty states per node.
- [X] T084 [US2] Integrate the editor (`src/AkmlSql.Web/Pages/Editor.razor` and the services below).
  - **`src/AkmlSql.Web/Services/WorkspaceKeyMap.cs`:** the chords Ctrl+K, Ctrl+Q (`editor:save-to-library`) and
    Ctrl+K, Ctrl+O (`library:open`).
  - **`src/AkmlSql.Web/Services/QueryTabs.cs` and `src/AkmlSql.Web/Services/EditorDocumentFlow.cs`:** the linked
    query id, version and name on a tab, kept in its `tab:{id}` record. Saving a linked tab saves back to the query,
    and conflicts go through `LibraryConflictDialog`.
  - **`src/AkmlSql.Web/Pages/Editor.razor`:**
    - register the commands in the palette and menus, and Save as "To Saved queries…" / "Download .sql…";
    - open from the library through `IQueryTabs.OpenInNewTabAsync` with the text, the link and the connection;
    - an unusable connection gives `IWorkspaceStatus.SetNotice("Opened without a connection: you no longer have access to {name}.")`.

  Run T076.
- [X] T085 [US2] Run T077 and record V12, V13 and the SC-007 time in `specs/048-web-user-management/baseline.md`.

**Checkpoint**: US2 complete. Saved queries work per user in Team mode and for the owner without it.

---

## Phase 5: User Story 3 — Each user's history is their own, and administrators can review it (Priority: P1)

**Goal**: Team-mode history in the Team store, stamped with the user by the engine, isolated, reviewable read-only by
`activity.review`, with notices (FR-042–FR-045, FR-005).

**Independent Test**: two users run statements in two browser contexts. Each sees only their own; the owner filters
by either user (quickstart V14).

### Tests for User Story 3 ⚠️ (write first, see them fail)

- [X] T086 [P] [US3] Create `tests/AkmlSql.Engine.Tests/History/HistorySchemaV5Tests.cs`, with the technique of
  `HistorySchemaVersionTests`:
  - a v4 database upgrades to v5, adding `user_id` (null) to `history` and `query_sessions`, and
    `IX_history_user_executed`;
  - existing searches return the same rows.
- [X] T087 [P] [US3] Create `tests/AkmlSql.Engine.Tests/History/TeamHistoryTests.cs`.
  - **Recording:** a Team principal's `HistoryRecord` is stamped with its user.
  - **Search:** returns only the principal's rows.
  - **Review:** `ForUserId` without `activity.review` is refused. With it, the review is read-only:
    favourite, rename, delete and remove-older are refused; full SQL, versions and diff are allowed. `review.history`
    is written once per administrator and target user per 10 minutes.
  - **Mutations:** one foreign id refuses the whole action.
  - **Query sessions** are scoped per user.
  - **Activation** copies the classic web history with `user_id = 'owner'` exactly once (a re-run adds nothing).
  - **Team mode off** (after an activation): requests act as the owner. Records are stamped `owner` in the Team
    `history.db`, and the owner's earlier rows stay visible.
  - **Never activated, or the named pipe:** the classic database, exactly as before.
- [X] T088 [P] [US3] Create `tests/AkmlSql.Web.Tests/History/HistoryTeamTests.cs`:
  - the `history-admin-notice` for non-administrators in Team mode;
  - the `history-user` picker only with `activity.review`, listing deleted accounts as "{username} (deleted
    account)" (Directory with `IncludeDeleted`);
  - another user's history read-only, with no favourite, rename or delete controls;
  - `ForUserId` is sent.
- [X] T089 [US3] Create `tests/AkmlSql.Web.E2E.Tests/TeamHistoryTests.cs` covering V14. It uses two browser contexts
  and a connection to the local SQL Server or the PostgreSQL test server, skipping when neither answers.

### Implementation for User Story 3

- [X] T090 [US3] Upgrade `src/AkmlSql.Engine/History/HistoryDatabase.cs` to schema v5:
  - `SchemaVersion = 5`;
  - `ALTER TABLE … ADD COLUMN user_id TEXT` when missing, and the index;
  - a public path constructor;
  - user-aware record, search and ownership methods.

  Scope `src/AkmlSql.Engine/History/QuerySessionStore.cs` by user. Run T086.
- [X] T091 [US3] Make `src/AkmlSql.Engine/History/HistoryRequestHandler.cs` principal-aware.
  - **Database:** a resolver picks the Team `history.db` for bridge requests once the store has been activated, and
    the classic database otherwise.
  - **Principal:** `TeamPrincipal.Current`: the signed-in user in Team mode, the owner while Team mode is off (bound
    by T058). The named pipe has none and uses the classic database.
  - **Rules:** stamping, filtering, `ForUserId` review, ownership, and the `review.history` audit with deduplication.
  - **`src/AkmlSql.Engine/Team/TeamServices.cs`:** opens `team\history.db` and its `HistoryRetentionService` when
    activated.
  - **`src/AkmlSql.Engine/EngineHandlerRegistry.cs`:** passes the resolver.
- [X] T092 [US3] Add the activation step "copy classic web history" to `src/AkmlSql.Engine/Team/TeamActivation.cs`:
  `ATTACH` the classic `Constants.AppDataPath\history\sqlhistory.db`, then `INSERT … SELECT` with `user_id = 'owner'`.
  It is idempotent through a `metadata` marker. Run T087.
- [X] T093 [US3] Add `ForUserId` to `src/AkmlSql.Web/Services/IHistoryService.cs`. In
  `src/AkmlSql.Web/Pages/History.razor` add the notice, the user picker (users from Directory with `IncludeDeleted`;
  a deleted account reads "{username} (deleted account)") and the read-only mode.
  Run T088.
- [X] T094 [US3] Run T089 and record V14 in `specs/048-web-user-management/baseline.md`.

**Checkpoint**: US3 complete. Each user's history is private, and administrators review it read-only and audited.

---

## Phase 6: User Story 4 — The administrator controls what each role may do (Priority: P2)

**Goal**: custom roles; statement classes enforced before anything runs (T-SQL and PostgreSQL); grid and AI gated;
permission changes apply at once (FR-019–FR-025, SC-004).

**Independent Test**: as an Analyst-like user and a custom role, run scripts of every class and use each controlled
feature. Exactly the granted ones work, and each refusal names the statement, its line and the missing permission
(quickstart V15–V17).

### Tests for User Story 4 ⚠️ (write first, see them fail)

- [X] T095 [P] [US4] Create the T-SQL corpus in `tests/fixtures/statement-classes/tsql/`. Each file has a
  `.expected.json` (`{ "statements": [ { "line": n, "classes": [...] } ], "parseable": bool }`). Together they cover
  every row of statement-classes.md §2:
  - `001-read.sql`, `002-temp-objects.sql`, `003-dml.sql`, `004-select-into.sql`, `005-ddl.sql`;
  - `006-exec-proc.sql`, `007-dynamic-sql.sql`, `008-openrowset.sql`, `009-security.sql`, `010-server-admin.sql`;
  - `011-use.sql`, `012-three-part-names.sql`, `013-nested-blocks.sql`, `014-keywords-in-strings-and-comments.sql`;
  - `015-unparseable.sql`, `016-insert-exec.sql`, `017-create-procedure-body.sql`, `018-go-batches.sql`.
- [X] T096 [P] [US4] Create the PostgreSQL corpus in `tests/fixtures/statement-classes/postgresql/` in the same
  format, covering every row of statement-classes.md §3:
  - `001-read.sql`, `002-data-modifying-cte.sql`, `003-dml-copy.sql`, `004-ddl.sql`, `005-temp-tables.sql`;
  - `006-call-execute.sql`, `007-do-block.sql`, `008-admin.sql`, `009-read-only-lifting.sql`;
  - `010-dollar-quoted.sql`, `011-unparseable.sql`.
- [X] T097 [P] [US4] Create `tests/AkmlSql.Engine.Tests/Team/Statements/TsqlStatementClassCorpusTests.cs`. It
  classifies every T-SQL fixture and asserts the lines, classes and parseable flag match 100% (SC-004).
- [X] T098 [P] [US4] Create `tests/AkmlSql.PostgreSql.Tests/Language/PgStatementClassCorpusTests.cs`
  (`[Trait("Category","StatementClasses")]`), the same for the PostgreSQL fixtures.
- [X] T099 [P] [US4] Create `tests/AkmlSql.Engine.Tests/Team/Statements/StatementGuardTests.cs`.
  - **Effective classes:** the role alone; the role ∩ grant level when `SessionState.GrantLevel` is set.
  - **Texts** exactly as statement-classes.md §4: a missing permission, the connection level, unclassifiable, and an
    unlisted database.
  - **Every refused statement is listed.**
  - **With a fake runner in `ExecuteQueryHandler`:** a refusal runs nothing (no `RunExclusiveAsync`, no PostgreSQL
    run); the messages carry `BatchIndex` and `Line`; `statement.refused` is audited.
  - **Parse** is not checked.
  - **ApplyChanges** without `grid.edit` or effective `run.data` gets the contract text.
  - **`RedactRequest`** without `ai.use` is refused.
- [X] T100 [P] [US4] Create `tests/AkmlSql.Engine.Tests/Team/Handlers/RoleAdminHandlerTests.cs` and
  `tests/AkmlSql.Engine.Tests/Team/PermissionChangeTests.cs`.
  - **RoleAdmin:**
    - create, update, copy and delete;
    - a built-in role is immutable, with the refusal text, but copying it works;
    - deleting a role assigned to anyone is refused: "Remove it from {n} users first.";
    - names are unique; row-version conflicts are reported;
    - audit `role.*`.
  - **Permission changes:** a change applies to the next request on an already open connection, and pushes
    `permissionsChanged` to the affected users.
- [X] T101 [P] [US4] Create these bUnit tests in `tests/AkmlSql.Web.Tests/Team/`:
  - `tests/AkmlSql.Web.Tests/Team/AdminRolesPageTests.cs`: the Roles page groups and labels; built-in roles read-only
    with Copy; `admin-roles-note`.
  - `tests/AkmlSql.Web.Tests/Team/AiPermissionGatingTests.cs`: without `ai.use`, the AI dock, commands and ghost text
    are hidden; `ai-not-permitted` is shown; a fake `IAiClientFactory` records zero calls.
  - `tests/AkmlSql.Web.Tests/Team/GridReadOnlyTests.cs`: `results-readonly-reason`.
  - `tests/AkmlSql.Web.Tests/Team/RefusalStatusTests.cs`: the status outcome "Not run: permission" and the switch to
    the Messages tab.
  - In each, `permissionsChanged` updates the UI without a reload.
- [X] T102 [US4] Create `tests/AkmlSql.Web.E2E.Tests/TeamPermissionsTests.cs` covering V15–V17. The test users get the
  roles `analyst` plus a custom role holding `connections.personal`, so they connect personally now and after US5.

### Implementation for User Story 4

- [X] T103 [US4] Implement `src/AkmlSql.Engine/Team/Statements/TsqlStatementClassifier.cs` per statement-classes.md §2.
  - A `TSqlFragmentVisitor` over each batch of `TsqlParserService.SplitBatches`
    (`src/AkmlSql.IntelliSense/Parser/TsqlParserService.cs`), parsed with `TSql170Parser`.
  - The result per statement: `BatchIndex`, script `Line`, `Verb`, `Classes`, and the databases named (`USE`,
    three-part names).
  - An unparseable batch is flagged.

  Run T097.
- [X] T104 [P] [US4] Implement `src/AkmlSql.PostgreSql/Language/PgStatementClassifier.cs` per statement-classes.md §3,
  over `PgParser.Parse`. Lines come from the parse tree's UTF-8 byte offsets through the existing `PgPositions`
  helpers. Run T098.
- [X] T105 [US4] Implement `src/AkmlSql.Engine/Team/Statements/StatementGuard.cs`.
  - **Effective classes:** `TeamPermissionCache` plus `SessionState.GrantLevel`.
  - **Texts:** statement-classes.md §4, with labels from `TeamPermissions` / `GrantLevels`.
  - **Allowed databases:** a hook for US5, a no-op while `SharedConnectionId` is null.
- [X] T106 [US4] Integrate the guard into `src/AkmlSql.Engine/Execution/ExecuteQueryHandler.cs`.
  - **T-SQL:** after the GO split and before `RunExclusiveAsync`.
  - **PostgreSQL:** before the PostgreSQL runner.
  - **A refusal** builds an `ExecuteOutcome` with one Error message per refusal (`BatchIndex`, `Line`, text) and
    writes `statement.refused`.
  - **No principal:** nothing changes.

  Run T099.
- [X] T107 [US4] Gate grid edits in `src/AkmlSql.Engine/Execution/ApplyChangesHandler.cs`: `grid.edit` plus effective
  `run.data` on the session, with the ipc-team.md §5 text. Confirm in `TeamAccessMap` that `RedactRequest` needs
  `ai.use`.
- [X] T108 [US4] Complete `src/AkmlSql.Engine/Handlers/Team/RoleAdminHandler.cs`: create, update, copy and delete.
  Wire `TeamPermissionCache` invalidation and the `permissionsChanged` push through `TeamNotifier`, and audit
  `role.*`. Run T100.
- [X] T109 [P] [US4] Create `src/AkmlSql.Web/Pages/Admin/AdminRoles.razor` and
  `src/AkmlSql.Web/Shared/Admin/RoleEditor.razor`. Add the role methods to `ITeamAdminClient`, and the Roles entry to
  `AdminNav`.
- [X] T110 [US4] Gate AI in the browser (`src/AkmlSql.Web/Shared/AiPanel.razor` and the files below):
  - `src/AkmlSql.Web/Shared/AiPanel.razor` and `src/AkmlSql.Web/Shared/AiChatPanel.razor`;
  - ghost text in `src/AkmlSql.Web/Services/IAiGhostTextService.cs`;
  - a client-side refusal in `src/AkmlSql.Web/Services/IAiClientFactory.cs` when Team mode is on without `ai.use`;
  - the AI commands in `src/AkmlSql.Web/Pages/Editor.razor`;
  - the `ai-not-permitted` notice in `src/AkmlSql.Web/Shared/Settings/AiAssistanceSection.razor`.
- [X] T111 [US4] Show refusals and the read-only grid (`src/AkmlSql.Web/Shared/ResultSetGrid.razor`, `ResultsPaneComponent.razor`, `StatusBar.razor`):
  - **`src/AkmlSql.Web/Shared/ResultSetGrid.razor`:** read-only with `results-readonly-reason` when the user lacks
    `grid.edit` or `run.data`. Until US5, that is role permissions only.
  - **`src/AkmlSql.Web/Shared/ResultsPaneComponent.razor` and `src/AkmlSql.Web/Shared/StatusBar.razor`:** on a refused
    run, switch to Messages and show "Not run: permission".

  Run T101.
- [X] T112 [US4] Run T102. In `specs/048-web-user-management/baseline.md`, record V15–V17 and the corpus results
  (T-SQL and PostgreSQL, 100%).

**Checkpoint**: US4 complete. Roles decide what runs, and nothing in a refused script runs.

---

## Phase 7: User Story 5 — The administrator shares connections, and users reach only what they are granted (Priority: P2)

**Goal**: shared connections with stored secrets, grants with levels, allowed databases, personal connections only
with permission, the Windows-authentication rules, read-only PostgreSQL sessions, revocation within 5 s
(FR-027–FR-032, SC-006).

**Independent Test**: two shared connections with different levels, granted to different roles. Check what each
role's member sees, connects to and is refused, and that no password ever reaches the browser (quickstart V18–V20).

### Tests for User Story 5 ⚠️ (write first, see them fail)

- [X] T113 [P] [US5] Create `tests/AkmlSql.Engine.Tests/Team/Connections/SharedConnectionStoreTests.cs` and
  `tests/AkmlSql.Engine.Tests/Team/Connections/PersonalConnectionStoreTests.cs`.
  - **Secrets:** the raw table holds no password; the AAD binds the secret to its row id; an edit with an empty
    password keeps the stored one; DTOs carry only `HasPassword`.
  - **Records:** unique names; the allowed-databases JSON; row-version conflicts.
  - **Personal rows:** only their owner sees or uses them, the remembered password included; `forgetPassword` works.
- [X] T114 [P] [US5] Create `tests/AkmlSql.Engine.Tests/Team/Connections/SharedConnectionResolverTests.cs`.
  - **Grants:** through a role and through the user; the most generous level wins; no grant gives the refusal text.
  - **Allowed databases** are enforced.
  - **The connection string** is built from the definition; any browser string is ignored.
  - **`engineWindows`** gives Integrated Security and the `EngineAccount` flag.
  - **PostgreSQL** with read-only effective rights gets `Options=-c default_transaction_read_only=on`.
- [X] T115 [P] [US5] Create `tests/AkmlSql.Engine.Tests/Team/Connections/TeamConnectionFlowTests.cs`.
  - **ConnectionChanged** with `SharedConnectionId`:
    - stamps `SharedConnectionId` and `GrantLevel` and ignores `ConnectionString`;
    - a refused target leaves the session disconnected.
  - **TestSqlConnection** with a shared id returns the refusal reason. For administrators it returns
    `LoginCanWrite`.
  - **Databases:** `ListDatabases` is filtered; `ChangeDatabase` outside the list is refused.
  - **The guard:** `USE x` outside the list and three-part names give the statement-classes.md §5 texts.
  - **Personal connections:**
    - without `connections.personal`, refused;
    - `PersonalConnectionId` supplies the remembered password;
    - a cross-user `CopyPasswordFromSessionId` is refused.
- [X] T116 [P] [US5] Create `tests/AkmlSql.Engine.Tests/Team/Connections/TeamWindowsAuthRulesTests.cs`. The matrix of
  authorization.md §7 for `BridgeSqlTargetGuard` in Team mode:
  - remote plus Integrated Security → refused with the FR-032 text, including a `localhost` target;
  - on the server with a resolved `BridgeCaller` → allowed;
  - on the server, unresolved → refused, never the engine account;
  - in Team mode, a browser on the server connecting through one of the server's own non-loopback addresses is
    resolved to its Windows user (simulated TCP rows, `LoopbackCaller`); classic mode still resolves loopback only;
  - classic mode unchanged.

  Also: `SqlOpen` with the `EngineAccount` flag does not impersonate.
- [X] T117 [P] [US5] Create `tests/AkmlSql.Engine.Tests/Team/Connections/GrantRevokeTests.cs`. Removing a grant, or
  deleting a connection:
  - disconnects the affected engine sessions (fake registry);
  - pushes `connectionRevoked` to those users within the call;
  - leaves others untouched.
- [X] T118 [P] [US5] Create `tests/AkmlSql.Engine.Tests/PostgreSql/PgReadOnlySessionTests.cs`
  (`[Trait("Category","LivePostgres")]`; skipped unless `AKML_PG_TEST_CONNECTION` is set).
  - A read-only session refuses, at the server, a `SELECT` of a volatile function that writes.
  - `SET default_transaction_read_only = off` is refused by the guard before it runs.
- [X] T119 [P] [US5] Create `tests/AkmlSql.Web.Tests/Team/ConnectDialogTeamTests.cs`,
  `tests/AkmlSql.Web.Tests/Team/AdminConnectionsPageTests.cs` and `tests/AkmlSql.Web.Tests/Team/TeamSavedConnectionStoreTests.cs`.
  - **Connect dialog:**
    - the two groups;
    - "Add connection" only with `connections.personal`;
    - Windows authentication only when on the server;
    - choosing a shared connection limits the database selector and sends `SharedConnectionId` with no credential
      fields.
  - **Administration editor:** "Stored. Leave empty to keep it."; the Test result and `admin-connection-canwrite`;
    the grants editor.
  - **`connectionRevoked`** marks the tabs disconnected, with the text.
- [X] T120 [US5] Create `tests/AkmlSql.Web.E2E.Tests/TeamConnectionsTests.cs`.
  - **V18:** a shared PostgreSQL connection with a SQL login, through `scripts/pg-test-server.ps1`, plus a SQL Server
    `engineWindows` connection when the local server answers. Capture every WebSocket frame with Playwright and dump
    IndexedDB; neither contains the password.
  - **V19.**
  - **V20**, with `StartTeamAsync(remote: true)`.

### Implementation for User Story 5

- [X] T121 [US5] Implement `src/AkmlSql.Engine/Team/Connections/SharedConnectionStore.cs` and
  `src/AkmlSql.Engine/Team/Connections/PersonalConnectionStore.cs` per data-model §1.6–§1.7. Secrets go through
  `TeamSecretVault`. Run T113.
- [X] T122 [US5] Implement `src/AkmlSql.Engine/Team/Connections/SharedConnectionResolver.cs`.
  - Grants, level, allowed databases and the connection string build.
  - The `LoginCanWrite` probe is one `HAS_PERMS_BY_NAME` query on the default database (research R12).
  - The read-only option for PostgreSQL goes through `src/AkmlSql.Engine/PostgreSql/PgConnectionFactory.cs`.

  Run T114.
- [X] T123 [US5] Create the connection handlers in `src/AkmlSql.Engine/Handlers/Team/`:
  - `src/AkmlSql.Engine/Handlers/Team/SharedConnectionAdminHandler.cs` (253), auditing `connection.*`;
  - `src/AkmlSql.Engine/Handlers/Team/ConnectionHandlers.cs`: `ConnectionsListHandler` (267) and
    `PersonalConnectionHandler` (269).

  Register them for web-mode engines.
- [X] T124 [US5] Add the Team paths to the connection handlers in `src/AkmlSql.Engine/Handlers/Control/`:
  `ConnectionChangedHandler.cs`, `TestSqlConnectionHandler.cs`, `ListDatabasesHandler.cs` and
  `ChangeDatabaseHandler.cs`.
  - A shared id goes through the resolver.
  - A personal id takes the remembered password from the Team vault.
  - `connections.personal` is enforced for personal targets.
  - The `SessionState` Team fields are stamped.

  Run T115.
- [X] T125 [US5] Apply the Windows-authentication rules and the engine account in `src/AkmlSql.Engine/Pairing/` and `src/AkmlSql.Engine/Execution/SqlOpen.cs`.
  - **`src/AkmlSql.Engine/Pairing/BridgeSqlTargetGuard.cs`:** the Team rules of authorization.md §7.
  - **`src/AkmlSql.Engine/Execution/SqlOpen.cs`:** no impersonation for `EngineAccount` sessions.
  - **`src/AkmlSql.Engine/Pairing/LoopbackCaller.cs` and `WebSocketTransport.ResolveCaller`:** in Team mode, also
    resolve a peer on one of this computer's own addresses (`ILocalAddresses`) with the same TCP-table lookup
    (research R14). Classic mode stays loopback-only.
  - **`src/AkmlSql.Engine/Pairing/BridgeSqlPassword.cs` and `src/AkmlSql.Engine/PostgreSql/CredentialHandler.cs`:**
    use the Team vault for Team principals.

  Run T116.
- [X] T126 [US5] Extend `src/AkmlSql.Engine/Team/Statements/StatementGuard.cs` with the grant level and the allowed
  databases (statement-classes.md §1, §5) for sessions with a `SharedConnectionId`.
- [X] T127 [US5] Implement revocation in `src/AkmlSql.Engine/Team/Connections/SharedConnectionResolver.cs`, or a small
  `GrantChangeService.cs` beside it.
  - `setGrants` and `delete` disconnect the affected engine sessions and send `connectionRevoked` through
    `TeamNotifier`.
  - Add the deletion step "remove personal connections" in `src/AkmlSql.Engine/Team/TeamUserDeletion.cs`.

  Run T117.
- [X] T128 [P] [US5] Implement the browser side of connections in `src/AkmlSql.Web/Services/`:
  - `src/AkmlSql.Web/Services/ITeamConnections.cs` (267, 269);
  - the Team path in `src/AkmlSql.Web/Services/ISavedSqlConnectionStore.cs`: in Team mode, list, add, update and
    remove go to `ITeamConnections`, and nothing is written to IndexedDB;
  - shared and personal ids in `src/AkmlSql.Web/Services/ISqlConnectionService.cs` (ConnectionChanged,
    TestSqlConnection, ListDatabases).
- [X] T129 [US5] Add the Team groups to `src/AkmlSql.Web/Shared/ConnectionManagerModal.razor` (web-ui.md §8). Limit
  `src/AkmlSql.Web/Shared/DatabaseSelectorComponent.razor` to the allowed databases. Handle `connectionRevoked` with
  `MarkConnectionLost` and the text in `src/AkmlSql.Web/Services/QueryTabs.cs`.
- [X] T130 [US5] Create `src/AkmlSql.Web/Pages/Admin/AdminConnections.razor`,
  `src/AkmlSql.Web/Shared/Admin/ConnectionEditor.razor` and `src/AkmlSql.Web/Shared/Admin/ConnectionGrantsEditor.razor`.
  Add the connection methods to `ITeamAdminClient`. Run T119.
- [X] T131 [US5] Use the session's grant level in the browser: from `ConnectionsList` in
  `src/AkmlSql.Web/Services/ITeamAccount.cs` to the grid's read-only rule in `src/AkmlSql.Web/Shared/ResultSetGrid.razor`.
- [X] T132 [US5] Run T120 and T118. Record V18–V20 in `specs/048-web-user-management/baseline.md`.

**Checkpoint**: US5 complete. Shared connections keep their secrets on the server; grants, levels and allowed
databases hold; revocation is immediate.

---

## Phase 8: User Story 6 — Teams share query folders (Priority: P3)

**Goal**: shared roots with view and edit grants, inheritance, owner transfer, the Directory picker and the
administrator Shared folders page (FR-040).

**Independent Test**: a shared folder with view to a role and edit to one user. Check each member's abilities,
including a conflict between two editors (quickstart V21).

### Tests for User Story 6 ⚠️ (write first, see them fail)

- [X] T133 [P] [US6] Create `tests/AkmlSql.Engine.Tests/Team/Library/SharedFolderAccessTests.cs`.
  - **The access matrix** of data-model §1.8: owner, edit, view, review, administrator and none.
  - **Inheritance:** subfolders get the root's access.
  - **Rules:** a shared root needs `folders.share`; grants change only by the owner or an administrator.
  - **Editors:** two editors meet the conflict, and versions record `saved_by`.
  - **No grant:** the folder is absent from the tree, and a get gives `notFound`.
  - **Owner deletion:** ownership passes to the deleting administrator and nothing is lost.
  - **Search** (FR-037) covers the shared folders the user can see (view, edit, review) and never the others.
  - **Recently deleted** in a shared folder (FR-039): the owner, its editors and administrators can restore an item
    within 30 days; viewers cannot; the purge removes it after 30 days.
- [X] T134 [P] [US6] Create `tests/AkmlSql.Engine.Tests/Team/Library/FolderGrantsHandlerTests.cs`: get and set,
  permission rules, and `folder.*` audit (capturing log).
- [X] T135 [P] [US6] Create `tests/AkmlSql.Web.Tests/Library/SharedFoldersTests.cs`:
  - the Shared folders node;
  - "New shared folder" only with `folders.share`;
  - the `folder-grants` editor over Directory;
  - a viewer cannot save, with the reason shown;
  - the Administration Shared folders page lists all.
- [X] T136 [US6] Create `tests/AkmlSql.Web.E2E.Tests/TeamFoldersTests.cs` covering V21.

### Implementation for User Story 6

- [X] T137 [US6] Extend `src/AkmlSql.Engine/Team/Library/LibraryStore.cs` with shared roots, `folder_grants`, the
  inherited access evaluation, shared trees, search across the visible shared folders (FR-037) and restore rights in
  shared folders (FR-039). Run T133.
- [X] T138 [US6] Add `FolderGrantsHandler` (265) to `src/AkmlSql.Engine/Handlers/Team/LibraryHandlers.cs`, and the
  shared root in `createFolder` (`folders.share`). Register it for web-mode compositions only, so it stays in T013's
  `ExpectedUnwired` list. Add the deletion step "shared ownership → deleting
  administrator" in `src/AkmlSql.Engine/Team/TeamUserDeletion.cs`. Run T134.
- [X] T139 [US6] Implement the browser side of shared folders in `src/AkmlSql.Web/`:
  - the Shared folders tree and "New shared folder" in `src/AkmlSql.Web/Shared/Library/LibraryTree.razor`;
  - `src/AkmlSql.Web/Shared/Library/FolderGrantsEditor.razor`;
  - the grant calls in `src/AkmlSql.Web/Services/ILibraryService.cs`;
  - `src/AkmlSql.Web/Pages/Admin/AdminFolders.razor`.

  Run T135.
- [X] T140 [US6] Run T136 and record V21 in `specs/048-web-user-management/baseline.md`.

**Checkpoint**: US6 complete. Teams share folders with view and edit access.

---

## Phase 9: User Story 7 — Administrators review an audit log (Priority: P3)

**Goal**: the engine-written, append-only audit log; statement runs written before they execute; search, export and
retention; no secrets (FR-046–FR-049, FR-006, SC-006, SC-009).

**Independent Test**: perform every event type of the catalogue and confirm exactly one matching entry for each, with
the expected fields and no secrets (quickstart V22).

### Tests for User Story 7 ⚠️ (write first, see them fail)

- [X] T141 [P] [US7] Create `tests/AkmlSql.Engine.Tests/Team/Audit/AuditLogTests.cs`.
  - **Storage:** the schema and indexes of data-model §2; `Write` returns the id.
  - **`Complete`** applies once; a second call is ignored and logged.
  - **Text:** 64 KB cap with `shortened`.
  - **Retention:** the purge uses the policy days (fake clock).
  - **Search:** the filters (user, events, connection, dates, text), paging and total.
  - **No other changes:** reflection over the public members finds no update or delete path except the purge.
  - **Review deduplication:** once per administrator and target per 10 minutes.
- [X] T142 [P] [US7] Create `tests/AkmlSql.Engine.Tests/Team/Audit/AuditSanitizerTests.cs`. It removes:
  - `Password=`, `PWD=` and `password=` values from connection strings;
  - any `password`, `secret`, `token` or `passphrase` property from details JSON.
- [X] T143 [P] [US7] Create `tests/AkmlSql.Engine.Tests/Team/Audit/AuditCatalogueTests.cs`.
  - It drives every event of ipc-team.md §6 through the real handlers and services in a temporary store.
  - It asserts exactly one entry each, with user, time, source and outcome (SC-009).
  - `statement.run` goes from `started` to its final outcome.
  - A simulated stop mid-run leaves `started`, which search reports as `unknown`.
  - **As built (US7):** covers producers available through US7; T165/T166 extend the same exact-once catalogue
    gate for `backup.*` and `support.restore` when Phase 11 implements them.
  - **Backups follow-up (2026-11-30):** the real backup/download/restore producers now join this catalogue, including
    safe failure details, restore file metadata and one outcome on retention failure.
- [X] T144 [P] [US7] Create `tests/AkmlSql.Engine.Tests/Team/Audit/SecretLeakScanTests.cs` (SC-006).
  - **The flow:** a scripted run with users and passwords, temporary passwords, a shared connection with a password,
    a remembered personal password, a backup passphrase and its derived key, Team session tokens and pairing bearer
    tokens.
  - **What is scanned for every secret used:**
    - the engine log files;
    - every text column of `audit.db`;
    - `team.db`, except the encrypted secret columns and the password hashes;
    - the exported CSV text;
    - every captured IPC response, except the one field that hands a token to the browser that asked for it
      (`SignInResponse.SessionToken`, `TeamEnableResponse.SessionToken`, `HandshakeResponse.NewBearerToken`).
  - It asserts zero occurrences.
- [X] T145 [P] [US7] Create `tests/AkmlSql.Web.Tests/Team/AdminActivityPageTests.cs`:
  - the filters, paging and row detail;
  - "Export CSV" is built from paged searches and labelled "Contains personal data";
  - the links to History review and Saved queries review;
  - a deleted account reads "{username} (deleted account)" in the table and the export.
- [X] T146 [US7] Create `tests/AkmlSql.Web.E2E.Tests/TeamAuditTests.cs` covering V22.

### Implementation for User Story 7

- [X] T147 [US7] Implement the audit log in `src/AkmlSql.Engine/Team/Audit/`:
  - `src/AkmlSql.Engine/Team/Audit/AuditLog.cs`: `audit.db`, write, complete-once, search, review deduplication and
    the daily retention purge;
  - `src/AkmlSql.Engine/Team/Audit/AuditSanitizer.cs`;
  - in `TeamServices`, replace `NullAuditLog` with `AuditLog` once the store has been activated (`audit.db` is created
    at activation).

  Run T141 and T142.
- [X] T148 [US7] Audit statements and grid edits in `src/AkmlSql.Engine/Execution/`.
  - **`src/AkmlSql.Engine/Execution/ExecuteQueryHandler.cs`:** write `statement.run` before `RunExclusiveAsync` and
    before the PostgreSQL run, then complete it with the outcome, rows and duration.
  - **`src/AkmlSql.Engine/Execution/ApplyChangesHandler.cs`:** write `grid.applied`.

  Run T143.
- [X] T149 [US7] Create `src/AkmlSql.Engine/Handlers/Team/AuditSearchHandler.cs` (259), with `audit.exported`, and
  register it.
- [X] T150 [US7] Create `src/AkmlSql.Web/Pages/Admin/AdminActivity.razor` (Audit, History and Saved queries tabs per
  web-ui.md §10) and `src/AkmlSql.Web/Shared/Admin/AuditTable.razor`.
  - The CSV export goes through `IFileDownloader`, built from paged `AuditSearch` calls.
  - A deleted account reads "{username} (deleted account)" in the table and the export (Directory with
    `IncludeDeleted`).
  - Add the audit methods to `ITeamAdminClient`.

  Run T145.
- [X] T151 [US7] Run T146 and T144. In `specs/048-web-user-management/baseline.md`, record V22 and the SC-006 and
  SC-009 results.

**Checkpoint**: US7 complete. Every security-relevant event and every statement is accounted for, without secrets.

---

## Phase 10: User Story 8 — Settings, styles and snippets follow the user; teams get shared content (Priority: P3)

**Goal**: settings synced per user; per-user styles and snippets on the engine; team publishing; the one-time import
of pre-Team browser data (FR-050–FR-052, SC-011).

**Independent Test**: change settings and save a style and a snippet in one browser, then sign in on a second and
find them. Publish a team snippet and use it as another user (quickstart V23).

### Tests for User Story 8 ⚠️ (write first, see them fail)

- [X] T152 [P] [US8] Create `tests/AkmlSql.Engine.Tests/Team/Content/PreferenceStoreTests.cs`:
  - get and set;
  - the 1 MB limit;
  - last-writer-wins returns what is stored;
  - users are isolated.
- [X] T153 [P] [US8] Create `tests/AkmlSql.Engine.Tests/Team/Content/UserContentTests.cs`.
  - **Per-user instances:** a `ProfileManager` and a `SnippetRequestHandler` over `users\{id}\styles|snippets`, with
    `shared\…` as the team source, read-only to non-publishers. Built-ins stay visible. The cache is an LRU of 50.
  - **Routing:** profile and snippet messages act per principal: two users never see each other's content.
  - **Team mode off** (after an activation): the owner's `users\owner\…` folders.
  - **Never activated, or no principal (named pipe):** the classic folders, as before.
- [X] T154 [P] [US8] Create `tests/AkmlSql.Engine.Tests/Team/Content/TeamContentServiceTests.cs`:
  - publishing and removing styles and snippets needs `team.publish`;
  - `list` works for anyone signed in;
  - the activation step copies the owner's classic styles and snippets once.
- [X] T155 [P] [US8] Create `tests/AkmlSql.Web.Tests/Team/PreferencesSyncTests.cs` and
  `tests/AkmlSql.Web.Tests/Team/LegacyImportTests.cs`.
  - **Sync:**
    - only the sections General, Editor, Format, Queries and Code analysis are synced;
    - a newer server document is pulled and imported;
    - changes are pushed after 2 s of quiet (fake timer).
  - **Legacy import:**
    - offered once;
    - Import brings in the counted items;
    - "Not now" leaves the browser data untouched (since the UI test of 2026-12-29 "Don't import" for good and "Ask me
      later" for this page, web-ui.md §12);
    - the choice persists.
  - **Snippets and Format styles pages:** the Mine / Team / Built-in groups, and the publish buttons only with
    `team.publish`.
- [X] T156 [US8] Create `tests/AkmlSql.Web.E2E.Tests/TeamSyncTests.cs` covering V23: two browser contexts, and the
  sync time against SC-011.

### Implementation for User Story 8

- [X] T157 [US8] Implement `src/AkmlSql.Engine/Team/Content/PreferenceStore.cs`, and create
  `src/AkmlSql.Engine/Handlers/Team/ContentHandlers.cs` with `PreferencesHandler` (271). Register it. Run T152.
- [X] T158 [US8] Implement `src/AkmlSql.Engine/Team/Content/UserContent.cs` and route styles and snippets per
  principal.
  - **`src/AkmlSql.Engine/EngineHandlerRegistry.cs`:** the formatting and snippet handlers resolve
    `Func<FormatRequestHandler>` and `Func<SnippetRequestHandler>`. Once the store has been activated, they return
    the principal's per-user instances (the owner's while Team mode is off). When it never was, and for the named
    pipe, they return the classic instances.
  - **The constructors** of the classes in `src/AkmlSql.Engine/Handlers/Formatting/` and
    `src/AkmlSql.Engine/Handlers/Snippets/` take the provider.

  Run T153.
- [X] T159 [US8] Implement team content in `src/AkmlSql.Engine/Team/Content/TeamContentService.cs` and the files below.
  - **`src/AkmlSql.Engine/Team/Content/TeamContentService.cs`**, and `TeamContentHandler` (273) in
    `src/AkmlSql.Engine/Handlers/Team/ContentHandlers.cs`.
  - **Activation step** "copy the owner's classic styles and snippets" in `src/AkmlSql.Engine/Team/TeamActivation.cs`.
  - **Deletion step** "remove the user's content and preferences" in `src/AkmlSql.Engine/Team/TeamUserDeletion.cs`.

  Run T154.
- [X] T160 [P] [US8] Implement settings sync in `src/AkmlSql.Web/Services/IPreferencesSync.cs` and the files below.
  - **`src/AkmlSql.Web/Services/IPreferencesSync.cs`.**
  - **`src/AkmlSql.Web/Services/Settings/SettingsPortabilityService.cs`:** export and import of a section subset.
  - **Change events:** add `event Action? Changed` to `src/AkmlSql.Web/Services/IExecutionSettingsStore.cs` and
    `src/AkmlSql.Web/Services/IAnalysisSettingsStore.cs`, raised on save and reset. The sync subscribes to the theme,
    editor, execution, analysis and profile (active style) change events.
- [X] T161 [US8] Implement `src/AkmlSql.Web/Services/ILegacyImport.cs` and
  `src/AkmlSql.Web/Shared/LegacyImportDialog.razor`, shown by `TeamGate` after the first sign-in on a browser whose
  global database holds pre-Team data (web-ui.md §12). It pushes imported settings through T160's sync, so do it
  after T160.
- [X] T162 [US8] Add the Team groups and publish actions (web-ui.md §13) to `src/AkmlSql.Web/Pages/Snippets.razor`
  and `src/AkmlSql.Web/Pages/Styles.razor`, through `src/AkmlSql.Web/Services/IProfileStore.cs` and
  `src/AkmlSql.Web/Services/ISnippetStore.cs`. Run T155.
- [X] T163 [US8] Run T156. Record V23 and the SC-011 time in `specs/048-web-user-management/baseline.md`.

**Checkpoint**: US8 complete. A user's settings, styles and snippets follow them, and teams share content.

---

## Phase 11: Backups (FR-006a–FR-006d, SC-013)

**Purpose**: encrypted daily and on-demand backups of the Team store, download, failure reporting, and restore on
another computer through the support tool. This is cross-cutting, so it has no story label.

### Tests for backups ⚠️ (write first, see them fail)

- [X] T164 [P] Create `tests/AkmlSql.Engine.Tests/Team/Backup/BackupArchiveTests.cs`:
  - the header layout of storage-and-backup.md §3;
  - chunk boundaries: 0 bytes, exactly 1 MB, and 1 MB + 1;
  - a wrong passphrase, a flipped byte, a missing final chunk, reordered chunks and a manifest hash mismatch all fail.
- [X] T165 [P] Create `tests/AkmlSql.Engine.Tests/Team/Backup/BackupServiceTests.cs`.
  - **Consistency:** SQLite copies are consistent while writes continue.
  - **Schedule** (fake clock): the first run after 02:00, at least 20 h after the last success, checked every 15
    minutes.
  - **Retention:** the newest 14 are kept, deleting only after a success.
  - **Folder validation:** a relative path, a folder inside the web root or the Team store, and an unwritable folder
    are refused.
  - **Status:** a failure is kept and cleared by a success; with no passphrase, no backup runs and the status says so.
  - **Audit:** `backup.*`, including the exact-once catalogue assertions deferred from T143.
  - **Download:** chunks of at most 4 MB, plus the total length.
- [X] T166 [P] Create `tests/AkmlSql.Engine.Tests/Team/Backup/RestoreOperationTests.cs`. It restores into a fresh root
  with a different `IKeyProtector`, which simulates another computer.
  - All data is back. The shared-connection secret decrypts, and users sign in with their old passwords.
  - Sessions are ended.
  - `backup.restored` is the first new audit entry.
  - Cover `backup.restored` and `support.restore` exactly once, extending the T143 catalogue gate.
  - The old folder is renamed.
  - A newer `storeSchemaVersion` gives exit 7. A wrong passphrase gives exit 6 and changes nothing.
- [X] T167 [P] Create `tests/AkmlSql.Web.Tests/Team/AdminBackupsPageTests.cs`:
  - status, passphrase (with the note "Without the passphrase, a backup can't be read. Keep it somewhere safe."),
    folder, "Back up now";
  - the list, and a download assembled from chunks;
  - `admin-backup-failed` on every Administration page for `team.manage` holders.
- [X] T168 Create `tests/AkmlSql.Web.E2E.Tests/TeamBackupTests.cs` covering V25: back up now, download, restore with
  the CLI into a second sandbox, sign in there and check the data.

### Implementation for backups

- [X] T169 Implement `src/AkmlSql.Engine/Team/Backup/BackupArchive.cs` per storage-and-backup.md §3:
  - chunked AES-256-GCM;
  - the ZIP body built from `SqliteConnection.BackupDatabase` copies, the user and shared folders, the master key from
    `TeamSecretVault.ExportMasterKey()` and the manifest;
  - the file is written to a temporary name and renamed.

  Run T164.
- [X] T170 Implement `src/AkmlSql.Engine/Team/Backup/BackupService.cs`: the scheduler in `TeamServices`, keeping 14,
  `backup_status` (data-model §1.12), folder validation and download chunks. Run T165.
- [X] T171 Create `src/AkmlSql.Engine/Handlers/Team/BackupHandler.cs` (257), with `status`, `setPassphrase` (through
  `BackupKeyStore`), `setFolder`, `backupNow`, `list` and `download`. Register it.
- [X] T172 Implement `src/AkmlSql.Engine/Team/Backup/RestoreOperation.cs` and the `restore` verb in
  `src/AkmlSql.Engine/Team/Support/TeamSupportCommand.cs`, per storage-and-backup.md §5. Run T166.
- [X] T173 Implement the browser side of backups in `src/AkmlSql.Web/`:
  - `src/AkmlSql.Web/Pages/Admin/AdminBackups.razor`, including the lost-passphrase note `admin-backup-passphrase-note`
    (FR-006b);
  - the failure banner in `src/AkmlSql.Web/Shared/Admin/AdminPage.razor`;
  - `downloadBytes(name, chunks)` in `src/AkmlSql.Web/wwwroot/js/akml-download.js`;
  - the backup methods in `ITeamAdminClient`.

  Run T167.
- [X] T174 Run T168. Record V25 and SC-013 in `specs/048-web-user-management/baseline.md`.

**Checkpoint**: backups run daily and on demand, failures are visible, and a restore on new hardware brings everything
back.

---

## Phase 12: Polish & cross-cutting concerns

- [X] T175 [P] Create the public topic `doc/topics/team-mode.md`, covering:
  - turning Team mode on and off;
  - users, roles and the permission list;
  - statement permissions, with the FR-024 guardrail note;
  - shared connections, with read-only login advice;
  - saved queries and shared folders;
  - history, and administrator visibility;
  - the audit log;
  - backups, restore and moving to a new server;
  - every support tool command;
  - separating users in the browser, with its limits;
  - troubleshooting: lockout, a forgotten owner password, "Sign in required".

  The docs site picks it up from `doc/` (spec 034).
- [X] T176 [P] Update `doc/topics/sql-history.md` (Team mode and administrator review), `doc/topics/connecting.md`
  (shared and personal connections; Windows authentication from another computer), `doc/topics/browser-setup.md`
  (signing in) and `doc/topics/troubleshooting.md`.
- [X] T177 [P] Update `doc/ipc-api.md`: messages 231–277 with their keys, the changed keys on existing messages,
  `sign_in_required`, the close codes and `AccountNotice`.
- [X] T178 [P] Update the architecture and operations docs in `doc/`.
  - **`doc/architecture.md`:** the Team mode component map, sign-in and request flows, the store layout.
  - **`doc/configuration.md`:** the Team store, the policy defaults and ranges, no new `config.json` keys.
  - **`doc/deployment.md`:** the support tool (changes applied by the running engine; only `restore` restarts the
    service), backups, restore and moving servers, uninstall keeping the store, and the `teamMode` field the engine
    keeps in `akml-engine.json`.
  - **`doc/m3-security.md`:** the threat model — accounts, sessions, the access guard, session ownership, the secret
    key hierarchy, DPAPI `LocalMachine` scope, browser separation limits, `AKML_TEST_PEERS_ARE_REMOTE` as
    restrict-only.
- [X] T179 Update `CLAUDE.md` and `doc/progress.md`.
  - **`CLAUDE.md`:** a Team mode summary in the "Latest merged work" style. Build Gotchas for:
    - the `TeamAccessMap` and `ISessionScoped` ratchets;
    - sandbox Team engines through `team on --config`;
    - `AKML_TEST_PEERS_ARE_REMOTE`;
    - Team handlers listed in `ExpectedUnwired` for the desktop composition;
    - the existing `akml-engine.json` bullet: the engine keeps `teamMode` in it, and setup keeps the field.
  - **`doc/progress.md`:** the spec 048 table and the follow-ups — a per-user library quota, Argon2id, Windows/AD
    sign-in, two-step verification.
- [X] T180 Extend `tests/AkmlSql.Web.E2E.Tests/AxeAccessibilityTests.cs` with these routes, in all three themes, with
  zero violations:
  - the sign-in page (Team sandbox, signed out) and change password;
  - `/saved-queries`;
  - `/admin/users`, `/admin/roles`, `/admin/connections`, `/admin/folders`, `/admin/activity`, `/admin/backups`,
    `/admin/security`, `/admin/team-mode`;
  - `/settings/account` and `/settings/team`.
- [X] T181 [P] Create `tests/AkmlSql.Engine.Tests/Team/TeamLoadTests.cs` (`[Trait("Category","TeamLoad")]`).
  - 50 signed-in WebSocket clients run `SELECT 1` loops against the PostgreSQL test server
    (`AKML_PG_TEST_CONNECTION`) or the local SQL Server.
  - Measure p95 of sign-in and of opening a saved query; both must be at most 2 s (SC-008).
- [X] T182 [P] Create `tests/AkmlSql.E2E.Tests/Engine/PublishedEngineTeamVerbTests.cs`
  (`[Trait("Category","PublishedCli")]`). Publish `src/AkmlSql.Engine` (Release, win-x64) to a temporary folder, then
  run `AkmlSql.Engine.exe team status --config <temp config>`: exit 0, and state `never`.
- [X] T183 Update the installer: two summary lines in `src/AkmlSql.Installer/web-installer.iss`, and `teamMode` kept by
  `src/AkmlSql.Installer/web-engine-manifest.ps1` (FR-003, ipc-team.md §2.4).
  - **Install summary:** "Team mode: off. Turn it on from Settings › Team mode in a browser on this computer, or with
    AkmlSql.Engine.exe team on."
  - **Uninstall summary:** name the Team store folder as kept machine data.

  - **Page manifest:** when `web-engine-manifest.ps1` rewrites `akml-engine.json` and the existing file has a boolean
    `teamMode`, it keeps that value. Add a case to `tests/AkmlSql.Installer.Tests/EngineManifestScriptTests.cs`: an
    existing `teamMode: true` survives a rewrite; a file without it is written as before.

  Adjust `tests/AkmlSql.Installer.Tests` where a summary test asserts the exact text.
- [X] T184 Add the registration ratchet to `tests/AkmlSql.Engine.Tests/Team/TeamAccessMapRatchetTests.cs`: every Team
  request type (231–275) is registered in a web-mode composition. Confirm that the desktop composition lists exactly
  the Team-only types in `ExpectedUnwired`, and nothing else from this spec.
- [X] T185 Run the regression check for SC-010 and record it in `specs/048-web-user-management/baseline.md`.
  - **Constitution II gate:**
    1. `"$MSBUILD" AKML-SQL.slnx -t:Restore -v:quiet`;
    2. one pass of `"$MSBUILD" AKML-SQL.slnx -t:Build -p:Configuration=Release -m -v:minimal`, which also compiles
       the SSMS extension against the changed Core DTOs (FR-053);
    3. `powershell -ExecutionPolicy Bypass -File scripts/generate-theme-css.ps1 -CheckOnly -RepoRoot <repo>` (the script's
       `$PSScriptRoot` default is empty when it is run this way; see baseline.md T002), and the same with
       `-OutputFolder src/AkmlSql.Site/wwwroot/css/themes` for the site.
  - **Suites:**
    - the Core, Engine, PostgreSQL and Web suites;
    - `tests/AkmlSql.Shell.Shared.Tests` (the SSMS shell);
    - the JS tests;
    - the parity and completion corpora;
    - every pre-existing `tests/AkmlSql.Web.E2E.Tests` class with Team mode never on.
  - **Record** the counts against T003 in `specs/048-web-user-management/baseline.md`.
  - **A new failure** that is not one of T003's known reds is a regression to fix before the feature is done.
- [X] T186 Record the timed acceptance for SC-001, SC-002, SC-005, SC-007, SC-008 and SC-011 in the Timings table of
  `specs/048-web-user-management/baseline.md`, from T072, T085, T163 and T181.
- [X] T187 Record the manual checks in `specs/048-web-user-management/baseline.md`.
  - **V24:** two computers, LAN mode over HTTPS. Sign in from the other computer; Settings › Team mode cannot be
    turned on or off from there.
  - **SC-012:** the hallway study plan, with ten first-time administrators creating a user, assigning a role and
    granting a connection. Mark it pending participants until it is run.
- [X] T188 Final validation, recorded in `specs/048-web-user-management/baseline.md`.
  1. Run quickstart.md §4 V1–V26 end to end and fill every row of `baseline.md`.
  2. Re-check the constitution gates of plan.md.
  3. Update the notes in `specs/048-web-user-management/checklists/requirements.md`.
  4. Original delivery: leave changes uncommitted. Superseded by the owner's later explicit instruction to commit,
     push and open a PR if none exists. Physical V24 and SC-012 remain recorded as pending equipment/participants;
     deeper installed SSMS checks and optional environment checks retain their stated limits in the baseline.

---

## Dependencies & execution order

### Phase dependencies

- **Setup (Phase 1)** has no dependencies.
- **Foundational (Phase 2)** depends on Setup and **blocks every story**.
- **US1 (Phase 3)** depends on Foundational. It is the base of every Team-mode scenario: signing in exists only after
  US1.
- **US2 (Phase 4)** depends on Foundational. Its single-user part, Team mode never on, is independent of US1. Its
  Team-mode isolation checks (V13) need US1.
- **US3, US4, US5, US6, US7, US8 and Backups** each depend on US1, for accounts and sessions.
  - **US6** also depends on US2 (it extends the library).
  - **US5** extends the guard of US4 (T126 changes `StatementGuard`), so do US4 before US5.
  - **US7** completes audit calls that US1–US6 already make through `IAuditLog`. It can run any time after US1, but
    its catalogue test T143 needs the events of every finished story. Run T143 last, or extend it as stories land.
  - **Backups** need US1 (`BackupKeyStore`, TeamEnable) and are best done after US7, so `backup.*` entries are real.
- **Polish (Phase 12)** depends on every phase the release includes.

### Interim states to know about

- **Personal connections:** until US5, Team users may make them without `connections.personal`. US4's E2E users
  therefore carry a custom role with `connections.personal`, so the test keeps passing after US5 (T102).
- **Styles and snippets:** until US8, Team users share the engine's classic style and snippet folders. US8 makes
  them per user.
- **Audit:** until US7, `IAuditLog` is `NullAuditLog`, so events are emitted but not stored.
- **Linked connections in the library:** until US5, a saved query links only the user's own connection, as
  `personal:{id}` of one of the browser's saved connections (in Team mode the signed-in user's own browser data).
  `LibraryStore.ConnectionUsable` counts such a link as usable and the browser checks it still holds the saved
  connection; a `shared:{id}` link counts as unusable. US5 replaces the check with the grants and moves personal
  connections to the engine (T131).

### Within each phase

- Tests are written first and fail for the stated reason, then the implementation follows.
- Stores come before services, services before handlers and registration, and engine work before the browser.
- Every phase ends with its E2E run and the `baseline.md` record.

### Shared files (no [P] between tasks that touch them)

| File | Tasks |
| --- | --- |
| `src/AkmlSql.Engine/EngineHandlerRegistry.cs` | T032, T059–T061, T079, T091, T123, T138, T149, T157–T159, T171 |
| `src/AkmlSql.Engine/Execution/ExecuteQueryHandler.cs` | T032, T106, T148 |
| `src/AkmlSql.Engine/Team/TeamUserDeletion.cs` | T057, T079, T127, T138, T159 |
| `src/AkmlSql.Engine/Team/TeamActivation.cs` | T057, T092, T159 |
| `src/AkmlSql.Engine/Team/Statements/StatementGuard.cs` | T105, T126 |
| `src/AkmlSql.Engine/Handlers/Team/LibraryHandlers.cs` | T079, T138 |
| `src/AkmlSql.Engine/Handlers/Team/ContentHandlers.cs` | T157, T159 |
| `src/AkmlSql.Web/Services/ITeamAdminClient.cs` | T065, T109, T130, T150, T173 |
| `src/AkmlSql.Web/Shared/ResultSetGrid.razor` | T111, T131 |

## Parallel opportunities

```text
Phase 2 (contracts):  T006, T007, T008, T009, T010 together; then T014, T015, T016 together.
Phase 2 (engine):     T018 and T021 alongside T017/T019/T020; T022 and T026 independent.
US1 tests:            T040–T048 together (different files).
US1 implementation:   T051 and T052 together; T064 and T065 together (web), while the engine handlers proceed.
US2:                  T073–T076 together; T080 and T081 together.
US4:                  T095–T101 together; T104 (PostgreSQL classifier) alongside T103.
US5:                  T113–T119 together; T128 alongside the engine tasks T121–T127.
US7:                  T141–T145 together.
US8:                  T152–T155 together; T160, then T161 (it pushes through T160's sync).
Backups:              T164–T167 together.
Polish:               T175–T178, T181 and T182 together.
```

## Implementation strategy

### MVP (P1)

1. Phase 1 (Setup), then Phase 2 (Foundational): stop and check that the T003 suites are still green.
2. **US1**: Team mode, accounts, sessions, the support tool and the administration of users. Validate V1–V11.
3. **US2**: the saved-queries library, for each user and for the owner. Validate V12–V13.
4. **US3**: per-user history and review. Validate V14.

This P1 set is a releasable MVP: a team server where people sign in, keep their own queries and history, and
administrators manage accounts.

### Incremental delivery after the MVP

1. **US4** (roles and statement permissions), then **US5** (shared connections), the P2 security core.
2. **US6** (shared folders), **US7** (audit) and **US8** (follow the user), P3.
3. **Backups**, then **Polish**: docs, axe routes, load and timing, the regression check and the manual rows.

Each phase ends at a checkpoint with its quickstart rows recorded, so work can stop at any checkpoint with a coherent,
tested product.
