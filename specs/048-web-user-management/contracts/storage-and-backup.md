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

**ACL.** The root is created through `SecureDirectory.EnsureSecured`: Administrators and SYSTEM with full control,
inheritance off. Under `%ProgramData%\AKML SQL Web\` it inherits that folder's installer ACL. Nothing in it is ever
readable by standard users.

**Activation** (state `never` → `on`, R4). All of it is idempotent, so a crash mid-way is re-run on the next start
until `activated_utc` is set:
1. Copy the classic web history (`Constants.AppDataPath\history\sqlhistory.db` of the engine account) into
   `history.db` with `user_id = owner`, through `ATTACH` + `INSERT … SELECT`.
2. Copy the engine's custom styles (`ProfileManager` custom folder) and personal snippets into `users\owner\`.
3. Revoke every pairing token (`BearerTokenStore`).
4. Set `activated_utc`.

**Upgrade with Team mode never used** (SC-010): nothing is created until the library is first used. Only
`team.db` is created then.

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
- Every verb needs an elevated administrator (exit code 5 otherwise, with "Run this from an elevated command prompt
  on the AKML server.").
- Every verb writes `support.{verb}` to the audit log, with the Windows account that ran it, and bumps
  `store_epoch`.

| Verb | Arguments | Does | Exit codes |
| --- | --- | --- | --- |
| `status` | — | Prints the state, owner, user count, administrators, the last backup and the store path | 0 |
| `on` | `--owner <name> [--display <name>]`; the password, then the passphrase, on standard input (one line each) | Turns Team mode on (state `never` or `off`, with the same checks as `TeamEnable`); restarts the service | 0 · 2 (policy problems, printed) · 3 (already on) |
| `off` | `--yes` | Turns Team mode off; restarts the service (all sessions end) | 0 · 3 (already off) |
| `reset-password` | `--user <name>` | Generates a 16-character temporary password, prints it once, requires a change, ends that user's sessions | 0 · 4 (no such user) |
| `unlock` | `--user <name>` | Clears the lockout and the failure count | 0 · 4 |
| `restore` | `--file <path>`; the passphrase on standard input; `--yes` skips the typed confirmation | §5 | 0 · 6 (wrong passphrase or damaged file) · 7 (newer store schema) |

**Concurrency with a running service.**
- `reset-password` and `unlock` write through SQLite (WAL). The running engine reloads at its next `store_epoch`
  poll, within 5 s.
- `on`, `off` and `restore` stop and start the `AkmlSqlWebEngine` service when it exists (`sc.exe stop/start`,
  waiting up to 30 s each way).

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
