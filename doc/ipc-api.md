# AKML SQL — IPC API Reference

All communication between the shell extension and the engine uses MessagePack-framed `RpcMessage` envelopes. The named pipe is the **default** transport (used by all SSMS/VS shell extensions today); spec 021 (web edition) introduced an `IRpcTransport` abstraction so the same handlers also serve in-process and WebSocket transports. This document describes every message type, its direction, request payload, and response payload.

---

## Transport Plurality (spec 021 M0)

The engine supports three transports, all of which carry the same `RpcMessage` envelope and the same message-type integer codes:

| Transport | Class | Wire | Consumers |
|-----------|-------|------|-----------|
| **Named pipe** (default) | `Transports/NamedPipeTransport` | `[length][CRC][MessagePack(RpcMessage)]` over `\\.\pipe\akmlsql-engine-{SID}-{PID}` | SSMS 22 (the extension) |
| **In-process** | `Transports/InProcessTransport` | Method calls; no serialisation | Blazor WASM running engine logic in the browser tab (spec 021 M2+); engine unit tests |
| **WebSocket** (M3) | `Transports/WebSocketTransport` | One WebSocket binary message = one `RpcMessage` MessagePack payload | Browser ↔ engine bridge; in web mode the same listener can also serve the public bundle (spec 045) |

Non-upgrade HTTP requests carry no RPC envelope. In `--web` mode with a valid
`bridge.webRoot`, GET/HEAD serve manifest files or the extensionless `index.html`
fallback, with validators, the IIS CSP, `nosniff`, `no-cache` and
`X-AKML-Host: engine`. `/akmlsql` remains the plain trust page. With no valid root,
the listener keeps its previous plain-page behavior. Desktop mode never serves
the bundle. Spec 045 adds no message type, MessagePack key or capability.

All three transports raise a `RequestReceived` event carrying the inbound `RpcMessage`; the per-process `RpcRouter` resolves the message-type integer code to an `IRpcRequestHandler<TRequest, TResponse>` and dispatches. **Wire format and message-type integer codes are unchanged** from the original (pre-M0) named-pipe contract, so existing shell extensions need zero updates.

Routing details inside the engine (post-M0):

1. Inbound frame arrives at a transport.
2. Transport raises `RequestReceived` with the decoded `RpcMessage`.
3. `RpcRouter.RouteAsync(msg, ctx, ct)` resolves the message-type integer code against the router's registered handlers — the registry is populated at engine start by `EngineHandlerRegistry.RegisterAllHandlers()`, called from `EngineComposition.Build()`.
4. Typed handlers (`IRpcRequestHandler<TRequest, TResponse>`, registered via `RpcRouter.Register`) receive the deserialised request; delegating handlers (registered via `RpcRouter.RegisterRaw`, e.g. AI, history, navigation) receive the raw `RpcMessage` and produce the response envelope themselves.
5. A typed handler returns a `TResponse` that the router serialises into the response `RpcMessage`; a delegating handler returns the `RpcMessage` directly. Notifications return `null`.
6. The transport writes the response back over the same channel.

**Order and concurrency (spec 043).** The named pipe answers frames one after another, except the AI message types (70–78), which it answers on the thread pool. The WebSocket transport (the web edition, one socket for all of a browser's query tabs) handles **notifications** (`RequestId == 0`: `ConnectionChanged`, `DocumentChanged`, `AnalysisSettingsChanged`) and the **handshake** on its read loop, in arrival order, and answers every other **request** on the thread pool, writing replies one at a time under a per-connection send lock. So a long `ExecuteQuery` in one tab does not hold up another tab's completion, execute or cancel; two executes on one session still queue on that session's connection gate; a request read after a notification sees it applied; replies can arrive out of request order and the browser matches them by `RequestId`. A notification is *not* ordered after an earlier request: where that matters the browser waits for the reply first (a restored tab sends `SessionDisconnect`, awaits it, then `ConnectionChanged`). Handlers keep the transport's lifetime token, so a browser that reloads mid-query does not cancel the statement; its reply to the closed socket is dropped.

Every dispatch flows through the `RpcRouter`; the pre-M0 53-case `switch` is gone entirely.

---

## Transport Layer — Named Pipe

```
Pipe name:    akmlsql-engine-{user-SID}-{shell-PID}
Encoding:     MessagePack
Max frame:    16 MB
Frame header: [4-byte big-endian length] [4-byte XOR-rotate checksum]
```

Every message is wrapped in an `RpcMessage`:

```csharp
[MessagePackObject]
class RpcMessage {
    [Key(0)] int    MessageType   // see MessageTypes constants
    [Key(1)] int    RequestId     // echoed in response; 0 for notifications
    [Key(2)] byte[] Payload       // MessagePack-serialized request/response object
}
```

**Notifications** (no response expected) have `RequestId = 0` and the engine returns `null`.
**Request-response** pairs share the same `RequestId`.

---

## Message Type Constants

| Group | Constant | Value |
|-------|----------|-------|
| Shell→Engine | `ConnectionChanged` | 1 |
| Shell→Engine | `DocumentChanged` | 2 |
| Shell→Engine | `RequestCompletion` | 3 |
| Shell→Engine | `RequestSignatureHelp` | 4 |
| Shell→Engine | `RequestQuickInfo` | 5 |
| Shell→Engine | `SchemaRefreshRequest` | 6 |
| Shell→Engine | `Ping` | 7 |
| Shell→Engine | `Shutdown` | 8 |
| Shell→Engine | `FormatDocument` | 10 |
| Shell→Engine | `FormatSelection` | 11 |
| Shell→Engine | `FormatPreview` | 12 |
| Shell→Engine | `FormatAction` | 13 |
| Shell→Engine | `ProfileList` | 14 |
| Shell→Engine | `ProfileSave` | 15 |
| Shell→Engine | `ProfileDelete` | 16 |
| Shell→Engine | `ProfileImport` | 17 |
| Shell→Engine | `BulkFormat` | 18 |
| Shell→Engine | `BulkFormatCancel` | 19 |
| Shell→Engine | `SnippetExpand` | 20 |
| Shell→Engine | `SnippetList` | 21 |
| Shell→Engine | `SnippetSave` | 22 |
| Shell→Engine | `SnippetDelete` | 23 |
| Shell→Engine | `SnippetImport` | 24 |
| Shell→Engine | `RequestAnalyze` | 25 |
| Shell→Engine | `AnalysisSettingsChanged` | 26 |
| Shell→Engine | `RequestStyleEditorSchema` | 28 |
| Shell→Engine | `RequestRefactorPreview` | 30 |
| Shell→Engine | `RequestRefactorApply` | 31 |
| Shell→Engine | `ProfileGet` | 34 |
| Shell→Engine | `ProfileRename` | 35 |
| Shell→Engine | `SessionSuppression` | 36 |
| Shell→Engine | `AiProviderTest` | 77 |
| Engine→Shell | `AiProviderTestResult` | 177 |
| Engine→Shell | `CompletionResult` | 101 |
| Engine→Shell | `SignatureHelpResult` | 102 |
| Engine→Shell | `QuickInfoResult` | 103 |
| Engine→Shell | `SchemaRefreshComplete` | 104 |
| Engine→Shell | `Pong` | 105 |
| Engine→Shell | `Error` | 106 |
| Engine→Shell | `FormatDocumentResult` | 110 |
| Engine→Shell | `FormatSelectionResult` | 111 |
| Engine→Shell | `FormatPreviewResult` | 112 |
| Engine→Shell | `FormatActionResult` | 113 |
| Engine→Shell | `ProfileListResult` | 114 |
| Engine→Shell | `ProfileSaveResult` | 115 |
| Engine→Shell | `ProfileDeleteResult` | 116 |
| Engine→Shell | `ProfileImportResult` | 117 |
| Engine→Shell | `BulkFormatResult` | 118 |
| Engine→Shell | `SnippetExpandResult` | 120 |
| Engine→Shell | `SnippetListResult` | 121 |
| Engine→Shell | `SnippetSaveResult` | 122 |
| Engine→Shell | `SnippetDeleteResult` | 123 |
| Engine→Shell | `SnippetImportResult` | 124 |
| Engine→Shell | `AnalysisResult` | 125 |
| Engine→Shell | `StyleEditorSchemaResult` | 128 |
| Engine→Shell | `RefactorPreviewResult` | 130 |
| Engine→Shell | `RefactorApplyResult` | 131 |
| Engine→Shell | `ProfileGetResult` | 134 |
| Engine→Shell | `ProfileRenameResult` | 135 |
| Engine→Shell | `SessionSuppressionResult` | 136 |
| Shell→Engine | `HandshakeRequest` | 200 |
| Engine→Shell | `HandshakeResponse` | 201 |
| Shell→Engine | `SchemaIdentifyRequest` | 202 |
| Engine→Shell | `SchemaIdentifyResponse` | 203 |
| Shell→Engine | `ExecuteQuery` | 212 |
| Engine→Shell | `ExecuteQueryResult` | 213 |
| Shell→Engine | `ExecuteCancel` (notification) | 214 |
| Shell→Engine | `ApplyChanges` | 215 |
| Engine→Shell | `ApplyChangesResult` | 216 |
| Shell→Engine | `ChangeDatabase` | 217 |
| Engine→Shell | `ChangeDatabaseResult` | 218 |
| Shell→Engine | `ExecuteParse` | 219 |
| Engine→Shell | `ExecuteParseResult` | 220 |
| Shell→Engine | `SessionDisconnect` | 225 |
| Engine→Shell | `SessionDisconnectResult` | 226 |
| Web→Engine | `PairingListRequest` | 227 |
| Engine→Web | `PairingListResponse` | 228 |
| Web→Engine | `PairingRevokeRequest` | 229 |
| Engine→Web | `PairingRevokeResponse` | 230 |

Note: codes 200–203 are part of the spec 021 web-edition bridge. They carry over named-pipe transports unchanged, but their primary purpose is the browser ↔ engine WebSocket bridge introduced in M3.

---

## Session & Document Messages

### `ConnectionChanged` (notification, no response)

Sent whenever the user connects to a different SQL Server or switches databases.

**Request** (`ConnectionInfo`):
```
SessionId         string   Unique editor session identifier
ConnectionString  string   ADO.NET connection string for schema queries
ServerVersion     int      SQL Server major version (e.g. 16)
EngineEdition     int      SERVERPROPERTY('EngineEdition') value
DatabaseName      string   Currently connected database
```

**Effect**: Updates `SessionManager`; triggers background Phase A schema population if cache is cold.

---

### `DocumentChanged` (notification, no response)

Sent on every editor keystroke (debounced by the shell).

**Request** (`DocumentChange`):
```
SessionId    string   Editor session identifier
ChangeType   int      0 = full replacement, 1 = incremental (incremental not yet used)
FullText     string   Entire document text (max 10 MB)
Version      int      Monotonically increasing document version
```

---

### `Ping` → `Pong`

Health check. Shell sends periodically to detect engine crashes. In Team mode the web page sends it for keys, clicks and the
wheel, at most every 30 seconds, so that the session is not idle (see AccountNotice, 277).

**Request**: empty payload (send `EngineStatusInfo` with all zeros).

**Response** (`EngineStatusInfo`):
```
MemoryUsageMb   int   GC heap in MB
CachedDatabases int   Number of schema caches
ActiveSessions  int   Number of active editor sessions
UptimeSeconds   int   Engine uptime (not currently populated)
```

---

### `Shutdown` (notification, no response)

Signals the engine to exit cleanly. Throws `OperationCanceledException` inside the server loop.

---

## IntelliSense Messages

### `RequestCompletion` → `CompletionResult`

**Request** (`CompletionRequest`):
```
SessionId     string   Editor session identifier
CursorOffset  int      Zero-based character offset in the document
TriggerChar   string?  Character that triggered completion (e.g. ".")
```

**Response** (`CompletionResponse`) — actual wire DTO (`AkmlSql.Core/Ipc/Messages/CompletionResponse.cs`, MessagePack keys in parentheses):
```
Items         CompletionItem[] (0)
IsIncomplete  bool             (1)   true when the list was truncated at the suggestion cap

CompletionItem
    DisplayText    string  (0)   Display text (may be alias/schema-qualified, e.g. "o.OrderID")
    InsertText     string  (1)   Text to insert on accept
    ObjectType     int     (2)   CompletionObjectType: 0=Table 1=View 2=Column 3=Keyword 4=Snippet
                                 5=Function 6=Procedure 7=Schema 8=Database 9=Variable 10=Alias
                                 11=Parameter 12=SmartAction
    SecondaryText  string  (3)   Type info / row count / description
    SourceObject   string  (4)   Owning object's full name
    SortPriority   int     (5)   Ascending — lower ranks first
    IsLinkedServer bool    (6)   Pins linked-server items past the suggestion cap
    FilterText     string? (7)   Spec 032 (FR-026): the text fuzzy matching scores against when
                                 it differs from DisplayText (e.g. the bare column name of a
                                 qualified item). Null → filter on DisplayText. Additive field;
                                 pre-032 peers omit it and deserialize to null.
```

---

### `RequestSignatureHelp` → `SignatureHelpResult`

**Request** (`SignatureRequest`):
```
SessionId     string
CursorOffset  int
```

**Response** (`SignatureResponse`):
```
FunctionName      string
ActiveParameter   int      Zero-based index of the parameter at cursor
Signatures        SignatureInfo[]
    Label         string   Full signature text, e.g. "dbo.usp_Get(@Id INT, @Name NVARCHAR(100))"
    Documentation string?
    Parameters    ParameterInfo[]
        Label     string   Parameter name with type
        Documentation string?
```

---

### `RequestQuickInfo` → `QuickInfoResult`

**Request** (`QuickInfoRequest`):
```
SessionId     string
CursorOffset  int
```

**Response** (`QuickInfoResponse`):
```
HasContent    bool
Content       string?   Markdown-formatted hover content
ObjectType    string?   "Table", "View", "Procedure", etc.
SchemaName    string?
ObjectName    string?
```

---

### `WildcardExpansion` (27) → `WildcardExpansionResult` (127)

Expands the `*` at the caret (`SELECT *`, `alias.*`; on PostgreSQL also `INSERT` / `UPDATE` / `DELETE ... RETURNING *`) into
the columns of the tables it stands for. Routed by the session's kind (`SessionManager.KindOf`): SQL Server's
`WildcardExpansionHandler`, PostgreSQL's `PgWildcardExpander`.

**Request** (`WildcardExpansionRequest`):
```
SessionId     string   (0)   Session whose schema cache resolves the tables
CursorOffset  int      (1)   At or just after the '*'
DocumentText  string   (2)   The whole document (sent with the request, not read from the session)
Qualifier     string?  (3)   The name written before '.*', unescaped: null for a bare '*'; "o" for o.*, [o].* and "o".*;
                             "o]x" for [o]]x].*, a"b for "a""b".*
```

**Response** (`WildcardExpansionResponse`):
```
Success       bool                  (0)
Tables        WildcardTableGroup[]  (1)
    TableName     string            (0)   Header text (schema.name)
    Qualifier     string            (1)   The alias the query gives the table, else its name
    Columns       WildcardColumn[]  (2)
        ColumnName   string  (0)
        TypeDisplay  string  (1)   e.g. "int, NOT NULL, PK"
ErrorMessage  string?               (2)   Why nothing was expanded
```

Spec 043 follow-up (review):

- **`Qualifier` carries the unescaped name**, not the brackets or quotes it was written with (`[o]` → `o`, `[o]]x]` → `o]x`,
  `"a""b"` → `a"b`). SQL Server's handler matches it against the FROM aliases and tables without regard to case.
- **PostgreSQL takes the quoting from `DocumentText`.** The qualifier written before the star wins over `Qualifier`, because
  only the text says whether it was quoted: `"Ord".*` looks for `Ord`, `Ord.*` folds to `ord`. `Qualifier` is used (folded
  unless it is itself double-quoted) only when the text has no qualifier before the star.
- **The names in the reply.** SQL Server's are the names as they are (`Order Details`, `Order Date`); the client writes them —
  the web editor brackets the ones that are not regular identifiers or are reserved words (`SqlIdentifier.QuoteIfNeeded`:
  `[Order Details].[Order Date]`, `[Order]`, `[a]]b]`). PostgreSQL's come back already written, double-quoted only where the
  name needs it (`PgIdentifierQuoting.Quote`: `"Order Lines"."Order Date"`, `order_id`), and are pasted as they are. A
  qualifier the user wrote (`[o].*`, `"o".*`) is kept as written in front of every column.

---

### `SchemaRefreshRequest` → `SchemaRefreshComplete`

Forces a schema cache invalidation.

**Request** (`RefreshRequest`):
```
SessionId  string   If empty, refreshes all cached databases
Force      bool     If true, triggers immediate Phase A repopulation
```

**Response** (`RefreshResponse`):
```
Success      bool
ObjectCount  int   Number of objects previously cached (now invalidated)
```

---

## Formatter Messages

### `FormatDocument` → `FormatDocumentResult`

Formats an entire SQL document.

**Request** (`FormatRequest`):
```
Text         string    SQL text to format
ProfileName  string?   Name of the .akmlstyle profile (null = default)
ProfileJson  string?   Key 6 (spec 042): the style as JSON, used instead of ProfileName (the web edition's styles live in the browser)
```

Served for a PostgreSQL session by the PostgreSQL formatter (spec 042): the same reply, with a script that does not parse, a layout that
would not mean the same, or one that is not stable returned unchanged (`Success = false`) with the reason in `Diagnostics`.

**Response** (`FormatResponse`):
```
Success            bool
FormattedText      string
WasModified        bool
ValidationPassed   bool
ElapsedMs          long
Diagnostics        FormatDiagnosticInfo[]
    Severity  int     0=Info, 1=Warning, 2=Error
    Message   string
    Line      int
    Offset    int
```

---

### `FormatSelection` → `FormatSelectionResult`

Formats a selected text range within a document.

**Request** (`FormatSelectionRequest`):
```
Text            string    Full document text
SelectionStart  int       Zero-based start character offset
SelectionEnd    int       Zero-based end character offset
ProfileName     string?
ProfileJson     string?   Key 6 (spec 042): the style as JSON
```

**Response** (`FormatSelectionResponse`):
```
Success           bool
FormattedText     string   Replacement text for the selection
OriginalStart     int      Adjusted selection start (may shift after formatting)
OriginalEnd       int      Adjusted selection end
WasModified       bool
ValidationPassed  bool
ElapsedMs         long
ProfileFallbackWarning string?  Key 7 (spec 040): set when the style could not be loaded and defaults were used
```

---

### `FormatPreview` → `FormatPreviewResult`

Formats a sample SQL string against an unsaved profile (used in the Options dialog preview pane).

**Request** (`FormatPreviewRequest`):
```
SampleText   string   SQL to format
ProfileJson  string   Full JSON of the profile to preview (not yet saved)
Dialect      int      Key 3 (spec 042): DatabaseKind of the sample, 0 SQL Server (default) or 1 PostgreSQL
```

**Response** (`FormatPreviewResponse`):
```
FormattedText  string
ElapsedMs      long
```

---

### `FormatAction` → `FormatActionResult`

Applies a specific formatting action (e.g. casing-only, expand wildcards).

**Request** (`FormatActionRequest`):
```
Text             string
ActionType       int      See FormatActionType enum (0–15)
ProfileName      string?
SelectionStart   int
SelectionLength  int
SessionId        string?
```

**FormatActionType values:**
```
0  CasingOnly                Apply keyword/identifier casing only
1  ExpandWildcards           SELECT * → explicit column list
2  InsertSemicolons          Add statement-terminating semicolons
3  QualifyNames              Add schema prefix to unqualified names
4  ToggleAs                  Add/remove AS keyword in column aliases
5  ToggleBrackets            Add/remove bracket quoting on identifiers
9  ExpandInsertColumns       INSERT INTO t VALUES → explicit column list
10 ExpandExecParameters      EXEC proc 1,'x' → EXEC proc @p1=1, @p2='x'
11 ExpandUpdateColumns       UPDATE SET col1=1 → multi-line SET
12 ConvertOldStyleJoins      FROM a,b WHERE a.id=b.id → INNER JOIN
13 AddGroupByColumns         Add non-aggregate SELECT columns to GROUP BY
14 EncapsulateBeginEnd       Wrap IF/WHILE body in BEGIN...END
15 ReplaceDeprecatedSyntax   Modernize deprecated T-SQL patterns
```

**Response** (`FormatActionResponse`):
```
Success        bool
FormattedText  string
WasModified    bool
ElapsedMs      long
ErrorMessage   string?
Warnings       string[]?
```

---

### `BulkFormat` → `BulkFormatResult`

Formats multiple SQL files on disk.

**Request** (`BulkFormatRequest`):
```
SessionId      string
FilePaths      string[]   Absolute paths only; no traversal sequences
ProfileName    string?
CreateBackups  bool       If true, saves .bak copies before overwriting
DryRun         bool       If true, returns results without writing files
```

**Response** (`BulkFormatReportResponse`):
```
SessionId      string
TotalFiles     int
SuccessCount   int
FailedCount    int
SkippedCount   int
ElapsedMs      long
Results        FileResult[]
    FilePath      string
    Status        int    0=Formatted, 1=AlreadyFormatted, 2=ParseError,
                         3=Error, 4=Skipped, 5=Backup
    LinesChanged  int
    ErrorMessage  string?
```

---

### `BulkFormatCancel` (notification, no response)

Cancels an in-progress bulk format.

**Request** (`BulkFormatCancelRequest`):
```
SessionId  string   Must match the SessionId used in BulkFormat
```

---

## Format Styles Editor Messages

> Introduced by spec 020 US3 (T049–T051). Full contract:
> `specs/020-sqlprompt-visual-parity/contracts/ipc-style-editor-schema.md`.

### `RequestStyleEditorSchema` → `StyleEditorSchemaResult`

Returns the canonical descriptor of every formatting setting (groups + settings + types + defaults + SQL Prompt aliases) so the Format Styles editor UI can build its tree from one source of truth.

**Request** (`StyleEditorSchemaRequest`):
```
ClientSchemaVersion  int?   (optional) Shell's cached version; engine short-circuits if it matches.
IncludeUnsupported   bool   When true (default), unsupported / AKML-only settings are returned
                            so the editor can render them disabled-with-value per FR-023.
SqlPromptModel       bool   Key(2) — spec 039. When true, the engine answers with SQL Prompt's
                            option model instead of AKML's settings schema (see below).
```

**Response** (`StyleEditorSchemaResponse`):
```
SchemaVersion   int     Engine's current schema version.
SchemaJson      string?  Full FormatSettingSchema serialised as System.Text.Json.
                        Null when Cached = true.
Cached          bool    True when ClientSchemaVersion matched and the engine returned no body.
ErrorMessage    string?  Populated only on failure.
```

The JSON-string payload (rather than a typed MessagePack object) keeps the wire contract decoupled from `AkmlSql.Formatting` types, which `AkmlSql.Core`'s netstandard2.0 surface cannot reference.

**Effect**: Engine builds the schema once (lazy, via reflection over `FormattingProfile`) and caches it for the process lifetime. Short-circuit path returns within ~5 ms; full-payload path is ~30 ms p95 including IPC.

**SQL Prompt model (spec 039)**: with `SqlPromptModel = true` the body is
`SqlPromptOptionCatalog.ToEditorSchemaJson()` — the same `groups` / `settings` shape plus
`"model": "sqlPrompt"`, `SchemaVersion = 2002` (2002 added each setting's `example` and the top-level `exampleQueries` / `selectExamples`). Groups are SQL Prompt's 14 pages (`parentId` =
`global` / `statements` / `clauses` / `expressions`, `sample` = the page's preview SQL); setting ids
are `sqlPrompt.<SQL Prompt path>` with typed `default`, `allowedEnumValues` + `enumLabels`,
`min` / `max`, `subgroup` (page sub-heading), `note`, and `enabledWhen: { id, value }`. An engine
without spec 039 ignores the flag and returns the AKML schema, which the shell detects by the
missing `model` field.

**Schema v2 (spec 033)**: `SchemaVersion` is now `2`. The JSON body additionally populates `parentId` on every group row (5-category hierarchy: `global` / `statements` / `clauses` / `expressions` / `other` — category ids travel ONLY as `parentId` values, never as group rows), plus per-setting `description`, `allowedEnumValues` (exact stored spellings, default included) and `min`/`max` for ranged ints, all sourced from `[SettingMeta]` attributes on the profile POCOs. The previously-opaque `insertStatements.columns`/`values` blobs are flattened into six multi-segment setting ids. All v2 fields are optional for clients: a v1 consumer renders flat with free-text enum boxes. Contract: `specs/033-format-styles-window/contracts/style-editor-schema-v2.md`.

---

## Profile Management Messages

### `ProfileGet` (34) → `ProfileGetResult` (134) — spec 033

Returns one stored profile's `.akmlstyle` file text **verbatim** (never re-serialized: serialization bumps `metadata.modified` and drops unknown fields nested inside option groups). This is the Format Styles editor's load-on-select read and the merge base for its edit-saves.

**Request** (`ProfileGetRequest`):
```
Name  string  Key(0)  Display name; resolved custom-first then built-in, OrdinalIgnoreCase.
```

**Response** (`ProfileGetResponse`):
```
Success       bool     Key(0)  False when the name resolves to no file (nothing is ever created).
ErrorMessage  string?  Key(1)  Populated iff Success == false.
Name          string?  Key(2)  Resolved display name.
ProfileJson   string?  Key(3)  Raw stored file text, verbatim.
IsBuiltIn     bool     Key(4)  True iff resolved from the built-in dir with no custom shadow
                               (directory-derived — the JSON's own isBuiltIn field is untrusted).
HasBuiltIn          bool     Key(5)  A shipped style of this name exists (edited or not).
IsCustomizedBuiltIn bool     Key(6)  A shipped style the user has edited.
SqlPromptJson       string?  Key(7)  Spec 039 — the style as a SQL Prompt document with every option
                                     written out (its own document, the spec-031 import source, or
                                     the SQL Prompt reading of an AKML-model style).
IsSqlPromptStyle    bool     Key(8)  Spec 039 — the stored style already is a SQL Prompt style.
```

### `ProfileRename` (35) → `ProfileRenameResult` (135) — spec 033

Atomically renames a **custom** profile engine-side: rewrites `metadata.name` (+`modified`) via a raw JsonNode edit, writes the new file atomically, deletes the old one, and moves the `<name>.source.json` import sidecar. Built-in sources, and collisions with any custom or built-in name (OrdinalIgnoreCase), are rejected; case-only renames are allowed. **Never touches config.json** — after renaming the active style, the shell updates `Formatter.ActiveProfile` itself.

**Request** (`ProfileRenameRequest`):
```
OldName  string  Key(0)
NewName  string  Key(1)  Engine-side sanitized.
```

**Response** (`ProfileRenameResponse`):
```
Success       bool     Key(0)
ErrorMessage  string?  Key(1)
NewName       string?  Key(2)  Final (sanitized/trimmed) name actually persisted.
```

**Behavior fixes shipped with spec 033**: `ProfileDelete` (16) now returns `Success=false` when the named profile does not exist (it previously discarded the delete result and always reported success), and `ProfileSave` (15) rejects `ProfileJson` payloads over 1 MB (mirroring the import cap).

**Style and snippet errors (UI test 2026-12-29)**: `ErrorMessage` never holds a folder of the engine's computer; a file error names the file only. A style name longer than its file name can be is refused with "A style name can have up to 241 characters."

### `SessionSuppression` (36) → `SessionSuppressionResult` (136)

Adds, removes, clears or lists the rules suppressed for the current session — the "Disable RULE for this session" quick fix, and the Restore button on the Manage Code Analysis Rules dialog. Backed by `SessionSuppressionStore`, which lives only in engine memory; because the engine runs one process per shell instance, the scope is exactly the IDE session, and nothing is written to the script or to `config.json`.

`AnalysisEngine` applies it as a post-filter over the finished diagnostics rather than by dropping the rule from the run set, so no batch-cache invalidation is needed and lifting a suppression takes effect on the very next pass.

**Request** (`SessionSuppressionRequest`):
```
RuleId  string  Key(0)  Ignored by Clear and List.
Action  int     Key(1)  0=Add, 1=Remove, 2=Clear, 3=List. Defaults to List.
```

**Response** (`SessionSuppressionResponse`):
```
Success          bool      Key(0)
SuppressedRules  string[]  Key(1)  The full list after the change, sorted. Returned by every action.
Error            string?   Key(2)
```

Empty payloads are allowed and are treated as List. An unrecognised `Action` returns `Success=false` and changes nothing.

### `ProfileList` → `ProfileListResult`

**Request**: no payload required.

**Response** (`ProfileListResponse`):
```
Profiles  ProfileInfo[]
    Name         string
    Description  string
    Author       string
    IsBuiltIn    bool
    BasedOn      string?   Name of the parent profile this derives from
    Modified     string    ISO 8601 datetime string
    IsCustomizedBuiltIn  bool  Key(7)
    IsSqlPromptStyle     bool  Key(8)  Spec 039 — written in SQL Prompt's model
```

---

### `ProfileSave` → `ProfileSaveResult`

**Request** (`ProfileSaveRequest`):
```
Name         string   Key(0)  The style's name (the JSON's metadata.name is what is saved)
ProfileJson  string   Key(1)  Full JSON serialization of the FormattingProfile
Description  string?  Key(2)
BasedOn      string?  Key(3)
CreateOnly   bool     Key(4)  Spec 039 — the save creates a NEW style: the engine refuses a built-in's
                              name and a name already taken (file name or stored name, ignoring case
                              and surrounding spaces) instead of overwriting (ProfileManager.SaveNew).
                              False (an edit) overwrites, as before. Older engines ignore the key.
```

The stored name is trimmed, like the file name it is saved under.

**Response** (`ProfileSaveResponse`):
```
Success       bool
ErrorMessage  string?
```

---

### `ProfileDelete` → `ProfileDeleteResult`

**Request** (`ProfileDeleteRequest`):
```
Name  string   Profile name to delete (built-in profiles cannot be deleted)
```

**Response** (`ProfileDeleteResponse`):
```
Success       bool
ErrorMessage  string?
```

---

### `ProfileImport` → `ProfileImportResult`

**Request** (`ProfileImportRequest`):
```
SourceFormat       string    "sqlprompt" | "sqlpromptstylev2" | "akmlstyle" | "akml"
FileContent        byte[]    Raw file bytes (UTF-8; a leading BOM is tolerated)
TargetProfileName  string?   Override name for the imported profile
```

For the `"sqlprompt"` / `"sqlpromptstylev2"` formats the engine sniffs the content by its
first non-whitespace character (BOM-tolerant): `{` routes to the Redgate JSON style importer
(modern SQL Prompt 10.5+ one-file-per-style format, spec 031); `<` routes to the legacy XML
importer (AKML's spec-020 export shape). Anything else fails with a clear error.

**Failure semantics**: on any parse failure the response is `Success = false` and **nothing
is saved**. Importing under a built-in profile name also fails (`Success = false`, error
message mentions "built-in") — in every format (JSON, XML `.sqlpromptstylev2` and `.akmlstyle`),
whether or not the built-in has been edited: `ProfileSave` accepts a built-in's name (that is how a
built-in is edited), so an import landing on it would silently become an edit of the built-in.
`DuplicateProfile` likewise refuses a built-in's name or an existing style's name. When `TargetProfileName` is set it overrides the style's
internal `metadata.name` (JSON) or names the profile (XML, which has no internal name).
Successful JSON imports additionally preserve a verbatim `<name>.source.json` copy beside
the saved profile for lossless re-export.

**Spec 039**: a JSON import now saves a **SQL Prompt style** — the document is kept whole in the
profile's `sqlPrompt` object (id included) and formats with the SQL Prompt layout. Every SQL Prompt
option in the file is reported `mapped`; keys this build does not know are reported `unknown` and
kept in the style unchanged.

**Export (`ProfileExportSqlPrompt`, 29/129)**: when `DestinationPath` ends in `.json`, the engine
writes the style's SQL Prompt document (SQL Prompt's minimal form, UTF-8 without BOM) — for an
AKML-model style, its SQL Prompt reading. Any other extension writes the spec-020
`.sqlpromptstylev2` XML as before.

**Response** (`ProfileImportResponse`):
```
Success              bool
MappedOptionsCount   int      Number of options successfully mapped (-1 for native format)
UnmappedOptionsCount int      Number of options not mappable
UnmappedOptions      string[] Names of options that could not be mapped (legacy XML path)
ErrorMessage         string?
OptionReports        ProfileImportOptionReport[]?   Key(5) — per-option classification
                                                    (spec 031, JSON path; null from pre-031
                                                    engines and on the XML path)
    Path    string   Redgate option path, e.g. "lists.placeCommasBeforeItems"
    Value   string   The file's value for that option, as text
    Status  string   "mapped" | "mapped-pending-render" | "unsupported" | "unknown"
    Reason  string?  Why the option is not (fully) honoured; null for "mapped"
ProfileName          string?  Key(6) — final saved profile name (post TargetProfileName
                              override); null on failure or from pre-031 engines
```

---

## Snippet Messages

### `SnippetExpand` → `SnippetExpandResult`

**Request** (`SnippetExpandRequest`):
```
SessionId      string
Shortcode      string    e.g. "ssf", "cte"
ClipboardText  string?   Passed to $CLIPBOARD$ variable
SelectedText   string?   Passed to $SELECTION$ variable
SnippetId      string    (key 7) The snippet to expand, when the caller chose it from a list; empty = by Shortcode
```

Two snippets can share a shortcode. A request by `Shortcode` gives a personal one before a team or built-in one, and of
several personal ones the one whose file is named after the shortcode alone. A `SnippetId` that no longer exists is an
error, never another snippet. An engine from before key 7 ignores it and answers by `Shortcode`.

**Response** (`SnippetExpandResponse`):
```
Success       bool
ExpandedText  string
CursorOffset  int         Position for the caret after insertion
ErrorMessage  string?
Placeholders  PlaceholderInfo[]
    Name         string   Placeholder identifier
    DisplayName  string
    DefaultValue string
    Offset       int      Character offset in ExpandedText
    Length       int
```

---

### `SnippetList` → `SnippetListResult`

**Request** (`SnippetListRequest`):
```
Query           string?   Free-text search (searches shortcode, name, description, tags, body)
Context         string?   Clause context, e.g. "SELECT", "FROM" → filters by snippet context
HasSelection    bool      True when editor has selected text (shows surround-with snippets only)
SourceFilter    int       0=All, 1=Personal, 2=Team, 3=BuiltIn
CategoryFilter  string?   Filter by snippet category
Kind            int       Spec 042 (key 5): DatabaseKind of the snippets wanted, 0=SQL Server (default), 1=PostgreSQL
IncludeContent  bool      (key 6) Also send each snippet as JSON; the snippet managers edit that text, as it was written
```

A snippet file carries `metadata.dialect` (`sqlserver`, the default when absent, or `postgresql`). The list is cut to the requested
kind, and `SnippetExpand` uses the dialect of the session's kind, so a shortcode such as `sel` is never the other dialect's text.

**Response** (`SnippetListResponse`):
```
Snippets  SnippetInfo[]
    Id           string
    Shortcode    string
    Name         string
    Description  string
    Category     string
    Source       int      1=Personal, 2=Team, 3=BuiltIn
    SurroundsWith bool
    UsageCount   int
    Tags         string[]
    SnippetJson  string?  (key 10) The snippet itself, only with IncludeContent
```

---

### `SnippetSave` → `SnippetSaveResult`

**Request** (`SnippetSaveRequest`):
```
SnippetJson  string   JSON of the Snippet model (max 1 MB)
IsNew        bool     If true, sets Created timestamp; otherwise only sets Modified
```

The snippet id in the JSON says which snippet is saved (an empty id gets a new one). The file is
`{shortcode}.akmlsnippet`; when another snippet has that file, `{shortcode}.{id}.akmlsnippet`, so two snippets with one
shortcode are both kept. A file keeps its name while the shortcode stays; when the shortcode changes, the new file is
written and the old one deleted. `SnippetImport` never replaces another snippet; the same file imported twice stays one
snippet.

**Response** (`SnippetSaveResponse`):
```
Success       bool
ErrorMessage  string?
```

---

### `SnippetDelete` → `SnippetDeleteResult`

**Request** (`SnippetDeleteRequest`):
```
SnippetId  string   Snippet GUID (built-in snippets cannot be deleted)
```

**Response** (`SnippetDeleteResponse`):
```
Success       bool
ErrorMessage  string?
```

---

## Code Analysis Messages

### `RequestAnalyze` → `AnalysisResult`

**Request** (`CodeAnalysisRequest`):
```
SessionId     string
DocumentText  string   Full SQL text to analyze
FilePath      string?  Used to load per-project .casettings overrides
```

**Response** (`CodeAnalysisResponse`):
```
Issues  CodeIssueInfo[]
    RuleId        string     e.g. "PE001"
    Severity      int        0=Info, 1=Warning, 2=Error
    Message       string
    Line          int        1-based
    Column        int        1-based
    EndLine       int
    EndColumn     int
    RuleCategory  string     "Performance", "BestPractices", "Security", etc.
    FixActions    FixActionInfo[]
        Label       string
        FixType     int      0=None, 1=ReplaceRange, 2=InsertBefore, 3=InsertAfter
        Replacement string?
        StartOffset int
        EndOffset   int
```

**PostgreSQL (spec 042).** A request for a PostgreSQL session (`SessionId` names it) is answered by the PostgreSQL rule set in the same shape:
rule ids start with `PG` (`PGPE001`), the session's schema cache lets the schema-aware rules run, and a script that does not parse produces one
issue with rule id `PGSYN001` at the first error and no other issue. With `postgreSql.enabled` off, the answer is no issues. The T-SQL rules never
see PostgreSQL text. See [analysis-rules.md](analysis-rules.md#postgresql-rules-pg).

---

### `ListAnalysisRules` (33) → `ListAnalysisRulesResult` (133)

The catalog the Manage Rules window renders: one `AnalysisRuleInfoDto` per rule (`RuleId`, `Name`, `Category`, `DefaultSeverity`, `EffectiveSeverity`,
`Enabled`, `RequiresSchema`, `AutoFixable`, `Description`) with the enabled state and severity resolved from `config.json` and the nearest `.casettings`.

**Request** (`ListAnalysisRulesRequest`):
```
FileDirectory      string   Absolute directory of the active document; resolves .casettings (empty = global defaults)
IncludePostgreSql  bool     Key 1 (spec 042): also list the PostgreSQL rule set. False (the default) keeps the answer exactly the SQL Server rules.
```

**Response** adds, per rule: `Kind` (key 9: 0 SQL Server, 1 PostgreSQL) and `ReferenceUrl` (key 10: the PostgreSQL manual page; empty for SQL Server rules).
PostgreSQL rows are present only when the request asks and `postgreSql.enabled` is on.

---

### `AnalysisSettingsChanged` (notification, no response)

Signals that `.casettings` files have changed. Engine invalidates the settings loader cache and the AppSettings cache.

---

## Refactoring Messages

### `RequestRefactorPreview` → `RefactorPreviewResult`

**Request** (`RefactorPreviewRequest`):
```
SessionId        string
OperationType    string   "ExtractToProc" | "EncapsulateAsView" | "ExtractToCte" |
                          "ConvertTempTable" | "SafeRename" | "ParameterizeValues" |
                          "GenerateTests" | "DocumentProc"
SelectionStart   int
SelectionLength  int
Options          Dictionary<string,string>?   Operation-specific options
```

**Response** (`RefactorPreviewResponse`):
```
Success        bool
Changes        RefactorChangeInfo[]
    FilePath      string
    StartOffset   int
    EndOffset     int
    NewText       string
    Description   string
ErrorMessage   string?
Warnings       string[]?
```

---

### `RequestRefactorApply` → `RefactorApplyResult`

Applies the changes produced by a previous preview.

**Request** (`RefactorApplyRequest`):
```
SessionId  string
Changes    RefactorChangeInfo[]   Same changes returned from preview
```

**Response** (`RefactorApplyResponse`):
```
Success       bool
ErrorMessage  string?
```

---

## AI Messages

### `AiChat` (75) → `AiChatResult` (175)

Sends one chat-panel message (with the conversation history for multi-turn context) and returns
the assistant's reply plus optional code actions. The pair predates this reference; it is
documented at spec 037 because the response gained a key.

**Request** (`AiChatRequest`):
```
SessionId  string         Key(0)  Active editor session — binds the schema context
Message    string         Key(1)  The user's chat message
History    ChatTurnDto[]  Key(2)  Previous turns, oldest first
    Role     string  Key(0)  "user" | "assistant"
    Content  string  Key(1)
```

**Response** (`AiChatResponse`):
```
Success      bool              Key(0)
Response     string?           Key(1)  The assistant's reply text
CodeActions  CodeActionDto[]?  Key(2)  Optional actionable suggestions the user can apply
    Label      string  Key(0)  e.g. "Apply to Editor"
    ActionType string  Key(1)  "applyToEditor" | "copyToClipboard" | "runQuery"
    Code       string  Key(2)
ErrorMessage string?           Key(3)  Set when Success is false
TokensUsed   int               Key(4)
LatencyMs    int               Key(5)
AgentName    string?           Key(6)  Spec 037 (US3/US4, FR-042/FR-052): name of the agent that
                                     produced the answer — a fallback-chain agent's name, or the
                                     offline provider's display name when the fallback answered.
                                     Additive field: a peer that does not know key 6 ignores it,
                                     and a peer expecting it from an older engine deserializes
                                     null, so the shell renders no attribution rather than a
                                     guessed one.
AgentProvider string?          Key(7)  Spec 046 (FR-022, research R4): provider id of the agent that
                                     produced the answer ("gemini", "anthropic", …) — the resolved
                                     agent's, a fallback-chain agent's, or the offline provider's.
                                     The chat panels show "Name · Provider · model". Append-only:
                                     null from an older engine; the shell then shows the name only.
AgentModel   string?           Key(8)  Spec 046 (FR-022): that agent's model; the offline provider's
                                     configured model when it answered. Null when unknown or from
                                     an older engine.
```

### `AiProviderTest` (77) → `AiProviderTestResult` (177) — spec 036

Verifies an AI provider configuration (provider, model, endpoint, key) with a one-line test
prompt, so the Options dialog can validate a configuration before the user saves it. The pair
existed engine-side since the AI feature landed but had no caller; spec 036 (US2, FR-009)
wired it to the "Test connection" button on the AI Assistance page. The full caller contract is
`specs/036-kimi-chat-updater-fixes/contracts/ai-provider-test.md`.

**Request** (`AiProviderTestRequest`):
```
Provider   string   Canonical provider id (anthropic | openai | azure | gemini | kimi |
                    ollama | lmstudio | custom) — normalise through AiProviderIds first
ApiKey     string   The key as the field holds it (dpapi:-wrapped or plaintext — the engine
                    runs it through the KeyDecryptor hook, which passes plaintext through)
Endpoint   string?  Optional; required for azure, defaulted for kimi/ollama
Model      string   Required
ServiceName string? The name to call the service in the answer ("Groq"). Without it (an older
                    shell) a custom agent is named from its endpoint, and any other provider
                    by its id
```

**Response** (`AiProviderTestResponse`):
```
Success          bool
ModelName        string?   Echo of the tested model
ProviderVersion  string?   Echo of the provider
ErrorMessage     string?   Set when Success is false — one of the five FR-014 causes
                           (missing/invalid key, unknown model, unreachable endpoint,
                           quota/rate-limit, timeout); never a raw provider payload
LatencyMs        int
```

Caller obligations: test the dialog's CURRENT field values (not saved settings); use
`AiIpcTimeouts.ForAiRequestMs` for the wait budget; never log the key; "engine not connected"
is a distinct pre-IPC outcome. The other AI messages (70–74, 76, 78 / 170–174, 176, 178–179) are
implemented but not yet documented in this reference.

---

## Error Response

Any request may receive an `Error` response (type 106) if an unhandled exception occurs:

```
ErrorInfo
    Code     int      Always -1
    Message  string   Exception message
```

---

## Example Exchange

```
Shell sends:
  RpcMessage {
    MessageType: 3 (RequestCompletion),
    RequestId: 42,
    Payload: MessagePack({ SessionId: "abc", CursorOffset: 150, TriggerChar: "." })
  }

Engine replies:
  RpcMessage {
    MessageType: 101 (CompletionResult),
    RequestId: 42,
    Payload: MessagePack({ Items: [...] })
  }
```

---

## Spec 021 — Web Edition Bridge Messages

Spec 021 (web edition) adds two message-type pairs the browser uses on the WebSocket bridge. Both pairs are MessagePack-typed like everything else and are also transport-agnostic — they work over named pipes too, but the IDE plugins do not currently send them.

### Handshake (200 / 201) — `contracts/rpc-handshake.md`

First MessagePack frame on every freshly opened WebSocket. Validates the protocol-version range, optional pairing PIN or bearer token, and returns the engine's advertised capability list.

```
HandshakeRequest (Shell→Engine, type 200)
    PairingPin           string?    One-time PIN for first-time LAN pairing. Mutually exclusive with BearerToken.
    BearerToken          string?    Long-lived bearer token from a prior successful pairing.
    WebVersion           string     Web-edition version (semver).
    ProtocolVersionMax   int        Highest protocol version the client supports.
    ProtocolVersionMin   int        Lowest protocol version the client supports.
    BrowserLabel         string?    Human-readable identifier of the browser (shown in the engine's Pairing UI).
    ClientInstanceId     string?    (key 6, spec 043 follow-up, review; session.copy.v2) a random id the web page makes once (16-64
                                    characters of letters, digits, '-' and '_') and sends on every handshake, held in the page's
                                    memory only. When the handshake is accepted (and only then) the engine records it on the
                                    connection: requests on it come from that page, also over the new socket a page opens after a
                                    link drop. A session's password is copied only into a request from the page that connected the
                                    session. A socket keeps the first id it adopted; one that sends none (an older client) or an id
                                    of another shape is its own page, as before. An engine that advertises session.copy.v1 but not
                                    session.copy.v2 (1.26.1022.0927, 1.26.1022.1042) ignores the key: there the copy origin is the
                                    socket, so a copy does not survive a reconnect. In Team mode the id also tells a page that
                                    connects again by itself, which does not keep an idle session (see AccountNotice, 277).

HandshakeResponse (Engine→Shell, type 201)
    Status                     string    One of: "ok" | "pin_invalid" | "pin_required" | "protocol_mismatch" | "server_busy".
    EngineVersion              string    Engine semver.
    ChosenProtocolVersion      int       Always within the intersection of client min/max and engine min/max.
    EngineCapabilities         string[]  Stable capability identifiers (see "Capabilities" below).
    NewBearerToken             string?   Set ONLY on a successful PairingPin handshake. The browser stores it (wrapped) and uses it on future connections.
    ServerCanonicalIdentity    string?   The engine's canonical identity for any SQL Server currently selected by this session — used as the schema-cache key. Null if engine has no DB connection.
    ErrorMessage               string?   Human-readable detail on error; null on success.
    ServerTlsThumbprint        string?   (key 7) LAN-mode certificate thumbprint for pinning.
    HostKind                   string?   (key 8, spec 041) "ide" (started by SSMS over the pipe, runs as the signed-in user),
                                         "service" (the Windows service) or "console" (an interactive --web); null from older
                                         engines. The web calls the engine's styles "Shared with SSMS" only for "ide".
    RunsAs                     string?   (key 9, spec 041) the account the engine runs as; shown on hover and in Diagnostics.
    InstanceId                 string?   (key 13) on an accepted handshake: a value the engine takes when it starts. Another value on a
                                         reconnect means that the engine was restarted and forgot the page's sessions (the page
                                         connects them again); the same one that only the link was down. Null from older engines.
```

#### Capabilities (current advertised list)

The engine advertises a list of stable capability identifiers in `EngineCapabilities`. The browser tracks them and renders an inline "feature requires engine ≥ X" notice (NOT a full-page blocker) when a feature's required capability is missing.

| ID | Constant | Meaning |
|----|----------|---------|
| `core.format.v1` | `Capabilities.CoreFormatV1` | Formatter pipeline available (always present). |
| `core.analysis.v1` | `Capabilities.CoreAnalysisV1` | Analyser rules available (always present). |
| `schema.v2` | `Capabilities.SchemaV2` | Live schema and IntelliSense (M3). |
| `schema.cache.v1` | `Capabilities.SchemaCacheV1` | Schema-cache identity protocol — engine reports `ServerCanonicalIdentity` and serves `SchemaIdentifyRequest` (M5). |
| `snippets.write` (planned) | `Capabilities.SnippetsWrite` | Snippet save/delete via the bridge. Added when T115 lands. |
| `styles.sqlprompt.v1` | `Capabilities.StylesSqlPromptV1` | Spec 039 — SQL Prompt styles via the bridge: `ProfileList` / `ProfileGet` (with `SqlPromptJson`) / `ProfileSave` / `ProfileDelete` / `ProfileRename` / `ProfileReset`. The web edition stores styles on the engine (the styles SSMS uses) when this is advertised. |
| `refactoring.heavy` (planned) | `Capabilities.RefactoringHeavy` | Heavyweight schema-aware refactorings. Added when T117 lands. |
| `ai.text-to-sql.v1` (reserved) | `Capabilities.AiTextToSqlV1` | AI Text-to-SQL via the bridge. AI invocation in the web edition normally goes direct-to-provider (FR-030); this capability covers any engine-hosted helpers a future M6 design adds. |
| `diagnostics.engine-log-tail.v1` (planned) | `Capabilities.DiagnosticsEngineLogTailV1` | Engine log-tail request used by the diagnostics export bundle. |
| `session.database.v1` | `Capabilities.SessionDatabaseV1` | Spec 041 — the database selector: `ListDatabasesRequest.SessionId` (key 1), `ChangeDatabase` (217 → 218) and `ExecuteQueryResult.CurrentDatabase` (key 12). |
| `session.disconnect.v1` | `Capabilities.SessionDisconnectV1` | `SessionDisconnect` (225 → 226): the web edition's Disconnect rolls back the session's open transaction and closes its connection before it reports success. |
| `pairing.manage.v1` | `Capabilities.PairingManageV1` | Spec 047 — the browsers paired with this engine: `PairingListRequest` (227 → 228) and `PairingRevokeRequest` (229 → 230), served on the web bridge only (Settings › Connections › Paired browsers). |
| `credentials.sqlserver.v1` | `Capabilities.CredentialsSqlServerV1` | Spec 043 follow-up: a SQL Server login's password may be remembered on the engine (`TestSqlConnectionRequest` key 3 `RememberPassword`, saved once the server accepted it) and asked about or forgotten with `CredentialRequest` `Kind` 0. Still advertised next to v2 (older web clients look for it). The engines that advertise only v1 (1.26.1022.0927, 1.26.1022.1042) registered the `CredentialRequest` handler only when `postgreSql.enabled` was true: with PostgreSQL switched off, a SQL Server `Has` or forget sent to one gets **no reply**, so a client must wait with a timeout and treat the answer as unknown (it is answered whatever the switch says only from `credentials.sqlserver.v2`). Those engines also send no `TestSqlConnectionResponse.Remembered`, ignore `CredentialRequest` key 5, and saved every web password under `mssql-web://{data source}` whatever `TrustServerCertificate` said (see `CredentialRequest` below). |
| `credentials.sqlserver.v2` | `Capabilities.CredentialsSqlServerV2` | Spec 043 follow-up (review): `TestSqlConnectionResponse` key 4 `Remembered` is sent — true only when the password was asked to be remembered and is now in the engine's store (false when the store could not write or encrypt it; an accepted login is never reported as failed because of the store). A client must not read a missing key 4 from an engine without v2 as "not remembered". The remembered password is bound to a plain SQL login on an encrypted connection and to the certificate checking it was given with (`mssql-web://` / `mssql-web-trust://`, see `CredentialRequest` below), and a forget the store could not read or write is answered `Ok = false`. `CredentialRequest` (221) is registered whatever `postgreSql.enabled` says, and a SQL Server `Has` honours key 5 `TrustServerCertificate` (review, round 3): yes only for a password a connection with that choice would be given. |
| `session.copy.v1` | `Capabilities.SessionCopyV1` | Spec 043 follow-up: `ConnectionInfo` key 7 and `TestSqlConnectionRequest` key 2 `CopyPasswordFromSessionId` — a new query tab sends its connection without a password and names the tab it was opened from; the engine copies that session's password for the same server, login, encryption and certificate checking (`SessionPasswordCopy`), never from an SSMS session or another browser's. Still advertised next to v2 (older web clients look for it). The engines that advertise only v1 take the copy origin from the WebSocket connection (so a copy does not survive a reconnect), ignore `ListDatabasesRequest` key 3 and `HandshakeRequest` key 6, and do not send `postgresql.login-failed`. A web SQL login that still has no password is answered `dialect.password-required` by the engine without contacting the server; a refused SQL Server login carries `sqlserver.login-failed` (18456). |
| `session.copy.v2` | `Capabilities.SessionCopyV2` | Spec 043 follow-up (review): the copy source is honoured on `ListDatabasesRequest` key 3 too, and the copy origin is the web page (`HandshakeRequest` key 6 `ClientInstanceId`; the socket for a client that sends none), so a copy survives the page's reconnect after a link drop. The source session must be connected and connected by the same page, and for SQL Server the request must be a plain SQL login (encrypted, SQL authentication, no failover partner, certificate host name, certificate file or SPN of its own) with the same server, login, encryption, certificate checking and authentication as the source (`SessionPasswordCopy`, `BridgeSqlSecurity`). The typed password, else the copy, else the remembered password is used, decided in one place for `ConnectionChanged`, `TestSqlConnection` and `ListDatabases` (`BridgeSqlPassword`). A `ConnectionChanged` that cannot be given a password moves the session to the request's target with no connection (the next run answers "no connection"; its kind, database and schema are the new target's, and nothing can be copied from it), never leaves it on its previous server. A refused PostgreSQL password carries `postgresql.login-failed` (28P01). |
| `execute.v2` | `Capabilities.ExecuteV2` | Spec 041 — scripts split on GO and keep running after a failing batch; the execute reply carries structured messages, batches, the completion time and the omitted-message count (keys 8–11), sets carry their batch (key 11), and `ExecuteParse` (219 → 220) is understood. |

### SchemaIdentify (202 / 203) — `contracts/schema-cache-shape.md`

Used by the browser to resolve the canonical `(serverCanonicalIdentity, databaseName)` pair that keys its IndexedDB schema cache. The pair is stable across host-string variations: two distinct DNS aliases pointing at the same SQL Server resolve to the same identity, so they share one cache entry.

```
SchemaIdentifyRequest (Shell→Engine, type 202)
    SessionId                  string    The session whose connection we are identifying.

SchemaIdentifyResponse (Engine→Shell, type 203)
    SessionId                  string    Echoed from the request.
    ServerCanonicalIdentity    string    Stable identifier for the SQL Server instance (resolved from @@SERVERNAME → SERVERPROPERTY('ServerName')). Empty when no live connection.
    DatabaseName               string    Current database name on the session. Empty when no live connection.
    HasConnection              bool      True only when the engine successfully resolved an identity. Browser MUST NOT cache against a response where this is false.
    ErrorMessage               string?   Human-readable detail when HasConnection is false (e.g. "Engine has no live connection for this session.").
```

The handshake's `ServerCanonicalIdentity` covers the single-DB case (engine has exactly one connection); `SchemaIdentify` covers the multi-session case where the browser needs to resolve identity per `SessionId`.

## Query Execution (212–216, 219/220) — web edition

Spec 030 added query execution with inline editing for the web edition; spec 041 made a script run as SSMS
runs it (`specs/041-web-ssms-ux-parity/contracts/ipc.md`). Every DTO is MessagePack with contiguous
`[Key(n)]` and **append-only** keys: an older web bundle ignores the trailing keys, and a newer bundle on an
older engine sees them at their defaults (empty arrays, 0, null) and falls back to the legacy fields.

### `ExecuteQuery` (212) → `ExecuteQueryResult` (213)

Runs the script on the session's persistent connection (temp tables, `SET` options and `USE` persist between
runs). The engine clamps the caps (rows ≤ 100,000, timeout ≤ 600 s) and always answers — never null.

```
ExecuteQueryRequest (type 212; also the payload of 219)
    0  SessionId              string    The web session (ISqlConnectionService.SessionId).
    1  Sql                    string    The script (the selection, or the whole document).
    2  MaxRows                int       Rows kept per result set (default 1,000).
    3  CommandTimeoutSeconds  int       Per command (default 30).
    4  QueryId                string    App-level id ExecuteCancel refers to.
    5  IncludeProvenance      bool      Read base-table provenance (KeyInfo) so a set can be edited.

ExecuteQueryResult (type 213; also the payload of 220)
    0  QueryId                string
    1  Status                 int       ExecuteStatus: 0 Ok · 1 Error · 2 Cancelled · 3 TimedOut · 4 NoConnection ·
                                        5 Skipped · 6 Disconnected (client-only, but see ApplyChanges) · 7 NoReply (client-only).
                                        Ok when no batch reported an error; Error when any did (the script still ran
                                        on); TimedOut / Cancelled when the script stopped for that reason.
    2  ErrorMessage           string?   The first error's text.
    3  ResultSets             ExecuteResultSet[]   Always returned, also when a later batch failed.
    4  Messages               string[]  Every message worded as SSMS words it: "Msg 208, Level 16, State 1, Line 4"
                                        + newline + text ("Procedure p, " before "Line" when set); "(N rows
                                        affected)"; "(N rows returned; more exist)" for a capped set; PRINT text;
                                        engine lines. Kept for older bundles; MessageDetails carries the same.
    5  ElapsedMs              long      The whole script.
    6  TotalRowsAffected      int       Sum of the DML row counts; -1 when none.
    7  ConnectionWasReset     bool      The connection had broken and was reopened (temp tables and SET state lost).
    8  MessageDetails         ExecuteMessageDto[]  execute.v2 — every message in stream order.
    9  Batches                ExecuteBatchDto[]    execute.v2 — one per batch (a GO n loop is one entry).
    10 CompletedAtUnixMs      long      execute.v2 — end of the script, UTC Unix ms; 0 from older engines.
    11 MessagesOmitted        int       execute.v2 — messages dropped beyond 10,000 (one System line says so).
    12 CurrentDatabase        string?   session.database.v1 — the connection's database after the script.
    13 TransactionState       int       dialect.postgresql.v1 — after the script: 0 None, 1 Open, 2 Aborted; always 0 for SQL Server.
    14 SchemaChanged          bool      dialect.postgresql.v1 — the engine started reloading its catalog after this run (a
                                        statement changed it, and the change is visible: outside a transaction, or the
                                        transaction has ended). A client that shows the schema refetches it when true.
    15 ConnectionStamp        string?   The session's connection after the run (server, login, database, kind, engine)
                                        as an opaque HMAC under the engine's own key; sent back with edits
                                        (ApplyChangesRequest key 6). Null from older engines.
    16 StoppedReason          string?   With Status Cancelled: why the engine stopped the run itself (its connection was taken
                                        away, changed or closed), for example "Your access to Sales was removed.". Null
                                        when the user cancelled it, and from older engines.

ExecuteResultSet
    0  ColumnNames            string[]
    1  ColumnSqlTypes         string[]  The DECLARED type: nvarchar(50), nvarchar(max), decimal(10,2), datetime2(3),
                                        time(0); bare for int, date, money, uniqueidentifier, hierarchyid, geography
                                        and geometry; database.schema.type for a CLR type of a database. Older engines
                                        send bare names; SqlTypeName.Parse reads both.
    2  ClrTypeHints           int[]     ClrTypeHint per column (how to parse the text back).
    3  Rows                   string?[][]  Round-trip text (ISO-8601 "o" dates, TimeSpan "c", Base64 binary,
                                        invariant numbers); null = SQL NULL; very large values are sent as
                                        "[text N chars]" / "[binary N bytes]". A CLR type (hierarchyid, geography,
                                        geometry, one of the database) is its bytes, Base64 with the Binary hint.
    4  Truncated              bool      The row cap or the reply budget stopped the set.
    5  RowsOmitted            int
    6  Provenance             ColumnProvenanceDto[]  Base column, key, identity, read-only, nullability,
                                        provider type, size, precision and scale (null when not applicable —
                                        SqlClient's 255 sentinel is never sent, so Apply never binds it).
    7  IsEditable             bool      One base table with a key.
    8  BaseSchema / 9 BaseTable / 10 BaseCatalog   string?   BaseCatalog is the database the set was read
                                        from when the name was two-part (a script's USE can move between sets),
                                        so Apply writes where the rows came from.
    11 BatchIndex             int       execute.v2 — the batch that produced the set.
    12 ReadOnlyReason         string?   Spec 042 (PostgreSQL) — why IsEditable is false when provenance was asked for: not a
                                        table, more than one table, a view, no primary key, a column twice, part of
                                        the key missing. Null for SQL Server and for an editable set.
    13 DefaultsKnown          bool      Every column's HasDefault is known (see Apply below).
    14 CutBySize              bool      With Truncated: the reply budget stopped the set, so a higher MaxRows brings no
                                        more rows. False for a set cut at MaxRows and from an older engine.

ExecuteMessageDto (execute.v2)
    0 Kind (0 Info · 1 RowCount · 2 Error · 3 System) · 1 Text · 2 BatchIndex · 3 Number (0 for PRINT) ·
    4 Severity · 5 State · 6 Line (batch-relative, 0 = none) · 7 Procedure? · 8 ResultSetIndex (-1 = none) ·
    9 RowCount (-1 = none)

ExecuteBatchDto (execute.v2)
    0 Index · 1 StartLine (1-based line of the submitted SQL where the batch starts; the batch is sent
    verbatim, so the server's line 1 is this line) · 2 StartOffset · 3 EndOffset · 4 Status · 5 ElapsedMs ·
    6 RepeatCount (≥ 1, at most 10,000) · 7 ErrorCount
```

How a script runs (execute.v2):

- **Batches** — split on `GO` by ScriptDom's lexer (`TsqlParserService.SplitBatches`): a `GO` at the start of
  a line, never inside a string, a comment or `[GO]`. `GO n` runs the batch n times ("Beginning execution
  loop" … "Batch execution completed n times."). Anything else on a GO line (`GO SELECT 2`, `GO;`, `GO 0`)
  refuses the whole script with one error and runs nothing; so does a script of more than 20,000 batches.
- **Per batch** — its own command and timeout. `CommandBehavior.KeyInfo` (for provenance) only when the batch
  selects something and does not start with `CREATE`/`ALTER`/`CREATE OR ALTER` of a procedure, view,
  function, trigger, schema, default or rule (KeyInfo's `SET NO_BROWSETABLE ON` prefix would break those).
- **Script time limit** — the whole script, start to last row, may run the command timeout once for each
  command it runs (each batch × its `GO n`), at most one hour (`ExecuteLimits.ScriptTimeLimit`, shared with
  the web, which waits for the reply that long plus 15 s). Reaching it stops the script as `TimedOut` with an
  error saying so ("The script was stopped after 60 seconds, its time limit: 30 seconds for each of its 2 commands. Raise
  the timeout in the toolbar to give it more time."); one command that reaches its timeout is told alike. The limit is
  there because the engine connection serves one request at a time, so an endless script would hold up completion,
  schema refresh and Cancel.
- **Errors** — severity ≤ 16 arrive as info messages for the duration of the execute
  (`FireInfoMessageEventOnUserErrors`, restored afterwards) and the reader carries on, so the sets before and
  after an error are kept; a failing batch does not stop the script. A closed connection (severity ≥ 20)
  skips the remaining batches ("The remaining N batch(es) did not run because the connection was closed.");
  a timeout or a cancellation stops the script and the remaining batches are `Skipped`.
- **Counts** — one `RowCount` message per statement (`StatementCompleted`; none under `SET NOCOUNT ON`); a
  SELECT's count names its set.
- **Budget** — one 15 MB budget for the batches, sets and messages of the reply (a message's text is counted
  twice; the batches are charged up front); at most 10,000 messages and 1,000 sets. A set past the cap is
  drained and its count is still a SELECT's, never DML. An error is never lost to a cap: it always sets
  `Status` and `ErrorMessage`, and up to 100 errors past the caps are kept, from a 256 KB reserve above the
  budget, so the reply stays under the 16 MB frame.

### `ExecuteCancel` (214) — notification

`ExecuteCancelRequest { 0 SessionId, 1 QueryId }`. Stops the execute with that id wherever it is: queued behind
another on the session's connection, waiting for the connection to open, or running — the server is asked to stop
the running statement, and the batches after it do not run. Spec 043: the WebSocket transport reads a notification
while that browser's requests run (R3), and the execute registers its cancel handle as soon as it is read.

### `ApplyChanges` (215) → `ApplyChangesResult` (216)

Writes a result set's pending edits (parameterized UPDATE / INSERT / DELETE, each keyed by the fetched key
values) in one transaction on the same persistent connection. Any failed edit rolls the whole batch back; the
failed edit carries the error and every other edit the note "Rolled back — edit N failed.". `Status`,
`ErrorMessage`, `Results` (`CrudEditResult { Index, Ok, Error, RowsAffected, NewIdentity, Row, Column }`),
`ConnectionWasReset` and `OtherConnection` (key 4; UI test 2026-12-29, GR-7): the batch was refused because the rows came from another
connection than the session has now, so a retry cannot succeed and the page locks the result until the query runs again.

Spec 042 adds, append-only, for a PostgreSQL session: `ApplyChangesRequest.ReturnColumns` (key 5, the set's
base columns in result order) and `CrudCellDto.TypeName` (key 6, the column's type as the server prints it, which the write casts
to), and `CrudEditResult.Row` (key 5, the written row as the server stored it, in `ReturnColumns` order, from `RETURNING`; null for
a delete).

`CrudEditDto.OriginalCells` (key 3; spec 048 live QA cycle 2, H3) carries, for an UPDATE, the values the grid fetched for the
columns in `SetCells`. The engine adds them to the WHERE (SQL Server `[c] = @oN` or `IS NULL`; text of every type is
compared by its UTF-16 bytes, so a change of letter case or of a space at the end counts; image as `varbinary(max)`, datetime
against a datetime parameter; a value sent only as its size, `[text N chars]` or `[binary N bytes]`, compares that size. A
non-NULL xml, json, vector, sql_variant or CLR value cannot stand in a WHERE: the engine reads it again in the same transaction, under an update lock, and compares the text the grid shows. The declared type in `CrudCellDto.TypeName` decides
this, because `ProviderType` is read off the CLR type: UI test 2026-12-29, GR-3, GR-5, GR-11. PostgreSQL
`c IS NOT DISTINCT FROM $n::type`; json, xml, jsonpath and the geometric types, which have no equality, compare the text the
server prints: `c IS NOT NULL AND pg_catalog.format('%s', c) = $n::text`). An UPDATE that then finds another value or touches no
row fails with `CrudTexts.RowChanged` ("This row was changed or deleted by someone else since you loaded it…")
instead of overwriting another user's change. Null (an older web bundle) checks the key only.

A SQL Server `sql_variant` cell keeps the type of its value (UI test 2026-12-29, FS-6; `VariantTypes`). In the same transaction the engine
reads `SQL_VARIANT_PROPERTY` of the row, under an update lock, takes the text as the grid takes one for a column of that type,
and writes `CONVERT(numeric(5,2), @pN)`, for a text in its collation. Length, precision and scale belong to the
value there and not to the column (the literal `1.5` is a `numeric(2,1)`): they stay, and grow when the new value needs more, up to the
8,000 bytes and 38 digits a `sql_variant` holds. A text that is no value of the type or out of its range, or that has characters
the `varchar` or `char` cannot store in its collation (they would be written as question marks or as other letters), is refused for that cell
(`CrudEditResult.Column`) and names the type. A cell that was NULL and a new row have no type to keep and are written as text.

A text with letters outside ASCII for a `varchar`, `char` or `text` column is checked before an UPDATE and an INSERT (RT-25;
`VarcharLetters`): the collation of the column comes from `sys.columns`, and a text that it would not store letter for letter is
refused for that cell. SQL Server itself writes question marks or other letters and reports a success.

A new value that still holds the size text of the cell it replaces (`[text 70000 chars]!`) is refused for that cell with
`CrudTexts.OnlyTheSize`, because the grid never had the value itself (GR-11). A whole new value, an empty text and NULL are saved.
The size text is one only in a column that can hold a value that long (`EngineCutIndicator.IsOnlyTheSize`, 65,536 and more): in an
`nvarchar(50)` the words `[text 70000 chars]` are the stored value and are edited as such. In a `(max)` column they cannot be told apart
and count as a size.

A cell of a CLR type (`ProviderType` 29, Udt; UI test 2026-12-29, PO-1) is written from its bytes. SQL Server stores any bytes in a
hierarchyid column, so those pass through the type's text form, which refuses bytes that are no value; bytes SQL Server cannot read
(error 6522) come back as `CrudTexts.InvalidClrValue` with the column. For a CLR type of the database only NULL is written
(`CrudTexts.TypeOfTheDatabase`).

`CrudEditResult.Column` (key 6; UI scan 2026-11-03, W3) names the base column of the cell the failed edit stumbled on, when the
engine knows it: on SQL Server the cell whose text could not be converted to its column's type (`SqlScalarEncoder.Decode` threw a
`FormatException` or `OverflowException` — `CrudCellException`), on PostgreSQL the column the server named (`PostgresException.ColumnName`,
set for a NOT NULL violation; an invalid-input-syntax error names none). Null otherwise, and from older engines. The grid composes
"Row 3, amount: message" from the failed edit's `Index` (its row, numbered as displayed; "New row 2" for an insert) and this column —
or, when it is null, the one cell the edit set — and shows that cell as invalid without blocking a second Apply; with no column to
name it says "Row 3: message". Values the browser can judge itself (numbers, bit / boolean, the date and time kinds, uniqueidentifier /
uuid, binary) never reach the engine: the grid marks them invalid on commit (`SqlValueDisplay.InvalidReason`) and blocks Apply.

`ApplyChangesRequest.ConnectionStamp` (key 6) is the `ExecuteQueryResult.ConnectionStamp` of the run the rows came from. When it is
set and is not the stamp of the session's current connection — another server, login, database or kind, or another engine —
the engine refuses the whole batch (`Status` Error, `OtherConnection` true, nothing written), so rows read on one connection are never written through the
next one with the same table and key names. An empty stamp (an older web bundle) is not checked. The key is kept in
`connection-stamp.key` of the engine's data folder, protected for its Windows account, so a stamp still matches after the engine
restarted and the tab is back on the same connection (UI test 2026-12-29, GR-7); before that every restart refused the pending edits.
The connection string is compared by what it means, not by how it is written: a change of database rewrites it (other names for the same
keywords, another order), and coming back to the first database gives the first stamp again.

An Apply that comes back `NoConnection` was not run: the web page opens the tab's connection again and sends the same edits once more.
Before edits go to another connection than the rows were read on, the page asks (SQL Server: the engine does not say whether a transaction
was open, and one that was open is rolled back with the values the grid shows); rows known to be read in a PostgreSQL transaction that was
rolled back are locked. An Apply the browser could not send is `NoConnection` too, with its own words, and the tab's connection is left
alone: the engine may still hold it.
When the link drops after the edits were sent there is no reply: the page says that they may have been saved, and the result takes no
more edits until the query is run again (GR-6). The engine answers `Status` 6 (Disconnected) for the same case one step further on:
the database connection dropped during the commit. The audit log records that run of `grid.applied` as `unknown`, not as failed.

`ColumnProvenanceDto.HasDefault` (key 12) says the column has a default. The grid leaves an unset cell of a new row out of the INSERT
(an explicit NULL is still sent), so the default applies; a new row with no cell set is written as `INSERT ... DEFAULT VALUES`.
`ExecuteResultSet.DefaultsKnown` (key 13) says the engine read the table's columns, so `HasDefault` is reliable. When it is false (an
older engine, a SQL Server schema whose columns have not loaded, a table created in the same script) the grid does not assume "no
default": an unset NOT NULL cell is left to the server, which fills it in or refuses the row.

On SQL Server an INSERT returns the stored row too when `ReturnColumns` is set (review round 3, REV-06 / REV-09). Once per Apply
the engine reads the target table's enabled triggers and a read-back key — the primary key, else the narrowest unfiltered unique
index, else the identity column — from the catalog views of the **table's own database** (`[catalog].sys.triggers`, `sys.indexes`,
`sys.columns`), never the session's: a three-part name in another database has its own metadata. Each insert then writes its key
`OUTPUT INSERTED.<key> INTO @akml_k` (allowed with triggers), takes `SCOPE_IDENTITY()` into an output parameter and selects
`ReturnColumns` from the table by that key, after the triggers ran; the table variable declares each key column with its own type
and collation (`InsertReadBack`). `CrudEditResult.Row` is the one row that select found — identity, defaults, server-generated keys,
computed values and what a trigger changed — and `NewIdentity` is still set. A table without a usable key and without enabled
triggers returns the row from a plain `OUTPUT INSERTED.<columns>`. `Row` is null when the stored row cannot be named: no key and a
trigger, any enabled INSTEAD OF INSERT trigger, or a trigger that changed the key. An INSTEAD OF INSERT trigger may discard or
reroute the write while its attempted key matches an existing row, so key-based read-back is deliberately disabled for it.
The grid then shows the typed cells and the
identity, marks the rest "not read back", and refuses edits and deletes of that row until the query runs again (it never re-runs a
batch for it). Unconfirmed-row markers belong to the result object's lifetime and survive grid recreation; a new query result
clears them. The UI recommends checking with a SELECT query, rather than repeating the original batch's side effects.
Copy and export do not emit unconfirmed rows as if their missing values were SQL NULL; confirmed rows remain copyable.
Everything stays in the Apply's one transaction with parameterized values.

On PostgreSQL the batch runs in one transaction (`BEGIN` ... `COMMIT`), or under a savepoint inside the user's open
transaction, which is joined and left open; an aborted transaction is refused with a message to roll back. Every edit must touch
exactly one row.

### `ListDatabases` (94) → `ListDatabasesResult` (194) — `SessionId`

`ListDatabasesRequest { 0 ConnectionString, 1 SessionId, 2 Kind, 3 CopyPasswordFromSessionId }`. Spec 041 (session.database.v1): with `SessionId` set
and `ConnectionString` empty, the engine lists the databases of the session's server with the connection string
it already holds (the browser never resends a password); alias resolution and the bridge target guard run as
for any other request; an unknown or disconnected session gets `Ok = false` with an error.

Key 3 (spec 043 follow-up, review, session.copy.v2): the list a new tab's Connect to database dialog asks for before any password is
typed takes the password of the tab it was opened from, under the same rules as `ConnectionInfo.CopyPasswordFromSessionId`, then the
remembered one; with neither, a web SQL login is answered `Ok = false`, `ErrorCode` `dialect.password-required`, without contacting the
server. PostgreSQL takes the copy too, after its target guard and before its remembered-password lookup. An engine that advertises
session.copy.v1 but not session.copy.v2 (1.26.1022.0927, 1.26.1022.1042) ignores key 3: it fills in only a password remembered under
`mssql-web://{data source}`, and a web SQL login without one is answered `dialect.password-required` there too (it never opens a
connection with an empty password). So a client relies on key 3 only with session.copy.v2, and on an older engine asks for the password.

### `ChangeDatabase` (217) → `ChangeDatabaseResult` (218) — session.database.v1

`ChangeDatabaseRequest { 0 SessionId, 1 DatabaseName }` → `ChangeDatabaseResponse { 0 Ok, 1 DatabaseName,
2 ErrorMessage, 3 ConnectionWasReset }`. The toolbar's database selector: the name is refused when it is blank, longer than 128 characters or holds
control characters, and is used exactly as listed (no trimming). Any other character is legal and safe: the
connection-string builder quotes the value and `ChangeDatabase` brackets the identifier. The session's connection string is pointed at it and judged by the bridge
guard; then, under the session gate, the persistent connection (opened first if it never was) runs the
synchronous `SqlConnection.ChangeDatabase` — the same physical connection, so #temp tables and SET options
survive. The session is re-keyed to the new database (`SessionManager.SetDatabase`, no dispose) and its schema
cache is created and populated (Phase A, then B) under a claimed populate. A script's `USE` re-keys the session
the same way after the execute (`ExecuteQueryResult.CurrentDatabase`).

### `ExecuteParse` (219) → `ExecuteParseResult` (220) — execute.v2

The same request and reply classes as `ExecuteQuery`. Under the session gate: `SET PARSEONLY ON` as its own
command, each batch once (results ignored, no row counts), then `SET PARSEONLY OFF` — if that fails the
connection is closed so the next execute reopens it and reports `ConnectionWasReset`. `Status` Ok means the
server found no syntax error ("Commands completed successfully."); errors carry batch-relative lines like an
execute's. Sent only when the engine advertises `execute.v2`: an engine that does not know 219 gives no reply.

### `SessionDisconnect` (225) → `SessionDisconnectResult` (226) — session.disconnect.v1

`SessionDisconnectRequest { 0 SessionId, 1 Release }` → `SessionDisconnectResponse { 0 Ok, 1 ErrorMessage, 2 RolledBack }`. The session forgets
its connection first (requests answer "no connection" until the next `ConnectionChanged`; the document is kept), then the persistent
connection is closed: queued executes are cancelled, a running command may finish within 15 s, an open transaction is rolled back —
never committed — and the physical connection is disposed. `RolledBack` says a transaction was open. `Ok = false` means a command was
still running after the wait; the connection closes, and its transaction rolls back, when that command ends. Every close of a
session connection (credential change, idle eviction, disconnect) rolls back an open transaction explicitly: a pooled SqlConnection
closed inside a script-begun transaction would otherwise keep it, and its locks, until the pool reuses the connection.

`Release` (spec 043, append-only, default false): the web edition closed the query tab that owned the session. After the steps above the engine also removes the session entry and its document (`SessionManager.RemoveSession`) and drops every schema cache of the session (`SchemaCacheManager.RemoveSession`); this happens even when a running command kept the connection past the wait. The id may be used again by a later `ConnectionChanged`, which starts it afresh. An engine from before the key reads it as a plain disconnect.

### `PairingListRequest` (227) → `PairingListResponse` (228), `PairingRevokeRequest` (229) → `PairingRevokeResponse` (230) — pairing.manage.v1

Spec 047 (ENG-001). The web edition lists the browsers paired with this engine and removes one.

```
PairingListRequest (Web→Engine, type 227)        (no fields)

PairingListResponse (Engine→Web, type 228)
    0 PairingUsed         bool             False when the engine does not require pairing (loopback only): the list is empty.
    1 Entries             PairingEntry[]   Every stored pairing, newest first.

PairingEntry
    0 Id                  string           SHA-256 (hex) of the pairing's bearer token: the only identifier exposed. The token never travels.
    1 Label               string           The label the browser sent when it paired ("Edge on Windows · http://localhost:59416"; older pairings "Web edition").
    2 MintedAt            DateTimeOffset
    3 LastUsedAt          DateTimeOffset
    4 ExpiresAt           DateTimeOffset   A past date is shown as expired; the entry is kept until revoked (nothing is removed automatically).
    5 IsCurrent           bool             The pairing the asking connection authenticated with ("This browser").

PairingRevokeRequest (Web→Engine, type 229)
    0 Id                  string           PairingEntry.Id of the pairing to remove.

PairingRevokeResponse (Engine→Web, type 230)
    0 Ok                  bool
    1 Message             string?          Why nothing was revoked ("That pairing no longer exists."); null on success.
    2 ClosedConnections   int              Open bridge connections the revoke closed.
```

- **Bridge only, authenticated.** Both are served only on web bridge connections that passed the handshake (PIN, bearer, or
  loopback where pairing is not required); a named-pipe (SSMS) request gets the error reply. Any such connection may list and
  revoke any entry: a paired browser already holds the engine account's full power.
- **Revoke** removes the entry and closes every open bridge socket that authenticated with it (WebSocket close 1008, reason
  "pairing revoked"), then replies. The engine logs `Pairing revoked: {label} (by {caller label})` at Information, never a hash or
  a token. An engine where pairing is not required answers Revoke `Ok = false`.

### Spec 047 — an appended key and a changed meaning

- **`SchemaPhasePayload` key 8 `MetadataLimited`** (bool, append-only). True when the engine's login lacks VIEW DEFINITION on
  the database (`HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'VIEW DEFINITION') = 0`), read in Phase A on the open connection. The
  Phase A and Phase B payloads both carry it. An engine from before sends no key 8, which reads as false (no notice). Always
  false for PostgreSQL. The web Schema panel then marks Stored Procedures and Functions "(may be incomplete)" and says which
  account cannot see them.
- **`FindInvalidObjectsResponse.TotalScanned`** (key 3) now means the references checked: every
  `sys.sql_expression_dependencies` row of a user object, resolved or not, counted in the same batch as the candidates. It used
  to be the number of unresolved candidates, so a clean database read "0 dependency rows scanned". The shell and the engine ship
  in one installer, so no older peer reads the new meaning.

## PostgreSQL Messages (221–224) — spec 042, `dialect.postgresql.v1`

`RedactRequest` (223) is registered only when `postgreSql.enabled` is true in `config.json` (the default). `CredentialRequest` (221) is
registered whatever the switch says from `credentials.sqlserver.v2` (spec 043 follow-up, review): it also serves the SQL Server kind, which
`credentials.sqlserver.v1` always advertises, and a request no handler answers would leave the browser waiting. The released engines
that advertise only `credentials.sqlserver.v1` (1.26.1022.0927, 1.26.1022.1042) still registered it only with the switch on: with
PostgreSQL off, a SQL Server request sent to one gets no reply, so a client waits with a timeout and treats the answer as unknown. A PostgreSQL session is an ordinary session whose
`ConnectionInfo.Kind` is 1; the handlers that take a `SessionId` branch on it (see `specs/042-postgresql-support/contracts/ipc.md`).

### `CredentialRequest` (221) → `CredentialResponse` (222)

`CredentialRequest { 0 Action, 1 Kind, 2 Server, 3 Port, 4 Login, 5 TrustServerCertificate }` → `CredentialResponse { 0 Ok, 1 Has, 2 Error }`. `Action` 0 asks whether the
engine holds a remembered password for this server and login, 1 forgets it. The reply says yes or no and never carries a password.
PostgreSQL (`Kind` 1): the password lives in the engine's protected credential store under `pg://{server}:{port}` and the login, and is
filled into a connection that arrives without one. With `postgreSql.enabled` false a PostgreSQL request is answered `Ok = false`,
`Has = false`, `Error` `PostgreSQL support is switched off in this engine (postgreSql.enabled).`, and nothing is read or written.

SQL Server (`Kind` 0, `credentials.sqlserver.v1`, spec 043 follow-up): the web edition's remembered logins — never the logins the
SSMS extension saves — saved when `TestSqlConnectionRequest.RememberPassword` is set, once the server accepted the typed password
(`TestSqlConnectionResponse.Remembered` says it was kept, from engines advertising `credentials.sqlserver.v2`), and filled only into a
bridge request on SQL authentication that has no
password (`SqlServerCredentialResolver`). Review (`credentials.sqlserver.v2`): the password is bound to the certificate checking it was
given with. One saved from a connection that validates the server certificate is under `mssql-web://{data source}`, one saved with
`TrustServerCertificate=true` under `mssql-web-trust://{data source}` (an alias resolved first, case-insensitive), with the login. A
request that trusts any certificate gets only the `mssql-web-trust` password; a validating request may get either (the validated one
first). One password is kept per server and login: saving under one key removes the other, in the same store write. The engines that
advertise only `credentials.sqlserver.v1` (1.26.1022.0927, 1.26.1022.1042) wrote EVERY web password under `mssql-web://{data source}`,
whatever `TrustServerCertificate` said — and the web client always trusts the certificate of a server on the engine's own machine. So a
trusting request for a server on the engine's machine (`localhost`, `.`, `(local)`, a loopback address, the machine's name, with or
without an instance or port) also reads the `mssql-web://` entry when its own key has none: certificate checking on a loopback hop
protects nothing. No other trusting request does, and a read never rewrites the entry (the next remember moves it). Only a plain SQL
login is served or saved: SQL authentication (not Windows or Entra), `Encrypt` Mandatory or Strict (never Optional), and no
`Failover Partner`, `HostNameInCertificate`, `Server Certificate`, `Server SPN` or `Failover Partner SPN` — a request that sets one of
these gets nothing (the web client sends none of them). `Action` 1 forgets both keys, whatever key 5 says, and answers yes when either
held a password.

Key 5 `TrustServerCertificate` (`bool?`, spec 043 follow-up, review round 3, `credentials.sqlserver.v2`): the connection's "Trust server
certificate" choice, so that `Action` 0 answers by the rule the engine fills a password by — the browser skips the password prompt only
when the connect will really be given one. One list of keys serves both (`SqlServerCredentialResolver.FillKeys`): `false`, a validating
connection, reads `mssql-web://` then `mssql-web-trust://`; `true`, a trusting one, reads `mssql-web-trust://`, and for a server on the
engine's own machine then `mssql-web://` (the entry the released builds wrote). `null` (a client from before key 5) answers yes when
either key holds a password, as before — which may say yes for a trusting remote connection the engine will not fill; its test or
database list is then answered `dialect.password-required`. PostgreSQL ignores the key. An engine that advertises only `credentials.sqlserver.v1` ignores it.

A forget whose removal the store could not write — or could not read, so nothing could be removed (review round 3: an unreadable store is
never written and never answered "nothing to forget") — is answered `Ok = false`, `Has = false`, `Error`
`The credential store could not be written.` (the password is still remembered; the same for PostgreSQL); a store that fails in any other
way is answered `Ok = false`, `Error` `The credential store could not be read or written.`. An unreadable store answers `Action` 0 "no".
A missing server or login finds nothing.

### `RedactRequest` (223) → `RedactResponse` (224)

`RedactRequest { 0 Dialect, 1 Text }` → `RedactResponse { 0 Ok, 1 Text, 2 Error, 3 Placeholders }`. The web edition sends PostgreSQL text here before it
goes to a cloud AI provider. `Dialect` must be `postgresql` (or an alias such as `pg`); anything else is refused, never passed through. The
engine replaces each string, numeric and dollar-quoted literal with a placeholder and keeps identifiers, keywords, operators, comments and
layout. Placeholders are `'__STR_n__'` for strings, `__NUM_n__` for numbers, and the dollar tag around `__STR_n__` for a dollar-quoted
string; a dollar-quoted body after `AS` or `DO` that reads as PostgreSQL text is redacted inside instead. A number after `LIMIT`, `OFFSET` or
`FETCH FIRST|NEXT` is a row count and stays.

`Placeholders` (key 3, appended after the first release) maps each placeholder, as it appears in `Text`, to the literal it replaced, so the
client can restore the literals in the provider's answer; it goes back only to the client that sent the text. When the text ends inside a
string, quoted name, dollar-quoted string or block comment, or exceeds 10 MB, `Ok` is false, `Text` is empty and `Error` says why without
quoting the text: the client must not send the original without the user's say-so.

### Capability, dispatch by kind and the `dialect.*` errors

- **Capability.** `HandshakeResponse.EngineCapabilities` carries `dialect.postgresql.v1` when `postgreSql.enabled` is true. A client checks it before offering
  PostgreSQL (the web connection dialog, formatting, analysis) and shows "requires an engine that supports PostgreSQL" otherwise. Messages 223 and 224 are
  registered only then; 221 and 222 always on an engine that advertises `credentials.sqlserver.v2` (they also serve SQL Server, and answer a PostgreSQL
  request with the feature-off message). The engines that advertise only `credentials.sqlserver.v1` (1.26.1022.0927, 1.26.1022.1042) registered 221 and
  222 only then too: with the switch off, a `CredentialRequest` of either kind gets no reply there.
- **Dispatch by kind.** `ConnectionInfo.Kind` (key 5, 0 SQL Server, 1 PostgreSQL) is stored on the session. A request that names a `SessionId` is routed by
  `SessionManager.KindOf`: completion, quick info, signature help, wildcard expansion, statement boundaries, definitions, execute, parse, apply, change database,
  list databases, snippets, format (document, selection, action, preview), analysis and History go to the PostgreSQL implementation for a PostgreSQL session and to
  the T-SQL one otherwise. The T-SQL parser is never given PostgreSQL text.
- **Surfaces with no PostgreSQL implementation** (refactorings, Find invalid objects, find references, find unused variables, CRUD generation, encrypted-object
  decryption, script-as, document outline) are answered for a PostgreSQL session by the router with the standard `Error` envelope: `ErrorInfo.Code` 4201 and
  `Message` `dialect.unsupported: Not available for PostgreSQL`.
- **Error ids** that travel in `ErrorCode` fields of connection replies: `dialect.unsupported` (4201), `dialect.password-required` (4202: the engine holds no
  password for this server and login, so the client should ask), `dialect.credentials-required` (4203: the connection is refused because it has no user name,
  asks for integrated authentication, or names a certificate by a relative path), `postgresql.login-failed` (spec 043 follow-up, review: the server refused
  the password, SQLSTATE 28P01 — a wrong or out-of-date password, told without reading the server's words; the message is unchanged; not sent by the
  engines that advertise `session.copy.v1` without `session.copy.v2`) and `sqlserver.login-failed` (SQL Server's 18456).
- **The feature switched off** (`postgreSql.enabled = false`, FR-093): the engine makes no PostgreSQL session at all. `ConnectionChanged` with `Kind` 1 is ignored
  (logged), and `TestSqlConnection` / `ListDatabases` for a PostgreSQL target answer `Ok = false` with the message
  `PostgreSQL support is switched off in this engine (postgreSql.enabled).` and no `ErrorCode`; a `CredentialRequest` with `Kind` 1 answers `Ok = false` with
  the same message in `Error` (from `credentials.sqlserver.v2`; an older engine registered no handler with the switch off and gives no reply). The switch is
  read when the engine starts.
- **Appended keys** (all append-only; an older peer ignores them): see `specs/042-postgresql-support/contracts/ipc.md` for the full list. In this file they appear
  where the message is described: `Dialect` on `FormatPreviewRequest` (3), `ProfileJson` on the three format requests (6), `Kind` on `SnippetListRequest` (5),
  `IncludePostgreSql` on `ListAnalysisRulesRequest` (1), `Kind` (9) and `ReferenceUrl` (10) on `AnalysisRuleInfoDto`.


## Team accounts and saved queries (231–278) — spec 048

`team.v1` is advertised by web-mode engines. `library.v1` is advertised by every engine with a bridge;
Library (261) and LibraryAction (263) also work in the desktop composition, using the owner's library.
The actions of 261 are `tree`, `search`, `get`, `versions`, `getVersion`, `deleted` and `getDeleted` (the text of a query that the
caller's `deleted` list shows; an older engine answers it with a failure).
The other requests below are web-only. All payloads use the existing MessagePack `RpcMessage` envelope.
Keys are append-only. Missing appended keys retain their defaults, so older clients keep their existing wire shape.

### Authentication, transitions and notices

HandshakeRequest appends key 7 `string? SessionToken`. HandshakeResponse appends key 10 `string? TeamMode`
(`never`, `on`, `off`), key 11 `AccountDto? Account`, and key 12 `bool CanManageTeamHere`.
`sign_in_required` means the Team token is absent, ended or expired; `ErrorMessage` supplies display text.
While Team mode is on, every browser, including loopback, must authenticate. Until then the read loop accepts
only HandshakeRequest (200) and SignInRequest (231), and refuses other frames before routing them.
An accepted handshake or sign-in opens the gate. The access guard then checks current permissions and session ownership.
The forced password-change gate permits only the account/session actions needed to finish or end that sign-in.

The engine closes the WebSocket with code **1008** and one of these reasons:

| Reason | Meaning |
| --- | --- |
| `team mode turned on` | Team mode was enabled; the enabling connection is retained until its reload |
| `team mode turned off` | Team mode was disabled |
| `session ended: {end_reason}` | Sign-out, expiry, password change, disable, delete, restore or administrative session end |
| `pairing revoked` | Existing pairing was revoked |

AccountNotice (277) has request id 0 and no reply. Its keys are listed below. `permissionsChanged` refreshes
AccountGet and visible actions; `connectionRevoked` disconnects the engine sessions in `SessionIds`;
`sessionEnding` shows `Text` before the close, when delivery is possible; `idleWarning` shows `Text` about a
minute before the idle time ends the session, and `idleCleared` takes it away when the session is used again.
SchemaChecksum, SchemaPhaseA, SchemaPhaseB, Preferences, AccountGet and ConnectionsList do not count as use, because the
page sends them by itself; it sends `Ping` for keys, clicks and the wheel. Nor do the handshake of a page that connects again
(the same `ClientInstanceId`) and its requests in the 15 seconds after it, `Ping` excepted. The same 15 seconds follow a
`permissionsChanged` or `connectionRevoked`: the page reads anew what it shows, whichever requests that takes. Tokens and password fields must never be logged,
audited, exported or persisted in the browser's IndexedDB databases.

AnswerComing (278) has request id 0 and no reply. With and without Team mode the engine sends it to a browser just before a frame of more
than 256 KB, with the size of that frame. A page that waits for an answer and gets no frame at all for 10 seconds asks for a sign of life,
with AccountGet (235) in Team mode and `Ping` (7) otherwise. When nothing comes for 10 more seconds, it closes the socket and connects
again. It waits longer for a frame that was announced.

For IIS and Don't host, the additive boolean `teamMode` in `Web/akml-engine.json` tells an unreachable page to
show its sign-in gate. The manifest remains version 1. The engine atomically updates the existing sibling file at
startup and transitions; setup preserves an existing boolean during repair. The page fetches it without cache.
The manifest contains no host, user, token, PIN or server path.

### Message keys

Requests are odd, responses are the following even number; 277 and 278 are the notifications.
`Action` values select operations within the same request. Authorization is checked for each operation:
account/role/connection administration require `users.manage`, `roles.manage`, `connections.manage` respectively;
policy writes, backups and turning Team mode off require `team.manage`. Enable/disable also require a browser
on the server. Audit/review requires `activity.review`; publishing requires `team.publish` (listing is open to
signed-in accounts). Shared-folder management is allowed to an owner or **any administration permission**;
other accounts follow view/edit grants. Private library, connections and preferences remain scoped to the caller.

While Team mode is not on (`never` or `off`) only 231 (a typed `failed`, "Team mode is not on."), 243, 245, 261 and 263 of
this table are served. Every other request in it is refused by the access guard with the error envelope "Team mode is
off.", whoever asks. SharedConnectionAdmin `test` uses the stored password only while the form names the kind, server,
port, login and encryption settings it was stored for; otherwise it answers "Type the password again to test a changed server, port, login or encryption setting."
and opens nothing. Such a test of a form older than the stored definition is refused with `Conflict`, like an `update`,
and one of a connection that was deleted says so.

The grant lists (SharedConnectionAdmin `getGrants` / `setGrants`, FolderGrants `get` / `set`) carry a `GrantsVersion`: a
fingerprint of the list. A `set` that sends the version it started from is refused with `Conflict`, and changes nothing,
when the stored list has changed since. Without a version the list is replaced unchecked, as before.

| Type | Payload | Keys |
| --- | --- | --- |
| 231 | `SignInRequest` | 0 `string Username`; 1 `string Password`; 2 `string? BrowserLabel` |
| 232 | `SignInResponse` | 0 `string Status`; 1 `string? SessionToken`; 2 `AccountDto? Account`; 3 `string? Message` |
| 233 | `SignOutRequest` | 0 `bool Everywhere` |
| 234 | `SignOutResponse` | 0 `bool Ok`; 1 `int SessionsEnded` |
| 235 | `AccountGetRequest` | (empty) |
| 236 | `AccountGetResponse` | 0 `bool Ok`; 1 `AccountDto? Account`; 2 `string? TeamMode` |
| 237 | `PasswordChangeRequest` | 0 `string CurrentPassword`; 1 `string NewPassword` |
| 238 | `PasswordChangeResponse` | 0 `bool Ok`; 1 `string[] Problems`; 2 `string? Message`; 3 `bool CurrentPasswordRefused` (the refusal is about the current password: missing, wrong, or too many wrong ones) |
| 239 | `SessionListRequest` | 0 `string? UserId` |
| 240 | `SessionListResponse` | 0 `bool Ok`; 1 `SessionDto[] Sessions`; 2 `string? Message` |
| 241 | `SessionEndRequest` | 0 `string[] SessionIds`; 1 `string? UserId` |
| 242 | `SessionEndResponse` | 0 `bool Ok`; 1 `int Ended`; 2 `string? Message` |
| 243 | `TeamStatusRequest` | (empty) |
| 244 | `TeamStatusResponse` | 0 `bool Ok`; 1 `string State`; 2 `bool CanManageHere`; 3 `bool Supported`; 4 `string? OwnerUsername` |
| 245 | `TeamEnableRequest` | 0 `string? OwnerUsername`; 1 `string? OwnerDisplayName`; 2 `string OwnerPassword`; 3 `string? BackupPassphrase`; 4 `string? BrowserLabel` |
| 246 | `TeamEnableResponse` | 0 `bool Ok`; 1 `string[] Problems`; 2 `string? SessionToken`; 3 `AccountDto? Account`; 4 `string? Message`; 5 `string[]? ProblemFields` (same order as `Problems`: `username`, `display_name`, `password`, `passphrase`, or empty for none) |
| 247 | `TeamDisableRequest` | 0 `string Confirm` |
| 248 | `TeamDisableResponse` | 0 `bool Ok`; 1 `string? Message` |
| 249 | `UserAdminRequest` | 0 `string Action`; 1 `string? UserId`; 2 `UserEditDto? User`; 3 `string? TemporaryPassword`; 4 `string? TransferQueriesToUserId`; 5 `bool DeletePrivateQueries` |
| 250 | `UserAdminResponse` | 0 `bool Ok`; 1 `UserDto[] Users`; 2 `string[] Problems`; 3 `string? Message`; 4 `bool Conflict` |
| 251 | `RoleAdminRequest` | 0 `string Action`; 1 `string? RoleId`; 2 `RoleDto? Role`; 3 `string? CopyFromRoleId` |
| 252 | `RoleAdminResponse` | 0 `bool Ok`; 1 `RoleDto[] Roles`; 2 `string[] Problems`; 3 `string? Message`; 4 `bool Conflict` |
| 253 | `SharedConnectionAdminRequest` | 0 `string Action`; 1 `string? ConnectionId`; 2 `SharedConnectionDto? Connection`; 3 `string? NewPassword`; 4 `ConnectionGrantDto[] Grants`; 5 `string? GrantsVersion` |
| 254 | `SharedConnectionAdminResponse` | 0 `bool Ok`; 1 `SharedConnectionDto[] Connections`; 2 `ConnectionGrantDto[] Grants`; 3 `string[] Problems`; 4 `ConnectionTestDto? Test`; 5 `bool Conflict`; 6 `string? Message`; 7 `string? GrantsVersion` |
| 255 | `TeamPolicyRequest` | 0 `string Action`; 1 `TeamPolicyDto? Policy` |
| 256 | `TeamPolicyResponse` | 0 `bool Ok`; 1 `TeamPolicyDto? Policy`; 2 `string[] Problems`; 3 `bool Conflict` |
| 257 | `BackupRequest` | 0 `string Action`; 1 `string? Passphrase`; 2 `string? Folder`; 3 `string? BackupName`; 4 `long Offset`; 5 `int Length` |
| 258 | `BackupResponse` | 0 `bool Ok`; 1 `BackupStatusDto? Status`; 2 `BackupFileDto[] Backups`; 3 `byte[]? Chunk`; 4 `long TotalLength`; 5 `string? Message` |
| 259 | `AuditSearchRequest` | 0 `string? UserId`; 1 `string[] Events`; 2 `string? ConnectionName`; 3 `DateTimeOffset? FromUtc`; 4 `DateTimeOffset? ToUtc`; 5 `string? Text`; 6 `int Offset`; 7 `int Limit`; 8 `bool ForExport`; 9 `long? SnapshotId`; 10 `bool FailedOnly` |
| 260 | `AuditSearchResponse` | 0 `AuditEntryDto[] Entries`; 1 `int Total`; 2 `long SnapshotId`; 3 `string? Message`; 4 `bool FailedOnly` |
| 261 | `LibraryRequest` | 0 `string Action`; 1 `string? ForUserId`; 2 `string? FolderId`; 3 `string? QueryId`; 4 `string? Text`; 5 `int Version`; 6 `int Offset`; 7 `int Limit` |
| 262 | `LibraryResponse` | 0 `bool Ok`; 1 `FolderDto[] Folders`; 2 `QueryHeaderDto[] Queries`; 3 `QueryDto? Query`; 4 `VersionDto[] Versions`; 5 `string? Message`; 6 `int Total` |
| 263 | `LibraryActionRequest` | 0 `string Action`; 1 `string? FolderId`; 2 `string? QueryId`; 3 `string? Name`; 4 `string? Description`; 5 `string? SqlText`; 6 `string? ConnectionRef`; 7 `string? Database`; 8 `string? Kind`; 9 `int BaseVersion`; 10 `bool Force`; 11 `string? TargetFolderId`; 12 `ImportFileDto[] Files`; 13 `bool Shared`; 14 `int Version` |
| 264 | `LibraryActionResponse` | 0 `bool Ok`; 1 `string Status`; 2 `QueryHeaderDto? Query`; 3 `FolderDto? Folder`; 4 `int CurrentVersion`; 5 `string? Message`; 6 `int Imported`; 7 `string[] Skipped` |
| 265 | `FolderGrantsRequest` | 0 `string Action`; 1 `string FolderId`; 2 `FolderGrantDto[] Grants`; 3 `string? GrantsVersion` |
| 266 | `FolderGrantsResponse` | 0 `bool Ok`; 1 `FolderGrantDto[] Grants`; 2 `string? Message`; 3 `string? GrantsVersion`; 4 `bool Conflict` |
| 267 | `ConnectionsListRequest` | (empty) |
| 268 | `ConnectionsListResponse` | 0 `SharedConnectionSummaryDto[] Shared`; 1 `PersonalConnectionDto[] Personal`; 2 `bool CanAddPersonal` |
| 269 | `PersonalConnectionRequest` | 0 `string Action`; 1 `PersonalConnectionDto? Connection`; 2 `string? Password`; 3 `bool Remember` |
| 270 | `PersonalConnectionResponse` | 0 `bool Ok`; 1 `PersonalConnectionDto? Connection`; 2 `string[] Problems` |
| 271 | `PreferencesRequest` | 0 `string Action`; 1 `string Key`; 2 `string? Json`; 3 `DateTimeOffset? BaseUpdatedUtc`; 4 `string? Patch` |
| 272 | `PreferencesResponse` | 0 `bool Ok`; 1 `string? Json`; 2 `DateTimeOffset? UpdatedUtc` |
| 273 | `TeamContentRequest` | 0 `string Action`; 1 `string? Name`; 2 `bool? Replace` |
| 274 | `TeamContentResponse` | 0 `bool Ok`; 1 `string? Message`; 2 `string[] Styles`; 3 `string[] Snippets`; 4 `bool Exists` |
| 275 | `DirectoryRequest` | 0 `bool IncludeDeleted` |
| 276 | `DirectoryResponse` | 0 `DirectoryUserDto[] Users`; 1 `RoleDto[] Roles` |
| 277 | `AccountNoticeMessage` | 0 `string Kind`; 1 `string? Text`; 2 `string[] SessionIds` |
| 278 | `AnswerComingMessage` | 0 `int Bytes` |

### Shared payload types

| DTO | Keys |
| --- | --- |
| `AccountDto` | 0 `string UserId`; 1 `string Username`; 2 `string DisplayName`; 3 `string[] RoleIds`; 4 `string[] Permissions`; 5 `bool MustChangePassword`; 6 `bool IsOwner`; 7 `string SignInSessionId`; 8 `bool IsFirstSignIn`; 9 `int PasswordMinLength` |
| `SessionDto` | 0 `string Id`; 1 `string BrowserLabel`; 2 `string SourceAddress`; 3 `DateTimeOffset SignedInUtc`; 4 `DateTimeOffset LastActiveUtc`; 5 `DateTimeOffset ExpiresUtc`; 6 `bool IsCurrent` |
| `UserEditDto` | 0 `string Username`; 1 `string DisplayName`; 2 `string? Email`; 3 `string[] RoleIds`; 4 `int RowVersion` |
| `UserDto` | 0 `string Id`; 1 `string Username`; 2 `string DisplayName`; 3 `string? Email`; 4 `string[] RoleIds`; 5 `string Status`; 6 `bool MustChangePassword`; 7 `DateTimeOffset CreatedUtc`; 8 `DateTimeOffset? LastSignInUtc`; 9 `bool IsOwner`; 10 `int RowVersion`; 11 `DateTimeOffset? LockedUntilUtc`; 12 `int ActiveSessions` |
| `RoleDto` | 0 `string Id`; 1 `string Name`; 2 `string[] Permissions`; 3 `bool IsBuiltIn`; 4 `int RowVersion`; 5 `int MemberCount` |
| `SharedConnectionDto` | 0 `string Id`; 1 `string Name`; 2 `string Kind`; 3 `string Server`; 4 `int? Port`; 5 `string DefaultDatabase`; 6 `string[] AllowedDatabases`; 7 `string AuthMode`; 8 `string? Login`; 9 `bool HasPassword`; 10 `string? Options`; 11 `int RowVersion`; 12 `bool OnEngineComputer` |
| `ConnectionGrantDto` | 0 `string PrincipalType`; 1 `string PrincipalId`; 2 `string Level` |
| `ConnectionTestDto` | 0 `bool Ok`; 1 `string? Message`; 2 `bool? LoginCanWrite`; 3 `string? LoginWriteScope` (`database` or `objects`) |
| `TeamPolicyDto` | 0 `int PasswordMinLength`; 1 `int LockoutThreshold`; 2 `int LockoutMinutes`; 3 `int IdleMinutes`; 4 `int MaxSessionHours`; 5 `int AuditRetentionDays`; 6 `int RowVersion` |
| `BackupStatusDto` | 0 `string Folder`; 1 `bool HasPassphrase`; 2 `DateTimeOffset? LastSuccessUtc`; 3 `DateTimeOffset? LastFailureUtc`; 4 `string? LastError`; 5 `DateTimeOffset? NextDueUtc` |
| `BackupFileDto` | 0 `string Name`; 1 `DateTimeOffset CreatedUtc`; 2 `long SizeBytes`; 3 `string Kind`; 4 `string AkmlVersion` |
| `AuditEntryDto` | 0 `long Id`; 1 `DateTimeOffset AtUtc`; 2 `string Event`; 3 `string? UserId`; 4 `string? Username`; 5 `string? SourceAddress`; 6 `string Outcome`; 7 `string? Target`; 8 `string? Details`; 9 `string? ConnectionName`; 10 `string? Server`; 11 `string? Database`; 12 `string? StatementText`; 13 `bool Shortened`; 14 `long? RowsAffected`; 15 `long? DurationMs` |
| `DirectoryUserDto` | 0 `string Id`; 1 `string Username`; 2 `string DisplayName`; 3 `bool IsDeleted` |
| `SharedConnectionSummaryDto` | 0 `string Id`; 1 `string Name`; 2 `string Kind`; 3 `string Server`; 4 `string DefaultDatabase`; 5 `string[] AllowedDatabases`; 6 `string Level`; 7 `bool UsesEngineWindowsAccount` |
| `PersonalConnectionDto` | 0 `string Id`; 1 `string Name`; 2 `string Kind`; 3 `string Server`; 4 `int? Port`; 5 `string Database`; 6 `bool WindowsAuth`; 7 `string? Login`; 8 `bool HasRememberedPassword`; 9 `string? Options`; 10 `int RowVersion` |
| `FolderDto` | 0 `string Id`; 1 `string? ParentId`; 2 `string Name`; 3 `string Kind`; 4 `string OwnerUserId`; 5 `string Access`; 6 `DateTimeOffset? DeletedUtc`; `deleted` only: 7 `int? QueryCount`; 8 `int? SubfolderCount`; 9 `int? DeletedEarlierCount` |
| `QueryHeaderDto` | 0 `string Id`; 1 `string FolderId`; 2 `string Name`; 3 `string? Description`; 4 `string? ConnectionRef`; 5 `string? Database`; 6 `string Kind`; 7 `DateTimeOffset ModifiedUtc`; 8 `string? ModifiedBy`; 9 `int Version`; 10 `string? Excerpt`; 11 `bool ConnectionUsable`; 13 `DateTimeOffset? DeletedUtc` |
| `QueryDto` | 0 `string Id`; 1 `string FolderId`; 2 `string Name`; 3 `string? Description`; 4 `string? ConnectionRef`; 5 `string? Database`; 6 `string Kind`; 7 `DateTimeOffset ModifiedUtc`; 8 `string? ModifiedBy`; 9 `int Version`; 10 `string? Excerpt`; 11 `bool ConnectionUsable`; 12 `string SqlText`; 13 `DateTimeOffset? DeletedUtc` |
| `VersionDto` | 0 `int Version`; 1 `DateTimeOffset SavedUtc`; 2 `string? SavedBy`; 3 `string Name`; 4 `int Length`; 5 `string? SqlText` |
| `ImportFileDto` | 0 `string Name`; 1 `string Content` |
| `FolderGrantDto` | 0 `string PrincipalType`; 1 `string PrincipalId`; 2 `string Access` |

### Existing payload additions and operational bounds

| Payload | Appended keys |
| --- | --- |
| `ConnectionInfo` | 8 `string? SharedConnectionId`; 9 `string? PersonalConnectionId` |
| `HistorySearchRequest` | 16 `string? ForUserId` (another account requires `activity.review`, read-only) |
| `SnippetListRequest` | 6 `bool IncludeContent` (default false) |
| `SnippetInfo` | 10 `string? SnippetJson` |
| `ProfileGetResponse` | 9 `string? Source`; 10 `bool IsReadOnly` |

Snippet source is requested only by the manager; completion summaries stay compact. Team style/snippet responses
carry logical identifiers, never filesystem paths. Preferences (271) accepts only the `settings` key and a JSON object
of at most 1,048,576 UTF-8 bytes. It assigns a monotonic timestamp and returns the stored document. A write with
`Patch`, a JSON merge patch (RFC 7386) over the document's `sections`, is merged into the stored document, so the last
writer wins per setting; `Json` is then stored only when the account has no document yet. Without `Patch` (an older
page) `Json` replaces the document. The browser synchronizes only General, Editor, Format, Queries and Code analysis.
Published snippet ids receive the `team.` prefix; unpublish uses ids returned by TeamContent.

Backup downloads use names from the backup list, never request-supplied paths. Each response is at most 4 MiB;
advance Offset by the bytes received, verify TotalLength stays fixed, and reject an empty premature chunk.
An offset-zero request records one `backup.downloaded`; continuation chunks add no event. Setting the passphrase records
`backup.passphrase_changed` and changing the folder `backup.folder_changed`; the passphrase itself is never recorded. Restore is an offline CLI
operation. A retention failure retains the completed archive and records one failed outcome with safe diagnostics.

Audit export sends `ForExport` on the first page and reuses the returned SnapshotId on every later page. The snapshot
excludes subsequent inserts; retention still applies. Results are ordered by time then id descending, capped at 1,000
rows and a conservative 12 MiB text budget per page. Advance by the number actually returned. The first export search
precedes its `audit.exported` event. A response Message aborts the download. SQL text is capped at 65,536 UTF-8 bytes
without splitting a code point; details remove secrets recursively.

`ConnectionName` and `Text` match a part of the value, without case. `FailedOnly` keeps the outcomes `failed` and
`refused`, and the response repeats it. A server from before the key ignores it and answers with every outcome and
`FailedOnly = false`, so a client must check the answer. An entry's `Details` also hold the names of what `Target` and the
ids in it point at, as they were when the entry was written (`targetName`, `targetOwner`, `name`, `roleNames`); entries
written by earlier versions have the ids only. Core `AuditNames` reads both. A long list of grants is stored without its names,
then without the grants that did not change (`unchanged` is their number), then not at all (`omitted: true`).

Execute/Apply retain their existing keys. A refused whole script runs no statement and returns an Error message for
each refused statement with its original batch/line (on PostgreSQL also SQLSTATE `42501`, or `42601` and the column for a
script that does not parse). Apply returns its existing failure shape. Every engine-session
payload implements `ISessionScoped`; the principal must own that engine session before a handler runs.

The source of truth for payloads is `src/AkmlSql.Core/Ipc/Messages`; detailed action semantics and the permission
matrix are in `specs/048-web-user-management/contracts/ipc-team.md` and `authorization.md`.
