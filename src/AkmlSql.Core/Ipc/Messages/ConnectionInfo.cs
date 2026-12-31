using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    [MessagePackObject]
    public class ConnectionInfo : ISessionScoped
    {
        [Key(0)]
        public string SessionId { get; set; } = string.Empty;

        [Key(1)]
        public string ConnectionString { get; set; } = string.Empty;

        [Key(2)]
        public int ServerVersion { get; set; } // 13=2016, 14=2017, 15=2019, 16=2022, 17=2025

        [Key(3)]
        public int EngineEdition { get; set; } // 1-4=on-prem, 5=Azure SQL DB, 8=Azure MI

        [Key(4)]
        public string DatabaseName { get; set; } = string.Empty;

        /// <summary>Spec 042: the <see cref="DatabaseKind"/> of the server (0 SQL Server, 1 PostgreSQL). Absent from older peers = 0.</summary>
        [Key(5)]
        public int Kind { get; set; }

        /// <summary>
        /// Spec 042 (FR-104): save the supplied password in the engine's protected store after a successful open.
        /// The password itself travels only inside <see cref="ConnectionString"/>, never in this flag.
        /// </summary>
        [Key(6)]
        public bool RememberPassword { get; set; }

        /// <summary>
        /// Spec 043 follow-up (<c>session.copy.v1</c>): a new query tab opened on another tab's connection names that tab's
        /// session here and sends its string without the password; the engine takes the password from that session when it is
        /// connected to the same server with the same login (as SSMS's New Query reuses the open connection). Absent = none.
        /// </summary>
        [Key(7)]
        public string? CopyPasswordFromSessionId { get; set; }

        /// <summary>
        /// Spec 048: connect to this administrator-defined shared connection. The engine checks the grant and the allowed databases
        /// and builds the connection string itself; <see cref="ConnectionString"/> is ignored. Engines without <c>team.v1</c> ignore it.
        /// </summary>
        [Key(8)]
        public string? SharedConnectionId { get; set; }

        /// <summary>Spec 048: connect to this personal connection of the signed-in account; the engine supplies its remembered password.</summary>
        [Key(9)]
        public string? PersonalConnectionId { get; set; }

        [Key(10)]
        public long? PersonalRowVersion { get; set; }
    }
}
