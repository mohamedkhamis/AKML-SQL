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
| V21 | Only private libraries; shared writes refused | 2026-11-27: Reports grants view to Analyst and edit to ben through Directory. ana opens the query, runs it through a read-only shared SQL Server connection (tempdb), copies it into My queries, and cannot save back (the view-access reason is shown). While ben has version 1 open, the owner saves version 2; ben gets the conflict with Cancel focused, then saves his text as version 3. Versions name ben and the owner and retain the intervening text. Inherited access, ungranted reads/search, recycle expiry and ownership transfer also pass their engine checks. | Pass | `TeamFoldersTests.V21_*` (95.2 s); `SharedFolderAccessTests`, `FolderGrantsHandlerTests` (35); bUnit `SharedFoldersTests` (12) |
| V22 | Audit events were discarded by NullAuditLog; no search or Activity page | 2026-11-27: security events persist; SQL runs are observable as started before execution, then complete once; PostgreSQL cancellation and restart-unknown pass. Activity filters the last hour, expands detail, labels deleted accounts, exports exactly its filtered rows, and opens read-only History/Saved queries review. | Pass (US7 producers) | `Team/Audit` engine tests; `TeamAuditTests` (89 s), 9 clean axe scans. Backup/restore producers are covered in Phase 11 (T165/T166). |
| V23 | Settings, styles and snippets live in each browser | 2026-11-30: ana saves a dark theme, font size 21, a style and a snippet in browser 1. Browser 2 reads both settings 605 ms after its authenticated handshake and sees the private content. The owner's published style is selectable/read-only; the published snippet expands on Tab. Import copies 5 items with 0 skipped, decline copies none, both decisions persist after reload, and every original global record is unchanged. | Pass (post-authentication sync) | `TeamSyncTests` (3 passed, 181 s), 9 clean axe scans; `browser-1130-verified.trx` |
| V24 | Manual (two computers) | | | |
| V25 | No backup/restore implementation | 2026-11-30: browser failure banner survives navigation, passphrase reset keeps the banner until success, and a >4 MiB archive downloads byte-for-byte through multiple chunks. The real CLI restores it into a second sandbox; existing passwords sign in, and accounts, roles, grants, private/shared queries, history, audit, preferences, snippets and a 5 MiB file are recovered. Three Backups theme scans report zero axe violations. A separate restore with another key protector compares every stored row and decrypts the old shared password. | Pass | `TeamBackupTests.V25_*` (`artifacts/spec048-backups/browser-audit-final.trx`); `RestoreOperationTests` (`engine-final-focused.trx`) |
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

**US6 regression checks (2026-11-27).** Full Release Engine: **3303 passed, 0 failed, 133 prerequisite skips**, with
`PerformanceBaselineTests` and `HistoryScaleTests` excluded as requested (their environmental baseline is recorded
above). All **35** shared-folder access and grant-handler cases passed. Full Debug Web: **2529 passed, 0 failed,
0 skipped**, including **12** `SharedFoldersTests` cases. The Release solution restore/build passed through MSBuild
18 Insiders; both Web and Site theme drift checks passed. No parity or completion corpus was changed. Raw TRX/logs
are local artifacts under `.test-results/spec048-us6/`.

**US6 browser gate (2026-11-27).** Five distinct tests passed with no skips: the two `TeamFoldersTests` cases,
both existing `TeamLibraryTests` cases, and `SingleUserLibraryTests` (private libraries and classic mode still work).
V21 passed in 95.2 s, including real SQL execution. The final accessibility case passed in 54.8 s: **nine zero-violation
axe scans** (Saved queries with a selected shared query, Administration / Shared folders, Who has access, in Light,
Dark and HighContrast), plus Cancel focus, Tab wrapping, Escape and focus restoration in every theme.
The combined run first passed the three regression tests; the two new tests then passed in focused reruns after
the expected refusal alert was explicitly dismissed in the SQL-flow test and the contrast fixes below landed.
TRX files: `us6-browser-final.trx` (the three regression passes), `us6-browser-folders-retry.trx` (V21 pass),
`us6-browser-axe-final.trx` (final accessibility pass). This is a deduplicated result, not a claim that the first run
was green. A final one-pass Release solution build after the UI fixes passed too.

The initial browser attempts inside the tool sandbox could not bind their temporary HttpListener ("The handle is
invalid"). The same isolated-engine tests ran outside that sandbox; no installed service or machine Team store was
changed. No US6 acceptance check remains skipped. The later-story and manual acceptance rows stay pending.

The owner explicitly chose **any administration permission** as full management of all shared folders (2026-11-27),
superseding the original narrower `users.manage` / `team.manage` contract. Private-library review stays read-only.
Directory also stays available to a live shared-root owner after `folders.share` is removed, so they can still edit
that root's grants without gaining permission to create another root. Both decisions are recorded in the contracts.

### US7 evidence (T141–T151, 2026-11-27)

- **SC-006: Pass.** `SecretLeakScanTests` drives real Team enable, user creation, sign-in, password change,
  unknown-name failure, shared SQL credentials and remembered personal credentials. It also derives/reads the backup
  key and mints/validates a pairing bearer. Twelve markers cover the passwords/passphrase, two key encodings, raw
  session/bearer values and the unknown name. Zero occurrences appear in the actual captured structured engine log,
  every audit.db text column, team.db text columns apart from password hashes/encrypted secrets, CSV or captured
  IPC replies. Only the intentional SignInResponse/TeamEnableResponse token field is exempt; the rest of each reply
  is scanned. All stores and logs are temporary.
- **SC-009: Pass for producers through US7.** Exactly-once assertions cover account/session/password actions,
  roles, shared connections/grants, shared folders/grants, policy, Team transitions, implemented support verbs,
  reviews, statement refusal/run, grid apply and export. The 25 audit tests pass with a real local SQL Server:
  a five-second run is visible as started, completes successfully, a timeout is recorded, and a temporary-table
  grid update records one affected row. PostgreSQL cancellation runs without a server; persistence tests simulate
  restart, completion once, UTF-8 caps, all filters, concurrent-insert export paging, review deduplication and retention.
  Phase 11's T165/T166 explicitly own backup.* and support.restore catalogue coverage.
- **Browser: Pass.** `TeamAuditTests.V22_*` drives the current Debug bundles on a sandbox engine. Last-hour/event/user
  filters, row detail, deleted username labels in table/CSV, download and both actual review links pass. Shared-tab-strip
  ArrowRight navigation and all nine axe scans pass (Audit/detail, History, Saved queries × Light, Dark, HighContrast).
  `browser-verified.trx` records 1 passed, 0 skipped/failed; 89 seconds.
- **Web: Pass.** Release suite: 2,536 passed, no failures/skips (`web-release-final.trx`). This includes the selected-tab
  regression and permission-checked deep links. Debug test rebuilding encountered a VS Code-owned test host locking its
  assemblies; it was identified read-only and left running. Release validation uses the freshly built solution outputs.
- **Core: Pass.** 1,738 passed, 3 prerequisite skips, no failures (`core-full-unrestricted.trx`), including every Team DTO
  round trip. The managed sandbox lacks usable DPAPI; the final run has Windows user-profile access and temporary
  credential stores.
- **Engine: Pass.** Final Release suite: 3,328 passed, 133 prerequisite skips, no failures (`engine-final-full.trx`,
  250 seconds). Only the agreed PerformanceBaselineTests and HistoryScaleTests classes are excluded. The 25 audit
  cases pass in this final run, including the real-handler enable/token scan and the updated credentialsReplaced
  expectation. The refactoring timing case passes when the suite runs without concurrent build/browser work.
- **Build/checks: Pass.** Full MSBuild restore and one-pass Release solution build, current Debug Engine/Web builds,
  both theme drift checks (six files) and `git diff --check`. Existing warnings only.

Evidence is in ignored `artifacts/spec048-us7/` (TRX and logs). Tests never target the installed service or its
ProgramData store. Initial missing-audit tests failed 14/15; missing Activity failed 4/4; the execution-hook test
failed with zero run events. The later keyboard test and component assertion reproduced the incorrect literal active-tab
binding before its fix. A disposable test log sink recursion was corrected; its aborted run is not counted as a pass.
An initial broad Engine run had an obsolete passwordReplaced expectation and a 132 ms refactoring timing assertion
under concurrent build/browser load; the expectation now uses credentialsReplaced, matching the sanitizer contract.
The final complete Engine run passes both cases; no additional timing tests were excluded.

### US8 evidence (T152–T163, 2026-11-30)

- **Content/preferences:** all 13 `Team.Content` engine tests pass, covering UTF-8 size limits, last-writer-wins,
  isolation/deletion, principal routing, classic compatibility, the 50-user LRU, publishing permissions and one-time
  activation copies. The 13 new web cases pass in the full Web run, including private built-in overrides, canonical
  active ids, five-section portability, fake-time debounce, counted import and publishing controls.
- **V23/browser:** 3 passed, 0 failed/skipped in 181 seconds (`browser-1130-verified.trx`). Settings and private content
  follow the account; another user selects a read-only team style and expands a team snippet on Tab. Import and
  decline persist after reload and preserve every source record. Snippets, read-only styles and the import dialog
  each report zero axe violations in Light, Dark and HighContrast (9 scans); dialog focus/Tab/Escape also pass.
- **SC-011:** 605 ms from the authenticated Team handshake to visible synchronized theme/font controls. The full
  Debug form submission plus the R19 page reload took 5.223 seconds. The five-second check uses the post-authentication
  interval; this run does not meet five seconds if measured from form submission. Both measurements are retained.
  The test waits for the source theme save and verifies both settings in the server document before browser 2 signs in;
  an earlier forced navigation could interrupt the async save and was corrected in the test.
- **Engine regression:** 3,340 passed, 133 skipped and one held-port startup timeout in the full run (`engine-1130.trx`,
  48 m 05 s). All 13 US8 cases pass there. The existing `EngineHostTests` class then passes 13/13 alone, including
  the failed 20-second process-exit check (`engine-host-1130.trx`, 18 s). No source/test change or extra exclusion was
  used for that retry. Only the agreed PerformanceBaselineTests and HistoryScaleTests classes are excluded.
  All 133 skips are PostgreSQL integration cases requiring `AKML_PG_TEST_CONNECTION`, which was not supplied.
- **Other regressions:** Core 1,741 passed/3 existing skips (`core-1130.trx`); Web 2,549 passed/0 skipped
  (`web-1130.trx`); Formatting 1,951 passed/0 skipped (`formatting-1130.trx`); JavaScript 340 passed/0 skipped
  (`js-full.log`). Core's skips are the existing deferred hardcoded-hex scanner and two absent local-only reference-pack
  checks. The earlier schema-filter render timing failure passes in the final isolated Web run without a test change.
- **Build/checks:** full MSBuild restore and single-pass Release solution build, current Debug Engine/Web builds,
  both theme drift gates and diff whitespace checks pass. Existing compiler/analyzer warnings remain. There is no
  deployment, installed-service change, extra test exclusion, golden regeneration or new Git mutation in US8.

Evidence is in ignored `artifacts/spec048-us8/`. Contract As built notes cover the append-only content fields,
per-user routing, Team-only mutation restrictions, migration and publishing identifiers. Phase 11 backups and
Phase 12 final/manual validation remain open; this entry completes only US8.

## Phase 11 recovery evidence (2026-11-30)

**SC-013 — Pass in isolated stores.** `RestoreOperationTests` uses a different `IKeyProtector` at the destination.
It compares every row of accounts, roles/permissions, memberships, connections/grants, folders/grants, queries/versions
and preferences, every history table and every copied audit event. The stored shared-connection password decrypts,
both users sign in with their old passwords, and all previously live sessions are ended as `restored`. The old folder
is kept, the new key is protected by the destination's protector, and the first new audit entry is `backup.restored`,
followed once by `support.restore`. Wrong phrases, damaged headers/tags and future schemas leave destination files
unchanged; a key-wrapping failure rolls the swap back. This simulates a different machine's DPAPI boundary; the browser
case uses two sandbox engines on this machine and the real CLI/DPAPI. No installed service or real second computer
was used.

Archive tests cover empty, exactly 1 MiB and 1 MiB + 1 bytes; tampered headers/tags, wrong phrases, truncation, missing
final records, chunk reordering, manifest mismatch and unsafe ZIP paths are refused. Service checks cover online
SQLite consistency during writes, 02:00/20-hour eligibility, retention, sticky failure recovery, protected folders,
permissions and bounded downloads. The audit catalogue and secret scan include real backup/download producers.

Fails-before evidence in `artifacts/spec048-backups/`: `archive-before.trx` (5 failed), `service-before.trx` (3 failed),
`restore-before.trx` (5 failed), `web-before.trx` (12 failed) and `js-before.log` (binary helper missing).
`browser-first.trx` found that typing could not enable the passphrase button; `phrase-before.trx` reproduces the
missing input event. The final page checks pass 13/13. Early service inspection used an expired fake-clock session,
and the row comparison assumed all SQLite tables had `rowid`; those test-fixture errors were corrected without
weakening the product assertions. The focused engine run passes 18/18 and the final browser case passes 1/1.

Audit review then added filename/size to restore events and safe error text to failures (`audit-details-before.trx`,
2 failed before correction). A locked older archive exposed the need to distinguish retention cleanup from archive
creation (`retention-before.trx`, 1 failed). A cleanup failure now preserves the new archive and its completed-file
timestamps, records one failed outcome with its metadata, and clears after a successful retry. The never-activated
case found the pre-existing eager Team history directory creation; per-user history now defers it until initialization.
The combined history/audit/retention/isolation checks pass 19/19 (`history-audit-after.trx`).
The latest Debug browser/CLI rerun also passes 1/1 in 65 seconds (`browser-audit-final.trx`) with all three axe scans
still clean. The full Web suite passes 2,562/2,562, and the JavaScript suite passes 341/341 with no skips.

**Final regression/build gate (2026-11-30):** Engine **3,367 passed, 0 failed, 133 skipped** out of 3,500, in
3 m 31 s (`engine-regression-final.trx`). Every skip is a PostgreSQL integration prerequisite: those cases were not
enabled with `AKML_PG_TEST_CONNECTION` for this run. Only the agreed `PerformanceBaselineTests` and
`HistoryScaleTests` classes are excluded. The first full attempt was stopped to correct audit metadata and is not
used as evidence; the final run includes the completed audit, retention and lazy-history fixes. All archive,
service, restore, catalogue and secret-scan cases pass in this final run.

Full MSBuild solution restore and the final one-pass Release build pass (`msbuild-restore.log`,
`solution-build-final.log`), as do current Debug Engine/Web builds, both web/site theme drift checks and whitespace
checks. Existing compiler/analyzer warnings remain. Web evidence is `web-regression.trx`; JavaScript is `js-full.log`.
No golden data was regenerated, no deployment was made, and no installed Team store/service was used. T164–T174
are complete; Phase 12 remains open. The exact default-folder exception, 20-hour scheduled rule, restore status
reset, audit metadata and history initialization behavior are documented in the contracts' As built notes.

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
| SC-011 settings on a second browser after sign-in | ≤ 5 s | 605 ms after authenticated handshake; 5.223 s from submission including reload | T156, 2026-11-30 |

## Fails-before log

| Test | Story | Failure seen before the change |
| --- | --- | --- |
| `SharedFolderAccessTests`, `FolderGrantsHandlerTests` (initial run, 2026-11-26) | US6 | 20 failed, 2 passed: shared roots/queries were absent, creation answered "Shared folders are not available yet", grants were unregistered, shared recycle/transfer/copy were unavailable. |
| `SharedFoldersTests` (initial run, 2026-11-26) | US6 | 6 failed, 1 passed: no shared roots/children, creation or grant actions, and no AdminFolders route. A test-fixture constructor typo was corrected before this behavioral run. |
| `Each_administration_permission…`, `Restoring_a_shared_root_after…` (2026-11-27) | US6 | 5 failed, 2 passed: four administration permissions lacked the owner's chosen full access, and restoring a root after its name was reused produced duplicate names. |
| `An_owner_keeps_the_directory…` (2026-11-27) | US6 | Refused by the access guard after the owner lost folders.share; they could manage existing grants but could no longer populate the picker. |
| `A_refused_copy_keeps…` (2026-11-27) | US6 | No library-error element: the refresh after a refused copy immediately cleared the engine's reason. |
| `Shared_folder_pages_and_grant_dialog…` (2026-11-27) | US6 | Axe found the dark Administration hover link at 4.24:1 and selected-query metadata at 4.05:1 in high contrast. The navigation hover keeps primary text; high-contrast selections use the existing inverse token pair. The first light dialog sample was during its fade: the scan now uses reduced motion, as the existing accessibility gate does, with every contrast rule retained. |

### US8 fails-before evidence (2026-11-28–30)

| Test | Failure observed | Evidence |
| --- | --- | --- |
| `Team.Content` engine tests | 11 failed, 0 passed before preferences/content handlers and principal routing were implemented. | `artifacts/spec048-us8/engine-before.trx` |
| `PreferencesSyncTests`, `LegacyImportTests`, content page tests | Sync/import initially failed 6/6; page groups and publishing failed 4/4. The later profile persistence cases found built-in edits still stored only in that browser. | `web-before3.trx`, `content-pages-before.trx`, `profile-legacy-before.trx` |
| Legacy connection/options, active style and publishing controls | The TLS options were absent; importing Format before its style reported a skipped active identifier; publishing a private style left no Remove from team action when that private name hid the shared copy. | `legacy-options-before.trx`, `publishing-before.trx`, `browser-first.trx` |
| `A_classic_handler_*` (2026-11-30) | Both compatibility cases failed: the new Team restrictions also blocked classic built-in overrides and the existing classic shared-folder delete path. | `classic-before.trx` (2 failed, 0 passed) |
| Browser axe scans | Team snippet groups used an invalid role on `li`; selected badges inherited unreadable text (1.23:1). Read-only Team styles dimmed help text (2.5:1) and their scroll area had no keyboard focus. | `browser-third.trx`, `browser-final.trx`; every contrast rule retained |

## Manual checks

| Check | Status | Notes |
| --- | --- | --- |
| V24 two computers, LAN mode over HTTPS | Not run | |
| SC-012 hallway study (10 first-time administrators) | Pending participants | |
