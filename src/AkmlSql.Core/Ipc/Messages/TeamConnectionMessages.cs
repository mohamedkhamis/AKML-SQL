using System;
using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    // Spec 048 (team.v1) — the connections a signed-in account may use. Keys exactly as
    // specs/048-web-user-management/contracts/ipc-team.md §4.5; append-only from here on. No password is ever sent to a browser.

    /// <summary>Web → Engine (267): the shared connections granted to the account and its personal connections.</summary>
    [MessagePackObject]
    public class ConnectionsListRequest
    {
    }

    /// <summary>Engine → Web (268).</summary>
    [MessagePackObject]
    public class ConnectionsListResponse
    {
        [Key(0)] public SharedConnectionSummaryDto[] Shared { get; set; } = Array.Empty<SharedConnectionSummaryDto>();

        [Key(1)] public PersonalConnectionDto[] Personal { get; set; } = Array.Empty<PersonalConnectionDto>();

        /// <summary>The account holds connections.personal.</summary>
        [Key(2)] public bool CanAddPersonal { get; set; }
    }

    [MessagePackObject]
    public class SharedConnectionSummaryDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string Name { get; set; } = string.Empty;

        /// <summary>One of <see cref="ConnectionKinds"/>.</summary>
        [Key(2)] public string Kind { get; set; } = ConnectionKinds.SqlServer;

        [Key(3)] public string Server { get; set; } = string.Empty;

        [Key(4)] public string DefaultDatabase { get; set; } = string.Empty;

        /// <summary>Empty: any database the login can open.</summary>
        [Key(5)] public string[] AllowedDatabases { get; set; } = Array.Empty<string>();

        /// <summary>The account's level on the connection (<c>AkmlSql.Core.Team.GrantLevels</c>): the most generous grant it holds.</summary>
        [Key(6)] public string Level { get; set; } = "read";

        [Key(7)] public bool UsesEngineWindowsAccount { get; set; }
    }

    [MessagePackObject]
    public class PersonalConnectionDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string Name { get; set; } = string.Empty;

        [Key(2)] public string Kind { get; set; } = ConnectionKinds.SqlServer;

        [Key(3)] public string Server { get; set; } = string.Empty;

        [Key(4)] public int? Port { get; set; }

        [Key(5)] public string Database { get; set; } = string.Empty;

        [Key(6)] public bool WindowsAuth { get; set; }

        [Key(7)] public string? Login { get; set; }

        /// <summary>A password is remembered for this account on the AKML server. The password itself is never sent.</summary>
        [Key(8)] public bool HasRememberedPassword { get; set; }

        /// <summary>JSON: <c>encrypt</c>, <c>trustServerCertificate</c>, PostgreSQL <c>sslMode</c>.</summary>
        [Key(9)] public string? Options { get; set; }

        [Key(10)] public int RowVersion { get; set; }
    }

    /// <summary>Web → Engine (269): add, change or remove a personal connection (connections.personal).</summary>
    [MessagePackObject]
    public class PersonalConnectionRequest
    {
        /// <summary>One of <see cref="PersonalConnectionActions"/>.</summary>
        [Key(0)] public string Action { get; set; } = PersonalConnectionActions.Add;

        [Key(1)] public PersonalConnectionDto? Connection { get; set; }

        /// <summary>Write-only; kept only when <see cref="Remember"/> is true.</summary>
        [Key(2)] public string? Password { get; set; }

        [Key(3)] public bool Remember { get; set; }
    }

    public static class PersonalConnectionActions
    {
        public const string Add = "add";
        public const string Import = "import";
        public const string Update = "update";
        public const string Remove = "remove";
        public const string ForgetPassword = "forgetPassword";
    }

    /// <summary>Engine → Web (270).</summary>
    [MessagePackObject]
    public class PersonalConnectionResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public PersonalConnectionDto? Connection { get; set; }

        [Key(2)] public string[] Problems { get; set; } = Array.Empty<string>();
    }
}
