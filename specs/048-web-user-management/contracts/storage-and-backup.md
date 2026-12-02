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

**Upgrade with Team mode never used** (SC-010): nothing is created until the library is first used. Only
`team.db` is created then.

### As built (US8, 2026-11-28): per-user content

`CopyClassicContentStep` is an idempotent activation step named `copy-classic-content`. It copies classic custom
styles (including SQL Prompt JSON sidecars) and personal snippets into the owner's folders without replacing
existing files. A previously activated web store also runs this pending step on startup, so upgrading from US7
does not require toggling Team mode. Never-activated and named-pipe content routing stays classic.

`UserContent` holds at most 50 per-user formatter/snippet instances in an LRU. Reads create no user directories;
publishing invalidates the cache so the next request sees shared changes. Account deletion removes that user's
private content directory and preferences. Shared files are owned by the team and survive deletion of the publisher.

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
Team store, and must pass a write test. The default is `team\backups\`.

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
- Every verb writes `support.{verb}` to the audit log, with the Windows account that ran it, and bumps
  `store_epoch`.

| Verb | Arguments | Does | Exit codes |
| --- | --- | --- | --- |
| `status` | — | Prints the state, owner, user count, administrators, the last backup and the store path | 0 |
| `on` | `--owner <name> [--display <name>]`; the password, then the passphrase, on standard input (one line each) | Turns Team mode on (state `never` or `off`, with the same checks as `TeamEnable`); a running engine applies it at its next poll (≤ 5 s) | 0 · 2 (policy problems, printed) · 3 (already on) |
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
   (`restored`).
7. Insert `backup.restored` into `audit.db`.
8. Start the service.

The old folder is kept for the administrator to remove.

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
