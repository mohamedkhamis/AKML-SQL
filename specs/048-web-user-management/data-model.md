# Data Model: Team Mode — Users, Roles and Saved Queries

**Feature**: [spec.md](./spec.md) · **Research**: [research.md](./research.md) · **Date**: 2026-11-25

Storage is the Team store folder (research R2): `team.db`, `audit.db` and `history.db` (SQLite, WAL), plus per-user
and shared style and snippet folders. Times are UTC ISO-8601 text, as `HistoryDatabase` stores them. Ids are 32-hex
GUIDs (`Guid.NewGuid().ToString("N")`), except the fixed ids below. Every table that administrators edit has a
`row_version` integer for optimistic concurrency (the spec's "two administrators" edge case).

## 1. team.db

### 1.1 team_state (one row)

| Field | Type | Rules |
| --- | --- | --- |
| `state` | text | `never` · `on` · `off` (R4). Starts as `never` when the store is first created for the library. |
| `owner_user_id` | text | Always `owner`, the fixed id of the local owner (R4). |
| `activated_utc` | text? | First time it went `never` → `on`; the R4 migrations ran then. |
| `store_epoch` | int | Bumped by every support-tool write; the engine polls it every 5 s (R8, R22). |
| `schema_version` | int | In `metadata`, as `HistoryDatabase` does; 1 for this feature. |

**State transitions**:

```text
never ──TeamEnable (on server; owner credentials + passphrase) / support "team on"──▶ on
on ──TeamDisable (admin on server) / support "team off"──▶ off
off ──TeamEnable (on server; owner password) / support "team on"──▶ on
```

- **Entering `on`:**
  - every bearer pairing token is revoked;
  - `pairing-pin.txt` says sign-in is required;
  - every bridge connection except the caller's is closed;
  - engine sessions are cleared: idle ones at once, ones with a running statement after it finishes or 30 seconds,
    whichever is first (amendment A2).
- **Leaving `on`:**
  - every session ends;
  - every bridge connection closes;
  - engine sessions are cleared with the same 30-second grace;
  - on LAN, a new PIN is minted.
- **Every transition, and every engine start,** rewrites the `teamMode` field of the page manifest
  `{app}\Web\akml-engine.json` when that file exists (research R20).
- **Who a bridge request acts for:**
  - in `never` and `off`, the owner (`TeamPrincipal.Owner`, no sign-in session), bound at the handshake;
  - in `on`, the signed-in user;
  - over the named pipe, nobody (research R4).
- **Restore** puts back the state the backup holds and ends every session.

### 1.2 policy (one row)

| Field | Default | Range |
| --- | --- | --- |
| `password_min_length` | 12 | 8–128 |
| `lockout_threshold` | 5 | 3–20 |
| `lockout_minutes` | 15 | 1–1440 |
| `idle_minutes` | 120 | 5–1440 |
| `max_session_hours` | 12 | 1–168 |
| `audit_retention_days` | 365 | 30–3650 |
| `row_version` | — | — |

A change of the length applies to new passwords, of the lockout to the next failed sign-in, of the session times to the next
session sweep, which a save runs at once: shortening them ends the sessions already past them. A shorter retention deletes the
older entries within a day. (UI test 2026-12-29, AD-16: the page says so.)

### 1.3 users

| Field | Type | Rules |
| --- | --- | --- |
| `id` | text PK | `owner` for the owner; otherwise a GUID. |
| `username` | text | 3–64 characters: letters A to Z, digits 0 to 9, `.`, `_`, `-`, `@`. Unique among non-deleted users, case-insensitive (`username_key` = upper-invariant). |
| `display_name` | text | 1–100 characters. |
| `email` | text? | At most 254 characters; informational only. |
| `password_hash` | text? | `pbkdf2-sha256$iter$salt$hash` (R6). Null for the owner while the state is `never`. |
| `must_change_password` | int | Set by create, reset and the support tool, and by the administrator's "require change". |
| `status` | text | `active` · `disabled` · `deleted` (a tombstone: kept for labels in audit and history). |
| `failed_count` | int | Consecutive failed sign-ins (R7). |
| `locked_until_utc` | text? | Locked while it is in the future. |
| `created_utc`, `created_by` | | |
| `last_sign_in_utc` | text? | Null means the next sign-in is the first (FR-044 notice). |
| `row_version` | int | |

**Rules**:

- **The last administrator.** The last *active* user holding the built-in `administrator` role cannot be disabled,
  deleted or have that role removed (FR-015). A lockout of that user still happens; the support tool unlocks. The
  check and the change are one immediate transaction (review R23, 2026-12-03).
- **The owner account** cannot be deleted: turning Team mode on again checks its password, which a tombstone does not
  have (review R08, 2026-12-03). It can be disabled, demoted or have its password reset. Its Administrator role is
  seeded only with the account; a role an administrator removed later is not given back (review R13).
- **Delete** (FR-007, edge cases):
  1. The administrator chooses: transfer the private library to user X, or delete it. X is another account that is
     not deleted (a disabled one may receive it); any other recipient refuses the deletion before anything changes
     (review R36, 2026-12-03). Deletions on one store run one at a time, so the recipient is still an account when
     the library reaches it.
  2. Shared folders the user owns pass to the deleting administrator. The user's own shared-folder and
     shared-connection grants are removed (review R34, 2026-12-03).
  3. Personal connections, the style and snippet folders and the preferences are removed.
  4. History stays until retention removes it.
  5. The row becomes a tombstone with `status = deleted`, so its username can be reused while old entries keep
     the old person's id.
- **Display.** Audit and history show "{username} (deleted account)" for tombstones.

**Status transitions**:

```text
active ──disable──▶ disabled ──enable──▶ active
active/disabled ──delete──▶ deleted (terminal)
active ──N failures──▶ locked (active + locked_until) ──expiry / unlock──▶ active
```

### 1.4 roles · role_permissions · user_roles

| Table | Fields |
| --- | --- |
| `roles` | `id`, `name` (1–64, unique case-insensitive), `is_built_in`, `row_version` |
| `role_permissions` | `role_id`, `permission` (one of the 15 ids below) |
| `user_roles` | `user_id`, `role_id`; at least one role per active user |

**Permission ids** (FR-019):

| Group | Id | Spec wording |
| --- | --- | --- |
| Administration | `users.manage` | manage users |
| | `roles.manage` | manage roles |
| | `connections.manage` | manage shared connections and grants |
| | `activity.review` | view the audit log, every user's history and private libraries (read-only) |
| | `team.manage` | manage Team mode policies (policy, backups, Team mode switch) |
| | `team.publish` | publish team snippets and team styles |
| Work | `run.read` · `run.data` · `run.schema` · `run.procedures` · `run.admin` | the five statement classes |
| | `grid.edit` | edit data in the results grid |
| | `connections.personal` | add personal connections |
| | `ai.use` | use AI assistance |
| | `folders.share` | create shared folders |

**Built-in roles** (fixed ids; they cannot be changed or deleted, but can be copied):

- `administrator`: all 15 permissions.
- `developer`: the 9 work permissions.
- `analyst`: `run.read`, `ai.use`.

**Effective permissions** are the union over the user's roles. They are cached per user and rebuilt when roles,
assignments or grants change.

### 1.5 sessions

| Field | Notes |
| --- | --- |
| `id` | GUID; shown as "this session" in lists |
| `token_hash` | SHA-256 hex of the 32-byte token (R5); unique |
| `user_id` | |
| `created_utc`, `last_activity_utc` | activity flushed from memory every 60 s |
| `idle_expires_utc`, `absolute_expires_utc` | computed from `policy` |
| `source_address`, `browser_label` | for the sessions list (FR-014) |
| `ended_utc`, `end_reason` | `signed_out` · `idle` · `max_age` · `ended_by_admin` · `password_changed` · `password_reset` · `disabled` · `deleted` · `team_off` · `restored` |

Rows are never deleted. A session the store has no row for began in a store that this one replaced: its reason is
`restored` when `metadata` has `restored_utc`, which a restore writes, and `unknown` otherwise (UI test 2026-12-29, AD-22).

A session is valid when `ended_utc` is null, both expiries are in the future and the user is active. A lockout refuses
new sign-ins only: it does not end or suspend a session already signed in, or anyone guessing a password could sign the
real user out (the denial-of-service lever R7 rejects).
A running statement on an engine session bound to the sign-in session counts as activity (R8). What the page sends by itself
does not (ipc-team.md §4.7).

### 1.6 shared_connections · connection_grants

| Field | Rules |
| --- | --- |
| `id`, `name` | name 1–100, unique case-insensitive |
| `kind` | `sqlserver` · `postgresql` |
| `server`, `port` | SQL Server: `host[\instance][,port]`; PostgreSQL: host plus port 1–65535 |
| `default_database` | required |
| `allowed_databases` | JSON array; empty means any the login can open |
| `auth_mode` | `sql` · `engineWindows` (SQL Server only) |
| `login` | required for `sql` |
| `secret` | AES-GCM blob under the master key, AAD `shared_connections:{id}:password`; never returned (R13) |
| `options` | JSON: `encrypt`, `trustServerCertificate`, PostgreSQL `sslMode` |
| `row_version` | |

`connection_grants`: `connection_id`, `principal_type` (`role` | `user`), `principal_id`, `level`
(`read` | `readWrite` | `full`).

| Level | Statement classes |
| --- | --- |
| `read` | read |
| `readWrite` | read, data change, run procedures |
| `full` | all five |

A user's level is the most generous grant they hold, from their user grants and their roles' grants. The classes a
session may run are the user's permitted classes ∩ the level's classes.

### 1.7 personal_connections

Owned by `user_id`. The fields mirror the web's `SavedSqlConnection`: name, kind, server, port, database,
Windows-authentication flag, login, options. A `secret` is present only when the user chose to remember the
password (AAD `personal_connections:{id}:password`). Plus `row_version`.

Only the owner can see or use one (FR-031). Windows authentication works only from a browser on the server (R14).

### 1.8 folders · folder_grants

| Field | Rules |
| --- | --- |
| `id`, `parent_id` | null parent marks a root |
| `kind` | `private` (root per user, created on demand) · `shared` (roots created with `folders.share`) |
| `owner_user_id` | private: the user; shared: the creator, then the deleting administrator on account deletion |
| `name` | 1–100; unique among the folder's siblings that are not deleted |
| `deleted_utc` | soft delete; purged after 30 days |
| `row_version` | |

`folder_grants` (shared roots only): `folder_id`, `principal_type`, `principal_id`, `access` (`view` | `edit`).
Subfolders inherit from their root (FR-040). A user's or a role's rows are removed when the account or the role is
deleted (review R34, 2026-12-03).

**Access to a folder**:

| Who | Private folder | Shared folder |
| --- | --- | --- |
| Owner | full | full, plus grants |
| User or role with `edit` | — | add, change, move and delete queries; folders go to Recently deleted and come back, but are not removed for good |
| User or role with `view` | — | open, run, copy |
| User with `activity.review` | read only (FR-041) | full (administrator rule below) |
| Administrator (any administration permission; owner decision 2026-11-27) | — | full, plus grants |

**As built (US6, 2026-11-27).** The owner chose the spec's definition of administrator over the narrower original
contract: any of the six administration permissions grants management of every shared folder. `activity.review`
still grants only read-only access to another user's **private** library, with `ForUserId`. Shared-folder owners
keep their existing folders and grants when `folders.share` is removed; that permission controls new shared roots.
Moving a shared subfolder between roots changes the inherited access and owner of its whole subtree. Folders
cannot move between private and shared trees; individual queries can move where the caller can write both ends.
Restoring a recycled shared root whose name was reused chooses a unique suffix.

**As built (review of PR #262, 2026-12-03).**

- **Removing a shared folder for good (R14).** `purge` of a recycled shared folder, a root or a subfolder, is for the
  root's owner and administrators: it removes the queries below it, their versions and a root's grants at once, with
  no 30-day window (FR-039). A user with only an `edit` grant is refused with a reason and keeps delete and restore.
  A purge is audited as `folder.deleted` with `permanent: true`. Purging one recycled query in a shared folder is
  unchanged: any writer may do it.
- **Stale grants (R34).** Deleting an account or a role removes its `folder_grants` rows. A row left by a deletion
  made before this (an account that is deleted, a role that is gone) is not listed by `FolderGrants get`, and the
  next `set` removes it.
- **One private root (R37).** "My queries" is made by one conditional insert, so two first reads of a library at the
  same time make one root. No index was added: the schema statements run at every start and would fail on a store
  that already holds two. Such a store is repaired: the next tree read of that library, and a deletion of
  the account, fold a later root into the first (its folders and queries move over, a taken live name gets " (2)")
  and remove it (review of R37, 2026-12-03).

**As built after the UI test of 2026-12-29 (LQ-14, LQ-20).** Purging a folder also removes the queries that were deleted from it
earlier, which Recently deleted does not list while their folder is deleted; the `deleted` listing counts them for the question the
page asks. The text of a query in Recently deleted can be read by those the list shows it to: its owner or someone with write
access, not a viewer. No column was added.

### 1.9 queries · query_versions · queries_fts

| Field | Rules |
| --- | --- |
| `id`, `folder_id` | |
| `name` | 1–200 characters |
| `description` | at most 2,000 characters |
| `sql_text` | at most 10 MB in characters and in UTF-8 bytes (the editor's limit) |
| `kind` | `sqlserver` · `postgresql` |
| `connection_ref` | `shared:{id}` · `personal:{id}` · null |
| `database_name` | |
| `version` | int, starting at 1, incremented on every save that changes something |
| `created_utc`, `created_by` | |
| `modified_utc`, `modified_by` | when the current text was saved, and by whom; a rename or a move leaves them alone |
| `deleted_utc` | soft delete (FR-039) |

**query_versions** holds `query_id`, `version`, `name`, `sql_text`, `saved_utc` and `saved_by`. It keeps the last
100 per query (FR-036).

**queries_fts** is FTS5 over name, description and SQL text. Triggers keep it in step, as in the history database.

**The save protocol** (FR-038) carries a `base_version`:

- The text and every field sent are what the query already holds → `ok` with the current version, whatever `base_version`
  is; nothing is written (UI test of 2026-12-29, LQ-10). Line ends alone (CRLF, LF) are not a change of the text.
- `base_version == version` → save; `version + 1`; the prior text goes into `query_versions`.
- They differ and `force` is false → `conflict`, with the current version.
- They differ and `force` is true → save as the newest; the intervening version stays in `query_versions`.

### 1.10 preferences

| Field | Rules |
| --- | --- |
| `user_id`, `key` | `key = settings` (the settings envelope, R18) |
| `json` | at most 1 MB |
| `updated_utc` | moves with every save; the last writer wins per setting (a save carries a patch, ST-1) |

### 1.11 published content (in folders, not tables)

| Path | Contents |
| --- | --- |
| `users\{id}\styles\` | the user's own `.akmlstyle` files (a per-user `ProfileManager`) |
| `users\{id}\snippets\` | the user's own snippets (a per-user `SnippetRequestHandler`) |
| `shared\styles\`, `shared\snippets\` | team content; writable only through `TeamContent` with `team.publish` |

### 1.12 backup_status (one row)

| Field | Type | Rules |
| --- | --- | --- |
| `folder` | text | The backup folder: absolute, canonical, outside the web root and the Team store, test-written when set (storage-and-backup.md §3). Defaults to `team\backups\`. |
| `last_success_utc` | text? | The last backup that completed, of either kind. |
| `last_scheduled_utc` | text? | The last successful *scheduled* backup; the schedule's 20-hour rule reads it. |
| `last_failure_utc` | text? | Set by a failed backup, and cleared by the next success. |
| `last_error` | text? | The failure as shown to administrators (FR-006d), never a secret. |
| `next_due_utc` | text? | The next scheduled attempt, for the Backups page. |
| `row_version` | int | |

Whether a passphrase is set is not stored here; it is read from `keys\backup.key` (§4).

**As built (Backups, 2026-11-30).** `next_due_utc` is calculated from the server's local time and
`last_scheduled_utc` when status is read; the existing column is not used as a second scheduling authority.
The exact default `team\backups` is allowed inside the store; custom folders follow the exclusion rule above.
A successful restore resets this operational row to the destination default and clears copied backup timestamps.

## 2. audit.db — audit_events

| Field | Notes |
| --- | --- |
| `id` | integer, autoincrement |
| `at_utc` | |
| `event` | catalogue in [contracts/ipc-team.md](./contracts/ipc-team.md) §6 |
| `user_id`, `username` | snapshot of the username at the time; null for unauthenticated events except failed sign-ins (username tried) |
| `source_address` | |
| `outcome` | `succeeded` · `failed` · `refused` · `started` · `cancelled` · `timed_out` · `unknown` |
| `target` | the user, role, connection, folder, query or backup acted on |
| `details` | JSON: before/after values, refusal list, reason, and the names of what the ids point at (ipc-team.md §6, AD-5); **never** a secret (R16 sanitizer) |
| `connection_name`, `server`, `database_name` | statement events |
| `statement_text`, `shortened` | at most 64 KB (FR-047) |
| `rows_affected`, `duration_ms` | statement events |

**Rules**:

- The product exposes insert, search and retention purge only.
- A `statement.run` row is inserted with `started`, and its outcome, rows and duration are completed exactly once
  (R16). A `grid.applied` row is written the same way (review of PR #262, GA1).
- Indexes: `(at_utc)`, `(user_id, at_utc)`, `(event, at_utc)`.

**As built (US7, 2026-11-27).** `AuditLog` creates this database at web Team activation and opens it on subsequent
web-engine starts, even with Team mode off. Unknown sign-in names are omitted by the owner's explicit instruction
(the failure reason remains). Searches expose old-process `started` rows as `unknown`; completion updates only an
existing `statement.run/started` or `grid.applied/started` once. Daily/startup retention reads the current policy and protects current in-flight
runs. The SQL cap counts UTF-8 bytes; `shortened` is set only when statement text is truncated. The product exposes
no arbitrary edit/delete RPC. Export snapshot boundaries use the existing integer id; no schema column was added. The entries of
sessions that one action ends are written in one commit, all of them or none (UI test 2026-12-29, LE-1).

## 3. history.db (Team mode) — HistoryDatabase schema v5

`history.user_id TEXT NULL` and `query_sessions.user_id TEXT NULL` are added, with
`IX_history_user_executed (user_id, executed_at)`.

- **Classic databases** migrate to v5 too, with the column left null; behaviour is unchanged.
- **In Team mode:**
  - every write sets `user_id`;
  - every read filters on it (or on `ForUserId` for `activity.review`);
  - every mutation checks it (R16).
  - query sessions are unique per user: `IX_qs_user_session_key (user_id, session_key)` and
    `IX_qs_user_date_ordinal (user_id, local_date, ordinal)` replace the classic single-column indexes in this database
    only, so two users' tabs never share a session and each user's day is numbered from 1. Legacy regrouping does not
    run here.
  - retention uses the engine's history settings: `history.retentionDays` removes every user's unstarred rows past
    that age, and `history.maxEntries` counts **each user's** rows, never the team's total, so one user's volume does
    not remove another user's history (review R35, 2026-12-03). Starred rows are kept, as in a classic database.
- **The first activation** copies classic web history in, with `user_id = 'owner'`: sessions, runs and versions, with
  their ids moved past any already there; a `copied_classic_history` marker keeps a re-run from adding anything.
- **Who uses which database**: a browser request once Team mode has been on uses this one (the signed-in user; the owner
  while Team mode is off); the named pipe (SSMS) and a browser before the first activation use the classic one.

## 4. Key files

| File | Content | Protection |
| --- | --- | --- |
| `keys\master.key` | 32 random bytes | DPAPI `LocalMachine` + fixed entropy; folder ACL Administrators and SYSTEM only (R13) |
| `keys\backup.key` | PBKDF2-derived 32-byte key + its salt and iterations | DPAPI `LocalMachine`; replaced when the passphrase changes |

## 5. Engine in-memory state

| Object | Holds | Lifetime |
| --- | --- | --- |
| Connection holder (`BridgeConnection`) | adds `TeamPrincipal { UserId, SessionId }`, `IsAuthenticated`, `IsOnServer`, a notifier delegate | one WebSocket |
| `TeamSessions` | valid sessions by token hash and id; activity; the sweeper | process, flushed every 60 s |
| `TeamPermissions` | per-user effective permission set, version | rebuilt on change |
| `SessionState.OwnerUserId` · `.SharedConnectionId` · `.GrantLevel` | the engine session's owner and grant (R10, R13) | engine session |
| Per-user `ProfileManager` / `SnippetRequestHandler` | LRU of 50 | process |
| Sign-in throttle | per-address sliding windows (R7) | process |

## 6. Browser storage (IndexedDB, version 6)

| Database | Stores | Notes |
| --- | --- | --- |
| `AkmlSqlWeb` (global) | `connections`, `pairingTokens`, `keyMaterial`, **`teamAuth`** (new) | before sign-in |
| `AkmlSqlWeb` (single-user) | every other store, as today | Team mode never seen on this engine |
| `AkmlSqlWeb.u.{h}` (per Team user) | every other store: tabs, layout, settings, schema cache, AI keys, chat, snippets cache, profiles cache | R19; deleted by "remove data" |

`{h}` is made of the engine record's id and the user id. **As built after the UI test of 2026-12-29 (SI-3):** removing an
engine in Settings › Connections leaves its id behind in `connections` under `_removed:{host}:{port}` (a plain string,
like `_active`; an older page skips it). The record made when the same address is added, paired or found by the page again
gets that id back unless another record has it; the names of this computer (`localhost`, `127.0.0.1`, `::1`) count as one.
So the account's database is found again. The removal clears `wrappedToken`: the next page asks for a sign-in. Adding an
address that is listed already updates its one record.

**teamAuth records**:

| Key | Fields |
| --- | --- |
| `engine:{engineId}` | `teamMode` (bool), `wrappedToken`, `userId`, `username`, `userDb`, `lastSeenUtc`, `firstSignInNotice`, `teamModeTurnedOn` (Team mode went on while this browser used the engine without it, and nobody signed in here since), `endedReason` (the engine's sentence about why the last session here ended; absent after a sign-out or a sign-in). A missing field reads as false or null, and an older page ignores the new ones |
| `legacyImport` | `decision` (`importing` / `imported` / `declined`), `userId`, `userDb`, `atUtc`. Before copying, a tab claims this browser-wide record atomically. Only the same account and engine workspace can resume an interrupted copy, or end it with `declined`. Earlier terminal records remain valid. |
