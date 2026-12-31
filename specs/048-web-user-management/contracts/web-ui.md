# Contract: Web edition interface for Team mode and saved queries

**Feature**: [../spec.md](../spec.md) User Stories 1–8, FR-003, FR-006e, FR-014, FR-018, FR-044, FR-050–FR-052 ·
**Research**: R18–R20

Test ids are the selectors the Playwright and bUnit tests use. Every new page passes the axe gate of spec 047 (all
three themes) and is fully keyboard operable: dialogs use the existing `IDialogService` focus stack, and lists use
the existing patterns.

**On every page (as built after the UI test of 2026-12-29).**

- **Tab titles (VA-4)** are "{page} — AKML SQL", with an em dash: "Sign in — AKML SQL", "Queries — Settings — AKML SQL",
  and in the editor "{document}* — {server}.{database} — AKML SQL". While the page loads it is "AKML SQL".
- **Labels (VA-4).** Edit…, Rename…, Delete… and the other buttons that ask before they change an item end in "…"; the confirm
  button in the dialog does not. Without it stay: a button that names what it shows ("Who can use it", "Who has access",
  "View", "Versions"), one that adds something ("Add user", "New"), "Edit" of an AI agent (its form is in the page), "Publish to
  team" (it asks only when there is something to decide, such as unsaved changes) and "Discard" above a results grid. Something that ships with AKML
  is "Built-in". In a page header New and Add have a plus, a new folder its own sign and Import an arrow up; every Refresh button has the
  same sign. The Settings page's own Restore, Export and Import have words only. `SiblingPagesTests` holds the pages to the
  tab titles, to Edit…, Rename… and Delete…, and to the Refresh sign. A group heading of a list is one shared style
  (`.akml-list-group`); a group with nothing in it is left out.
- **A busy button (WD-1)** is `aria-disabled`, not `disabled`, so it keeps the focus. It looks like a disabled one, also under
  the pointer, and still takes the press, which its handler ignores: with `pointer-events: none` the second click of a double
  click went to what is behind the button. The one rule is in `shell.css`; no page has its own (`Busy_buttons_have_one_rule`).
- **A row under the pointer (WD-3)** writes its quiet text in the primary colour: the quiet one is 4.04:1 on the dark hover
  fill. The row, also one of the results grid (NULL), sets `--akml-text-secondary` for itself, so a new column needs nothing of its own. In high contrast the hover and
  selection fills are the colour of the text, so whatever takes one has a rule there with `--akml-text-onaccent`
  (`Everything_with_a_hover_or_selection_fill_has_a_text_colour_for_it_in_high_contrast`).

## 1. The gate (`Shared/TeamGate.razor` in `MainLayout`)

| Condition | Renders | Test id |
| --- | --- | --- |
| Engine not yet answered, and a page engine is known, or the page manifest says `teamMode: true`, or Team mode is remembered (≤ 2 s; with Team mode known and the first attempt still under way, ≤ 10 s) | "Connecting to the AKML server…" panel only | `team-connecting` |
| Team mode on, no valid session | Sign-in page only: no header nav, no editor, no status bar | `signin-page` |
| Team mode known (manifest `teamMode: true` or remembered in `teamAuth`), engine unreachable; also for a browser that has never reached the server | Sign-in page with "Can't reach the AKML server. This page keeps trying by itself, and what you typed stays here.", the time of the next try and Try now | `signin-unreachable` |
| Workspace was open and the server is out of reach | The workspace, inert, under one dialog: "Can't reach the AKML server. This page keeps trying by itself, and your work on it is kept.", the time of the next try and Try now | `team-reconnecting`, `server-retry-when`, `server-retry-now` |
| The browser does not store data for this address (Team mode or not) | Only the page that says so, before anything starts (`App.razor`, `Shared/StorageBlocked.razor`) | `storage-blocked`, `storage-detail`, `storage-reload` |
| Session valid, password change due | Change-password page only. When it becomes due while the workspace is open, the page covers it (see below). | `password-change-page`, `password-due` |
| Session valid, first sign-in | Workspace, plus a one-time dialog: "Administrators can view your query history and your private saved queries." Focus starts on OK; Escape dismisses it as OK does (UI review 2026-12-03, TV3). | `first-signin-notice`, `first-signin-ok` |
| Otherwise | The workspace as today | — |

**Sign-in page** (`Pages/SignIn.razor`, rendered by the gate). A direct visit to `/signin` enters `/editor` after
authentication and any required password change. Signing in from a protected page returns to that page.

| Element | Test id |
| --- | --- |
| Username | `signin-username` |
| Password | `signin-password` |
| Show password (checkbox) | `signin-show-password` |
| Sign in | `signin-submit` |
| Error line (`role="alert"`) | `signin-error` |
| The refused password had a space at its start or end | `signin-space-hint` |
| How to start, on a page that came in place of work | `signin-keys-hint` |
| Ended-session reason, or that Team mode was turned on | `signin-reason` |
| Another tab is signed in, as somebody else or while something is typed here | `signin-elsewhere` |
| Continue as … | `signin-elsewhere-continue` |
| "Help" link to `akml.khamis.work/docs/topics/team-mode` | `signin-help` |

Enter submits. While waiting, the button reads "Signing in…" and is `aria-disabled`, so it keeps the focus; a second press does nothing.

**Change password** (`Pages/ChangePassword.razor`):

| Element | Test id |
| --- | --- |
| Current password | `password-current` |
| New password | `password-new` |
| Confirm new password | `password-confirm` |
| Show passwords (checkbox) | `password-show` |
| How to start, on a page that came in place of work | `password-keys-hint` |
| Live policy hints (minimum length; not the username) | `password-rules` |
| Change password | `password-submit` |
| Problems list | `password-problems` |
| Sign out (the page) | `password-signout` |
| Cancel (in Settings › Account; Escape does the same) | `password-cancel` |

**After a successful sign-in, sign-out or account switch** the app stores or clears the token and **reloads**
(R19). There is no in-place swap.

**As built after the review of PR #262 (2026-12-03):**

- **A page that cannot keep a sign-in (R41, FR-017).** A page opened over plain HTTP by a name other than localhost is
  not a secure context: the browser gives it no Web Crypto, so the token could live in memory only and the reload would
  discard it. `ITeamAccount.SignInAsync` refuses there before the password is sent: "This page was opened over plain
  HTTP from another computer, so the browser cannot keep your sign-in. Open the site's HTTPS address, then sign in."
  (`signin-error`). `ITeamAccount.CanSignInHereAsync()` tells the page the same before anything is typed.
  `EnableTeamModeAsync` refuses the same way, with a problem that names localhost and the HTTPS address.
- **The socket is lost while the sign-in page is shown (R43).** The bridge dials again on its usual backoff, with this
  page's own token if it has one, and ends in `SignInRequired` again when the server is back. A disconnect that was
  asked for dials nothing.
- **Which engine a sign-in belongs to (R44).** The engine the bridge is connected to (`IEngineBridge.ConnectedEngine`),
  which Settings › Connections can point at another engine than the page started on. That engine is saved if it was
  not, and becomes the active one, so the reload starts on it. Another engine's Team state never clears the page's own
  record. Connect to an engine this browser keeps a sign-in for asks that engine first, on a connection of its own that
  is closed again (`IKeptSignIn`; the token never goes over the page's own bridge). When the engine takes the sign-in, it
  becomes the active one and the page loads again, so it opens with that sign-in and asks for no password (ER-7). When the
  engine does not take it any more (the session ended, the account was disabled), its sign-in page appears as for an engine
  without one, and a reload goes back to the engine the page came from.
- **Two tabs, two accounts (R16).** The `teamAuth` record is one per engine and names whoever signed in last. A page
  keeps the database it chose at start-up. Signing out leaves a record that now names another account, and
  "remove this browser's data" deletes the page's own database, never the record's.

**As built after the UI test of 2026-12-29:**

- **Refusals of the change-password form (SI-5, SI-20).** The page checks what it can before it asks the engine: an empty
  current password, the length, the username, two different new passwords. Each problem marks the box it is about
  (`aria-invalid`, `aria-describedby` names its list item) and the first one takes the focus with its text selected. A
  refusal about no box (the server is out of reach) marks none. `password-problems` and `team-enable-problems` are a
  `role="alert"` element around the list, so the list keeps its own role.
- **Seeing what is typed (SI-18).** Both pages have a checkbox that shows the passwords. A password is always sent as it was
  typed; when a refused one had a space at its start or end, the page says so.
- **In Settings › Account (SI-19)** the form closes after the change and on Cancel or Escape, and the focus returns to
  `account-change-password`. The result is `password-changed` above that button, and the sessions are read again.
  The second press of a double click on `account-change-password` does nothing (`akml-ui.js` `holdSecondPress`).
- **While the engine answers** the buttons of the change-password form are `aria-disabled`, so they keep the focus. Enter held
  down sends either form once (`holdEnterRepeats`), so a refusal stays until it is read.
- **Why the session ended (SI-13).** The engine can say it only while the browser still has the token. `teamAuth` keeps the
  sentence (`endedReason`), so `signin-reason` shows it after every reload and the next day, until somebody signs in there or
  Team mode is turned off. A sign-out in this browser leaves no reason. The sentence of the open page's own notice comes first,
  then the engine's answer, then the stored one, then the one about Team mode.
- **Team mode went on (SI-12).** A browser that used the engine without Team mode is told so in `signin-reason`, on the open
  page and after a reload, until somebody signs in there. A reason from the engine comes first. A connection that was used
  (`LastConnectedAt`) and has no `teamAuth` record is from a version before Team mode and counts as used without it. A browser
  that never used the engine before is told nothing.
- **Username and focus (SI-14).** The username of this page's last session, or of the last sign-in in this browser, is filled in
  (`ITeamAccount.LastUsername`; "remove this browser's data" forgets it) and the password has the focus on a page that was just
  opened. When the page comes in place of a workspace somebody pressed a key or clicked in, the card itself has the focus and the
  keys go nowhere (`akml-ui.js` `focusAfterWork`), because SQL that is still being typed would be sent as a sign-in line by line
  and lock the account. `signin-keys-hint` says how to start: a click on a box, or Tab, which counts only when nothing was typed for
  two seconds and goes to the password (to the username when none is filled in). No timer moves the focus. The same holds for the
  change-password page outside Settings (`password-keys-hint`), and for the sign-in page when a session ends while somebody uses that
  page: the rest of the new password was sent as a sign-in (LE-6). An empty box is named, marked and focused: "Enter your password.", "Enter your username." or both.
- **Theme (SI-15).** After a sign-out the sign-in page keeps the theme this browser showed last (the mirror that
  `akml-theme-boot.js` reads). The next person gets the theme of their own account; "remove this browser's data" goes back to
  the system's.
- **One outage, one state (CN-9).** The bridge's own reconnect loop is the only one that dials a lost engine
  (`IEngineBridge.IsReconnecting`, `NextRetryAt`, `RetryNow`). The gate shows one sentence for the whole outage and
  `Shared/ServerRetry` shows "Next try in N s." or "Trying now…", with **Try now** (also when the tab is shown again or the
  browser comes back online). An attempt without an answer ends after 15 seconds. The cover is a dialog: Tab stays in it.
- **Another engine (CN-9).** Adding or connecting an engine in Settings › Connections is the person's own choice, not an outage:
  nothing covers the form. It says "Connecting to host:port…" (`engine-connecting`), takes one attempt at a time, and gives up after
  15 seconds; **Cancel** (`engine-add-cancel`) ends the attempt and keeps the form. After a failed attempt the page goes back to its
  own engine by itself. While somebody else is dialling, neither the reconnect loop nor auto-connect dials beside them.
- **Focus (CN-8).** `keepFocusOverInert` (`akml-ui.js`) moves the focus to the cover when the workspace becomes inert, and back
  when it ends: to the element that had it, with the caret; when that is gone, to its dialog, else to the open dialog, else to the
  page's heading. A field with `data-keeps-open` (the results grid's cell editor) does not hear that it lost the focus meanwhile,
  so a value typed half way is neither applied nor closed. It watches the `inert` attribute, so it serves every overlay that makes the workspace inert. Keys of the page and
  of the editor do nothing meanwhile.
- **Sign-in while the server is away (SI-16).** The same form stays through "reachable" and "out of reach", so the typed
  username, password and the focus stay. Sign in is `aria-disabled` while the server is away. A sign-in that got no answer says "The
  AKML server did not answer, so you are not signed in. Press Sign in again when the server is back.", keeps the password and marks no
  box. `aria-invalid` is on the password after a refusal, and on each box that was left empty; the first of
  those gets the focus. When the server is back and the focus went with **Try now**, the box that had it last has it again, else
  the password, or the username while that is empty (CD-1).
- **A sign-in in another tab (CD-2).** A tab on the sign-in page follows it by itself: it loads again, signed in, while its password
  is empty and its username is empty or the same person's. It also follows when Team mode was turned on in the other tab. Otherwise
  it keeps what it has and says "Another tab of this browser is signed in as {username}." with **Continue as {username}**. The rule
  goes by the stored record: a sign-in counts when its token is another one than the tab knew
  (`IBrowserUserData.SignedInElsewhereAsync`). So a tab that was signed out on purpose, or whose session was refused, does not load
  again for ever, and two tabs can still hold two accounts (R16). An open workspace never changes its account: its session ends or
  stays. For another person the page's address loses its query, as after a sign-out (AD-42). When the other tab signs out again the
  offer goes; if **Continue as** had the focus, the box that had it last has it again, else the password, or the username while that is empty.
  When the browser refuses the change, the page stays and says "This tab could not take over the sign-in of the other tab. Sign in here."
- **The password was changed (CD-6).** "Your password was changed. Any other sessions were signed out.", on the page and in
  Settings › Account (`ChangePassword.ChangedText`). No rule of `password-rules` is met while the new password is empty.
- **Team mode turned off on a server open to the network (SI-23).** There the handshake answers `PinRequired` with Team mode off.
  A page of a signed-in user takes that as "Team mode ended", as it takes a normal answer: it reloads into the single-user
  workspace and says so once, with "To go on without Team mode, pair this browser with the server's PIN in Settings › Connections."
  A page that showed the sign-in form says "Team mode was turned off on this AKML server, so there is no sign-in any more. What you
  keep in an account here is back when Team mode is on again and you sign in.", with the same sentence about the PIN. Auto-connect
  reports a reconnect that ended at the PIN as "Needs pairing", with **Set up engine**.
- **Blocked site data (CN-20).** `Program.cs` opens the database once before anything reads it (`IIndexedDbAdapter.ProbeAsync`,
  `Problem`). When that fails nothing else starts: no store is read and no engine is dialled. The page names the address, says to
  allow cookies and site data for it, quotes the browser's answer and offers Reload. An upgrade that another tab holds up, a
  database of a newer version and a full disk get a text of their own.

**As built after the UI test of 2026-12-29 (AD-2): a password change required while someone works.** The engine tells the
person's open pages (`permissionsChanged`), and the change-password page covers the workspace at once
(`Shared/PasswordDueOverlay`, `password-due`): "An administrator asked you to choose a new password. Your work on this page
is kept. If you sign out instead, changes that are not saved or applied are lost." The workspace stays loaded but out of
reach under it, with the open queries, grid edits and dialogs; after the change the focus returns to where it was, or to a
question that opened meanwhile. A run that the engine refuses for this reason shows the engine's words, not a lost
connection.

- **The page stays the page.** Back, Forward and every other navigation in the app do nothing under the cover (`TeamGate`).
- **Requests on their way.** `IEngineBridge.SendAsync` keeps a request that is refused because a new password is due
  (`PasswordChangeTexts.Due`) and sends it again after the change, so a page that was loading gets its data. Not kept:
  `ExecuteQuery`, `ExecuteParse`, `ExecuteCancel` and `ApplyChanges`, which never run by themselves later. A time limit
  for the answer does not count the wait. The end of the session cancels it; Disconnect gives the refusal back.
- **The refusal asks for the account** (`PasswordChangeRequired`), so the cover comes also when the notice was missed.
- **An outage meanwhile.** The reconnect state covers the change-password page too, which is inert as long; its box has the focus
  again when the server is back (`keepFocusOverInert`). The page as a page of its own, at a first sign-in, is covered the same way
  and stays: "Can't reach the AKML server. This page keeps trying by itself, and what you typed stays here."
- **The keyboard (LE-6).** The cover takes the focus from a dialog of the workspace too, which lies under it; the sign-in page
  leaves it to a dialog above the page (`focusAfterWork`).
- **Sign out on the cover** asks first about what would be lost, as the account menu does (§2), in a question of its own
  (`password-due-signout`; Cancel `password-due-stay`, go on `password-due-discard`), and adds that nothing of it is lost when
  a new password is chosen. Once the session is over no page asks about unsaved work any more (`IUnappliedEdits.IsLeaving`,
  `UnsavedLock`): the question would hold up the reload.
- The dialogs, the command palette and the notices are inside the gate's workspace, so they are out of reach under the cover
  and gone on the sign-in page.

The other tabs of the same browser share the session and open again by themselves; the person's other browsers
are signed out, as after any password change.

**As built after the UI test of 2026-12-29 (FS-1): a browser whose storage is full.** Every write to IndexedDB fails there.

- **Sign-in.** The server accepts it and the browser cannot store it. The page ends the new session at the server, keeps the
  username and the password, marks no box and says: "This browser's storage is full, so it cannot keep your sign-in, and you are
  not signed in. Free some space on this computer, or clear this site's data in the browser's settings, then sign in again.
  Clearing it deletes the query tabs and AI agents kept in this browser." For any other failed write it says "This browser could
  not store your sign-in, so you are not signed in. Try again. …". A sign-in for the open page only is not offered: the
  reload that opens the account's own database (R19) would lose it.
- **Turning Team mode on** succeeds at the server and the page loads again. When the owner's sign-in could not be stored it opens as
  the sign-in page, which says that Team mode was turned on.
- **Data that was to be removed and may still be here** (`signin-unremoved`, a `role="status"`): "The data of {username} was to be
  removed from this browser and may still be here: …", with **Try again** (`signin-unremoved-retry`; "Removing…" and `aria-disabled` while
  it runs). A try that did not remove it adds "Not removed yet."; one that did shows `signin-removed`. See §11.
- **When the owner of that data signs in again**, the removal is finished first, before the browser remembers the sign-in. While
  another window still holds the data, the new session is ended at the server, the username and the password stay, and the form
  says: "Your data in this browser is still being removed, so you are not signed in. Close the other AKML SQL tabs and windows of
  this browser, then sign in again." The page that opens after the sign-in would otherwise wait for that window and say that the server is out of
  reach. Data of another account keeps nobody out.
- While a sign-out goes on under this page, the button says "Signing out…", the boxes are read-only and Enter sends nothing.

**As built after the UI test of 2026-12-29 (FS-2): a password change without an answer** (`ITeamAccount.LostPasswordChange`).

- A change that was sent and got no answer says "The connection was lost before the AKML server answered. Your password may have
  been changed: if the old one no longer works, sign in with the new one." The current password is emptied, so that the next press
  is not the same one by habit. One that was never sent says "Can't reach the AKML server."
- Until the server takes a password from this page, every refusal of the current password, and an empty one, adds "The connection
  was lost during an earlier change, before the AKML server answered. Your password may have been changed: …" as a problem of its own that marks no box.
- **A change that was due** is followed once the server is back, because the account says whether it still is.
  - No longer due: the change was made. The workspace opens, or comes out from under the cover, with "Your password was changed to
    the new one you entered before the connection was lost. Any other sessions were signed out.", a notification that stays until
    it is dismissed. That can come late: a slow server may still be making the change when the page is back, and then notifies
    this session (`AccountNotice`, `permissionsChanged`).
  - Still due: that alone does not prove that the change was not made. The page asks for the account once more after 2 seconds and then
    says, with everything typed still there: "Your password has not been changed yet: the connection was lost before the AKML
    server answered. Press Change password again."
  - The next press reads the account first, and again after a refused current password. When the change was made meanwhile, the old
    password is not sent, or its refusal is not shown: a wrong password counts towards the lock of the account.

## 2. Status bar and account menu

- **`status-account`**: the display name and an account menu.
- **The menu** (`account-menu`) holds:

  | Item | Test id |
  | --- | --- |
  | Account settings | `account-menu-settings` |
  | Sign out | `account-menu-signout` |
  | Sign out and remove this browser's data | `account-menu-signout-remove` (confirmation dialog) |

- **Keys** (UI test of 2026-12-29, SI-17): as in the other menus, Escape and Tab close it and the focus goes back to the
  account button. A held Enter that opened the menu runs nothing in it. A mouse press on the menu's edge or beside the menu
  leaves the focus on the item, so the keys go on working (CD-3).
- **The question of the third item** (as built after the UI test of 2026-12-29, SI-8) says what is deleted for good, because
  no server has a copy: the query tabs with unsaved SQL, the AI agents with their API keys, the AI settings (privacy and
  ghost text), the AI chats and the layout. It also says what stays on the AKML server: saved queries, history, snippets, styles and saved connections.
- **Idle sign-out** (as built after the UI test of 2026-12-29, SI-21; `Shared/IdleWatch.razor`): about a minute before the
  policy's idle time ends the session, every window of it shows the warning "You will be signed out in about a minute, because
  nothing was done here for a while. Press a key or click anywhere to stay signed in." until one of them is used. Moving the
  pointer alone is not use. The warning goes with the session.
- **`status-login`** (the Windows user, spec 047) stays.
- The account segment shrinks after the message and before the versions, following the 2026-11-23 rule.

**As built after the UI test of 2026-12-29 (SI-1, CN-11, AD-35).** Signing out ends in a reload, so it asks before anything is
sent about all that goes with the page, in one question (`Services/LeaveQuestion.cs`):

- changes in the results grids that are not applied: "Discard 2 pending edits?", **Keep editing** / **Discard and sign out**;
  after an Apply without an answer the question says that they may already be saved;
- unsaved changes of the open page (a snippet, a format style, an AI agent, the security policy: `UnsavedLock.What`), and
  every query that is not saved while the browser cannot keep the query tabs: "Sign out without saving?", **Cancel** /
  **Sign out**, with a list when it is more than one thing.

"Sign out and remove this browser's data" names the edits and the unsaved changes in its own confirmation. Turning Team mode
on or off asks the same way. Once a session is over nothing asks any more: the reload passes the editor's navigation check (`IUnappliedEdits.IsLeaving`), also when Team mode was turned off under a member.
The command palette, the Connect to database dialog, the saved-query dialogs and the question dialogs are part of what
the gate shows, so none of them stays over the sign-in page.

**As built after the UI test of 2026-12-29 (FS-1).** Signing out does each step on its own and always ends in the reload: the
session at the server, the data of this browser when that was asked for, the remembered sign-in. A step that the browser refuses,
because its storage is full, does not stop the next one. What the server says about the end of the session is not shown on the way.

**As built after the UI test of 2026-12-29 (CB-3): `status-connection`** reads "{connection} · {database}" for a shared connection, on
every page. Until the list of shared connections is read it says "Shared connection · {database}"; the server is named only in the
tooltip, beside the name.

**Retry (CN-9).** Without Team mode nothing covers the page after a link drop. While the bridge dials by itself the status bar offers
**Retry** (`engine-retry`) with the seconds until the next try, also when the pill says "Cached". When the words beside the pill
count already ("Reconnecting · next try in 4s"), the button does not. There is never more than one.

## 3. Navigation

| Place | Title | Address | Shown when |
| --- | --- | --- | --- |
| `saved` | Saved queries | `/saved-queries` | the engine advertises `library.v1` |
| `admin` | Administration | `/admin` | Team mode on and the user holds any administrator permission |

The navigation test ids `nav-saved` and `nav-admin` follow the existing `nav-{id}` pattern.

**Skip to content** (`skip-to-content`, `Shared/SkipLink.razor`; as built after the UI test of 2026-12-29, CD-5) is the first thing Tab
reaches in the header, with and without Team mode, and is seen only while it has the focus. It moves the focus to the SQL editor, in
Settings to the title of the open section, after the list of sections, and on the other pages, or while the results fill the editor page, to the title (`akml-ui.js`
`skipToContent`; a page marks another place with `data-skip-target`). It is part of the workspace, so it is not on the sign-in page and cannot
be reached under a cover. Code that looks for a place for the focus passes it over (`focusFirst`).

## 4. Settings

| Section id | Title | Shown when | Content |
| --- | --- | --- | --- |
| `account` | Account | Team mode on | Display name and username (read-only); Change password (`account-change-password`; result `password-changed`); "Your sessions" list (`account-sessions`, rows `account-session-{id}`, "This session" marked, `account-session-end-{id}`); Sign out everywhere else (`account-signout-others`) |
| `team` | Team mode | Engine advertises `team.v1` and Team mode is off | State text. When `CanManageTeamHere`, the "Turn on Team mode" form: owner username, display name, password, confirm, backup passphrase, confirm passphrase; the warning "Browsers paired with this AKML server will be disconnected and must sign in. Running statements get 30 seconds to finish." (amendment A2), below it what the browser's own data does (`team-enable-stays`, see as built); button `team-enable` (`team-enable-form`). Otherwise `team-enable-unavailable`: "Turn on Team mode from a browser on the AKML server itself, or with the support tool." |

The Connections section hides paired browsers in Team mode, because no pairings exist then.

**Name (AD-36), as built after the UI test of 2026-12-29:** a name that an administrator changes shows here while the page is open.

**"Your sessions", as built after the UI test of 2026-12-29 (SI-6, SI-7, SI-24):**

- A session is called by its browser and system ("Edge on Windows"), which the page sends with the sign-in and with turning
  Team mode on (`IEngineBridge.BrowserLabel` without the page's address; "Web edition" when the browser does not say). The
  engine keeps it as one line of at most 100 characters. Sessions from before keep the name they have.
- End is named "End the session on {browser}, signed in {time}". It asks first (`account-session-end-confirm`) and names the
  browser, the address and the sign-in time. Sign out everywhere else asks too (`account-signout-others-confirm`), says how
  many sessions end, and also ends those that started since the list was read.
- A notification says what happened, also that a session had already ended. The focus goes to the next session's End.
- A list that cannot be read shows the reason and Try again (`account-sessions-retry`) over the list that was read last. It is
  read again after a password change, which ends the other sessions.
- Below 1024 px the table becomes cards, as in Administration, and a long name or username wraps.

**As built after the UI test of 2026-12-29 (SI-2).** `team-enable-stays` says what becomes of this browser's own data:
once Team mode is on the browser asks whether to bring its open query tabs, settings, styles, snippets and saved
connections (§12); when it was asked before, that it is not asked again and the data stays behind; when an import stopped half way,
that it goes on when that person signs in here again, and that nobody else is asked. In every case AI
agents are not brought along, because of the API keys stored with them, and what stays behind is there again when Team
mode is off.

**As built after the UI test of 2026-12-29 (SI-9, SI-20).** The rules stand beside the boxes before anything is sent
(`team-username-rule`, `team-password-rules`, `team-passphrase-rules`, each Met / Not met). One press names every problem at its box
(`team-problem-username`, `-displayname`, `-password`, `-passwordconfirm`, `-passphrase`, `-passphraseconfirm`; `aria-invalid` and
`aria-describedby` on the box), the focus goes to the first wrong box, and `team-enable-problems` holds the whole list for a screen
reader; it shows on screen only when a problem belongs to no box. The page itself refuses confirmations that do not match, together
with everything else it can tell; otherwise the engine answers with all its problems at once (`ProblemFields`), a common password
included. Typing in a box removes what was said about it. The display name is optional, and says so. Turning on again never sends an empty password,
because each would count towards the lock of the owner's account, and a wrong one is emptied. Which of the two forms it is only the
engine knows: until it has answered the section shows "Loading…" (`team-section-loading`), and when it did not, the reason with "Try
again" (`team-section-error`, `team-section-retry`), also after 15 seconds without an answer. An empty password is never sent, whichever form it is.

**The address of a section (`/settings/{id}`).** Which sections there are depends on the engine. On a slow link the page shows General
until it has answered, and then the section of the address.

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

**Import `.sql` files** (`library-import`): a file picker, with results "Imported 12 to My queries. Skipped 1: big.sql
(over 10 MB)."

**Recently deleted**: restore (`library-restore`) and "Delete permanently…" (confirmed). Text: "Items here are removed
for good after 30 days." A recycled shared folder offers "Delete permanently…" only to its owner and administrators
(`Kind == shared` and `Access != owner` hides `library-purge`; the engine refuses it for anyone else); others can
restore it. Private folders and queries keep both actions (UI review 2026-12-03, R14).

**Notice for non-administrators in Team mode** (`library-admin-notice`): "Administrators can view your private saved
queries."

**Versions dialog** (`library-versions-dialog`):

- The version list.
- "Compare" of two selected versions. The History page's version comparison is extracted into
  `Shared/TextCompareView.razor`, so both pages use it. Lines that differ are marked with a sign and a fill
  (`data-diff` = same, changed, added, removed or filler) over Core `LineDiff`, under a one-line summary
  (`text-compare-summary`, e.g. "1 line changed, 1 added.") (UI review 2026-12-03, TM8).
- The dialog takes the focus, keeps Tab inside it and gives the focus back when it closes (akml-ui.js focus stack;
  UI review 2026-12-03, PS6).
- "Restore this version", which saves it as the newest.
- As built after the UI test of 2026-12-29 (LQ-35): a Compare or Restore that fails says so in `library-versions-message`, above
  the list, where it does not scroll away. The list and the ticks stay, the pressed button keeps the focus (`aria-disabled` while it
  works), and the message goes with the next try. A first read that fails offers Try again (`library-versions-retry`); until it is
  there the dialog says "Loading…" (`library-versions-loading`). Closing the dialog does not take back a Restore that was sent: the
  message "Restored as version {n} of {name}." comes when it is done, and the versions of another query opened meanwhile stay open.
  A long name wraps inside the dialog, in its title and in the list.

**An empty state** for each tree node.

**As built after the UI test of 2026-12-29.** Dates here, in the Versions dialog and in Settings › Account are local time as
`yyyy-MM-dd HH:mm` (`Services/LocalTime`, VA-3). "Move to" shortens a long folder path in the middle, so its last folder
stays readable, and a path or a folder name in the tree has its full text as a tooltip (LQ-25).

- **One press, one action (LQ-3, LQ-34).** While an action of a row runs, its buttons are `aria-disabled` and a second press
  does nothing. After the rows moved, a press on the same spot (by key: on the same item) is ignored for 300 ms, and for 500 ms
  after the first press; after a menu command or a confirmed dialog every row ignores presses for 500 ms. A press on another
  row counts, and choosing another folder ends the wait. The commands of a row's or a folder's menu count as actions of it: the
  button that opens the menu is `aria-disabled` until the answer. For a folder "Deleting…" or "Moving…" stands beside that button
  (`library-folder-busy`, role=status), and a deleted folder leaves the tree with the answer, not with the next list.
- **Focus (LQ-3, LQ-32, AD-26).** When a row goes (deleted, moved, restored, deleted permanently) the focus moves to the name
  in the next row, else in the one before, else to the place shown in the tree (the search box in a search); never to a button
  that deletes or restores. After a rename or a restored version it stays with the query; when the query left the list with it (its
  name no longer matches the search) the same order applies.
- **A name the folder already has (ER-4).** The library keeps two queries of one name, so nothing is refused. The save dialog and
  the Rename prompt say it under the box (any letter case, spaces around it ignored; `dialog-warning` in the prompt). "Move to"
  asks nothing: its message says that the folder already had the name and now has both.
- **Folders (LQ-14, LQ-32).** Deleting a folder names the number of queries in it, and for a shared folder that everyone who has
  access loses it. The page then shows the folder above. Deleting it permanently names the queries and subfolders that go with
  it and how many of the queries were deleted earlier; without the counts (an older engine) the sentence has no number. Delete,
  move, restore and delete permanently each end with a message; move and restore name the place.
- **The text pane (LQ-26)** belongs to the list: it takes a new name, reads a newer version, and is empty when its query is not in
  the list. The text is read again only when the version changed. While the text is read the pane says "Loading…"
  (`library-preview-loading`).
- **Recently deleted (LQ-20).** A row says "Deleted {when} from {folder path}"; a query's `library-select` shows its text
  (`getDeleted`, ipc-team.md §4.4). An older engine sends no deletion time, and the page says that the query has to be restored
  to be read.
- **The place (LQ-24).** The address has `?folder={id}`, `?folder=shared` or `?folder=deleted`; none is My queries. It replaces the
  history entry. The menu's link comes back to the folder shown last (`Services/LibraryPlace`, in memory, per account and
  reviewed user), and the list to its scroll position (`js/akml-library-list.js`). A folder that is not there is said in
  `library-error`, and My queries is shown. `?review=` follows the review picker. While the list is read again it stays on
  screen (`library-refresh` is `aria-disabled`); `library-loading` shows only before the first answer. Until then the title is the name
  of the folder on its way, or "Folder" when the page does not know the name, and New folder and Import are `aria-disabled`. The
  sentence for a folder that is not there: "The folder is not among those you can open. It was deleted, or you no longer have access
  to it." Signing out and in keep the address, so the page notes in sessionStorage (`akml.library.address`) whose it is: the next
  person in the window is not told about a folder they cannot open, and does not take over a review; a folder they can open is opened.
- **Search (LQ-2, LQ-13, LQ-21).** `library-search-status` (role=status) says "Searching…" until the answer to the words in the box
  is there, then "12 matches", or "First 200 of 300. Type more to narrow the list."; only an answer gives `library-empty`
  ("No saved query matches “x”."). The rows of the words before stay meanwhile. Each row names its folder
  (`library-row-folder`). When a match, or something in Recently deleted, is in a folder that is not in the tree yet, the page reads
  the tree again first; without a known folder a row has no folder line.
- **Coming back (CB-4).** The words in the search box come back with the folder, from the menu's link and with Back, per account and per
  person reviewed, until the page is loaded again. Any other link that names a folder or a person ("Open" in Administration › Shared
  folders) shows what it names with an empty box, also when that was shown last.
- **Import (LQ-22, LQ-23).** The files go to the folder shown; from Shared folders, Recently deleted and a search to My queries.
  The button's tooltip and the message name the folder, and the page then shows it, unless the user went elsewhere. At most 500
  files at a time; more are refused in words. While it runs the button says "Importing…" (`library-importing`) and is
  `aria-disabled`. At most 10 skipped files are named, "and N more" after that. When the connection goes before the answer nobody
  knows whether the files arrived: "The connection was lost before the AKML server answered. Look in {folder} before you import
  the files again: they may be there already." With an earlier part of the files imported: "Imported 200 to {folder}. The
  connection was lost before the AKML server answered for the rest. Look in {folder} before you import it again: some of it may be
  there already." Both stay until they are closed, and the page shows the folder. "Nothing was imported." is only for a refusal
  and for files that were never sent.
- **A review (AD-48, LQ-27, LQ-37).** The private root is called "{display name}'s queries" in the tree, the title, a folder path
  and the search rows; a deleted account goes by its username. It is there (`library-review-root`) also for someone who never
  opened Saved queries. Each name of a path is its own `dir="auto"` element, here and in one's own library. The tree has no Shared
  folders node, and `library-review-shared-note` points to Administration.
- **Without Team mode (LQ-39)** no row and no text pane names an author, and the Versions dialog has no "By" column: there is one
  person. `LibraryService` takes the name out of the answers, so the Open picker, the conflict dialog and the messages in the
  editor leave "by ..." out too.
- **Something gone meanwhile (LQ-12).** When an action meets a query or folder that someone else deleted or restored, the page
  says so with its name and reads the list again.
- **A small window (LQ-18).** Up to 960 px the page scrolls, the text stands under the queries, and the folder or query chosen is
  brought into view, as is `library-error`; up to 640 px everything is one column, and the folders are hidden while there are words in
  the search box, so that the matches stand under it.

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

**As built after the UI test of 2026-12-29.**

- **Open a shared folder from Administration (LQ-29).** Each row has `admin-folder-open`, "Open in Saved queries"
  (`/saved-queries?folder={id}`), which opens that folder. A folder that is gone or closed to the person opens My queries and
  says so (`library-error`). A saved change of access is confirmed in the notification area, on both pages.
- **Who has access and Who can use it (AD-6, AD-7, AD-8).** The two dialogs behave the same; the ids below start with
  `folder-grants` or `admin-connection-grants`. Until the list is read, the dialog shows `-loading` or the reason with
  `-retry`, and the picker, Add and Save are disabled. An empty list says so (`-empty`). Save also adds the role or user that is
  chosen in the picker, with the lowest access, and the confirmation names it; the warning that the login can change data
  (`-grants-canwrite`) counts that choice too. When someone else changed the list meanwhile,
  Save is refused and `-reload`, "Load the current list", puts the current one in its place (`-reloaded`). `-status` says
  "Saving…" or "Loading…". While the current list loads, and when that fails, the focus stays in the dialog, so Escape works.
  A saved dialog closes itself; one that was closed before the answer came changes nothing in the dialog opened after it.
- **Deleted or closed elsewhere.** When the engine refuses, Administration › Shared folders reads its list again. A folder that is
  no longer in it leaves with its dialog, and a message that stays says so. Both dialogs go with their page when the permission is
  taken away, and do not come back with it. Saved queries reads the library again too (LE-3) and says it in `library-error`; the focus
  goes to the place shown in the tree, also when the folder is still there and only "Who has access" is gone.
- **On a phone (AD-49).** Below 600 px each name has its own line, with its access and Remove below it.
- **A change whose answer was lost (LN-1).** Nobody knows whether a change that was sent and not answered was made. This holds for saved
  queries, folders and versions, for one's own connections (§8), snippets and format styles (§13), with and without Team mode:
  - The message says "The connection was lost before the AKML server answered.", what may have happened, and what to do ("The query may
    have been saved. Save again to be sure; there will not be two."). "Not saved" and "Delete failed" are only for what is known: nothing
    was sent, or the engine refused.
  - The list is read again when the connection is back. The page then says what became of the change, or takes the message away.
    For changes to a query that is open in the editor, the next save finds it out.
  - Saving again goes on with the query, connection or style that the lost save made. There are not two of them, and it is not "changed
    in another window". A message about a lost change goes when a later one succeeds.
  - The words are in one place, `Services/LostAnswer.cs`.
- **A change whose answer takes long (LN-2).** After a second the page says what is under way where the result will appear
  ("Saving “name”…", "Creating “name”…"; `library-working`, `status-notice` in the editor, the message line of the dialog or the page
  elsewhere). A second press says "Still saving “name”…" and sends nothing.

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
  As built after the UI test of 2026-12-29 (LQ-5, LQ-9, LQ-15, LQ-30, LQ-36):
  - The dialog opens at once with the name, and has the keyboard before anything is read. The folders, the names already saved,
    the description and the connection come after that; until then the folder says "Loading…" (`aria-busy`). They never replace
    something typed. Pressing the keys again asks once.
  - Save or Enter before the folders are there waits for them: `library-save-status`, in the footer, says "Saves as soon as the
    folders are loaded…", and the name and the description are read-only meanwhile. When the folder turns out to have a query of that
    name, the warning is shown and Save has to be pressed again. Escape and Cancel take a waiting save back.
  - When the folders cannot be read, `library-save-read-error` says why, with `library-save-retry` "Try again"; what was typed stays.
  - When the engine cannot save it (the folder was deleted meanwhile, the link was lost), the dialog comes back with the name, the
    description and the folder that were chosen, and `library-save-problem` says "Not saved." and why, or that the answer was lost (§5, LN-1).
  - The name has the focus and is selected, so typing replaces it; so is the name in the file prompt of Save as. A name that cannot
    be used says why at once, under its box.
  - Enter in the name saves, but only a press of its own: a held Enter does nothing. Tab stays in the dialog, and focus
    returns to where it was, however the dialog closes, or to the SQL editor when that place is gone (the results of another tab, a
    fresh page). The conflict dialog does the same.
  - Every box stays inside the dialog. A folder path too long for its box is written out below it (`library-save-folder-path`).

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
  As built after the UI test of 2026-12-29 (LQ-6 to LQ-8, LQ-13, LQ-17, LQ-21, LQ-38):
  - Up, Down and Enter belong to the search box. Enter opens the marked query. When the words are newer than the list, nothing is
    marked: Enter finishes the search and opens its first match, or nothing when none matches; typing on or closing takes it back.
  - The list shows at most 50 queries and scrolls with the mark. `library-open-status`, in the footer, says when there are
    more: "The 50 most recently changed of {n}. Type to search them all." or "First 50 of {n}. Type more to narrow the list."; and
    "Loading…" or "Searching…" when an answer takes longer than 0.3 seconds.
  - An item shows the name, the database (at most 40 % of the line, then cut, with its full name as a tooltip), the folder path (`library-open-folder`), when and by whom it was saved, and the matching
    text (`library-open-excerpt`) unless that only repeats the name.
  - LQ-5: Tab stays in the list's dialog, and focus returns to where it was when it closes, or to the SQL editor when that place is
    gone. After a pick the dialog keeps the keyboard until the query is open ("Opening…" after 0.3 seconds), so nothing typed
    meanwhile reaches the tab behind it; then the SQL editor has the keyboard, wherever the list was opened from. Cancel, Escape or
    a click beside the list while it says "Opening…" takes the pick back: no tab is opened, changed or shown.
- **The linked tab** carries the library icon `doc-library` (active tab), and its tooltip starts "Saved query:". The
  link (query id, version, folder) is kept in the tab's `tab:{id}` record.
- **A linked connection the user cannot use**: the tab opens unconnected, and a warning message (a toast, 20 seconds) says
  "Opened without a connection: the connection it is linked to (database {database}) was deleted, or you do not have access to
  it. Connect the tab to run the query." A connection whose name the browser knows is named instead; a personal link that is not theirs
  reads "the connection it is linked to is not one of your saved connections (database {database})".
- **As built after the UI test of 2026-12-29 (LQ-1, LQ-10 to LQ-12, LQ-19, LQ-28, LQ-31, LQ-33).**
  - Opening a query that is already open reads it first. A tab without unsaved changes takes a newer version (a message:
    "Loaded version {n} of {name}, saved meanwhile by {who}."). A query renamed or moved meanwhile gives its tab the new name
    and folder. A save of the tab that is on its way goes first, and a double click on Open is one Open. A tab with
    unsaved changes asks (`data-dialog-id="library-newer"`):
    `library-newer-keep` "Keep my changes", the default and focused, or `library-newer-load` "Load version {n}". When the
    query cannot be read any more, the tab is shown and a warning says why.
  - Ctrl+S without changes saves nothing: "No changes to save (version {n})." Line ends are not a change. It reads the
    list of saved queries first (the text only when there is a newer version). A newer version is named in a message, and the
    text of the tab stays: "No changes to save, but {name} is now at version {n}, saved by {who}; the tab holds version {m}.
    Open the query again to load the newer version." A query that is gone asks "No longer in Saved queries" (`library-cannot-save`, below). When the library does not answer, only the first
    text is shown.
  - The saves of one tab run one after the other, so a second Ctrl+S is never a conflict with the first. Ctrl+S while the first
    save to Saved queries is on its way waits for it too, and then saves to the new query; it does not ask for a file name.
  - "Download .sql…" on a linked tab is a copy: the tab keeps the query's name and its unsaved changes.
  - A save the query cannot take asks "Your changes are not saved" (`data-dialog-id="library-cannot-save"`): the shared
    folder is view only, or the engine's text for a query that is gone (ipc-team.md §4.4). The message names the tab, which may
    not be the one on screen any more. `library-cannot-save-library` "Save to Saved queries…" opens the save dialog, with the
    query's description when it can still be read; `library-cannot-save-cancel`, the default, leaves the tab linked and
    changed. Close tab > Save goes the same way and closes the tab after the save.
  - When the session ends, every open dialog of DialogHost and LibraryDialogHost is answered with Cancel, and so is one asked
    after that: none stands over the sign-in page. Lost contact with the engine cancels nothing.
  - The conflict dialog says who saved the newer version and when. `library-conflict-compare` shows and hides the two texts
    (`library-conflict-compare-view`, TextCompareView). "Save as a copy" keeps the description, and the linked connection,
    database and kind when the tab has no saved connection of its own.
  - A query opened from a review is an unlinked copy: the tab is named "{name} (copy)", and a message says whose it is and
    that Save downloads a file.

## 7. Execution, grid and AI in Team mode

- **Refusals** arrive as Error lines on the Messages tab, which the pane switches to, and as the status-bar outcome
  "Not run: permission". The existing line jump works. Texts are in statement-classes.md §4. The list begins with one line
  (`messages-refusal-summary`) that says nothing was run and who can help; the refusals under it do not repeat it
  (UI test 2026-12-29, GR-16).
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
  `admin-role-view` (built-in) or `admin-role-edit` / `admin-role-delete` (custom), and `admin-role-copy`; Add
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

- **As built after the UI test of 2026-12-29 (CN-18).** A message in the notification area stays above this dialog but never on
  it: beside it from 1248 px of width, else at the top with the dialog starting below. Connect does not move. The area stays
  inside the window, and above the dialog it takes at most 30 % of the height (160 px at least): a long message scrolls, its
  Dismiss button stays in place.
  `INotificationService.NotifyUntilDismissed` shows a message of any kind that stays until the user dismisses it.
- **As built after the UI test of 2026-12-29 (CN-1, CN-3, CN-5, CN-6, AD-17): a tab whose connection is taken away or changed.**
  - A tab that runs a query keeps its connection: Connect answers "Wait for the current run to finish.".
  - The message about lost access stays until it is dismissed or its tabs are connected again. The tab says "Disconnected." and
    the reason above its results (`results-connection-lost`), the status bar tooltip repeats it, and the database box reads
    "No database". When a lowered level locks the grid, `results-discarded` says how many unapplied changes were discarded, and
    one message gives the total of all results of the tab. Messages stay clear of a grid's Discard and Apply
    (`--akml-toast-lift`, akml-toasts.js), and beside an open AI panel, so that one that stays does not cover the chat's Send
    (`--akml-toast-shift`, CA-4).
  - A run the engine stopped reads "The query was stopped." and the reason in Messages, and "Query was stopped." in the status bar.
  - After a refused reconnect the browser reads the connections again. A shared connection no longer granted, a database no
    longer allowed, and an own connection that was removed or leads elsewhere now are given up: the tab says why, stops trying,
    and its next run opens this dialog with the reason. An own connection that was only renamed, or whose password was
    forgotten, is used as it is now. Any other failure is a message that names the connection; it goes when the tab connects by
    any way, is tried again or is closed (`QueryTab.ShowConnectFailure`), also after a visit to another page.
- **As built after the UI test of 2026-12-29 (CB-1): what a failed Test, Connect or database list says.** The engine's refusal stands
  in its own words. Otherwise "Can't reach the AKML server." (nothing was sent), "The connection to the AKML server was lost before it
  answered. Try again.", "The AKML server did not answer in time. Try again.", or that its answer could not be read. Without Team mode
  the texts say "the engine". "Pair an engine first" is only for a browser without a valid pairing: an engine that is away reads "Can't
  reach the engine.", also when it was away as the page opened, and one that refused the browser gives its reason. Settings › Connections
  and the PostgreSQL notice of this dialog say the same. The database selector of the toolbar is disabled while the link is down and
  usable again when it is back.
- **As built after the UI test of 2026-12-29 (CN-2, CN-4, CN-7, CN-13 to CN-16, CN-19).**
  - The dialog opens on the tab's connection, else on the first shared connection, else on an empty form. "Add connection"
    (`conn-new-btn`) shows the form.
  - A row reads "{level} · {server}". The level is the grant limited by the role, with "(your role)" when the role is the limit
    (`SharedAccess.Describe`), the same in the row and in `conn-shared-level`.
  - An answer (test, connect, database list, remembered password) counts only for the form it was asked from. Picking another
    connection or closing the dialog gives a connect under way up. A changed server, sign-in, database or security option gives
    a test under way up and clears the last test's message; a changed display name does not.
  - Save writes the connection first, as the form was when Save was pressed, and then checks the login ("Checking the login…")
    to keep the password. What is typed or picked meanwhile stays; a check that fails late is a message that names the
    connection.
  - The open dialog follows the lists: a shared connection taken away is named and leaves the form. The end of the session
    closes the dialog. When the allowed databases or the server of the shown shared connection change, those no longer allowed
    leave the list at once and it is read again.
  - A connection changed in another window: Connect, Test, the database list, Forget, and Connect in Settings are repeated on
    the current version when it still is the same server and sign-in. One that leads elsewhere is shown and not used ("This
    connection was changed in another window. Check it, then try again."); one that was removed leaves the list and the form
    keeps its values as a new connection. Save says so and asks to be pressed again.
  - A password is remembered only with a saved connection, and belongs to that connection: another connection, or a new form,
    with the same server and login neither shows nor forgets it. The dialog's texts say "AKML server", not "engine machine";
    the empty password box reads "Kept on the AKML server". `conn-pg-password-note` says what becomes of a PostgreSQL password.
  - **It opens at once (LN-3)**, whatever the server does, and reads the account's connections meanwhile. It starts on the list that was
    read before in this session, if any. Until there is one, `conn-list-reading` says "Reading your connections…" and the form's place
    (`conn-no-form`, which has the focus) says that the connections appear when the server has answered; Add connection works. A tab that
    needs its password starts on its form.
  - The answer fills in what was waiting for it. A form in which something was typed or picked stays as it is, and the focus moves only
    from the text that said to wait. A shared connection that is shown stays shown when another one comes first in the new list.
  - Save and Connect on a form filled from an own connection wait for the list ("Reading your connections…"): only its row says that
    this is that connection, and what was typed is a change to it, never a second one. When the list cannot be read, or the connection
    was changed elsewhere, they say so and do nothing.
  - A list that takes more than a second to be read again says "Reading the list again…". One that cannot be read says so
    (`conn-list-failed`) with "Try again" (`conn-list-retry`), and is read when the connection is back.
  - Settings › Connections: a shared row has Connect and "Managed by your administrator" (`settings-conn-managed-{id}`), no
    Delete and no Forget password. "Connect…" on an own row opens the dialog on that row. The engine list above it
    speaks of the AKML server, not of pairing. In that list the keyboard goes to Add (`engine-add`) when the pressed button left with its
    row or form.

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
- **As built after the UI test of 2026-12-29 (VA-3).** One's own history is in local time. Another user's history is in
  UTC with the zone named, in the list, the versions and the preview, like the audit log it is compared with. The same
  holds for reviewed saved queries and their versions (§5), not for a shared folder the user may only view.
- **A row is a query with all its runs on one kind of server, in every mode.** Its versions, its star and Delete are those of all its
  runs (`GroupScope`, as in SSMS). A version that ran on another server or database than the last run says so in the list and at the
  bottom (`history-place`), and Re-execute goes by the place of the version shown.
- **As built after the UI test of 2026-12-29 (HS-1 to HS-3).** A query tab that used SQL Server and PostgreSQL has two rows with one name;
  versions, star and Delete of one leave the other alone. With a search or a filter a row is the newest run that matches. Choosing it marks
  the version it is, scrolled into view; "(current)" stands only at the newest one. The marked version, the text, the time, the line under it and what
  Copy, Open, Re-execute and Compare take are always the same version, and a refresh keeps the query and the version being read, also when the query ran again meanwhile and is listed as another run; it reads as many entries as were loaded. The number in a row counts the runs that match;
  the question before Delete asks the engine what goes ("Its 1 run is deleted.", "All its 5 runs and 3 versions are deleted.") and with an older engine says
  "All its runs and versions are deleted." SSMS does the same, with "removed".
  - **Remove older** removes whole entries: those that last ran before the chosen one, favorites excepted. The chosen entry and newer ones keep every
    version. The question names the number ("Remove the 3 entries that last ran before this one (…), with all their runs and versions?") and that hidden
    ones go too; with nothing older there is no question. An older engine removes single runs, and the question and the result then say that.
  - **An entry deleted in another window** is "This entry is no longer in History.", from Delete, Remove older and Rename alike, and the list is read again.
    Chosen in the list, it says so in place of Retry. In Compare it is named and loses its tick, as every deleted or removed entry does.
  - **Export** writes whole texts, asked for 100 at a time. While it works the box reads "Exporting…" and the footer "Exporting 300 entries…"
    (`history-export-status`), and a second choice starts nothing. An empty list says "There are no entries to export." Entries deleted meanwhile are left out and counted in the message; without an answer
    for every entry nothing is written.
- **As built after the UI test of 2026-12-29 (CB-2).** The banner is the one of Saved queries (§5): one sentence and the button "Back to
  my history" (`history-review-leave`), which puts the keyboard on the picker. The person is in the address (`?user=`), so a reload keeps
  the review and "Back to my history" ends it there too. Someone without history reads "{name} has no history yet."; a history that could
  not be read is not called empty. The address belongs to the account that opened it in this browser tab (as in §5): whoever signs in
  there next gets their own history, and no review is read or recorded for them. On both pages this is only about the address the page
  was loaded with: a link to the same person or folder that they follow themselves opens it.
- **As built after the UI test of 2026-12-29 (LN-2).** `history-count` is empty until something was counted.

## 10. Administration (`/admin/*`, `Pages/Admin/*.razor`)

- **Layout.** A left list of pages: the topics of FR-006e, shown per permission. The first allowed page is the
  default.
- **What a non-administrator sees** at any `/admin` address: `admin-not-available`, with the page's title and the
  permission it needs (`admin-not-available-reason`: "Users needs the **Manage users** permission, which your account
  does not have."). The Administration pages the user may open stay listed, with `admin-not-available-editor` ("Open the
  Editor") and `admin-not-available-first` (the first page they may open). No request is sent. A first sign-in that
  lands on such a page opens the Editor instead and says why in the notification area (live QA 2026-12-02, QA-03).
- **Dialogs** (live QA QA-02, review 2026-12-03 TA2/TA3): every Administration dialog takes the keyboard through the `akml-ui.js` focus stack: it moves focus inside on open, keeps
  Tab and Shift+Tab inside, closes on Escape and returns focus to its opener. A delete opens on Cancel.
  As built after the UI test of 2026-12-29 (CN-17, VA-1): a dialog opened from inside another one returns focus into that one. The
  focus does not fall to the page while a dialog is open: a press on the dimmed page beside it changes nothing, and when the focused
  control is disabled the dialog itself has the focus until the control is enabled again. While a Windows contrast theme is on,
  every page is shown in the high-contrast theme, whatever theme the account chose; the choice is kept.
  (PO-4, PO-5): after a link or a command opened another page, and when Settings › AI assistance goes because `ai.use` was taken
  away, a focus that would be on the page body goes to the title of the page (`focusPageTitleIfLost`), without scrolling. An open
  dialog keeps it until it closes. A question that the AI assistance section asked closes with the section.
- **Narrow screens** (live QA QA-01): below 1024 px the Users, Roles, Connections, Shared folders, Activity and Backups
  tables (`.akml-table--stack`) show one card per row, each value labelled, with the row's buttons on the last line.

| Page | Address | Permission | Content and main test ids |
| --- | --- | --- | --- |
| Users | `/admin/users` | `users.manage` | Table (`admin-users`, rows `admin-user-{id}`: name, username, roles, status, last sign-in, sessions). Add (`admin-user-add`) and Edit open one dialog (`admin-user-editor`) that checks the username, email and roles before sending and puts each message by its box (`admin-user-username-error`, `admin-user-email-error`, `admin-user-roles-error`); what the server refuses is listed in `admin-user-problems` (UI review 2026-12-03, TA15). Rows also offer Disable/Enable, Unlock, Reset password (temporary password shown once with Copy), Require password change, Sign out everywhere, Delete (dialog with "Transfer private queries to…" or "Delete them"). Refusals for the last administrator are shown inline. |
| Roles | `/admin/roles` | `roles.manage` | List (`admin-roles`), editor (`admin-role-editor`) with permission checkboxes in two groups using the spec's wording; built-in roles (pill "Built-in") read-only with "View" and "Copy"; the FR-024 note (`admin-roles-note`). |
| Connections (as built: rows `admin-connection-{id}`, `admin-connection-add` / `-edit` / `-access` / `-delete`; editor fields `admin-connection-name`, `-kind`, `-server`, `-port`, `-database`, `-allowed`, `-auth-sql` / `-auth-engine`, `-login`, `-password` with `admin-connection-password-stored`, `-trust` or `-sslmode`, `-test-result`, `-save`; grants rows `admin-connection-grant-{type}-{id}` with `-grant-level`, `-grant-principal`, `-grant-add`, `-grants-save`, `-grants-canwrite`) | `/admin/connections` | `connections.manage` | List (`admin-connections`), editor (`admin-connection-editor`): name, kind, server, port, default database, allowed databases, authentication (SQL login and password; or "The AKML server's Windows account"). The password field shows "Stored. Leave empty to keep it." Test (`admin-connection-test`) shows the result and the R12 warning (`admin-connection-canwrite`). Grants editor (`admin-connection-grants`): role or user, plus level; it behaves like the one of a shared folder (§5, as built after the UI test of 2026-12-29). |
| Shared folders | `/admin/folders` | any administrator permission | Every shared folder, its owner and its grants; open the folder in Saved queries (`admin-folder-open`) or the grants editor (`admin-folder-access`; its behaviour is in §5). |
| Activity | `/admin/activity` | `activity.review` | Tabs: **Audit log** (`admin-audit`: filters user, event, outcome, connection, dates, text; paged table, where a deleted account reads "{username} (deleted account)"; row detail; Export CSV `admin-audit-export`, labelled "Contains personal data"); **History** (opens `/history?user={id}`); **Saved queries** (opens `/saved-queries?review={id}`). |
| Backups | `/admin/backups` | `team.manage` | Status (last success or failure, next due; `admin-backup-status`), passphrase set or change (`admin-backup-passphrase`), folder (`admin-backup-folder`), Back up now (`admin-backup-now`), list with Download (`admin-backup-download-{name}`). Beside the passphrase (`admin-backup-passphrase-note`): "Without the passphrase, a backup can't be read. Keep it somewhere safe." (FR-006b). The "Restore" text names the support tool command. |
| Security | `/admin/security` | `team.manage` | The policy form (data-model §1.2) with ranges, Save (`admin-policy-save`). |
| Team mode | `/admin/team-mode` | `team.manage` | State, owner, "Turn off Team mode" (`admin-team-disable`; on the server only; typed confirmation `TURN OFF`; the consequences listed, including "Running statements get 30 seconds to finish." and, since the UI test of 2026-12-29 (SI-22), that open query tabs and AI agents stay in each person's browser, out of reach until Team mode is on again and they sign in there). |

**As built (US7, 2026-11-27).** Activity uses the shared keyboard tab strip. Audit dates are explicitly UTC; the event
filter is a grouped picker of the catalogue's events in words (`audit-events`, `audit-event-{id}`), with a box for other
names (`audit-events-other`, comma separated, e.g. `support.unlock`); the table reads events and outcomes in words, the
ids stay in the tooltip and the CSV (live QA cycle 2, M10; review TA7). Apply filters starts a fresh snapshot, and the
pages use that snapshot and the returned page lengths. Row details expand inline, keeping SQL/details as escaped text.
CSV uses `IFileDownloader`, paged snapshot searches, correct quoting and a leading apostrophe for spreadsheet formula prefixes. A failed page produces
an error without a partial download. Directory is requested with `IncludeDeleted`, and username snapshots acquire
the deleted-account suffix in both the table and CSV. The History and Saved queries links apply their query-string
target only for activity.review; both pages show their existing read-only review banner.

Automation identifiers: `activity-tab-audit|history|saved`, `audit-user|events|outcome|connection|from|to|text`, `audit-filter`,
`audit-row-{id}`, `audit-detail-{id}`, `audit-detail-content-{id}`, and `audit-export` (inside the
contract's `admin-audit-export` wrapper).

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

**As built (UI review 2026-12-03).** The Administration pages share `css/components/admin.css`; every class a page
names has a rule loaded on that page (`AdminStylesheetTests`).

- **Times.** Users (Last sign-in, lockout) and Backups (status, Created) show UTC as `yyyy-MM-dd HH:mm` and say UTC,
  like the audit log (`Pages/Admin/AdminTime`).
- **Users.** A search box (`admin-user-search`; `admin-users-nomatch` when nothing matches) narrows the list by name,
  username, email or role, and the list is in display-name order until a column is chosen (ER-5 below). Reset password (`admin-user-reset-confirm`) and Sign
  out everywhere (`admin-user-signout-confirm`) ask first, like Disable. Every action and an edited user's save report
  their result as a notification. The temporary password takes the focus. The signed-in administrator's own row has
  no Delete. The delete dialog chooses nothing for the private queries. Delete without a choice says "Choose who
  receives the private queries, or choose to delete them." After a refusal the user list is read again, so a recipient
  deleted meanwhile leaves the list. The dialog takes the focus on Cancel, keeps Tab inside, and Escape closes it.
- **Backups.** Each result shows beside its control: `admin-backup-passphrase-message`, `admin-backup-folder-message`,
  and `admin-backup-message` for Back up now, Refresh and Download. A refusal is an alert in the error style; a
  success is a status ("Backup folder saved.", "Backup passphrase set.", "Backup made."). A refused folder keeps the
  typed text and marks the field invalid. `admin-backup-passphrase-length` says "At least 12 characters." Sizes read
  in bytes, KB or MB, and kinds are words.
- **Security.** The form checks the fields itself (`novalidate`). A value that is not a whole number is named, not
  dropped. A change clears the old problems.
- **Activity.** The date filters bind without a format: Blazor sends a `datetime-local` value with seconds. Each
  filter is a labelled field. Row details list only the values an entry has: no
  "-1" rows, no lone "/". The details JSON is indented, with its text unescaped (still rendered as text).
- **CSV.** Every line ends with CRLF. The number columns (Id, RowsAffected, DurationMs) are written without the formula
  apostrophe; text columns keep it.

**As built after the UI test of 2026-12-29.**

- **Menu (AD-54).** The list of pages (`admin-nav`) belongs to a layout, `Shared/Admin/AdminLayout`, that every page
  under `/admin` shares. It stays when the page changes, so the focus stays on the pressed item. When the pressed link was
  on the page itself ("Open Connections" on a refused page), the focus goes to the new page's title.
- **Loading (AD-50).** A page shows "Loading…" (`{list}-loading`) until its first answer. "No … yet" appears only when
  the answer is empty. A failed first read gives its reason and "Try again" (`{list}-retry`) in place of the content; a
  later one keeps the content below the message (`Shared/ListState`; also used by Format styles).
- **The connection comes back (CC-1).** Every list that `Shared/ListState` shows, also outside Administration, is read again by
  itself when its last read failed and the connection is back. A list that was read is left alone: what was typed or opened stays.
  Another address of Activity (its link in the menu, Back) that could not be read counts as not read: the entries of the address
  before go, and `audit-error` with `audit-retry` stands in their place.
- **A change without an answer (CC-2, AD-3).** "Can't reach the AKML server." is for a request that was never sent. When the
  connection breaks after it was sent, the message begins with "The connection was lost before the AKML server answered." and
  says what may have happened and what to do (`Services/LostAnswer`). When the connection is back, the page shows the stored
  state: the lists are read again; Security, Backups and Team mode say what became of the change where that can be known; the
  delete dialog closes when the account is gone. Pressing Save again on something that was stored is a success, not a conflict
  with oneself, also after one more correction: a user, a role, a connection or a list of access that is stored as an unanswered
  save asked for is the person's own change, and Save (for a connection also Test) goes on from its version. Not for a connection
  whose new password was taken out of the box again: nobody can see which one is stored, so that stays a conflict. After a
  reset without an answer no temporary password is shown, also not the one before, which may be dead.
- **Permission changes (AD-51).** `AdminPage.OnAvailable` starts a page's load when it opens and whenever it goes from
  refused to allowed, so a page whose permission is granted while the refusal is on screen opens with its content. When
  the switch removes the focused control, the focus goes to the page's title (`#admin-title`).
- **Names (VA-2).** Names of people, roles, folders and connections have `dir="auto"` here and on every other page, so
  a long Arabic name is cut at its end.
- **Connections: a change made elsewhere (AD-10).** When someone else changed the connection, Save is refused, what was typed
  stays, and `admin-connection-reload`, "Load the current version", puts the stored one in the form (`admin-connection-reloaded`).
  After every refusal the page reads its list again, so Cancel and Edit open the current values. A connection that was deleted
  meanwhile leaves the list with its dialog, and a message that stays says so. Test with the stored password does the same as
  Save in both cases, and says that nothing was tested. `admin-connection-reloaded` is above the part that scrolls.
- **Connections: the dialogs.** After Add, "Who can use it" opens with the answer to the save, before the list is read again, so it
  replaces no dialog opened meanwhile. A dialog, and the question before a deletion, goes with the page when the permission is taken
  away and does not come back with it.
- **Connections: the editor (AD-17, AD-38, AD-55).** As soon as a change in the form would disconnect people,
  `admin-connection-disconnects`, above the buttons, says so: everyone for the server, the port, the sign-in, a new password
  or the security settings, or only those using a database that is no longer allowed. Each wrong field is marked and has its
  message below it (`admin-connection-{field}-error`: name, server, port, database, login, password), and the first takes the
  focus; `admin-connection-problems` lists only what belongs to no field. While Test runs, `admin-connection-testing` says so.
  A change of anything that is tested (not the name, not the list of databases) removes the result and drops a running test.
  `admin-connection-status` says "Saving…" or "Loading…".
- **Connections: Delete (AD-46).** The row's button says "Deleting…" until the answer, then a message confirms it. The focus goes
  to Edit in the next row, or in the one before the last, or to Add connection.
- **Activity: names (AD-5).** Under the event a row names whom or what it is about: a person as "{display name}
  ({username})" or "{username} (deleted account)", a role, a folder, or a saved query and its owner. It does not repeat
  the user who acted on their own account, or a connection that has its own column. The details name the target and list
  each change in words ("Added: Amal Analyst (analyst), read only"; "Changed", "Removed", "Role added", "Role removed").
  The CSV keeps its columns and gets two more at the end, `TargetName` and `Changes`. An id that nothing names is shown
  as it is.
- **Activity: failures (AD-21).** Outcome (`audit-outcome`) offers "All outcomes" and "Failed or refused". The event
  `sign_in` is called "Sign-in", and "Sign-in failed" with the reason in words when it failed. Any other event that did not
  happen has its outcome behind its name ("User deleted (refused)"), but not a statement, which did run; the details then
  have the engine's sentence as "Reason given". A role that was refused is named as it was typed.
- **Activity: filters (AD-20, AD-41, AD-44).** "Connection contains" finds a part of the name, without case. To includes
  the whole minute it names. Export CSV saves what the filters on screen say: filters that are not applied yet are applied
  first, so the list and the file agree. A date without its time (the browser shows it, but gives it no value) and From after
  To are refused before anything is searched or saved: `audit-message` says which box, the box has `aria-invalid` and gets
  the focus.
- **Activity: list of events (AD-25).** Below 1100 px the list ends at the right edge of the filters. It closes on Escape and
  Done, which put the focus on its box, on a press or a focus outside it, and when the filters are applied. Its panel can take
  the focus by a press (`tabindex="-1"`), so Escape works after a press on empty space in it.
- **Activity: pages (AD-26, AD-39).** First, Previous, Next and Last stand below the table and, when there is more than one
  page, above it (`audit-top-first|previous|range|next|last`; below it `audit-first|previous|range|next|last`). A page opened
  from below is shown from its beginning, with the focus on the same button above the table; only the page area scrolls, never
  the window. The buttons use
  `aria-disabled`, so they keep the focus while a page loads and at the first or last page; a held Enter counts once. After
  400 ms `audit-progress` says "Loading…" or "Exporting…". `audit-message` stands beside what was pressed.
- **Activity: address (AD-42).** `/admin/activity` takes `tab` (`history`, `saved`), `user`, `events` (ids, comma separated),
  `outcome=failed`, `connection`, `from` and `to` (UTC, `yyyy-MM-ddTHH:mm`), `text`, `skip` with `upto` (the page and its
  snapshot) and `find`. The page replaces its address when filters are applied, a page is turned or a tab is chosen, so Back
  from a person, a reload and a bookmark show it again. The first page has no snapshot in its address: it shows the newest
  entries. What makes no sense is ignored; filters that would make the address longer than 1,800 characters stay out of it.
  Signing out by hand reloads every page of the app without the query of its address (and replaces the address), so the next
  person does not get these filters; a session that ends by itself keeps it.
- **Activity: people (AD-43).** History and Saved queries list the people by name in columns, deleted accounts last, under a
  "Find a user" box (`activity-user-search`, `activity-user-list`, `activity-user-nomatch`).
- **Users while others change them.** Refresh (`admin-users-refresh`) reads the list again, and the search box also finds a
  status by the start of a word: "locked", "disabled", "password change due" (AD-15). Every refusal reads the list again.
  Users and roles are read together, and a role the page cannot name reads "Unknown role", never its id (AD-14).
- **Users, a long list (ER-5).** Every column but the actions sorts: a button in the header (`admin-users-sort-name`, `-username`,
  `-roles`, `-status`, `-signin`, `-sessions`; `aria-sort` on the column), a second press turns the order round, and equal rows
  stand in name order. Below 1024 px, where rows are cards, "Sort by" (`admin-users-sort`) does it. The list starts by name.
  More than 50 users found have pages: `AdminPager`, the pager of Activity, above (`admin-users-top-*`) and below
  (`admin-users-*`) the table. A search or another order starts at the first page; Refresh keeps it. The page follows the person an
  action, an edit or Add was for. `admin-users-count` says "318 users", "12 of 318 users" or "1 user"; to a screen reader it is said
  when the typing stops (`admin-users-count-said`).
- **Edit user.** The fields are filled when the dialog opens and saved with the version they were read with, so rendering
  the page again (a reconnect, a permission change) leaves what was typed alone (AD-4). A conflict keeps the dialog as
  typed: "Someone else changed this account. Close this and open it again to see the change." Opening it again shows the
  stored values. When nothing the dialog shows was changed (the user's own new password raises the version too), the save
  is sent once more with the new version instead (AD-9). A ticked role that was deleted meanwhile is named and unticked.
- **Focus on Users (AD-12).** The focus stays with its person when the row moves or its button goes, and goes to the search
  box when the row goes; never to another person's button. One action per account runs at a time. A refused row action is a
  notification as well as the line above the list (`admin-users-message`, no alert role: the notification is announced).
- **Row buttons name the person (AD-27)**: "Edit Dana Hassan", with the username when two accounts share the name.
- **Add user and Edit user (AD-34).** Every field message is an alert, and the first wrong field takes the focus (for the
  roles, their first box; the message stands above the boxes). What the server says about one field (`AccountFieldTexts`,
  such as "That username is taken.") stands by that field, `admin-user-display-error` included; the rest stays in
  `admin-user-problems`. A refusal that arrives after the person went on (moved the focus or typed) leaves the focus alone.
  Delete without a choice moves the focus to the choice, or to the empty list.
- **Temporary passwords (AD-28).** Each new or reset password has its own line (`admin-user-temp`, newest last) with its own
  Copy and Done, and stays until Done, a second reset of the same person, or the deletion of the account. A search that would hide the
  person just added is cleared. While one of them was neither copied with Copy nor closed, or a reset is on its way
  (from its confirmation on; once the page was left, a reset not sent yet is not sent), leaving the page asks first
  (`admin-user-temp-leave`: Leave, Stay on this page), signing out names it, and the browser asks before a reload
  (`TemporaryPasswordLock`, CC-7). The new password takes the focus to its Copy, but not out of an open dialog, such as that question.
  While Add user is being saved, the browser's Back does nothing, as Cancel and Escape do.
- **Delete user (AD-13, AD-31).** The dialog says what is erased (snippets, format styles, settings, personal connections),
  that shared folders become the deleting administrator's, and that the history stays. Recipients are in display-name order;
  disabled accounts, which may receive the queries (data-model §1.3), stand apart under "Disabled accounts", and choosing one
  says that they can't be opened until it is enabled again (`admin-user-delete-to-disabled`).
- **A new name (AD-36)** reaches the person's open pages at once: the status bar shows it without a reload.
- **Usernames (AD-37)** have a column of at least 14 characters' width (16 from 1280 px); one that is wider goes on in the
  next line after a separator. The Name column does the same: an account without a display name shows its username there.
- **Require password change (AD-2)** asks first (`admin-user-require-confirm`) and says when it applies: "now, before they
  can go on working" for someone signed in, else "at the next sign-in".
- **Turned off under an open page (SI-22).** A signed-in page reloads into the single-user workspace and says so once, in a
  message that stays: Team mode was turned off, the open query tabs are kept in this browser and come back when Team mode
  is on again and the person signs in here. The mark for it is per browser tab (`sessionStorage`, `akml.team.ended`: `1` for a
  signed-in page, `2` for the sign-in page, §1).
- **Next steps (SI-11).** The Team mode page opens right after the turn-on. While the owner is the only account, or no
  connection is shared, it shows "Next steps" (`admin-team-next`) above "Turn off Team mode", with links to Users
  (`admin-team-next-users`) and Connections (`admin-team-next-connections`), each only for a user who may open that page.
- **Backups (VA-3).** The page says that 02:00 and the file names are in the server's time zone and its times in UTC.
- **Security (AD-1, AD-11, AD-16, AD-26, AD-34, AD-35).** The messages stand beside Save, and what an edit makes untrue goes
  while typing, so Save never moves under the mouse. "Saved." (`admin-policy-saved`) adds when each changed rule applies; the
  fields say beforehand what a shorter time does. After a conflict the fields show the other person's values except where
  one has typed something else, and the message names each value that changed. When the stored values are the ones asked for
  (one's own answer was lost, or a colleague saved the same), it says "The policy already has these values." The second click
  of a double click and a held Enter do not save again. What is typed while a save runs stays, also the old value. A refused
  value takes the focus and is described by its message. Save is `aria-disabled` while it runs. Leaving with a change asks,
  after a save that runs (dialog `admin-policy-leave`: Keep editing / Discard); a sign-out does not.
- **Role editor (AD-34).** An empty or taken name is said by the Name box (`admin-role-name-error`), which takes the focus.
- **Roles (AD-9, AD-12, AD-32, AD-33).** Every refusal reads the list again, and the count of holders is read again before
  Delete says that a role is held. After a conflict the role editor keeps what was typed and the version it opened with;
  closing it and opening the role again shows the other person's values. A role deleted by someone else leaves the list and
  is named. A refusal is shown below the list (`admin-roles-message`) and as a notification; "Deleted the role {name}." is one too.
  A row keeps its element: the focus stays with its role when the row moves and goes to the list itself (`admin-roles`, where
  Enter does nothing) when it is gone. Copy and Delete are `aria-disabled` while they run; the second click of a double click
  and a held Enter do nothing, and the same refusal again takes the place of the first. The list is read again when the
  person's own account changes.
- **Role editor (AD-29, AD-30, AD-56).** Manage users and Manage roles say whom they reach (`admin-role-reach-{id}`, the
  delegation rule of `authorization.md` §2a). Saving one's own role without a permission that no other own role gives asks
  first (dialog `admin-role-own`), because nobody can give themselves a permission back; the roles are read again for it, and
  nothing is saved when they cannot be read. A built-in role shows only what it has, as text with a check mark
  (`admin-role-permission-{id}` on the list item), "None" for an empty group, and its name in the title (`admin-role-name`).
- **Backup passphrase (AD-3).** It is typed twice (`admin-backup-passphrase-confirm`). Set passphrase checks both boxes:
  "Use a passphrase of at least 12 characters." or "The passphrases don't match."; the wrong box is marked, gets the
  focus and keeps its text. A change says "Backup passphrase changed. It applies to backups made from now on.", and while
  one is set the page says that earlier backups still need the previous one (`admin-backup-passphrase-earlier`). The boxes
  are emptied only when the server took it. When the connection breaks before the answer, the page says so and "The
  passphrase may have been changed: set it again to be sure."; Save folder and Back up now then say to refresh.
- **Backup folder (AD-52, AD-45).** The box keeps what was typed until it is saved. After a move the page names the folder
  the earlier backups are in (`admin-backup-earlier`, until the page is left), and an empty list says so
  (`admin-backup-empty`).
- **Restore command (AD-23).** `admin-backup-restore-command` has the full path of the newest backup in the list.
- **Backup buttons (AD-26)** are `aria-disabled` while busy or with nothing to do, never `disabled`, so the focus stays on
  the pressed one. The repeats of a held Enter and the second half of a double click start no further backup or download.

## 11. Browser storage (R19)

- **The JS side.** `akml-indexeddb.js`:
  - `DB_VERSION` 6 adds the store `teamAuth`;
  - `selectUserDatabase(name)` must be called before the first store access;
  - global stores are `connections`, `pairingTokens`, `keyMaterial` and `teamAuth`;
  - `deleteUserDatabase(name)`.
- **Node test.** `akml-indexeddb.userdb.test.mjs` checks routing, deletion and the version-change behaviour for two
  databases.
- **`IBrowserUserData`** (C#) picks the database at start-up from `teamAuth` and exposes `RemoveThisBrowsersDataAsync`.
- **Signed in or out in this tab (UI test of 2026-12-29, CD-2).** After the record is written the tab says `{ type: 'sign-in' }` on the
  BroadcastChannel `akml-user-database`, without a name. A tab on the sign-in page (`watchSignIns`) then reads the record, and
  reads it again when it is shown: a tab that was asleep may have missed the message.
- **Nothing is written back after "remove this browser's data" (review R45).** The next open of a deleted database's
  name creates it again, so:
  - `RemoveThisBrowsersDataAsync` clears the user fields of the record first and deletes the database after it;
  - from `deleteUserDatabase` until its reload the page has no user stores: reads find nothing, writes are dropped and
    `add` answers false. They never fall back to `AkmlSqlWeb`. `selectUserDatabase` (the next start) opens them again;
  - other tabs on that database are told on the BroadcastChannel `akml-user-database` (`{ type: 'removed', name }`),
    and hear it also from the version change to no version that the delete sends to their connection. They let go of
    the database, shut their user stores and reload; the reload finds no user in the record and shows the sign-in page;
  - a delete that another window holds up is done when that window lets go. The wait ends after 5 seconds, so a
    sign-out never hangs.
- **A full storage (as built after the UI test of 2026-12-29, FS-1).** No version of the database changed.
  - A browser without room refuses every `put`, by an exception or by aborting the transaction, and still deletes.
    `compareExchange` takes null as the new value and then deletes the record. Clearing or forgetting a sign-in, and
    `RememberTeamModeAsync(false)`, delete the `teamAuth` record when it cannot be rewritten. The username it kept for the
    sign-in page is lost with it. A session that the server ended leaves the record as it is.
  - `RemoveThisBrowsersDataAsync` still changes the record first (R45). When that fails it deletes the database all the same, and
    then tries the record again.
  - `deleteUserDatabase(name, username)` answers true only when the browser said that the database is gone. Before it deletes it
    notes the name in localStorage (`akml.team.unremoved`, `{ database: username }`; sessionStorage when that is not writable).
    `unremovedData()` gives the notes whose database is still in `indexedDB.databases()`, or all where the browser has no such
    list; `removeUnremoved(name)` tries again. The note goes when the database is gone, and when its owner has signed in again
    (`forgetUnremoved`): what is there then is in use.
  - `finishRemoval(name)` runs before a sign-in is stored. With a note it tries the removal once more and answers false while another
    window holds the database, because an open waits behind a waiting deletion. A browser that refuses the deletion holds nothing
    up: the answer is true. Without a note nothing is touched.
  - Errors of these functions start with their name (`QuotaExceededError: …`), because only the message reaches .NET.

## 12. Settings that follow the user (R18)

- **`IPreferencesSync`**: at start-up in Team mode, `get`; import when newer; then push changes after 2 s of quiet.
  It covers only the General, Editor, Format, Queries and Code analysis sections.
- **As built after the review of PR #262 (2026-12-03):**
  - **What counts as a change (R15).** A setting the user changed, and the active style when it was chosen or reset
    (`IProfileStore.ActiveStyleChanged`). The engine link coming or going is not a change and pushes nothing.
  - **A read or save that fails (R42).** It is tried again, after 5 seconds and then at doubling intervals up to a
    minute, and two seconds after the engine link comes or goes. A setting changed meanwhile is kept as owed and
    sent when the server answers; a retried first read does not import over it. The failure is said once in the
    status bar (`IWorkspaceStatus.SetNotice`) and stays in `IPreferencesSync.Error` (`Changed` is raised) until the
    server answers.
  - **A reload before the change is sent (UI review 2026-12-03, TM11).** A change is marked as owed at once in the
    account's browser database (`analysisSettings/team-settings-owed`) and the mark is removed when a save succeeds.
    The next page sends it, see below.
- **As built after the UI test of 2026-12-29 (ST-1): a browser saves only the settings that were changed in it.**
  - **What is sent.** The changes since this page last read or saved the account's settings, as a merge patch
    (`ipc-team.md` §4.6), with the whole document beside it for an account that has none yet and for an older engine.
    They are measured against what this browser itself exported at that moment, so a value it cannot take (a style it
    does not have, a setting of a newer page) is never sent as a change. A save that changes nothing is not sent.
  - **What comes back** is the account's document with the patch in it. The sections that say something else than this
    browser does are applied, which is no change of this page; the toolbar's row limit and timeout for the session stay.
    A setting changed here while that happens is kept and sent: each section is applied to the values it has at that
    moment, and what differs from the result afterwards is a change of this page. The style comes last, because looking it
    up asks the engine; one chosen here meanwhile stays.
    The Settings sections show the new values at once. A number box that has the focus keeps its value until it is left or
    saved. A save there changes one setting of what is stored, not of what the page last showed. An open editor's toolbar
    takes new query defaults when the page is opened again.
  - **The same setting changed in two browsers:** the last one wins. A setting that was changed and then changed back is
    sent too.
  - **Restore defaults, Restore all defaults and Import** (`IPreferencesSync.DefaultsRestoredAsync` /
    `SettingsImportedAsync`, called by the Settings page) are changes of every setting they touch, also of one that
    already had that value in this browser; what the import skipped is not changed. They replace the whole list of rule
    overrides: the account's document is read first, and rules it has beside the list are removed.
  - **The owed mark** holds the patch (`{"patch":{…},"replacesRules":false}`). All tabs of a browser share it: each adds
    what it changed, and a save sends all of it with the tab's own later values on top, because a closed tab cannot send its
    own. After the save the mark loses what was saved; what another tab changed meanwhile stays. The next page's first read
    applies the account's document with the patch on top and sends the patch, whoever saved meanwhile.
    A mark from the version before holds only the server stamp and does not say what changed: it is sent when the account
    still holds that document, and otherwise the account's document is applied and the mark dropped.
  - **What another tab of the same browser saved** and Settings reads again (`ReloadAsync`, `Reloaded`) is that tab's
    change, not this one's.
    A control changes one value in the stored record (`UpdateAsync` of the settings stores, CA-2): the record is read again first,
    so an older page neither stores nor sends another tab's setting with its old value. Export and Import read it again too.
    An AI agent works the same way: Edit opens on the stored record, Save writes only what was changed in the form (provider,
    model, endpoint and key count as one), and a button of an agent that another tab deleted says so.
  - **A restored backup** (the account's stamp went back, or its document is gone) still wins over everything here.
- **The one-time import offer** (`legacy-import-dialog`) lists what there is (open query tabs with their names, settings
  sections, styles, snippets, saved connections), with Import (`legacy-import-accept`), "Don't import"
  (`legacy-import-decline`) and "Ask me later" (`legacy-import-later`). Import and Don't import are recorded in
  `teamAuth/legacyImport` and the question is never asked again in this browser; the dialog says so (`legacy-import-once`). Ask me
  later, and Escape, record nothing: the question comes back when the page is opened the next time, not on this page.
- **As built after the UI test of 2026-12-29:**
  - **Open query tabs (SI-2).** Tabs with text are offered and named (the first five) and open in the account's workspace
    in this browser, first of all and without the server, each as a new document: unsaved mark and caret kept, own engine
    session, no connection, no link to a saved query. All of them come, also past the limit of 20. The empty tab an
    account starts with gives way.
  - **AI agents (SI-2)** are never brought over; the dialog counts them (`legacy-import-agents`) and says that they stay
    in this browser and are there again when Team mode is off. A browser that holds nothing else gets this with one OK.
  - **The list (`legacy-import-items`, SI-10)** has only the kinds there are, in the singular for one.
  - **Refused items (SI-4)** are skipped, with name and reason in a message that stays, and the rest is imported. Only a
    server that does not answer (a lost link, 15 seconds without an answer, also while the account's styles are listed) stops the
    import: the dialog says so, and Import goes on without adding anything twice. A session that ends
    during the import stops it too: the question comes again after the next sign-in. "Don't import" ends the
    question then too. The question does not open again on a page where it was answered, and when another tab answered it
    first, Import says so.
  - **Snippets (SN-2, WD-2)** never replace one of the account. A shortcode in use by a snippet for the same kind of server gets
    a free one (`mysel_2`) and the message names it, with the kind of server when it was taken for both. The same shortcode for SQL Server and for PostgreSQL is no clash, as on the
    Snippets page: the editor offers those of the tab's own kind. A snippet the account has already is not added again: the same
    kind, shortcode, title, description, body, surround flag and variables (name, default, tooltip).
  - **Reasons** name no folder of the server. A style name can have up to 241 characters (the file name's limit).

## 13. Snippets and Format styles pages in Team mode

- Both list **Mine**, **Team** (read-only, badge "Team") and **Built-in**, each only when it has something in it.
- **For `team.publish` holders**: "Publish to team" and "Remove from team" (`snippet-publish`, `style-publish`,
  `snippet-unpublish`, `style-unpublish`).

### As built after the UI test of 2026-12-29 (SN-1, SN-4, SN-6, SN-7, PO-2, WD-4)

- **In the team (WD-4).** A style of one's own comes before the team's style of the same name, which the list then leaves out.
  For `team.publish` holders such a style has the mark "In the team" (`style-published`). The list knows only the names, so the
  mark does not say who published it; its tooltip says that a change reaches the team only by publishing it, which
  replaces the team's style. Snippets need no mark: the team's copy stays in the list under Team.
- **Focus on Format styles.** Discard changes, Use in editor, Reset to built-in and the reset of one option go away with their
  press. The focus goes to the row of the open style, or for an option to its box, unless it is somewhere else by then.
- Publish sends what is on the screen: with unsaved changes it asks "Save and publish", and a save that fails publishes
  nothing. Remove from team asks, names the item, and has the focus on Cancel. The publisher's private copy stays.
- An active style that the engine no longer lists is replaced by Khamis Style, and one warning notice names both. This
  is for Team mode; without it the stored choice is kept.
- When the account's settings name a style that the engine does not list and this browser uses another one, one warning
  notice names both styles, and `ActiveStyleChanged` is raised so that the account takes the style in use
  (`ProfileStore.GetAsync`, whoever reads the style).
- Save on the Styles and Snippets pages is `aria-disabled` while there is nothing to save or a save is running, so it
  keeps the focus. On a team style, which is read-only, it stays `disabled`. While a style is saved, Discard changes, Use in
  editor, Rename, Delete, Reset, Publish and Remove wait too, and an option changed meanwhile stays unsaved (WD-1).
- An import that brings a shortcode already in use keeps both snippets and the status says so.
- One snippet open in two windows (CB-5; with and without Team mode): Save reads the stored snippet first. When it was changed
  elsewhere, "Changed meanwhile" offers Save mine, Show the other version and Cancel; when it was deleted, "Deleted meanwhile" offers
  Save again and Cancel. Deleting one that is already deleted takes its row away and says so. What this page saved itself is not asked
  about, also when the answer to that save was lost. The check is made by the browser: two saves within the same moment can still pass it.
- Delete removes the snippet its question named, also when another one is opened or the list is filtered meanwhile; the other one stays
  open (CB-5).
- The editor reads the list of snippets again at the first key after a pause of 5 seconds, and once a minute while typing goes on
  (CB-5), so a snippet published by somebody else is offered on the first try. It reads beside the engine's completion. The popup
  waits for it only where a snippet can be offered, and at most a second when a list is known already.
- Up to 720 px the Snippets page is one column: the list (at most 34vh) above the form.
- When the engine refuses the list of snippets, or the link is gone, the Snippets page keeps the list it has and says why
  (`snippets-error`) with "Try again" (`snippets-retry`). A save or delete that worked is still reported as one. A refused save
  keeps what was typed; "Discard" shows the stored text at once, also when the list cannot be read.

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
  Results show imported/skipped counts (since the UI test of 2026-12-29 with names, §12). Either decision is recorded once for the browser, leaving every original
  record intact. Escape is Ask me later (OK when there are only AI agents); the focus starts on the dialog itself, so that no key
  meant for the page before it answers the question, and Tab stays inside.
