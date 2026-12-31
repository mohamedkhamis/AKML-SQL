# Team mode in the browser workspace

Team mode gives each person an AKML account, permissions, private saved queries, query history and settings on one
AKML SQL server. Administrators can share database connections, query folders, snippets and formatting styles.
The SSMS extension remains a separate, single-user desktop application.

## Turn Team mode on

Open the workspace in a browser **on the AKML server**, then open **Settings → Team mode**. Choose the owner's
username (3 to 64 letters, digits, `.`, `_`, `-` or `@`), a display name if you want one, a password and a backup
passphrase, each of at least 12 characters. The password must not contain the username or be a common one. Keep the
passphrase somewhere safe: a backup cannot be read without it. The form marks what is still missing beside each box.
Press **Turn on Team mode**. Running statements get 30 seconds to finish before their engine sessions close. Other
browsers disconnect, and their sign-in page says that Team mode was turned on; the enabling browser reloads as the
owner. People who have no account yet ask an administrator for one.

The owner's browser then asks whether to bring its open query tabs, settings, styles, snippets and saved connections
into the account (see **Settings and team content** below). AI agents are not brought along, because of
the API keys stored with them. What stays behind is kept in the browser and is there again when Team mode is off.

**Administration → Team mode** then shows the next steps: add users, and share a database connection.

An administrator on another computer can use Team mode but cannot turn it on or off. Connections from another
computer require HTTPS. The owner is a protected recovery account and retains administration permissions.

To turn Team mode off, use **Administration → Team mode** from a browser on the server, confirm `TURN OFF`, and
allow running statements the same 30-second grace. Everyone is signed out. Team data is kept. The single-user
workspace uses the owner's library, history and content; turning Team mode back on keeps the accounts and data.
Open query tabs and AI agents stay in each person's browser, out of reach until Team mode is on again and that person
signs in there; an open page says so when Team mode is turned off.
While Team mode is off the server refuses account, activity, backup and other administration requests from every
browser ("Team mode is off."); they are available again once Team mode is back on.

## Users, roles and permissions

Open **Administration → Users**, create an account and assign roles. Give the temporary password privately to that
person. Their first sign-in requires them to choose a new password. Disabling or deleting an account ends its
sessions. **Sign out everywhere** ends them too, and keeps the account as it is. **Require password change** asks for a new
password at the next sign-in; someone who is signed in must choose one at once, and their open work is kept. The last
active administrator cannot be disabled, deleted or demoted. Each temporary password stays on the page until you press
**Done** beside it, and is not shown again after that or after you leave the page. Press a column's header to sort the
list. **Find a user** searches names, usernames, email addresses, roles and statuses, so "password change" finds the
accounts that still have a temporary password. Leaving the page asks first while a
password was not copied with **Copy**.

Deleting an account cannot be undone. It erases the person's snippets, format styles, settings and personal connections,
and hands their shared folders to the deleting administrator. You choose whether their private saved queries are deleted or
given to another account, where they appear in a folder named after the deleted account. A disabled account can receive
them too, but can't open them until it is enabled again. The person's history stays until retention removes it.

The search box finds a name, username, email, role or status, such as `locked`. **Refresh** reads the list again: a
colleague who has just been locked out then shows **Locked until** and an **Unlock** button.

**Administrator** has every permission. **Developer** has the nine work permissions. **Analyst** has **Run read
statements** and **Use AI assistance**. Built-in roles are read-only; copy one in **Administration → Roles** to create a
custom role. Permissions from multiple roles are combined.

Nobody can hand out more than they have. Someone with **Manage users** can only change accounts, and give roles, whose
permissions they hold themselves, and someone with **Manage roles** can only change such roles. For a help desk, tick the
permissions of the people it looks after as well as **Manage users**.

The names are those of the role editor. The id is what the server stores.

| Administration permission | Id | Allows |
| --- | --- | --- |
| **Manage users** | `users.manage` | Create, change, disable and delete accounts, reset passwords and end sessions |
| **Manage roles** | `roles.manage` | Create, change and delete custom roles |
| **Manage shared connections and grants** | `connections.manage` | Create shared connections and choose who can use them |
| **Review the audit log, history and private saved queries** | `activity.review` | Read the audit log and other people's history and private saved queries |
| **Manage Team mode policies** | `team.manage` | Change the security policy, make and download backups, turn Team mode off |
| **Publish team snippets and styles** | `team.publish` | Publish and remove the team's snippets and styles |

| Work permission | Id | Allows |
| --- | --- | --- |
| **Run read statements** | `run.read` | Statements that only read |
| **Run data-change statements** | `run.data` | Statements that change data |
| **Run schema-change statements** | `run.schema` | Statements that create, change or drop tables and other objects |
| **Run procedures** | `run.procedures` | Procedure calls |
| **Run administration statements** | `run.admin` | Statements that administer the database or its server |
| **Edit data in the results grid** | `grid.edit` | Apply edits made in the results grid |
| **Add personal connections** | `connections.personal` | Add database connections of one's own |
| **Use AI assistance** | `ai.use` | The AI panel and the AI commands |
| **Create shared folders** | `folders.share` | Create query folders to share with others |

Any of the six administration permissions makes the Administration entry available, with only the pages that
person may open, and lets that person manage all shared query folders. A review of another user's private queries
or history is read-only and audited.

### Statement permissions

AKML checks every statement before running a script. If one statement needs a permission the user lacks, nothing
in that script runs, and Messages names the line and every permission that is missing. A shared connection's grant further limits
the role's permissions. Edits in the results grid need **Edit data in the results grid** and **Run data-change
statements**.

This check is a safeguard. Set the database login's actual SQL Server or PostgreSQL permissions appropriately,
especially when sharing a read-only connection. AI provider calls use each user's browser-held provider key;
without **Use AI assistance** AKML hides the AI controls and refuses its own server-side AI requests, but it does not
stand between the browser and the provider.

## Share database connections

In **Administration → Connections**, create a connection and grant users or roles **Read only**, **Read and change
data**, or **Full access**. The most generous grant a person holds applies, intersected with their role's statement
permissions. Limit the allowed databases where appropriate. The browser receives the connection definition and
its identifier, never its saved password. Test the connection before sharing it. A test uses the saved password
only for the server, port and login it was saved for; after changing one of them, type the password again.

In **Connect to database** each shared connection shows what you can do with it: the granted level, or less with
"(your role)" when your role allows less. **Settings → Connections** lists the same connections. You can connect from
there; an administrator changes or removes them.

For a read-only connection, use a database login that itself has read-only database permissions. Taking a grant
away disconnects affected tabs and removes the connection from that person's list. If another administrator changed
the list while you had it open, your change is not saved: load the current list and make it again. The same applies to
who has access to a shared folder, and to the connection itself.

Changing a connection's server, sign-in or security settings disconnects the people who use it and stops their running
queries; so does taking away the database they are using. The dialog says so before you save. A new name or another
default database disconnects nobody.

With **Add personal connections**, users can create their own connections, with an optional password remembered on the
server for that user. A browser on another computer cannot use Windows authentication for a personal connection. On the
server, Windows authentication can use the browser's Windows identity when available. A shared connection whose
authentication is **The AKML server's Windows account** signs in as the account the AKML service runs under, whoever
uses it.

## Saved queries, shared folders and history

Use **Saved queries → My queries** for private queries. Save a name, description and optional connection, open it
in an editor tab, and use Ctrl+S to save later versions. Without changes nothing is saved, and AKML says when the query
has a newer version or was deleted. Versions show who saved the text; the latest 100 are kept. When somebody else saved
meanwhile, AKML says who and when, and can show both texts before you save yours as the newest version or as a copy.
Opening a query that is already open in a tab loads its newest version, and asks first when the tab has unsaved changes.

Deleted queries go to Recently deleted for 30 days before removal; there you can read one before you restore it or
delete it permanently. The address of the page names the folder shown, so you can bookmark it or send it to someone who
has access to that folder. You can also import `.sql` files, up to 500 at a time, into the folder shown. If the
connection goes during an import, AKML says so and shows the folder: look there before you import the files again.

Create shared folders with **Create shared folders**. Their owner or an administrator grants **View** or **Edit** to users
and roles. Subfolders inherit the root folder's grants. Viewers can open, run and copy a query into My queries;
editors can save changes. When a viewer saves a changed query, or the query was deleted meanwhile, AKML offers to keep
the text as a query of their own. Administrators can manage every shared folder. An editor can delete a shared folder into
Recently deleted, where everyone else loses it too, and restore it; only the folder's owner or an administrator can delete it permanently.

**History** contains the signed-in user's query runs. An authorized administrator can select another user for
read-only review, including SQL text and versions. AKML tells users that administrators can view their history.
The history retention period applies to everyone's runs; the entry limit (`history.maxEntries`) counts each
account's runs separately, so one person's volume does not shorten another's history.
Private saved-query review is also read-only; it does not let an administrator save into someone else's library. It shows
the person's own folders only; Administration lists the shared ones.

## Settings and team content

General, Editor, Format, Queries and Code analysis settings follow the account to another browser. A browser saves only
the settings you change in it, so two open browsers keep each other's changes; when both change the same setting, the
last change wins. A browser that is already open shows what another one changed after its next own change or a reload.
Restore defaults and Import count as a change of every setting they touch. Private styles
and snippets are stored on the server. Published **Team** styles and snippets are readable by everyone and
read-only in the ordinary editors; publishing requires **Publish team snippets and styles**. AI keys and preferences stay
in the browser.

The team gets what is on the publisher's screen: when there are unsaved changes, AKML asks to save them first.
**Remove from team** asks too, because the style or snippet disappears for everyone; the publisher's private copy
stays. A style of your own hides the team's style of the same name in your list. A publisher's list marks such a style
**In the team**: what you change in yours reaches the team only when you publish it, which replaces the team's style.

Whoever formats with a style that is gone goes back to **Khamis Style** and is told once. A browser that has not used
the style yet says that your settings name it and which style it uses instead. An editor that is open elsewhere stops
offering a removed snippet within about a minute.

At first sign-in, a browser with older local data offers to import its open query tabs with their unsaved text,
supported settings, styles, snippets and saved connection definitions. Query tabs open in that browser only; the rest
follows the account. The original data stays in the browser whatever you choose. **Import** and **Don't import** are
final: nobody is asked again in that browser. **Ask me later**, and Escape, leave the question for the next time the
page is opened. Connection passwords and AI agents are not copied by the import. A snippet whose shortcode the account
already uses for the same kind of server arrives under a free one, such as `mysel_2`. An item that the server refuses is
skipped, and the message names it. When the server stops answering during the import, choose **Import** again: nothing is
added twice. **Don't import** stops there, and what has already arrived stays in the account.

## Audit and security policy

**Administration → Activity** filters account, permission, connection, query and backup events. Statement audit
entries include SQL text, up to 64 KiB, timing, outcome and affected rows. Each entry says who did it and names the
person, role, folder or saved query it is about; Details lists who was given or lost access. To see only what went
wrong, such as failed sign-ins, set **Outcome** to **Failed or refused**. **From** and **To** need a date and a time.
Deleted users remain labelled as deleted accounts. Passwords, tokens and backup passphrases are never in the details of
an entry. **Export CSV** saves the rows that the filters on screen select; the file contains personal data.

The applied filters are part of the page's address, so a bookmark opens the same search again, and the text of a filter
is in the browser's history. Signing out clears it from the address. The tabs **History** and **Saved queries** list the
people whose work you can review; type a part of a name in **Find a user**.

In **Administration → Security**, set password length, failed-sign-in lockout, idle and absolute session limits,
and audit retention. Defaults are a 12-character password, lockout after 5 failures for 15 minutes, 120 minutes idle,
12 hours maximum session life and 365 days of audit retention. A shorter session limit applies as soon as it is saved:
everyone already past it is signed out, also the administrator who saved it. A shorter retention deletes the older audit
entries within a day.

A session is idle when nobody presses a key or clicks in it and no statement of it is running; an open page that nobody
uses does not keep it. About a minute before the end, the page shows a warning in every window of the session. Press a
key or click anywhere to stay signed in. After an idle sign-out, sign in again to find the query tabs as they were left.
When a session ends while you work, the sign-in page ignores what you type until you click a box or press Tab, so SQL is
not sent as a password.

## Backups, restore and moving servers

Open **Administration → Backups**, which needs **Manage Team mode policies**. Set or change the backup passphrase, choose an absolute
writable folder on the server, and select **Back up now**. The default is the Team store's `backups` folder;
custom folders must be on a disk of the server, not a network share, and outside the Team store and web root. The web
root includes the installed `Web` folder, whichever way the page is hosted. Downloads are encrypted `.akmlbackup` files.

The passphrase is typed twice. A new one applies to backups made from then on; earlier backups still need the
previous passphrase, so keep both. When you choose another folder, the earlier backups stay in the old one and are no
longer listed. Changes of the passphrase and of the folder are recorded in **Activity**, without the passphrase.

While the engine is running, it checks every 15 minutes for the daily backup after 02:00 server-local time,
at least 20 hours after the last completed scheduled backup. It keeps the newest 14 archives after a new archive
is complete. A failure remains visible across Administration until a later attempt succeeds. A retention cleanup
failure keeps the new archive and explains that older backups could not be removed.

Restore runs on the server from an elevated console, using the installed engine executable:

```text
AkmlSql.Engine.exe team restore --file "C:\Backups\AKML-Team-example.akmlbackup"
```

**Administration → Backups** shows this command with the full path of the newest backup. A name without a path is looked
for in the current folder. Do not run it from a folder inside the Team store, such as its `backups` folder: the restore
replaces that folder, so the tool refuses, with exit code 1. Go to another folder and give the full path.

Supply the passphrase on standard input. The tool authenticates the complete file before changing the store, prints the
backup's date and kind, names the Team store it will replace or create, explains that later Team data and audit entries
will be lost, and requires `RESTORE`. Check the named store when you use `--config`.
`--yes` skips that typed confirmation. A file that is not found, or an answer other than `RESTORE`, returns exit code 1
and changes nothing. A wrong passphrase, a damaged file and a Team store that is still in use return 6, each with its own
text; a newer store schema returns 7. Windows access denial returns 5 and asks for elevation.

A file that was cut off is refused before the passphrase is asked for. When the passphrase opened a part of the file, the
tool says that the passphrase is correct and the file is damaged. When nothing could be opened, it cannot know which of the
two is wrong, and says so: type the passphrase again, then try another backup.

To move servers, install AKML on the new server, copy the encrypted archive, then run restore there. Existing user
passwords and saved database passwords remain usable. All sessions end; the sign-in page says that the data was restored
and that anything saved after the backup is gone. A password changed after the backup is the earlier one again. The master
key is protected on the destination machine, and backup settings reset to that destination's default folder. Review the
connection addresses and backup folder for the new server. The old Team folder is kept as `team.before-restore-...`
for administrator review.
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
word that is not a command, prints the usage and needs no elevation. An unknown or incomplete option returns exit
code 1, names the problem and changes nothing, and so does a `--config` file that does not exist (except for `restore`).

| Command after `AkmlSql.Engine.exe` | Use |
| --- | --- |
| `team status` | Show Team state, owner, administrators, counts, store path and last backup |
| `team on --owner <name> [--display <name>]` | First setup: supply owner password, then backup passphrase, one line each. Later, `team on` turns an existing store on again with its owner's password; another `--owner` is refused. |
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
they do not roam to other browsers. Removing the AKML server in **Settings → Connections** and signing in again
keeps that data. Signing out asks first when something would be lost: changes in the results grid that you have not
applied, unsaved changes on the open page, and queries that this browser cannot keep because its storage is full (a
message says so as soon as that happens). **Sign out and remove this browser's data** deletes that account's local data
for good: query tabs with SQL that was not saved, AI agents with their API keys, AI settings such as privacy, AI chats
and the layout. The saved queries, history, snippets, styles and saved connections stay on the AKML server. When the
browser could not remove the data, mostly because another window still uses it, the sign-in page says whose data may still
be there and offers **Try again**. That person can sign in here again once the other window is closed and the data is gone.

Separate browser databases are a privacy boundary between normal account sessions, not protection against
someone controlling the same Windows/browser profile or its developer tools.

- **Locked account:** wait until the lockout ends, or ask someone who manages users to unlock it. The sign-in message deliberately
  does not distinguish a wrong password, unknown username, disabled account or lockout.
- **Forgotten owner password:** run `team reset-password --user <owner-name>` on the server, then sign in with the
  printed temporary password and choose a new one. There is no email-based reset.
- **Your password does not work after an administrator reset it:** ask them for the temporary password, sign in with it
  and choose a new one. **Show password** on the sign-in page helps with a pasted password: a space copied with it counts.
- **This browser's storage is full:** the browser cannot keep your sign-in, so you are not signed in. Free some space on the
  computer, or clear this site's data in the browser's settings, which deletes the query tabs and AI agents kept there.
- **The connection was lost while you changed your password:** the page says that it may have been changed. If the old password
  no longer works, use the new one. When an administrator asked for the new password, the page finds out by itself once the server is
  back: it goes on and says that the password was changed, or asks you to press **Change password** again.
- **Sign in required:** sign in again after expiry, revocation, password change or restore. If the engine is offline,
  restore connectivity first. The page keeps trying by itself and says when the next try comes; **Try now** tries at
  once. An open workspace is covered meanwhile and keeps your text and pending edits; the sign-in page keeps what you typed.
- **Several tabs on the sign-in page:** sign in in one of them. The others follow by themselves while nothing is typed in them. A
  tab in which somebody else was signed in, or something is typed, shows **Continue as** with the new username instead.
- **A tab says "Disconnected.":** the reason follows. Press Execute to choose a connection; the SQL text stays in the tab.
- **After Team mode was turned off, a browser on another computer needs the server's PIN again:** pair it in **Settings →
  Connections**.
- **Missing connection or disconnected tab:** ask an administrator to check the connection grant and allowed databases.
- **Backup failure:** check server-side folder access, free space and the passphrase setting, then make another backup.

See [Connecting](connecting.md), [Browser setup](browser-setup.md), [SQL History](sql-history.md) and
[Troubleshooting](troubleshooting.md).
