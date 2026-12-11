using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    /// <summary>
    /// Shell → Engine (spec 029): validate a SQL-auth connection string by opening a short-timeout
    /// test connection. Carries the password inside the connection string; it travels only over the
    /// ACL'd named pipe and is never logged (the handler logs via ConnectionDiagnostics.Describe).
    /// </summary>
    [MessagePackObject]
    public class TestSqlConnectionRequest
    {
        [Key(0)]
        public string ConnectionString { get; set; } = string.Empty;

        /// <summary>Spec 042: the <see cref="DatabaseKind"/> to test with (0 SQL Server, 1 PostgreSQL).</summary>
        [Key(1)]
        public int Kind { get; set; }

        /// <summary>Spec 043 follow-up: as <see cref="ConnectionInfo.CopyPasswordFromSessionId"/>, for the test a connect starts with.</summary>
        [Key(2)]
        public string? CopyPasswordFromSessionId { get; set; }

        /// <summary>
        /// Spec 043 follow-up (<c>credentials.sqlserver.v1</c>): a web connect's test saves the typed SQL Server password on the
        /// engine once the server accepted it (the test is the open that proves it, so no second login is made for it).
        /// </summary>
        [Key(3)]
        public bool RememberPassword { get; set; }

        /// <summary>Spec 048: test this shared connection with its stored credentials; a refusal says why (no grant, not allowed).</summary>
        [Key(4)]
        public string? SharedConnectionId { get; set; }

        /// <summary>Spec 048: test this personal connection of the signed-in account.</summary>
        [Key(5)]
        public string? PersonalConnectionId { get; set; }

        [Key(6)]
        public long? PersonalRowVersion { get; set; }
    }

    /// <summary>Engine → Shell (spec 029): result of <see cref="TestSqlConnectionRequest"/>.</summary>
    [MessagePackObject]
    public class TestSqlConnectionResponse
    {
        [Key(0)]
        public bool Ok { get; set; }

        /// <summary>SQL error text on failure (e.g. "Login failed for user 'sa'."); null on success.</summary>
        [Key(1)]
        public string? ErrorMessage { get; set; }

        /// <summary>Spec 042 (FR-002): the server's product and version, e.g. <c>PostgreSQL 18.1</c>; null on failure or from older engines.</summary>
        [Key(2)]
        public string? ServerVersion { get; set; }

        /// <summary>Spec 042: a stable id from <see cref="DialectErrors"/> when the failure has one (a password is needed, credentials are required); otherwise null.</summary>
        [Key(3)]
        public string? ErrorCode { get; set; }

        /// <summary>
        /// Spec 043 follow-up (review, <c>credentials.sqlserver.v2</c>): the password the request asked to remember
        /// (<see cref="TestSqlConnectionRequest.RememberPassword"/>) is now in the engine's store. False when it was not asked for,
        /// or the store could not be written: the client must not say it is remembered. Engines that advertise only
        /// <c>credentials.sqlserver.v1</c> (1.26.1022.0927, 1.26.1022.1042) never send it, so a client reads a false here as
        /// "not kept" only from an engine with v2.
        /// </summary>
        [Key(4)]
        public bool Remembered { get; set; }

        /// <summary>
        /// Spec 048 (research R12): for a shared-connection test by an administrator, whether the login can change data on the
        /// default database; null when not checked. The grants editor warns when such a login is granted "read only".
        /// </summary>
        [Key(5)]
        public bool? LoginCanWrite { get; set; }
    }
}
