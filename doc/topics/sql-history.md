# SQL History

AKML SQL records every query you execute — automatically, without you saving anything. The history is crash-safe: if SSMS closes unexpectedly, your executed queries are still there on the next start.

## History in the browser with Team mode

In [Team mode](team-mode.md), History lists the signed-in account's runs. Users do not see another account's history.
An administrator with the permission **Review the audit log, history and private saved queries** can select a user for
read-only review, including SQL text and versions; the review is audited. The page tells users that administrators can
view their query history. Changing or deleting
another user's history through review is refused. History remains on the AKML server when a user signs out or
removes that browser's local data. The SSMS window described below remains its own desktop history.

## Open the history window

Press **Ctrl+Alt+H** (default) or open it from the **AKML SQL** menu -> **SQL History**.

## The three panels

The history window has three panels:

1. **Queries** — your queries, grouped by date: Today, Yesterday, This week, Last week, This month and Older, each with a count. Each row shows the query's name (its tab name or file name), and the server and database it ran on. When a tab-color rule matches the server, the environment name (for example PRODUCTION) is shown in its color. A query that was never run is marked *Not executed*.
2. **Versions** — the saved versions of the selected query, newest first. A new version is captured when you run the query or close its tab, so you can see how the query evolved.
3. **Preview** — the full SQL text of the selected version, with syntax highlighting. You can select and copy text in it.

![AKML SQL History shows starred Northwind queries grouped under Today and previews a top customers by revenue query.](../images/screenshots/01-sql-history-crop.png "Search, starred queries and SQL preview")

A bar on the left edge of a row means the query is **open** in a tab right now.

The window updates by itself: a query you run shows up within about a second, and the selection and scroll position are kept. If AKML SQL's background service isn't running, the window says *History is unavailable* and offers **Retry**.

## Find an old query

Type in the search box. The list filters shortly after you stop typing (press **Enter** to search at once), and the first result is selected. Search looks in the SQL text, the query name, the file path, the server and the database. **Esc** clears the search; pressing it again clears the filters too.

Click **?** beside the search box for the search syntax:

| Search | Finds |
|---|---|
| `orders cust` | Queries containing every word — the start of a word is enough (`cust` finds Customers) |
| `"order details"` | An exact phrase |
| `cust*` | Words starting with "cust" |
| `orders OR invoices` | Either word |
| `orders NOT archive` | The first word but not the second |
| `name:monthly` | Query (tab) name contains "monthly" |
| `path:Reports` | File path contains "Reports" |
| `sql:"GROUP BY"` | Only the SQL text |
| `server:prod-sql` | Ran on a server |
| `database:Northwind` (or `db:Northwind`) | Ran in a database |
| `starred:true` | Starred queries (`starred:false` for the rest) |
| `open:true` | Queries open in a tab now (`open:false` for closed ones) |
| `date:[20260901 TO 20260930]` | Ran between two dates; use `*` for an open end |

## Advanced search

Click **Advanced search** under the search box to narrow the list without typing syntax:

- **Period** — Everything, Last week, Last month, Last 3 months, or Custom (pick the dates).
- **Server** and **Database** — chosen from everything in your history, not only the rows loaded so far.
- **Starred** and **Open** — only starred queries, or only queries open in a tab.
- **Reset** — clears them all.

The filters in use are shown as chips; click a chip's **×** to remove that filter. To keep your Advanced search settings between sessions, turn on **Remember advanced search settings** in [Options](options.md#queries-history).

## Star and filter entries

- Click the star on an entry (or press **Space**) to star it. Starred queries are never removed by automatic cleanup.
- The toolbar buttons show only starred queries, only queries **open** in a tab, only **closed** ones, or narrow the list to a server or database.

## Open, copy or re-run a query

Select a query, then use **Open**, or the row's **⋯** menu (also on right-click):

- **Open query** — switches to the query's tab when it is open; otherwise opens it in a new tab with its text.
- **Copy SQL** — copies the text.
- **Re-execute** — runs it again on the server and database it ran on. If that connection isn't known, the text opens in a new tab for you to connect and run. In the web edition, when the open query tab is connected somewhere else, a question names both places first and lets you run it there or only open it. The web edition also asks when it can't be sure where the query started: when a script changes its database with `USE` on the way, or when the entry doesn't hold a PostgreSQL server's port.
- **Rename query** — gives the query a name of its own (not while it is open in a tab, since an open query takes its tab's name).
- **Compare…** — see below.
- **Remove query and its history** — removes the query with all its runs and versions, after asking. The question says how many go: with a search or a filter that can be more than the row shows, because the row counts only the runs that match.
- **Remove queries older than this…** — removes every query that last ran before the one you chose, with all its runs and versions, also those that the search or the filters hide. The question says how many go. Starred queries are kept, and so are all versions of the chosen query and of newer ones.

Open, Copy SQL, Re-execute and Compare use the version selected in the Versions panel, so you can go back to an earlier edit by picking it first. When you select a query, the version it shows is selected: with a search or a filter that is the newest one that matches, not always the current one. An earlier version opens in a new tab, also when the query is open.

A query tab that ran on SQL Server and on PostgreSQL has one entry for each, with the same name. They are starred and removed separately. SSMS can open and copy a PostgreSQL query, but not run it.

The toolbar's **⋯** menu has **Export…** (save your history as a CSV, JSON or SQL file) and **Clear history…**.

## Compare versions

- Right-click an earlier version in the Versions panel and choose **Compare with current** to see what changed since.
- **Compare…** on a row compares the version you see with the current one, or the current one with the version before it. Select two queries (Ctrl+click) and choose **Compare…** to compare them with each other.

The comparison window shows the two texts side by side, labelled with name and time, with added, removed and changed lines highlighted.

## Restore queries after a restart

When **Restore open queries when SSMS starts** is on (in [Options](options.md#queries-history)), AKML SQL reopens the query tabs that were open when SSMS last closed — or crashed — including tabs that were never saved. Depending on **When restoring**, it reopens them at once, asks which ones to reopen, or leaves them closed. It can also reconnect each one to the server and database it last ran on.

The text of open query tabs is saved regularly (every **Auto-save interval**), so a crash costs you at most the edits made since the last save.

A query tab you closed stays in SQL History too: find it with the **closed** filter (or `open:false`) and open it again. **Ctrl+Shift+T** reopens the most recently closed tabs directly.

## Use the keyboard

| Where | Key | Action |
|---|---|---|
| Search box | Enter | Search now |
| Search box | Esc | Clear the search; press again to clear the filters |
| Query list | ↑ ↓ Home End | Move the selection |
| Query list | Enter | Open the query |
| Query list | Delete | Remove the query and its history (asks first) |
| Query list | F2 | Rename the query |
| Query list | Ctrl+C | Copy the selected version's SQL |
| Query list | Space | Star or un-star |
| Anywhere | Tab / Shift+Tab | Move between the list, the versions and the preview |
| Preview | Ctrl+A, Ctrl+C | Select all, copy |
| Anywhere | F1 | Open this help page |

## Keep history under control

History older than the **Retention** period, and entries beyond **Max entries**, are removed automatically — starred queries are always kept. Both are set in [Options](options.md#queries-history), where you can also turn history off, limit the size of the query text kept, or turn automatic trimming off altogether.
