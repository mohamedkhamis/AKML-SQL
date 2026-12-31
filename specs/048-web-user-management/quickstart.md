# Quickstart: Team Mode — Users, Roles and Saved Queries

**Feature**: [spec.md](./spec.md) · **Plan**: [plan.md](./plan.md) · The validation scenarios in §4 are the
acceptance gate for "done" (constitution, Development Workflow).

## 1. Build

```bash
MSBUILD="/c/Program Files/Microsoft Visual Studio/18/Enterprise/MSBuild/Current/Bin/MSBuild.exe"
"$MSBUILD" AKML-SQL.slnx -t:Restore -v:quiet
"$MSBUILD" AKML-SQL.slnx -t:Build -p:Configuration=Release -m -v:minimal

# Browser tests need DEBUG builds of the web app and the engine (CLAUDE.md, Build Gotchas)
dotnet build src/AkmlSql.Web/AkmlSql.Web.csproj -c Debug
dotnet build src/AkmlSql.Engine/AkmlSql.Engine.csproj -c Debug
```

## 2. A Team-mode sandbox by hand

Use a copy of the Debug engine, as CLAUDE.md describes for browser checks: robocopy
`src/AkmlSql.Engine/bin/Debug/net10.0/win-x64` to the scratchpad.

```powershell
$root = "<scratch>\team-sandbox"
# engine-config.json: {"configVersion":1,"bridge":{"enabled":true,"bindAddress":"127.0.0.1","port":47391,"webRoot":"","tokenStorePath":"$root\\tokens.json","tokenTtlDays":1}}

# Turn Team mode on (the support tool; the password, then the backup passphrase, on standard input).
# A sandbox store needs no elevation; on an installed server, run the tool from an elevated prompt.
"Owner-Passw0rd-123`nBackup-Passphrase-456" | & "<copy>\AkmlSql.Engine.exe" team on --owner owner --display "Team Owner" --config "$root\engine-config.json"

# Run the engine (redirect output, or it blocks on a full pipe)
$env:AKML_APP_DATA_ROOT = $root
& "<copy>\AkmlSql.Engine.exe" --web --config "$root\engine-config.json" > "$root\out.txt" 2> "$root\err.txt"

dotnet run --project src/AkmlSql.Web/AkmlSql.Web.csproj --no-build -c Debug --no-launch-profile --urls http://localhost:5000
```

Open `http://localhost:5000`. The sign-in page appears: sign in as `owner`. The Team store is
`$root\team\` (`team status --config …` prints it).

Live connection checks use SQL Server on `localhost:1433` (Northwind_AutoTest) and PostgreSQL through
`scripts/pg-test-server.ps1 -Action Start` (localhost:55432, postgres/akml).

## 3. Tests per story

| Story | Command | What it proves |
| --- | --- | --- |
| Foundation | `dotnet test tests/AkmlSql.Core.Tests --filter "FullyQualifiedName~TeamMessagesRoundTripTests\|FullyQualifiedName~SessionScopedRatchetTests\|FullyQualifiedName~TeamPermissionsTests"` and `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~TeamStoreTests\|FullyQualifiedName~TeamSecretVaultTests\|FullyQualifiedName~TeamAccessMapRatchetTests\|FullyQualifiedName~AccessGuardTests\|FullyQualifiedName~SessionOwnershipTests\|FullyQualifiedName~TeamGateTests\|FullyQualifiedName~BridgeConnectionPrincipalTests\|FullyQualifiedName~LocalAddressesTests"` | store schema and laziness; master key and AES-GCM; `TeamAccessMap` covers every registered type (ratchet); `ISessionScoped` ratchet; the transport gate; session ownership |
| US1 | `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~Team.Accounts\|FullyQualifiedName~Team.Sessions\|FullyQualifiedName~TeamModeServiceTests\|FullyQualifiedName~AccountHandlersTests\|FullyQualifiedName~UserAdminHandlerTests\|FullyQualifiedName~TeamPolicyHandlerTests\|FullyQualifiedName~TeamHandshakeEndToEndTests\|FullyQualifiedName~TeamSupportCommandTests"` | hashing and policy; lockout and throttle; sessions (idle, max, restart, revoke ≤ 5 s); enable and disable; administration handlers; the support verbs |
| US1 (web) | `dotnet test tests/AkmlSql.Web.Tests --filter "FullyQualifiedName~Team"` and `node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"` | gate rendering; sign-in and change-password pages; account menu; per-user database routing |
| US2 | `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~LibraryStoreTests\|FullyQualifiedName~LibraryScaleTests\|FullyQualifiedName~LibraryHandlersTests"` | folders, versions (100 cap), conflicts, recycle (30 days), FTS, import limits, ownership; 5,000 queries searched in ≤ 1 s |
| US3 | `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~HistorySchemaV5Tests\|FullyQualifiedName~TeamHistoryTests"` | v5 migration; stamping; ownership of every action; administrator review read-only; activation copy |
| US4 | `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~Team.Statements\|FullyQualifiedName~RoleAdminHandlerTests\|FullyQualifiedName~PermissionChangeTests"` and `dotnet test tests/AkmlSql.PostgreSql.Tests --filter "Category=StatementClasses"` | the corpus at 100% (SC-004); a refusal runs nothing; grid and redaction gating; roles |
| US5 | `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~Team.Connections"` | grants and levels; allowed databases; the browser string ignored for shared connections; Windows-authentication rules; PostgreSQL read-only sessions; revoke disconnects |
| US6 | `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~SharedFolderAccessTests\|FullyQualifiedName~FolderGrantsHandlerTests"` | folder grants and inheritance; owner transfer |
| US7 | `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~Team.Audit"` | catalogue; started → final outcome; 64 KB cap; retention; no secrets (SC-006 scan) |
| US8 | `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~Team.Content"` and `dotnet test tests/AkmlSql.Web.Tests --filter "FullyQualifiedName~PreferencesSyncTests\|FullyQualifiedName~LegacyImportTests"` | envelope subset; per-user styles and snippets; publish rules; legacy import once |
| Backups | `dotnet test tests/AkmlSql.Engine.Tests --filter "FullyQualifiedName~Team.Backup"` | format round trip; tamper, truncation and wrong passphrase fail; restore into an empty folder with another master-key protector (SC-013); schedule and keep-14 |
| Browser (all stories) | `powershell -ExecutionPolicy Bypass -File scripts/run-playwright.ps1` (runs serially; the Team classes start `SandboxEngine.StartTeamAsync`) | §4 scenarios V1–V24 |
| Load (opt-in) | `dotnet test tests/AkmlSql.Engine.Tests --filter "Category=TeamLoad"` with `AKML_PG_TEST_CONNECTION` or a local SQL Server | SC-008: 50 users; sign-in and open saved query p95 ≤ 2 s |

**Regression gates that must stay green**, run unchanged:

- the whole Engine, Web and Core suites;
- the parity and completion corpora;
- `AxeAccessibilityTests`, extended with the new routes;
- every existing E2E class with Team mode never turned on (SC-010).

## 4. Validation scenarios (acceptance gate)

Run these in the browser against the sandbox of §2, or through the Playwright classes named. "Remote" means the
`ILocalAddresses` test seam reports the browser as on another computer. V24 is the one real two-computer check.

| # | Scenario | Expected | Spec |
| --- | --- | --- | --- |
| V1 | Fresh sandbox, Team mode never on: open the app | The workspace appears as before; Settings › Team mode shows the turn-on form (on the server). A remote browser sees `team-enable-unavailable`. | US1-1, FR-001, FR-002, SC-010 |
| V2 | Turn on Team mode from the form with a paired second browser open | The owner is created; the second browser is disconnected and shows the sign-in page with "Team mode was turned on for this AKML server, …" (`signin-reason`), also after a reload; the enabling browser reloads signed in as the owner | US1-2, FR-002, FR-003 |
| V3 | Signed out: try `/`, `/settings`, `/history`, `/admin` | Only the sign-in page; the editor, formatter and settings never mount. The page-manifest case (`teamMode: true` while the engine is unreachable, for a browser that has never reached the server) is covered by the gate tests (T047). | US1-11, FR-003 |
| V4 | Create user `ana` (Analyst) with a temporary password; sign in as ana | Forced to the change-password page; the policy enforced (too short, contains the username, a common password); then the workspace and the first-sign-in notice | US1-3, FR-008, FR-009, FR-044 |
| V5 | Five wrong passwords for `ana` | Locked; the sign-in message never says why; the audit log has `sign_in failed / locked`; an administrator unlocks | US1-4, FR-011 |
| V6 | ana runs a 60-second query; the owner disables ana | Within 5 s ana's browser shows the sign-in page with the reason and the query is cancelled on the server | US1-5, FR-013, SC-005 |
| V7 | ana opens two tabs with unsaved text; the owner uses "Sign out everywhere" on ana; ana signs in again | ana's browser shows the sign-in page with the reason; after sign-in her tabs and unsaved text are back. Idle and maximum expiry are proven by `TeamSessionsTests` (T042), not by waiting in the browser. | US1-6, FR-012 |
| V8 | ana signs out; `ben` signs in on the same browser | None of ana's tabs, text, connections or settings are visible to ben; "Sign out and remove this browser's data" for ana deletes her browser database | US1-7, FR-018, SC-003 |
| V9 | Try to disable, delete or demote the only administrator | Refused with the reason | US1-8, FR-015 |
| V10 | `team reset-password --user owner`; then `team unlock`, `team off` | A temporary password is printed and works once; the unlock works; off ends all sessions and the PIN returns (LAN). The running engine applies each change within 5 s, with no service restart. | US1-9, FR-004, FR-006 |
| V11 | Restart the engine while ana is signed in | ana stays signed in after the browser reconnects | US1-10, FR-016 |
| V12 | ana saves a query to My queries, edits, saves, compares versions, restores one, deletes, then restores from Recently deleted, then imports 3 `.sql` files | Each works as in US2; the tab is linked and Ctrl+S saves back | US2-1…6, US2-9 |
| V13 | ben searches the library; tries ana's query by id; the owner reviews ana's library | ben sees nothing and `notFound`; the owner opens it read-only and the audit log has `review.query` | US2-7, US2-8, FR-041 |
| V14 | ana and ben run statements; ben opens History; the owner picks ana in History | Each sees only their own; the notice shows for ben; the owner sees ana's read-only | US3-1…5, FR-042–FR-045 |
| V15 | ana (Analyst) runs `SELECT …; SELECT …; UPDATE …;` | Nothing runs; the Messages tab lists line 3 UPDATE needing "Run data-change statements" | US4-1, US4-2, FR-022 |
| V16 | ana runs `EXEC dbo.MonthlyReport`; give ana a custom role with read and run procedures; run it again; then `GRANT …` | Refused, then runs, then GRANT refused as administration | US4-5, FR-022 |
| V17 | Change ana's role while she is signed in | Her next action follows the new permissions; the AI dock appears or disappears without a reload | US4-6, US4-8, FR-021, FR-025 |
| V18 | The owner creates shared connection "Northwind RO" (SQL login), grants Developer "read only"; ben (Developer) runs UPDATE on it | Refused on that connection, allowed on a "full" connection; the browser never receives the password (DevTools and IndexedDB checked) | US5-1, US5-3, FR-028, FR-029 |
| V19 | Revoke ben's grant while he is connected | His tab disconnects within 5 s with the reason; the connection disappears from his list | US5-7, FR-030 |
| V20 | Remote ben tries a personal Windows-authentication connection to `localhost` | Refused with the FR-032 text; the owner on the server can make one; it signs in as the Windows user | US5-4, FR-032 |
| V21 | Create shared folder "Reports"; view to Analyst, edit to ben; ana and ben edit the same query at once | ana can run and copy, not save; ben's second save gets the conflict dialog; versions show who saved | US6-1…5, FR-038, FR-040 |
| V22 | Perform every event in the audit catalogue; export the last hour | Exactly one entry each; the export contains exactly the filtered rows and is labelled personal data; no secret appears anywhere (scan) | US7-1…5, FR-046–FR-049, SC-006, SC-009 |
| V23 | ana changes theme and font, saves a style and a snippet in browser 1; signs in on browser 2; the owner publishes a team style; on a browser with pre-Team data, the first sign-in | Applied in browser 2 within 5 s; the team style is selectable but not editable by ana; the import offer appears once | US8-1…3, FR-050–FR-052, SC-011 |
| V24 | **Manual, two computers**: the server in LAN mode (HTTPS) with Team mode on; sign in from another computer; try Settings › Team mode there | Sign-in works over HTTPS only; the remote browser cannot turn Team mode on or off | FR-002, FR-017 |
| V25 | Back up now, download, `team restore` the file into a fresh sandbox with another master-key protector | 100% of accounts, roles, grants, queries, history and audit; shared connections work without re-entering passwords; users sign in with their passwords; the restore is the first audit entry | FR-006a–FR-006d, SC-013 |
| V26 | Timed checks | SC-001 (≤ 5 min), SC-002 (≤ 2 min), SC-007 (≤ 1 s), SC-008 (p95 ≤ 2 s) recorded in `baseline.md` | SC-001, SC-002, SC-007, SC-008 |

SC-012 (the hallway test with 10 first-time administrators) is run with participants and recorded in `baseline.md`,
as spec 041 recorded its hallway study.
