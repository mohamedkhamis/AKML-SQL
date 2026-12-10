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
| 237/238 | `PasswordChange` | 0 `CurrentPassword`, 1 `NewPassword` | 0 `Ok`, 1 `Problems`, 2 `Message` | signed in, including while a password change is due |
| 239/240 | `SessionList` | 0 `string? UserId` (another user: `users.manage`) | 0 `Ok`, 1 `SessionDto[] Sessions`, 2 `Message` | signed in |
| 241/242 | `SessionEnd` | 0 `string[] SessionIds`, 1 `string? UserId` (all of a user's sessions: `users.manage`) | 0 `Ok`, 1 `int Ended`, 2 `Message` | own sessions; others with `users.manage` |

**Sign-in rules.**

- Generic `failed` text for every failure: "The username or password is not correct, or the account cannot sign in
  now." `throttled` is for the per-address window (R7).
- **Password change.** Ending the user's *other* sessions keeps the current one; an administrator's reset ends all
  of them. The new password must differ from the current one and meet the policy.

### 4.2 Team mode

| # | Request → Response | Request keys | Response keys | Who |
| --- | --- | --- | --- | --- |
| 243/244 | `TeamStatus` | (empty) | 0 `Ok`, 1 `State`, 2 `bool CanManageHere`, 3 `bool Supported`, 4 `string? OwnerUsername` | any authenticated connection; feeds Settings › Team mode while off |
| 245/246 | `TeamEnable` | 0 `OwnerUsername`, 1 `OwnerDisplayName`, 2 `OwnerPassword`, 3 `BackupPassphrase` | 0 `Ok`, 1 `Problems`, 2 `SessionToken`, 3 `AccountDto Account`, 4 `Message` | on the server only; state `never` needs keys 0–3, state `off` needs key 2 (owner password) |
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
| 2 | `ConnectionName` | |
| 3 | `FromUtc` | |
| 4 | `ToUtc` | |
| 5 | `Text` | statement text contains |
| 6 | `Offset` | |
| 7 | `Limit` | at most 1,000 |
| 8 | `bool ForExport` | audited as `audit.exported` on the first page |

**AuditSearch response keys**: 0 `AuditEntryDto[] Entries`, 1 `int Total`.

**As built (US7, 2026-11-27).** The request appends key 9 `long? SnapshotId`; the response appends key 2
`long SnapshotId` and key 3 `string? Message`. The first page returns the current maximum event id. Later export
pages pass that boundary, keeping concurrent writes out of the export; order is time descending, then id descending.
The client advances by the number actually returned: the engine caps a page at 1,000 entries and a conservative
12 MB text budget to stay within the bridge frame limit. A first export page (`ForExport`, offset 0, no snapshot)
is searched before `audit.exported` is inserted, so it cannot include itself. An error returns `Message` and no download.
The snapshot excludes later inserts; normal retention still applies.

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

- Actions: `tree` · `search` · `get` · `versions` · `getVersion` · `deleted`.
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

**QueryDto** is the header keys 0–11 plus 12 `SqlText`.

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
  2 `Access`).
- Response keys: 0 `Ok`, 1 `Grants`, 2 `Message`.
- Who: the folder's owner, or an administrator.

**As built (US6, 2026-11-27).** Administrator means any administration permission (the owner's explicit choice).
`FolderGrants` is registered only on web-mode engines; a Team-off call is refused. `set` validates the entire
replacement (existing users/roles, unique principals, only `view`/`edit`) before changing anything. It audits one
`folder.grants_changed` with before/after grants; shared-folder creation and deletion write `folder.created` and
`folder.deleted` after the transaction commits. Account deletion transfers all shared folders, including recycled
ones, to the deleting administrator. The audit seam remains `NullAuditLog` until US7.

**As built (review of PR #262, 2026-12-03).** `purge` of a recycled shared folder (a root or a subfolder) needs the
root's owner or an administrator; an `edit` grant gets `refused` with a reason (R14). It writes `folder.deleted` with
`permanent: true` and the folder as `before`. Deleting an account or a role removes its folder grants. `get` leaves
out a grant whose account is deleted or whose role is gone (a row from an earlier deletion); `set` still validates
everything it is sent, replaces all stored rows, and its audit `before` lists the rows it removed (R34).

`duplicate` accepts the existing `TargetFolderId`: the source must be readable and the destination writable. Without
a target, a viewer's copy goes to My queries; a writer's duplicate stays in its folder. Folder DTO access uses
`owner` for an administrator's full shared access, so existing writable-folder pickers include it. No wire keys changed.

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
| `HistorySearchRequest` | 16 | `string? ForUserId` | `activity.review` only; read-only review (R16). In the Team history database a `HistoryAction` naming an entry that is not the caller's is refused whole ("Entry not found"), except a read (full SQL, entries, diff, versions, filter values) by a reviewer of one other user's entries, audited as `review.history`; a change to them answers "Another user's history is read-only."; `Export` and `ReconcileOpen` answer "This history action isn't available from a browser." |

### 4.6 Preferences and team content (`team.v1`)

**`Preferences` (271/272).**

- Actions: `get` · `set`.
- Request keys: 0 `Action`, 1 `Key` (`settings`), 2 `Json` (at most 1 MB), 3 `BaseUpdatedUtc`.
- Response keys: 0 `Ok`, 1 `Json`, 2 `UpdatedUtc`.
- Last-writer-wins; the response always returns what is stored.

**`TeamContent` (273/274).**

- Actions: `list` · `publishStyle` · `unpublishStyle` · `publishSnippet` · `unpublishSnippet`.
- Request keys: 0 `Action`, 1 `Name`.
- Response keys: 0 `Ok`, 1 `Message`, 2 `string[] Styles`, 3 `string[] Snippets`.
- Who: `team.publish`; `list` is for anyone signed in.

### As built (US8, 2026-11-28): preferences and content

- Preferences accepts a JSON object of at most 1,048,576 UTF-8 bytes, only under `settings`. A rejected write
  returns `Ok = false` and the existing document. The server assigns a monotonic timestamp; `BaseUpdatedUtc`
  does not reject an older writer. The browser exports/imports only the five typed settings sections.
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

### 4.7 Engine → browser notification

**`AccountNotice` (277)**:

- Request id 0; no reply.
- Keys: 0 `Kind`, 1 `Text`, 2 `string[] SessionIds` (affected engine sessions).

| Kind | When | Browser does |
| --- | --- | --- |
| `permissionsChanged` | roles, assignments or grants of this user changed | calls `AccountGet`, refreshes what is shown |
| `connectionRevoked` | a grant the user's open engine sessions used was removed | marks those tabs disconnected with `Text` |
| `sessionEnding` | sent just before a 1008 close, when possible | shows `Text` on the sign-in page |

## 5. Execute and Apply in Team mode (no wire change)

- **Execute.** A refused script answers `ExecuteQueryResult` with `Status = Error`, no result sets, and one Error
  `ExecuteMessageDto` per refused statement (`BatchIndex`, `Line`, `Text`). The texts are in
  [statement-classes.md](./statement-classes.md) §4.
- **Apply.** A refused Apply answers the existing failure shape with: "Editing data needs the Edit data in the
  results grid and Run data-change statements permissions on this connection."

## 6. Audit event catalogue (`audit_events.event`)

**As built (US7, 2026-11-27).** Events from the implemented stories now persist in `audit.db`, including after Team
mode is turned off. Unknown sign-in names are omitted; `details.reason=unknown_user` still records the failure,
following the owner's explicit privacy requirement. Known users retain a username snapshot. Source addresses come
from the request's bridge context when the producer does not supply one. Support commands retain their Windows
actor in `support.{verb}`; their account changes use the `support` actor.

Execute writes `statement.run/started` after permission checks and before entering either provider's execution gate,
including opening or waiting for a connection. It completes once with status, rows and elapsed time. Parse is excluded;
a permission refusal writes `statement.refused` and runs nothing. Persisted starts from an earlier log instance read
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

`backup.*` and `support.restore` are exercised when Phase 11 implements their producers (T164–T174). US7's catalogue
gate covers the producers available through US7; this does not claim backup/restore coverage in advance.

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
| `review.history` · `review.library` · `review.query` | succeeded | target user (and query); history and library browsing deduplicated per administrator and target per 10 minutes |
| `statement.run` | started → succeeded · failed · cancelled · timed_out · unknown | connection, server, database, statement text (at most 64 KB), rows, duration |
| `statement.refused` | refused | refusal list (line, class, missing permission) and statement text |
| `grid.applied` | started → succeeded · failed · cancelled · timed_out · unknown | connection, table, row counts |
| `audit.exported` | succeeded | filters |
