# Contract: Team store, secrets, backups and the support tool

**Feature**: [../spec.md](../spec.md) FR-001–FR-006e, FR-010, FR-028, SC-013 · **Research**: R2, R3, R4, R13, R21, R22

## 1. The Team store

**Root.**

- For the installed service: `<directory of --config>\team\`, which is `%ProgramData%\AKML SQL Web\team\`.
- For an engine started without `--config`: `Constants.AppDataPath\team\`. That covers SSMS-started engines, which
  use it for the library only.

**Folder layout**:

| Path | Created | Holds |
| --- | --- | --- |
| `team.db` | first library use or first activation | data-model §1 |
| `audit.db` | first activation | data-model §2 |
| `history.db` | first activation | data-model §3 |
| `keys\master.key` | first secret or first activation | §2 |
| `keys\backup.key` | first passphrase | §2 |
| `users\{id}\styles\`, `users\{id}\snippets\` | first save by that user, or at activation for the owner (copied) | per-user content |
| `shared\styles\`, `shared\snippets\` | first publish | team content |
| `backups\` | first backup into the default folder | backup files |

**ACL.** The root inherits its parent's ACL.

- **Installed service:** the parent is `%ProgramData%\AKML SQL Web\`, which the installer hardens to Administrators
  and SYSTEM, so nothing in the store is readable by standard users. When that default parent is missing, it is first
  created through `SecureDirectory.EnsureSecured`.
- **Sandbox engines** (tests) inherit their temporary folder's ACL.

**Activation** (state `never` → `on`, R4). All of it is idempotent, so a crash mid-way is re-run on the next start
until `activated_utc` is set:

1. Copy the classic web history (`Constants.AppDataPath\history\sqlhistory.db` of the engine account) into
   `history.db` with `user_id = owner`, through `ATTACH` + `INSERT … SELECT`.
2. Copy the engine's custom styles (`ProfileManager` custom folder) and personal snippets into `users\owner\`.
3. Revoke every pairing token (`BearerTokenStore`).
4. Set `activated_utc`.

**Who runs steps 1 and 2.** They read the profile of the Windows account that runs them, so only the engine that
hosts the store runs them. The support tool (§4) never does: it runs as whoever started it. Each step is recorded once
it has run (`metadata` key `activation:{name}`).

- A turn-on made in the browser runs them inside the engine, before the state changes.
- A first `team on` from the support tool sets up the owner and the state and leaves the steps owed. The engine runs
  the owed steps right after it applies the change at its next poll, or when it starts.
- A step that fails there does not hold back the others, and never delays the transition's side effects. The engine
  logs a warning and tries the step again at the next poll, then after waits that double from 10 seconds up to
  10 minutes, until it has succeeded.
- No other verb of the tool, and nothing that only opens the store, runs a step.

**Upgrade with Team mode never used** (SC-010): nothing is created until the library is first used. Only
`team.db` is created then.

### As built (US8, 2026-11-28): per-user content

`CopyClassicContentStep` is an idempotent activation step named `copy-classic-content`. It copies classic custom
styles (including SQL Prompt JSON sidecars) and personal snippets into the owner's folders without replacing
existing files. The engine that hosts a previously activated web store also runs this pending step when it starts
(the support tool, which opens the same store, does not), so upgrading from US7 does not require toggling Team mode.
Never-activated and named-pipe content routing stays classic.

`UserContent` holds at most 50 per-user formatter/snippet instances in an LRU. Reads create no user directories;
publishing invalidates the cache so the next request sees shared changes. Account deletion removes that user's
private content directory and preferences. Shared files are owned by the team and survive deletion of the publisher.

### As built after the UI test of 2026-12-29: snippet files (SN-1, SN-3)

A snippet is identified by the id in its file, not by the file name. A new snippet is written to
`{shortcode}.akmlsnippet`, or to `{shortcode}.{id}.akmlsnippet` when another snippet has that file; a changed shortcode
writes the new file and then deletes the old one. Existing file names stay valid, and there is no migration. When several
files hold one id (earlier versions left the old file behind), the last one modified keeps it and the others are listed as
snippets of their own, so nothing is hidden or deleted; the user removes what is not wanted. The classic and the desktop
folder follow the same rules. An import reads the folder once, however many snippets the file has. Of two snippets for one kind of
server that share a shortcode, the one typed in the editor is the snippet whose file is named after the shortcode alone.

**Uninstall** keeps the Team store, as it keeps all machine data. The uninstall summary names the folder.

## 2. Secrets

| Key | Material | Protection | Used for |
| --- | --- | --- | --- |
| Team master key | 32 random bytes (`RandomNumberGenerator`) | DPAPI `LocalMachine`, entropy `"AKML SQL Team master key v1"`, folder ACL | AES-256-GCM of every stored secret |
| Backup key | PBKDF2-HMAC-SHA256(passphrase, 16-byte salt, 600,000) → 32 bytes | DPAPI `LocalMachine`, entropy `"AKML SQL Team backup key v1"` | encrypting backups unattended |

**A stored secret** is `nonce(12) ‖ ciphertext ‖ tag(16)` under the master key, with AAD `{table}:{rowId}:{purpose}`.
A row copied to another id therefore fails to decrypt.

**Never** written to a log, the audit log, an export, a browser, or an error message. Tests search all of these
after a full run for every secret used (SC-006).

## 3. Backup file

**Name**: `AKML-Team-{yyyyMMdd-HHmmss}-{scheduled|manual}.akmlbackup`, in local time.

**Layout**:

```text
"AKMLTB01"                       8 bytes, magic
uint32 big-endian                header length H
header JSON (UTF-8, H bytes)     { formatVersion:1, createdUtc, akmlVersion, storeSchemaVersion, kind,
                                   kdf:{ alg:"PBKDF2-SHA256", iterations:600000, salt:b64 },
                                   cipher:{ alg:"AES-256-GCM", chunkSize:1048576, noncePrefix:b64(8 bytes) } }
chunk*                           uint32 big-endian ciphertext length L, ciphertext (L bytes), tag (16 bytes)
```

**Chunks.**

- Chunk *i* uses the nonce `noncePrefix ‖ uint32-BE(i)`.
- Its AAD is `SHA-256(magic ‖ header bytes) ‖ byte(isFinal)`.
- The last chunk has `isFinal = 1`. A file without a final chunk is truncated and is rejected.

**The plaintext** is a ZIP:

| Entry | Source |
| --- | --- |
| `team.db`, `audit.db`, `history.db` | `SqliteConnection.BackupDatabase` into temporary files |
| `files/users/**`, `files/shared/**` | the folders |
| `master.key` | the raw 32-byte master key |
| `manifest.json` | `{ files:[ { path, sha256, size } ], storeSchemaVersion, akmlVersion }` |

**Schedule.**

- The first engine run after 02:00 local time, at least 20 h after the last successful scheduled backup.
- Checked every 15 minutes.
- Kept: the newest 14 `*.akmlbackup` files in the folder. Deletion happens only after a new backup succeeds.

**Folder.** Must be absolute and pass a `Path.GetFullPath` canonical check, must not be inside the web root or the
Team store, and must pass a write test. The default is `team\backups\`. The web root is the configured
`bridge.webRoot` and also the install's public bundle, `<engine folder>\..\Web`: IIS and "Don't host" installs
publish the page from it while `bridge.webRoot` is empty.

**Failures** go to `backup_status` in `team.db` and are shown to administrators until a later success (FR-006d).

## 4. The support tool (FR-006, R22)

**Form**:

```text
AkmlSql.Engine.exe team <verb> [--config "<path to config.json>"]
```

- `--config` defaults to `%ProgramData%\AKML SQL Web\config.json`.
- **Access.** Every verb opens the Team store. When Windows denies access, the tool exits with code 5 and prints
  "Run this from an elevated command prompt on the AKML server." On the installed server the folder ACL admits only
  an elevated administrator.
  - The tool asks the ACL before it reads the state: the nearest folder that exists, from `team\` upwards, must be
    listable. Windows reports a `team.db` the caller may not read as missing, and that must not be taken for state
    `never` (exit codes 0, 3 or 4 instead of 5).
  - The check only reads. `status` on a store that was never used still creates nothing.
  - `restore` asks the ACL of its destination in the same way, before it asks for the passphrase. Without elevation
    its answer is 5 whatever is typed, never 6 for a passphrase that was mistyped.
  - A word that is not a verb prints the usage (exit code 1) and opens nothing: asking how the tool is used needs no
    elevation.
- **Standard input.** A secret is one line. Input that comes from a pipe or a file is read as UTF-8, whatever the
  console's code page, and a byte-order mark at its start is skipped: PowerShell 5.1 and "UTF-8 with BOM" files send
  one, and it is not part of the password. Bytes that are not UTF-8 are refused with exit code 1 and change nothing.
  A mark never selects another encoding: a UTF-16 file that starts with its own mark (PowerShell 5.1's `>` writes
  those) is refused too. UTF-16 without a mark (`cmd /u`) is valid UTF-8 byte for byte, with U+0000 between the
  letters, so a secret that holds U+0000 is refused in the same way. Nothing else is trimmed, because a secret may
  begin or end with a space.
- Every verb writes `support.{verb}` to the audit log, with the Windows account that ran it, and bumps
  `store_epoch`.

| Verb | Arguments | Does | Exit codes |
| --- | --- | --- | --- |
| `status` | — | Prints the state, owner, user count, administrators, the last backup and the store path | 0 |
| `on` | `--owner <name> [--display <name>]`; the password, then the passphrase, on standard input (one line each) | Turns Team mode on (state `never` or `off`, with the same checks as `TeamEnable`); a running engine applies it at its next poll (≤ 5 s). The first time, the copies of §1 are left to the engine. | 0 · 2 (policy problems, printed) · 3 (already on) |
| `off` | `--yes` | Turns Team mode off and ends every session; a running engine applies it at its next poll (≤ 5 s), with the 30-second grace of amendment A2 | 0 · 3 (already off) |
| `reset-password` | `--user <name>` | Generates a temporary password of 16 characters or the configured minimum, whichever is longer. Prints it once, requires a change and ends that user's sessions. | 0 · 4 (no such user) |
| `unlock` | `--user <name>` | Clears the lockout and the failure count | 0 · 4 |
| `restore` | `--file <path>`; the passphrase on standard input; `--yes` skips the typed confirmation | §5 | 0 · 6 (wrong passphrase or damaged file) · 7 (newer store schema) |

**Concurrency with a running service.**

- **`on`, `off`, `reset-password` and `unlock`** write through SQLite (WAL), write their audit entries and bump
  `store_epoch`.
  - A running engine applies them at its next poll, within 5 s: it reloads its sessions and permissions and, for
    `on` and `off`, runs the same side effects as a transition made in the browser, the 30-second grace included
    (research R22). It writes no audit entry of its own for them.
  - An engine that is not running reads the state when it starts.
- **Only `restore`** stops and starts the `AkmlSqlWebEngine` service (`sc.exe stop/start`, waiting up to 30 s each
  way). It does so only when the service exists **and** `--config` resolves canonically to
  `%ProgramData%\AKML SQL Web\config.json`, so a store elsewhere (a test sandbox) never touches the installed
  service.

## 5. Restore

1. Read the header, derive the key from the passphrase and its salt, then decrypt and authenticate every chunk.
   Check every manifest hash. Any failure gives exit code 6 and changes nothing.
2. Refuse a `storeSchemaVersion` newer than this build's (exit code 7).
3. Print the backup's date and kind, and: "Everything in Team mode after this date will be lost, including audit
   entries." Without `--yes`, require the typed word `RESTORE`.
4. Stop the service.
5. Rename the current `team\` to `team.before-restore-{yyyyMMdd-HHmmss}`.
6. Extract the backup, protect the master key with this machine's DPAPI, and end every session row
   (`restored`). The restore's time goes into `metadata` (`restored_utc`), so sessions that began after the backup get
   the same reason (UI test 2026-12-29, AD-22).
7. Insert `backup.restored` into `audit.db`.
8. Move the previous folder's `backups\` (the default backup folder, §3) into the restored `team\`.
9. Start the service.

The old folder is kept for the administrator to remove. It holds the previous databases, keys and files, and no
backups: the archives of the default folder are in the restored store's `team\backups\`, listed and under the
14-file retention as before. A custom backup folder is outside the store and is not touched.

### As built (Backups, 2026-11-30)

- The folder rule's default is an explicit exception: exactly `team\backups` is allowed inside the store. Custom
  destinations must be outside the store and web root. Paths pass a canonical check and write probe; junctions and
  Windows device and trailing-dot/space aliases are refused. Existing short names (including the `ADMINI~1` common
  in Windows temporary paths) are expanded before protected-root comparisons and installed-service detection.
- The 20-hour interval is between successful **scheduled** backups, as §3 and T165 specify (the older R21 says 24).
  A manual backup does not postpone the next scheduled backup. The timer starts after the web listener starts and
  checks immediately, then every 15 minutes; a never-activated engine creates no backup state or folder.
- Snapshot ZIP output streams directly into the encrypted archive. Restore's seekable ZIP spool is also encrypted
  under an ephemeral memory-only key. The raw master key is never a plaintext temporary file or extracted file;
  restore holds its 32 bytes in memory and writes only the newly protected `keys/master.key`.
- Header parsing caps JSON at 64 KiB and PBKDF2 at 2,000,000 iterations; the production writer uses 600,000.
  The manifest is capped at 16 MiB. Restore refuses duplicate, absolute, traversal, alternate-stream and symlink ZIP
  paths, verifies every entry's size/hash and checks all three SQLite databases before replacing the destination.
- Restore verifies the archive before opening the destination, including when the old store is damaged. A fresh
  root needs no old DPAPI key. The installed destination's staging folder uses the existing secure-directory helper.
  Failed replacement rolls back the directory swap. Success keeps the old folder, ends live sessions directly,
  bumps `store_epoch`, then appends `backup.restored` and `support.restore` in that order, each once with the Windows
  actor. Retention does not purge the copied audit while those restore entries are inserted.
- The restored backup status resets to the new store's default folder, without copied success/failure timestamps;
  it cannot silently keep writing to the source server's custom path. The supplied passphrase derives a fresh
  backup key/salt protected on this machine. No phrase is saved. The CLI reads it from standard input and requests
  `RESTORE` unless `--yes`; only a canonical installed-service config may trigger service stop/start.
- Audit details use `name`, `sizeBytes` and a safe `error` text; restore includes the archive name/size and its date/kind.
  Retention failure keeps the complete archive, records one failed outcome with its metadata and distinguishes the
  cleanup problem in the status. It does not emit a second success event. The completed file's success/scheduled
  timestamps remain recorded, so a locked older archive cannot cause scheduled backups every 15 minutes.
- The unactivated-store check exposed the existing eager directory creation in the per-user history constructor.
  Team history now creates its directory at explicit initialization, through the Team root/ACL helper. Building
  services or reading backup status leaves a never-used Team folder absent (SC-010); classic history is unchanged.

### As built (final validation, 2026-12-01)

- The audit log keeps one idle, non-pooled SQLite connection until disposal. This prevents the last-connection
  WAL checkpoint/delete cycle after each event under 50-user query traffic. Each operation still uses its own
  connection and synchronous commit; disposal closes the idle connection before offline replacement. Audit,
  online snapshots and cross-protector recovery tests pass with this lifetime.
- Setup preserves an existing boolean manifest `teamMode` on repair/upgrade. The fresh-install summary gives
  the turn-on instructions; an existing Team store instead gets an explicit kept-store message. Uninstall always
  keeps machine data and names the Team folder, matching §1. The old optional delete-all-data prompt was removed
  because it also deleted the Team store. These are installer behavior corrections, not a new storage location.

### As built (review fixes, 2026-12-03)

- **Restore keeps the default folder's archives (R11).** The default backup folder is inside the folder a restore
  moves aside, and the restored status points at the new store's default. As its last step restore renames the
  previous folder's `backups\` into the restored `team\` (an archive never contains a `backups` folder, so nothing
  can be in the way). A failed restore rolls back as before, with the archives where they were. The previous folder
  then holds no backups, so removing it loses none.
- **The web root of every host (R27).** `bridge.webRoot` is empty for IIS and "Don't host" installs, although
  `{app}\Web` is public there too and is removed by uninstall. The folder rule therefore also refuses the engine
  folder's sibling `Web`, the folder the page manifest is looked up in (ipc-team.md §2.4). The engine derives it
  from its own location; it reads no registry value and setup writes no new setting. A sibling that cannot be
  canonicalised (a junction above an engine run by hand) is compared as written instead of failing every backup.
- **The install summary names the Team state (R30).** `team.db` exists on a classic install from the first saved
  query (§1), so its presence is not the state. Setup runs `AkmlSql.Engine.exe team status --config
  "%ProgramData%\AKML SQL Web\config.json"` through `Support\web-team-state.ps1` and words the line by its `State:`
  line. This replaces the kept-store message of 2026-12-01:
  - `on`: Team mode is on and the store was kept;
  - `off`: Team mode is off, the store of its earlier use was kept, and how to turn it on again;
  - `never`: the turn-on instructions, also when the library has created `team.db`;
  - anything else (the tool could not run, was refused or did not answer in 30 s): the line says setup could not
    read the state and points to Settings and `team status`.

  The verb reads only. On an activated store it writes its usual `support.status` audit entry (§4), under the
  account that ran setup; on a never-activated store it writes nothing.

### As built after the UI test of 2026-12-29 (backups and the support tool)

- **Network folders (AD-24).** The folder rule judges the normalised path (`Path.GetFullPath`, text only), before any
  file-system call. Every mix of slashes (`/\host\share`, `\/host/share`) and the device forms (`\\?\UNC\`, `\\.\UNC\`)
  is refused like `\\host\share`. Junctions are looked for from the drive downwards, so nothing below one is opened.
  A share that an earlier version stored makes backups fail with "The backup folder is on another computer." and the rule.
- **Why a folder is refused (ER-6).** Every refusal names its one reason (`BackupFolderException`, checked in this order): a path in
  quotes, as "Copy as path" in Windows gives it (the quotes are not taken off for the administrator); not a full path; a network
  folder; the `\\?\` forms and names ending with a dot or a space (Windows itself drops one dot before a backslash);
  characters Windows does not allow; too long; a file in the path; a link; no such drive; the Team folder; the web files; then, from making and writing to the folder, no access for the server's Windows account, a full or a write-protected
  disk. The rules are the ones above; nothing is accepted that was refused before. No Windows error text and no path but the
  typed one is shown. A backup that fails for one of them stores "The backup folder cannot be used." and the reason in
  `last_error`; a full disk says where a backup needs space.
- **Settings in the audit log (AD-18).** A passphrase that was set and a folder that was changed are recorded:
  `backup.passphrase_changed` and `backup.folder_changed` (ipc-team.md §6). The passphrase itself never is. Saving
  the folder that is already stored records nothing.
- **A wrong command (AD-47)** prints what is wrong and the usage line of that verb, and ends with exit code 1 before
  anything is opened: an unknown option, a word that is no option, a missing or repeated value, no `--user` or `--file`.
  An explicit `--config` file that does not exist is refused too, except by `restore`, which may fill an empty server.
- **A browser that switches before the poll (LE-7).** Turning Team mode on or off in a browser first applies what the tool
  changed since the last poll, with everything the poll does for it, and answers from the new state ("Team mode is already on.").
  A caller whose session the tool has just ended is refused.
- **Prompts.** `on` prints "Owner password (standard input):" and "Backup passphrase (standard input):" the first time,
  as `restore` does, and later "Owner password for X (standard input):" alone. They go to standard output; the input
  protocol is unchanged.
- **`on` with an owner.** Once there is an owner, `--owner` and `--display` may only repeat what is stored, so the command of
  the first time still works. Anything else is refused with exit code 1 and "The owner is X. …", before the password.
- **`unlock`** says what it found: "X is unlocked.", "X was not locked.", or "X was not locked. The count of failed
  sign-ins was cleared."; a disabled account gets a second line, because it still cannot sign in. **`status`** writes the
  last backup as "2026-12-29 18:28 UTC".
- **`restore` (AD-23).** `--file` may be relative to the current folder. The file is looked at before the passphrase is
  asked for, and after the ACL:

  | Case | Exit code |
  | --- | --- |
  | The file does not exist, or is a folder | 1 |
  | The command was started inside the Team store (its default `backups` folder is): that folder is replaced, and the console holds it | 1 |
  | The answer is not `RESTORE` ("Nothing was changed.") | 1 |
  | The file is no backup, or is cut off (the chunk lengths do not lead to its end): said before the passphrase is asked for | 6 |
  | The first chunk opened and something after it did not (a chunk, a hash, a database): "The passphrase is correct, but the backup file is damaged …" (CC-3) | 6 |
  | The first chunk did not open: "The passphrase is not correct or the backup file is damaged.", because nothing shows which. A small store is one chunk | 6 |
  | The Team store is in use: the text names a running engine or an open window as the likely cause | 6 |

  Before `RESTORE` is asked for, the tool names the Team store it will replace or create, and says when the config file does
  not exist. A restore that is not confirmed also removes the folders it made to unpack the backup.
  Other failures give their reason. After a restore the tool names the folder backups now go to, because a custom
  folder is not carried over (AD-45).
