# Contract: Web edition interface for Team mode and saved queries

**Feature**: [../spec.md](../spec.md) User Stories 1–8, FR-003, FR-006e, FR-014, FR-018, FR-044, FR-050–FR-052 ·
**Research**: R18–R20

Test ids are the selectors the Playwright and bUnit tests use. Every new page passes the axe gate of spec 047 (all
three themes) and is fully keyboard operable: dialogs use the existing `IDialogService` focus stack, and lists use
the existing patterns.

## 1. The gate (`Shared/TeamGate.razor` in `MainLayout`)

| Condition | Renders | Test id |
| --- | --- | --- |
| Engine not yet answered, and a page engine is known, or the page manifest says `teamMode: true`, or Team mode is remembered (≤ 2 s) | "Connecting to the AKML server…" panel only | `team-connecting` |
| Team mode on, no valid session | Sign-in page only: no header nav, no editor, no status bar | `signin-page` |
| Team mode known (manifest `teamMode: true` or remembered in `teamAuth`), engine unreachable; also for a browser that has never reached the server | Sign-in page with "Can't reach the AKML server. Try again when it's available." | `signin-unreachable` |
| Session valid, password change due | Change-password page only | `password-change-page` |
| Session valid, first sign-in | Workspace, plus a one-time dialog: "Administrators can view your query history and your private saved queries." | `first-signin-notice` |
| Otherwise | The workspace as today | — |

The page title is "AKML SQL — Sign in" on the sign-in page.

**Sign-in page** (`Pages/SignIn.razor`, rendered by the gate). A direct visit to `/signin` enters `/editor` after
authentication and any required password change. Signing in from a protected page returns to that page.

| Element | Test id |
| --- | --- |
| Username | `signin-username` |
| Password | `signin-password` |
| Sign in | `signin-submit` |
| Error line (`role="alert"`) | `signin-error` |
| Ended-session reason | `signin-reason` |
| "Help" link to `akml.khamis.work/docs/topics/team-mode` | `signin-help` |

Enter submits. While waiting, the button reads "Signing in…" and is disabled.

**Change password** (`Pages/ChangePassword.razor`):

| Element | Test id |
| --- | --- |
| Current password | `password-current` |
| New password | `password-new` |
| Confirm new password | `password-confirm` |
| Live policy hints (minimum length; not the username) | `password-rules` |
| Change password | `password-submit` |
| Problems list | `password-problems` |
| Sign out | `password-signout` |

**After a successful sign-in, sign-out or account switch** the app stores or clears the token and **reloads**
(R19). There is no in-place swap.

## 2. Status bar and account menu

- **`status-account`**: the display name and an account menu.
- **The menu** (`account-menu`) holds:

  | Item | Test id |
  | --- | --- |
  | Account settings | `account-menu-settings` |
  | Sign out | `account-menu-signout` |
  | Sign out and remove this browser's data | `account-menu-signout-remove` (confirmation dialog) |

- **`status-login`** (the Windows user, spec 047) stays.
- The account segment shrinks after the message and before the versions, following the 2026-11-23 rule.

## 3. Navigation

| Place | Title | Address | Shown when |
| --- | --- | --- | --- |
| `saved` | Saved queries | `/saved-queries` | the engine advertises `library.v1` |
| `admin` | Administration | `/admin` | Team mode on and the user holds any administrator permission |

The navigation test ids `nav-saved` and `nav-admin` follow the existing `nav-{id}` pattern.

## 4. Settings

| Section id | Title | Shown when | Content |
| --- | --- | --- | --- |
| `account` | Account | Team mode on | Display name and username (read-only); Change password (`account-change-password`); "Your sessions" list (`account-sessions`, rows `account-session-{id}`, "This session" marked, `account-session-end-{id}`); Sign out everywhere else (`account-signout-others`) |
| `team` | Team mode | Engine advertises `team.v1` and Team mode is off | State text. When `CanManageTeamHere`, the "Turn on Team mode" form: owner username, display name, password, confirm, backup passphrase, confirm passphrase; the warning "Browsers paired with this AKML server will be disconnected and must sign in. Running statements get 30 seconds to finish." (amendment A2); button `team-enable` (`team-enable-form`). Otherwise `team-enable-unavailable`: "Turn on Team mode from a browser on the AKML server itself, or with the support tool." |

The Connections section hides paired browsers in Team mode, because no pairings exist then.

## 5. Saved queries (`Pages/SavedQueries.razor`, `/saved-queries`)

**Layout.** A tree on the left: **My queries**, **Shared folders** and **Recently deleted** (`library-tree`). A list
and preview on the right.

**Search** (`library-search`) covers name, description and text, with highlighted excerpts.

**For administrators with `activity.review`**: a "Review user" picker (`library-review-user`) switches the tree to
that user's private library. The view is read-only, with the banner `library-review-banner`.

**Row actions** (row `library-query-{id}`):

| Action | Test id |
| --- | --- |
| Open in new tab | `library-open` |
| Rename | — |
| Move | — |
| Duplicate | — |
| Download `.sql` | — |
| Versions | `library-versions` |
| Delete | `library-delete` |

**Folder actions**: new folder (`library-new-folder`), new shared folder (`library-new-shared`, needs
`folders.share`), rename, move, delete, and "Who has access" (`folder-grants`, owner or administrator), which opens
a grants editor over `Directory`.

**Import `.sql` files** (`library-import`): a file picker, with results "Imported 12. Skipped 1: big.sql (over
10 MB)."

**Recently deleted**: restore (`library-restore`) and "Delete permanently" (confirmed). Text: "Items here are removed
for good after 30 days."

**Notice for non-administrators in Team mode** (`library-admin-notice`): "Administrators can view your private saved
queries."

**Versions dialog** (`library-versions-dialog`):

- The version list.
- "Compare" of two selected versions. The History page's version comparison is extracted into
  `Shared/TextCompareView.razor`, so both pages use it.
- "Restore this version", which saves it as the newest.

**An empty state** for each tree node.

**Test ids as built (US2, 2026-11-26).** Tree: `library-folder-{id}`, `library-node-shared`, `library-node-deleted` (the
place shown is `aria-current`). List: `library-list-title`, `library-empty`, `library-error`, `library-deleted-note`;
in a row, `library-select` (shows the text in `library-preview`, `library-preview-name`), `library-more` (menu:
`library-rename`, `library-move` › `library-move-to-{folderId}`, `library-duplicate`, `library-download`); in a review,
`library-download` replaces Delete and More, and `library-review-leave` ends the review. Recently deleted rows hold
`library-restore` and `library-purge` (confirmation `data-dialog-id="library-purge"`); a deleted folder's row is
`library-deleted-folder-{id}`. Folder menu: `library-folder-actions` › `library-folder-rename`, `library-folder-move` ›
`library-folder-move-to-{id}`, `library-folder-delete`. Import's file input: `library-import-input`. Versions dialog:
rows `library-version-{n}` with `library-version-pick-{n}`, `library-versions-compare`, the comparison
`library-versions-compare-view` (TextCompareView: `text-compare-left`, `text-compare-right` and their labels),
`library-versions-back`, `library-versions-restore`, `library-versions-close`. Without `library.v1` the page shows
`library-unavailable`.

**As built (US6, 2026-11-27).** Shared roots and inherited subfolders appear beneath `library-node-shared`; selecting
the Shared folders node lists the roots. The page header holds `library-new-shared` (only `folders.share`), which
creates a root then opens its grants. An owner or administrator sees `folder-grants` on the selected shared folder
(a subfolder opens its root's grants). The dialog is `folder-grants-editor`: Directory picker `folder-grant-principal`,
`folder-grant-add`, rows `folder-grant-{role|user}-{id}`, `folder-grant-access` (`view`/`edit`), `folder-grant-remove`,
`folder-grants-save`, `folder-grants-cancel`, `folder-grants-error`. Cancel starts focused; Tab stays in the dialog,
Escape closes it and focus returns to its trigger.

A viewer sees `library-readonly-reason`, Open/Versions/Download and `library-copy` (Copy to My queries), with no
write/import actions or version restoration. An attempted linked-tab save is also refused by the engine with the
view-access reason. Administration › Shared folders (`admin/folders`, any administration permission) lists all
live shared roots (`admin-folders`, rows `admin-folder-row-{id}`), owners and grants; `admin-folder-access` opens
the same editor. The page checks its permission before any request, like the other Administration pages.

## 6. Editor integration

- **Saving to the library.** The new command `editor:save-to-library`, "Save to Saved queries…" (chord
  Ctrl+K, Ctrl+Q; in the palette and in the toolbar's View menu, which also holds Save as — the web editor has no File
  menu; the items are `view-save-to-library` and `view-library-open`), opens `library-save-dialog`:

  | Field | Test id | Default |
  | --- | --- | --- |
  | Name | `library-save-name` | the tab's document name |
  | Folder | `library-save-folder` | — |
  | Description | `library-save-description` | — |
  | Link this connection | `library-save-link` | on when connected |

  Buttons `library-save-confirm` and `library-save-cancel`; `library-save-link-detail` names the connection, or says why
  it cannot be linked. Shared connections use `shared:{id}` and reopen on their saved database if the user still
  has a grant. The library also reads the earlier `personal:shared:{id}` format. After a save the status bar notice says
  "Saved {name} to Saved queries.".

- **A tab opened from or saved to the library** is linked:
  - Its title is the query's name, with a library icon.
  - Ctrl+S (`editor:save`) saves back to the query.
  - Save as offers "To Saved queries…" and "Download .sql…" (`data-dialog-id="library-saveas"`, buttons
    `library-saveas-library` and `library-saveas-download`).
  - An unlinked tab keeps today's Save (download).
- **Conflict** (FR-038): `library-conflict-dialog`, with three buttons:

  | Button | Test id |
  | --- | --- |
  | Save mine as the newest version | `library-conflict-newest` |
  | Save as a copy | `library-conflict-copy` |
  | Cancel | `library-conflict-cancel`, the default and focused (FR-005 safety pattern) |

- **Opening from the palette.** The command `library:open`, "Open saved query…" (chord Ctrl+K, Ctrl+O), opens a
  palette list that searches the library (`library-open-picker`, `library-open-search`, items
  `library-open-item-{id}`, `library-open-cancel`). A query already open in a linked tab shows that tab.
- **The linked tab** carries the library icon `doc-library` (active tab), and its tooltip starts "Saved query:". The
  link (query id, version, folder) is kept in the tab's `tab:{id}` record.
- **A linked connection that is no longer usable**: the tab opens unconnected, and the status bar notice says
  "Opened without a connection: you no longer have access to {name}."

## 7. Execution, grid and AI in Team mode

- **Refusals** arrive as Error lines on the Messages tab, which the pane switches to, and as the status-bar outcome
  "Not run: permission". The existing line jump works. Texts are in statement-classes.md §4.
- **The grid** is read-only (no edit affordance; `results-readonly-reason` explains) when the user lacks `grid.edit`
  or `run.data` on that connection.
- **Without `ai.use`**:
  - the AI dock, the AI commands and ghost text are hidden;
  - Settings › AI assistance shows `ai-not-permitted`: "Your role does not include AI assistance.";
  - no provider call is made from this browser (FR-025).
- **Permission changes** (`AccountNotice{permissionsChanged}`) refresh all of the above without a reload.
- **As built (US4, 2026-11-26).** The read-only grid says "Read-only: your role does not include editing data in the
  results grid." (until US5 the role's permissions only; the engine refuses the Apply with the ipc-team.md §5 text). Without
  `ai.use` the AI button, the AI edge strip, the View menu's AI panel item and the AI dock are not shown, the
  `view:toggle-ai` command is off with the reason, ghost text asks nothing, and the AI client itself refuses every
  provider call and connection test. Roles page test ids: rows `admin-role-{id}` with `admin-role-builtin`,
  `admin-role-view` (built in) or `admin-role-edit` / `admin-role-delete` (custom), and `admin-role-copy`; Add
  `admin-role-add`; editor fields `admin-role-name`, groups `admin-role-group-administration` / `-work`, boxes
  `admin-role-permission-{id}`, `admin-role-save`, `admin-role-cancel`, `admin-role-problems`.

## 8. Connect dialog in Team mode

- **Two groups**: "Shared with you" (`conn-shared-{id}`, showing level and allowed databases) and "My connections"
  (`conn-personal-{id}`).
- **Adding a personal connection.** "Add connection" is visible only with `connections.personal`. Windows
  authentication is offered only when the browser is on the server: the handshake's `CanManageTeamHere` and the
  `RunsAs` user. Otherwise it is disabled, with the FR-032 text.
- **Choosing a shared connection** shows the database selector limited to its allowed databases. Test and Connect
  send `SharedConnectionId`; there are no credential fields.
- **As built (US5, 2026-11-26).** Rows `conn-shared-{id}` (name, server, level; `conn-shared-allowed`) and
  `conn-personal-{id}`, empty notes `conn-shared-empty` / `conn-personal-empty`; the shared pane `conn-shared-pane` with
  `conn-shared-database`, `conn-shared-level`; Test and Connect keep `conn-test-btn` / `conn-connect-btn`, Save and Delete
  are not shown for a shared row. Off the server a new connection starts on a login, and `conn-auth-windows` is disabled
  with `conn-auth-windows-refused`. In Team mode the saved connections are the account's on the server
  (`TeamSavedSqlConnectionStore`): nothing is written to IndexedDB. A revoked tab shows the engine's text as a toast and
  does not reconnect by itself; the grid is read-only on a read-only grant ("Read-only: your access to this shared
  connection is read only.").

## 9. History in Team mode

- **For non-administrators**: a notice (`history-admin-notice`) at the top: "Administrators can view your query
  history."
- **For `activity.review`**: a "User" picker (`history-user`) in the search bar, filled from `Directory` with
  `IncludeDeleted`. A deleted account reads "{username} (deleted account)". Another user's history is read-only: no
  favourite, rename or delete; open and compare work.
- **As built (US3, 2026-11-26).** The picker's first option is "My history". While reviewing, a banner
  (`history-review-banner`) says "You are reviewing the history of {user}. It is read-only.", and Remove older and
  Re-execute are hidden too (Copy, Open and Compare stay). An administrator without `activity.review` sees neither the
  notice nor the picker.

## 10. Administration (`/admin/*`, `Pages/Admin/*.razor`)

- **Layout.** A left list of pages: the topics of FR-006e, shown per permission. The first allowed page is the
  default.
- **What a non-administrator sees** at any `/admin` address: `admin-not-available`, with the page's title and the
  permission it needs (`admin-not-available-reason`: "Users needs the **Manage users** permission, which your account
  does not have."). The Administration pages the user may open stay listed, with `admin-not-available-editor` ("Open the
  Editor") and `admin-not-available-first` (the first page they may open). No request is sent. A first sign-in that
  lands on such a page opens the Editor instead and says why in the notification area (live QA 2026-12-02, QA-03).
- **Dialogs** (`Shared/ModalDialog.razor`; live QA QA-02): every Administration dialog moves focus inside on open, keeps
  Tab and Shift+Tab inside, closes on Escape and returns focus to its opener. A delete opens on Cancel.
- **Narrow screens** (live QA QA-01): below 1024 px the Users, Roles, Connections, Shared folders, Activity and Backups
  tables (`.akml-table--stack`) show one card per row, each value labelled, with the row's buttons on the last line.

| Page | Address | Permission | Content and main test ids |
| --- | --- | --- | --- |
| Users | `/admin/users` | `users.manage` | Table (`admin-users`, rows `admin-user-{id}`: name, username, roles, status, last sign-in, sessions). Add (`admin-user-add`), Edit, Disable/Enable, Unlock, Reset password (temporary password shown once with Copy), Require password change, Sign out everywhere, Delete (dialog with "Transfer private queries to…" or "Delete them"). Refusals for the last administrator are shown inline. |
| Roles | `/admin/roles` | `roles.manage` | List (`admin-roles`), editor (`admin-role-editor`) with permission checkboxes in two groups using the spec's wording; built-in roles read-only with "Copy"; the FR-024 note (`admin-roles-note`). |
| Connections (as built: rows `admin-connection-{id}`, `admin-connection-add` / `-edit` / `-access` / `-delete`; editor fields `admin-connection-name`, `-kind`, `-server`, `-port`, `-database`, `-allowed`, `-auth-sql` / `-auth-engine`, `-login`, `-password` with `admin-connection-password-stored`, `-trust` or `-sslmode`, `-test-result`, `-save`; grants rows `admin-connection-grant-{type}-{id}` with `-grant-level`, `-grant-principal`, `-grant-add`, `-grants-save`, `-grants-canwrite`) | `/admin/connections` | `connections.manage` | List (`admin-connections`), editor (`admin-connection-editor`): name, kind, server, port, default database, allowed databases, authentication (SQL login and password; or "This server's Windows account"). The password field shows "Stored. Leave empty to keep it." Test (`admin-connection-test`) shows the result and the R12 warning (`admin-connection-canwrite`). Grants editor (`admin-connection-grants`): role or user, plus level. |
| Shared folders | `/admin/folders` | any administrator permission | Every shared folder, its owner and its grants; open the grants editor. |
| Activity | `/admin/activity` | `activity.review` | Tabs: **Audit log** (`admin-audit`: filters user, event, connection, dates, text; paged table, where a deleted account reads "{username} (deleted account)"; row detail; Export CSV `admin-audit-export`, labelled "Contains personal data"); **History** (opens `/history?user={id}`); **Saved queries** (opens `/saved-queries?review={id}`). |

**As built (US7, 2026-11-27).** Activity uses the shared keyboard tab strip. Audit dates are explicitly UTC; the event
filter accepts comma-separated catalogue names. Apply filters starts a fresh snapshot. Previous and Next use
the same snapshot and the returned page lengths. Row details expand inline, keeping SQL/details as escaped text. CSV uses `IFileDownloader`, paged
snapshot searches, correct quoting and a leading apostrophe for spreadsheet formula prefixes. A failed page produces
an error without a partial download. Directory is requested with `IncludeDeleted`, and username snapshots acquire
the deleted-account suffix in both the table and CSV. The History and Saved queries links apply their query-string
target only for activity.review; both pages show their existing read-only review banner.

Automation identifiers: `activity-tab-audit|history|saved`, `audit-user|events|connection|from|to|text`, `audit-filter`,
`audit-previous|next`, `audit-row-{id}`, `audit-detail-{id}`, `audit-detail-content-{id}`, and `audit-export` (inside the
contract's `admin-audit-export` wrapper).
| Backups | `/admin/backups` | `team.manage` | Status (last success or failure, next due; `admin-backup-status`), passphrase set or change (`admin-backup-passphrase`), folder (`admin-backup-folder`), Back up now (`admin-backup-now`), list with Download (`admin-backup-download-{name}`). Beside the passphrase (`admin-backup-passphrase-note`): "Without the passphrase, a backup can't be read. Keep it somewhere safe." (FR-006b). The "Restore" text names the support tool command. |
| Security | `/admin/security` | `team.manage` | The policy form (data-model §1.2) with ranges, Save (`admin-policy-save`). |
| Team mode | `/admin/team-mode` | `team.manage` | State, owner, "Turn off Team mode" (`admin-team-disable`; on the server only; typed confirmation `TURN OFF`; the consequences listed, including "Running statements get 30 seconds to finish."). |

**A failed backup** shows a banner on every Administration page for `team.manage` holders (`admin-backup-failed`)
until a backup succeeds (FR-006d).

**As built (Backups, 2026-11-30).** The shared Administration frame loads backup status only for `team.manage`
holders when the page opens or account permissions change. Backups updates that frame after each action, so a
successful manual backup clears the current banner immediately. Refresh reloads the status and file list. The
passphrase updates while typing, is cleared when submitted and is never persisted by the page. Downloads collect
ordered binary chunks and call `downloadBytes(name, chunks)` to create one Blob, without a base64 conversion;
incomplete or changed-length responses produce an error without saving a partial file. Additional controls are
`admin-backup-passphrase-save`, `admin-backup-folder-save`, `admin-backup-refresh`, `admin-backup-list` and
`admin-backup-message`. The Restore text names the server-side CLI and loss of later data/audit entries.

## 11. Browser storage (R19)

- **The JS side.** `akml-indexeddb.js`:
  - `DB_VERSION` 6 adds the store `teamAuth`;
  - `selectUserDatabase(name)` must be called before the first store access;
  - global stores are `connections`, `pairingTokens`, `keyMaterial` and `teamAuth`;
  - `deleteUserDatabase(name)`.
- **Node test.** `akml-indexeddb.userdb.test.mjs` checks routing, deletion and the version-change behaviour for two
  databases.
- **`IBrowserUserData`** (C#) picks the database at start-up from `teamAuth` and exposes `RemoveThisBrowsersDataAsync`.

## 12. Settings that follow the user (R18)

- **`IPreferencesSync`**: at start-up in Team mode, `get`; import when newer; then push changes after 2 s of quiet.
  It covers only the General, Editor, Format, Queries and Code analysis sections.
- **The one-time import offer** (`legacy-import-dialog`) lists counts (settings sections, styles, snippets, saved
  connections), with Import (`legacy-import-accept`) and "Not now" (`legacy-import-decline`). Whatever is chosen is
  recorded in `teamAuth/legacyImport` and never offered again on this browser.

## 13. Snippets and Format styles pages in Team mode

- Both list **Mine**, **Team** (read-only, badge "Team") and **Built-in**.
- **For `team.publish` holders**: "Publish to team" and "Remove from team" (`snippet-publish`, `style-publish`,
  `snippet-unpublish`, `style-unpublish`).

### As built (US8, 2026-11-28)

- TeamGate completes the initial settings pull before mounting the workspace. PreferencesSync remembers the server
  timestamp in the account database, suppresses pull echoes and debounces changes for two seconds. The section
  allowlist is `general`, `editor`, `format`, `queries`, `codeAnalysis`; layout, AI settings and secrets stay out.
- In Team mode styles and snippet bodies use the engine as their authoritative store. Built-in style edits become
  private engine overrides; active style identifiers are canonical and portable to another browser. Team content
  is read-only in the ordinary editors; styles offer Save as to make a private copy.
  Publishers can remove the shared copy even when their private style of the same name takes precedence in the list.
- The legacy offer follows the first-sign-in notice. It counts global data through a read-only global-store API,
  without changing the selected account database. Import copies allowed settings, custom styles/snippets and
  permitted personal connection definitions; it never copies passwords. Connection TLS options use the existing
  mapping. Style name collisions receive an `(imported N)` suffix and the old active style maps to the imported copy.
  Results show imported/skipped counts. Either decision is recorded once for the browser, leaving every original
  record intact. Escape chooses Not now; focus starts there and Tab stays inside the dialog.
