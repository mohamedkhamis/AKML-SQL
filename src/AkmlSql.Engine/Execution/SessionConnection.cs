using System;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core;
using Microsoft.Data.SqlClient;
using Npgsql;
using Serilog;

namespace AkmlSql.Engine.Execution
{
    /// <summary>
    /// Spec 030 — Phase 5. Holds ONE long-lived <see cref="SqlConnection"/> for a single web session so
    /// <c>#temp</c> tables, <c>SET</c> options, <c>USE</c> database, and explicit transactions persist
    /// across Execute runs exactly like SSMS. A per-session <see cref="SemaphoreSlim"/>(1,1) serializes
    /// every execute and every apply (a SqlConnection runs one command at a time and is not
    /// thread-safe). A <see cref="ConcurrentDictionary{TKey,TValue}"/> of CancellationTokenSources
    /// (keyed by app-level QueryId) is the cancel-registry — the transport ct is per-connection, never
    /// per-request, so each execute creates and registers its own CTS.
    ///
    /// <para>Spec 041 (R18): an execute sets <c>FireInfoMessageEventOnUserErrors</c> on this connection for
    /// the duration of its script and restores it before releasing the gate, so an ApplyChanges that runs
    /// next still gets its errors as exceptions.</para>
    ///
    /// <para>Broken-connection handling: if the connection was previously opened but is no longer
    /// <see cref="ConnectionState.Open"/>, the reopen is SURFACED (logged + a flag returned to the
    /// caller) rather than silently swallowed, because a reopened connection loses all
    /// #temp/SET/USE state and silently breaking the SSMS-like guarantee is worse than reporting it.</para>
    /// </summary>
    public sealed class SessionConnection : IAsyncDisposable
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeQueries = new();
        private readonly string _sessionId;

        // UI test 2026-12-29, AD-17: who stopped a query, the first one that did: "" for the user's Cancel, else why the engine
        // did. Kept from the stop until CompleteQuery, so the reply can say it.
        private readonly ConcurrentDictionary<string, string> _stopped = new();
        private string _closeReason = ClosedReason;

        /// <summary>Why a run was stopped when the close that stopped it gave no reason of its own.</summary>
        public const string ClosedReason = "Its connection to the database was closed.";

        private DbConnection? _conn;
        private bool _everOpened;
        private volatile bool _disposeRequested;

        public SessionConnection(string sessionId)
        {
            _sessionId = sessionId ?? string.Empty;
        }

        /// <summary>The connection string this session most recently opened/will open under.</summary>
        public string ConnectionString { get; set; } = string.Empty;

        /// <summary>
        /// Spec 042: which provider the persistent connection uses. The gate, the cancel registry and the idle
        /// sweep are the same for both kinds; only the connection that is opened differs.
        /// </summary>
        public DatabaseKind Kind { get; internal set; } = DatabaseKind.SqlServer;

        /// <summary>
        /// Spec 042 (FR-016, research R9): the transaction state of a PostgreSQL session, tracked per statement by
        /// <c>PgExecuteRunner</c> because the driver exposes none. Read and written only while the gate is held; reset when a
        /// new connection is opened. Always None for SQL Server.
        /// </summary>
        public TransactionState TransactionState { get; set; } = TransactionState.None;

        /// <summary>
        /// Spec 042 (FR-043): whether a run changed the catalog inside a transaction that was still open when it ended, so that the
        /// reload of the schema is owed once that transaction ends. Read and written by <c>PgExecuteRunner</c> while the gate is
        /// held; a new or reopened connection owes nothing. Never set for SQL Server.
        /// </summary>
        public PostgreSql.PgExecuteRunner.PgSchemaChangeState SchemaChange { get; } = new();

        /// <summary>UTC timestamp of the last execute/apply — drives idle eviction.</summary>
        public DateTime LastUsedUtc { get; private set; } = DateTime.UtcNow;

        /// <summary>
        /// Run <paramref name="work"/> with EXCLUSIVE access to the persistent connection. Awaits the
        /// per-session gate (so concurrent executes queue), lazily opens the connection on first use
        /// (or reopens a broken one), stamps <see cref="LastUsedUtc"/>, and hands the live
        /// <see cref="SqlConnection"/> to the callback. Returns the work result plus a
        /// <c>ConnectionWasReset</c> flag (true when a previously-open connection was found broken and
        /// reopened — #temp/SET/USE state was lost) so the handler can surface it on the same call,
        /// race-free.
        /// </summary>
        public Task<(T Result, bool ConnectionWasReset)> RunExclusiveAsync<T>(
            string connectionString,
            Func<SqlConnection, CancellationToken, Task<T>> work,
            CancellationToken ct) =>
            RunCoreAsync(DatabaseKind.SqlServer, connectionString, (conn, token) => work((SqlConnection)conn, token), ct);

        /// <summary>
        /// Spec 042: as <see cref="RunExclusiveAsync{T}"/>, for a PostgreSQL session. A different name, not an
        /// overload, so the existing implicitly-typed SQL Server lambdas keep resolving unambiguously.
        /// </summary>
        public Task<(T Result, bool ConnectionWasReset)> RunExclusivePostgresAsync<T>(
            string connectionString,
            Func<NpgsqlConnection, CancellationToken, Task<T>> work,
            CancellationToken ct) =>
            RunCoreAsync(DatabaseKind.PostgreSql, connectionString, (conn, token) => work((NpgsqlConnection)conn, token), ct);

        private async Task<(T Result, bool ConnectionWasReset)> RunCoreAsync<T>(
            DatabaseKind kind,
            string connectionString,
            Func<DbConnection, CancellationToken, Task<T>> work,
            CancellationToken ct)
        {
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // A waiter that acquired the gate after a dispose was requested must not reopen the
                // connection — bail with a status the handler maps to an error envelope.
                if (_disposeRequested)
                    throw new ObjectDisposedException(nameof(SessionConnection));

                bool wasReset = await EnsureOpenAsync(kind, connectionString, ct).ConfigureAwait(false);
                LastUsedUtc = DateTime.UtcNow;
                var result = await work(_conn!, ct).ConfigureAwait(false);
                LastUsedUtc = DateTime.UtcNow;
                return (result, wasReset);
            }
            finally
            {
                // If a dispose was requested while we held the gate (e.g. a credential change mid-run),
                // tear the connection down HERE — under the gate, after the command finished — rather
                // than letting DisposeAsync yank it out from under the still-running command.
                if (_disposeRequested)
                {
                    try { await DisposeCoreAsync().ConfigureAwait(false); } catch { /* ignore */ }
                }
                _gate.Release();
            }
        }

        /// <summary>
        /// Ensure the connection is open. Returns true when a PREVIOUSLY-opened connection was found
        /// broken and reopened (state loss — surfaced to the user); false for first-open or reuse.
        /// </summary>
        private async Task<bool> EnsureOpenAsync(DatabaseKind kind, string connectionString, CancellationToken ct)
        {
            ConnectionString = connectionString;

            // A run of the other kind on the same session starts from a fresh connection of that kind. That is
            // a switch the user made (a different server), not a broken connection, so it is not reported as a reset.
            if (_conn != null && Kind != kind)
            {
                try { await _conn.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
                _conn = null;
                _everOpened = false;
            }
            Kind = kind;

            if (_conn != null && _conn.State == ConnectionState.Open)
            {
                return false; // reuse — persistence preserved.
            }

            bool wasBroken = _everOpened && _conn != null && _conn.State != ConnectionState.Open;

            if (_conn != null)
            {
                try { await _conn.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
                _conn = null;
            }

            // Open into a LOCAL first; publish to _conn ONLY after a successful open, so a failed open
            // (bad credential / cancel / network) never leaves a half-dead, never-opened connection in
            // the field for the next execute to trip over.
            DbConnection fresh = kind == DatabaseKind.PostgreSql
                ? AkmlSql.Engine.PostgreSql.PgConnectionFactory.Create(connectionString)
                : new SqlConnection(connectionString);
            try
            {
                await SqlOpen.OpenAsync(fresh, ct).ConfigureAwait(false);
            }
            catch
            {
                try { await fresh.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
                throw;
            }
            _conn = fresh;
            _everOpened = true;
            // A transaction belongs to its backend: a new connection starts outside one, and a change the old one held inside a
            // transaction went with it.
            TransactionState = TransactionState.None;
            SchemaChange.Pending = false;

            if (wasBroken)
            {
                Log.Warning(
                    "SessionConnection: reopened a broken connection for session {Session} — #temp/SET/USE state was lost.",
                    _sessionId);
            }

            return wasBroken;
        }

        /// <summary>Register a per-execute CTS so <see cref="TryCancel"/> can signal it by QueryId.</summary>
        public void RegisterQuery(string queryId, CancellationTokenSource cts)
        {
            if (!string.IsNullOrEmpty(queryId))
                _activeQueries[queryId] = cts;
        }

        /// <summary>Drop a completed execute's CTS registration.</summary>
        public void CompleteQuery(string queryId)
        {
            if (string.IsNullOrEmpty(queryId)) return;
            _activeQueries.TryRemove(queryId, out _);
            _stopped.TryRemove(queryId, out _);
        }

        /// <summary>Why the engine stopped this query; null when it did not, or when the user's Cancel came first.</summary>
        public string? StoppedReasonOf(string queryId) =>
            !string.IsNullOrEmpty(queryId) && _stopped.TryGetValue(queryId, out var reason) && reason.Length > 0 ? reason : null;

        private void StopActiveQueries()
        {
            foreach (var kv in _activeQueries)
            {
                _stopped.TryAdd(kv.Key, _closeReason);
                try { kv.Value.Cancel(); } catch { /* ignore */ }
            }
        }

        /// <summary>
        /// Spec 048 (T055, research R8): a query is registered and not yet completed — between <see cref="RegisterQuery"/> and
        /// <see cref="CompleteQuery"/>. A sign-in session with a running query is not idle, and a Team transition gives it its
        /// grace (amendment A2) before the connection is closed.
        /// </summary>
        public bool IsRunning => !_activeQueries.IsEmpty;

        /// <summary>Signal cancellation for an in-flight/queued execute. Returns true when found.</summary>
        public bool TryCancel(string queryId)
        {
            if (!string.IsNullOrEmpty(queryId) && _activeQueries.TryGetValue(queryId, out var cts))
            {
                _stopped.TryAdd(queryId, string.Empty);
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
                return true;
            }
            return false;
        }

        /// <summary>
        /// Attempt a non-blocking dispose for idle eviction. Returns false WITHOUT disposing when the
        /// connection is mid-execute (the gate is held), so eviction never tears down a running query.
        /// </summary>
        public bool TryDisposeIfIdle()
        {
            if (!_gate.Wait(0))
            {
                return false; // busy — skip; it will be revisited on the next opportunistic sweep.
            }
            // Idle gate claimed. Tear the SqlConnection down on a BACKGROUND task so the caller — the
            // opportunistic EvictIdle on the execute hot path — is never blocked on TCP teardown. The
            // old DisposeCoreAsync().GetAwaiter().GetResult() under the gate blocked a thread-pool
            // thread for the duration of the teardown. EvictIdle removes this now-orphaned instance
            // from the registry once we return true, so the gate is released by the background task
            // with no other holder (SemaphoreSlim permits cross-thread release). Mirrors the existing
            // fire-and-forget SessionConnectionRegistry.Dispose(sessionId) pattern.
            _ = Task.Run(async () =>
            {
                try { await DisposeCoreAsync().ConfigureAwait(false); }
                catch (Exception ex) { Log.Warning(ex, "SessionConnection: idle dispose failed for session {Session}", _sessionId); }
                finally { _gate.Release(); }
            });
            return true;
        }

        public ValueTask DisposeAsync() => DisposeAsync(null);

        /// <param name="reason">Told to the runs this stops (<see cref="StoppedReasonOf"/>).</param>
        public async ValueTask DisposeAsync(string? reason)
        {
            if (reason != null) _closeReason = reason;
            _disposeRequested = true;

            // Best-effort acquire so we don't yank the connection out from under a running command.
            bool acquired = await _gate.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            if (!acquired)
            {
                // A command is still in flight. Do NOT dispose the live connection here — that would
                // tear it down mid-command. Cancel the active queries so it aborts promptly; the
                // RunExclusiveAsync finally observes _disposeRequested and disposes under the gate.
                StopActiveQueries();
                return;
            }
            try
            {
                await DisposeCoreAsync().ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// The web edition's Disconnect: stop what is queued, wait (up to <paramref name="wait"/>) for a running command to
        /// finish, then roll back any open transaction and close the connection. Returns whether a transaction was rolled
        /// back. Throws <see cref="TimeoutException"/> when a command still holds the connection after the wait — the
        /// connection is then left as it is (closed later, when that command ends), and the caller says so.
        /// </summary>
        /// <param name="reason">Told to the runs this stops (<see cref="StoppedReasonOf"/>).</param>
        public async Task<bool> CloseAsync(TimeSpan wait, CancellationToken ct, string? reason = null)
        {
            if (reason != null) _closeReason = reason;
            _disposeRequested = true;
            StopActiveQueries();
            if (!await _gate.WaitAsync(wait, ct).ConfigureAwait(false))
                throw new TimeoutException("A statement is still running on the connection.");
            try
            {
                return await DisposeCoreAsync().ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Ends the connection; true when it rolled back an open transaction first. A pooled SqlConnection closed inside a
        /// transaction that a script began goes back to the pool with that transaction — and its locks — still open on the
        /// server until the pool reuses it, so a close always rolls back explicitly. It never commits.
        /// </summary>
        private async Task<bool> DisposeCoreAsync()
        {
            StopActiveQueries();
            foreach (var kv in _activeQueries)
            {
                try { kv.Value.Dispose(); } catch { }
            }
            _activeQueries.Clear();

            bool rolledBack = false;
            if (_conn != null)
            {
                rolledBack = await RollBackOpenTransactionAsync(_conn).ConfigureAwait(false);
                try { await _conn.DisposeAsync().ConfigureAwait(false); } catch { }
                _conn = null;
            }
            TransactionState = TransactionState.None;
            return rolledBack;
        }

        private async Task<bool> RollBackOpenTransactionAsync(DbConnection conn)
        {
            if (conn.State != ConnectionState.Open) return false;
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandTimeout = 10;
                if (conn is SqlConnection)
                {
                    cmd.CommandText = "IF @@TRANCOUNT > 0 BEGIN ROLLBACK TRANSACTION; SELECT 1; END ELSE SELECT 0;";
                    return Convert.ToInt32(await cmd.ExecuteScalarAsync().ConfigureAwait(false)) == 1;
                }
                // PostgreSQL: the runner tracks the state the driver does not expose; a ROLLBACK outside a transaction only warns.
                if (TransactionState == TransactionState.None) return false;
                cmd.CommandText = "ROLLBACK";
                await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                // Closing the connection below still ends the server session for PostgreSQL; for a pooled SQL Server
                // connection, sp_reset_connection rolls back on its next use.
                Log.Warning("SessionConnection: rollback before close failed for session {Session}: {Type}", _sessionId, ex.GetType().Name);
                return false;
            }
        }
    }
}
