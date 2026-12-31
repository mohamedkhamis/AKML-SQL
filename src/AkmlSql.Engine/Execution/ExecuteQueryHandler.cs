using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Handlers.Control;
using AkmlSql.Engine.Parser;
using AkmlSql.Engine.PostgreSql;
using AkmlSql.Engine.Schema;
using MessagePack;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Serilog;

namespace AkmlSql.Engine.Execution
{
    /// <summary>
    /// Spec 030 — Phase 5. RAW handler (mirrors <c>NavigationRequestHandler</c>) for ExecuteQuery.
    /// Runs the SQL on the persistent per-session <see cref="SessionConnection"/> (so #temp/SET/USE
    /// state persists), clamps caps to engine ceilings, registers a per-execute CTS for cancel, and
    /// ALWAYS returns a status-bearing <see cref="ExecuteQueryResult"/> envelope echoing the request's
    /// RequestId. It NEVER returns null and NEVER lets an exception escape — a dropped/garbled frame
    /// would hang the browser's SendAsync TCS forever (the bridge correlates strictly by RequestId).
    ///
    /// <para>Spec 041 (research R17–R19, R21) — the script runs as SSMS runs it: split on <c>GO</c>
    /// (<see cref="TsqlParserService.SplitBatches"/>), each batch its own command (a <c>GO n</c> batch n
    /// times) inside the one session gate. A failing batch does not stop the script; a closed connection
    /// skips the rest, a timeout or cancellation stops it. Server errors up to severity 16 arrive as info
    /// messages (the reader keeps going, as SSMS shows the sets before and after an error); every message
    /// and row count is recorded in stream order through <see cref="ExecuteOutcome"/>. The sets read so far
    /// are always returned. Parse (219) sends the same batches under <c>SET PARSEONLY ON</c>, and only a script that
    /// cannot switch that off (<see cref="ParseScriptGuard"/>): it runs nothing, in every mode.</para>
    /// </summary>
    public sealed class ExecuteQueryHandler
    {
        // Engine ceilings (DoS protection — clamped regardless of what the request asks).
        public const int MaxRowsCeiling = ExecuteLimits.MaxRowsCeiling;
        public const int CommandTimeoutCeilingSeconds = ExecuteLimits.CommandTimeoutCeilingSeconds;
        private const int MaxRowsDefault = 1000;
        private const int CommandTimeoutDefaultSeconds = ExecuteLimits.CommandTimeoutDefaultSeconds;

        // CommandBehavior.KeyInfo makes SqlClient prefix the batch with SET NO_BROWSETABLE ON, which a
        // CREATE/ALTER of these must not follow ("must be the first statement in a query batch", N1).
        private static readonly HashSet<string> FirstStatementObjects = new(StringComparer.OrdinalIgnoreCase)
        {
            "PROC", "PROCEDURE", "VIEW", "FUNCTION", "TRIGGER", "SCHEMA", "DEFAULT", "RULE",
        };

        private readonly SessionConnectionRegistry _registry;
        private readonly SchemaCacheManager _schemaCache;
        private readonly TsqlParserService _parser;
        private readonly Action<string, string>? _databaseMoved;
        private readonly Func<string, DatabaseKind> _kindOf;
        private readonly Action<string>? _schemaChanged;
        private readonly PgExecuteRunner _postgresRunner = new();
        private readonly AkmlSql.Engine.Team.Statements.IStatementGate? _gate;
        private readonly ExecutionAudit? _audit;

        /// <param name="databaseMoved">Spec 041 (R27): called with (sessionId, database) when a script's <c>USE</c> left
        /// the session in another database, so the session is re-keyed (its schema cache follows).</param>
        /// <param name="kindOf">Spec 042: the kind of server a session is connected to; a PostgreSQL session is served by
        /// <see cref="PgExecuteRunner"/> and <see cref="PgParseRunner"/>. Null means every session is SQL Server.</param>
        /// <param name="schemaChanged">Spec 042 (FR-043): called with the session id after a PostgreSQL run that changed the catalog,
        /// so the engine reloads that session's schema.</param>
        /// <param name="gate">Spec 048 (T106): in Team mode, what the signed-in user may run — checked before anything runs; a
        /// refusal runs nothing. Null (or no signed-in user) checks nothing. Parse is not checked by it: it runs nothing
        /// (<see cref="ParseScriptGuard"/> sees to that for SQL Server; the PostgreSQL check never touches the server).</param>
        public ExecuteQueryHandler(SessionConnectionRegistry registry, SchemaCacheManager schemaCache, TsqlParserService? parser = null,
            Action<string, string>? databaseMoved = null, Func<string, DatabaseKind>? kindOf = null, Action<string>? schemaChanged = null,
            AkmlSql.Engine.Team.Statements.IStatementGate? gate = null, AkmlSql.Engine.Team.TeamServices? team = null)
        {
            _audit = team == null ? null : new ExecutionAudit(team);
            _gate = gate;
            _schemaChanged = schemaChanged;
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _schemaCache = schemaCache ?? throw new ArgumentNullException(nameof(schemaCache));
            _parser = parser ?? new TsqlParserService();
            _databaseMoved = databaseMoved;
            _kindOf = kindOf ?? (_ => DatabaseKind.SqlServer);
        }

        public Task<RpcMessage?> HandleAsync(
            RpcMessage request,
            Func<string, (string? ConnectionString, string? DatabaseName)> sessionLookup,
            CancellationToken ct) => HandleAsync(request, sessionLookup, parseOnly: false, ct);

        /// <param name="parseOnly">Spec 041 (R21) — check the script's syntax on the server without running
        /// it (<see cref="MessageTypes.ExecuteParse"/>); the reply is <see cref="MessageTypes.ExecuteParseResult"/>.</param>
        public async Task<RpcMessage?> HandleAsync(
            RpcMessage request,
            Func<string, (string? ConnectionString, string? DatabaseName)> sessionLookup,
            bool parseOnly,
            CancellationToken ct)
        {
            long auditId = 0;
            var sw = Stopwatch.StartNew();
            var reply = await HandleCoreAsync(request, sessionLookup, parseOnly, ct,
                (req, connection, database) => auditId = _audit?.Begin(req, connection, database) ?? 0).ConfigureAwait(false);
            if (auditId > 0 && reply?.Payload != null)
            {
                var payload = reply.Payload;
                ExecutionAudit.AfterTheRun("ExecuteQuery", auditId,
                    () => _audit!.Complete(auditId, MessagePackSerializer.Deserialize<ExecuteQueryResult>(payload), sw.ElapsedMilliseconds));
            }
            return reply;
        }

        private async Task<RpcMessage?> HandleCoreAsync(
            RpcMessage request,
            Func<string, (string? ConnectionString, string? DatabaseName)> sessionLookup,
            bool parseOnly,
            CancellationToken ct,
            Action<ExecuteQueryRequest, string, string?> begin)
        {
            int replyType = parseOnly ? MessageTypes.ExecuteParseResult : MessageTypes.ExecuteQueryResult;
            string queryId = string.Empty;
            // Spec 041 (R27): the database the connection is in when the script ends — captured in a finally inside
            // the gated run, after the reader is disposed, so error, timeout and cancel replies carry it too.
            string? currentDatabase = null;
            string? stopped = null;   // AD-17: why the engine stopped the run itself
            try
            {
                if (request.Payload == null)
                    return Respond(request.RequestId, replyType, Err(queryId, ExecuteStatus.Error, "Payload required"));

                var req = MessagePackSerializer.Deserialize<ExecuteQueryRequest>(request.Payload);
                queryId = req.QueryId ?? string.Empty;

                var (connStr, dbName) = sessionLookup(req.SessionId);
                if (string.IsNullOrEmpty(connStr))
                    return Respond(request.RequestId, replyType, Err(queryId, ExecuteStatus.NoConnection, "No active database connection for this session."));

                // Spec 042: a PostgreSQL session has no GO and no T-SQL parser; it runs its own way.
                if (_kindOf(req.SessionId) == DatabaseKind.PostgreSql)
                    return await HandlePostgresAsync(request.RequestId, replyType, req, connStr!, parseOnly, ct, begin).ConfigureAwait(false);

                // A GO line holding anything but a count refuses the whole script, before anything runs; so does a
                // script with more batches than one reply can describe.
                var split = _parser.SplitBatches(req.Sql);
                string? refusal = split.SeparatorError != null ? ExecuteOutcome.SeparatorErrorText
                    : split.Batches.Count > ExecuteOutcome.MaxBatches ? ExecuteOutcome.TooManyBatchesText(split.Batches.Count)
                    : null;
                if (refusal != null)
                {
                    var refused = new ExecuteOutcome();
                    refused.RefuseScript(refusal);
                    var reply = refused.Build(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
                    reply.QueryId = queryId;
                    return Respond(request.RequestId, replyType, reply);
                }

                // Review of PR #262 (R03): Parse runs nothing, with Team mode on or off, so it needs no statement check and no
                // audit entry. That holds only for a script that cannot switch PARSEONLY off: any other is answered here, and
                // nothing of it reaches the server.
                if (parseOnly && ParseScriptGuard.AnswerWithoutServer(split.Batches) is { } answered)
                {
                    answered.QueryId = queryId;
                    return Respond(request.RequestId, replyType, answered);
                }

                // Spec 048 (T106): every statement of every batch is checked before the first one runs — for the connection it
                // will run on (code review of PR #262: a connect in between is refused, not checked against the other one).
                if (!parseOnly && _gate?.Check(req.SessionId, req.Sql, DatabaseKind.SqlServer, runsOn: connStr) is { Count: > 0 } notAllowed)
                    return Respond(request.RequestId, replyType, Refused(queryId, split.Batches, notAllowed, postgres: false));

                // Engine is the authority — clamp caps regardless of the request.
                if (!parseOnly) begin(req, connStr!, dbName);
                int maxRows = Clamp(req.MaxRows, 1, MaxRowsCeiling, MaxRowsDefault);
                int timeoutSec = Clamp(req.CommandTimeoutSeconds, 1, CommandTimeoutCeilingSeconds, CommandTimeoutDefaultSeconds);

                // Opportunistic idle eviction (no background timer; SessionManager has no LRU today).
                _registry.EvictIdle();

                var sessionConn = _registry.GetOrCreate(req.SessionId, connStr!);
                // Spec 041 (R27): a script's USE moves it between databases — each set's primary-key check uses
                // the schema of the database it was read from (looked up once per database per execute).
                var caches = new Dictionary<string, DatabaseCache?>(StringComparer.OrdinalIgnoreCase);
                DatabaseCache? CacheFor(string database)
                {
                    if (!caches.TryGetValue(database, out var cache))
                        caches[database] = cache = _schemaCache.GetCache(req.SessionId, database);
                    return cache;
                }

                // The whole script is bounded, not just each command: a session's connection serves one script at a time, so a
                // script without an end would hold up that session's next run and Apply (Cancel itself is read while it runs, R3).
                long commandRuns = parseOnly ? split.Batches.Count : split.Batches.Sum(b => (long)Math.Min(Math.Max(1, b.RepeatCount), ExecuteOutcome.MaxBatchRepeat));
                var scriptLimit = ExecuteLimits.ScriptTimeLimit(timeoutSec, commandRuns);

                // Per-execute CTS — the transport ct is per-CONNECTION, never per-request. Spec 043 (review of US1): it is
                // registered before the gate, and its token also bounds the wait for the gate and the opening of the connection,
                // so a Cancel (or a closed tab's release) stops this execute wherever it is: queued behind another run, waiting
                // for the server to accept the connection, or running. Registering only once the work started lost a Cancel
                // sent while the connection was still opening, and the whole script then ran.
                using var cts = new CancellationTokenSource();
                using var running = CancellationTokenSource.CreateLinkedTokenSource(ct, cts.Token);
                sessionConn.RegisterQuery(queryId, cts);
                var sw = Stopwatch.StartNew();

                try
                {
                    var (result, wasReset) = await sessionConn.RunExclusiveAsync(
                        connStr!,
                        async (conn, _) =>
                        {
                            try
                            {
                                return await RunScriptAsync(conn, req, split.Batches, maxRows, timeoutSec, scriptLimit, commandRuns, CacheFor, parseOnly, cts.Token).ConfigureAwait(false);
                            }
                            finally
                            {
                                currentDatabase = CurrentDatabaseOf(conn);
                            }
                        },
                        running.Token).ConfigureAwait(false);

                    sw.Stop();
                    result.QueryId = queryId;
                    result.ElapsedMs = sw.ElapsedMilliseconds;
                    result.ConnectionWasReset = wasReset;
                    result.CurrentDatabase = currentDatabase;
                    // Spec 043 (review of US1): with requests answered side by side, the session can be disconnected and connected
                    // again while this run finishes (a reload's reattach, or a connect after the browser gave up waiting). Only a
                    // run on the session's current connection may move the session to the database its script ended in.
                    if (ReferenceEquals(_registry.TryGet(req.SessionId), sessionConn))
                        NoteDatabase(req.SessionId, dbName, currentDatabase);
                    result.ConnectionStamp = ConnectionStamp.Of(DatabaseKind.SqlServer,
                        ReadThrough(req.SessionId, sessionConn, connStr!, dbName, currentDatabase, sessionLookup));
                    return Respond(request.RequestId, replyType, WithStop(result, sessionConn.StoppedReasonOf(queryId)));
                }
                finally
                {
                    stopped = sessionConn.StoppedReasonOf(queryId);
                    sessionConn.CompleteQuery(queryId);
                }
            }
            catch (OperationCanceledException)
            {
                return Respond(request.RequestId, replyType, WithStop(WithDatabase(Err(queryId, ExecuteStatus.Cancelled, "Query cancelled."), currentDatabase), stopped));
            }
            catch (SqlException sqlEx)
            {
                // The connection could not be opened (nothing ran): the old envelope.
                var status = (sqlEx.Number == -2) ? ExecuteStatus.TimedOut : ExecuteStatus.Error;
                return Respond(request.RequestId, replyType, WithDatabase(Err(queryId, status, sqlEx.Message), currentDatabase));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ExecuteQuery failed");
                return Respond(request.RequestId, replyType, WithDatabase(Err(queryId, ExecuteStatus.Error, ex.Message), currentDatabase));
            }
        }

        /// <summary>
        /// Spec 042 (T060): Execute and Parse for a PostgreSQL session. Parse checks the text with the PostgreSQL grammar and
        /// never touches the server. Execute runs on the session's persistent connection under the same gate, cancel registry
        /// and caps as a SQL Server script; the session's transaction state is carried from run to run.
        /// </summary>
        private async Task<RpcMessage?> HandlePostgresAsync(int requestId, int replyType, ExecuteQueryRequest req, string connStr,
            bool parseOnly, CancellationToken ct, Action<ExecuteQueryRequest, string, string?> begin)
        {
            string queryId = req.QueryId ?? string.Empty;

            if (parseOnly)
            {
                var parsed = PgParseRunner.Run(req.Sql);
                parsed.QueryId = queryId;
                return Respond(requestId, replyType, parsed);
            }

            // Spec 048 (T106): checked before the runner sends the first statement.
            if (_gate?.Check(req.SessionId, req.Sql, DatabaseKind.PostgreSql, runsOn: connStr) is { Count: > 0 } notAllowed)
                return Respond(requestId, replyType, Refused(queryId, null, notAllowed, postgres: true));

            int maxRows = Clamp(req.MaxRows, 1, MaxRowsCeiling, MaxRowsDefault);
            begin(req, connStr, null);
            int timeoutSec = Clamp(req.CommandTimeoutSeconds, 1, CommandTimeoutCeilingSeconds, CommandTimeoutDefaultSeconds);
            _registry.EvictIdle();

            var sessionConn = _registry.GetOrCreate(req.SessionId, connStr, DatabaseKind.PostgreSql);
            // As for SQL Server: the cancel reaches this execute from the moment it is known — queued, opening, running.
            using var cts = new CancellationTokenSource();
            using var running = CancellationTokenSource.CreateLinkedTokenSource(ct, cts.Token);
            sessionConn.RegisterQuery(queryId, cts);
            var sw = Stopwatch.StartNew();
            try
            {
                var (result, wasReset) = await sessionConn.RunExclusivePostgresAsync(
                    connStr,
                    async (conn, _) =>
                    {
                        var run = await _postgresRunner.RunAsync(conn, req.Sql, sessionConn.TransactionState, maxRows, timeoutSec, null, cts.Token,
                                _schemaChanged == null ? null : () => _schemaChanged(req.SessionId), req.IncludeProvenance,
                                sessionConn.SchemaChange)
                            .ConfigureAwait(false);
                        sessionConn.TransactionState = (TransactionState)run.TransactionState;
                        return run;
                    },
                    running.Token).ConfigureAwait(false);

                sw.Stop();
                result.QueryId = queryId;
                result.ElapsedMs = sw.ElapsedMilliseconds;
                result.ConnectionWasReset = wasReset;
                result.ConnectionStamp = ConnectionStamp.Of(DatabaseKind.PostgreSql, connStr);
                return Respond(requestId, replyType, WithStop(result, sessionConn.StoppedReasonOf(queryId)));
            }
            catch (OperationCanceledException)
            {
                return Respond(requestId, replyType, WithStop(Err(queryId, ExecuteStatus.Cancelled, "Query cancelled."), sessionConn.StoppedReasonOf(queryId)));
            }
            catch (Exception ex)
            {
                // The connection could not be opened, or the runner failed in a way it does not report itself. Nothing ran.
                // The text is the driver's; it holds no password.
                Log.Warning("PostgreSQL ExecuteQuery failed before running: {Type}", ex.GetType().Name);
                return Respond(requestId, replyType, Err(queryId, ExecuteStatus.Error, ex.Message));
            }
            finally
            {
                sessionConn.CompleteQuery(queryId);
            }
        }

        /// <summary>Spec 048: the reply to a refused script — Error, no sets, one Error line per refused statement (ipc-team.md §5).</summary>
        private static ExecuteQueryResult Refused(string queryId, IReadOnlyList<SqlBatchSpan>? batches,
            IReadOnlyList<AkmlSql.Engine.Team.Statements.StatementRefusal> refusals, bool postgres)
        {
            var outcome = new ExecuteOutcome();
            outcome.RefuseStatements(batches, refusals, postgres);
            var reply = outcome.Build(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            reply.QueryId = queryId;
            return reply;
        }

        /// <summary>UI test 2026-12-29, AD-17: a cancelled reply says when it was the engine that stopped the run, and why.</summary>
        private static ExecuteQueryResult WithStop(ExecuteQueryResult result, string? reason)
        {
            if (reason == null || result.Status != ExecuteStatus.Cancelled) return result;
            result.StoppedReason = reason;
            result.ErrorMessage = reason;
            return result;
        }

        private static ExecuteQueryResult WithDatabase(ExecuteQueryResult result, string? database)
        {
            result.CurrentDatabase = database;
            return result;
        }

        /// <summary>The connection's database, or null when it is closed (nothing to report).</summary>
        private static string? CurrentDatabaseOf(SqlConnection conn)
        {
            try { return conn.State == System.Data.ConnectionState.Open ? conn.Database : null; }
            catch (InvalidOperationException) { return null; }
        }

        /// <summary>
        /// The connection string a run's rows are stamped with. On the session's own connection that is the session's string, read
        /// after a USE re-keyed it: the grid's edits are written through it. UI test 2026-12-29, CN-1: a session connected to
        /// another server while the run finished must not have the rows stamped as its own; they keep the connection the run was
        /// on, in the database it ended in.
        /// </summary>
        private string? ReadThrough(string sessionId, SessionConnection ranOn, string connectionString, string? sessionDatabase, string? currentDatabase,
            Func<string, (string? ConnectionString, string? DatabaseName)> sessionLookup)
        {
            var now = sessionLookup(sessionId).ConnectionString;
            // The session names its new server just before its old connection leaves the registry, so both are asked.
            if (ReferenceEquals(_registry.TryGet(sessionId), ranOn)
                && ConnectionChangedHandler.ServerIdentity(now) == ConnectionChangedHandler.ServerIdentity(connectionString)) return now;
            if (string.IsNullOrEmpty(currentDatabase) || string.Equals(sessionDatabase, currentDatabase, StringComparison.OrdinalIgnoreCase)) return connectionString;
            return new SqlConnectionStringBuilder(connectionString) { InitialCatalog = currentDatabase }.ConnectionString;
        }

        /// <summary>A <c>USE</c> moved the session: re-key it so completion, the Schema panel and the next Apply follow.</summary>
        private void NoteDatabase(string sessionId, string? sessionDatabase, string? currentDatabase)
        {
            if (string.IsNullOrEmpty(currentDatabase) || _databaseMoved == null) return;
            if (string.Equals(sessionDatabase, currentDatabase, StringComparison.OrdinalIgnoreCase)) return;
            try { _databaseMoved(sessionId, currentDatabase!); }
            catch (Exception ex) { Log.Warning(ex, "Re-keying session {Session} to {Db} failed", sessionId, currentDatabase); }
        }

        private enum BatchFate { Ran, ConnectionClosed, TimedOut, Cancelled }

        private async Task<ExecuteQueryResult> RunScriptAsync(
            SqlConnection conn,
            ExecuteQueryRequest req,
            IReadOnlyList<SqlBatchSpan> batches,
            int maxRows,
            int timeoutSec,
            TimeSpan scriptLimit,
            long commandRuns,
            Func<string, DatabaseCache?> cacheFor,
            bool parseOnly,
            CancellationToken cancel)
        {
            var outcome = new ExecuteOutcome();
            outcome.ReserveBatches(batches.Count);
            var reader = new ResultSetReader(() => CurrentDatabaseOf(conn), cacheFor);

            // The script's time limit starts once it holds the connection; reaching it stops the script as a
            // timeout (the user's Cancel stays a cancellation).
            using var limit = new CancellationTokenSource(scriptLimit);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancel, limit.Token);
            var ct = linked.Token;
            bool LimitReached() => limit.IsCancellationRequested && !cancel.IsCancellationRequested;

            void OnInfo(object sender, SqlInfoMessageEventArgs e)
            {
                foreach (SqlError err in e.Errors)
                    outcome.AddServerMessage(err.Number, err.Class, err.State, err.LineNumber, err.Procedure, err.Message);
            }

            // Spec 041 (R18, N5): errors up to severity 16 come through InfoMessage and the reader carries on,
            // as SSMS shows the sets around an error. Scoped to this execute — ApplyChanges relies on
            // exceptions — and safe to toggle because the session gate is held.
            bool previousFireInfo = conn.FireInfoMessageEventOnUserErrors;
            conn.InfoMessage += OnInfo;
            conn.FireInfoMessageEventOnUserErrors = true;
            try
            {
                if (parseOnly)
                {
                    await RunSettingAsync(conn, "SET PARSEONLY ON", timeoutSec, ct).ConfigureAwait(false);
                }

                for (int b = 0; b < batches.Count; b++)
                {
                    var span = batches[b];
                    outcome.BeginBatch(span, parseOnly ? 1 : span.RepeatCount);
                    int repeat = parseOnly ? 1 : outcome.ClampRepeat(span.RepeatCount);
                    bool keyInfo = !parseOnly && req.IncludeProvenance && WantsKeyInfo(span.Text);

                    var sw = Stopwatch.StartNew();
                    if (repeat > 1) outcome.BeginLoop();
                    int completed = 0;
                    var fate = BatchFate.Ran;
                    for (int run = 0; run < repeat; run++)
                    {
                        fate = await RunBatchOnceAsync(conn, span.Text, timeoutSec, maxRows, req.IncludeProvenance, keyInfo, parseOnly, reader, outcome, ct)
                            .ConfigureAwait(false);
                        if (fate != BatchFate.Ran) break;
                        completed++;
                    }
                    if (repeat > 1 && fate == BatchFate.Ran) outcome.EndLoop(completed);
                    outcome.EndBatch(sw.ElapsedMilliseconds);

                    var remaining = batches.Skip(b + 1).ToArray();
                    if (fate == BatchFate.ConnectionClosed)
                    {
                        outcome.SkipRemaining(remaining);
                        break;
                    }
                    if (fate == BatchFate.Cancelled && LimitReached())
                    {
                        outcome.AddEngineError(ExecuteOutcome.ScriptTimeLimitText(scriptLimit, timeoutSec, commandRuns));
                        fate = BatchFate.TimedOut;
                    }
                    if (fate == BatchFate.TimedOut || fate == BatchFate.Cancelled)
                    {
                        outcome.Stop(fate == BatchFate.TimedOut ? ExecuteStatus.TimedOut : ExecuteStatus.Cancelled);
                        outcome.SkipAfterStop(remaining);
                        break;
                    }
                }
            }
            catch (OperationCanceledException) when (LimitReached())
            {
                // Reached the limit outside a batch (SET PARSEONLY ON): the script stops as a timeout.
                outcome.AddEngineError(ExecuteOutcome.ScriptTimeLimitText(scriptLimit, timeoutSec, commandRuns));
                outcome.Stop(ExecuteStatus.TimedOut);
            }
            finally
            {
                if (parseOnly && conn.State == ConnectionState.Open)
                {
                    try
                    {
                        await RunSettingAsync(conn, "SET PARSEONLY OFF", timeoutSec, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        // PARSEONLY is session-sticky: a connection left in it would parse every later execute.
                        // Close it (we hold the gate); the next execute reopens and reports the reset.
                        Log.Warning(ex, "ExecuteParse: SET PARSEONLY OFF failed; closing the session connection.");
                        try { conn.Close(); } catch { /* already broken */ }
                    }
                }
                conn.FireInfoMessageEventOnUserErrors = previousFireInfo;
                conn.InfoMessage -= OnInfo;
            }

            return outcome.Build(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }

        private static async Task<BatchFate> RunBatchOnceAsync(
            SqlConnection conn,
            string text,
            int timeoutSec,
            int maxRows,
            bool includeProvenance,
            bool keyInfo,
            bool parseOnly,
            ResultSetReader reader,
            ExecuteOutcome outcome,
            CancellationToken ct)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = text;
            cmd.CommandTimeout = timeoutSec;

            // Spec 041 (R19): one count per statement, in stream order; nothing under SET NOCOUNT ON.
            void OnStatement(object sender, StatementCompletedEventArgs e) => outcome.AddRowCount(e.RecordCount);
            if (!parseOnly) cmd.StatementCompleted += OnStatement;
            try
            {
                var behavior = keyInfo ? CommandBehavior.KeyInfo : CommandBehavior.Default;
                await using var dataReader = await cmd.ExecuteReaderAsync(behavior, ct).ConfigureAwait(false);
                if (parseOnly)
                {
                    while (await dataReader.NextResultAsync(ct).ConfigureAwait(false)) { /* nothing runs */ }
                }
                else
                {
                    await reader.ReadAllAsync(dataReader, maxRows, includeProvenance, outcome, ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return BatchFate.Cancelled;
            }
            catch (SqlException ex) when (ct.IsCancellationRequested)
            {
                Log.Debug(ex, "ExecuteQuery: cancelled while running.");
                return BatchFate.Cancelled;
            }
            catch (SqlException ex)
            {
                // Errors that still throw: severity 17 and above, and the client's timeout (-2).
                foreach (SqlError err in ex.Errors)
                {
                    if (err.Number == -2) outcome.AddEngineError(ExecuteOutcome.CommandTimeoutText(timeoutSec), 0);
                    else outcome.AddServerMessage(err.Number, err.Class, err.State, err.LineNumber, err.Procedure, err.Message);
                }
                if (ex.Number == -2) return BatchFate.TimedOut;
            }
            finally
            {
                if (!parseOnly) cmd.StatementCompleted -= OnStatement;
            }
            return conn.State == ConnectionState.Open ? BatchFate.Ran : BatchFate.ConnectionClosed;
        }

        private static async Task RunSettingAsync(SqlConnection conn, string sql, int timeoutSec, CancellationToken ct)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.CommandTimeout = timeoutSec;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Spec 041 (X3, N1) — KeyInfo (for the editable grid's provenance) only for a batch that selects
        /// something and does not start with <c>CREATE</c>/<c>ALTER</c> of an object that must come first in
        /// its batch.
        /// </summary>
        internal bool WantsKeyInfo(string batch)
        {
            IList<TSqlParserToken> tokens;
            try { tokens = _parser.GetTokenStream(batch); }
            catch { return false; }

            var significant = tokens.Where(t => t.TokenType != TSqlTokenType.WhiteSpace
                                                && t.TokenType != TSqlTokenType.SingleLineComment
                                                && t.TokenType != TSqlTokenType.MultilineComment
                                                && t.TokenType != TSqlTokenType.EndOfFile);
            // The first four words cover CREATE <object>, ALTER <object> and CREATE OR ALTER <object>.
            var leading = new List<string>(4);
            bool anySelect = false;
            foreach (var t in significant)
            {
                if (leading.Count < 4) leading.Add(t.Text);
                if (t.TokenType == TSqlTokenType.Select) anySelect = true;
                if (anySelect && leading.Count == 4) break;
            }
            if (!anySelect) return false;
            return !CreatesFirstStatementObject(leading);
        }

        /// <summary><c>CREATE</c>, <c>ALTER</c> or <c>CREATE OR ALTER</c> of an object that must be first in its batch.</summary>
        private static bool CreatesFirstStatementObject(IReadOnlyList<string> leading)
        {
            if (leading.Count < 2) return false;
            bool create = leading[0].Equals("CREATE", StringComparison.OrdinalIgnoreCase);
            bool alter = leading[0].Equals("ALTER", StringComparison.OrdinalIgnoreCase);
            if (!create && !alter) return false;
            if (FirstStatementObjects.Contains(leading[1])) return true;
            return create && leading.Count >= 4
                && leading[1].Equals("OR", StringComparison.OrdinalIgnoreCase)
                && leading[2].Equals("ALTER", StringComparison.OrdinalIgnoreCase)
                && FirstStatementObjects.Contains(leading[3]);
        }

        private static int Clamp(int value, int min, int max, int fallbackWhenNonPositive)
        {
            if (value <= 0) value = fallbackWhenNonPositive;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static ExecuteQueryResult Err(string queryId, int status, string message) => new()
        {
            QueryId = queryId,
            Status = status,
            ErrorMessage = message,
        };

        private static RpcMessage Respond(int requestId, int messageType, ExecuteQueryResult result) => new()
        {
            MessageType = messageType,
            RequestId = requestId,
            Payload = MessagePackSerializer.Serialize(result),
        };
    }
}
