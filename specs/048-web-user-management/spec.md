# Feature Specification: Team Mode — Users, Roles and Saved Queries for the Web Edition

**Feature Branch**: `048-web-user-management`
**Created**: 2026-11-25
**Status**: Draft
**Input**: User description: "i want to add user management in akml web ( to allow me create users and grand permission and save queries based user and all professional can use ) please your opinion in very matter for me ( and give me your recomment before start and ask me all question that you want with your recomment )"

## Overview

Today the web edition knows **browsers, not people**. A browser on another computer pairs with the AKML server once with a PIN and from then on holds the AKML server's full power. Specifically:

- It can list and revoke every other browser's pairing.
- With Windows authentication it signs in to SQL Server as the AKML server's own account.
- It sees one query history shared by every paired browser.
- Its saved connections, snippets, styles and settings live in that one browser and do not follow a person to another computer.

This feature adds **Team mode**, an optional way of running the web edition in which every person signs in with their own AKML account. An administrator creates the accounts and grants permissions through roles. People keep their own saved queries, history, settings, styles and snippets, which follow them to any browser. Teams share query folders and admin-defined database connections. An audit log records who did what.

The goal is that every member of a team (developers, analysts, DBAs) can use one AKML server with their own account and the permissions their job needs.

Team mode is **off by default**. An install used by one person on one computer keeps working exactly as today, with no sign-in. That person still gains a personal library of saved queries.

### Terms used in this spec

- **AKML server**: the computer that runs the AKML engine the web edition connects to.
- **Owner**: the first administrator, created when Team mode is turned on. The owner's account also holds the single-user data (history, saved queries, settings) whenever Team mode is off.
- **Statement class**: what a SQL statement does. There are five classes: *read*, *data change*, *schema change*, *run procedures* (calling a stored procedure or function: EXEC, CALL) and *administration* (security and server-administration statements, and anything AKML cannot classify).

## Clarifications

### Session 2026-11-25

The first twelve questions were asked before the spec was written and the last five in `/speckit.clarify`. The owner answered each one.

- Q: What does "all professional can use" mean? → A: Every team member (developers, analysts, DBAs) uses AKML web with their own account, at the professional level a team tool needs: roles, policies and an audit log.
- Q: How do people sign in? → A: AKML accounts only. The administrator creates a username and a temporary password for each person. There is no Windows or Active Directory sign-in, now or as a planned phase.
- Q: Is user management a switch or always on? → A: A switch (Team mode), off by default. When it is on, sign-in replaces PIN pairing for every browser.
- Q: How are permissions granted? → A: Through roles. There are built-in roles (Administrator, Developer, Analyst) plus custom roles the administrator creates. A user has one or more roles.
- Q: How do users get database connections? → A: The administrator defines shared connections, whose passwords stay on the AKML server, and grants them to roles or users. A user may add personal connections with their own login only if one of their roles allows it.
- Q: How do "read-only" and "no schema changes" work? → A: AKML refuses statements outside the user's allowed classes (a guardrail). The administrator is guided to back read-only access with a read-only SQL login on the shared connection, because a procedure or dynamic SQL can still write past any check in the app.
- Q: What about Windows authentication from a browser on another computer, which today signs in as the AKML server's own account? → A: It is blocked by default. The administrator can mark a shared connection as signing in with the AKML server's Windows account, and grant it like any other connection.
- Q: How do saved queries work? → A: Every user has a private "My queries" library. Shared team folders are also available, where the folder's owner or an administrator grants view or edit to users or roles.
- Q: What follows the user to any browser? → A: Query history, snippets, settings and format styles. Open query tabs stay in the browser.
- Q: What can administrators see of other users' activity? → A: An audit log and every user's full query history.
- Q: What account security level? → A: Standard: a password policy, a forced password change at first sign-in, lockout after repeated failures, idle and maximum session times, signing a user out everywhere, and password reset by an administrator.
- Q: Does the SSMS 22 extension take part? → A: No. This feature is for the web edition only; SSMS stays as it is today.
- Q: How is running a stored procedure or function (EXEC / CALL) treated by statement permissions? → A: As its own class, "run procedures", separate from "administration" (security, server administration, anything unclassified). Developer has it, Analyst does not, a custom role can add it, and a read-only connection grant refuses it.
- Q: Can administrators open users' private saved queries? → A: Yes, read-only. Administrators can browse and open any user's private library but cannot change, move or delete it. Users are told this alongside the history notice.
- Q: How is Team mode data protected against losing the AKML server? → A: Scheduled and on-demand backups. A daily backup is kept (last 14, in a folder the administrator chooses) and administrators can make one on demand. Each backup is one encrypted file protected by an administrator-set passphrase. Restore runs from the support tool on the server and can move Team mode to a new computer.
- Q: Where do the administration screens live? → A: In a separate Administration area: its own navigation entry, shown only to administrators, with a page per topic. Personal Settings stay for everyone and gain an Account section (change password, my sessions).
- Q: In Team mode, what can a visitor who has not signed in use? → A: Only the sign-in page and the public help links. No editor, formatter, analysis or settings is shown before sign-in, even the parts that run entirely in the browser.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - The owner turns on Team mode, creates users, and they sign in (Priority: P1)

The owner opens the web edition in a browser on the AKML server and turns on Team mode in Settings. They create their own administrator account (the owner) and confirm that the browsers paired so far will be disconnected. Then they create accounts for their colleagues. Each account has a username, a display name, one or more roles and a temporary password.

A colleague opens the web edition from their own computer and sees a sign-in page instead of the PIN. They sign in with the temporary password, are made to choose their own, and land in the workspace. Signing out, being signed out after inactivity, and an administrator disabling the account all end access at once.

**Why this priority**: Every other story depends on knowing who the person is. On its own this story already replaces device-wide PIN pairing with personal, revocable accounts.

**Independent Test**: On an AKML server with Team mode off, turn it on from a browser on that computer and create a user. Then sign in as that user from a browser on another computer, change the password, disable the user, and check what each step allows.

**Acceptance Scenarios**:

1. **Given** Team mode is off, **When** a browser on another computer opens Settings, **Then** the Team mode switch is shown as available only from a browser on the AKML server itself, and cannot be turned on from there.
2. **Given** a browser on the AKML server, **When** the owner turns on Team mode, **Then** they must first create the owner account and confirm that existing pairings will end. After confirming, every paired browser is disconnected and shown the sign-in page.
3. **Given** Team mode is on, **When** an administrator creates a user with a temporary password, **Then** the user can sign in once with it and must choose a new password that meets the policy before anything else opens.
4. **Given** a wrong password is entered five times in a row for one username, **Then** that account is locked for the lockout period, the sign-in page gives the same message as for any failed sign-in (it never reveals whether the username exists), and an administrator can unlock it.
5. **Given** a signed-in user, **When** an administrator disables the account or signs the user out everywhere, **Then** within 5 seconds every session of that user ends, their running statements are cancelled, and their browsers show the sign-in page.
6. **Given** a signed-in user who does nothing for longer than the idle timeout, **Then** the session ends. After signing in again they find their open query tabs and unsaved text in that browser as they left them.
7. **Given** user A signs out on a shared browser, **When** user B signs in on the same browser, **Then** B sees none of A's tabs, unsaved text, saved connections or any other A data held in that browser.
8. **Given** the only active administrator, **When** anyone tries to disable or delete that account or remove its Administrator role, **Then** the action is refused with the reason.
9. **Given** the owner has forgotten their password, **When** a Windows administrator on the AKML server runs the AKML support tool, **Then** they can reset an administrator's password, unlock an account, or turn Team mode off. Nothing else can do this without signing in.
10. **Given** the AKML engine restarts, **When** a signed-in user's browser reconnects within the session lifetime, **Then** the user stays signed in.
11. **Given** Team mode is on and a browser that has not signed in, **When** it opens any workspace address (editor, settings, history, administration), **Then** it is shown the sign-in page, and the editor, formatter and analysis are not usable.

---

### User Story 2 - Each user keeps a personal library of saved queries (Priority: P1)

A user writes a query, saves it to **My queries** with a name, an optional description, a folder and optionally the connection and database it is for. Later, on any browser, they find it by searching name, description or text, open it in a new tab, run it, change it and save again. Every save keeps a version they can compare and restore. In single-user installs (Team mode off) the same library exists and belongs to the owner.

**Why this priority**: Saving queries per user is half of the owner's request, and it is useful even before roles, sharing or audit exist.

**Independent Test**: As one user, save, search, open, change, re-save, compare versions, restore and delete queries. Then sign in as another non-administrator and confirm none of them is visible, and as an administrator and confirm they can be opened read-only only. Repeat with Team mode off.

**Acceptance Scenarios**:

1. **Given** a tab with SQL text, **When** the user saves it to My queries with a name and folder, **Then** it appears in the library and the tab now shows the query's name and is linked to it.
2. **Given** a tab linked to a saved query, **When** the user saves again, **Then** the saved query is updated and the previous text is kept as a version. No duplicate is created.
3. **Given** a library of saved queries, **When** the user types part of a name, description or SQL text in the library search, **Then** matching queries are listed, and opening one opens it in a new tab connected to its linked connection and database when the user still has access to that connection.
4. **Given** a saved query with several versions, **When** the user compares two versions or restores one, **Then** they see the differences side by side, and a restore becomes the newest version without losing any other version.
5. **Given** a user deletes a saved query or folder, **Then** it moves to Recently deleted, where the user can restore it for 30 days.
6. **Given** a tab opened from a saved query that changed since (from another browser or another user in a shared folder), **When** the user saves, **Then** they are told it changed and can save theirs as the newest version (the other change stays as a version), save as a copy, or cancel.
7. **Given** user B, a non-administrator, **When** B browses or searches the library, **Then** none of user A's private queries ever appears, and opening one by its link is refused.
8. **Given** an administrator, **When** they choose user A in the library, **Then** they can browse and open A's private queries read-only. They cannot save, move, rename or delete them, and each opening is recorded in the audit log.
9. **Given** the user has `.sql` files, **When** they import them into a folder, **Then** each file becomes a saved query named after the file.

---

### User Story 3 - Each user's history is their own, and administrators can review it (Priority: P1)

In Team mode every statement a user runs is recorded in that user's history. A user sees only their own history, on any browser. Administrators can open any user's history to review it. Users are told this plainly.

**Why this priority**: Today one history is shared by every paired browser. As soon as several people sign in, each person's queries would be visible to all the others unless history is separated. That makes this part of the minimum safe Team mode.

**Independent Test**: Run statements as two users. Check that each sees only their own history on two different browsers, and that an administrator can filter history by either user.

**Acceptance Scenarios**:

1. **Given** Team mode is on and users A and B have run statements, **When** A opens History, **Then** only A's entries are listed, and the same list appears on any browser A signs in to.
2. **Given** an administrator, **When** they open History and choose a user, **Then** they see that user's history read-only, and the choice of user is part of the history search.
3. **Given** Team mode is on, **When** any non-administrator opens History or My queries, **Then** a short notice says that administrators can view their query history and their private saved queries.
4. **Given** history recorded before Team mode was turned on, **Then** it belongs to the owner.
5. **Given** a user deletes or renames their own history entries, **Then** it affects only their history. The audit log keeps its own record of the runs (Story 7).

---

### User Story 4 - The administrator controls what each role may do (Priority: P2)

The administrator assigns roles to users. The built-in roles are Administrator (everything), Developer (all statement classes, grid edits, personal connections, AI, creating shared folders) and Analyst (read statements only, AI, no grid edits, no personal connections). The administrator can also create custom roles by ticking permissions or by copying a built-in role. A user's permissions are everything their roles allow together. AKML refuses statements outside the user's allowed classes before any part of the script runs.

**Why this priority**: Granting permissions is the core of the request, but it builds on accounts (Story 1). Without it every user is effectively a Developer.

**Independent Test**: Create an Analyst user and a custom role. As those users, run scripts containing each statement class and use each controlled feature. Check that exactly the granted ones work and that each refusal names the statement, its line and the missing permission.

**Acceptance Scenarios**:

1. **Given** an Analyst, **When** they run a script whose third statement is an UPDATE, **Then** nothing in the script runs, and they are told which statement (and line) needs the "data change" permission.
2. **Given** an Analyst, **When** they run a script of SELECT statements, **Then** it runs normally.
3. **Given** a user without "schema change", **When** they apply a refactoring or a schema script that would change schema, **Then** it is refused the same way.
4. **Given** a statement AKML cannot classify with confidence, **When** a user without the "administration statements" permission runs it, **Then** it is refused as "administration".
5. **Given** an Analyst, **When** they run `EXEC dbo.MonthlyReport`, **Then** it is refused for the missing "run procedures" permission. **Given** a custom role with read statements and run procedures, **Then** the same call runs, while a GRANT or a server-administration statement is still refused.
6. **Given** the administrator creates a custom role "Reporting" with read statements and AI, and assigns it, **Then** the user's next action follows the new permissions without signing in again.
7. **Given** built-in roles, **Then** they cannot be changed or deleted, but can be copied into a custom role.
8. **Given** a user without the AI permission, **Then** AI features are hidden or disabled with the reason, and nothing is sent to an AI provider on their behalf.
9. **Given** a role is edited, **Then** a short note on the roles page reminds the administrator that data permissions belong in SQL Server, and that a read-only role should be paired with read-only SQL logins on its connections.

---

### User Story 5 - The administrator shares connections, and users only reach what they are granted (Priority: P2)

The administrator defines shared connections: a name, SQL Server or PostgreSQL, server, database, and a SQL login with its password, which stays on the AKML server and is never sent to any browser. They can also mark a connection as signing in with the AKML server's own Windows account. They test it, then grant it to roles or users with an access level: read only, read and change data, or full. Users see only the connections granted to them, connect without knowing the password, and are held to the narrower of their role's permissions and the grant's access level. Users whose role allows it can also add personal connections with their own login, which belong to their account.

**Why this priority**: This makes permissions real. The administrator decides which servers each person reaches and with which SQL login, so a production server can be read-only for developers who have full rights on a test server.

**Independent Test**: Create two shared connections with different access levels, grant them to different roles, and sign in as members of each role. Check what is listed, what connects, which statements are refused, and that no password reaches the browser.

**Acceptance Scenarios**:

1. **Given** a shared connection granted to the Developer role with "read only", **When** a Developer runs an UPDATE on it, **Then** the statement is refused, even though their role allows data changes elsewhere.
2. **Given** a user not granted a shared connection, **Then** it does not appear in their connection list, and any attempt to connect to it is refused.
3. **Given** a shared connection with a stored password, **Then** the password never appears in any browser, page, export, log or audit entry. Editing the connection shows that a password is stored without showing it, and lets the administrator replace it.
4. **Given** a user on another computer, **When** they try to make a personal connection with Windows authentication, **Then** it is refused with the reason. Windows authentication from another computer is possible only through a shared connection the administrator marked to use the AKML server's Windows account.
5. **Given** a user whose roles do not allow personal connections, **Then** the option to add one is not offered.
6. **Given** a user with personal connections and a remembered password, **Then** only that user can see or use them, and they appear on any browser the user signs in to.
7. **Given** an administrator revokes a grant, **Then** the user's open sessions on that connection are disconnected within 5 seconds and the user is told why.
8. **Given** a shared connection limited to a list of databases, **When** a user tries to switch to a database not on the list, **Then** it is refused.

---

### User Story 6 - Teams share query folders (Priority: P3)

A user with the "create shared folders" permission creates a shared folder and grants view or edit to users or roles. Viewers can open, run and copy its queries into My queries. Editors can also add, change, move and delete queries in it. Administrators can see and manage every shared folder.

**Why this priority**: Sharing standard queries is valuable for teams but builds on personal saved queries (Story 2) and roles (Story 4).

**Independent Test**: Create a shared folder, grant view to one role and edit to one user, and check each member's abilities, including a save conflict between two editors.

**Acceptance Scenarios**:

1. **Given** a shared folder with view granted to the Analyst role, **When** an Analyst opens a query from it, **Then** they can run it and copy it to My queries, but they cannot save changes into the folder.
2. **Given** an editor of the folder, **When** they change a query, **Then** other members see the new text the next time they open it, and every change is a version showing who made it.
3. **Given** subfolders, **Then** they have the access of their parent folder.
4. **Given** the folder's owner leaves (their account is deleted), **Then** ownership passes to the administrator who deleted the account, and nothing in the folder is lost.
5. **Given** a user with no grant on a shared folder, **Then** the folder does not appear for them.

---

### User Story 7 - Administrators review an audit log (Priority: P3)

Administrators open an audit log that records the following:

- sign-ins and failed sign-ins, with the source computer's address;
- sign-outs and lockouts;
- password changes and resets;
- every change to users, roles, grants, shared connections, folders, policies and Team mode itself, with before and after values and never a secret;
- every statement run or refused: user, connection, server, database, time, outcome, rows affected and statement text.

Entries can be filtered by user, event, connection and date, and exported. Nobody can edit or delete them; they expire only by retention.

**Why this priority**: Accountability is expected of a professional team tool. It records the stories above, so it comes after them.

**Independent Test**: Perform each event type in the audit checklist and confirm exactly one matching entry for each, with the expected fields and no secrets.

**Acceptance Scenarios**:

1. **Given** a failed sign-in, **Then** the audit log shows the username tried, the time, the source address and the reason (wrong password, locked, disabled).
2. **Given** an administrator changes a user's roles, **Then** the entry shows who changed what, from what, to what.
3. **Given** a user deletes their history, **Then** the audit records of their runs remain.
4. **Given** a statement longer than the audit text limit, **Then** the entry keeps its beginning and is marked as shortened.
5. **Given** an administrator exports the audit log for a date range, **Then** the file holds exactly the filtered entries and is labelled as containing personal data.

---

### User Story 8 - Settings, styles and snippets follow the user; teams get shared snippets and styles (Priority: P3)

A user's settings (theme, editor, code analysis, execution), format styles and snippets are kept with their account. They apply on every browser the user signs in to. Administrators, and roles with the permission, can publish team snippets and team format styles that every user can use but only publishers can change.

**Why this priority**: It completes "the user's things follow the user", but the workspace is fully usable without it.

**Independent Test**: Change settings, create a style and a snippet in one browser, then sign in on a second browser and find them applied. Publish a team snippet and use it as another user.

**Acceptance Scenarios**:

1. **Given** a user changes the theme and editor font in one browser, **When** they sign in on another browser, **Then** the same settings apply within 5 seconds of sign-in.
2. **Given** a published team format style, **When** a user picks it as their active style, **Then** formatting uses it, and the user cannot change it unless they have the publish permission.
3. **Given** a browser that holds data from before Team mode (settings, styles, snippets, saved connections), **When** the first account signs in on it, **Then** that user is offered once to import that data into their account, and declining leaves the data in the browser untouched.

---

### Edge Cases

- **Team mode turned off**: only an administrator on a browser on the AKML server, or the support tool, can turn it off. All sessions end, PIN pairing returns with a new PIN, and the single-user workspace uses the owner's data. Every other account's data is kept unchanged and is available again if Team mode is turned back on.
- **Upgrade from an earlier version**: nothing changes until Team mode is turned on. Existing pairings, the shared history, browser settings and saved connections stay as they are.
- **Turning Team mode on or off while statements run**: running statements get 30 seconds to finish. After that they are cancelled. The confirmation says so beforehand, and each browser is told why it was signed out. *(Plan-time amendment A2, 2026-11-25: the grace period is 30 seconds.)*
- **Same user on several browsers**: allowed. Each browser is its own session, listed on the user's sessions page, where the user can sign out the others.
- **Password changed**: all other sessions of that user end.
- **Saved query linked to a connection the user has lost access to**: it opens without connecting and says why.
- **A shared connection is deleted**: grants to it go, saved queries linked to it open without a connection, and open sessions on it end.
- **User deleted**: the administrator chooses to transfer the user's private saved queries to another user or delete them. Shared folders they own pass to the deleting administrator. Their history stays visible to administrators until retention removes it. Audit entries keep their username.
- **Username reuse**: a deleted user's username can be reused only after their audit and history entries are labelled so the two people cannot be confused.
- **Two administrators edit the same user or role at once**: the second save is refused and says that somebody else changed the record. What was typed stays on the screen, and nothing is silently overwritten. How the current values are reached depends on the page: the user and the role editor show them when they are closed and opened again; a shared connection, its grants and the grants of a folder offer to load them in place ("Load the current version", "Load the current list"); the security policy fills them in and names each value that changed (UI test 2026-12-29).
- **Clock or engine restart during a session**: sessions are judged on the AKML server's clock and survive an engine restart within their lifetime.
- **A script mixing allowed and refused statements**: nothing runs. The refusal lists every refused statement with its line, not only the first one.
- **PostgreSQL connections**: classes, grants and refusals apply in the same way as for SQL Server.
- **Browser on the AKML server in Team mode**: it signs in like any other browser. Only it can use a personal Windows-authentication connection, which signs in as that browser's Windows user, as today.
- **The AKML server is reachable from other computers only over its encrypted connection** (the existing rule for network access). Sign-in is never offered over an unencrypted link from another computer.
- **Backup passphrase lost**: backups made with it cannot be restored. An administrator can set a new passphrase, and the next backup uses it.
- **Restoring an older backup**: everything after the backup's date is lost, including audit entries. The confirmation says so, and the restore itself is the first audit entry afterwards.
- **SSMS on the same computer**: SSMS history and behaviour are unchanged. History recorded by SSMS is never shown to Team mode users, and SSMS never shows Team mode users' history.

## Requirements *(mandatory)*

### Functional Requirements

#### Team mode and the owner

- **FR-001**: The system MUST offer Team mode as a setting that is off by default. With Team mode off, the web edition MUST behave as before this feature (PIN pairing, no sign-in), except for the additions this spec names for single-user use (My queries).
- **FR-002**: Team mode MUST be turned on only from a browser on the AKML server itself, or by the AKML support tool run by a Windows administrator of that computer. Turning it on MUST create the owner account first and MUST ask for confirmation that existing pairings will end.
- **FR-003**: When Team mode is turned on, the system MUST end every existing pairing and require sign-in from every browser, including browsers on the AKML server. Until a browser signs in, it MUST show only the sign-in page and the public help links. No part of the workspace may be shown or usable, including formatting, analysis and settings that run entirely in the browser.
- **FR-004**: Team mode MUST be turned off only by an administrator on a browser on the AKML server, or by the support tool. Turning it off MUST end all sessions, restore PIN pairing with a new PIN, and keep every account's data for a later return to Team mode.
- **FR-005**: The history and the library that existed before Team mode was turned on MUST belong to the owner. With Team mode off, the single-user workspace MUST use the owner's data.
- **FR-006**: The support tool MUST let a Windows administrator of the AKML server do four things: reset an administrator's password (to a temporary one), unlock an account, turn Team mode off, and restore a backup. Each use MUST be recorded in the audit log.
- **FR-006a**: The system MUST back up all Team mode data automatically once a day and keep the last 14 backups, in a folder the administrator chooses. The data covers accounts, roles, grants, shared connections with their stored passwords, personal connections, saved queries with their versions and folders, history, preferences, team snippets and styles, policies and the audit log. Administrators MUST also be able to make a backup on demand and download any kept backup.
- **FR-006b**: Each backup MUST be a single file encrypted with a passphrase an administrator sets. Turning on Team mode MUST ask the owner for this passphrase. Until it is set, no backup runs and administrators see a warning. A changed passphrase applies to later backups only. Without the passphrase a backup cannot be read, and the backup settings MUST say so.
- **FR-006c**: Restoring a backup (support tool only) MUST replace all Team mode data with the backup's contents after a confirmation that names the backup's date. It MUST work on a different computer, where shared connections keep working without re-entering their passwords and users sign in with their existing passwords. A restore MUST end every session.
- **FR-006d**: A backup that fails, or a backup folder that cannot be written, MUST be shown to administrators in the workspace until a later backup succeeds. Backups made, failed and restored MUST be recorded in the audit log.
- **FR-006e**: In Team mode, administration MUST live in a separate Administration area. It has its own navigation entry, shown only to administrators, and one page per topic: users, roles, shared connections, shared folders, audit log, history and private-library review, backups, security policy and Team mode. A non-administrator MUST NOT see the entry, and opening an Administration address directly MUST be refused. With Team mode off, the Team mode switch MUST be in Settings.

#### Accounts, sign-in and sessions

- **FR-007**: Administrators MUST be able to create, edit, disable, enable, unlock and delete user accounts, reset a user's password to a temporary one, and sign a user out everywhere. An account has a username (unique regardless of letter case, 3–64 characters), a display name, an optional email address (informational only; the system sends no email), one or more roles and a status (active, disabled or locked).
- **FR-008**: A user signing in with a temporary password MUST choose a new password before reaching the workspace. Administrators MUST never see or choose a user's own password.
- **FR-009**: Passwords MUST be at least 12 characters by default; an administrator may raise this minimum but not set it below 8. A password MUST NOT contain the username and MUST NOT be on a list of commonly used passwords. Passwords MUST NOT expire on a schedule, but an administrator MUST be able to require a change at next sign-in; someone who is signed in is asked at once (UI test 2026-12-29).
- **FR-010**: Passwords MUST be stored only in a form from which they cannot be recovered, on the AKML server, and MUST never appear in logs, exports or the audit log.
- **FR-011**: After 5 consecutive failed sign-ins for one username (the count is configurable), the account MUST be locked for 15 minutes (configurable). Failed sign-ins MUST show one message whatever the cause, so the page never reveals whether a username exists or is locked or disabled. The audit log records the real reason. Repeated failures from one source address MUST also be slowed down.
- **FR-012**: Sessions MUST end after an idle time (default 2 hours, configurable from 5 minutes to 24 hours) and a maximum lifetime (default 12 hours, configurable up to 7 days). A running statement counts as activity.
- **FR-013**: Disabling a user, signing them out everywhere, deleting them, or changing their password MUST end their affected sessions and cancel their running statements within 5 seconds. A user's own password change ends their other sessions but keeps the current one.
- **FR-014**: In an Account section of their personal Settings, users MUST be able to change their own password, see their active sessions (browser, address, signed in, last active) and sign out any of them.
- **FR-015**: The system MUST refuse to disable, delete or remove the Administrator role from the last active administrator.
- **FR-016**: Sessions MUST survive a restart of the AKML engine within their lifetime.
- **FR-017**: Sign-in from another computer MUST happen only over the encrypted connection the AKML server already requires for network access.
- **FR-018**: Data the web edition keeps in the browser (open tabs, unsaved text, workspace layout, cached schema, AI provider keys) MUST be kept separately per user. After sign-out, another user signing in on the same browser MUST NOT see or use it. Users MUST be able to sign out and also remove their data from that browser.

#### Roles and permissions

- **FR-019**: The system MUST provide these permissions:
  - Administration: manage users; manage roles; manage shared connections and grants; view the audit log, every user's history and every user's private saved queries (read-only); manage Team mode policies; publish team snippets and team styles.
  - Work: run read statements; run data-change statements; run schema-change statements; run procedures; run administration statements; edit data in the results grid; add personal connections; use AI assistance; create shared folders.
- **FR-020**: The system MUST provide three built-in roles that cannot be changed or deleted:
  - Administrator: every permission.
  - Developer: every work permission.
  - Analyst: read statements and AI assistance only.

  Administrators MUST be able to create, rename, change and delete custom roles, and to copy any role into a new custom role.
- **FR-021**: A user's permissions MUST be the combination of all their roles' permissions. Changes to roles or role assignments MUST apply to the user's next action without signing in again.
- **FR-022**: Before running a script for a user, the system MUST classify every statement into one of the five statement classes (read, data change, schema change, run procedures, administration), for both SQL Server and PostgreSQL. If any statement is not allowed for that user on that connection, the system MUST run nothing and list every refused statement with its line and the missing permission. Every call of a stored procedure or function (EXEC, CALL) MUST count as "run procedures", whatever the procedure does. A statement the system cannot classify with confidence MUST count as "administration".
- **FR-023**: Grid edits, refactorings and generated scripts that change data or schema MUST be held to the same statement-class permissions as typed SQL.
- **FR-024**: The roles page MUST tell administrators that the statement check is a safeguard, not a security boundary, and that real data permissions belong to the SQL login of each connection.
- **FR-025**: Without the AI permission, AI features MUST be unavailable, with the reason, and nothing MUST be sent to an AI provider on that user's behalf.
- **FR-026**: Every permission whose action passes through the AKML server MUST also be enforced there. Hiding a control in the browser is never the only protection for such an action. *(Plan-time amendment A1, 2026-11-25.)* AI assistance calls the AI provider directly from the browser with the user's own key, so the server never sees that call. It is enforced in the browser (FR-025), and the server refuses its own AI services to users without the permission. What a user could send to a provider is text they can already see and copy (see Out of Scope).

#### Connections

- **FR-027**: Administrators MUST be able to create, test, edit and delete shared connections. A shared connection has a name, a kind (SQL Server or PostgreSQL), a server, a default database, an optional list of allowed databases, and its sign-in. The sign-in is either a SQL login with a password stored on the AKML server, or the AKML server's Windows account, which the administrator must choose explicitly.
- **FR-028**: Stored connection passwords MUST never be sent to any browser or written to logs, exports or the audit log. Editing a connection MUST show that a password is stored and allow replacing it, never revealing it.
- **FR-029**: Administrators MUST be able to grant a shared connection to roles and to individual users, each grant with an access level:
  - *read only*: read statements;
  - *read and change data*: read, data change and run procedures;
  - *full*: every class.

  The statements a user may run on a connection MUST be limited by both their role permissions and the most generous grant they hold on that connection.
- **FR-030**: Users MUST see and use only the shared connections granted to them. Revoking a grant MUST disconnect the user's open sessions on that connection within 5 seconds and tell them why.
- **FR-031**: Users whose roles allow it MUST be able to add personal connections, which belong to their account, follow them to any browser and are visible only to them. A personal connection's remembered password MUST be usable only by that user.
- **FR-032**: In Team mode, Windows authentication from a browser on another computer MUST be refused, except through a shared connection the administrator set to use the AKML server's Windows account. A personal Windows-authentication connection is allowed only from a browser on the AKML server, where it signs in as that browser's Windows user.

#### Saved queries

- **FR-033**: Every user MUST have a private library (My queries) of saved queries organised in folders. It exists in both modes: with Team mode off it belongs to the owner.
- **FR-034**: A saved query MUST hold a name, the SQL text (up to the editor's 10 MB document limit), an optional description, an optional linked connection and database, its folder, and who created and last changed it and when.
- **FR-035**: Users MUST be able to save a tab to the library, open a saved query in a new tab, save changes back to it, save it as a copy, rename it, move it, duplicate it, delete it, import `.sql` files into it, and download it as a `.sql` file.
- **FR-036**: Every save MUST keep the previous text as a version (up to the last 100 versions per query). Users MUST be able to compare any two versions and restore one as the newest version.
- **FR-037**: Users MUST be able to search their library, and the shared folders they can see, by name, description and SQL text.
- **FR-038**: Saving a query that changed since the tab opened it MUST tell the user and offer three choices: save as the newest version (keeping the other change as a version), save as a copy, or cancel.
- **FR-039**: Deleted queries and folders MUST be recoverable for 30 days from Recently deleted, by their owner or, for shared folders, by an editor or administrator.
- **FR-040**: Users with the permission MUST be able to create shared folders and grant view or edit to users and roles. Subfolders MUST have their parent's access. Administrators MUST be able to see and manage every shared folder. Viewers MUST be able to open, run and copy queries. Editors MUST also be able to add, change, move and delete queries in the folder.
- **FR-041**: A private saved query MUST never be shown or opened for anyone but its owner and administrators, except where this spec transfers it on account deletion. Administrators MUST be able to browse, search and open any user's private library read-only. They MUST NOT be able to save, rename, move or delete another user's private queries.

#### History

- **FR-042**: In Team mode every run MUST be recorded in the history of the user who ran it. A user MUST see only their own history, on any browser.
- **FR-043**: Administrators MUST be able to view any user's history read-only, choosing the user as part of the history search.
- **FR-044**: In Team mode, the History and My queries views of every non-administrator MUST say that administrators can view their query history and their private saved queries. The first sign-in of every user MUST say the same.
- **FR-045**: History recorded by the SSMS extension MUST NOT be shown to Team mode users, and Team mode history MUST NOT be shown in SSMS.

#### Audit log

- **FR-046**: The system MUST record in the audit log:
  - sign-ins and failed sign-ins, with the username tried and the source address;
  - sign-outs, session expiries, lockouts and unlocks;
  - password changes and resets;
  - creation, change and deletion of users, roles, grants, shared connections, shared folders and policies, with before and after values and no secrets;
  - Team mode on and off;
  - uses of the support tool;
  - an administrator viewing another user's history or opening another user's private saved query;
  - every statement run or refused, with user, connection, server, database, time, outcome, rows affected and statement text.
- **FR-047**: Statement text in the audit log MUST be kept up to 64 KB per entry. Longer text MUST be shortened and marked as shortened.
- **FR-048**: Nobody MUST be able to change or delete audit entries. Entries MUST be removed only by retention: 365 days by default, configurable from 30 days to 10 years.
- **FR-049**: Administrators MUST be able to filter the audit log by user, event type, connection and date range, and export the filtered entries. The export MUST be labelled as containing personal data.

#### Settings, styles and snippets

- **FR-050**: In Team mode, a user's settings (theme, editor, code analysis, execution), format styles and snippets MUST be kept with their account and applied on every browser they sign in to.
- **FR-051**: Users with the publish permission MUST be able to publish team snippets and team format styles. Every user can use them; only publishers can change or remove them.
- **FR-052**: On the first sign-in on a browser that holds data from before Team mode, the system MUST offer that user, once, to import it into their account, listing what will be imported. Declining MUST leave the data in the browser untouched.

#### Scope boundary

- **FR-053**: The SSMS 22 extension MUST behave exactly as before this feature.

### Key Entities

- **Team mode state**: whether Team mode is on, who the owner is, and the security policy (password minimum, lockout count and period, idle and maximum session time, audit retention).
- **User account**: username, display name, optional email, status, roles, whether a password change is required, last sign-in, and creation details. Owns personal data.
- **Role**: built-in or custom; a name and a set of permissions.
- **Permission**: one capability from the fixed list in FR-019.
- **Session**: one signed-in browser of one user: the source address, browser description, start, last activity and expiry.
- **Shared connection**: an administrator-defined database target with its kind, server, default and allowed databases, and sign-in method. Its secret is held only on the AKML server.
- **Connection grant**: links a shared connection to a role or a user with an access level.
- **Personal connection**: a connection a user owns, with an optional remembered password usable only by that user.
- **Folder**: private (owned by one user) or shared (with an owner and grants of view or edit to users and roles). Contains saved queries and subfolders.
- **Saved query**: name, text, description, linked connection and database, folder, and its versions.
- **Query version**: an earlier text of a saved query, with who saved it and when.
- **History entry**: one run by one user (existing history fields plus the user).
- **Audit event**: an unchangeable record of one security-relevant event or statement run.
- **Team snippet / team style**: a snippet or format style published for every user.
- **User preferences**: a user's settings, own styles and own snippets.
- **Backup**: one encrypted file holding all Team mode data at a point in time, with its date, the AKML version that made it, and whether it was scheduled or made on demand.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: An administrator can turn on Team mode and create a user, and that user can sign in from another computer, in under 5 minutes in total.
- **SC-002**: A new user can sign in, choose their password and run a first query on a granted connection in under 2 minutes.
- **SC-003**: In the acceptance tests, 100% of attempts to reach another user's private data are refused. This covers saved queries and history (as a non-administrator), personal connections, settings, and browser-held tabs and text, and any attempt by an administrator to change another user's private queries.
- **SC-004**: Every statement in the committed classification test set (SQL Server and PostgreSQL) is classified as expected, and no script containing a refused statement runs any of its statements.
- **SC-005**: Disabling a user, signing them out everywhere, or revoking a connection grant takes effect on all their sessions within 5 seconds.
- **SC-006**: After a full acceptance run, no shared-connection password, user password or temporary password appears in any browser, page, export, log file or audit entry.
- **SC-007**: A user finds a saved query by name or text in a library of 5,000 queries within 1 second.
- **SC-008**: With 50 users signed in and running queries at the same time, sign-in and opening a saved query each complete within 2 seconds.
- **SC-009**: Every event type in the audit checklist produces exactly one audit entry with the expected user, time, source and outcome.
- **SC-010**: With Team mode off, every existing web acceptance test passes unchanged, and an upgraded install keeps 100% of its history, pairings and browser settings.
- **SC-011**: A user's settings, styles and snippets are applied on a second browser within 5 seconds of sign-in.
- **SC-012**: In a hallway test, 9 of 10 first-time administrators create a user, give them a role and grant a connection without help.
- **SC-013**: A backup restored on a freshly installed computer brings back 100% of accounts, roles, grants, saved queries, history and audit entries. Every shared connection works without re-entering its password, and users sign in with their existing passwords.

## Assumptions

- The target is a team of up to 200 accounts with up to 50 signed in at once, on one AKML server. There is one organisation per AKML server.
- The existing encrypted network connection (required whenever the web edition is reachable from other computers) protects sign-in. No new network setup is needed.
- Session defaults are 2 hours idle and 12 hours maximum. Lockout defaults are 5 failures and 15 minutes. These follow common practice for internal tools and can be changed by an administrator.
- The audit log keeps statement text (up to 64 KB per entry) because the owner chose full accountability. Users are told that administrators can view their history and their private saved queries.
- AI provider keys stay in the browser, kept per user (FR-018). Administrator-managed AI agents for the team are not part of this feature.
- Open query tabs stay in the browser where they were opened, kept per user. They do not follow the user to other browsers.
- Account recovery needs a Windows administrator on the AKML server (the support tool). There is no self-service "forgot password" by email.
- Turning Team mode on or off is expected to happen while few or no statements are running. Running ones get 30 seconds to finish before they are cancelled (amendment A2).

## Out of Scope

- Windows or Active Directory sign-in, single sign-on and two-step verification.
- The SSMS 22 extension (sign-in, saved queries or history in SSMS).
- More than one organisation on one AKML server.
- Row-level or column-level data security, and preventing users from copying data they can see.
- Teams or groups as a separate concept from roles.
- Sending email (invitations, password reset links, notifications).
- Moving open query tabs between browsers.
