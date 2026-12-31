using System;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.PostgreSql;
using MessagePack;
using Microsoft.Data.SqlClient;
using Serilog;

namespace AkmlSql.Engine.Execution
{
    /// <summary>
    /// Spec 030 — Phase 5. RAW handler for ApplyChanges. Runs every grid edit inside ONE explicit
    /// <see cref="SqlTransaction"/> on the SAME persistent <see cref="SessionConnection"/> (so writes
    /// see/extend the live SET/transaction state). RUN-IMMEDIATELY: no type-to-confirm. On any error
    /// the batch rolls back and the per-edit results say which row failed; on full success it commits.
    /// ALWAYS returns a status-bearing envelope (never null) echoing the request RequestId.
    /// </summary>
    public sealed class ApplyChangesHandler
    {
        private readonly SessionConnectionRegistry _registry;
        private readonly Func<string, DatabaseKind> _kindOf;
        private readonly PgApplyRunner _postgresRunner = new();
        private readonly AkmlSql.Engine.Team.Statements.IStatementGate? _gate;
        private readonly AkmlSql.Engine.Team.TeamServices? _team;
        private readonly ExecutionAudit? _audit;

        /// <param name="kindOf">Spec 042: the kind of server a session is connected to; a PostgreSQL session's edits are written by
        /// <see cref="PgApplyRunner"/>. Null means every session is SQL Server.</param>
        /// <param name="gate">Spec 048 (T107): in Team mode, editing needs grid.edit and run.data on the session's connection.</param>
        /// <param name="team">Spec 048: the Team services of a web engine — the audit entry of each Apply, and the allowed
        /// databases of the shared connection its session is on. Null checks and records nothing.</param>
        public ApplyChangesHandler(SessionConnectionRegistry registry, Func<string, DatabaseKind>? kindOf = null,
            AkmlSql.Engine.Team.Statements.IStatementGate? gate = null, AkmlSql.Engine.Team.TeamServices? team = null)
        {
            _team = team;
            _audit = team == null ? null : new ExecutionAudit(team);
            _gate = gate;
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _kindOf = kindOf ?? (_ => DatabaseKind.SqlServer);
        }

        public async Task<RpcMessage?> HandleAsync(
            RpcMessage request,
            Func<string, (string? ConnectionString, string? DatabaseName)> sessionLookup,
            CancellationToken ct)
        {
            // Review of PR #262 (GA1): the entry is written before the edits run, as a statement's is (research R16), so an Apply
            // nobody could record does not run; it is completed once afterwards. R33: a completion that cannot be written
            // never replaces the reply of edits that are already committed.
            long auditId = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var reply = await HandleCoreAsync(request, sessionLookup, ct,
                (req, connection, database) => auditId = _audit?.BeginApply(req, connection, database) ?? 0).ConfigureAwait(false);
            if (auditId > 0 && reply?.Payload != null)
            {
                var payload = reply.Payload;
                ExecutionAudit.AfterTheRun("ApplyChanges", auditId,
                    () => _audit!.CompleteApply(auditId, MessagePackSerializer.Deserialize<ApplyChangesResult>(payload), sw.ElapsedMilliseconds));
            }
            return reply;
        }

        private async Task<RpcMessage?> HandleCoreAsync(
            RpcMessage request,
            Func<string, (string? ConnectionString, string? DatabaseName)> sessionLookup,
            CancellationToken ct,
            Action<ApplyChangesRequest, string, string?> begin)
        {
            try
            {
                if (request.Payload == null)
                    return Respond(request.RequestId, Err(ExecuteStatus.Error, "Payload required"));

                var req = MessagePackSerializer.Deserialize<ApplyChangesRequest>(request.Payload);

                var (connStr, _) = sessionLookup(req.SessionId);
                if (string.IsNullOrEmpty(connStr))
                    return Respond(request.RequestId, Err(ExecuteStatus.NoConnection, "There was no connection to the database."));

                // The rows were read through one connection; the session may since have moved to another server, login,
                // database, kind or engine. Writing them there would update whatever row has the same key.
                var kind = _kindOf(req.SessionId);
                if (!ConnectionStamp.Allows(req.ConnectionStamp, kind, connStr))
                {
                    var refused = Err(ExecuteStatus.Error, ConnectionStamp.StaleMessage);
                    refused.OtherConnection = true;
                    return Respond(request.RequestId, refused);
                }

                if (_gate?.CheckApply(req.SessionId, runsOn: connStr) is { } notPermitted)
                    return Respond(request.RequestId, Err(ExecuteStatus.Error, notPermitted));

                if (CheckSharedDatabase(req) is { } notAllowed)
                    return Respond(request.RequestId, Err(ExecuteStatus.Error, notAllowed));

                if (req.Edits.Length == 0)
                    return Respond(request.RequestId, new ApplyChangesResult { Status = ExecuteStatus.Ok, Results = Array.Empty<CrudEditResult>() });

                begin(req, connStr!, sessionLookup(req.SessionId).DatabaseName);

                if (kind == DatabaseKind.PostgreSql)
                    return await ApplyPostgresAsync(request.RequestId, req, connStr!, ct).ConfigureAwait(false);

                var sessionConn = _registry.GetOrCreate(req.SessionId, connStr!);

                var (result, wasReset) = await sessionConn.RunExclusiveAsync(
                    connStr!,
                    (conn, token) => ApplyOnConnectionAsync(conn, req, token),
                    ct).ConfigureAwait(false);

                // Surface a silent reopen (the persistent connection was found broken and reopened),
                // which would have lost #temp/SET/transaction state the edits may have assumed.
                result.ConnectionWasReset = wasReset;
                return Respond(request.RequestId, result);
            }
            catch (OperationCanceledException)
            {
                return Respond(request.RequestId, Err(ExecuteStatus.Cancelled, "Apply cancelled."));
            }
            catch (SqlException sqlEx)
            {
                return Respond(request.RequestId, Err(ExecuteStatus.Error, sqlEx.Message));
            }
            catch (Exception ex)
            {
                Log.Error(ex, "ApplyChanges failed");
                return Respond(request.RequestId, Err(ExecuteStatus.Error, ex.Message));
            }
        }

        /// <summary>
        /// Review of PR #262 (GA1), spec 048 (FR-027, statement-classes.md §5): the grid names the database of its table
        /// (<see cref="ApplyChangesRequest.BaseCatalog"/>: where a set was read from) and the edits are written with a three-part
        /// name. On a shared connection that database must be one the connection allows, and the grant must still be held —
        /// what Execute, <c>USE</c> and the database selector check. With no database named the edits go to the one the
        /// session is in, which those already keep inside the list. Null: allowed, or nothing to check.
        /// </summary>
        private string? CheckSharedDatabase(ApplyChangesRequest req) =>
            AkmlSql.Engine.Team.Connections.TeamConnections.SharedDatabaseRefusal(_team?.Context, req.SessionId, req.BaseCatalog);

        /// <summary>Spec 042 (T141): the edits of a PostgreSQL session, on its persistent connection under the same gate as its queries.</summary>
        private async Task<RpcMessage?> ApplyPostgresAsync(int requestId, ApplyChangesRequest req, string connStr, CancellationToken ct)
        {
            var sessionConn = _registry.GetOrCreate(req.SessionId, connStr, DatabaseKind.PostgreSql);
            var (result, wasReset) = await sessionConn.RunExclusivePostgresAsync(
                connStr,
                (conn, token) => _postgresRunner.RunAsync(conn, req, sessionConn.TransactionState, token),
                ct).ConfigureAwait(false);

            // A reopened connection lost the user's transaction, session settings and temporary tables.
            result.ConnectionWasReset = wasReset;
            return Respond(requestId, result);
        }

        /// <summary>UI test 2026-12-29, GR-6: the server may have finished a commit whose answer was lost, so "failed" would invite a second
        /// Apply that adds the new rows twice.</summary>
        internal const string CommitUnknownText =
            "The connection to the database server dropped while the changes were being saved, so they may have been saved.";

        internal static async Task<ApplyChangesResult> ApplyOnConnectionAsync(
            SqlConnection conn,
            ApplyChangesRequest req,
            CancellationToken ct)
        {
            var results = new CrudEditResult[req.Edits.Length];
            SqlTransaction? tx = null;
            try
            {
                tx = (SqlTransaction)await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

                // Review round 3 (REV-06, REV-09): when the grid asks for the inserted rows, read the table's key and triggers in
                // the table's own database, then return each row as stored — by its key after the triggers ran, or straight from
                // OUTPUT INSERTED when there is no key and nothing can change it. Otherwise the row comes back null (refresh needed).
                InsertReadBack? readBack = req.ReturnColumns is { Length: > 0 } && Array.Exists(req.Edits, e => e.Op == CrudOp.Insert)
                    ? await InsertReadBack.LoadAsync(conn, tx, req, ct).ConfigureAwait(false)
                    : null;
                bool keyedInsert = readBack is { Key.Count: > 0 };
                bool returnInserted = readBack is { CanReturnRow: true } && !keyedInsert;

                for (int i = 0; i < req.Edits.Length; i++)
                {
                    var edit = req.Edits[i];
                    try
                    {
                        if (await ChangedSinceFetchedAsync(conn, tx, req, edit, ct).ConfigureAwait(false))
                            throw new InvalidOperationException(CrudTexts.RowChanged);
                        await VarcharLetters.CheckAsync(conn, tx, req, edit, ct).ConfigureAwait(false);
                        var variants = await VariantTypes.ReadAsync(conn, tx, req, edit, ct).ConfigureAwait(false);
                        await using var cmd = CrudWriteGenerator.BuildCommand(req, edit, conn, tx, returnInserted, keyedInsert ? readBack : null, variants);

                        if (edit.Op == CrudOp.Insert && keyedInsert)
                        {
                            results[i] = await RunKeyedInsertAsync(cmd, i, ct).ConfigureAwait(false);
                        }
                        else if (edit.Op == CrudOp.Insert && returnInserted)
                        {
                            // INSERT ... OUTPUT INSERTED.<columns> ...; SELECT SCOPE_IDENTITY(); — the stored row, then the identity.
                            string?[]? row = null;
                            string? newId = null;
                            await using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
                            {
                                if (await reader.ReadAsync(ct).ConfigureAwait(false))
                                {
                                    row = new string?[reader.FieldCount];
                                    for (int c = 0; c < reader.FieldCount; c++) row[c] = ResultSetReader.EncodeCellAsFetched(reader, c);
                                }
                                if (await reader.NextResultAsync(ct).ConfigureAwait(false) && await reader.ReadAsync(ct).ConfigureAwait(false))
                                {
                                    var scalar = reader.GetValue(0);
                                    newId = scalar is DBNull ? null : SqlScalarEncoder.Encode(scalar);
                                }
                            }
                            results[i] = new CrudEditResult { Index = i, Ok = true, RowsAffected = 1, NewIdentity = newId, Row = row };
                        }
                        else if (edit.Op == CrudOp.Insert)
                        {
                            // INSERT ...; SELECT SCOPE_IDENTITY(); — ExecuteScalar returns the identity
                            // (or DBNull when the table has no identity column).
                            var scalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                            string? newId = (scalar is null || scalar is DBNull)
                                ? null
                                : SqlScalarEncoder.Encode(scalar);
                            results[i] = new CrudEditResult { Index = i, Ok = true, RowsAffected = 1, NewIdentity = newId };
                        }
                        else
                        {
                            // The UPDATE/DELETE command ends with "SELECT @@ROWCOUNT" (see CrudWriteGenerator),
                            // so read the affected count via ExecuteScalar. @@ROWCOUNT is unaffected by
                            // SET NOCOUNT ON (which ExecuteNonQuery's return value is NOT — it yields -1).
                            var countScalar = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
                            int affected = (countScalar is null or DBNull) ? 0 : Convert.ToInt32(countScalar);
                            // Live QA cycle 2 (H3): the key still matches but a fetched value no longer does — another user
                            // changed the row in between. Say so instead of reporting a key problem.
                            if (affected == 0 && edit.Op == CrudOp.Update && edit.OriginalCells is { Length: > 0 })
                                throw new InvalidOperationException(CrudTexts.RowChanged);
                            if (affected != 1)
                            {
                                // A keyed UPDATE/DELETE must touch EXACTLY one row. Any other count means
                                // the WHERE key wasn't a unique row identifier — fail (and roll back the
                                // batch) rather than silently writing/clearing multiple or zero rows.
                                var opName = edit.Op == CrudOp.Delete ? "DELETE" : "UPDATE";
                                throw new InvalidOperationException(
                                    $"This {opName} affected {affected} row(s); expected exactly 1 " +
                                    "(the key did not identify a single row).");
                            }
                            // Code review of PR #262: the stored row, as PostgreSQL's RETURNING gives it, so a value a trigger
                            // changed reaches the grid and the next edit of the cell is not refused as "changed".
                            string?[]? stored = null;
                            if (edit.Op == CrudOp.Update)
                            {
                                await using var rowRead = CrudWriteGenerator.BuildUpdateReadBack(req, edit, conn, tx);
                                if (rowRead != null) stored = await ReadSingleRowAsync(rowRead, ct).ConfigureAwait(false);
                            }
                            results[i] = new CrudEditResult { Index = i, Ok = true, RowsAffected = affected, Row = stored };
                        }
                    }
                    catch (Exception failure)
                    {
                        var ex = CrudWriteGenerator.InvalidClrValue(edit, failure) ?? failure;
                        // All-or-nothing: roll back, then report EVERY edit as not-Ok. The failed edit
                        // carries the real error; the rest a rolled-back note — so the grid never clears
                        // a row tint for a write that did not persist (earlier edits were rolled back;
                        // trailing edits never ran).
                        await SafeRollbackAsync(tx).ConfigureAwait(false);
                        for (int j = 0; j < results.Length; j++)
                        {
                            results[j] = (j == i)
                                // W3: a cell whose text could not be converted names its column, so the grid can point at it.
                                ? new CrudEditResult { Index = j, Ok = false, Error = ex.Message, Column = (ex as CrudCellException)?.ColumnName }
                                : new CrudEditResult { Index = j, Ok = false, Error = $"Rolled back — edit {i} failed." };
                        }
                        return new ApplyChangesResult
                        {
                            Status = ExecuteStatus.Error,
                            ErrorMessage = $"Edit {i} failed: {ex.Message}",
                            Results = results,
                        };
                    }
                }

                try
                {
                    await tx.CommitAsync(ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (conn.State != System.Data.ConnectionState.Open)
                {
                    Log.Warning(ex, "ApplyChanges: the connection dropped during the commit");
                    return Err(ExecuteStatus.Disconnected, CommitUnknownText);
                }
                return new ApplyChangesResult { Status = ExecuteStatus.Ok, Results = results };
            }
            catch
            {
                await SafeRollbackAsync(tx).ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// The keyed insert's batch ends with the SELECT of the stored row; a trigger that returns rows of its own comes before it, so
        /// the last result set is the one read. Exactly one row is the inserted one; none (an INSTEAD OF trigger wrote elsewhere, or a
        /// trigger changed the key) or several means the grid cannot be told what was stored, and the row is returned as null.
        /// </summary>
        private static async Task<CrudEditResult> RunKeyedInsertAsync(SqlCommand cmd, int index, CancellationToken ct)
        {
            string?[]? row = null;
            await using (var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false))
            {
                do
                {
                    if (reader.FieldCount == 0) continue;
                    row = null;
                    int count = 0;
                    while (await reader.ReadAsync(ct).ConfigureAwait(false))
                    {
                        if (++count > 1) { row = null; continue; }
                        row = new string?[reader.FieldCount];
                        for (int c = 0; c < reader.FieldCount; c++) row[c] = ResultSetReader.EncodeCellAsFetched(reader, c);
                    }
                }
                while (await reader.NextResultAsync(ct).ConfigureAwait(false));
            }
            // An output parameter is filled once the reader is closed.
            var identity = cmd.Parameters[InsertReadBack.IdentityParameter].Value;
            string? newId = identity is null or DBNull ? null : SqlScalarEncoder.Encode(identity);
            return new CrudEditResult { Index = index, Ok = true, RowsAffected = 1, NewIdentity = newId, Row = row };
        }

        /// <summary>UI test 2026-12-29, GR-5: whether a fetched value the UPDATE itself cannot compare (xml, sql_variant…) is another
        /// one now. A row that is gone is left to the UPDATE, which then touches none.</summary>
        private static async Task<bool> ChangedSinceFetchedAsync(SqlConnection conn, SqlTransaction tx, ApplyChangesRequest req, CrudEditDto edit, CancellationToken ct)
        {
            await using var cmd = CrudWriteGenerator.BuildOriginalsRead(req, edit, conn, tx, out var cells);
            if (cmd == null) return false;
            var now = await ReadSingleRowAsync(cmd, ct).ConfigureAwait(false);
            if (now == null) return false;
            for (int c = 0; c < now.Length; c++)
                if (!string.Equals(now[c], cells[c].Value, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>The one row a read-back selects, cells encoded as a result set carries them; null for none or several (a
        /// trigger moved the key; the grid then keeps what it sent).</summary>
        private static async Task<string?[]?> ReadSingleRowAsync(SqlCommand cmd, CancellationToken ct)
        {
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;
            var row = new string?[reader.FieldCount];
            for (int c = 0; c < reader.FieldCount; c++) row[c] = ResultSetReader.EncodeCellAsFetched(reader, c);
            return await reader.ReadAsync(ct).ConfigureAwait(false) ? null : row;
        }

        private static async Task SafeRollbackAsync(SqlTransaction? tx)
        {
            if (tx == null) return;
            try { await tx.RollbackAsync().ConfigureAwait(false); }
            catch (Exception ex) { Log.Debug(ex, "ApplyChanges: rollback failed (non-fatal)."); }
        }

        private static ApplyChangesResult Err(int status, string message) => new()
        {
            Status = status,
            ErrorMessage = message,
            Results = Array.Empty<CrudEditResult>(),
        };

        private static RpcMessage Respond(int requestId, ApplyChangesResult result) => new()
        {
            MessageType = MessageTypes.ApplyChangesResult,
            RequestId = requestId,
            Payload = MessagePackSerializer.Serialize(result),
        };
    }
}
