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
| V22 | Audit events were discarded by NullAuditLog; no search or Activity page | 2026-12-01: security events persist; SQL runs are observable as started before execution, then complete once; PostgreSQL cancellation and restart-unknown pass. Activity filters the last hour, expands detail, labels deleted accounts, exports exactly its filtered rows, and opens read-only History/Saved queries review. Backup/download/restore events and secret scans also pass. | Pass | Full Engine audit/backup/restore tests; `TeamAuditTests` and `TeamBackupTests` in both `browser-full.trx` and `installed-team.trx`; three-theme scans clean. |
| V23 | Settings, styles and snippets live in each browser | 2026-12-01: theme/font settings and private content follow the account. Team style/snippet publishing, read-only selection, Tab expansion, counted import and persistent decline pass. With installed bits, the second browser displays synchronized settings 2,447 ms after submitting sign-in, including reload (627 ms after authentication). | Pass | All three `TeamSyncTests` in `installed-team.trx`; three-theme scans clean. Earlier measurements and import-preservation evidence remain below. |
| V24 | Manual (two computers) | Automated remote-peer restrictions are covered; owner confirmed no second computer on 2026-12-01. | Not Run (equipment) | Requires HTTPS from a second LAN computer; local/remote test seams do not replace this check. |
| V25 | No backup/restore implementation | 2026-11-30: browser failure banner survives navigation, passphrase reset keeps the banner until success, and a >4 MiB archive downloads byte-for-byte through multiple chunks. The real CLI restores it into a second sandbox; existing passwords sign in, and accounts, roles, grants, private/shared queries, history, audit, preferences, snippets and a 5 MiB file are recovered. Three Backups theme scans report zero axe violations. A separate restore with another key protector compares every stored row and decrypts the old shared password. | Pass | `TeamBackupTests.V25_*` (`artifacts/spec048-backups/browser-audit-final.trx`); `RestoreOperationTests` (`engine-final-focused.trx`) |
| V26 | No Team timing evidence | 2026-12-01: SC-001 7.9 s, SC-002 12.0 s, SC-007 50 ms; SC-008 production-cost sign-in/open p95 1,509/491 ms with 50 active query users. | Pass (automated timing) | Timings and load scope below; `browser-full.trx`, `engine-full.trx`; physical/human checks remain separate. |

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

## Phase 12 regression evidence (2026-12-01)

Full MSBuild restore and one-pass Release build passed, including the SSMS extension, after the final source and
test updates. Both theme drift gates pass. Debug Engine/Web prerequisites are rebuilt before browser acceptance.
No golden or threshold was changed. Raw logs and TRX are in ignored `artifacts/spec048-final/`.

| Suite | Passed | Failed | Skipped | Evidence / limits |
| --- | --- | --- | --- | --- |
| Core | 1,741 | 0 | 3 | `core-full.trx`; existing theme/reference-pack skips |
| Engine | 3,492 | 0 | 10 | `engine-full.trx`; only PerformanceBaselineTests and HistoryScaleTests excluded |
| Engine TLS supplement | 10 | 0 | 0 | `pg-tls-final.trx`; supplies the test cluster's root certificate for all ten earlier skips |
| PostgreSQL | 2,282 | 0 | 0 | `postgresql-full.trx`; live temporary server enabled |
| Web | 2,562 | 0 | 0 | `web-full.trx` |
| SSMS shared shell | 1,129 | 0 | 0 | `shell-shared-full.trx`, net472 |
| Formatting | 1,951 | 0 | 0 | `formatting-full.trx` |
| IntelliSense | 26 | 0 | 0 | `intellisense-full.trx` |
| Analysis | 10 | 0 | 0 | `analysis-full.trx` |
| AI | 122 | 0 | 0 | `ai-full.trx` |
| Site | 925 | 0 | 0 | `site-full.trx`, includes documentation ingestion |
| Installer | 152 | 0 | 13 | `installer-final.trx`; destructive install/uninstall VM opt-ins remain skipped |
| CLI / engine E2E | 117 | 0 | 1 | `e2e-verified.trx`; intentionally skipped localhost bearer-revocation case has LAN coverage in the Engine suite |
| JavaScript | 343 | 0 | 0 | `js-final.log`; includes two editor-lifetime cases |
| Browser full pass | 223 | 9 initially | 42 | `browser-full.trx`, 69m56s serial; resolutions below |
| Browser repair classes | 27 | 1 startup race | 0 | `browser-repairs.trx`; all nine original failures resolved; completion startup then got an explicit readiness gate |
| Wildcard / browser keys final | 9 | 0 | 1 | `wildcard-browserkeys-final.trx`; all seven wildcard/column cases and Chromium/Edge DOM keys pass; Firefox cannot launch (`spawn UNKNOWN`) after installing its bundled runtime |
| Installed Team cycle | 27 | 0 | 0 | `installed-team.trx`, 13m23s; published installed bytes, private stores, includes 39 clean Team axe scans |
| Actual installed IIS/service | 14 | 0 | 2 | `installed-classic.trx`, 3m35s; credential and explicit SQL grant opt-ins not supplied |
| Screenshot tours | 5 | 0 | 0 | `capture-tours.trx`, 4m42s; deployed editor, workspace in three themes/two sizes, dark route/dialog walk and connection docs |
| Tab measurement follow-up | 3 | 0 | 0 | `measurements-final.trx`, 75s; explicit `AKML_MEASURE=1`, Debug Web/private Engine/browser stores |

The CLI run additionally exposed an existing race in Formatter's JSON reports: parallel workers added to a shared
List, losing a file (expected 2, actual 1). The collector now uses ConcurrentBag and generates counts and rows from
one snapshot. The report test checks two and 64 input files at parallelism eight, including distinct reported paths.
The full CLI rerun passed. This changes report collection only; formatter output and committed goldens are unchanged.

The full browser run found these further issues. A navigation test still expected five links and nine Settings
sections; it now asserts the specified Saved queries link and Team mode section. The installed reconnect fixture
always dialled LAN/WSS with a PIN even though this machine's engine is loopback-only; it now follows the actual
exposure. The AI test raced Save's automatic activation; it now waits for the first saved agent to become active.
The Debug static-bundle fixture now always answers the SDK's optional hot-reload-settings probe with false,
independent of the SDK's module filename. It retains strict checks for all other missing resources/errors.

The route walk also exposed a real editor lifetime defect: its delayed caret callback could outlive the view,
and JavaScript also disposed a DotNetObjectReference owned by the Blazor component. Disposal now cancels the caret
reporter, removes the instance before destroying the view and leaves reference release to its owner. Two new JS
tests cover cancellation/coalescing; the real route walk passes with zero runtime errors. Column/Tab checks now
wait for the typed document to be persisted and a Phase B snapshot, rather than a fixed 2.5-second sleep. A trace
confirmed that the old keypress sometimes preceded the column snapshot; cold metadata can take the next poll.
The asynchronous readiness probe explicitly awaits the database read. Completion assertions and timing bounds
after readiness remain unchanged.

Every failed case from the initial browser pass has a passing final rerun. The renamed navigation case is
`Navigation_includes_saved_queries_and_the_old_routes_open_their_sections`; the earlier name described the old
five-link layout. The full pass's 42 skips include the separately executed installed cycle and environment/explicit
opt-ins: native Windows keys, Firefox, SQL-login credentials/grant/alias fixtures, large-tab measurements, older
PostgreSQL, alternate service installation, and historical disabled/spike cases. No additional Engine exclusion
was introduced. Chromium and Edge DOM keyboard assertions pass; Firefox's installed bundled runtime still fails
to launch with `spawn UNKNOWN`, so no Firefox pass is claimed. Destructive install/uninstall VM checks remain
outside this owner's in-place upgrade.

The owner continued validation after PR creation. All three opt-in tab measurements pass in the final serial run:
20 connection switches have median/p90/max **100/134/140 ms**; six swaps between the **10,485,668-byte** document
and an empty tab have **112/143/143 ms**. Restoring 20 tabs shows the active editor in **3,175 ms**, with its
connection restored in **3,185 ms**. These are source Debug measurements, separate from installed Release timings.

The initial large-file check failed its default five-second setup assertion, twice in isolation too. Waiting for
the Open-completed notice alone did not fix it. Bounded diagnostics showed one tab at the deadline and the next
screenshot already showed both tabs: New was still flushing pending large-document persistence. The test now
waits up to 30 seconds for that setup tab/name and reports its latency separately (**8,355 ms** in the final run).
The six timed kept-view swaps and all their assertions are unchanged. This exposes slow large-file New setup as
a measured limitation; it does not classify that operation as a subsecond pass. No product code changed or
redeployment was needed for this follow-up. Fails-before logs/TRX and the screenshot are under the same artifact root.

### Local upgrade (2026-12-01)

The owner-authorized upgrade installed **1.26.1201.1011** from the final **60,223,966-byte** installer. Engine and
SSMS extension FileVersions match. Full MSBuild restore/one-pass Release build and final Web publish passed before
packaging. Existing IIS hosting at `http://localhost:59416/`, loopback bridge port **59417**, pairing-store bytes
and Team-never state were kept. The running engine answers HEAD / with 200. Protected pre-install binaries,
extension and machine/user data are in ignored `artifacts/spec048-final/pre-install/` (Administrators/SYSTEM only).

Read-only comparison of the two old history databases against the live databases preserves all **5,106 original
rows**, comparing original columns. The expected metadata schema transition is 4→5, with the new user-id column;
the old schema-version metadata value is not counted as a history row. No history content was rewritten.
Evidence: `history-preservation.json`, `deploy-local.log`, `install.log`.

Installed Team tests stage the installed Engine bytes as well as the Web assets. This is important for IIS:
the Engine's fixed sibling-manifest writer must never update the real installation from a private Team store.
The private engine-served Web copy omits only the operational IIS discovery manifest and discovers its own origin;
published JS/CSS/WASM bytes remain unchanged. The driver compares the real manifest hash before/after that cycle.

The installed Team cycle passes all 27 cases, including sign-in/password policy, account/session isolation,
permissions, shared SQL Server/PostgreSQL connections, library/history/folders, audit/export, settings/content and
encrypted download/real-CLI restore into a second private store. The actual IIS/service cycle passes 14 cases,
including fresh browser profiles, service stop/restart/reconnect, Northwind execution/completion/formatting,
history/snippets and 18 classic axe scans. Its two skips require an explicit remembered SQL login and a prepared
GRANT. All five screenshot tours pass, writing only ignored capture artifacts; committed images are unchanged.

SSMS 22 starts with the installed extension's AKML SQL menu and status version **1.26.1201.1011**. The owner
reported closing Connect and explicitly requested "skip ssms" on 2026-12-01. Deeper native menu/editor checks are
therefore skipped at the owner's request. The shell regression passes 1,129 cases; this is separate from a native pass.

## Ratchets

| Ratchet | Before | After |
| --- | --- | --- |
| `TeamAccessMap` covers every registered message type | n/a | Pass (2026-11-26): desktop and web-mode compositions, `TeamAccessMapRatchetTests`; every ✗ row refused over a real bridge, `TeamHandshakeEndToEndTests` |
| Every session-carrying DTO implements `ISessionScoped` | n/a | Pass (2026-11-26): `SessionScopedRatchetTests`; another user's session refused for every scoped typed request, `SessionOwnershipTests` (data-driven) |
| Statement-class corpus, T-SQL | n/a | 100% (2026-11-26): 18 scripts, every statement line and class as expected (`TsqlStatementClassCorpusTests`) |
| Statement-class corpus, PostgreSQL | n/a | 100% (2026-11-26): 11 scripts (`PgStatementClassCorpusTests`, `Category=StatementClasses`) |
| `FormatParityTests` pass count | Existing goldens | 312 test cases passed in the full Formatting suite; no golden modified |
| `CorpusGateTests` score | Ratcheted family thresholds | 1,311 / 1,343 evaluated, 97.6%; every family threshold passed, 1,376 cases loaded including exclusions |
| PostgreSQL completion and format corpus gates | Committed ratchets | All passed; 1,386 corpus test cases in the 2,282-test PostgreSQL suite |
| Axe routes with zero violations | 6 routes × 3 themes | 39 new Team scans: 13 surfaces × 3 themes, zero violations (2026-12-01, `axe-team-first.trx`). Existing 18 scans rerun with the full browser suite. |

## Timings

| Criterion | Target | Measured | Source |
| --- | --- | --- | --- |
| SC-001 turn on + create user + other-browser sign-in | ≤ 5 min | 7.9 s from Enable click through user creation and first sign-in (two local browser contexts; physical LAN check is V24) | T072 extended, `browser-full.trx`, 2026-12-01 |
| SC-002 first sign-in to first query | ≤ 2 min | 12.0 s including password-policy attempts, password change, shared connection and SELECT 1 | T072 extended, `browser-full.trx`, 2026-12-01 |
| SC-005 disable / sign out everywhere / revoke takes effect | ≤ 5 s | 955 ms disable; 92 ms grant revocation | T072, T117, `browser-full.trx`, 2026-12-01 |
| SC-007 search 5,000 saved queries | ≤ 1 s | 50 ms | T074, T085 |
| SC-008 sign-in and open saved query with 50 users, p95 | ≤ 2 s | Sign-in 1,509 ms; saved query 491 ms; 1,940 completed SELECT loops | T181, final `engine-full.trx`, 2026-12-01; focused run 1,515/557 ms also passes |
| SC-011 settings on a second browser after sign-in | ≤ 5 s | Installed: 2.447 s from submission including reload, 627 ms after authentication. Source: 3.399 s / 623 ms. | `installed-team.trx`, `browser-full.trx`, 2026-12-01; installed whole-submission interval is asserted below 5 s; earlier Debug 5.223 s remains recorded under US8 |

## Fails-before log

Phase 12 (2026-12-01): preserving existing true/false manifest values failed both new cases before the script fix;
the uninstall summary test failed before the kept-data correction. Both now pass (13 focused installer cases).
The production-cost 50-user load initially measured 2,290 ms sign-in p95 and 348 ms saved-query opening.
Keeping the audit WAL open reduced the final sign-in/open p95 to 1,515/557 ms with 600,000 PBKDF2 iterations,
50 active query clients and 50 sign-in samples. No timing threshold or hash cost was lowered. A separate burst
of 50 simultaneous additional password checks measured 15,677 ms p95; it is recorded as a capacity limitation,
outside the stated single-sign-in-under-50-active-users measurement. The final combined load/audit/backup run
passed 57/57 in 2m14s. Its first cleanup attempt cancelled browser reads while server-side audit completion was
still running; graceful loop shutdown now drains the requests before deleting the temporary store.
The full installer suite also caught its old `if UninstallSilent then` source assertion after the kept-data summary
became an interactive-only informational message; it now asserts that explicit non-silent guard. The full CLI run
exposed inherited output streams held by reused MSBuild children after their build parent exited. All three CLI
build/publish fixtures now use `-nr:false`, as the new published-engine test does; only this run's test process and
its identified orphan build nodes were stopped before rebuilding and rerunning it.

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
| V24 two computers, LAN mode over HTTPS | Pending equipment (owner confirmed 2026-12-01) | No second physical LAN computer available. |
| SC-012 hallway study (10 first-time administrators) | Pending participants | Plan below; no participant results claimed. |
| Installed SSMS native check | Startup/version/menu visible; deeper checks skipped by owner | Owner reported Connect closed and explicitly requested "skip ssms" (2026-12-01). |
| Native Windows keys / Firefox | Not Run / unavailable | Native input opt-in not run; Chromium/Edge DOM checks pass. Bundled Firefox cannot launch (`spawn UNKNOWN`). |
| Destructive installer VM cycle | Not Run (disposable VM opt-in) | Local upgrade was tested with protected backups; uninstall is not run on the owner's installation. |

### Final validation and delivery (T185–T188, 2026-12-01)

All V1–V26 rows have evidence or the explicitly explained physical V24 exception. SC-012 remains pending real
participants as T187 requires. The final solution restore/one-pass Release build, both theme drift gates, access/
session ratchets, parity corpora and whitespace checks pass. No toolchain or golden baseline changed. The
requirements checklist's original 16 markers are unchanged; its notes record the final evidence and limits.
No `.specify/extensions.yml` exists, so no after-implement hook is registered.

The owner's later instruction, "commit and push and open PR if not exist", supersedes T188's original
leave-uncommitted delivery instruction. Phase 12 was committed/pushed as `f41fe25b`, and
[PR #262](https://github.com/mohamedkhamis/AKML-SQL/pull/262) is open against `master`. The follow-up records the
owner's explicit SSMS skip and the three tab measurements. GitHub reports the PR mergeable with no CI workflow
runs/status checks for the delivered commit; local validation supplies the evidence. No merge was requested.

### Hallway study plan (T187, 2026-12-01)

Recruit ten people who have never administered AKML. Give each a fresh sandbox with Team mode already on,
an administrator account and a working test database connection. Ask them to create a named test user, assign a
specified role and grant that user access to the connection, then verify the user's sign-in and connection list.
Provide the normal UI and public help. Observe without hints; record success, requests for help, wrong turns and
elapsed time under anonymous participant ids. Restore a fresh sandbox between participants. SC-012 passes when
at least nine of ten complete all three administration actions without help. Collect feedback after the timed task;
do not count coached completions. Participant recruitment and observation remain pending.

### PR 262 Team workflow regressions (2026-12-02)

The Release solution build and the three-theme CSS drift check passed. All 2,565 web tests and 176 engine tests
for the library, connections, audit and support commands passed. The tests cover 128-character temporary passwords,
the older shared-link format, and retrying an audit page after a read failure.

Five Chromium scenarios passed against disposable Team engines. Direct sign-in reached the editor both for the
owner and after a mandatory password change. An administrator created and reset an account under a 24-character
policy using the keyboard. The Add user dialog took focus, wrapped Tab in both directions and returned focus on
Escape. A viewer opened and executed a linked saved query on SQL Server in `tempdb`. The real audit log kept
101 matching events throughout pagination after a new event arrived. Applying the filter again showed 102.
The existing Activity detail, export, review links and theme checks also passed. A separate Chromium check
confirmed the password-change card was centered at viewport widths of 1,280 and 375 pixels.

The local test results and the two layout captures are under `artifacts/pr262-ux/`.
