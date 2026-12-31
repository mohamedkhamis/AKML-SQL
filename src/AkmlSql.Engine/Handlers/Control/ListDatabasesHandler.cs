using System;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core;
using AkmlSql.Core.Connections;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.PostgreSql;
using AkmlSql.Engine.Schema;
using AkmlSql.Engine.Team.Connections;
using AkmlSql.Engine.Transports;
using Microsoft.Data.SqlClient;
using Npgsql;
using Serilog;

namespace AkmlSql.Engine.Handlers.Control
{
    /// <summary>
    /// Spec 030. Enumerates the user-accessible databases on a server for the Connect-to-SQL-Server
    /// dialog's database dropdown. Opens a short-timeout connection (typically to <c>master</c>) and
    /// returns the online, accessible catalogs. Surfaces auth/connectivity errors precisely (unlike
    /// <see cref="SchemaMetadataService.ListDatabasesAsync"/>, which swallows them for the completion
    /// path) so the dialog can tell "no databases" from "wrong password". Never logs the raw
    /// connection string — uses ConnectionDiagnostics.Describe.
    /// </summary>
    public sealed class ListDatabasesHandler
        : IRpcRequestHandler<ListDatabasesRequest, ListDatabasesResponse>
    {
        public int RequestMessageType => MessageTypes.ListDatabases;
        public int ResponseMessageType => MessageTypes.ListDatabasesResult;

        public async Task<ListDatabasesResponse> HandleAsync(
            ListDatabasesRequest request, RpcContext ctx, CancellationToken ct)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            // Spec 048 (T124): a signed-in Team user lists through the Team gate, and a shared connection's list is limited to
            // the databases it allows.
            if (ctx?.Team?.Connections is { } connections && connections.SignedInUser() != null)
                return await ListTeamAsync(request, ctx, connections, ct).ConfigureAwait(false);

            // Spec 042 (T081): the kind is the session's when there is one, otherwise the request's.
            var kind = !string.IsNullOrEmpty(request.SessionId) && ctx?.Sessions.GetSession(request.SessionId!) is { } known
                ? known.Kind
                : DatabaseKindNames.FromInt(request.Kind);
            if (kind == DatabaseKind.PostgreSql)
            {
                if (ctx != null && ctx.PostgresSchemaMetadata == null)                   // FR-093: the feature was off when the engine started
                    return new ListDatabasesResponse { Ok = false, ErrorMessage = DialectErrors.FeatureOffMessage };
                return await ListPostgresAsync(request, ctx, ct).ConfigureAwait(false);
            }

            // Spec 041 (R25): the database selector lists with the connection the engine already holds, so the
            // browser never resends a password. The alias and the guard below judge it like any other request.
            if (string.IsNullOrEmpty(request.ConnectionString) && !string.IsNullOrEmpty(request.SessionId))
            {
                var session = ctx?.Sessions.GetSession(request.SessionId!);
                if (session == null || !session.IsConnected || string.IsNullOrEmpty(session.ConnectionString))
                    return new ListDatabasesResponse { Ok = false, ErrorMessage = "The session is not connected to SQL Server." };
                request.ConnectionString = session.ConnectionString;
            }

            if (string.IsNullOrEmpty(request.ConnectionString))
                return new ListDatabasesResponse { Ok = false, ErrorMessage = "No connection string supplied." };

            var connDesc = ConnectionDiagnostics.Describe(request.ConnectionString);
            // A SQL Server client alias becomes the server it points at (the guard judges the real target).
            request.ConnectionString = SqlAliasResolution.Apply(request.ConnectionString);

            if (BridgeSqlTargetGuard.Check(request.ConnectionString) is { } refused)
            {
                Log.Warning("ListDatabases refused for a bridge request — {ConnDesc}", connDesc);
                return new ListDatabasesResponse { Ok = false, ErrorMessage = refused };
            }

            // Spec 043 follow-up (review): the password comes from where ConnectionChanged and TestSqlConnection take it — the
            // tab a new one was opened from (key 3), else the engine's remembered logins — and an empty one never goes to the server.
            var supplied = BridgeSqlPassword.Supply(request.ConnectionString, request.CopyPasswordFromSessionId, ctx);
            request.ConnectionString = supplied.ConnectionString;
            if (supplied.Missing)
                return new ListDatabasesResponse { Ok = false, ErrorMessage = "Enter the password for this login, then refresh the list.", ErrorCode = DialectErrors.PasswordRequired };

            try
            {
                await using var conn = new SqlConnection(request.ConnectionString);
                await AkmlSql.Engine.Execution.SqlOpen.OpenAsync(conn, ct);

                // Shared projection with USE-completion — single home for the query in
                // SchemaMetadataService: online + accessible only, user DBs before the system four.
                var names = await SchemaMetadataService.QueryDatabaseNamesAsync(conn, ct);

                Log.Information("ListDatabases ok — {Count} databases ({ConnDesc})", names.Count, connDesc);
                return new ListDatabasesResponse { Ok = true, Databases = names };
            }
            catch (SqlException sqlEx)
            {
                Log.Warning("ListDatabases failed (err={Num} state={State}) — {ConnDesc}",
                    sqlEx.Number, sqlEx.State, connDesc);
                return new ListDatabasesResponse { Ok = false, ErrorMessage = sqlEx.Message };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Warning("ListDatabases error — {ConnDesc}: {Msg}", connDesc, ex.Message);
                return new ListDatabasesResponse { Ok = false, ErrorMessage = ex.Message };
            }
        }

        /// <summary>
        /// Spec 048 (T124, authorization.md §7): the list for a signed-in Team user. With a session and no string, the session's
        /// own connection (already decided when it connected); otherwise the target the Team gate decides — a shared connection
        /// with its stored sign-in, a personal one, or a typed string. A shared connection lists only its allowed databases.
        /// </summary>
        private static async Task<ListDatabasesResponse> ListTeamAsync(ListDatabasesRequest request, RpcContext ctx, TeamConnections connections, CancellationToken ct)
        {
            string connectionString;
            DatabaseKind kind;
            IReadOnlyList<string> allowed;
            var bySession = string.IsNullOrEmpty(request.ConnectionString) && string.IsNullOrEmpty(request.SharedConnectionId)
                && string.IsNullOrEmpty(request.PersonalConnectionId) && !string.IsNullOrEmpty(request.SessionId);
            if (bySession)
            {
                var session = ctx.Sessions.GetSession(request.SessionId!);
                if (session == null || !session.IsConnected || string.IsNullOrEmpty(session.ConnectionString))
                    return new ListDatabasesResponse { Ok = false, ErrorMessage = "The session is not connected." };
                connectionString = session.ConnectionString;
                kind = session.Kind;
                allowed = session.SharedConnectionId is { } sharedId ? connections.Shared.Get(sharedId)?.AllowedDatabases ?? Array.Empty<string>() : Array.Empty<string>();
            }
            else
            {
                var decision = connections.Decide(new TeamConnectRequest(request.ConnectionString, DatabaseKindNames.FromInt(request.Kind), null,
                    request.SharedConnectionId, request.PersonalConnectionId, request.CopyPasswordFromSessionId, request.PersonalRowVersion), ctx);
                if (decision.Target is not { } target)
                    return new ListDatabasesResponse { Ok = false, ErrorMessage = decision.Refusal, ErrorCode = decision.ErrorCode };
                connectionString = target.ConnectionString;
                kind = target.Kind;
                allowed = target.AllowedDatabases;
            }

            if (kind == DatabaseKind.PostgreSql && ctx.PostgresSchemaMetadata == null)
                return new ListDatabasesResponse { Ok = false, ErrorMessage = DialectErrors.FeatureOffMessage };

            try
            {
                var names = await connections.Resolver.ListDatabases(connectionString, kind, ct).ConfigureAwait(false);
                if (allowed.Count > 0) names = names.Where(n => allowed.Contains(n, kind == DatabaseKind.PostgreSql ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)).ToList();
                return new ListDatabasesResponse { Ok = true, Databases = names };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (SqlException sqlEx)
            {
                Log.Warning("ListDatabases (Team) failed (err={Num})", sqlEx.Number);
                return new ListDatabasesResponse { Ok = false, ErrorMessage = sqlEx.Message };
            }
            catch (Exception ex)
            {
                Log.Warning("ListDatabases (Team) failed ({Type})", ex.GetType().Name);
                if (kind != DatabaseKind.PostgreSql) return new ListDatabasesResponse { Ok = false, ErrorMessage = ex.Message };
                var builder = new NpgsqlConnectionStringBuilder(connectionString);
                var failure = await PgConnectionFailure.DescribeAsync(ex, connectionString, builder.Host ?? string.Empty, builder.Port, ct).ConfigureAwait(false);
                return new ListDatabasesResponse { Ok = false, ErrorMessage = failure.Message, ErrorCode = failure.ErrorCode };
            }
        }

        /// <summary>
        /// Spec 042 (FR-030): the databases of a PostgreSQL server the role may connect to, templates left out. With a session the
        /// engine's own connection string is used (the browser never resends a password); without one the request's string is,
        /// after the same guard as every bridge request, with the password of the tab a new one was opened from or a remembered
        /// one filled in. A failure is the server's words and a hint (a refused password carries <c>postgresql.login-failed</c>),
        /// never the connection string.
        /// </summary>
        private static async Task<ListDatabasesResponse> ListPostgresAsync(ListDatabasesRequest request, RpcContext? ctx, CancellationToken ct)
        {
            var connectionString = request.ConnectionString;
            if (string.IsNullOrEmpty(connectionString) && !string.IsNullOrEmpty(request.SessionId))
            {
                var session = ctx?.Sessions.GetSession(request.SessionId!);
                if (session == null || !session.IsConnected || string.IsNullOrEmpty(session.ConnectionString))
                    return new ListDatabasesResponse { Ok = false, ErrorMessage = "The session is not connected to a PostgreSQL server." };
                connectionString = session.ConnectionString;
            }
            if (string.IsNullOrEmpty(connectionString))
                return new ListDatabasesResponse { Ok = false, ErrorMessage = "No connection string supplied." };

            if (PgTargetGuard.Check(connectionString) is { } refusal)
            {
                Log.Warning("ListDatabases (PostgreSQL) refused for a bridge request - {ConnDesc}", PgConnectionString.Describe(connectionString));
                return new ListDatabasesResponse { Ok = false, ErrorMessage = refusal.Message, ErrorCode = refusal.Code };
            }

            // Spec 043 follow-up (review): a new tab's dialog lists with the password of the tab it was opened from, as its
            // test and its connect do; a remembered password is filled in below when there is still none.
            connectionString = ConnectionChangedHandler.CopyPassword(connectionString, (int)DatabaseKind.PostgreSql, request.CopyPasswordFromSessionId, ctx);

            string host = string.Empty;
            int port = 0;
            var attempted = connectionString;
            try
            {
                var resolved = new PgCredentialResolver().Resolve(connectionString).ConnectionString;
                attempted = resolved;
                var builder = new NpgsqlConnectionStringBuilder(resolved);
                host = builder.Host ?? string.Empty;
                port = builder.Port;

                var names = await new PgSchemaMetadataService().ListDatabasesStrictAsync(resolved, ct).ConfigureAwait(false);
                Log.Information("ListDatabases (PostgreSQL) ok - {Count} databases ({ConnDesc})", names.Count, PgConnectionString.Describe(connectionString));
                return new ListDatabasesResponse { Ok = true, Databases = names };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failure = await PgConnectionFailure.DescribeAsync(ex, attempted, host, port, ct).ConfigureAwait(false);
                Log.Warning("ListDatabases (PostgreSQL) failed ({Type}) - {ConnDesc}", ex.GetType().Name, PgConnectionString.Describe(connectionString));
                return new ListDatabasesResponse { Ok = false, ErrorMessage = failure.Message, ErrorCode = failure.ErrorCode };
            }
        }
    }
}
