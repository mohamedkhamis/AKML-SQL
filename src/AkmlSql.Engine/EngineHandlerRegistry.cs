using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Ai;
using AkmlSql.Engine.Analysis;
using AkmlSql.Engine.Completion;
using AkmlSql.Engine.Completion.Providers;
using AkmlSql.Engine.Export;
using AkmlSql.Engine.Formatter;
using AkmlSql.Engine.History;
using AkmlSql.Engine.Navigation;
using AkmlSql.Engine.Parser;
using AkmlSql.Engine.Productivity;
using AkmlSql.Engine.Refactoring;
using AkmlSql.Engine.Safety;
using AkmlSql.Engine.Schema;
using AkmlSql.Engine.Server;
using AkmlSql.Engine.Snippets;
using AkmlSql.Formatting.Profiles;
using Serilog;
#pragma warning disable CA1416

namespace AkmlSql.Engine;

/// <summary>
/// Spec 022 (M0 closure) -- P2 / US2. Composition root for shell-to-engine handlers.
/// Builds every engine service, registers every <see cref="Core.Ipc.MessageTypes"/> with the
/// supplied <see cref="RpcRouter"/>, and -- when history is enabled -- starts the
/// <see cref="HistoryRetentionService"/> on a background task. The retention service is also
/// returned so callers can hold a handle to it.
///
/// <para>Lifted out of the partial-class <c>PipeRpcServer.Handlers.cs</c> so the transport file
/// stays focused on frame I/O and lifecycle. All three transports (named-pipe, in-process,
/// WebSocket) consume the same composition output via <see cref="EngineComposition.Build"/>.</para>
/// </summary>
internal static class EngineHandlerRegistry
{
    public static HistoryRetentionService RegisterAllHandlers(
        RpcRouter router, RpcContext ctx, Handlers.Handshake.HandshakeHandler? handshakeHandler = null,
        Pairing.BearerTokenStore? pairingTokens = null)
    {
        // === Services scoped to this method; handlers capture by closure. ===
        var sessions = ctx.Sessions;
        var parser = ctx.ParserService ?? new TsqlParserService();
        var schemaCache = ctx.SchemaCache;
        var schemaMeta = ctx.SchemaMetadata ?? new SchemaMetadataService();

        var completionEngine = new CompletionEngine(parser);
        // Spec 021 T101: DatabaseProvider stays in AkmlSql.Engine because of its
        // SqlClient dependency. Register it on the engine instance here so the named-pipe
        // path still provides USE-keyword database-list completion.
        completionEngine.RegisterProvider(new Completion.Providers.DatabaseProvider());
        var wildcardHandler = new WildcardExpansionHandler(parser);
        var signatureProvider = new SignatureProvider();
        var quickInfoProvider = new QuickInfoProvider();
        // Spec 042 (T030, T106): the PostgreSQL language services, composed only when the dialect is enabled.
        var pgServices = ctx.EnsureSettings().PostgreSql.Enabled ? new PostgreSql.PgServices() : null;
        // Spec 040 (STY-10): the team style folder, read per use so a changed setting applies
        // after AnalysisSettingsChanged invalidates the cached settings — no restart.
        var formatHandler = new FormatRequestHandler(ProfileManager.CreateDefault(
            () => ctx.EnsureSettings().Formatter.TeamStyleFolder));

        var appDataFolder = AkmlSql.Core.Constants.AppDataPath;
        var personalSnippets = Path.Combine(appDataFolder, "snippets", "personal");
        var builtInSnippets = Path.Combine(AppContext.BaseDirectory, "snippets");
        var teamSnippets = ctx.EnsureSettings().Snippets.TeamFolder;
        var snippetHandler = new SnippetRequestHandler(personalSnippets, builtInSnippets,
            teamFolder: string.IsNullOrEmpty(teamSnippets) ? null : teamSnippets);

        Func<FormatRequestHandler> formatProvider = () => ctx.Team is { WebMode: true } team && team.Mode.IsActivated && Team.Sessions.TeamPrincipal.Current is { } me
            ? team.Content.For(me.UserId).Formatting : formatHandler;
        Func<SnippetRequestHandler> snippetProvider = () => ctx.Team is { WebMode: true } team && team.Mode.IsActivated && Team.Sessions.TeamPrincipal.Current is { } me
            ? team.Content.For(me.UserId).Snippets : snippetHandler;
        var caSettingsLoader = new CaSettingsLoader();
        var ruleRegistry = new RuleRegistry();
        // Process-wide and deliberately unpersisted: the engine runs one process per shell
        // instance, so "this session" ends when the IDE closes.
        var sessionSuppressions = new SessionSuppressionStore();
        var analysisEngine = new AnalysisEngine(parser, ruleRegistry, caSettingsLoader, sessionSuppressions);
        // Spec 042 (US8): the PostgreSQL rules and their analyser, only when the dialect is on. They share the settings loader and the
        // session suppressions with the T-SQL analyser, so .casettings, "everywhere" overrides and "this session" apply to both.
        var pgRuleRegistry = ctx.EnsureSettings().PostgreSql.Enabled ? new AkmlSql.PostgreSql.Analysis.PgRuleRegistry() : null;
        var pgAnalysis = pgRuleRegistry != null
            ? new AkmlSql.PostgreSql.Analysis.PgAnalysisEngine(pgRuleRegistry, caSettingsLoader, sessionSuppressions)
            : null;
        var refactoringEngine = new RefactoringEngine(parser, schemaCache);

        var safetyHandler = new SafetyCheckHandler(parser);
        var productivityHandler = new ProductivityRequestHandler(parser, sessionId => ctx.Sessions.KindOf(sessionId));
        var navigationHandler = new NavigationRequestHandler(schemaCache, sessionId => ctx.Sessions.KindOf(sessionId));
        var crudHandler = new CrudGenerationHandler(schemaCache);
        var scriptAsHandler = new ScriptAsHandler(schemaCache);
        // Spec 036 (US2, FR-014): the timeout row of the failure taxonomy names the CONFIGURED
        // AI timeout, read lazily so AnalysisSettingsChanged invalidation propagates.
        var aiProviderTestHandler = new AiProviderTestHandler(() => ctx.EnsureSettings().Ai.Timeout);

        // Spec 022 (M0 closure) -- P3 / US3 (complete). AiPipelineServices is the sole shared
        // collaborator surface for the seven AiHandlerBase-derived subclasses. It reads settings
        // fresh per call via ctx.EnsureSettings().Ai so the AnalysisSettingsChanged invalidation
        // propagates without an explicit AI refresh hook (FR-013). AiRequestHandler is deleted.
        var aiServices = AiPipelineServices.Build(schemaCache, parser, () => ctx.EnsureSettings().Ai);
        var gridExportService = new GridExportService();

        // History setup (per advisor guidance: build before registering handlers; closures
        // capture historyHandler directly, no lazy field-dereference indirection).
        var historyDb = new HistoryDatabase();
        // Spec 048 (T091): once Team mode has been on, browsers use the Team store's per-user history (ctx.Team.History);
        // the named pipe keeps this classic database.
        var historyHandler = new HistoryRequestHandler(historyDb, ctx.Team?.History);
        var settings = ctx.EnsureSettings();
        if (ctx.Team is { } teamForHistory) teamForHistory.History.RetentionSettings = () => ctx.EnsureSettings().History;
        var historyRetention = new HistoryRetentionService(historyDb, settings.History);
        if (settings.History.Enabled)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await historyDb.InitializeAsync();
                    await historyRetention.StartAsync();
                    Log.Information("History database and retention service started");
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "Failed to initialize history database");
                }
            });
        }

        // SessionTrackerBridge so completion providers (e.g. DatabaseProvider) can resolve
        // the active connection string for a given session without a SessionManager reference.
        Completion.Providers.SessionTrackerBridge.Configure(sessionId =>
        {
            var s = sessions.GetSession(sessionId);
            if (s == null) return null;
            string server = string.Empty;
            try
            {
                var builder = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(s.ConnectionString);
                server = builder.DataSource ?? string.Empty;
            }
            catch { /* ignore — fallback to empty server name */ }
            return new Completion.Providers.ConnectionLookupResult
            {
                ConnectionString = s.ConnectionString,
                DatabaseName = s.DatabaseName,
                ServerName = server
            };
        });

        // LookupSession helper used by AI / Navigation / CRUD / ScriptAs handlers.
        // Moved here from NamedPipeTransport per advisor's guidance -- keeps the transport file
        // focused on its own concerns; the closures below capture it directly.
        Func<string, (string? ConnectionString, string? DatabaseName)> lookupSession = sessionId =>
        {
            var session = sessions.GetSession(sessionId);
            if (session == null || !session.IsConnected) return (null, null);
            return (session.ConnectionString, session.DatabaseName);
        };

        // === Spec 014 stubs (FindUnusedVariables / EncryptedObjectDecryption) ===
        // Spec 030 T058: FindInvalidObjects is now a real handler (sys.sql_expression_dependencies), replacing its stub.
        // Spec 048 (FR-027; review of PR #262, R32): on a web engine a session on a shared connection scans only the databases
        // that connection allows. The named pipe composes it without a check.
        var findInvalidHandler = new Handlers.Refactoring.FindInvalidObjectsHandler(ctx.Team is { WebMode: true }
            ? (sessionId, database) => Team.Connections.TeamConnections.SharedDatabaseRefusal(ctx, sessionId, database)
            : null);
        var findUnusedStub = new Server.Stubs.FindUnusedVariablesHandlerStub();
        var encryptedStub = new Server.Stubs.EncryptedObjectDecryptionHandlerStub();
        router.RegisterRaw(MessageTypes.FindInvalidObjects, (msg, ct) => findInvalidHandler.HandleAsync(msg, lookupSession, ct));
        router.RegisterRaw(MessageTypes.FindUnusedVariables, (msg, ct) => findUnusedStub.HandleAsync(msg, ct));
        router.RegisterRaw(MessageTypes.EncryptedObjectDecryption, (msg, ct) => encryptedStub.HandleAsync(msg, ct));

        // === Completion (4 typed) ===
        router.Register(new Handlers.Completion.CompletionHandler(
            completionEngine, () => ctx.EnsureSettings(), pgServices));
        router.Register(new Handlers.Completion.WildcardExpansionHandler(wildcardHandler, pgServices));
        router.Register(new Handlers.Completion.SignatureHelpHandler(parser, signatureProvider, pgServices));
        router.Register(new Handlers.Completion.QuickInfoHandler(parser, quickInfoProvider, pgServices));

        // === Formatting (10 typed) ===
        router.Register(new Handlers.Formatting.FormatDocumentHandler(formatProvider));
        router.Register(new Handlers.Formatting.FormatSelectionHandler(formatProvider));
        router.Register(new Handlers.Formatting.FormatPreviewHandler(formatProvider));
        router.Register(new Handlers.Formatting.FormatActionHandler(formatProvider));
        router.Register(new Handlers.Formatting.ProfileListHandler(formatProvider));
        router.Register(new Handlers.Formatting.ProfileSaveHandler(formatProvider));
        router.Register(new Handlers.Formatting.ProfileDeleteHandler(formatProvider));
        router.Register(new Handlers.Formatting.ProfileImportHandler(formatProvider));
        router.Register(new Handlers.Formatting.ProfileExportSqlPromptHandler(formatProvider));
        router.Register(new Handlers.Formatting.StyleEditorSchemaHandler(formatProvider));
        router.Register(new Handlers.Formatting.DuplicateProfileHandler(formatProvider));
        router.Register(new Handlers.Formatting.ProfileGetHandler(formatProvider));
        router.Register(new Handlers.Formatting.ProfileRenameHandler(formatProvider));
        router.Register(new Handlers.Formatting.ProfileResetHandler(formatProvider));

        // === Bulk Formatting (2 typed) ===
        router.Register(new Handlers.Formatting.BulkFormatHandler(formatProvider));
        router.Register(new Handlers.Formatting.BulkFormatCancelHandler(formatProvider));

        // === Analysis (4 typed) ===
        router.Register(new Handlers.Analysis.AnalysisHandler(
            analysisEngine, () => ctx.EnsureSettings(), pgAnalysis));
        // Spec 030 T052: Manage Rules dialog catalog. Shares ruleRegistry + caSettingsLoader with
        // AnalysisHandler so the reported enabled/severity match what analysis actually applies.
        router.Register(new Handlers.Analysis.ListAnalysisRulesHandler(
            ruleRegistry, caSettingsLoader, () => ctx.EnsureSettings(), pgRuleRegistry));
        router.Register(new Handlers.Analysis.SessionSuppressionHandler(sessionSuppressions));
        router.Register(new Handlers.Analysis.AnalysisSettingsChangedHandler(() =>
        {
            caSettingsLoader.InvalidateCache();
            // Spec 022 (M0 closure) -- P3 / US3. ctx.InvalidateSettings() is the only refresh
            // hook now; the seven typed AI handlers read settings fresh on every call via
            // Services.SettingsProvider() -> ctx.EnsureSettings().Ai, so the explicit
            // aiHandler.RefreshSettings() call (and the AiRequestHandler class itself) is gone.
            ctx.InvalidateSettings();
            // PR-247 fix: flush stale batch-level cache so the next analysis re-runs rules
            // under the new settings rather than returning diagnostics computed under the old ones.
            analysisEngine.ClearBatchCache();
        }));

        // === Snippets (5 typed) ===
        router.Register(new Handlers.Snippets.SnippetExpandHandler(snippetProvider));
        router.Register(new Handlers.Snippets.SnippetListHandler(snippetProvider));
        router.Register(new Handlers.Snippets.SnippetSaveHandler(snippetProvider));
        router.Register(new Handlers.Snippets.SnippetDeleteHandler(snippetProvider));
        router.Register(new Handlers.Snippets.SnippetImportHandler(snippetProvider));

        // === Refactoring (2 typed, SwallowCancellation = true) ===
        router.Register(new Handlers.Refactoring.RefactorPreviewHandler(refactoringEngine));
        router.Register(new Handlers.Refactoring.RefactorApplyHandler(refactoringEngine));

        // === Schema (6 typed) ===
        var schemaRefreshService = new SchemaRefreshService(sessions, schemaCache, schemaMeta, kind => ctx.SchemaMetadataFor(kind));
        router.Register(new Handlers.Schema.SchemaRefreshHandler(schemaRefreshService.Refresh));
        router.Register(new Handlers.Schema.SchemaStatusHandler());
        router.Register(new Handlers.Schema.SchemaIdentifyHandler(
            databaseLookup: sid => sessions.GetSession(sid)?.DatabaseName,
            identityResolver: sid =>
            {
                var session = sessions.GetSession(sid);
                if (session == null || !session.IsConnected) return null;
                // Spec 042: a PostgreSQL server's identity is pg://host:port, so it can never equal a SQL Server's.
                if (session.Kind == AkmlSql.Core.DatabaseKind.PostgreSql)
                    return Handlers.Schema.SchemaIdentifyHandlerSupport.PostgresIdentity(session.ConnectionString);
                return Handlers.Schema.SchemaIdentifyHandlerSupport
                    .ParseServerFromConnectionString(session.ConnectionString);
            }));
        router.Register(new Handlers.Schema.SchemaChecksumHandler(
            checksumFetcher: sid =>
            {
                var session = sessions.GetSession(sid);
                if (session == null || !session.IsConnected) return null;
                var cache = schemaCache.GetCache(sid, session.DatabaseName);
                if (cache == null) return null;
                int objectCount = 0;
                foreach (var schema in cache.Schemas.Values)
                {
                    objectCount += schema.Objects.Count;
                }
                return $"{cache.Phase}:{objectCount}";
            }));
        router.Register(new Handlers.Schema.SchemaPhaseAHandler(
            phaseLookup: (sid, db) =>
            {
                var session = sessions.GetSession(sid);
                if (session == null || !session.IsConnected) return (null, null);
                var cache = schemaCache.GetCache(sid, db);
                if (cache == null || cache.Phase == PopulationPhase.NotLoaded)
                    return (null, null);
                var bytes = Handlers.Schema.SchemaPhaseSerializer.SerializePhaseA(cache, db);
                var checksum = Handlers.Schema.SchemaPhaseSerializer.ComputeChecksum(cache);
                return (bytes, checksum);
            }));
        router.Register(new Handlers.Schema.SchemaPhaseBHandler(
            phaseLookup: (sid, db) =>
            {
                var session = sessions.GetSession(sid);
                if (session == null || !session.IsConnected) return (null, null);
                var cache = schemaCache.GetCache(sid, db);
                if (cache == null ||
                    cache.Phase == PopulationPhase.NotLoaded ||
                    cache.Phase == PopulationPhase.PhaseA)
                    return (null, null);
                var bytes = Handlers.Schema.SchemaPhaseSerializer.SerializePhaseB(cache, db);
                var checksum = Handlers.Schema.SchemaPhaseSerializer.ComputeChecksum(cache);
                return (bytes, checksum);
            }));

        // === Diagnostics (1 typed) ===
        router.Register(new Handlers.Diagnostics.EngineLogTailHandler());

        // === Control / lifecycle (5 typed) ===
        router.Register(new Handlers.Control.DocumentChangedHandler());
        router.Register(new Handlers.Control.PingHandler());
        router.Register(new Handlers.Control.ShutdownHandler());
        router.Register(new Handlers.Control.ConnectionChangedHandler());
        // Spec 029: validate SQL-auth credential before the shell stores it.
        router.Register(new Handlers.Control.TestSqlConnectionHandler());
        // Spec 042 (FR-105, FR-106): whether a password is remembered for a server and login, and forgetting it. Registered
        // whatever postgreSql.enabled says (spec 043 follow-up, review): it also answers the SQL Server kind, which
        // credentials.sqlserver.v1 always advertises; with the feature off a PostgreSQL request gets the feature-off answer.
        router.Register(new PostgreSql.CredentialHandler(new PostgreSql.PgCredentialResolver(), ctx.EnsureSettings().PostgreSql.Enabled, ctx.Team));
        // Spec 042 (FR-081): literal redaction of PostgreSQL text for the web edition's cloud AI calls (223 -> 224).
        if (ctx.EnsureSettings().PostgreSql.Enabled)
            router.Register(new PostgreSql.RedactHandler());
        router.Register(new Handlers.Control.ListDatabasesHandler());
        // Spec 041 (R26): the toolbar's database selector (217 → 218), advertised as session.database.v1.
        router.Register(new Handlers.Control.ChangeDatabaseHandler());
        // The web edition's Disconnect (225 → 226), advertised as session.disconnect.v1.
        router.Register(new Handlers.Control.SessionDisconnectHandler());

        // === WebSocket bridge handshake (spec 025 US5 wire-up; spec 026 M4 closure auth) ===
        // The HandshakeHandler exists from spec 021 T060. The named-pipe transport doesn't need
        // it, but the WebSocket transport requires it as the first frame on every connection.
        // Spec 026 FR-013a/FR-013b: in LAN mode the host supplies a HandshakeHandler wired
        // (full ctor) to a live PairingService + BearerTokenStore so the PIN is enforced. When
        // null (loopback / named-pipe / no bridge), fall back to the parameterless auto-accept
        // handler — the spec-021 NO_AUTH localhost semantics stay intact.
        router.Register(handshakeHandler ?? new Handlers.Handshake.HandshakeHandler());

        // Spec 047 (ENG-001, pairing.manage.v1): list and revoke the browsers paired with this engine. Registered on every
        // transport; they refuse a named-pipe request and report "no pairing in use" when the engine needs none.
        router.Register(new Handlers.Pairing.PairingListHandler(() => pairingTokens));
        router.Register(new Handlers.Pairing.PairingRevokeHandler(() => pairingTokens));

        // === AI handlers (7 typed via AiHandlerBase subclasses + 1 raw bridge for AiProviderTest) ===
        // Spec 022 P3/US3 complete: all seven user-facing AI messages route through typed
        // AiHandlerBase subclasses. AiProviderTest stays raw -- it's the developer-tool
        // provider-health-check handler, not a user-facing AI message.
        router.Register(new Handlers.Ai.AiTextToSqlHandler(aiServices));
        router.Register(new Handlers.Ai.AiExplainHandler(aiServices));
        router.Register(new Handlers.Ai.AiFixHandler(aiServices));
        router.Register(new Handlers.Ai.AiOptimizeHandler(aiServices));
        router.Register(new Handlers.Ai.AiIndexAnalysisHandler(aiServices));
        router.Register(new Handlers.Ai.AiChatHandler(aiServices));
        router.Register(new Handlers.Ai.AiGhostTextHandler(aiServices));
        router.RegisterRaw(MessageTypes.AiProviderTest, (msg, ct) => aiProviderTestHandler.HandleAsync(msg, ct));

        // AiStreamCancel is a notification-only signal -- ack and drop. The streaming pipeline
        // cancels via per-request CancellationToken at the shell side. When the engine's AI
        // pipeline exposes a streaming-cancel hook this dispatch ties into it.
        router.RegisterRaw(MessageTypes.AiStreamCancel, (msg, ct) =>
        {
            Log.Debug("AiStreamCancel received (requestId={Id})", msg.RequestId);
            return Task.FromResult<RpcMessage?>(null);
        });

        // === History, Productivity, Navigation, CRUD/ScriptAs, GridExport (12 raw) ===
        // Spec 040 (T147): the session-recovery handlers (50–52) are gone — no shell ever sent them;
        // restore on start now reopens queries from SQL History.

        router.RegisterRaw(MessageTypes.SafetyCheck, (msg, ct) => safetyHandler.HandleAsync(msg));

        router.RegisterRaw(MessageTypes.HistoryRecord, (msg, ct) => historyHandler.HandleRecordAsync(msg));
        router.RegisterRaw(MessageTypes.HistorySearch, (msg, ct) => historyHandler.HandleSearchAsync(msg));
        router.RegisterRaw(MessageTypes.HistoryAction, (msg, ct) => historyHandler.HandleActionAsync(msg));

        router.RegisterRaw(MessageTypes.StatementBoundary, (msg, ct) => productivityHandler.HandleStatementBoundaryAsync(msg));
        router.RegisterRaw(MessageTypes.DocumentOutline, (msg, ct) => productivityHandler.HandleDocumentOutlineAsync(msg));

        router.RegisterRaw(MessageTypes.GetObjectDefinition,
            (msg, ct) => navigationHandler.HandleGetObjectDefinitionAsync(msg, lookupSession, ct));
        router.RegisterRaw(MessageTypes.FindReferences,
            (msg, ct) => navigationHandler.HandleFindReferencesAsync(msg, lookupSession, ct));
        // Spec 030 T085: typed ObjectSearch handler (cache keyed by sessionId — fixes the legacy raw path's miss).
        router.Register(new Handlers.Productivity.ObjectSearchHandler());

        router.RegisterRaw(MessageTypes.CrudGeneration, (msg, ct) => crudHandler.HandleAsync(msg, lookupSession, ct));
        router.RegisterRaw(MessageTypes.ScriptAs, (msg, ct) => scriptAsHandler.HandleAsync(msg, lookupSession, ct));

        router.RegisterRaw(MessageTypes.GridExport, (msg, ct) => gridExportService.HandleAsync(msg));

        // === Spec 030 Phase 5: query execution + inline CRUD (3 raw) ===
        // Share the per-session persistent-connection registry (built in EngineComposition.Build) so
        // #temp/SET/USE state persists across executes on the SAME SqlConnection. ExecuteQuery and
        // ApplyChanges also take the schema cache for the is_primary_key cross-check. ExecuteCancel is
        // a notification (ack-and-drop), mirroring AiStreamCancel=78.
        var sessionConnections = ctx.SessionConnections
            ?? new Execution.SessionConnectionRegistry();
        // Spec 041 (R16, R17): the handler splits scripts on GO with the same parser as everything else.
        // Spec 041 (R27): a script's USE re-keys the session the way the database selector does.
        // Spec 048 (T105-T107): in Team mode, what a signed-in user may run and edit, checked before anything runs.
        Team.Statements.IStatementGate? statementGate = ctx.Team is { WebMode: true } guardTeam
            ? new Team.Statements.StatementGuard(guardTeam, sessionId => ctx.Sessions.GetSession(sessionId))
            {
                // Spec 048 (T126, statement-classes.md §5): a shared connection's name and allowed databases, read at each run.
                ConnectionName = s => s.SharedConnectionId is { } id
                    ? guardTeam.Connections.Shared.Get(id)?.Name ?? s.SharedConnectionName ?? "this connection" : "this connection",
                AllowedDatabases = s => s.SharedConnectionId is { } id && guardTeam.Connections.Shared.Get(id) is { AllowedDatabases.Count: > 0 } c
                    ? c.AllowedDatabases : null,
            }
            : null;
        var executeQueryHandler = new Execution.ExecuteQueryHandler(sessionConnections, schemaCache, parser,
            (sessionId, database) => Handlers.Control.ChangeDatabaseHandler.MoveSession(ctx, sessionId, database),
            sessionId => ctx.Sessions.KindOf(sessionId),
            // Spec 042 (FR-043): a PostgreSQL run that changed the catalog reloads that session's schema.
            sessionId => schemaRefreshService.Refresh(new RefreshRequest { SessionId = sessionId }),
            statementGate, ctx.Team);
        var applyChangesHandler = new Execution.ApplyChangesHandler(sessionConnections, sessionId => ctx.Sessions.KindOf(sessionId), statementGate, ctx.Team);
        // Spec 048 (authorization.md §5): the cancel reaches the connection registry directly, so it checks the owner itself.
        var executeCancelHandler = new Execution.ExecuteCancelHandler(sessionConnections,
            sessionId => Team.Access.SessionAccess.Allows(ctx.Sessions, sessionId));
        router.RegisterRaw(MessageTypes.ExecuteQuery,
            (msg, ct) => executeQueryHandler.HandleAsync(msg, lookupSession, ct));
        // Spec 041 (R21): Parse is its own request type (an older engine never sees it — the web sends it
        // only when execute.v2 is advertised). Its reply type (220) is never registered.
        router.RegisterRaw(MessageTypes.ExecuteParse,
            (msg, ct) => executeQueryHandler.HandleAsync(msg, lookupSession, parseOnly: true, ct));
        router.RegisterRaw(MessageTypes.ApplyChanges,
            (msg, ct) => applyChangesHandler.HandleAsync(msg, lookupSession, ct));
        router.RegisterRaw(MessageTypes.ExecuteCancel, (msg, ct) =>
        {
            executeCancelHandler.Handle(msg);
            return Task.FromResult<RpcMessage?>(null);
        });

        // Spec 048 (T079): the saved-queries library, in every composition that has a Team store (the owner's without Team mode).
        if (ctx.Team is { } library)
        {
            router.Register(new Handlers.Team.LibraryHandler(library));
            router.Register(new Handlers.Team.LibraryActionHandler(library));
        }

        // Spec 048 (T059-T061): Team mode — accounts, sessions, the switch and administration — on web-mode engines only.
        if (ctx.Team is { WebMode: true } team) RegisterTeamHandlers(router, team);

        return historyRetention;
    }

    private static void RegisterTeamHandlers(RpcRouter router, Team.TeamServices team)
    {
        router.Register(new Handlers.Team.SignInHandler(team));
        router.Register(new Handlers.Team.SignOutHandler(team));
        router.Register(new Handlers.Team.AccountGetHandler(team));
        router.Register(new Handlers.Team.PasswordChangeHandler(team));
        router.Register(new Handlers.Team.SessionListHandler(team));
        router.Register(new Handlers.Team.SessionEndHandler(team));
        router.Register(new Handlers.Team.TeamStatusHandler(team));
        router.Register(new Handlers.Team.TeamEnableHandler(team));
        router.Register(new Handlers.Team.TeamDisableHandler(team));
        router.Register(new Handlers.Team.UserAdminHandler(team));
        router.Register(new Handlers.Team.RoleAdminHandler(team));
        router.Register(new Handlers.Team.TeamPolicyHandler(team));
        router.Register(new Handlers.Team.DirectoryHandler(team));
        // Spec 048 (US5): shared connections, and each account's connections.
        router.Register(new Handlers.Team.SharedConnectionAdminHandler(team));
        router.Register(new Handlers.Team.ConnectionsListHandler(team));
        router.Register(new Handlers.Team.PersonalConnectionHandler(team));
        router.Register(new Handlers.Team.FolderGrantsHandler(team));
        router.Register(new Handlers.Team.AuditSearchHandler(team));
        router.Register(new Handlers.Team.PreferencesHandler(team));
        router.Register(new Handlers.Team.TeamContentHandler(team));
        router.Register(new Handlers.Team.BackupHandler(team));
    }
}
