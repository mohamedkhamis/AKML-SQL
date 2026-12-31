using AkmlSql.Core.Config;
using AkmlSql.Engine.Parser;
using AkmlSql.Engine.Schema;
using AkmlSql.Engine.Server;
using Serilog;

namespace AkmlSql.Engine
{
    /// <summary>
    /// Spec 021 (web edition) -- M0 transport abstraction.
    /// Spec 022 (M0 closure) -- P1: sole owner of the cached <see cref="AppSettings"/> after this
    /// closure. Per-process shared state passed to every <see cref="Transports.IRpcRequestHandler{TReq,TResp}"/>
    /// invocation by <see cref="RpcRouter"/>. Replaces the per-transport <c>_cachedSettings</c> field
    /// that previously lived on <c>NamedPipeTransport</c> so the same handlers serve every transport with
    /// one cache surface.
    ///
    /// Access pattern: callers go through <see cref="EnsureSettings"/> (idempotent lazy load) and
    /// <see cref="InvalidateSettings"/> (drops the cache; next read re-invokes the loader). The
    /// loader itself is supplied at construction via <see cref="SettingsLoader"/> -- the composition
    /// root wires this to <see cref="ConfigManager.Load"/>; tests supply a stub.
    /// </summary>
    public sealed class RpcContext
    {
        private AppSettings? _cachedSettings;
        private readonly object _settingsLock = new();

        public required SessionManager Sessions { get; init; }
        public required SchemaCacheManager SchemaCache { get; init; }
        public required ILogger Logger { get; init; }

        /// <summary>
        /// On-disk settings loader. Wired by <c>EngineComposition</c> to <see cref="ConfigManager.Load"/>;
        /// tests supply a stub. Must be non-null at construction (the <c>required init</c> modifier
        /// enforces this on a C# 11+ compiler).
        /// </summary>
        public required Func<AppSettings> SettingsLoader { get; init; }

        /// <summary>Optional: needed by ConnectionChanged handler to set the parser's server version.</summary>
        public TsqlParserService? ParserService { get; init; }

        /// <summary>Optional: needed by ConnectionChanged handler to drive Phase A/B background population.</summary>
        public SchemaMetadataService? SchemaMetadata { get; init; }

        /// <summary>
        /// Spec 042: the PostgreSQL catalog provider (<c>pg_catalog</c> queries). Null in contexts that never serve a
        /// PostgreSQL session (most unit tests); <c>EngineComposition.Build</c> assigns it from the settings it has loaded.
        /// </summary>
        public ISchemaMetadataProvider? PostgresSchemaMetadata { get; set; }

        /// <summary>
        /// Spec 042: the catalog provider for a session's database kind, or null when none is registered. SQL Server
        /// callers keep getting the existing <see cref="SchemaMetadata"/> instance.
        /// </summary>
        public ISchemaMetadataProvider? SchemaMetadataFor(AkmlSql.Core.DatabaseKind kind) =>
            kind == AkmlSql.Core.DatabaseKind.PostgreSql ? PostgresSchemaMetadata : SchemaMetadata;

        /// <summary>
        /// Spec 030 — Phase 5. The per-session persistent-connection registry shared by the
        /// ExecuteQuery / ApplyChanges / ConnectionChanged handlers. Non-required so existing test
        /// contexts (which don't exercise execution) still construct; <c>EngineComposition.Build</c>
        /// assigns it before handler registration. Callers null-guard (<c>SessionConnections?.</c>).
        /// </summary>
        public Execution.SessionConnectionRegistry? SessionConnections { get; init; }

        /// <summary>
        /// Spec 048: Team mode and the saved-queries library (the Team store, its secrets and its state). Null in contexts that
        /// serve neither (most unit tests); <c>EngineHost</c> builds one for every engine and passes it to
        /// <see cref="EngineComposition.Build"/>.
        /// </summary>
        public Team.TeamServices? Team { get; init; }

        /// <summary>
        /// Returns the cached <see cref="AppSettings"/>. Calls <see cref="SettingsLoader"/> exactly once
        /// on first invocation; subsequent calls return the same instance until
        /// <see cref="InvalidateSettings"/> is called. Thread-safe via the internal lock.
        /// </summary>
        public AppSettings EnsureSettings()
        {
            // Read into a local: the lock-free fast path must not re-read the field, or a
            // concurrent InvalidateSettings() interleaving between the null check and the
            // return could yield null from this non-nullable method (spec 022 edge case).
            var cached = _cachedSettings;
            if (cached != null) return cached;
            lock (_settingsLock)
            {
                return _cachedSettings ??= SettingsLoader();
            }
        }

        /// <summary>
        /// Drops the cached reference. The next <see cref="EnsureSettings"/> call re-invokes the loader.
        /// Thread-safe; may be called concurrently with <see cref="EnsureSettings"/>.
        /// </summary>
        public void InvalidateSettings()
        {
            lock (_settingsLock) { _cachedSettings = null; }
        }
    }
}
