# Team mode in the browser workspace

Team mode gives each person an AKML account, permissions, private saved queries, query history and settings on one
AKML SQL server. Administrators can share database connections, query folders, snippets and formatting styles.
The SSMS extension remains a separate, single-user desktop application.

## Turn Team mode on

Open the workspace in a browser **on the AKML server**, then open **Settings → Team mode**. Choose the owner's
username, display name and password, and a backup passphrase of at least 12 characters. Keep that passphrase somewhere
safe: a backup cannot be read without it. Confirm the change. Running statements get 30 seconds to finish before
their engine sessions close. Other browsers disconnect and must sign in; the enabling browser reloads as the owner.

An administrator on another computer can use Team mode but cannot turn it on or off. Connections from another
computer require HTTPS. The owner is a protected recovery account and retains administration permissions.

To turn Team mode off, use **Administration → Team mode** from a browser on the server, confirm `TURN OFF`, and
allow running statements the same 30-second grace. Everyone is signed out. Team data is kept. The single-user
workspace uses the owner's library, history and content; turning Team mode back on keeps the accounts and data.
While Team mode is off the server refuses account, activity, backup and other administration requests from every
browser ("Team mode is off."); they are available again once Team mode is back on.

## Users, roles and permissions

Open **Administration → Users**, create an account and assign roles. Give the temporary password privately to that
person. Their first sign-in requires them to choose a new password. Disabling or deleting an account ends its
sessions. **Sign out everywhere** also ends all of that person's sessions. The last active administrator cannot be
disabled, deleted or demoted. Deleting an account transfers its shared folders to the deleting administrator.

**Administrator** has every permission. **Developer** has the work permissions below. **Analyst** can run read
statements and use AI. Built-in roles are read-only; copy one in **Administration → Roles** to create a custom role.
Permissions from multiple roles are combined.

| Permission | Allows |
| --- | --- |
| `users.manage` | Create and manage users and their sessions |
| `roles.manage` | Create and manage custom roles |
| `connections.manage` | Manage shared connections and grants |
| `activity.review` | Read the audit log and review users' history and private saved queries |
| `team.manage` | Manage security policy, backups and Team mode |
| `team.publish` | Publish and remove team snippets and styles |
| `run.read` | Read statements |
| `run.data` | Data-changing statements |
| `run.schema` | Schema-changing statements |
| `run.procedures` | Procedure calls |
| `run.admin` | Database administration statements |
| `grid.edit` | Apply edits from the results grid |
| `connections.personal` | Add personal database connections |
| `ai.use` | Use AI assistance |
| `folders.share` | Create shared query folders |

Any of the six administration permissions makes the Administration entry available, with only the pages that
person may open. Any administrator can manage all shared query folders. Reviewing another user's private queries
or history requires `activity.review`, and that review is read-only and audited.

### Statement permissions

AKML checks every statement before running a script. If one statement needs a permission the user lacks, nothing
in that script runs, and Messages identifies the line and permission. A shared connection's grant further limits
the role's permissions. Grid edits require `grid.edit` and the corresponding permission to change data.

This check is a safeguard. Set the database login's actual SQL Server or PostgreSQL permissions appropriately,
especially when sharing a read-only connection. AI provider calls use each user's browser-held provider key;
AKML hides AI controls without `ai.use` and checks its own server-side AI endpoints, but does not proxy direct
browser-to-provider calls.

## Share database connections

In **Administration → Connections**, create a connection and grant users or roles **Read only**, **Read and change
data**, or **Full access**. The most generous grant a person holds applies, intersected with their role's statement
permissions. Limit the allowed databases where appropriate. The browser receives the connection definition and
its identifier, never its saved password. Test the connection before sharing it. A test uses the saved password
only for the server, port and login it was saved for; after changing one of them, type the password again.

For a read-only connection, use a database login that itself has read-only database permissions. Taking a grant
away disconnects affected tabs and removes the connection from that person's list.

With `connections.personal`, users can create their own connections, with an optional password remembered on the
server for that user. A remote browser cannot request Windows authentication for a personal connection. On the
server, Windows authentication can use the browser's Windows identity when available. An explicitly shared
**Windows account of the AKML engine** connection uses the engine/service account, as its label says.

## Saved queries, shared folders and history

Use **Saved queries → My queries** for private queries. Save a name, description and optional connection, open it
in an editor tab, and use Ctrl+S to save later versions. Versions show who saved the text; conflicting saves offer
the current version before replacing it. The latest 100 versions are kept. Deleted queries go to Recently deleted
for 30 days before removal. You can also import SQL files.

Create shared folders with `folders.share`. Their owner or an administrator grants **View** or **Edit** to users
and roles. Subfolders inherit the root folder's grants. Viewers can open, run and copy a query into My queries;
editors can save changes. Administrators can manage every shared folder. An editor can delete a shared folder into
Recently deleted and restore it; only the folder's owner or an administrator can delete it permanently.

**History** contains the signed-in user's query runs. An authorized administrator can select another user for
read-only review, including SQL text and versions. AKML tells users that administrators can view their history.
The history retention period applies to everyone's runs; the entry limit (`history.maxEntries`) counts each
account's runs separately, so one person's volume does not shorten another's history.
Private saved-query review is also read-only; it does not let an administrator save into someone else's library.

## Settings and team content

General, Editor, Format, Queries and Code analysis settings follow the account to another browser. Private styles
and snippets are stored on the server. Published **Team** styles and snippets are readable by everyone and
read-only in the ordinary editors; publishing requires `team.publish`. AI keys and preferences stay in the browser.

At first sign-in, a browser with older local data offers to import supported settings, styles, snippets and saved
connection definitions. Import and Not now both preserve the original data and record the choice for that browser.
Connection passwords are not copied by the import.

## Audit and security policy

**Administration → Activity** filters account, permission, connection, query and backup events. Statement audit
entries include SQL text, up to 64 KiB, timing, outcome and affected rows. Exports contain personal data and include
the filtered rows. Deleted users remain labelled as deleted accounts. Passwords, tokens and backup passphrases are
excluded from structured audit details.

In **Administration → Security**, set password length, failed-sign-in lockout, idle and absolute session limits,
and audit retention. Defaults are a 12-character password, lockout after 5 failures for 15 minutes, 120 minutes idle,
12 hours maximum session life and 365 days of audit retention. Shorter timeout settings can end idle sessions at once.

## Backups, restore and moving servers

Open **Administration → Backups** with `team.manage`. Set or change the backup passphrase, choose an absolute
writable folder on the server, and select **Back up now**. The default is the Team store's `backups` folder;
custom folders must be outside the Team store and web root. The web root includes the installed `Web` folder,
whichever way the page is hosted. Downloads are encrypted `.akmlbackup` files.

While the engine is running, it checks every 15 minutes for the daily backup after 02:00 server-local time,
at least 20 hours after the last completed scheduled backup. It keeps the newest 14 archives after a new archive
is complete. A failure remains visible across Administration until a later attempt succeeds. A retention cleanup
failure keeps the new archive and explains that older backups could not be removed.

Restore runs on the server from an elevated console, using the installed engine executable:

```text
AkmlSql.Engine.exe team restore --file "C:\Backups\AKML-Team-example.akmlbackup"
```

Supply the passphrase on standard input. The tool authenticates the complete file before changing the store,
prints its date and kind, explains that later Team data and audit entries will be lost, and requires `RESTORE`.
`--yes` skips that typed confirmation. Wrong/damaged files return exit code 6; a newer store schema returns 7.
Windows access denial returns 5 and asks for elevation.

To move servers, install AKML on the new server, copy the encrypted archive, then run restore there. Existing user
passwords and saved database passwords remain usable. Sessions end, the master key is protected on the destination
machine, and backup settings reset to that destination's default folder. Review the connection addresses and backup
folder for the new server. The old Team folder is kept as `team.before-restore-...` for administrator review.
The archives of the default `backups` folder move into the restored store, so they stay listed in
**Administration → Backups** and the old folder holds no backups when you remove it.
Only restore stops/restarts the installed AKML service, and only for its default canonical config path.

## Server support commands

Run these from an elevated console on the server. The executable is in the installation's **Engine** folder.
The default config is `%ProgramData%\AKML SQL Web\config.json`; add `--config "<path>"` for another engine/store.
Passwords and passphrases go on standard input, one line each, never in command-line arguments. Input from a pipe
or a file is read as UTF-8, and a UTF-8 byte-order mark in front of it is ignored. Input that is not UTF-8 is
refused with exit code 1, for example the UTF-16 that Windows PowerShell's `>` or `cmd /u` writes. Commands are
audited with the Windows account that ran them. Without elevation every command returns exit code 5 and asks for
it, whatever the state of Team mode; `restore` does so before it asks for the passphrase. `team` alone, or with a
word that is not a command, prints the usage and needs no elevation.

| Command after `AkmlSql.Engine.exe` | Use |
| --- | --- |
| `team status` | Show Team state, owner, administrators, counts, store path and last backup |
| `team on --owner <name> [--display <name>]` | First setup: supply owner password, then backup passphrase, one line each. Re-enable an existing store with its owner's password. |
| `team off --yes` | Turn Team mode off and sign everyone out |
| `team reset-password --user <name>` | Print one temporary password; the user must change it at sign-in |
| `team unlock --user <name>` | Clear the account's lockout |
| `team restore --file <archive> [--yes]` | Authenticate and restore the encrypted archive |

On/off/reset-password/unlock apply to a running engine within its five-second poll without restarting the service.
A first `team on` copies nothing itself. The engine gives the owner the earlier single-user web history, styles and
snippets of its own Windows account when it applies the change, or when it next starts; nothing is taken from the
profile of the administrator who ran the command. If one of these copies fails, the engine log has a warning and
the engine keeps trying it again, at least every ten minutes, until it succeeds.
Uninstall keeps machine data, including `%ProgramData%\AKML SQL Web\team`. Remove kept data separately when it is
no longer needed.

## Browser separation and troubleshooting

Each account gets a separate browser database for tabs, unsaved text, layout and AI data. Tabs stay in that browser;
they do not roam to other browsers. **Sign out and remove this browser's data** deletes that account's local data,
not its server library or history. Separate browser databases are a privacy boundary between normal account
sessions, not protection against someone controlling the same Windows/browser profile or its developer tools.

- **Locked account:** wait for the policy period or ask a users manager to unlock it. The sign-in message deliberately
  does not distinguish a wrong password, unknown username, disabled account or lockout.
- **Forgotten owner password:** run `team reset-password --user <owner-name>` on the server, then sign in with the
  printed temporary password and choose a new one. There is no email-based reset.
- **Sign in required:** sign in again after expiry, revocation, password change or restore. If the engine is offline,
  restore connectivity first; a page marked for Team mode continues to show the sign-in gate.
- **Missing connection or disconnected tab:** ask an administrator to check the connection grant and allowed databases.
- **Backup failure:** check server-side folder access, free space and the passphrase setting, then make another backup.

See [Connecting](connecting.md), [Browser setup](browser-setup.md), [SQL History](sql-history.md) and
[Troubleshooting](troubleshooting.md).
