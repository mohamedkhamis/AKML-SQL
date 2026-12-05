# Team mode live Playwright QA — cycle 2

Tested December 2, 2026 on the installed web edition and engine **1.26.1202.1047** at `http://localhost:59416` (IIS host,
engine service). The owner account `admin` from the desktop credentials file was used and not changed. Playwright drove
Chromium in one browser context per user, mostly at 1440 px, with 768 and 375 px samples.

Commit `0c2e76b3` (the cycle 1 fixes QA-01 to QA-05) is **not deployed** on this build, so those five findings still show
here and are not reported again.

**Setup.**

- **Roles.** Eight custom roles, each with a narrow permission set: read only, data editor, writer without grid editing,
  procedures only, schema, user admin, role admin and connection admin.
- **Accounts.** Twelve accounts covering every built-in and custom role, plus one user with two roles.
- **Connections.** Two shared Northwind connections:
  - one signs in with a SQL login that is `db_owner` of Northwind, so the AKML statement check is the only guard;
  - one signs in with a `db_datareader` login.
- **Fixtures.** Disposable tables and procedures in Northwind.
- **Cleanup.** Everything above was removed afterwards (see the end of this report).

Evidence (screenshots, `results.jsonl`, `matrix.json`) is in `artifacts/team-live-2/` (git-ignored, local only).

## Summary

| Id | Severity | Area | Finding |
| --- | --- | --- | --- |
| C1 | Critical | Delegation | A "Manage users"-only user can give themselves the Administrator role |
| C2 | Critical | Delegation | A "Manage users"-only user can reset an Administrator's password and sign in as them |
| C3 | Critical | Delegation | A "Manage roles"-only user can add every permission to their own role |
| H1 | High | Statement check | Read-only users write to permanent tables with `OUTPUT … INTO` |
| H2 | High | Statement check | System procedures (`sp_addrolemember`, `sp_rename`) run as "Run procedures" |
| H3 | High | Results grid | Two users editing the same row: the second Apply silently overwrites the first |
| M1 | Medium | Results grid | A pending edit stays on screen after the grant is downgraded, with no way to discard it |
| M2 | Medium | Messages | A typo in a script is reported as a permission refusal, with no syntax error |
| M3 | Medium | Messages | Refusal texts name the wrong reason (three-part names, `INSERT … EXEC`, `EXECUTE AS`) |
| M4 | Medium | Connect dialog | Users who cannot add connections still get the full personal-connection form |
| M5 | Medium | Connect dialog | Shared connection rows draw two text lines on top of each other |
| M6 | Medium | Connect dialog | At 375 px the two-pane dialog does not collapse; fields are cut off |
| M7 | Medium | Roles | Deleting a role in use does not say who holds it or what happens to them |
| M8 | Medium | Users | Reset password runs on one click, with no confirmation |
| M9 | Medium | Results grid | Apply gives no success feedback |
| M10 | Medium | Activity | Event filter and event column use raw ids (`statement.refused`, `grid.applied`) |
| M11 | Medium | History | At 375 px the filter bar runs off-screen and list and preview stay side by side |
| L1–L10 | Low | Various | See "Low" below |

## Critical — delegated administrators can make themselves full administrators

The audit log records each of these (`user.updated`, `password.reset`, `role.updated` by the delegate). Every change was
reverted by the owner during the test.

### C1 · "Manage users" delegate grants themselves Administrator

1. Create a role with only **Manage users**. Give it to a user, `qa2useradmin`.
2. As that user, open Administration › Users, edit **your own account** and tick **Administrator**. Save.
3. Reload.

**Observed.** Saved without objection. After reload the user opens all eight Administration pages, including Team mode
and Backups. Before, they could open only Users and Shared folders. ([after](../../artifacts/team-live-2/d-useradmin-after-self-escalation.png))

**Expected.**

- A delegate may assign only roles whose permissions they already hold.
- Assigning the Administrator role (all 15 permissions) needs an administrator.
- A user cannot change their own roles.
- The refusal names the reason, for example "You can't give a role with permissions you don't have."

### C2 · "Manage users" delegate takes over an Administrator account

1. As `qa2useradmin` (Manage users only), click **Reset password** on `qa2admin2`, an Administrator.
2. Sign in as `qa2admin2` with the temporary password shown, then choose a new password.

**Observed.**

- There is no confirmation dialog.
- The temporary password is shown to the delegate and the Administrator's sessions end.
- Signing in with it gives full administration.

The owner's row offers the same six actions to this delegate: Edit, Disable, Reset password, Require password change,
Sign out everywhere and Delete. ([reset](../../artifacts/team-live-2/d-useradmin-reset-admin2.png))

**Expected.** Account actions on a user who holds permissions the actor lacks (Edit, Disable, Reset password, Require
change, Sign out everywhere, Delete) are refused or hidden. The owner account can be changed only by the owner, or by the
support tool on the server.

Owner protections against **another full Administrator** (demote, disable, reset or delete the owner) were not exercised
on the real owner account in this cycle. The UI offers all six actions there too. That needs a decision, then a test on
a disposable install.

### C3 · "Manage roles" delegate adds every permission to their own role

1. Create a role with only **Manage roles** and give it to `qa2roleadmin`.
2. As that user, Roles › Edit **QA2 Role admin** (their own role), tick all 15 permissions and save. Reload.

**Observed.** Saved. The user now opens every Administration page. ([after](../../artifacts/team-live-2/d-roleadmin-after.png))

**Expected.**

- A role editor cannot add a permission they do not hold.
- A role editor cannot edit a role they hold.
- Built-in roles stay immutable, as they are today.

## High

### H1 · `OUTPUT … INTO` lets read-only users change permanent tables

```sql
DECLARE @t TABLE (x int);
INSERT @t (x) OUTPUT CONCAT(N'bypass-', inserted.x) INTO dbo.AkmlQa2_Log (Note) VALUES (1);
```

**Observed.**

- Accepted as a read statement for every read-only principal tested:
  - the Analyst on a Read-only grant;
  - a custom "Read only" role;
  - the user holding Analyst plus a data-editor role on a Read-only grant;
  - the "Procedures only" role.
- Each wrote a row into `dbo.AkmlQa2_Log`, confirmed in SQL Server.
- `UPDATE`, `INSERT`, `DELETE` and `MERGE` on the same table were correctly refused for the same users.

**Cause.** `TsqlStatementClassifier.IsScratch` (`src/AkmlSql.Engine/Team/Statements/TsqlStatementClassifier.cs`) looks
only at the DML target (`#temp` or `@table`). It never looks at `OutputIntoClause.IntoTable`. The same shape works for
`UPDATE`, `DELETE` and `MERGE` on a scratch target.

**Expected.** An `OUTPUT … INTO` a permanent table is a data change, whatever the DML target. Add corpus cases under
`tests/fixtures/statement-classes/tsql/` for all four verbs.

### H2 · System procedures change roles and schema under "Run procedures"

Run as `qa2developer` (Developer role, "Read and change data" grant) and as `qa2procs` ("Procedures only" role, the same
grant):

```sql
EXEC sp_addrolemember N'db_datawriter', N'akmlqa2_reader'; EXEC sp_droprolemember N'db_datawriter', N'akmlqa2_reader';
EXEC sp_rename N'dbo.AkmlQa2_NoKey.Qty', N'QtyRenamed', N'COLUMN'; EXEC sp_rename N'dbo.AkmlQa2_NoKey.QtyRenamed', N'Qty', N'COLUMN';
```

**Observed.**

- Both scripts ran: "Commands completed successfully." and SQL Server's rename caution.
- The same users are refused `GRANT` ("administration") and `ALTER TABLE` ("schema change").
- A "Procedures only" user could change another login's database role membership.
- The opposite also happens: the "Schema" role (schema change allowed, procedures not) is refused `sp_rename` as "EXEC
  needs the Run procedures permission".

**Context.** `contracts/statement-classes.md` §2 classes system procedures by name as "run procedures" and mentions
`sp_rename`. The R12 note says the check is a safeguard. Still, "Read and change data" reads to an administrator as "no
role or schema changes".

**Expected.** Class well-known system procedures by what they do:

- `sp_addrolemember`, `sp_droprolemember`, `sp_addlogin`, `sp_grantdbaccess`, `sp_configure`, `sp_changedbowner`, … →
  administration;
- `sp_rename`, `sp_changeobjectowner`, … → schema change.

Alternatively, treat any `sys.sp_*` outside a small read allowlist (`sp_help`, `sp_who`, `sp_columns`, …) as
administration.

### H3 · Lost update in the results grid

1. `qa2editor` and `qa2developer` both run `SELECT Id, Name, Qty FROM dbo.AkmlQa2_Items WHERE Id = 2` (Qty = 20).
2. The editor sets Qty to 201 and clicks Apply. Then the developer sets 202 and clicks Apply.

**Observed.** Both Applys succeed. The final value is 202, and the developer is not told the row changed after they
loaded it. ([developer](../../artifacts/team-live-2/g-lost-update.png))

**Expected.** Apply checks the row's original values (or a `rowversion`) in its `WHERE`. When no row matches, it reports
"This row was changed by someone else since you loaded it. Reload to see the current values." In Team mode several people
edit the same Northwind rows, so this becomes likely.

## Medium

### M1 · A pending edit survives a grant downgrade with no way out

The editor has an unapplied edit (Qty 30 → 333). An administrator changes the editor's grant to Read only.

**Observed.**

- The grid switches to "Read-only: your access to this shared connection is read only."
- The Apply/Discard bar disappears, and nothing tells the user why.
- The cell still shows **333** with the row's pencil marker, while the database holds 30. The user cannot discard it, and
  it looks saved. ([screenshot](../../artifacts/team-live-2/g-downgrade-pending.png))

**Expected.**

- Notify the user ("Your access to … is now read only. 1 unapplied change was discarded.").
- Put the fetched value back and clear the marker.
- Upgrading again works at once without reconnecting. That part passed.

### M2 · A typo reads as a permission problem

`SELEC * FRM dbo.AkmlQa2_Items WHERE;` run by any user without "Run administration statements":

**Observed.**

- Status: "Not run: permission".
- Messages: "AKML could not read this script, so it cannot check it, and your role cannot run administration
  statements. Nothing was run."
- No line number, an empty Problems tab and no squiggle. ([screenshot](../../artifacts/team-live-2/m-analyst-unparseable.png))

**Expected.** Report the parse error(s) with line and column as an error message and a Problems entry, and say nothing
was run. The status should read as a syntax error, not a permission refusal.

### M3 · Refusal texts name the wrong reason

| Script | Message today | Problem |
| --- | --- | --- |
| `SELECT TOP 1 name FROM master.sys.databases;` (connection limited to Northwind) | `Line 1: SELECT needs the "Run administration statements" permission.` | Doesn't say it reaches `master`, outside the allowed list. `USE master` gets the clear "limited to Northwind" text. |
| `INSERT dbo.AkmlQa2_Log (Note) EXEC (N'SELECT N''x''');` (Developer) | `Line 1: INSERT is not allowed on … shared with you as read and change data.` | INSERT is allowed. The dynamic `EXEC (…)` is what is refused. |
| `EXECUTE AS USER = 'dbo'; … REVERT;` | `Line 1: EXEC needs …` | Reads as running a procedure. The verb is `EXECUTE AS`. |

([three-part name](../../artifacts/team-live-2/m-analyst-three-part-master.png) ·
[INSERT … EXEC](../../artifacts/team-live-2/m-developer-insert-exec.png))

**Expected.** Name the construct that caused the class: "reaches database master", "dynamic SQL (EXEC of a string)" or
"EXECUTE AS".

### M4 · Connect dialog offers a form the user cannot use

**Observed.**

- For users without **Add personal connections**, the dialog's right pane still shows a full new-connection form: kind,
  display name, server, Windows/SQL sign-in, database list with refresh, Test and Connect.
- The Windows sign-in hint names the engine account (`NT AUTHORITY\SYSTEM`).
- The only clue is a small italic line, "You don't have permission to add your own connections."
- Clicking Connect fails with the same sentence in red. The server refuses correctly; the problem is in the UI.

([before](../../artifacts/team-live-2/u-connect-dialog-analyst-1440.png) ·
[after Connect](../../artifacts/team-live-2/x-analyst-adhoc.png))

**Expected.** With no shared connection selected, the right pane says "Choose a shared connection on the left. Your role
can't add your own connections." Hide the form, Test and Connect until a shared connection is chosen.

### M5 · Shared connection rows draw two lines on top of each other

Each "Shared with you" row shows "localhost · Read only" and the allowed databases ("Northwind") in the **same place**,
which makes the second line unreadable. Both are measured at the same x/y (373, 304).

**Cause.** In `Shared/ConnectionManagerModal.razor`, lines 77 and 80 both use `.akml-connmgr-row-sub`, whose CSS
(line 586) puts every element in `grid-area: sub`. Give the allowed list its own grid row, or join the two into one line
("localhost · Read only · Northwind").

([zoomed](../../artifacts/team-live-2/x-shared-list-zoom.png))

### M6 · Connect dialog at 375 px

The list and form panes stay side by side.

- Field labels overlap ("Display" and "Server name" collide).
- The Display name input shows "e.,".
- The Server input shows "lo".
- The PostgreSQL kind button is off-screen.

([screenshot](../../artifacts/team-live-2/u-connect-dialog-analyst-375.png))

**Expected.** Stack the panes below about 600 px: the list first, the form under it or on its own step.

### M7 · Deleting a role in use gives no consequences

Roles › Delete on "QA2 Read only", which one user holds as their only role, asks only "Delete the role QA2 Read only?"
([screenshot](../../artifacts/team-live-2/d-role-delete-in-use.png))

**Expected.** Name how many accounts hold the role and what happens to them, especially accounts left with no role.
Consider refusing while it is anyone's only role.

### M8 · Reset password runs on one click

**Observed.** Users › Reset password at once:

- invalidates the password;
- ends the user's sessions;
- shows the temporary password.

There is no confirmation dialog, while Disable has one. A misclick locks a colleague out. Same evidence as C2.

**Expected.** A confirmation that says the user is signed out everywhere and must use the temporary password.

### M9 · No feedback after Apply

After a successful grid Apply there is no status-bar notice, toast or message. The grid quietly shows the new value.
([screenshot](../../artifacts/team-live-2/g-applied.png))

**Expected.** "Applied: 1 row updated." through the existing status notice (`IWorkspaceStatus.SetNotice`).

### M10 · Activity filters need raw event ids

**Observed.** The Activity filter is a free-text "Events (comma separated)" box that needs ids such as `statement.refused`
or `role.updated`. The Event column shows the same ids (`sign_in`, `grid.applied`, `account.locked`).
([screenshot](../../artifacts/team-live-2/u-audit.png))

**Expected.** A multi-select with readable names ("Statement refused", "Role changed", …), and the same names in the
table. The CSV can keep the ids.

### M11 · History at 375 px

**Observed.**

- The search box is clipped.
- The database and kind filters are off-screen.
- The list and the Preview pane stay side by side, each about 150 px wide.

([screenshot](../../artifacts/team-live-2/u_history-analyst-375.png))

**Expected.** Wrap the filters. At narrow widths, show the list and open the preview below it or on its own.

## Low

| Id | Finding | Evidence |
| --- | --- | --- |
| L1 | `/settings/team`, the address used to set up Team mode, shows the General section once Team mode is on: the Team section is hidden (`SettingsCatalog.Visible`) and the URL falls back without a word. Send it to `/admin/team-mode`, or show a note there. | `s01_settings_team.png` |
| L2 | Connection Test errors show raw SqlClient text ("A network-related or instance-specific error … (provider: Named Pipes Provider, error: 40 …)"). The unreachable-host case took 16 s. Show a short cause ("Can't reach no-such-host-qa2") and keep the provider text in a details line. | `v-conn-unreachable.png` |
| L3 | A table without a key (`dbo.AkmlQa2_NoKey`): double-click does nothing and no reason is shown, while every other read-only case says why. Add "Read-only: the result has no key to identify rows." | `g-nokey.png` |
| L4 | A locked account gets the same generic sign-in error, even with the right password. The administrator sees "Locked until 21:57", but the user never learns they are locked or for how long. After the threshold, consider "If you've tried several times, wait {n} minutes or ask an administrator." | `d-locked.png` |
| L5 | Times mix zones without labels: Users "Last sign-in" and Backups use local time, Activity uses UTC ("Time (UTC)"). | `s01_admin_users.png`, `u-audit.png` |
| L6 | History footer reads "1 entries". | `u_history-analyst-375.png` |
| L7 | Row actions set `display: flex` on the `<td>`, so the cell stops stretching to the row height and its bottom border is drawn mid-row: on Roles, the Developer row's actions border is at y=254 while the row ends at y=291. Seen in the installed build (`.akml-roles-actions`) and still in `0c2e76b3` (`.akml-table td.akml-table-actions` in `components/shell.css`). Put the buttons in an inner `<div>` with the flex layout. | `s01_admin_roles.png` |
| L8 | The "Built in" badge touches the role name ("Administrator(Built in)") with no gap. | `s01_admin_roles.png` |
| L9 | Users table: every row carries six buttons over three lines, including a filled red "Delete…", so rows triple in height and the column reads as a wall of red. Suggest Edit plus a "More" menu, and an outline style for Delete. | `d-admin2-disable-self.png` |
| L10 | For a shared connection, the schema panel header says "localhost (engine localhost:59…" and the status bar says "localhost/Northwind". Users know the connection by its shared name ("QA2 Northwind (db_owner login)"). | `m-analyst-unparseable.png` |

**Also observed.**

- An Administrator can open "Disable qa2admin2?" on their **own** row. The dialog gives no "this is your account" warning.
  It was cancelled in the test, so whether the server refuses was not checked.
- After the shared connection and all its users were deleted, the engine kept a pooled SQL Server session for that login
  open for about 4 minutes, which is ordinary connection-pool idle time. During that window `DROP LOGIN` failed with
  "currently logged in". Deleting a shared connection could clear its pool at once.

## Design points to decide (not bugs against the contract)

- **Three-part names and the allowlist.** A user with "Run administration statements" on a Full-access grant reads
  `master.sys.databases` although the connection is "limited to Northwind", while `USE master` is refused. Contract §5
  makes such names administration. If "limited to" should hold for administrators too, make unlisted three-part names a
  database refusal.
- **Self-granting connections.** A "Manage shared connections" delegate can grant themselves Full access to any shared
  connection. It was harmless here because their role had no run permissions. Combined with C3, it is not.

## Resolution (December 2, 2026)

Fixed in the working tree on branch `048-web-user-management`, not yet released or deployed. Checked by unit and integration
tests (engine against the local SQL Server where it matters); the live check is cycle 3.

| Id | Fix | Checked by |
| --- | --- | --- |
| C1–C3 | `TeamDelegation` (Core) is enforced by the engine in `UserAdmin`, `RoleAdmin` and `SessionEnd`: a role is given only by someone holding all its permissions; an account is changed, reset, disabled, signed out or deleted only by someone holding all its permissions; roles are created, changed, copied or deleted only within the actor's permissions; nobody changes their own roles or disables, deletes or resets themselves; only the owner acts on the owner's account. Refusals are audited. The Users and Roles pages show a note instead of actions that would be refused, and the editors disable roles and permissions out of reach. See `contracts/authorization.md` §2a. | `DelegationGuardTests` (engine, replays each takeover), `AdminDelegationUiTests` (web) |
| H1 | `OUTPUT … INTO` a permanent table is a data change, whatever the DML target. Corpus `021-output-into` (with the review's `020-output-into-and-nested-dml`). | `StatementGuardTests`, corpus |
| H2 | System procedures are classed by what they do: catalog readers stay "run procedures", object changes (`sp_rename`, …) are schema changes, `xp_*` and every other unqualified or `sys.` `sp_*` is administration. Corpus `022-system-procedures`, `006` updated. | `StatementGuardTests`, corpus |
| H3 | Apply sends the fetched values of the edited columns (`CrudEditDto.OriginalCells`, key 3); the UPDATE matches them, and a row changed in between fails with "This row was changed by someone else since you loaded it…". SQL Server and PostgreSQL. | `LostUpdateTests` (incl. a live two-editor run on SQL Server), grid request test |
| M1 | When a result stops being editable, its unapplied edits are dropped, the fetched values come back and a warning says how many were discarded. | `GridReadOnlyTests` |
| M2 | A script that doesn't parse is refused with the parser's line, column and words; the status bar says "Not run: syntax error". | `StatementGuardTests`, `RefusalStatusTests` |
| M3 | Refusals name the cause: "SELECT reaches the database master — … is limited to Northwind", "INSERT (dynamic SQL)", "EXEC (sp_addrolemember)", `EXECUTE AS`. | `StatementGuardTests`, `TeamConnectionFlowTests` |
| M4 | Without "Add personal connections" and nothing picked, the form pane says "Choose a shared connection on the left to connect." (or that nothing is shared); Test is hidden and Connect disabled. | `ConnectDialogTeamTests` |
| M5 | Server, level and allowed databases are one line under the name. | `ConnectDialogTeamTests` |
| M6 | Below 600 px the Connect dialog stacks the list over the form and pairs fields one to a row. | cycle 3 (layout) |
| M7 | Deleting a role someone holds says who holds it and how to free it, without a dialog; an unused role's dialog says it can't be undone. | `AdminDelegationUiTests` |
| M8 | Reset password asks first ("Reset the password of …?"). | `AdminDelegationUiTests` |
| M9 | The status bar says "Applied N changes." after the page re-runs the query. | cycle 3 |
| M10 | Events are picked by name in groups; the Event and Outcome columns read in words (ids stay in the tooltip and the CSV). | `AdminActivityPageTests`, `LiveQaCycle2SmallFixesTests` |
| M11 | Below 640 px History wraps its filters and puts the preview under the list. | cycle 3 (layout) |
| L1 | `/settings/team` goes to Administration › Team mode once Team mode is on (Settings › Account without the permission). | `LiveQaCycle2SmallFixesTests` |
| L2 | A Test that can't reach the server starts with "Can't reach {server}. Check the server name and port…" and keeps the driver's words in brackets. | `SharedConnectionResolverTests` |
| L3 | A SQL Server result from a table without a key, or from a join, says why it is read-only. | cycle 3 |
| L4 | After three failed sign-ins the page explains lockouts. | `LiveQaCycle2SmallFixesTests` |
| L5 | Users and Backups say their times are local; Activity stays UTC. | — |
| L6 | "1 entry". | — |
| L7 | Action cells stay table cells (buttons spaced by margin), so row borders line up. | cycle 3 |
| L8 | The Built in badge has a gap. | `AdminDelegationUiTests` |
| L9 | Delete is red only on hover in the Users and Roles rows. A "More" menu was not added. | — |
| L10 | The status bar names a shared connection ("QA2 Northwind (db_owner login) · Northwind"). | cycle 3 |

Not changed: the three-part-name and self-granting design points below, and clearing a deleted connection's pool.

## Verified workflows

| Area | Result |
| --- | --- |
| Admin form validation | Empty role name ("A role name has 1 to 64 characters."), duplicate role name, bad and duplicate usernames (case-insensitive, "That username is taken."), "Give the account at least one role.", empty connection form, wrong SQL password ("Login failed for user …"). |
| Onboarding | Twelve accounts signed in with temporary passwords. The change refused too short, mismatched, same as current, wrong current and containing the username, each with a clear message. The first-sign-in notice appeared once and every user landed on `/editor`. |
| Permission matrix | 9 users × 27 statements (243 runs) on the `db_owner`-login connection. Apart from H1, H2 and M3, every outcome matched role ∩ grant: refusals name the permission or the grant level, list the line, and run nothing. GO batches report the right line. `#temp` tables, table variables, `WAITFOR` and Northwind three-part names are allowed for readers. `USE master` is refused with the allowlist text. |
| Grid editing by role | Read-only reasons are right for: custom read-only role ("your role does not include editing"), Read-only grant ("your access to this shared connection is read only"), data role without grid permission. Editor and Developer can edit; invalid int is flagged ("Not a valid int value") and Apply blocked; Apply persists. |
| Live changes | Grant downgrade → grid read-only and UPDATE refused at once; upgrade → UPDATE works without reconnecting; removing "Run read statements" from a role refuses the next SELECT and restoring it works; removing "Edit data in the results grid" hides Apply at once. |
| Delegation scope | User, role and connection delegates each open only their page plus Shared folders. A connection delegate never sees a stored password ("Stored. Leave empty to keep it."). |
| No personal connections | The server refuses a connect from the personal form for a user without the permission. |
| Sign-in | Wrong password and unknown username give the same message (no username probing); empty fields are explained; the lockout after repeated failures shows in Users, and Unlock restores sign-in. |
| Audit | Recorded with before/after details: every refusal (`statement.refused` with line, class and permission), every run, `grid.applied`, grant changes, role/user updates, password reset, lock/unlock, sign-in success/failure, export. |
| Narrow layouts | Sign-in, Editor, Saved queries and Settings › Account have no sideways scroll at 768 and 375 px. |

## Final state

- **Team accounts and connections.** Team mode is still on with the owner `admin`, and the desktop credentials file is
  unchanged. The 12 test accounts, 8 custom roles and 2 shared connections were deleted through Administration. Users
  now lists only the owner.
- **SQL Server.**
  - Northwind fixtures (`AkmlQa2_*` tables and procedures, including those created by the schema and administrator
    users) were dropped.
  - Both Northwind database users were dropped.
  - Both test logins (`akmlqa2_reader`, `akmlqa2_owner`) were dropped; no `akmlqa2*` login is left.
  - `akmlqa2_reader` was back to `db_datareader` only before cleanup, so the H2 role change had been undone.
- **Audit.** Audit records and the owner's sessions remain as normal application data.

Not covered:

- PostgreSQL connections;
- other browsers;
- LAN/HTTPS;
- AI features;
- shared saved-query folders (cycle 1 covered them);
- backup and restore;
- owner protections against another full Administrator (see C2).
