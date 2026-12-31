# Contract: Team-mode IPC (web bridge)

**Feature**: [../spec.md](../spec.md) · **Research**: R5, R8–R10, R13–R18, R21, R23 · Append-only: no existing key or
message type changes meaning.

Every message below is MessagePack inside the existing `RpcMessage` envelope, on the WebSocket bridge only. The
named pipe (SSMS) never sends them; the engine does not register them on a pipe-only engine. `Action`-style requests
follow the existing `HistoryAction` pattern: one request type, a string `Action`, the fields that action uses.

## 1. Capabilities

| Capability | Advertised by | Meaning |
| --- | --- | --- |
| `library.v1` | every engine with a bridge | `Library` (261) and `LibraryAction` (263) work; with Team mode off, the library belongs to the owner |
| `team.v1` | web-mode engines only (`--web`) | Team mode can be turned on; every other message in this contract is served |

## 2. Handshake and the pre-authentication gate

### 2.1 Changed DTOs (append-only)

| DTO | Key | Field | Notes |
| --- | --- | --- | --- |
| `HandshakeRequest` | 7 | `string? SessionToken` | The raw Team session token (R5); null when the browser has none. |
| `HandshakeResponse` | 10 | `string? TeamMode` | `never` · `on` · `off`; null from engines without `team.v1`. |
| | 11 | `AccountDto? Account` | Set on an accepted Team handshake. |
| | 12 | `bool CanManageTeamHere` | The caller's peer address is one of this computer's (R23). |
| | 13 | `string? InstanceId` | As built after the UI test of 2026-12-29 (CN-10): this run of the engine, on an accepted handshake. A page that meets another value on a reconnect marks its connected tabs as lost and connects them again. One message that stays says so for all tabs, before any of them is connected (a tab whose password was typed waits for it), and names the tabs known to have had an open transaction. |
| `HandshakeStatus` | — | `SignInRequired = "sign_in_required"` | Team mode is on and the token is missing, expired or ended; `ErrorMessage` says which, in words for the sign-in page. |

### 2.2 Transport gate

| Team state | Connection | May send |
| --- | --- | --- |
| `never` / `off` | as today (localhost: open at once; LAN: PIN or bearer handshake first) | every classic request, as today. Of the requests in this file only 231, 243, 245, 261 and 263 are served; the others are refused with "Team mode is off." by the access guard ([authorization.md](./authorization.md), introduction) |
| `on` | before an `Ok` handshake or sign-in | `HandshakeRequest` (200), `SignInRequest` (231) only. Anything else gets the existing "Authentication required" error envelope and is never routed. |
| `on` | after `Ok` | routed; the access guard decides ([authorization.md](./authorization.md)) |

- Both 200 and 231 are answered inline on the read loop, so the gate is settled before the next frame.
- The gate opens on `BridgeConnection.IsAuthenticated`. The handshake handler sets it on `Ok`, and the sign-in
  handler sets it on `ok`.
- In Team mode the loopback shortcut is ignored: every browser, including one on the server, signs in.

### 2.3 Close codes sent by the engine

| Code | Reason text | When |
| --- | --- | --- |
| 1008 | `team mode turned on` | Team mode went on; every connection except the enabler's closes |
| 1008 | `team mode turned off` | Team mode went off |
| 1008 | `session ended: {end_reason}` | sign-out elsewhere, administrator action, expiry, disable, delete, password change, restore (data-model §1.5) |
| 1008 | `pairing revoked` | unchanged (spec 047) |

The browser reads the reason and shows it on the sign-in page.

As built after the UI test of 2026-12-29 (AD-22): `signed_out` is worded "you signed out in another tab or browser", because
the page where Sign out was pressed shows no reason. `restored` also says that anything saved after that backup is gone,
including a new password. A session the engine does not know has the reason `unknown`: "Your session has ended. Sign in again."

### 2.4 Page manifest (`akml-engine.json`)

- **What it is.** For IIS and "Don't host" installs, setup writes `{app}\Web\akml-engine.json` (spec 047):
  `{"manifestVersion":1,"bridgePort":…,"scheme":"ws|wss"}`.
- **New field.** This feature adds `"teamMode": true|false`. `manifestVersion` stays 1 because the field is
  additive; a page without it treats it as `false`.
- **Who writes it.** A web-mode engine rewrites the field at start-up and on every Team transition, atomically
  (temp file + rename), keeping every other field. It does so only when the file exists at
  `<engine folder>\..\Web\akml-engine.json`; the path is never taken from a request.
- **Setup and repair** (`web-engine-manifest.ps1`) keep an existing `teamMode` value when they rewrite the file. The
  engine rewrites it at its next start in any case.
- **Who reads it.** The page reads the manifest without cache (`fetch(…, { cache: 'no-store' })`) and passes
  `teamMode` to the sign-in gate (web-ui.md §1).
- **What it never holds**, as in spec 047: a host, PIN, token, user or path.

## 3. Shared DTOs

**AccountDto**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `string UserId` | |
| 1 | `string Username` | |
| 2 | `string DisplayName` | |
| 3 | `string[] RoleIds` | |
| 4 | `string[] Permissions` | permission ids (data-model §1.4) |
| 5 | `bool MustChangePassword` | |
| 6 | `bool IsOwner` | |
| 7 | `string SignInSessionId` | the current sign-in session (named apart from the engine-session `SessionId` that `ISessionScoped` checks) |
| 8 | `bool IsFirstSignIn` | shows the FR-044 notice once |
| 9 | `int PasswordMinLength` | for the change-password form |

**SessionDto**:

| Key | Field |
| --- | --- |
| 0 | `Id` |
| 1 | `BrowserLabel` |
| 2 | `SourceAddress` |
| 3 | `SignedInUtc` |
| 4 | `LastActiveUtc` |
| 5 | `ExpiresUtc` (the earlier of idle and absolute) |
| 6 | `bool IsCurrent` |

**Results.** Every response carries `bool Ok` at key 0. Failures carry a `string? Message` written for the person,
and where relevant a `string[] Problems` (policy failures, validation) and a `bool Conflict` (the row version
changed, so the current record is returned). The exact keys are listed per message.

## 4. New message types

Requests are odd; each response is the request number plus one.

### 4.1 Accounts and sessions (all `team.v1`)

| # | Request → Response | Request keys | Response keys | Who |
| --- | --- | --- | --- | --- |
| 231/232 | `SignIn` | 0 `Username`, 1 `Password`, 2 `BrowserLabel` | 0 `Status` (`ok`·`failed`·`throttled`), 1 `SessionToken`, 2 `AccountDto Account`, 3 `Message` | pre-auth |
| 233/234 | `SignOut` | 0 `bool Everywhere` | 0 `Ok`, 1 `int SessionsEnded` | signed in |
| 235/236 | `AccountGet` | (empty) | 0 `Ok`, 1 `AccountDto Account`, 2 `TeamMode` | signed in, including while a password change is due |
| 237/238 | `PasswordChange` | 0 `CurrentPassword`, 1 `NewPassword` | 0 `Ok`, 1 `Problems`, 2 `Message`, 3 `bool CurrentPasswordRefused` | signed in, including while a password change is due |
| 239/240 | `SessionList` | 0 `string? UserId` (another user: `users.manage`) | 0 `Ok`, 1 `SessionDto[] Sessions`, 2 `Message` | signed in |
| 241/242 | `SessionEnd` | 0 `string[] SessionIds`, 1 `string? UserId` (all of a user's sessions: `users.manage`) | 0 `Ok`, 1 `int Ended`, 2 `Message` | own sessions; others with `users.manage` |

**Sign-in rules.**

- Generic `failed` text for every failure: "The username or password is not correct, or the account cannot sign in
  now." `throttled` is for the per-address window (R7).
- **Password change.** Ending the user's *other* sessions keeps the current one; an administrator's reset ends all
  of them. The new password must differ from the current one and meet the policy.

**As built after the UI test of 2026-12-29.** A `PasswordChange` without a current password answers "Enter your current
password." and is not a failed attempt: it counts toward neither the lockout nor the limit per address, and writes no audit
event (SI-5). `CurrentPasswordRefused` (key 3) is true when the refusal is about the current password (missing, wrong, too
many wrong ones); otherwise `Problems` are about the new one. An engine from before the key leaves it false. An
administrator's or the support tool's reset ends the sessions with the reason `password_reset`: "Your session has ended
because an administrator reset your password. Ask them for the temporary password and sign in with it." (SI-13).

### 4.2 Team mode

| # | Request → Response | Request keys | Response keys | Who |
| --- | --- | --- | --- | --- |
| 243/244 | `TeamStatus` | (empty) | 0 `Ok`, 1 `State`, 2 `bool CanManageHere`, 3 `bool Supported`, 4 `string? OwnerUsername` | any authenticated connection; feeds Settings › Team mode while off |
| 245/246 | `TeamEnable` | 0 `OwnerUsername`, 1 `OwnerDisplayName`, 2 `OwnerPassword`, 3 `BackupPassphrase`, 4 `BrowserLabel` (UI test 2026-12-29, SI-6; absent: the owner's session is called "Turned Team mode on") | 0 `Ok`, 1 `Problems`, 2 `SessionToken`, 3 `AccountDto Account`, 4 `Message`, 5 `string[]? ProblemFields` (UI test 2026-12-29, SI-9: the box of each entry of `Problems`: `username`, `display_name`, `password`, `passphrase`, or empty; null from an older engine) | on the server only; state `never` needs keys 0–3 and answers with every problem at once, state `off` needs key 2 (owner password) |
| 247/248 | `TeamDisable` | 0 `string Confirm` (must be `TURN OFF`) | 0 `Ok`, 1 `Message` | `team.manage` and on the server |

### 4.3 Administration (all `team.v1`; permission in the last column)

| # | Request → Response | Actions | Permission |
| --- | --- | --- | --- |
| 249/250 | `UserAdmin` | `list` · `get` · `create` · `update` · `disable` · `enable` · `unlock` · `resetPassword` · `requirePasswordChange` · `signOutEverywhere` · `delete` | `users.manage` |
| 251/252 | `RoleAdmin` | `list` · `create` · `update` · `copy` · `delete` | `roles.manage` (`list`: also `users.manage`, `connections.manage`, `folders.share`) |
| 253/254 | `SharedConnectionAdmin` | `list` · `get` · `create` · `update` · `test` · `delete` · `getGrants` · `setGrants` | `connections.manage` |
| 255/256 | `TeamPolicy` | `get` · `set` | `team.manage` (`get`: any administrator permission) |
| 257/258 | `Backup` | `status` · `setPassphrase` · `setFolder` · `backupNow` · `list` · `download` | `team.manage` |
| 259/260 | `AuditSearch` | (filters) | `activity.review` |
| 275/276 | `Directory` | — (request fields under **Directory** below) | `folders.share` or any administrator permission; `IncludeDeleted` needs `activity.review` |

**As built (Backups, 2026-11-30).** Backup (257) is registered for web engines and requires `team.manage` in the
guard and handler. Existing DTO keys are unchanged. Download returns at most 4 MiB in `Chunk` and the file's
`TotalLength`; callers advance by the bytes received and reject a changed length or empty premature chunk.
Names must come from the available-backup list and cannot contain a path. `backup.made` and `backup.failed` are
written once per backup attempt. `backup.downloaded` records the first chunk a user is served from an archive,
whatever its offset, because the caller chooses the offset (review R26, 2026-12-03); a chunk that starts where that
user's previous chunk of the same archive ended is a continuation and writes no extra event. A new offset-zero
request is a new download attempt, including a restarted download, and so is a chunk from any other offset. A
request that is served no bytes (the offset is the file's length) records nothing.
Only the CLI produces `backup.restored` and `support.restore`, after verifying and replacing the store.
Details include the archive `name`, `sizeBytes` and safe `error` text when known. A retention failure reports its
completed archive and one failed outcome; `backup.made` is emitted after retention finishes.

**As built after the UI test of 2026-12-29 (AD-18).** A successful `setPassphrase` writes `backup.passphrase_changed`,
with `hadPassphrase` and never the passphrase. A `setFolder` that changes the folder writes `backup.folder_changed`
with the folder before and after. A refused request writes neither.

**UserAdmin request keys**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Action` | |
| 1 | `UserId` | |
| 2 | `UserEditDto User` | 0 `Username`, 1 `DisplayName`, 2 `Email`, 3 `RoleIds`, 4 `RowVersion` |
| 3 | `TemporaryPassword` | |
| 4 | `TransferQueriesToUserId` | `delete`: another account that is not deleted. Any other id refuses the deletion before anything changes (review R36) |
| 5 | `bool DeletePrivateQueries` | `delete`: wins over key 4 |

**UserAdmin response keys**:

| Key | Field |
| --- | --- |
| 0 | `Ok` |
| 1 | `UserDto[] Users` |
| 2 | `Problems` |
| 3 | `Message` |
| 4 | `bool Conflict` |

An action on an account that was deleted meanwhile answers "The account is deleted." and records nothing, sign out
everywhere included (UI test of 2026-12-29, AD-12). Only `delete` itself succeeds again.

**UserDto**:

| Key | Field |
| --- | --- |
| 0 | `Id` |
| 1 | `Username` |
| 2 | `DisplayName` |
| 3 | `Email` |
| 4 | `RoleIds` |
| 5 | `Status` |
| 6 | `MustChangePassword` |
| 7 | `CreatedUtc` |
| 8 | `LastSignInUtc` |
| 9 | `IsOwner` |
| 10 | `RowVersion` |
| 11 | `LockedUntilUtc` |
| 12 | `int ActiveSessions` |

**RoleAdmin**:

- Request keys: 0 `Action`, 1 `RoleId`, 2 `RoleDto Role`, 3 `CopyFromRoleId`.
- **RoleDto**: 0 `Id`, 1 `Name`, 2 `Permissions`, 3 `IsBuiltIn`, 4 `RowVersion`, 5 `int MemberCount`.
- Response keys: 0 `Ok`, 1 `RoleDto[] Roles`, 2 `Problems`, 3 `Message`, 4 `Conflict`.

**SharedConnectionAdmin request keys**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Action` | |
| 1 | `ConnectionId` | |
| 2 | `SharedConnectionDto Connection` | below |
| 3 | `string? NewPassword` | write-only; an update with a blank password keeps the stored one only for the same kind, server, port, login and encryption settings (`Encrypt`, `TrustServerCertificate`, PostgreSQL SSL mode and root certificate — code review of PR #262: a weakened TLS check sent the stored password to an unverified server). `test`: the stored one is used only while the form names all of these as stored; otherwise the reply is "Type the password again to test a changed server, port, login or encryption setting." and nothing is opened (as built, review R31). A form without an id is a new connection: it needs a typed password |
| 4 | `ConnectionGrantDto[] Grants` | below |
| 5 | `string? GrantsVersion` | `setGrants`: the version of the list the change was made from; empty = not checked |

**SharedConnectionDto**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Id` | |
| 1 | `Name` | |
| 2 | `Kind` | |
| 3 | `Server` | |
| 4 | `int? Port` | |
| 5 | `DefaultDatabase` | |
| 6 | `string[] AllowedDatabases` | |
| 7 | `AuthMode` | `sql` · `engineWindows` |
| 8 | `Login` | |
| 9 | `bool HasPassword` | response only |
| 10 | `Options` | JSON |
| 11 | `RowVersion` | |
| 12 | `bool OnEngineComputer` | response only; SQL Server: the stored server is the engine's own computer, by any of its names |

**ConnectionGrantDto**: 0 `PrincipalType`, 1 `PrincipalId`, 2 `Level` (`read` · `readWrite` · `full`).

**SharedConnectionAdmin response keys**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Ok` | |
| 1 | `SharedConnectionDto[] Connections` | |
| 2 | `ConnectionGrantDto[] Grants` | |
| 3 | `Problems` | |
| 4 | `ConnectionTestDto Test` | 0 `Ok`, 1 `Message`, 2 `bool? LoginCanWrite` (R12; null = unknown or not checked), 3 `string? LoginWriteScope` (`database` \| `objects`, only when 2 is true; live QA 2026-12-02, QA-05) |
| 5 | `Conflict` | |
| 6 | `Message` | |
| 7 | `string? GrantsVersion` | with `Grants` (`get`, `getGrants`, `setGrants`); null from an older engine |

**As built after the UI test of 2026-12-29 (AD-8): `GrantsVersion`.** `setGrants` replaces the whole list, so of two
administrators the second one silently put back what the first had removed. The version is a fingerprint of the stored grants,
not the connection's `RowVersion`: saving grants does not make an open connection editor stale. It is compared in the
transaction that writes. When the stored list has changed since, the reply has `Ok` false and `Conflict` true, nothing is
stored, no tab is disconnected and the audit log keeps the refused change. A list equal to the stored one is accepted whatever
the version, so a save whose answer was lost can be sent again.

**As built after the UI test of 2026-12-29 (AD-10, AD-17).**

- `test` with the stored password reads the stored definition first. When it is gone the answer is the same as for an `update`
  of a deleted connection. When its `RowVersion` is not the one of the form, the answer has `Conflict` true and no `Test`,
  and nothing is opened: only then is it known whether the person or somebody else changed the server. A test with a typed
  password, or with the engine's Windows account, uses what the form says and is not compared.
- `OnEngineComputer` is for the notice about disconnected people: on its own computer the engine always trusts the server's
  certificate, so that setting changes nothing there. Only the engine knows its computer's names. An older engine does not
  send it: the page then announces a disconnect that may not happen. It decides nothing else.

**TeamPolicy**:

- Request keys: 0 `Action`, 1 `TeamPolicyDto Policy`.
- **TeamPolicyDto**: 0 `PasswordMinLength`, 1 `LockoutThreshold`, 2 `LockoutMinutes`, 3 `IdleMinutes`,
  4 `MaxSessionHours`, 5 `AuditRetentionDays`, 6 `RowVersion`. Ranges are in data-model §1.2.
- Response keys: 0 `Ok`, 1 `Policy`, 2 `Problems`, 3 `Conflict`.

**Backup request keys**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Action` | |
| 1 | `Passphrase` | `setPassphrase`; at least 12 characters, never stored |
| 2 | `Folder` | `setFolder`; absolute, canonical, test-written |
| 3 | `BackupName` | `download` |
| 4 | `long Offset` | `download` |
| 5 | `int Length` | `download`; at most 4 MB |

**Backup response keys**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Ok` | |
| 1 | `BackupStatusDto Status` | 0 `Folder`, 1 `HasPassphrase`, 2 `LastSuccessUtc`, 3 `LastFailureUtc`, 4 `LastError`, 5 `NextDueUtc` |
| 2 | `BackupFileDto[] Backups` | Includes the new folder's archives on a successful `setFolder`. 0 `Name`, 1 `CreatedUtc`, 2 `long SizeBytes`, 3 `Kind`, 4 `AkmlVersion` |
| 3 | `byte[] Chunk` | |
| 4 | `long TotalLength` | |
| 5 | `Message` | |

**AuditSearch request keys**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `UserId` | |
| 1 | `string[] Events` | |
| 2 | `ConnectionName` | contains |
| 3 | `FromUtc` | |
| 4 | `ToUtc` | |
| 5 | `Text` | statement text contains |
| 6 | `Offset` | |
| 7 | `Limit` | at most 1,000 |
| 8 | `bool ForExport` | audited as `audit.exported` on the first page |
| 9 | `long? SnapshotId` | null for the first page |
| 10 | `bool FailedOnly` | outcomes `failed` and `refused` (UI test 2026-12-29, AD-21) |

**AuditSearch response keys**: 0 `AuditEntryDto[] Entries`, 1 `int Total`, 2 `long SnapshotId`, 3 `string? Message`,
4 `bool FailedOnly` (the filter as the engine applied it).

**As built (US7, 2026-11-27).** The first page returns the current maximum event id as `SnapshotId`. Later pages
pass that boundary, keeping concurrent writes out of the export; order is time descending, then id descending.
The client advances by the number actually returned: the engine caps a page at 1,000 entries and a conservative
12 MB text budget to stay within the bridge frame limit. A first export page (`ForExport`, offset 0, no snapshot)
is searched before `audit.exported` is inserted, so it cannot include itself. An error returns `Message` and no download.
The snapshot excludes later inserts; normal retention still applies.

**As built after the UI test of 2026-12-29.** `ConnectionName` finds a part of the name, without case, as `Text` does for
the statement; `%` and `_` are ordinary characters (AD-20). An engine from before `FailedOnly` answers `false` for it; the page
then shows a message instead of a list of every outcome.
`FromUtc` and `ToUtc` stay exact and inclusive; the page sends the last moment of the minute chosen in To (AD-44).

**AuditEntryDto**:

| Key | Field |
| --- | --- |
| 0 | `Id` |
| 1 | `AtUtc` |
| 2 | `Event` |
| 3 | `UserId` |
| 4 | `Username` |
| 5 | `SourceAddress` |
| 6 | `Outcome` |
| 7 | `Target` |
| 8 | `Details` (JSON) |
| 9 | `ConnectionName` |
| 10 | `Server` |
| 11 | `Database` |
| 12 | `StatementText` |
| 13 | `bool Shortened` |
| 14 | `long? RowsAffected` |
| 15 | `long? DurationMs` |

**Directory**:

- **Request**: 0 `bool IncludeDeleted`. Tombstoned accounts are listed only with `activity.review`, so their
  history can still be reviewed until retention removes it.
- **Response**: 0 `DirectoryUserDto[] Users` (0 `Id`, 1 `Username`, 2 `DisplayName`, 3 `bool IsDeleted`), and
  1 `RoleDto[] Roles` (id and name only).
- **Labels.** A deleted account is shown as "{username} (deleted account)" everywhere a user is named (data-model
  §1.3).

### 4.4 Library (`library.v1`)

**`Library` (261/262), reads.**

- Actions: `tree` · `search` · `get` · `versions` · `getVersion` · `deleted` · `getDeleted`.
- Request keys: 0 `Action`, 1 `ForUserId` (`activity.review` only; read-only), 2 `FolderId`, 3 `QueryId`, 4 `Text`,
  5 `int Version`, 6 `Offset`, 7 `Limit`.

**Library response keys**:

| Key | Field |
| --- | --- |
| 0 | `Ok` |
| 1 | `FolderDto[] Folders` |
| 2 | `QueryHeaderDto[] Queries` |
| 3 | `QueryDto Query` |
| 4 | `VersionDto[] Versions` |
| 5 | `Message` |
| 6 | `int Total` |

**FolderDto**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Id` | |
| 1 | `ParentId` | |
| 2 | `Name` | |
| 3 | `Kind` | |
| 4 | `OwnerUserId` | |
| 5 | `Access` | `owner` · `edit` · `view` · `review` |
| 6 | `DeletedUtc` | |
| 7 | `int? QueryCount` | `deleted` only: the queries that go with the folder when it is purged, whenever they were deleted |
| 8 | `int? SubfolderCount` | `deleted` only |
| 9 | `int? DeletedEarlierCount` | `deleted` only: how many of key 7 were deleted before the folder |

**QueryHeaderDto**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Id` | |
| 1 | `FolderId` | |
| 2 | `Name` | |
| 3 | `Description` | |
| 4 | `ConnectionRef` | |
| 5 | `Database` | |
| 6 | `Kind` | |
| 7 | `ModifiedUtc` | |
| 8 | `ModifiedBy` | display name |
| 9 | `Version` | |
| 10 | `Excerpt` | search hit |
| 11 | `bool ConnectionUsable` | |
| 13 | `DeletedUtc` | null for a live query; 12 is `SqlText` in QueryDto |

**QueryDto** is the header keys 0–11 and 13 plus 12 `SqlText`.

**VersionDto**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Version` | |
| 1 | `SavedUtc` | |
| 2 | `SavedBy` | |
| 3 | `Name` | |
| 4 | `int Length` | |
| 5 | `SqlText` | `getVersion` only |

**`LibraryAction` (263/264), writes.**

- Actions: `createFolder` · `renameFolder` · `moveFolder` · `deleteFolder` · `save` · `saveAs` · `rename` · `move` ·
  `duplicate` · `delete` · `restore` · `purge` · `import` · `restoreVersion`.

**LibraryAction request keys**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Action` | |
| 1 | `FolderId` | |
| 2 | `QueryId` | |
| 3 | `Name` | |
| 4 | `Description` | |
| 5 | `SqlText` | |
| 6 | `ConnectionRef` | |
| 7 | `Database` | |
| 8 | `Kind` | |
| 9 | `int BaseVersion` | |
| 10 | `bool Force` | |
| 11 | `TargetFolderId` | |
| 12 | `ImportFileDto[] Files` | 0 `Name`, 1 `Content`; at most 12 MB per request |
| 13 | `bool Shared` | `createFolder` at the root |
| 14 | `int Version` | `restoreVersion` |

**LibraryAction response keys**:

| Key | Field | Notes |
| --- | --- | --- |
| 0 | `Ok` | |
| 1 | `Status` | `ok` · `conflict` · `refused` · `notFound` |
| 2 | `QueryHeaderDto Query` | |
| 3 | `FolderDto Folder` | |
| 4 | `int CurrentVersion` | on conflict |
| 5 | `Message` | |
| 6 | `int Imported` | |
| 7 | `string[] Skipped` | import |

**`FolderGrants` (265/266).**

- Actions: `get` · `set`, for shared roots only.
- Request keys: 0 `Action`, 1 `FolderId`, 2 `FolderGrantDto[] Grants` (0 `PrincipalType`, 1 `PrincipalId`,
  2 `Access`), 3 `string? GrantsVersion`.
- Response keys: 0 `Ok`, 1 `Grants`, 2 `Message`, 3 `string? GrantsVersion`, 4 `bool Conflict`.
- Who: the folder's owner, or an administrator.

**As built (US6, 2026-11-27).** Administrator means any administration permission (the owner's explicit choice).
`FolderGrants` is registered only on web-mode engines; a Team-off call is refused. `set` validates the entire
replacement (existing users/roles, unique principals, only `view`/`edit`) before changing anything. It audits one
`folder.grants_changed` with before/after grants; shared-folder creation and deletion write `folder.created` and
`folder.deleted` after the transaction commits. Account deletion transfers all shared folders, including recycled
ones, to the deleting administrator.

**As built (review of PR #262, 2026-12-03).** `purge` of a recycled shared folder (a root or a subfolder) needs the
root's owner or an administrator; an `edit` grant gets `refused` with a reason (R14). It writes `folder.deleted` with
`permanent: true` and the folder as `before`. Deleting an account or a role removes its folder grants. `get` leaves
out a grant whose account is deleted or whose role is gone (a row from an earlier deletion); `set` still validates
everything it is sent, replaces all stored rows, and its audit `before` lists the rows it removed (R34).

**As built after the UI test of 2026-12-29 (AD-8).** `GrantsVersion` works as for a shared connection: a `set` made from a list
that has changed since is refused with `Conflict`. It covers the list `get` returns, without the grants left out above. A refused folder change is not in the audit log, like
the other refusals of `FolderGrants`.

`duplicate` accepts the existing `TargetFolderId`: the source must be readable and the destination writable. Without
a target, a viewer's copy goes to My queries; a writer's duplicate stays in its folder. Folder DTO access uses
`owner` for an administrator's full shared access, so existing writable-folder pickers include it. No wire keys changed.

**As built after the UI test of 2026-12-29.** New: `getDeleted`, FolderDto keys 7 to 9 and `DeletedUtc` (13) of a query; an older
engine answers `getDeleted` with a failure and sends the keys as null. `getDeleted` returns the text of a query that the caller's own
`deleted` list shows (deleted itself, within 30 days, in a folder that is not deleted, with write access to it or as its owner), and
otherwise says that it is no longer in Recently deleted. With `ForUserId` it is a review: it needs `activity.review` and is audited as
`review.query` with `deleted: true` (LQ-20). A `save` that changes nothing answers `ok` with the
current version and writes none, also from an older `BaseVersion` (LQ-10); line ends alone (CRLF, LF) are not a change. `rename` keeps `ModifiedUtc` and `ModifiedBy`,
which name the author of the text (LQ-16); renames, moves and deletions of saved queries are not among the audited events
(FR-046), so nothing records who renamed a shared query. `Excerpt` is a few words around the first place that shows the most of the
words searched for, from the text, else the description, else the name; it is made in time that grows with the size of
the text, not with FTS5's `snippet()` (LQ-2). `search` puts the queries of exactly the name searched for first, in any letter case of any alphabet (LQ-6), then
FTS5's order. `notFound` has one sentence for an item that was deleted and one the caller
may not see (LQ-12); a version that is not kept any more has its own. Only `get` and `save` of a query say more, and only to
someone Recently deleted would show it to (write access, 30 days): that it was deleted, and which folder to restore when it
went with one. A `duplicate` shortens a long name so that " (copy)" fits in the 200 characters.

The access rules are in data-model §1.8 and authorization.md §4. A request the user may not make answers
`Status = refused` with nothing changed, or for a private item of another user `notFound`, so it reveals nothing.

### 4.5 Connections for users (`team.v1`)

**`ConnectionsList` (267/268).**

- Request: empty.
- Response keys: 0 `SharedConnectionSummaryDto[] Shared`, 1 `PersonalConnectionDto[] Personal`,
  2 `bool CanAddPersonal`.

**SharedConnectionSummaryDto**:

| Key | Field |
| --- | --- |
| 0 | `Id` |
| 1 | `Name` |
| 2 | `Kind` |
| 3 | `Server` |
| 4 | `DefaultDatabase` |
| 5 | `AllowedDatabases` |
| 6 | `Level` |
| 7 | `bool UsesEngineWindowsAccount` |

**PersonalConnectionDto**:

| Key | Field |
| --- | --- |
| 0 | `Id` |
| 1 | `Name` |
| 2 | `Kind` |
| 3 | `Server` |
| 4 | `Port` |
| 5 | `Database` |
| 6 | `bool WindowsAuth` |
| 7 | `Login` |
| 8 | `bool HasRememberedPassword` |
| 9 | `Options` |
| 10 | `RowVersion` |

**`PersonalConnection` (269/270).**

- Actions: `add` · `update` · `remove` · `forgetPassword` · `import`. Legacy import supplies a stable 32-digit hexadecimal GUID in `Connection.Id`. Repeating it returns the caller's existing row. Passwords are ignored on import.
- Request keys: 0 `Action`, 1 `PersonalConnectionDto Connection`, 2 `string? Password` (write-only),
  3 `bool Remember`.
- Response keys: 0 `Ok`, 1 `Connection`, 2 `Problems`.
- Who: `connections.personal` (`remove`/`forgetPassword` own rows always).

**Changed DTOs (append-only)**:

| DTO | Key | Field | Engine behaviour in Team mode |
| --- | --- | --- | --- |
| `ConnectionInfo` | 8 | `string? SharedConnectionId` | The engine checks the grant and the allowed databases, then builds the connection string itself. The browser's `ConnectionString` is ignored. A refused connect is logged and leaves the session disconnected (the notification has no reply). The browser always tests first. |
| | 9 | `string? PersonalConnectionId` | The engine supplies the user's remembered password from the Team vault. |
| | 10 | `long? PersonalRowVersion` | The version displayed when the personal connection was selected. A stale version is refused. Older clients may omit the version when using a stored credential. A typed password requires a matching version. |
| `TestSqlConnectionRequest` | 4 | `string? SharedConnectionId` | Answers with the refusal reason when not granted. |
| | 5 | `string? PersonalConnectionId` | |
| | 6 | `long? PersonalRowVersion` | Same version check as connect. |
| `TestSqlConnectionResponse` | 5 | `bool? LoginCanWrite` | R12; set for shared-connection tests by administrators. |
| `ListDatabasesRequest` | 4 | `string? SharedConnectionId` | The list is filtered to the allowed databases. |
| | 5 | `string? PersonalConnectionId` | As built (US5): the list of a personal connection, with its remembered password. |
| | 6 | `long? PersonalRowVersion` | Same version check as connect. |
| `HistorySearchRequest` | 16 | `string? ForUserId` | `activity.review` only; read-only review (R16). In the Team history database a `HistoryAction` naming an entry that is not the caller's is refused whole ("Entry not found"), except a read (full SQL, entries, diff, versions, filter values) by a reviewer of one other user's entries, audited as `review.history`; a change to them, `CountDeletion` and `CountOlder` answer "Another user's history is read-only."; for others `CountDeletion` of entries none of which is theirs answers 0 runs and 0 versions, deleted or foreign alike; `Export` and `ReconcileOpen` answer "This history action isn't available from a browser." |

### 4.6 Preferences and team content (`team.v1`)

**`Preferences` (271/272).**

- Actions: `get` · `set`.
- Request keys: 0 `Action`, 1 `Key` (`settings`), 2 `Json` (at most 1 MB), 3 `BaseUpdatedUtc`, 4 `string? Patch`.
- Response keys: 0 `Ok`, 1 `Json`, 2 `UpdatedUtc`.
- `set` with `Patch`: the last writer wins per setting. Without it: `Json` replaces the document. The response always returns
  what is stored.

**As built after the UI test of 2026-12-29 (ST-1): `Patch`.** The settings that were changed, as a JSON merge patch
(RFC 7386) over the document's `sections`: `{"queries":{"maxRows":777},"codeAnalysis":{"ruleOverrides":{"PE001":null}}}`;
`null` removes an entry. The engine reads the stored document, applies the patch and stores the result in one write
transaction, so two browsers saving at once both keep their change; what it stored and the browser does not know stays.
The page sends the whole document in `Json` as well: it is stored when the account has none yet (or one without
`sections`), and by an engine from before key 4. A patch that is not an object, or a result over 1 MB, is refused like
any other rejected write. A page from before key 4 sends none and replaces the whole document, as before.

**`TeamContent` (273/274).**

- Actions: `list` · `publishStyle` · `unpublishStyle` · `publishSnippet` · `unpublishSnippet`.
- Request keys: 0 `Action`, 1 `Name`, 2 `bool? Replace` (UI test of 2026-12-29; none, as an older page sends it, replaces).
- Response keys: 0 `Ok`, 1 `Message`, 2 `string[] Styles`, 3 `string[] Snippets`, 4 `bool Exists` (UI test of 2026-12-29).
- Who: `team.publish`; `list` is for anyone signed in.

### As built (US8, 2026-11-28): preferences and content

- Preferences accepts a JSON object of at most 1,048,576 UTF-8 bytes, only under `settings`. A rejected write
  returns `Ok = false` and the existing document. The server assigns a monotonic timestamp; `BaseUpdatedUtc`
  does not reject an older writer (a page saves only what changed since ST-1, see `Patch` above). The browser
  exports/imports only the five typed settings sections.
- TeamContent `Name` is the private style name or private snippet id when publishing. Published snippets receive
  `team.` plus that id, preserving their shortcode. `list` returns style names and published snippet ids;
  unpublish uses those returned identifiers. These identifiers prevent a publisher's private snippet and its
  shared copy from colliding. Ordinary profile/snippet mutations treat shared content as read-only, including
  for publishers; shared mutations go through the permission-checked TeamContent handler.
  These checks are enabled on the per-user Team snippet handlers; classic/named-pipe handlers retain their
  existing save/delete behavior (verified 2026-11-30).
- Append-only additions to existing IPC: SnippetListRequest key 6 `IncludeContent` (default false), SnippetInfo
  key 10 `SnippetJson` (optional), ProfileGetResponse key 9 `Source` and key 10 `IsReadOnly`. The snippet manager
  requests source JSON; ordinary completion summaries stay compact. Neither response exposes a server file path.
  Old request/response arrays retain their defaults and existing field positions.

### As built after the UI test of 2026-12-29: publishing (SN-4, SN-5)

- `publishSnippet` and `publishStyle` publish the stored version. The page saves unsaved changes first. An empty
  name (a snippet never saved) is refused with "Save it first, then publish it."
- A style's name is all it has. When the team has another style under the name, `publishStyle` with `Replace = false`
  (key 2) is refused with `Exists = true`; the page asks and sends it again with `true`. The same style again is no
  refusal. A page from before key 2 sends none and replaces the team's style, as before.
- A snippet has one file, found by its id, so a publish after a changed shortcode sends the new shortcode and text.
- No notification tells the other pages that team content changed. A page reads its snippet list again after its own
  publish or removal; any other open editor reads it again when it is asked for a completion and its list is older than
  a minute (SN-6).
- `SnippetExpandRequest` has `SnippetId` (key 7), see `doc/ipc-api.md`.

### 4.7 Engine → browser notification

**`AccountNotice` (277)**:

- Request id 0; no reply.
- Keys: 0 `Kind`, 1 `Text`, 2 `string[] SessionIds` (affected engine sessions).

| Kind | When | Browser does |
| --- | --- | --- |
| `permissionsChanged` | roles, assignments or grants of this user changed, their username or display name changed (UI test 2026-12-29, AD-36), or an administrator required a new password, or the user chose one (UI test 2026-12-29, AD-2) | calls `AccountGet`, refreshes what is shown |
| `connectionRevoked` | a grant the user's open engine sessions used was removed, or the connection was changed or deleted | marks those tabs disconnected with `Text`; a run it stopped carries the same text (`ExecuteQueryResult` key 16, UI test 2026-12-29) |
| `sessionEnding` | sent just before a 1008 close, when possible | shows `Text` on the sign-in page |
| `idleWarning` | about a minute before the idle time ends the session, once, to every window of the session | shows `Text` until dismissed |
| `idleCleared` | somebody used the session again after `idleWarning` | takes the warning away |

As built after the UI test of 2026-12-29 (SI-21): a page that nobody touches keeps the link alive by itself, so these requests
do not count as activity: SchemaChecksum, SchemaPhaseA, SchemaPhaseB, Preferences, AccountGet and ConnectionsList
(`TeamAccessMap.IsSentByThePageItself`). The last two answer `permissionsChanged`, which is an administrator's doing.
All of them are still checked and answered. Every other request counts. The page sends `Ping` (7) for keys, clicks and the wheel, at most every 30 seconds, because typing SQL mostly asks the engine nothing. A new request
that the page sends on a timer belongs in that list. A handshake with a session token counts when a page is
opened. When the same page (`ClientInstanceId`) connects again after a link drop, neither the handshake nor what the page asks in
the 15 seconds after it counts, except `Ping`; the page sends one then if somebody was at it while the link was down. The engine
keeps the page ids in memory, so the first reconnect after an engine restart counts once.
A page from before this change shows no warning and sends no `Ping`.

As built after the UI test of 2026-12-29 (CD-4): what an open page reads anew after `permissionsChanged` or `connectionRevoked` is no
activity either, whichever request it is. The engine tells it by the moment: for 15 seconds after it sent one of them to a
connection, the requests of that connection do not count, except `Ping` (`BridgeConnection.IsReadingAfterNotice`). A new page that
reads something after a notice needs no entry in the list above. Somebody at the page is told by `Ping`, and the shortest idle
time is 5 minutes, so the 15 seconds end nobody's session. `idleWarning` and `idleCleared` do not start them.

### 4.8 A line that is dead (UI test of 2026-12-29, LN-2)

A socket through which nothing comes any more stays "open" for minutes. The page finds out (`Services/LineWatch.cs`, `EngineBridge`), with
and without Team mode:

- It watches only while a request waits for its answer. Every frame from the engine is a sign of life, whatever it is about.
- After 10 seconds without a frame it sends AccountGet (235) in Team mode and `Ping` (7) otherwise. AccountGet is no activity of the
  person (§4.7). Any answer counts, a refusal too.
- After 10 more seconds without a frame the page closes the socket. What waited ends as sent and not answered, and the page connects
  again as after any lost connection. While the engine answers, a request may take as long as it needs.
- Seconds count only while the page is awake (at most 2 per pass of 1 second), so a computer that slept or a page in the background is no
  dead line. Neither is a request that is still leaving the browser (`WebSocket.bufferedAmount`).

**`AnswerComing` (278)**: request id 0, no reply, key 0 `int Bytes`. The engine sends it just before a frame of more than 256 KB, because
a browser hears nothing of a frame until the last byte is there. The page waits longer for that frame, by its size at 256 kbit/s. An older page
ignores it. An older engine does not send it: there an answer of many megabytes on a line slower than about 6 Mbit/s can count as lost.

## 5. Execute and Apply in Team mode (no wire change)

- **Execute.** A refused script answers `ExecuteQueryResult` with `Status = Error`, no result sets, and one Error
  `ExecuteMessageDto` per refused statement (`BatchIndex`, `Line`, `Text`). The texts are in
  [statement-classes.md](./statement-classes.md) §4. On PostgreSQL it also carries `SqlState` (`42501`, or `42601` with
  `Column` for a script that does not parse; UI test 2026-12-29, GR-12).
- **Apply.** A refused Apply answers the existing failure shape with: "Editing data needs the Edit data in the
  results grid and Run data-change statements permissions on this connection."

## 6. Audit event catalogue (`audit_events.event`)

**As built (US7, 2026-11-27).** Events persist in `audit.db`, including after Team mode is turned off. Unknown sign-in names are omitted; `details.reason=unknown_user` still records the failure,
following the owner's explicit privacy requirement. Known users retain a username snapshot. Source addresses come
from the request's bridge context when the producer does not supply one. Support commands retain their Windows
actor in `support.{verb}`; their account changes use the `support` actor.

Execute writes `statement.run/started` after permission checks and before entering either provider's execution gate,
including opening or waiting for a connection. It completes once with status, rows and elapsed time. Parse is excluded;
a permission refusal writes `statement.refused` and runs nothing, under the same connection name, server and database as
a run (UI test 2026-12-29, AD-19; rows from before hold the shared connection's id as the name). Persisted starts from an earlier log instance read
as `unknown`; the current instance's in-flight rows read as `started`. Grid applies record table and edit counts,
never cell values, and can also report `cancelled` or `timed_out`. Empty edit batches produce no event.

Review of PR #262 (GA1, R33). A grid apply is written the same way as a run: `grid.applied/started` after the
permission and allowed-database checks and before the edits run, then completed once. So neither runs when the
entry cannot be written. A completion that cannot be written afterwards (the log is locked, the disk is full) is
logged as a warning and the reply of the work already done is returned; that entry stays `started` and reads as
`unknown` after a restart.

The boundary removes a secret's value and nothing else (review 2026-12-03, R09/R10/R28). A secret name is one that
ends in `password`, `passwd`, `pwd` or `secret` (`PASSWORD`, `OLD_PASSWORD`, `@rmtpassword`, `Pwd`), or `IDENTIFIED BY`.

- **Statement text** (`statement.run`, `statement.refused`) is read as its server reads it (string literals, quoted
  names, comments, PostgreSQL dollar quotes and `E'…'`; the run's dialect, SQL Server rules when unknown). Only a
  literal after a secret name, with or without `=`, becomes `[redacted]`: a string, or a hexadecimal number
  (`PASSWORD = 0x… HASHED`). A variable, a name or a decimal number after `@pwd =` stays, and so does all SQL after
  it. The content of a string literal or quoted name is read again as SQL by the same rules, for dynamic SQL. A
  comment is cleaned as plain text and keeps its comment marks. Where the end of a literal
  is not certain (PostgreSQL `\'` outside `E'…'`, which `standard_conforming_strings = off` reads as an escaped
  quote) the rest of the statement is stored as written.
- **Other text fields** (names, addresses, messages, strings in details): `name = value` loses a quoted value or one
  unquoted token (up to white space, a comma, a semicolon, a closing parenthesis or a quote), and `name 'value'`
  loses the quoted value.
- **Details JSON**: a property whose name contains `password`, `secret`, `token` or `passphrase` is removed
  recursively, unless its value cannot be the secret: a boolean stays (`HasPassword`, `MustChangePassword`), and a
  number stays when the name does not end in the word (`PasswordMinLength`, so `policy.changed` shows a changed
  minimum length). Text, objects and arrays under such a name always go.

Not covered: a secret passed by position (`sp_addlogin 'user', 'password'`, `INSERT … VALUES`),
`DECLARE @password nvarchar(50) = '…'` (the type stands between name and literal), and an unquoted or
double-quoted value inside a literal, such as a connection string's `Pwd=…` in `OPENROWSET` or `dblink_connect`:
dynamic SQL needs no white space or separator after a value (`EXEC('SET @pwd=1/**/DELETE …')`), so no end can be
chosen that never hides SQL (R09 outranks R28). A literal after a secret
name is hidden whatever it holds, so dynamic SQL assigned to a variable named `@pwd` reads `[redacted]`; the `EXEC`
that runs it stays visible.

Invalid or oversized details are omitted. Statement text is capped at 65,536 UTF-8 bytes without splitting a code
point; other scalar text fields are bounded to 4 KB. The connection-change flag is named `credentialsReplaced`; the
sanitizer would keep a boolean under any name. Search reads its page outside the lock that statement writes take
(WAL readers): only the snapshot id and the copy of in-flight runs are taken together under it (R29). History/library review deduplication is persisted
per reviewer, event and target for ten minutes; query opens are always recorded. Retention runs at startup and daily
using the current policy, preserving current in-flight runs. Abandoned old starts expire normally.

**As built after the UI test of 2026-12-29 (AD-5): the entry names what it is about.** `target` keeps the kind and id
(`user:{id}`, `role:`, `connection:`, `folder:`, `query:`). When the entry is written, `AuditNameSnapshot` reads the names
from `team.db` and puts them beside the ids: `targetName`; for a saved query `targetOwnerId` and `targetOwner`; `name` in
each grant of `connection.grants_changed` and `folder.grants_changed`; `roleNames` beside `roles`. A person is written as
"{display name} ({username})". The names pass the same sanitizer as the rest. If they cannot be read, the entry is
stored without them. Details over 64 KB are not stored, so for a long list of grants the engine leaves out, in this order
and only as far as needed: the names in the lists (`targetName` stays); the grants that did not change (`unchanged` is
their number); both lists (`omitted: true`, with `targetName` and `reason`), which a reader shows as "Details: too long to
be kept". Entries written before this have ids only; readers name their people and roles from the Directory, which also
gives a person's present name where it has one.

| Event | Outcome values | Target / details |
| --- | --- | --- |
| `sign_in` | succeeded · failed | details.reason: `wrong_password` · `unknown_user` · `locked` · `disabled` · `throttled` · `attempts_in_flight` · `changed`; username tried |
| `sign_out` | succeeded | everywhere flag |
| `session.ended` | succeeded | session id; reason (data-model §1.5) |
| `account.locked` · `account.unlocked` | succeeded | user; unlocked-by |
| `password.changed` · `password.reset` · `password.change_required` | succeeded · failed | user (no password); a refused change is `failed` with details.reason `wrong_password` · `locked` (review R24) |
| `user.created` · `user.updated` · `user.disabled` · `user.enabled` · `user.deleted` | succeeded · refused | before/after (roles, status, display name, email) |
| `role.created` · `role.updated` · `role.deleted` | succeeded · refused | before/after permissions |
| `connection.created` · `connection.updated` · `connection.deleted` · `connection.grants_changed` | succeeded | before/after, never the password; "password replaced" flag |
| `folder.created` · `folder.deleted` · `folder.grants_changed` | succeeded | shared folders only; `folder.deleted` with `permanent: true` is a removal for good (`purge`) |
| `policy.changed` | succeeded | before/after |
| `team.enabled` · `team.disabled` | succeeded · failed | by user or `support`; a refused turn-on is `failed` with details.reason `wrong_owner_password` · `locked` · `throttled` (review R24) |
| `support.{verb}` | succeeded · failed | Windows account that ran it |
| `backup.made` · `backup.failed` · `backup.restored` · `backup.downloaded` | succeeded · failed | file name, size; error text |
| `backup.passphrase_changed` | succeeded | `hadPassphrase`: false for the first one; never the passphrase |
| `backup.folder_changed` | succeeded | before/after folder |
| `review.history` · `review.library` · `review.query` | succeeded | target user (and query); history and library browsing deduplicated per administrator and target per 10 minutes |
| `statement.run` | started → succeeded · failed · cancelled · timed_out · unknown | connection, server, database, statement text (at most 64 KB), rows, duration |
| `statement.refused` | refused | refusal list (line, class, missing permission) and statement text |
| `grid.applied` | started → succeeded · failed · cancelled · timed_out · unknown | connection, table, row counts |
| `audit.exported` | succeeded | filters, with `FailedOnly` |
