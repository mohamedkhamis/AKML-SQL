# Team mode live Playwright QA — cycle 3

Tested December 3, 2026 on a **Debug build of commit `56b1e054`** (the cycle 2 fixes), not the installed 1.26.1202.1047. The
installed host at `http://localhost:59416` does not have the fixes yet, so cycle 3 ran in a sandbox:

- a copy of the Debug engine serving the Debug web bundle on `http://127.0.0.1:47391`;
- its own app-data root and Team store, in the session scratchpad;
- Northwind on the local SQL Server.

Team mode was turned on from scratch through Settings › Team mode. The sandbox owner's password and backup passphrase are in
`Desktop\AKML Team Admin Credentials (cycle 3 sandbox).txt`, readable only by the Windows user. The installed instance and
its credentials file were not touched.

The setup repeated cycle 2:

- 8 custom roles and 12 accounts;
- two shared Northwind connections, one with a `db_owner` SQL login and one with a `db_datareader` login;
- disposable fixtures.

Everything was removed afterwards. Evidence is in `artifacts/team-live-3/` (git-ignored): 87 screenshots, `results3.jsonl`
and `matrix3.json`.

## Result

354 recorded checks: 325 passed, 28 were observations, and 1 failed because of the test itself (the status bar check read
its text too early; a polling recheck passed). Every cycle 2 finding that was fixed is confirmed in the browser. Cycle 3
found one regression and two design issues, all fixed and rechecked in the same session (below).

### Found in cycle 3 and fixed

| Id | Severity | Finding | Fix | Recheck |
| --- | --- | --- | --- | --- |
| R1 | Medium (regression from L2) | A **wrong SQL password** in the connection Test read "Can't reach localhost…". Over shared memory, SQL Server ends a refused sign-in with error 233 at severity 20, and the L2 change counted every severity-20 error as unreachable. | Only network errors (-2, -1, 2, 53, 11001, 10060, 10061, socket errors) read as "Can't reach". Error 233 reads "{server} ended the connection while signing in. Check the login and password." (`SharedConnectionResolver.TestFailureText`). | Passed: "localhost ended the connection while signing in. Check the login and password. (…)" |
| D1 | Low | The Activity event picker stretched the short "Statements" group to its neighbour's height (items 50 px apart), and **All events** and **Done** were below the panel's scroll. | Groups align to the top; the action row is sticky at the bottom of the panel. | Passed: items 21 px apart, Done inside the panel. |
| D2 | Low | At 375 px the Connect dialog said "Choose a shared connection **on the left**" while the list was above. | "Choose a shared connection from the list to connect." | Passed at 375 px. |

These three fixes are in the working tree after `56b1e054` and are **not committed**.

### Observation, not changed

- **Repeated notes on Users.** For a delegate, every account above them repeats "Has permissions you don't have."
  It reads clearly, but a page-level line could replace the repetition.
  ([screenshot](../../artifacts/team-live-3/c3-useradmin-users.png))

## Cycle 2 findings in the browser

| Id | Check | Result |
| --- | --- | --- |
| C1 | A Manage-users delegate editing their own account: every role box is disabled, with "You can't change your own roles. Ask another administrator." Adding a user offers only roles within their permissions. | Passed ([editor](../../artifacts/team-live-3/c3-useradmin-self-editor.png)) |
| C2 | The same delegate sees "Only the owner can change this account." on the owner's row and "Has permissions you don't have." on the administrators' rows, with no buttons. Another administrator's own row offers only Edit…. | Passed ([users](../../artifacts/team-live-3/c3-useradmin-users.png)) |
| C3 | A Manage-roles delegate's own role editor enables only Manage roles. The Administrator role offers no Copy, and the Schema role no Edit or Delete. | Passed ([editor](../../artifacts/team-live-3/c3-roleadmin-editor.png)) |
| Helpdesk | Manage users plus the Analyst's permissions can add an Analyst. Developer stays disabled. Reset password asks "Reset the password of qa3helped?", and Cancel resets nothing. | Passed ([confirm](../../artifacts/team-live-3/c3-reset-confirm.png)) |
| H1 | `INSERT @t … OUTPUT … INTO dbo.Log` is refused for the Analyst, the read-only role, the two-role user and the procedures-only role ("INSERT needs the "Run data-change statements" permission"). | Passed (matrix) |
| H2 | On a "Read and change data" grant, `EXEC (sp_addrolemember) is not allowed …`, and the procedures-only role too. A full-access administrator runs both. | Passed (matrix) |
| H3 | Two editors on one row: the second Apply says "Row 1, Qty: This row was changed by someone else since you loaded it…" and Northwind keeps 201. | Passed ([grid](../../artifacts/team-live-3/c3-lost-update.png)) |
| M1 | A grant downgraded under a pending edit: the cell goes back to 30, and the notice says "This result is now read-only (your access to this shared connection is read only). 1 unapplied change was discarded." | Passed ([grid](../../artifacts/team-live-3/c3-downgrade-pending.png)) |
| M2 | `SELEC * FRM …`: the status reads "Not run: syntax error", and Messages say "Line 1, column 1: Incorrect syntax near 'SELEC'. AKML could not read this script to check it…". An administrator gets SQL Server's own Msg 102. | Passed (matrix) |
| M3 | Refusals name their cause: "SELECT reaches the database master — QA3 Northwind (db_owner login) is limited to Northwind", "INSERT (dynamic SQL) is not allowed …", "EXECUTE AS is not allowed …". | Passed (matrix) |
| M4–M6 | The Connect dialog for an Analyst shows the choose-a-connection pane, with Test hidden and Connect disabled until a connection is picked. Each row has one sub line ("localhost · Read only · Northwind"). At 375 px the dialog stacks and nothing is off-screen. | Passed at 1440 and 375 px ([375](../../artifacts/team-live-3/c3-connect-analyst-375.png)) |
| M7 | Deleting a role in use: "1 account holds QA3 Read only. Remove the role from it in Users, then delete the role." No dialog opens. | Passed |
| M9 | After Apply the status bar says "Applied 1 change." | Passed on recheck ([status](../../artifacts/team-live-3/c3-apply-notice.png)) |
| M10 | Events are picked by name. Filtering by "Statement refused" shows 100 rows, all reading "Statement refused". | Passed ([picker](../../artifacts/team-live-3/c3-activity-picker-after.png)) |
| M11, L6 | History at 375 px: the filters wrap, the preview sits under the list, nothing is off-screen, and the footer reads "1 entry". | Passed ([375](../../artifacts/team-live-3/c3-history-375.png)) |
| L1 | `/settings/team` after Team mode is on lands on `/admin/team-mode`. | Passed |
| L3 | A table without a key: "Read-only: The result has no primary key or unique column, so a row cannot be identified." | Passed |
| L4 | After three failed sign-ins the lockout hint appears. | Passed |
| L5, L7–L9 | Users says "Last sign-in (local time)". Users and Roles row borders line up with their action cells. The badge has its gap, and Delete is outlined. | Passed ([roles](../../artifacts/team-live-3/c3-roles-1440.png)) |
| L10 | The status bar reads "QA3 Northwind (db_owner login) · Northwind". | Passed |

## Also re-verified

- **Team mode setup.**
  - Mismatched passwords, a short or common password, a bad username and mismatched passphrases were each refused with
    their own sentence.
  - Turning Team mode on signed the owner in.
- **Admin forms and onboarding.** Validation messages, onboarding with the five password-change refusals, and grant
  editing all matched cycle 2.
- **Permission matrix.** 9 users × 27 statements (243 runs) matched role ∩ grant everywhere.
- **Grid editability per role.** Reasons for read-only, data editor without grid, and Read-only grant; editor and
  developer can edit. An upgrade back to "Read and change data" works without reconnecting.
- **Browser suites.** `TeamAuditTests` and `TeamAdminUxTests` (the axe accessibility gate on the admin pages and dialogs):
  7/7 passed on the Debug build.

## Unit and integration suites (before the cycle)

| Suite | Result |
| --- | --- |
| Core | 1741 passed, 3 skipped |
| Web | 2607 passed. One load-sensitive test failed in one full run and passed alone and on rerun. |
| Engine (full) | 3421 passed, 133 skipped (no PostgreSQL test server). `WebSocketTransportTests.Handler_returning_null_keeps_socket_open_with_no_response` failed once under load and passed alone. |

## Final state

- **Sandbox.** The engine is stopped. Its Team store and the published bundle stay in the session scratchpad
  (`scratchpad\cycle3`).
- **SQL Server.**
  - `AkmlQa3_*` tables and procedure, both Northwind users and both `akmlqa3_*` logins were dropped; none are left.
  - The reader login was back to `db_datareader` only before cleanup.
- **Installed instance.** `http://localhost:59416` and its desktop credentials file are unchanged. It still runs
  1.26.1202.1047, without the cycle 2 or cycle 3 fixes.

## Not covered

- the installed build with the fixes (needs a release and install);
- PostgreSQL connections;
- other browsers;
- LAN/HTTPS;
- AI;
- backup and restore;
- owner protections, which are now enforced by the engine but were not exercised against a real owner account.
