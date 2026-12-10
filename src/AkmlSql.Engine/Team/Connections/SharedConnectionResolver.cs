using AkmlSql.Core;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Execution;
using AkmlSql.Engine.PostgreSql;
using AkmlSql.Engine.Team.Access;
using Microsoft.Data.SqlClient;

namespace AkmlSql.Engine.Team.Connections;

/// <summary>What a connect, a test or a database list asks for, as the Team connection gate reads it.</summary>
/// <param name="ConnectionString">The browser's string: ignored for a shared connection, and for a personal one but for its typed password.</param>
/// <param name="Database">The database asked for; null or empty for the definition's default.</param>
public sealed record TeamConnectRequest(
    string? ConnectionString, DatabaseKind Kind, string? Database, string? SharedConnectionId, string? PersonalConnectionId, string? CopyFromSessionId, long? PersonalRowVersion = null);

/// <summary>The connection the engine opens for a Team request: always a string the engine built or checked.</summary>
/// <param name="EngineAccount">A shared connection that signs in as the engine's own Windows account.</param>
/// <param name="PasswordTyped">The browser typed the password (a personal connection may remember it once the server accepts it).</param>
public sealed record TeamConnectTarget(
    string ConnectionString, DatabaseKind Kind, string Database, string? SharedConnectionId, string? GrantLevel, bool EngineAccount,
    string? PersonalConnectionId, string? ConnectionName, IReadOnlyList<string> AllowedDatabases, bool PasswordTyped, long? PersonalRowVersion = null);

/// <summary>
/// The gate's answer. <see cref="Applies"/> false: not a Team request (the named pipe, or Team mode not on) — the classic path
/// decides. Otherwise either a <see cref="Target"/> to open or a <see cref="Refusal"/> to show, never both.
/// </summary>
public sealed record TeamConnectDecision(bool Applies, TeamConnectTarget? Target, string? Refusal, string? ErrorCode)
{
    public static TeamConnectDecision Classic { get; } = new(false, null, null, null);

    public static TeamConnectDecision Refuse(string text, string? errorCode = null) => new(true, null, text, errorCode);

    public static TeamConnectDecision Allow(TeamConnectTarget target) => new(true, target, null, null);
}

/// <summary>
/// What a test of a connection found: the server's version and, for SQL Server, whether the login can change data (null when
/// it could not be told) and where that permission comes from (<see cref="LoginWriteScopes"/>).
/// </summary>
public sealed record ConnectionProbe(string ServerVersion, bool? LoginCanWrite, string? WriteScope = null);

/// <summary>
/// Spec 048 (T122, authorization.md §7, research R12, R13): a shared connection for a user. The user must hold a grant on it
/// (directly or through a role; the most generous level wins), the database must be one it allows, and the engine builds the
/// connection string from the definition — a browser string is never used. A PostgreSQL session whose effective rights are
/// read only opens with <c>default_transaction_read_only=on</c>.
/// </summary>
public sealed class SharedConnectionResolver
{
    private readonly SharedConnectionStore _store;
    private readonly ITeamPermissionSource _permissions;

    public SharedConnectionResolver(SharedConnectionStore store, ITeamPermissionSource permissions)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    /// <summary>How a test opens a connection (tests replace it).</summary>
    /// <remarks>The third argument says whether to run the write check (<see cref="LoginCanWriteAsync"/>): only an administrator
    /// is shown its answer, so a user's Test skips it (code review of PR #262: it scanned sys.objects for up to 20 s per Test).</remarks>
    public Func<string, DatabaseKind, bool, CancellationToken, Task<ConnectionProbe>> Probe { get; set; } = ProbeAsync;

    /// <summary>How a Team database list reads the server's databases (tests replace it).</summary>
    public Func<string, DatabaseKind, CancellationToken, Task<List<string>>> ListDatabases { get; set; } = ListDatabasesAsync;

    private static async Task<List<string>> ListDatabasesAsync(string connectionString, DatabaseKind kind, CancellationToken ct)
    {
        if (kind == DatabaseKind.PostgreSql)
            return (await new PgSchemaMetadataService().ListDatabasesStrictAsync(connectionString, ct).ConfigureAwait(false)).ToList();
        await using var conn = new SqlConnection(connectionString);
        await SqlOpen.OpenAsync(conn, ct).ConfigureAwait(false);
        return await Schema.SchemaMetadataService.QueryDatabaseNamesAsync(conn, ct).ConfigureAwait(false);
    }

    /// <summary>The classes a user may run on a connection: their permitted classes, narrowed by the grant level when there is one.</summary>
    public static IReadOnlyCollection<string> EffectiveClasses(IEnumerable<string>? permissions, string? level)
    {
        var role = StatementClasses.AllowedBy(permissions ?? Array.Empty<string>());
        return level == null ? role : role.Intersect(GrantLevels.ClassesOf(level), StringComparer.Ordinal).ToArray();
    }

    /// <summary>Nothing but reading (research R12).</summary>
    public static bool IsReadOnly(IReadOnlyCollection<string> classes) => classes.All(c => c == StatementClasses.Read);

    /// <summary>Whether <paramref name="userId"/>'s sessions on a connection with <paramref name="level"/> are read only.</summary>
    public bool ReadOnlyFor(string userId, string? level) => IsReadOnly(EffectiveClasses(_permissions.Get(userId)?.Permissions, level));

    public TeamConnectDecision Resolve(string userId, string sharedConnectionId, string? database)
    {
        var record = _store.Get(sharedConnectionId);
        // A connection that does not exist and one not granted read the same, so no one learns which ids exist.
        if (record == null || !_store.LevelsFor(userId).TryGetValue(record.Id, out var level))
            return TeamConnectDecision.Refuse(ConnectionTexts.NotGranted);

        var db = string.IsNullOrWhiteSpace(database) ? record.DefaultDatabase : database!;
        if (record.AllowedDatabases.Count > 0)
        {
            var listed = record.AllowedDatabases.FirstOrDefault(d => record.DatabaseComparer.Equals(d, db));
            if (listed == null) return TeamConnectDecision.Refuse(ConnectionTexts.DatabaseNotAllowed(record.Name, db, record.AllowedDatabases));
            db = listed;   // as the administrator wrote it
        }

        var kind = KindOf(record.Kind);
        var connectionString = Build(record, db, record.UsesEngineWindowsAccount ? null : _store.Password(record.Id, record.RowVersion));
        if (kind == DatabaseKind.PostgreSql) connectionString = PgConnectionFactory.WithReadOnly(connectionString, ReadOnlyFor(userId, level));
        return TeamConnectDecision.Allow(new TeamConnectTarget(connectionString, kind, db, record.Id, level, record.UsesEngineWindowsAccount,
            null, record.Name, record.AllowedDatabases, PasswordTyped: false));
    }

    /// <summary>The string of a stored definition, pointed at <paramref name="database"/>.</summary>
    internal static string Build(SharedConnectionRecord r, string database, string? password) =>
        TeamConnectionStrings.For(r.Kind, r.Server, r.Port, database, r.Login, password, r.Options, engineAccount: r.UsesEngineWindowsAccount,
            engineAccountOwner: r.Id);

    /// <summary>
    /// The administrator's Test: the definition as edited (not yet saved, perhaps), with the new password or else the stored
    /// one. For SQL Server it also says whether the login can change data in the default database (R12). The caller
    /// (SharedConnectionAdminHandler) lets the stored one be used only while the definition still names the kind, server,
    /// port and login it was stored for.
    /// </summary>
    public async Task<ConnectionTestDto> TestAsync(SharedConnectionDto dto, string? newPassword, CancellationToken ct)
    {
        if (dto == null) return new ConnectionTestDto { Ok = false, Message = ConnectionTexts.NotFound };
        if (string.IsNullOrWhiteSpace(dto.Server)) return new ConnectionTestDto { Ok = false, Message = ConnectionTexts.ServerRequired };
        var engineAccount = dto.AuthMode == SharedConnectionAuthModes.EngineWindows;
        if (engineAccount && dto.Kind != ConnectionKinds.SqlServer)
            return new ConnectionTestDto { Ok = false, Message = ConnectionTexts.EngineWindowsSqlServerOnly };
        var password = engineAccount ? null
            : !string.IsNullOrEmpty(newPassword) ? newPassword
            : !string.IsNullOrEmpty(dto.Id) && _store.Get(dto.Id) is { } stored && SharedConnectionStore.SameEndpoint(stored, dto)
                ? _store.Password(dto.Id, stored.RowVersion) : null;
        if (!engineAccount && string.IsNullOrEmpty(password)) return new ConnectionTestDto { Ok = false, Message = ConnectionTexts.PasswordRequired };

        var database = string.IsNullOrWhiteSpace(dto.DefaultDatabase)
            ? (dto.Kind == ConnectionKinds.PostgreSql ? "postgres" : "master") : dto.DefaultDatabase.Trim();
        if (dto.Kind == ConnectionKinds.PostgreSql && ConnectionOptions.ValidatePostgreSql(dto.Options) is { } problem)
            return new ConnectionTestDto { Ok = false, Message = problem };
        // An engine-account string built for this test counts as the engine's only while the test runs.
        var testOwner = "test:" + Guid.NewGuid().ToString("N");
        try
        {
            var connectionString = TeamConnectionStrings.For(dto.Kind, dto.Server, dto.Port, database, dto.Login, password,
                ConnectionOptions.Parse(dto.Options), engineAccount, engineAccountOwner: testOwner);
            var probe = await Probe(connectionString, KindOf(dto.Kind), true, ct).ConfigureAwait(false);
            return new ConnectionTestDto
            {
                Ok = true, Message = probe.ServerVersion, LoginCanWrite = probe.LoginCanWrite,
                LoginWriteScope = probe.LoginCanWrite == true ? probe.WriteScope : null,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // The driver's words name the server and login, never the password. Live QA cycle 2 (L2): a network failure leads with
            // what it means for this server; the driver's words follow, for whoever needs the detail.
            return new ConnectionTestDto { Ok = false, Message = TestFailureText(ex, dto.Server) };
        }
        finally
        {
            if (engineAccount) EngineAccountConnections.Forget(testOwner);
        }
    }

    /// <summary>Live QA cycle 2 (L2): the words of a failed Test. A server that can't be reached says so first.</summary>
    internal static string TestFailureText(Exception ex, string? server)
    {
        var name = string.IsNullOrWhiteSpace(server) ? "the server" : server.Trim();
        // Cycle 3: only the network errors mean "can't reach". Severity 20 alone does not: a refused sign-in over shared memory
        // is error 233 at severity 20 ("…established with the server, but then an error occurred during the login process").
        if (ex is Microsoft.Data.SqlClient.SqlException { Number: 233 })
            return $"{name} ended the connection while signing in. Check the login and password. ({ex.Message})";
        var unreachable = ex switch
        {
            Microsoft.Data.SqlClient.SqlException sql => sql.Number is -2 or -1 or 2 or 53 or 11001 or 10060 or 10061,
            Npgsql.NpgsqlException { InnerException: System.Net.Sockets.SocketException or TimeoutException } => true,
            System.Net.Sockets.SocketException => true,
            _ => false,
        };
        return unreachable
            ? $"Can't reach {name}. Check the server name and port, and that it accepts connections from the AKML server. ({ex.Message})"
            : ex.Message;
    }

    internal static DatabaseKind KindOf(string kind) => kind == ConnectionKinds.PostgreSql ? DatabaseKind.PostgreSql : DatabaseKind.SqlServer;

    /// <summary>One query on the default database (R12): can the login insert, update, delete or alter there?</summary>
    internal const string LoginCanWriteQuery =
        "SELECT CAST(CASE WHEN HAS_PERMS_BY_NAME(DB_NAME(), N'DATABASE', N'INSERT') = 1 OR HAS_PERMS_BY_NAME(DB_NAME(), N'DATABASE', N'UPDATE') = 1 " +
        "OR HAS_PERMS_BY_NAME(DB_NAME(), N'DATABASE', N'DELETE') = 1 OR HAS_PERMS_BY_NAME(DB_NAME(), N'DATABASE', N'ALTER') = 1 THEN 1 ELSE 0 END AS bit)";

    /// <summary>
    /// Live QA (QA-05): when the database answer is no, can the login insert, update, delete or alter any user table or view?
    /// A grant on one table, or on a schema, does not show at database scope. <c>HAS_PERMS_BY_NAME</c> on the object counts
    /// schema grants and role membership; <c>sys.objects</c> lists only what the login can see, which includes every object
    /// it holds a permission on. Stops at the first object found.
    /// </summary>
    internal const string LoginCanWriteObjectsQuery =
        "SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM sys.objects AS o JOIN sys.schemas AS s ON s.schema_id = o.schema_id " +
        "CROSS APPLY (SELECT QUOTENAME(s.name) + N'.' + QUOTENAME(o.name) AS name) AS q " +
        "WHERE o.type IN ('U', 'V') AND o.is_ms_shipped = 0 " +
        "AND (HAS_PERMS_BY_NAME(q.name, N'OBJECT', N'INSERT') = 1 OR HAS_PERMS_BY_NAME(q.name, N'OBJECT', N'UPDATE') = 1 " +
        "OR HAS_PERMS_BY_NAME(q.name, N'OBJECT', N'DELETE') = 1 OR HAS_PERMS_BY_NAME(q.name, N'OBJECT', N'ALTER') = 1)) " +
        "THEN 1 ELSE 0 END AS bit)";

    private static async Task<ConnectionProbe> ProbeAsync(string connectionString, DatabaseKind kind, bool checkWrites, CancellationToken ct)
    {
        if (kind == DatabaseKind.PostgreSql)
        {
            var facts = await PgConnectionFactory.ReadFactsAsync(connectionString, ct).ConfigureAwait(false);
            return new ConnectionProbe("PostgreSQL " + facts.ServerVersionText, null);
        }

        await using var conn = new SqlConnection(connectionString);
        await SqlOpen.OpenAsync(conn, ct).ConfigureAwait(false);
        var version = "SQL Server " + conn.ServerVersion;
        if (!checkWrites) return new ConnectionProbe(version, null);
        var (canWrite, scope) = await LoginCanWriteAsync(conn, ct).ConfigureAwait(false);
        return new ConnectionProbe(version, canWrite, scope);
    }

    /// <summary>
    /// The R12 answer on an open SQL Server connection: database scope first, then the tables and views. A failure of the
    /// object check (a timeout on a very large catalog, say) gives "unknown" (null), never "can't write", and never fails the
    /// test: the connection itself worked.
    /// </summary>
    internal static async Task<(bool? CanWrite, string? Scope)> LoginCanWriteAsync(SqlConnection conn, CancellationToken ct)
    {
        try
        {
            if (await ScalarBitAsync(conn, LoginCanWriteQuery, 15, ct).ConfigureAwait(false) is not { } database) return (null, null);
            if (database) return (true, LoginWriteScopes.Database);
            if (await ScalarBitAsync(conn, LoginCanWriteObjectsQuery, 20, ct).ConfigureAwait(false) is not { } objects) return (null, null);
            return objects ? (true, LoginWriteScopes.Objects) : (false, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException && !ct.IsCancellationRequested)
        {
            return (null, null);
        }
    }

    private static async Task<bool?> ScalarBitAsync(SqlConnection conn, string sql, int timeoutSeconds, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = timeoutSeconds;
        return await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false) is bool b ? b : null;
    }
}
