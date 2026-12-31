using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.Extensions.DependencyInjection;
using AkmlSql.Web;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

// Spec 021 DI registrations.
//
// Foundation:
//   IIndexedDbAdapter -> JsIndexedDbAdapter (real IndexedDB via akml-indexeddb.js).
//     Tests bind InMemoryIndexedDbAdapter via constructor injection.
//   IThemeApplier -> JsThemeApplier (calls into akml-theme.js).
//
// M2 services:
//   IFormatterService          T037 -- wraps FormatterPipeline in-process.
//   IAnalyserService           T043 -- wraps AnalysisEngine from AkmlSql.Analysis.
//   IThemeService              T034 -- OS-preference + IndexedDB-backed user override.
//   IProfileStore              T038 -- built-in + user profiles persisted to IndexedDB.
//   IAnalysisSettingsStore     T044 -- analyser settings persistence.
//   IEditorSessionStore        T051 -- editor session persistence + restore.
//   IDiagnosticsRingBuffer     T048 -- fixed-size ring with debounced IndexedDB flush.
builder.Services.AddSingleton<IIndexedDbAdapter, JsIndexedDbAdapter>();
// UI test 2026-12-29, CN-11: the settings use that storage through this, so a setting works also while the browser cannot store it.
builder.Services.AddSingleton<SettingsStorage>();
builder.Services.AddSingleton<IThemeApplier, JsThemeApplier>();

builder.Services.AddSingleton<IFormatterService, FormatterService>();
// Spec 042: which dialect the active connection speaks, so the in-browser T-SQL services never see PostgreSQL text.
builder.Services.AddSingleton<IDialectGate, DialectGate>();
builder.Services.AddSingleton<IProfileStore>(sp => new ProfileStore(
    sp.GetRequiredService<IIndexedDbAdapter>(),
    sp.GetRequiredService<IEngineBridge>(),
    sp.GetRequiredService<INotificationService>(),
    sp.GetRequiredService<SettingsStorage>()));
builder.Services.AddSingleton<IAnalysisSettingsStore>(sp => new AnalysisSettingsStore(sp.GetRequiredService<SettingsStorage>()));
// Spec 027 T024/T026 (US4): AnalyserService honours the browser-local per-rule overrides
// from IAnalysisSettingsStore. Registered via an explicit factory so the store is
// unambiguously injected (rather than relying on DI to fill the optional ctor param) —
// "Suppress globally" depends on this same store instance being read on the next analyse.
// Spec 042 (US8): the PostgreSQL rules run in the engine, so the analyser also gets the engine route for PostgreSQL scripts.
builder.Services.AddSingleton<IPostgresAnalysisEngine, EnginePostgresAnalysis>();
builder.Services.AddSingleton<IAnalyserService>(sp =>
    new AnalyserService(sp.GetRequiredService<IAnalysisSettingsStore>(), sp.GetRequiredService<IDialectGate>(), sp.GetRequiredService<IPostgresAnalysisEngine>()));
builder.Services.AddSingleton<IThemeService>(sp => new ThemeService(
    sp.GetRequiredService<SettingsStorage>(), sp.GetRequiredService<IThemeApplier>(), sp.GetRequiredService<IBrowserUserData>()));
builder.Services.AddSingleton<IEditorSessionStore, EditorSessionStore>();
builder.Services.AddSingleton<IDiagnosticsRingBuffer, DiagnosticsRingBuffer>();

// Spec 030: ⌘P command palette registry. Singleton so the palette (hosted in MainLayout) and
// context-bearing pages (Editor.razor) share one registry — pages register actions on mount and
// dispose the returned token on unmount.
builder.Services.AddSingleton<ICommandRegistry, CommandRegistry>();

// Spec 041 — shell services hosted in MainLayout so every page and the command palette can use them:
//   IDialogService        R59 -- in-app confirm / prompt / alert (no browser pop-ups anywhere).
builder.Services.AddSingleton<IDialogService, DialogService>();
//   INotificationService  R60 -- the one notification area for transient status messages.
builder.Services.AddSingleton<INotificationService, NotificationService>();
//   IWorkspaceStatus      R41 -- execution phase / rows / time / caret / last message, read by the status bar
//                                and the results pane's running indicator.
builder.Services.AddSingleton<IWorkspaceStatus, WorkspaceStatus>();
builder.Services.AddSingleton<SchemaTreeExpansion>();
// Spec 041 (R36) — the remembered editor workspace layout (one IndexedDB record per field).
builder.Services.AddSingleton<IWorkspaceLayoutStore>(sp => new WorkspaceLayoutStore(sp.GetRequiredService<SettingsStorage>()));

// Spec 021 M3 (browser-side bridge):
//   IWebCryptoWrapper      T069 -- AES-GCM wrap via wwwroot/js/akml-crypto.js.
//   IPairingTokenVault     T069 -- bearer tokens at rest, bound to connectionId via aad.
//   IConnectionStore       T067 -- EngineConnection records persisted to IndexedDB.
//   IEngineBridge          T068 -- WebSocket client + handshake + reconnect.
//
// The Func<IBridgeWebSocket> factory is registered separately so EngineBridge can
// spin up a fresh socket per ConnectAsync call (the socket itself isn't reusable
// once the underlying WebSocket closes).
builder.Services.AddSingleton<IWebCryptoWrapper, JsWebCryptoWrapper>();
builder.Services.AddSingleton<IPairingTokenVault, PairingTokenVault>();
// Spec 047 (WEB-003): asked once to keep the browser's data, when the first connection or engine is saved.
builder.Services.AddSingleton<IBrowserStorageState, BrowserStorageState>();
builder.Services.AddSingleton<IConnectionStore>(sp => new ConnectionStore(
    sp.GetRequiredService<IIndexedDbAdapter>(), sp.GetService<IBrowserStorageState>(), sp.GetRequiredService<SettingsStorage>()));
// Spec 048 (R19): picks this page's browser database (shared, or the signed-in Team user's) before anything reads a store.
builder.Services.AddSingleton<IBrowserUserData, BrowserUserData>();
// Spec 048 (T064, T065): the signed-in Team account, and the account and administration calls.
builder.Services.AddSingleton<ITeamAccount, TeamAccount>();
builder.Services.AddSingleton<ITeamAdminClient, TeamAdminClient>();
// Spec 048 (US2): the saved-queries library, its two save questions (Shared/Library/LibraryDialogHost) and the editor's use of it.
builder.Services.AddSingleton<ILibraryService, LibraryService>();
builder.Services.AddSingleton<ILibraryDialogs, LibraryDialogs>();
builder.Services.AddSingleton<LibraryPlace>();
builder.Services.AddSingleton<LibraryEditorFlow>(sp => new LibraryEditorFlow(
    sp.GetRequiredService<ILibraryService>(), sp.GetRequiredService<ILibraryDialogs>(), sp.GetRequiredService<IDialogService>(),
    sp.GetRequiredService<INotificationService>(), sp.GetRequiredService<IWorkspaceStatus>(), sp.GetRequiredService<ISavedSqlConnectionStore>(),
    () => sp.GetRequiredService<ITeamAccount>().Account?.DisplayName));
builder.Services.AddTransient<IBridgeWebSocket, JsBridgeWebSocket>();
builder.Services.AddSingleton<Func<IBridgeWebSocket>>(sp => () => sp.GetRequiredService<IBridgeWebSocket>());
builder.Services.AddSingleton<IEngineBridge, EngineBridge>();
builder.Services.AddSingleton<IKeptSignIn, KeptSignIn>();

// Keeps the bridge up without the user asking: startup connect, bounded-backoff retry, and a
// wake-up when the tab regains focus or the browser comes back online. Singleton because there is
// exactly one bridge and every page that loads calls StartAsync on it (idempotent by design).
builder.Services.AddSingleton<IEngineAutoConnect, EngineAutoConnect>();
// Spec 047 (ENG-001): list and revoke the browsers paired with the connected engine (pairing.manage.v1).
builder.Services.AddSingleton<IPairingService, PairingService>();
builder.Services.AddSingleton<IPageEngine, PageEngine>();
// Spec 030: browser-side "Connect to SQL Server" — sends ConnectionChanged/DocumentChanged over the
// bridge using one canonical SessionId, enabling live-schema IntelliSense (Windows or SQL auth).
builder.Services.AddSingleton<ISqlConnectionService, SqlConnectionService>();

// Spec 030 — Phase 5: query execution + results grid + inline CRUD. QueryExecutionService routes
// ExecuteQuery / ExecuteCancel / ApplyChanges through the bridge using the canonical SessionId;
// ExecutionSettingsStore persists the advisory max-rows / timeout caps (the engine re-clamps).
builder.Services.AddSingleton<IExecutionSettingsStore>(sp => new ExecutionSettingsStore(sp.GetRequiredService<SettingsStorage>()));
// Spec 041 (R53) — the editor options of Settings › Editor (key editorSettings in the analysisSettings store).
builder.Services.AddSingleton<IEditorSettingsStore>(sp => new EditorSettingsStore(sp.GetRequiredService<SettingsStorage>()));
// Spec 041 (R64) — the browser download a document saves through. Spec 043: each query tab has its own document flow (IQueryTabs).
builder.Services.AddSingleton<IFileDownloader, JsFileDownloader>();
// Spec 043 (R1, R8) — the editor's query tabs: their order, their documents, their engine sessions and their records.
// Review of US1: a window's lease on each engine session id it uses (Web Locks), so two windows never share an engine session.
builder.Services.AddSingleton<ISessionLeases, JsSessionLeases>();
builder.Services.AddSingleton<IQueryTabs, QueryTabs>();
builder.Services.AddSingleton<IUnappliedEdits, UnappliedEdits>();
builder.Services.AddSingleton<IQueryExecutionService, QueryExecutionService>();
// Spec 030 — web SQL History: read/search/record/manage via the engine's history IPC (40/41/42)
// over the bridge (shared per-user store; no new engine code). Editor.razor records user-initiated
// executions; the /history page reads + manages them.
builder.Services.AddSingleton<IHistoryService, HistoryService>();

// Phase 4 (web connection manager): saved SQL-Server connections (IndexedDB, no password) + the
// modal-opener singleton that the command palette / Settings / StatusBar call to surface the modal.
// Spec 048 (US5): in Team mode the rows are the account's on the AKML server (shared + personal), never this browser's.
builder.Services.AddSingleton(sp => new SavedSqlConnectionStore(
    sp.GetRequiredService<IIndexedDbAdapter>(), sp.GetService<IBrowserStorageState>(), sp.GetRequiredService<SettingsStorage>()));
builder.Services.AddSingleton<ITeamConnections, TeamConnections>();
builder.Services.AddSingleton<ISavedSqlConnectionStore>(sp => new TeamSavedSqlConnectionStore(
    sp.GetRequiredService<SavedSqlConnectionStore>(), sp.GetRequiredService<ITeamAccount>(), sp.GetRequiredService<ITeamConnections>()));
builder.Services.AddSingleton<IConnectionManagerController, ConnectionManagerController>();

// M3.5 bridge-routed services (T072, T073, T074). Each routes through the bridge
// when open; otherwise returns an empty response. M5/T109 will install the
// IndexedDB-cache fallback for completion + signature + quick-info.
builder.Services.AddSingleton<ICompletionService, CompletionService>();
builder.Services.AddSingleton<ISignatureHelpService, SignatureHelpService>();
builder.Services.AddSingleton<IQuickInfoService, QuickInfoService>();
builder.Services.AddSingleton<IGotoDefinitionService, GotoDefinitionService>();
builder.Services.AddSingleton<IWildcardExpansionService, WildcardExpansionService>();

// M5 schema-cache + snippet + refactoring services.
//   ISchemaCacheStore     T107 -- IndexedDB persistence with composite (server, db) key.
//   ISchemaSync           T108 -- 30 s polling timer with 5 min idle suspend.
//   ISchemaCacheEvictor   T110 -- LRU eviction on QuotaExceededError.
//   ISnippetStore         T114 -- built-in + user snippets persisted to IndexedDB.
//   IRefactoringService   T117 -- lightweight local + heavyweight via bridge.
builder.Services.AddSingleton<ISchemaCacheStore, SchemaCacheStore>();
builder.Services.AddSingleton<ISchemaSync, SchemaSync>();
builder.Services.AddSingleton<ISchemaCacheEvictor, SchemaCacheEvictor>();
builder.Services.AddSingleton<ISnippetStore>(sp => new SnippetStore(
    sp.GetRequiredService<IIndexedDbAdapter>(),
    sp.GetRequiredService<IEngineBridge>()));
builder.Services.AddSingleton<IRefactoringService, RefactoringService>();

// M6 AI in the browser. Direct-to-provider with allow-listed origins;
// API keys wrapped at rest via Web Crypto.
//   IAiKeyVault       T125 -- wrap/unwrap user API keys, aad bound to providerId.
//   IAiPreference     T126 -- active providerId singleton.
//   IAiClientFactory  T128 -- per-provider HTTP client with origin allow-list.
//   IAiPromptService  T129 -- prompt builders from AkmlSql.AI + chat fetch.
// Spec 028 (M6 closure):
//   IAiFeatureSettings        T006 -- global + per-feature privacy disclosure modes + ghost-text knobs.
//   IAiSchemaContextProvider  T007 -- resolves prompt schema text from the M5 cache per mode.
builder.Services.AddSingleton<IAiKeyVault, AiKeyVault>();
builder.Services.AddSingleton<IAiPreference>(sp => new AiPreference(sp.GetRequiredService<SettingsStorage>()));
builder.Services.AddSingleton<IAiFeatureSettings>(sp => new AiFeatureSettingsStore(sp.GetRequiredService<SettingsStorage>()));
builder.Services.AddSingleton<IAiSchemaContextProvider, AiSchemaContextProvider>();
builder.Services.AddSingleton(sp => new System.Net.Http.HttpClient
{
    BaseAddress = new Uri(builder.HostEnvironment.BaseAddress),
});
builder.Services.AddSingleton<IAiClientFactory, AiClientFactory>();
// 2026-11 master–detail: Settings › AI assistance › Test connection, through the same gates as a call.
builder.Services.AddSingleton<IAiConnectionTester>(sp => (IAiConnectionTester)sp.GetRequiredService<IAiClientFactory>());
// Spec 042 (FR-080, FR-081): the dialect of the active connection, and the engine call that removes the literals of
// PostgreSQL text before it goes to a cloud provider. AiPromptService and AiGhostTextService take them as optional.
builder.Services.AddSingleton<IAiDialectContext, AiDialectContext>();
builder.Services.AddSingleton<IPostgresRedactor, EnginePostgresRedactor>();
builder.Services.AddSingleton<IPostgresFormatEngine, EnginePostgresFormat>();
builder.Services.AddSingleton<IAiPromptService, AiPromptService>();
// Spec 028 (M6) T034 (US6): local-only persisted chat conversations.
builder.Services.AddSingleton<IChatHistoryStore, ChatHistoryStore>();

// Spec 041 (R46–R49) — the Settings page's exportable sections, in export-envelope order, and Restore all /
// Export / Import over them. Each section reads only its own preference store (SC-013).
builder.Services.AddSingleton<ISettingsSection, GeneralSettingsSection>();
builder.Services.AddSingleton<ISettingsSection, EditorSettingsSection>();
builder.Services.AddSingleton<ISettingsSection, FormatSettingsSection>();
builder.Services.AddSingleton<ISettingsSection, QueriesSettingsSection>();
builder.Services.AddSingleton<ISettingsSection, CodeAnalysisSettingsSection>();
builder.Services.AddSingleton<ISettingsSection, AiAssistanceSettingsSection>();
builder.Services.AddSingleton<ISettingsSection, LayoutSettingsSection>();
builder.Services.AddSingleton<ISettingsPortability, SettingsPortabilityService>();
builder.Services.AddSingleton<IPreferencesSync>(sp => new PreferencesSync(
    sp.GetRequiredService<ITeamAdminClient>(), sp.GetRequiredService<ISettingsPortability>(), sp.GetRequiredService<SettingsStorage>(),
    sp.GetRequiredService<IThemeService>(), sp.GetRequiredService<IEditorSettingsStore>(), sp.GetRequiredService<IExecutionSettingsStore>(),
    sp.GetRequiredService<IAnalysisSettingsStore>(), sp.GetRequiredService<IProfileStore>(), clock: null, sp.GetRequiredService<IWorkspaceStatus>()));
builder.Services.AddSingleton<ILegacyImport, LegacyImport>();
// Spec 028 (M6) T031 (US5): direct-to-provider inline ghost-text completion.
builder.Services.AddSingleton<IAiGhostTextService, AiGhostTextService>();

// Spec 048 (T037): the browser database is chosen before the first component reads a store.
var host = builder.Build();
// UI test 2026-12-29, CN-20: a browser that does not store data for this address gets a page that says so (App.razor).
var storage = host.Services.GetRequiredService<IIndexedDbAdapter>();
await storage.ProbeAsync();
if (storage.Problem == null)
{
    await host.Services.GetRequiredService<IBrowserUserData>().InitializeAsync();
    _ = host.Services.GetRequiredService<ITeamAccount>().InitializeAsync();
}
await host.RunAsync();
