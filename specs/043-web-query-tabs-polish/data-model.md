# Data Model: Query tabs, one Connect to database dialog, and editor polish for the web edition

**Branch**: `043-web-query-tabs-polish` | **Date**: 2026-10-21 | **Spec**: [spec.md](./spec.md)

Phase 1 output. Entities from the spec with their concrete shape, where they live, validation
rules and state transitions. Wire contracts are in [contracts/ipc.md](./contracts/ipc.md); UI
contracts in [contracts/web-ui.md](./contracts/web-ui.md); tokens and settings in
[contracts/theme-and-settings.md](./contracts/theme-and-settings.md).

## 1. Query tab (runtime, web page)

`QueryTab` — one open query in the editor page. Lives in the page's `IQueryTabs` set (R1).

| Field | Type | Notes |
| --- | --- | --- |
| Id | string (guid "N") | stable for the tab's life; the results pane id prefix |
| StoredId | string (guid "N") | the IndexedDB key suffix, the id in the tab set and in the leases; the same as Id until another window changed or closed the record (UI test of 2026-12-29, CX-3; §5) |
| Name | string | `SQLQuery{n}` or the saved / opened file name (`EditorDocument.SanitizeFileName`) |
| IsDefaultName | bool (derived) | `EditorDocument.IsDefaultName(Name)` |
| IsModified | bool | text ≠ baseline; a programmatic set-text moves the baseline first (spec 041 rule) |
| Baseline | string? | null right after a restore when only the persisted flag is known (today's rule) |
| SessionKey | string (guid "N") | SQL History grouping key; minted with the tab; a new one when a file is opened into a reused empty tab |
| Session | `QueryTabSession` | §3 |
| Kind | `DatabaseKind` (derived) | `Session.Kind`; drives the editor dialect compartment |
| Result | `QueryResult?` | the last outcome shown in this tab's pane |
| ResultGeneration | int | the connection generation the result was read under (results are never edited under another) |
| Findings | `IReadOnlyList<...>` | analysis findings for this tab |
| IsExecuting | bool | set before any await of a run |
| ActiveQueryId | string? | for cancel |
| LastExecutedSql | string? | for the re-run after Apply |
| RunStartedAt | DateTimeOffset? | the pane's running clock |
| ResultReceivedAt | DateTimeOffset? | as today |
| CursorOffset | int | persisted; restored into the editor state |
| AutorunPending | bool | set by History's Re-execute; consumed once, after the tab is connected — only while the tab still holds exactly the query History sent (an edit cancels it) and only in the page that set it (a reload drops it: it never runs a query the user did not see start). Since the UI test of 2026-12-29 (GR-1) also only on the entry's server and database (`AutorunPlace`, not persisted) |
| AutorunSql | string? | runtime only: the query History sent |
| AutorunKind | int? | the kind of server the entry ran on (a connection of another kind never runs it); written with the record like AutorunPending, and dropped with it on restore |
| ImportedFromKey | string? | persisted: the history key of an older build's single document this tab was brought back from; a later copy of it updates this tab instead of adding another |

Invariants: names given by the editor are never reused (the set record's `NextDefaultNumber` only
grows); at most 20 tabs; a tab's text is at most 10 MB (chars and UTF-8 bytes, as today).

## 2. Tab set (runtime + persisted)

| Field | Type | Notes |
| --- | --- | --- |
| Order | list of tab ids | the strip order |
| ActiveId | string | the active tab; always one of Order when Order is non-empty |
| NextDefaultNumber | int | moved here from the document record; starts at 1 |
| Version | int | 1 |

Persisted as the `set` record of the `editorTabs` store (§5).

## 3. Query tab session (runtime, web)

`QueryTabSession` — what today's `SqlConnectionService` holds, once per tab (R1, R2).

| Field | Type | Notes |
| --- | --- | --- |
| EngineSessionId | string (guid "N") | persisted with the tab; reused across reloads |
| Binding | `ConnectionBinding?` | §4; null = no connection |
| DisconnectedByUser | bool | persisted: the user's Disconnect left the tab without a binding; a reload keeps it that way (the status bar's one-time restore of the most recent saved connection passes it by); cleared by the next connect |
| IsConnected | bool | |
| Server, Database, Login, WindowsAuth, Kind, ServerVersionText, TransactionState | as today | per tab |
| SchemaIdentity | string? (derived) | as today, from the binding and the engine URL |
| ConnectionGeneration | int | per tab; bumped on connect, database change, forget, and bridge URL change (applied to every tab) |
| NeedsReattach | bool | true for a restored tab until its first activation or run has re-sent the connection |
| StateChanged | event | per tab; the facade re-raises the active tab's |

State machine (one per tab):

```text
Unbound ──Connect (dialog / inherit)──▶ Connected
Unbound ◀──Disconnect / Forget─────── Connected
Restored(NeedsReattach) ──activate (no password needed) or run──▶ Reattaching ──SessionDisconnect, ConnectionChanged──▶ Connected
                                                   │ password needed and not remembered ──▶ PasswordPrompt ──▶ Reattaching
                                                   │ engine refuses ──▶ Unbound (binding kept; status shows the error)
Connected ──a run finds no connection (the engine forgot the session)──▶ Disconnected(keeps binding) ──next run or activation──▶ Reattaching
Connected ──the link drops and comes back──▶ Connected (nothing rolled back; the status bar shows Offline / Cached meanwhile)
Any ──tab closed──▶ Released (SessionDisconnect{Release=true}; object dropped)
Connected(run in flight) ──tab closed──▶ Closing(awaiting run) ──reply or deadline──▶ Released
```

Rules: a restored tab never opens its connection at page load (FR-009); `Reattaching` always
sends `SessionDisconnect`, **awaits its reply**, and only then sends `ConnectionChanged`, so an
open transaction left by the previous page is rolled back before the new connection exists (R2;
the engine no longer orders a notification after an earlier request, contracts/ipc.md §2); a
tab's connection cannot be changed or disconnected while that tab's run is in flight (the
controls are disabled, as SSMS greys Change Connection during execution); a tab closed during
a run moves to `Closing`: its session stays alive out of view and no `SessionDisconnect` is
sent until the run's reply or deadline; the facade's `StateChanged` fires whenever the active
tab changes or the active tab's own state changes.

## 4. Connection binding (persisted with the tab)

What a tab remembers about its server. A snapshot of the dialog's target without secrets; the
saved-connection id is a reference only.

| Field | Type | Default | Notes |
| --- | --- | --- | --- |
| SavedConnectionId | string? | null | the saved entry it came from; may dangle after a delete (the binding stays usable) |
| Kind | DatabaseKind | SqlServer | |
| Server | string | | SQL Server `host`, `host\instance`, `host,port`; PostgreSQL host |
| Database | string | | |
| WindowsAuth | bool | true | SQL Server only |
| Login | string? | null | SQL auth login or PostgreSQL user |
| Port | int? | null | PostgreSQL; null = 5432 |
| SslMode | string? | null | PostgreSQL; null = prefer |
| RootCertificatePath | string? | null | PostgreSQL verifying modes; a path on the engine machine |
| TrustServerCertificate | bool | false | SQL Server (FR-026) |
| RememberPassword | bool | false | PostgreSQL opt-in (stored under the JSON name `RememberOnEngine`, as the saved record does) |

Never a password. Validation is the existing `ValidateTarget` / `ParsePostgresTarget` at connect
time; a bad restored binding fails to connect and the tab shows the error. The store's tripwire
test (no "password" in any persisted record) extends to this record.

## 5. Persisted records (IndexedDB, database `AkmlSqlWeb`, version 4 → 5)

New object store `editorTabs` (added to the JS `STORES` list and `StoreNames`).

`tab:{tabId}` → `EditorTabRecord`

| Field | Type | Default | Notes |
| --- | --- | --- | --- |
| Id | string | | |
| DocumentText | string | "" | up to 10 MB |
| CursorOffset | int | 0 | |
| ActiveProfileId | string? | null | as the old record |
| SessionKey | string | | history key |
| EngineSessionId | string | | R2 |
| DocumentName | string | `SQLQuery1` | |
| IsModified | bool | false | |
| Kind | int | 0 | DatabaseKind |
| Binding | ConnectionBinding? | null | §4 |
| AutorunPending | bool | false | History Re-execute; written, but a restore always drops it (§1) |
| AutorunKind | int? | null | §1 (dropped on restore) |
| DisconnectedByUser | bool | false | §3 |
| ImportedFromKey | string? | null | §1 |
| ImportedTextHash | string? | null | a fingerprint of the text the tab was last brought back with: a copy edited since then is never overwritten |
| SavedAt | DateTimeOffset | | |

`set` → `EditorTabSetRecord` (§2).

Write rules: a tab record is written by the per-key debounce (500 ms, one pending slot **per
key**) on text change, name change, modified change, cursor change and binding change; the set
record is written at once on create, close, reorder and activation. `FlushAsync` flushes every
pending key on page dispose. `RestoreAsync` for a key returns its pending record when one is
waiting (today's rule, per key). A tab save whose id is no longer in the set record does not write that record
(a debounced write must not resurrect a tab closed in another window; what was typed since goes on as below, CX-3). (Review of US1: the set is
written read-modify-write, merging what other windows added or closed; the user's Disconnect is
written at once, not after the debounce.)

As built after the UI test of 2026-12-29 (CN-11): a write counts as done when its transaction has
ended. One that fails (the browser's storage is full) is kept in memory and tried again with the
next save; `IEditorSessionStore.Failure` tells the page, which says so until a write works again
(`Shared/UnkeptTextGuard.razor`) and asks before the browser leaves it. Sign out, Turn off and Turn on
Team mode end in a reload, so they ask in the page first (`Services/LeaveQuestion.cs`, dialog `leave-loses`);
once answered, and on the sign-in page, the browser holds nobody back.

As built after the UI test of 2026-12-29 (CA-4), for everything else a click stores while the browser
refuses it: a choice (the active style, the connection used last and the active engine, as every
setting before them) holds for this visit through `Services/Settings/SettingsStorage.cs`, with one
message that stays. Only the change made in this window is held: the record is still read, and what
another window stored since is put together with it setting by setting (for the same setting the
stored one, the later choice, wins; a single value such as the active agent is the stored one), both
when it is read and when it is written at last. The AI chat keeps its conversation until the page is closed and says so under the last answer
(`IChatHistoryStore.NotStored`, `chat-not-kept`); a style, a saved connection or an engine that could
not be stored is said by name, in place (an engine that answered stays connected, and a pairing
keeps its earlier token until the new one is stored); and an AI agent and its key can still be deleted.

As built after the UI test of 2026-12-29 (CX-3): two windows of the app show the same tabs, and the text of neither is lost.
A tab record is written with `IIndexedDbAdapter.SetUnlessChangedAsync` (`setUnlessChanged` in `akml-indexeddb.js`), which
compares and writes in one IndexedDB transaction. Compared are only DocumentText (line ends aside), DocumentName and
IsModified: the stored record with what this window last read or wrote of it, and with what it writes now. Nothing in the
record is new, so records of an older build raise no false alarm.

| Stored record | This window's text, name, modified state | Result |
| --- | --- | --- |
| as this window knows it, or the same as the new one | any | written |
| changed by another window | as this window knows it (only the caret or the connection is new) | nothing is written; the other window's record stays |
| changed by another window | changed here too | the tab goes on under a new StoredId, and its own history key when both had the same one; the old record stays |
| closed or reset by another window | as this window knows it | nothing is written (as before) |
| closed or reset by another window | changed here | the tab goes on under a new StoredId |
| as this window knows it, or gone | the tab is closed here | the record is deleted (`DeleteUnlessChangedAsync`), and the tab leaves the set |
| changed by another window | the tab is closed here | the record and its place in the set stay, and one staying message says so |

The name of a tab that goes on under a new StoredId: it stays when no other tab has it (after a close, or when one of the two
windows gave its tab another name), when it was given in this window since the record was last read or written, unless the other
window gave the same one, and always when the tab is linked to a saved query, because it saves to that query. Otherwise it is
the next `SQLQuery{n}`, or `{name} (2)`.

The set record is written the same way (`IEditorSessionStore.UpdateSetAsync` over `IIndexedDbAdapter.SetIfSameAsync`): only over
the set that was read, and changed again from the start when another window wrote it in between. The number of a new tab's name
is taken in that write, so New query pressed in two windows at the same moment gives two names.

A tab that goes on under a new StoredId keeps its Id, so the result, the caret, the engine session and the connection stay in
the window. Its new record never names the engine session the old record names. It happens once per tab, not at every key.

Migration (first load after the upgrade, in C#): if `editorTabs/set` is absent and
`editorSession/current` exists, create tab 1 from it (text, cursor, profile, session key, name,
modified flag, `NextDefaultNumber`) with a new engine session id; write the tab record first, then
the set — only if no other window of the app made one meanwhile (IndexedDB `add`); otherwise that
window's set stands and this copy of tab 1 is deleted — then clear `editorSession/current`. A load
stopped at any point finds either no set (and moves the document again) or a set and its tab.
Every later load also reads `editorSession/current`: a window of an older build may still write it,
and its document comes back as a tab (one tab per older document, updated on later loads) before the
record is deleted. Settings › Editor's "reset session" clears every `editorTabs` record and the
legacy record, those of other windows too; its question says so (UI test of 2026-12-29, CX-3).

Engine sessions across windows (review of US1): a window holds a lease on every engine session id it
uses for as long as its page lives (a Web Lock; where a page has none, the windows ask each other
over a BroadcastChannel). A restored tab runs on its stored id when this window holds the lease;
otherwise on the session this window — this browser tab, across its reloads — used for it before
(kept in sessionStorage), else on a new one. The stored id is kept for its owner. A browser that can
use neither shares no stored id at all.

Unchanged stores: `savedSqlConnections` (already carries every binding field),
`workspaceLayout` (`ResultsTab` and `ResultsHeight` stay layout-wide), `analysisSettings`
(`editorSettings` gains a field, §7), history (SQLite, engine side; `SessionKey` and `TabTitle`
now come from the tab).

## 6. Engine session (engine, `SessionState`)

Unchanged shape. New behaviour: `SessionDisconnect{SessionId, Release=true}` removes the entry
and its document, drops the session's schema caches (every `(sessionId, database)` entry and its
disk file) and its database-provider state (R5). `Release=false` or absent behaves as today.

## 7. Editor appearance

`EditorSettings` (IndexedDB `analysisSettings/editorSettings`):

| Field | Type | Default | Notes |
| --- | --- | --- | --- |
| FontSize | int | 13 | unchanged (9..32) |
| WordWrap | bool | false | unchanged |
| TabSize | int | 4 | unchanged (1..8) |
| FontFamily | enum `EditorFontFamily` { Default, CascadiaMono, Consolas, SystemMonospace } | Default | new; unknown values read as Default |

Export / import: `EditorDto.FontFamily` (string, nullable; missing = keep current). Reset text
keeps "13 px" (a test pins it) and adds the font.

Theme tokens (`docs/theme-tokens.json`), generated into the three theme CSS files and the site
copies:

| Token | Kind | Value | CSS variable |
| --- | --- | --- | --- |
| `typography.editor.lineHeight` | number | 1.25 | `--akml-type-editor-line-height` |
| `Editor.Selection` | colour per theme | measured (R12) | `--akml-editor-selection` |
| `Editor.ActiveLine` | colour per theme | measured | `--akml-editor-activeline` |
| `Editor.MatchingBracket` | colour per theme | measured | `--akml-editor-matchingbracket` |
| `Editor.SearchMatch` | colour per theme | measured | `--akml-editor-searchmatch` |
| `Syntax.String` light | colour | `#15803D` (was `#16A34A`) | existing variable |
| `Syntax.Comment` dark | colour | `#8A99AF` (was `#64748B`) | existing variable |
| `Syntax.Number` light, `Syntax.TableColumn` light | colour | re-measured against `Surface.Editor` ≥ 4.5:1 | existing variables |

Runtime variables set by the editor host: `--akml-editor-font-size` (exists),
`--akml-editor-font-family` (new; the enum's stack or unset for Default).

## 8. Saved connection

`SavedSqlConnection` is unchanged (it already holds Kind, Port, SslMode, RootCertificatePath,
TrustServerCertificate, RememberOnEngine). A tab's binding is built from it on Connect and keeps
`SavedConnectionId`.

## 9. History record

`HistoryRecordRequest` is unchanged; `SessionKey` is the tab's key and `TabTitle` the tab's name
unless it is a default one (today's rule, per tab).
