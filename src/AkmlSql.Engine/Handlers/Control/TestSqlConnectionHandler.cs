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
    /// Spec 029. Validates a candidate SQL-auth connection string by opening a short-timeout
    /// connection. The shell calls this before persisting a password, so a bad password is never
    /// stored. Never logs the raw connection string — uses ConnectionDiagnostics.Describe.
    /// </summary>
    public sealed class TestSqlConnectionHandler
        : IRpcRequestHandler<TestSqlConnectionRequest, TestSqlConnectionResponse>
    {
        public int RequestMessageType => MessageTypes.TestSqlConnection;
        public int ResponseMessageType => MessageTypes.TestSqlConnectionResult;

        // Opens a SQL Server connection and returns the server's version; a seam so a test can play an accepted login.
        private readonly Func<string, CancellationToken, Task<string>> _openSqlServer;

        public TestSqlConnectionHandler() : this(OpenSqlServerAsync) { }

        internal TestSqlConnectionHandler(Func<string, CancellationToken, Task<string>> openSqlServer)
        {
            _openSqlServer = openSqlServer ?? throw new ArgumentNullException(nameof(openSqlServer));
        }

        public async Task<TestSqlConnectionResponse> HandleAsync(
            TestSqlConnectionRequest request, RpcContext ctx, CancellationToken ct)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));

            // Spec 048 (T124, authorization.md §7): a signed-in Team user's test goes through the Team gate: a shared connection is
            // tested with its stored sign-in (the refusal says why when it is not granted), a personal one needs
            // connections.personal. An administrator's test of a shared connection also says whether its login can change data.
            if (ctx?.Team?.Connections is { } connections && connections.SignedInUser() is { } teamUser)
            {
                var decision = connections.Decide(new TeamConnectRequest(request.ConnectionString, DatabaseKindNames.FromInt(request.Kind),
                    DatabaseIn(request.ConnectionString, DatabaseKindNames.FromInt(request.Kind)), request.SharedConnectionId,
                    request.PersonalConnectionId, request.CopyPasswordFromSessionId, request.PersonalRowVersion), ctx);
                if (decision.Target is not { } target)
                    return new TestSqlConnectionResponse { Ok = false, ErrorMessage = decision.Refusal, ErrorCode = decision.ErrorCode };
                if (target.Kind == DatabaseKind.PostgreSql && ctx.PostgresSchemaMetadata == null)
                    return new TestSqlConnectionResponse { Ok = false, ErrorMessage = DialectErrors.FeatureOffMessage };
                var administrator = ctx.Team.Permissions.Get(teamUser)?.Permissions.Contains(AkmlSql.Core.Team.TeamPermissions.ConnectionsManage) == true;
                return await TestTeamAsync(target, request.RememberPassword, connections, administrator, ct).ConfigureAwait(false);
            }

            if (string.IsNullOrEmpty(request.ConnectionString))
                return new TestSqlConnectionResponse { Ok = false, ErrorMessage = "No connection string supplied." };

            // Spec 042: a PostgreSQL string is tested with the PostgreSQL driver and worded its own way; not at all with the feature off (FR-093).
            if (DatabaseKindNames.FromInt(request.Kind) == DatabaseKind.PostgreSql)
            {
                if (ctx != null && ctx.PostgresSchemaMetadata == null)          // the feature was off when the engine started
                    return new TestSqlConnectionResponse { Ok = false, ErrorMessage = DialectErrors.FeatureOffMessage };
                // Spec 043 follow-up: a new tab's connect is tested with the password of the tab it was opened from (that tab's
                // session, this bridge connection, the same server, user and TLS options); the guard in TestPostgresAsync still runs.
                request.ConnectionString = ConnectionChangedHandler.CopyPassword(request.ConnectionString, request.Kind, request.CopyPasswordFromSessionId, ctx);
                return await TestPostgresAsync(request, ct).ConfigureAwait(false);
            }

            // A SQL Server client alias becomes the server it points at (the guard judges the real target).
            request.ConnectionString = SqlAliasResolution.Apply(request.ConnectionString);

            if (BridgeSqlTargetGuard.Check(request.ConnectionString) is { } refused)
            {
                Log.Warning("TestSqlConnection refused for a bridge request — {ConnDesc}",
                    ConnectionDiagnostics.Describe(request.ConnectionString));
                return new TestSqlConnectionResponse { Ok = false, ErrorMessage = refused };
            }

            // Spec 043 follow-up: a web SQL login with no password typed takes it from the tab it was opened from, or from the
            // engine's remembered logins; with neither the engine says so itself and never sends an empty password to the server.
            var supplied = BridgeSqlPassword.Supply(request.ConnectionString, request.CopyPasswordFromSessionId, ctx);
            request.ConnectionString = supplied.ConnectionString;
            if (supplied.Missing)
                return new TestSqlConnectionResponse
                {
                    Ok = false, ErrorCode = DialectErrors.PasswordRequired,
                    ErrorMessage = "The server needs the password for this login.",
                };

            try
            {
                var serverVersion = await _openSqlServer(request.ConnectionString, ct).ConfigureAwait(false);
                Log.Information("TestSqlConnection ok — {ConnDesc}",
                    ConnectionDiagnostics.Describe(request.ConnectionString));
                // The connect's own test is where a typed password is known to be accepted: remember it now if asked. The reply
                // says whether it was kept (review): a store that cannot be written never turns an accepted login into a failure,
                // and the client never says "remembered" for a password the engine does not hold.
                var remembered = supplied.Typed && SqlServerCredentialResolver.RememberIfRequested(request.ConnectionString, request.RememberPassword);
                return new TestSqlConnectionResponse { Ok = true, ServerVersion = "SQL Server " + serverVersion, Remembered = remembered };
            }
            catch (SqlException sqlEx)
            {
                Log.Warning("TestSqlConnection failed (err={Num} state={State}) — {ConnDesc}",
                    sqlEx.Number, sqlEx.State, ConnectionDiagnostics.Describe(request.ConnectionString));
                // Spec 042 (FR-008): a network failure against PostgreSQL's usual port says to check the kind.
                var wrongKind = PgConnectionFailure.WrongKindForSqlServer(sqlEx.Number, DataSourceOf(request.ConnectionString));
                return new TestSqlConnectionResponse
                {
                    Ok = false, ErrorMessage = wrongKind ?? sqlEx.Message,
                    ErrorCode = sqlEx.Number == 18456 ? DialectErrors.LoginFailed : null,   // the server refused the login
                };
            }
            catch (Exception ex)
            {
                Log.Warning("TestSqlConnection error — {ConnDesc}: {Msg}",
                    ConnectionDiagnostics.Describe(request.ConnectionString), ex.Message);
                return new TestSqlConnectionResponse { Ok = false, ErrorMessage = ex.Message };
            }
        }

        /// <summary>
        /// Spec 042 (T055, FR-002, FR-007): open a PostgreSQL connection, ask the server who it is, close it. A remembered
        /// password is used when the string has none. A bridge request the engine would refuse to open is refused here too,
        /// with the same id as ConnectionChanged. Failures are the server's words plus a hint, never the connection string.
        /// </summary>
        private static async Task<TestSqlConnectionResponse> TestPostgresAsync(TestSqlConnectionRequest request, CancellationToken ct)
        {
            var refusal = PgTargetGuard.Check(request.ConnectionString);
            if (refusal is not null)
            {
                Log.Warning("TestSqlConnection (PostgreSQL) refused for a bridge request — {ConnDesc}",
                    PgConnectionString.Describe(request.ConnectionString));
                return new TestSqlConnectionResponse { Ok = false, ErrorMessage = refusal.Message, ErrorCode = refusal.Code };
            }

            string host = string.Empty;
            int port = 0;
            var attempted = request.ConnectionString;
            try
            {
                var resolved = new PgCredentialResolver().Resolve(request.ConnectionString);
                attempted = resolved.ConnectionString;
                var builder = new NpgsqlConnectionStringBuilder(resolved.ConnectionString);
                host = builder.Host ?? string.Empty;
                port = builder.Port;

                var facts = await PgConnectionFactory.ReadFactsAsync(resolved.ConnectionString, ct).ConfigureAwait(false);
                Log.Information("TestSqlConnection (PostgreSQL) ok — {ConnDesc}", PgConnectionString.Describe(request.ConnectionString));
                return new TestSqlConnectionResponse { Ok = true, ServerVersion = "PostgreSQL " + facts.ServerVersionText };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var failure = await PgConnectionFailure.DescribeAsync(ex, attempted, host, port, ct).ConfigureAwait(false);
                Log.Warning("TestSqlConnection (PostgreSQL) failed ({Type}) — {ConnDesc}",
                    ex.GetType().Name, PgConnectionString.Describe(request.ConnectionString));
                return new TestSqlConnectionResponse { Ok = false, ErrorMessage = failure.Message, ErrorCode = failure.ErrorCode };
            }
        }

        /// <summary>
        /// Spec 048 (T124): the test of a Team target. The string is the gate's (checked, with its password); a password the user
        /// typed for a personal connection is kept once the server accepted it, when they asked, and only for them.
        /// </summary>
        private async Task<TestSqlConnectionResponse> TestTeamAsync(TeamConnectTarget target, bool remember, TeamConnections connections,
            bool administrator, CancellationToken ct)
        {
            try
            {
                ConnectionProbe probe;
                if (target.SharedConnectionId != null)
                    probe = await connections.Resolver.Probe(target.ConnectionString, target.Kind, ct).ConfigureAwait(false);
                else if (target.Kind == DatabaseKind.PostgreSql)
                    probe = new ConnectionProbe("PostgreSQL " + (await PgConnectionFactory.ReadFactsAsync(target.ConnectionString, ct).ConfigureAwait(false)).ServerVersionText, null);
                else
                    probe = new ConnectionProbe("SQL Server " + await _openSqlServer(target.ConnectionString, ct).ConfigureAwait(false), null);

                var remembered = connections.RememberIfRequested(target, remember);
                Log.Information("TestSqlConnection (Team) ok — {Kind}, shared={Shared}", target.Kind, target.SharedConnectionId != null);
                return new TestSqlConnectionResponse
                {
                    Ok = true, ServerVersion = probe.ServerVersion, Remembered = remembered,
                    LoginCanWrite = administrator && target.SharedConnectionId != null ? probe.LoginCanWrite : null,
                };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (SqlException sqlEx)
            {
                Log.Warning("TestSqlConnection (Team) failed (err={Num} state={State})", sqlEx.Number, sqlEx.State);
                return new TestSqlConnectionResponse
                {
                    Ok = false, ErrorMessage = sqlEx.Message, ErrorCode = sqlEx.Number == 18456 ? DialectErrors.LoginFailed : null,
                };
            }
            catch (Exception ex)
            {
                Log.Warning("TestSqlConnection (Team) failed ({Type})", ex.GetType().Name);
                if (target.Kind != DatabaseKind.PostgreSql) return new TestSqlConnectionResponse { Ok = false, ErrorMessage = ex.Message };
                var builder = new NpgsqlConnectionStringBuilder(target.ConnectionString);
                var failure = await PgConnectionFailure.DescribeAsync(ex, target.ConnectionString, builder.Host ?? string.Empty, builder.Port, ct).ConfigureAwait(false);
                return new TestSqlConnectionResponse { Ok = false, ErrorMessage = failure.Message, ErrorCode = failure.ErrorCode };
            }
        }

        /// <summary>The database a browser's string names (null when none or it does not parse).</summary>
        internal static string? DatabaseIn(string? connectionString, DatabaseKind kind)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return null;
            try
            {
                var name = kind == DatabaseKind.PostgreSql
                    ? new NpgsqlConnectionStringBuilder(connectionString).Database
                    : new SqlConnectionStringBuilder(connectionString).InitialCatalog;
                return string.IsNullOrWhiteSpace(name) ? null : name;
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or System.Collections.Generic.KeyNotFoundException)
            {
                return null;
            }
        }

        private static async Task<string> OpenSqlServerAsync(string connectionString, CancellationToken ct)
        {
            await using var conn = new SqlConnection(connectionString);
            await AkmlSql.Engine.Execution.SqlOpen.OpenAsync(conn, ct).ConfigureAwait(false);
            return conn.ServerVersion;
        }

        private static string? DataSourceOf(string connectionString)
        {
            try { return new SqlConnectionStringBuilder(connectionString).DataSource; }
            catch (ArgumentException) { return null; }
        }
    }
}
