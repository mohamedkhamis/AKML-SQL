# Baseline and evidence: Team Mode (spec 048)

What was observed before and after each change. Validation rows are copied from [quickstart.md](./quickstart.md)
§4; the acceptance gate is every row reading **Pass** (or an explained **Not Run** for the manual rows).

## Build and regression baseline (T002, T003)

| Check | Result (date) | Notes |
| --- | --- | --- |
| MSBuild restore + one-pass Release build of `AKML-SQL.slnx` | Green, 0 errors (2026-11-25) | MSBuild 18 Insiders (`C:\Program Files\Microsoft Visual Studio\18\Insiders\MSBuild\Current\Bin\MSBuild.exe`; the Enterprise path in CLAUDE.md does not exist on this machine). Warnings only (MSB3270 architecture mismatch on test references, pre-existing). |
| `scripts/generate-theme-css.ps1 -CheckOnly` | Green (2026-11-25) for the web and the site theme folders | Run with an explicit `-RepoRoot` (from Git Bash, `$PSScriptRoot` is empty in the param default). |
| Debug builds of `AkmlSql.Web` and `AkmlSql.Engine` | Engine green; **Web failed in the snapshot** (2026-11-25) | The T003 suites ran in a `git archive HEAD` (49b7f1a9) snapshot under the session scratchpad, so the baseline is not touched by the feature's edits. Two projects did not build there for a reason of the location, not the code: "Could not find a part of the path" for `AkmlSql.Web`'s `obj\…\tmp-webcil\…` and `AkmlSql.Installer.Tests`' generated editorconfig (the scratchpad path is long enough to pass MAX_PATH). The same projects build in the working tree. |

| Suite | Passed | Failed | Skipped | Known pre-existing reds |
| --- | --- | --- | --- | --- |
| `tests/AkmlSql.Core.Tests` | 1643 | 0 | 3 | |
| `tests/AkmlSql.Engine.Tests` | 2777 | 1 | 132 | The one failure is `StaticWebResponderCspTests.Every_composed_Debug_and_existing_Release_bundle_extension_has_a_contract_mapping` ("Build AkmlSql.Web Debug before the extension coverage check"): the snapshot had no Debug web build (above). Known elsewhere: `PerformanceBaselineTests` drift; `QuerySessionStoreTests.Concurrent_creation_with_same_key_returns_one_session` (intermittent). |
| `tests/AkmlSql.PostgreSql.Tests` | Not run | | | The test DLL was not built in the snapshot (the path failure above). |
| `tests/AkmlSql.Web.Tests` | Not run | | | The test DLL was not built in the snapshot (the path failure above). Known: `NotificationHostTests` (load-sensitive). |
| JS (`node --test "tests/AkmlSql.Web.Tests/js/*.test.mjs"`) | 321 | 0 | 0 | |
| `tests/AkmlSql.Shell.Shared.Tests` | 1129 | 0 | 0 | Known: `AiChatPanelCopyButtonTests` (load-sensitive, clipboard). |
| `tests/AkmlSql.Web.E2E.Tests` (serial) | 7 | 13 | 232 | 4 h 5 min. Without a Debug web build the fixture served no current app: every failure is a test that drives the running web app or engine (`EngineAutoConnectTests` ×5, `EngineServedWebTests` ×3, `StandaloneQueryCycleTests`, `SecretStorageTests` ×2, `SiteScreenshotTour` ×2, which also needs the deployed site). The 232 skips are the SQL Server, PostgreSQL, sandbox-engine and installer opt-ins. Not a usable baseline for the browser rows: T050/T072 compare against a rerun in the working tree with both Debug builds. |

**Working tree after Phase 2 (2026-11-26), for comparison.** Engine: 2916 passed, 1 failed, 132 skipped — the failure
is `PerformanceBaselineTests.Capture_or_compare_M0_baseline` (FormatRequest p50 over the committed 150 ms; CLAUDE.md
lists it as failing on this machine on an untouched HEAD), and the Debug-web check above passes here. Web: 2356
passed, 0 failed. JS: 338 passed, 0 failed (321 + the 17 new user-database cases).

## Validation (quickstart §4)

| # | Before | After (date, observed) | Result | Evidence |
| --- | --- | --- | --- | --- |
| V1 | Team mode does not exist | 2026-11-26: the workspace and the Live pill as before; Settings › Team mode shows `team-enable-form` on loopback; with `AKML_TEST_PEERS_ARE_REMOTE=1` it shows `team-enable-unavailable` and no form | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V1_*` (2 tests) |
| V2 | — | 2026-11-26: the enabling browser reloads signed in as the owner (`status-account` "Mohamed Khamis"); the second browser shows `signin-page` | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V2_*` |
| V3 | — | 2026-11-26: `/`, `/settings`, `/history`, `/admin` each show only `signin-page` — no nav, editor or status bar; title "AKML SQL — Sign in". The manifest case is `TeamGateTests` (bUnit) | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V3_*`; `tests/AkmlSql.Web.Tests/Team/TeamGateTests.cs` |
| V4 | — | 2026-11-26: a new Analyst signing in with the temporary password lands on `password-change-page`; too short, containing the username and a common password are each refused with the policy text; then the workspace with `first-signin-notice` | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V4_*` |
| V5 | — | 2026-11-26: five wrong passwords lock the account; every failure (the locked one too) reads "The username or password is not correct, or the account cannot sign in now."; an administrator unlocks; the audit reason is covered by `SignInServiceTests` | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V5_*` |
| V6 | — | 2026-11-26: the disabled user's browser shows `signin-page` 1357 ms after the disable. The running-query cancel within the call is covered by `UserAdminHandlerTests` (no SQL Server query in this browser test) | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V6_*` |
| V7 | — | 2026-11-26: "Sign out everywhere" sends the browser to `signin-page`; after signing in again the tab and its unsaved text are back | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V7_*` |
| V8 | — | 2026-11-26: ben on the same browser sees none of ana's text and uses another `AkmlSqlWeb.u.*` database; "Sign out and remove this browser's data" for ana deletes her database | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V8_*` |
| V9 | — | 2026-11-26: disabling the only administrator in Administration › Users is refused with "This is the last active administrator…" shown in place | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V9_*` |
| V10 | — | 2026-11-26: `team reset-password` prints a 16-character temporary password that signs in (change required); `team unlock` and `team off --yes` exit 0; the running engine applies `off` at its poll and the browser returns to the single-user workspace with no service restart | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V10_*`; `TeamSupportCommandTests` |
| V11 | — | 2026-11-26: after `SandboxEngine.RestartAsync` and a reload, ana is still signed in | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamModeTests.cs` `V11_*` |
| V12 | No saved-queries library | 2026-11-26: ana saves from the editor with Ctrl+K, Ctrl+Q (the dialog starts at "SQLQuery1"); the tab takes the name "Daily orders" and the library icon (`doc-library`); after an edit Ctrl+S saves back (version 2, no download); Versions compares 1 and 2 side by side and restores 1 as version 3; Delete moves it to Recently deleted ("removed for good after 30 days") and Restore brings it back; three `.sql` files import ("Imported 3."); search finds one by its text and Open puts it in a linked tab. With Team mode never on, the owner saves, saves back, and after an engine restart finds both versions and opens the query again | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamLibraryTests.cs` `V12_*` (40 s); `SingleUserLibraryTests` (23 s); bUnit `tests/AkmlSql.Web.Tests/Library/*` (48) |
| V13 | — | 2026-11-26: ben's Saved queries shows the notice "Administrators can view your private saved queries." and no review picker; his search for ana's word finds nothing; `Get` of ana's query id answers not found and `Delete` answers `notFound`. The owner picks ana in `library-review-user`, sees the read-only banner and her query with no Delete or New folder, and reads its text; the engine answers `notFound` to the owner's delete of it. The `review.query` audit entry is written by the store (`LibraryStoreTests`); it is stored and visible in the audit log from US7 (the audit seam is `NullAuditLog` until then) | Pass (audit part with US7) | `tests/AkmlSql.Web.E2E.Tests/TeamLibraryTests.cs` `V13_*` (1 m 36 s); `LibraryStoreTests`, `LibraryHandlersTests` |
| V14 | One history shared by every paired browser | 2026-11-26: ana and ben, signed in in two browser contexts, each run a statement on the local SQL Server (tempdb); each History page lists only its own run, and ben's shows "Administrators can view your query history." with no User picker. The owner picks ana in `history-user`, sees the read-only banner and her run with no favourite or Delete, reads its text and can Open it; the engine refuses ben's `ForUserId` search | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamHistoryTests.cs` `V14_*` (2 m 4 s); `tests/AkmlSql.Engine.Tests/History/TeamHistoryTests.cs` (15), `HistorySchemaV5Tests` (3); bUnit `HistoryTeamTests` (6) |
| V15 | — | 2026-11-26: ana (Analyst) runs `SELECT 1; SELECT 2; UPDATE …;` on the local SQL Server: no result set appears, the Messages tab opens with "Line 3: UPDATE needs the \"Run data-change statements\" permission. Nothing in the script was run." and the status bar says "Not run: permission" | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamPermissionsTests.cs` (1 m 25 s, V15–V17 in one run); `StatementGuardTests` (handler: no connection opened) |
| V16 | — | 2026-11-26: `EXEC dbo.MonthlyReport` is refused for "Run procedures"; after a custom role with run.read and run.procedures is added to her account, `EXEC sp_who` runs and shows its result; `GRANT … TO public` is refused for "Run administration statements" | Pass | `TeamPermissionsTests`; `RoleAdminHandlerTests`, `StatementGuardTests` |
| V17 | — | 2026-11-26: while ana is signed in, her roles are changed to one without ai.use and run.procedures: the AI button disappears without a reload and her next `EXEC` is refused; back to Analyst, the AI button returns | Pass | `TeamPermissionsTests`; `PermissionChangeTests`, bUnit `AiPermissionGatingTests`, `GridReadOnlyTests` |
| V18 | — | 2026-11-26: the owner shares "Warehouse" (PostgreSQL on the local test server, a login made for the run with its own password) and "Local SQL" (SQL Server, the AKML server's Windows account) with the Analyst role; ana picks them from "Shared with you" (no credential fields), runs `SELECT current_user` (the shared login) and `SELECT DB_NAME()` (tempdb). 69 WebSocket frames and 138,872 characters of IndexedDB (every store of every database) hold no trace of the password | Pass | `tests/AkmlSql.Web.E2E.Tests/TeamConnectionsTests.cs` (V18 and V19 in one run, 40 s); `SharedConnectionStoreTests`, `TeamConnectionFlowTests` (no DTO, list or audit entry carries it) |
| V19 | — | 2026-11-26: while ana is connected to Warehouse, the owner removes the Analyst grant: her tab shows "Your access to Warehouse was removed." after 103 ms and is disconnected | Pass | `TeamConnectionsTests`; `GrantRevokeTests` (grant removed, connection deleted, role taken away: disconnected within the call) |
| V20 | A remote paired browser signs in to a local SQL Server as the engine's account | 2026-11-26, every browser counted as remote: a Developer's `TestSqlConnection` with Integrated Security to localhost is refused with "Windows authentication from another computer is available only through a connection your administrator shares."; the Connect dialog disables Windows authentication with the same words | Pass | `TeamConnectionsTests` (34 s); `TeamWindowsAuthRulesTests` (the matrix, `SqlOpen` never falls back to the engine's account) |
| V21 | — | | | |
| V22 | — | | | |
| V23 | Settings, styles and snippets live in each browser | | | |
| V24 | Manual (two computers) | | | |
| V25 | — | | | |
| V26 | — | | | |

### Measurements (T072, 2026-11-26)

| Criterion | Target | Measured | Notes |
| --- | --- | --- | --- |
| SC-001 | under 5 minutes | 6.7 s | From the Turn on click to the owner signed in, in the browser test (machine time; the human part of the 5 minutes is filling the form). |
| SC-002 | under 2 minutes | 15.5 s | First sign-in, three refused password attempts and the accepted change. The "first query on a granted connection" part lands with shared connections (US3). |
| SC-005 | within 5 seconds | 1.36 s | Disable to the browser's sign-in page. Ending the engine sessions and cancelling the running query happen inside the disable call (`UserAdminHandlerTests`). |
| SC-007 | within 1 second | 50 ms | T085: a search through the `Library` handler over 5,000 saved queries of 5–120 lines (4,928 matches, first 50 returned), after one warm-up search (`LibraryScaleTests`). |

**Load-sensitive on this machine (not a regression).** `HistoryScaleTests` (`A_free_text_search_…`, `A_grouped_page_…`, 250 ms
budgets) failed once in the full working-tree engine run of 2026-11-26 and alternated pass/fail when rerun alone. The untouched
HEAD snapshot does the same (one of three runs failed both, 355 ms and 438 ms), with Defender (`MsMpEng`) busy. No history
code has changed in this feature so far.

**Working tree after US1's engine and web work (2026-11-26).** Engine 3102 passed, 2 failed (`PerformanceBaselineTests`, known;
`HistoryScaleTests`, above), 132 skipped. Web 2417 passed, 0 failed. JS 339 passed, 0 failed.

**Working tree after US2 and US3 (2026-11-26).** Engine 3153 passed, 3 failed, 132 skipped: `PerformanceBaselineTests` (known;
it alone ran 44 minutes) and both `HistoryScaleTests` budgets. Rerun alone, the working tree measured 305–548 ms and the
committed HEAD `2b26cc9b` (a separate worktree, before the US3 changes) 469–645 ms against the 250 ms budget, so the
history scoping is not the cause. Web 2471 passed, 0 failed. JS 339 passed, 0 failed.

**Working tree after US4 (2026-11-26).** Engine 3203 passed, 2 failed (both `HistoryScaleTests` budgets, as above), 132
skipped, run without `PerformanceBaselineTests`. PostgreSQL 2282 passed. Web 2491 passed, 0 failed.

## Ratchets

| Ratchet | Before | After |
| --- | --- | --- |
| `TeamAccessMap` covers every registered message type | n/a | Pass (2026-11-26): desktop and web-mode compositions, `TeamAccessMapRatchetTests`; every ✗ row refused over a real bridge, `TeamHandshakeEndToEndTests` |
| Every session-carrying DTO implements `ISessionScoped` | n/a | Pass (2026-11-26): `SessionScopedRatchetTests`; another user's session refused for every scoped typed request, `SessionOwnershipTests` (data-driven) |
| Statement-class corpus, T-SQL | n/a | 100% (2026-11-26): 18 scripts, every statement line and class as expected (`TsqlStatementClassCorpusTests`) |
| Statement-class corpus, PostgreSQL | n/a | 100% (2026-11-26): 11 scripts (`PgStatementClassCorpusTests`, `Category=StatementClasses`) |
| `FormatParityTests` pass count | | |
| `CorpusGateTests` score | | |
| PostgreSQL completion and format corpus gates | | |
| Axe routes with zero violations | 6 routes × 3 themes | |

## Timings

| Criterion | Target | Measured | Source |
| --- | --- | --- | --- |
| SC-001 turn on + create user + remote sign-in | ≤ 5 min | 6.7 s (machine time) | T072 |
| SC-002 first sign-in to first query | ≤ 2 min | 15.5 s (to the workspace; the query part with US5) | T072 |
| SC-005 disable / sign out everywhere / revoke takes effect | ≤ 5 s | 1.36 s (disable) | T072, T117 |
| SC-007 search 5,000 saved queries | ≤ 1 s | 50 ms | T074, T085 |
| SC-008 sign-in and open saved query with 50 users, p95 | ≤ 2 s | | T181 |
| SC-011 settings on a second browser after sign-in | ≤ 5 s | | T156 |

## Fails-before log

| Test | Story | Failure seen before the change |
| --- | --- | --- |

## Manual checks

| Check | Status | Notes |
| --- | --- | --- |
| V24 two computers, LAN mode over HTTPS | Not run | |
| SC-012 hallway study (10 first-time administrators) | Pending participants | |
