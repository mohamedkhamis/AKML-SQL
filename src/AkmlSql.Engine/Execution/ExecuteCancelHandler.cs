using System;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using MessagePack;
using Serilog;

namespace AkmlSql.Engine.Execution
{
    /// <summary>
    /// Spec 030 — Phase 5. NOTIFICATION handler (registered via RegisterRaw returning a null frame,
    /// like AiStreamCancel=78). Signals the per-session CancellationTokenSource for a QueryId.
    ///
    /// <para>Spec 043 (research R3): the WebSocket transport answers a browser's requests side by side and reads notifications
    /// while a request runs, so this cancel reaches an execute that is RUNNING, not only one still queued on the session gate:
    /// the CTS is linked into the command, SqlClient (or Npgsql) asks the server to stop the statement, and the batches after it
    /// are skipped (RunningStatementCancelIntegrationTests). The execute registers its CTS as soon as it is read, so a cancel
    /// also stops one still queued behind another run on the session or still waiting for its connection to open. The
    /// execute's time limit and the row/byte caps still bound a runaway script.</para>
    /// </summary>
    public sealed class ExecuteCancelHandler
    {
        private readonly SessionConnectionRegistry _registry;
        private readonly Func<string, bool> _mayUse;

        /// <param name="mayUse">Spec 048 (authorization.md §5): whether the caller may use a session; another user's query is
        /// never cancelled. Null allows every session.</param>
        public ExecuteCancelHandler(SessionConnectionRegistry registry, Func<string, bool>? mayUse = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _mayUse = mayUse ?? (_ => true);
        }

        public void Handle(RpcMessage request)
        {
            try
            {
                if (request.Payload == null) return;
                var req = MessagePackSerializer.Deserialize<ExecuteCancelRequest>(request.Payload);
                if (!_mayUse(req.SessionId))
                {
                    Log.Information("ExecuteCancel: ignored: session {Session} is not the caller's", req.SessionId);
                    return;
                }
                var conn = _registry.TryGet(req.SessionId);
                bool found = conn != null && conn.TryCancel(req.QueryId);
                Log.Debug("ExecuteCancel: session={Session} queryId={QueryId} found={Found}",
                    req.SessionId, req.QueryId, found);
            }
            catch (Exception ex)
            {
                // Notification — ack and drop. Never throw out of a fire-and-forget path.
                Log.Debug(ex, "ExecuteCancel: ignored malformed/late cancel.");
            }
        }
    }
}
