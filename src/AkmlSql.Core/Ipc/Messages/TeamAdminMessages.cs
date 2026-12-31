using System;
using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    // Spec 048 (team.v1) — turning Team mode on and off, and administration. Keys exactly as
    // specs/048-web-user-management/contracts/ipc-team.md §4.2–§4.3; append-only from here on.

    // ---------------------------------------------------------------- Team mode (243–248)

    /// <summary>Web → Engine (243).</summary>
    [MessagePackObject]
    public class TeamStatusRequest
    {
    }

    /// <summary>Engine → Web (244).</summary>
    [MessagePackObject]
    public class TeamStatusResponse
    {
        [Key(0)] public bool Ok { get; set; }

        /// <summary>One of <see cref="TeamStates"/>.</summary>
        [Key(1)] public string State { get; set; } = TeamStates.Never;

        /// <summary>The caller's peer address is one of this computer's (research R23).</summary>
        [Key(2)] public bool CanManageHere { get; set; }

        /// <summary>The engine can host Team mode (a web-mode engine).</summary>
        [Key(3)] public bool Supported { get; set; }

        /// <summary>The owner's username once Team mode has been turned on.</summary>
        [Key(4)] public string? OwnerUsername { get; set; }
    }

    /// <summary>Web → Engine (245). From state <c>never</c> keys 0–3 are required; from <c>off</c> only the owner password.</summary>
    [MessagePackObject]
    public class TeamEnableRequest
    {
        [Key(0)] public string? OwnerUsername { get; set; }

        [Key(1)] public string? OwnerDisplayName { get; set; }

        [Key(2)] public string OwnerPassword { get; set; } = string.Empty;

        /// <summary>The backup passphrase (FR-006b). Never stored; only the key derived from it is.</summary>
        [Key(3)] public string? BackupPassphrase { get; set; }

        /// <summary>
        /// The browser that turns Team mode on, for its session in the owner's list (UI test 2026-12-29, SI-6). Null from an
        /// older page: the session is then called "Turned Team mode on".
        /// </summary>
        [Key(4)] public string? BrowserLabel { get; set; }
    }

    /// <summary>Engine → Web (246).</summary>
    [MessagePackObject]
    public class TeamEnableResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public string[] Problems { get; set; } = Array.Empty<string>();

        /// <summary>A session for the caller, signed in as the owner.</summary>
        [Key(2)] public string? SessionToken { get; set; }

        [Key(3)] public AccountDto? Account { get; set; }

        [Key(4)] public string? Message { get; set; }

        /// <summary>UI test 2026-12-29, SI-9: beside each of <see cref="Problems"/>, the <see cref="TeamEnableFields"/> it is about.
        /// Null from an older engine.</summary>
        [Key(5)] public string[]? ProblemFields { get; set; }
    }

    /// <summary>What a problem of <see cref="TeamEnableResponse"/> is about; empty for none of them.</summary>
    public static class TeamEnableFields
    {
        public const string Username = "username";
        public const string DisplayName = "display_name";
        public const string Password = "password";
        public const string Passphrase = "passphrase";
    }

    /// <summary>Web → Engine (247).</summary>
    [MessagePackObject]
    public class TeamDisableRequest
    {
        /// <summary>Must equal <see cref="ConfirmText"/>.</summary>
        [Key(0)] public string Confirm { get; set; } = string.Empty;

        public const string ConfirmText = "TURN OFF";
    }

    /// <summary>Engine → Web (248).</summary>
    [MessagePackObject]
    public class TeamDisableResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public string? Message { get; set; }
    }

    // ---------------------------------------------------------------- Users (249/250)

    /// <summary>Web → Engine (249). users.manage.</summary>
    [MessagePackObject]
    public class UserAdminRequest
    {
        /// <summary>One of <see cref="UserAdminActions"/>.</summary>
        [Key(0)] public string Action { get; set; } = UserAdminActions.List;

        [Key(1)] public string? UserId { get; set; }

        [Key(2)] public UserEditDto? User { get; set; }

        /// <summary>For <c>create</c> and <c>resetPassword</c>. Never logged.</summary>
        [Key(3)] public string? TemporaryPassword { get; set; }

        /// <summary>For <c>delete</c>: the account that receives the deleted account's private saved queries.</summary>
        [Key(4)] public string? TransferQueriesToUserId { get; set; }

        /// <summary>For <c>delete</c>: delete the private saved queries instead of transferring them.</summary>
        [Key(5)] public bool DeletePrivateQueries { get; set; }
    }

    public static class UserAdminActions
    {
        public const string List = "list";
        public const string Get = "get";
        public const string Create = "create";
        public const string Update = "update";
        public const string Disable = "disable";
        public const string Enable = "enable";
        public const string Unlock = "unlock";
        public const string ResetPassword = "resetPassword";
        public const string RequirePasswordChange = "requirePasswordChange";
        public const string SignOutEverywhere = "signOutEverywhere";
        public const string Delete = "delete";
    }

    /// <summary>The fields an administrator edits.</summary>
    [MessagePackObject]
    public class UserEditDto
    {
        [Key(0)] public string Username { get; set; } = string.Empty;

        [Key(1)] public string DisplayName { get; set; } = string.Empty;

        [Key(2)] public string? Email { get; set; }

        [Key(3)] public string[] RoleIds { get; set; } = Array.Empty<string>();

        /// <summary>The row version the edit started from; a mismatch answers <c>Conflict</c>.</summary>
        [Key(4)] public int RowVersion { get; set; }
    }

    /// <summary>Engine → Web (250).</summary>
    [MessagePackObject]
    public class UserAdminResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public UserDto[] Users { get; set; } = Array.Empty<UserDto>();

        [Key(2)] public string[] Problems { get; set; } = Array.Empty<string>();

        [Key(3)] public string? Message { get; set; }

        /// <summary>The record changed since it was read; <see cref="Users"/> holds the current one.</summary>
        [Key(4)] public bool Conflict { get; set; }
    }

    [MessagePackObject]
    public class UserDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string Username { get; set; } = string.Empty;

        [Key(2)] public string DisplayName { get; set; } = string.Empty;

        [Key(3)] public string? Email { get; set; }

        [Key(4)] public string[] RoleIds { get; set; } = Array.Empty<string>();

        /// <summary>One of <see cref="UserStatuses"/>.</summary>
        [Key(5)] public string Status { get; set; } = UserStatuses.Active;

        [Key(6)] public bool MustChangePassword { get; set; }

        [Key(7)] public DateTimeOffset CreatedUtc { get; set; }

        [Key(8)] public DateTimeOffset? LastSignInUtc { get; set; }

        [Key(9)] public bool IsOwner { get; set; }

        [Key(10)] public int RowVersion { get; set; }

        /// <summary>Set while the account is locked out (FR-011).</summary>
        [Key(11)] public DateTimeOffset? LockedUntilUtc { get; set; }

        [Key(12)] public int ActiveSessions { get; set; }
    }

    public static class UserStatuses
    {
        public const string Active = "active";
        public const string Disabled = "disabled";
        public const string Deleted = "deleted";
    }

    // ---------------------------------------------------------------- Roles (251/252)

    /// <summary>Web → Engine (251). roles.manage (<c>list</c>: also users.manage, connections.manage, folders.share).</summary>
    [MessagePackObject]
    public class RoleAdminRequest
    {
        [Key(0)] public string Action { get; set; } = RoleAdminActions.List;

        [Key(1)] public string? RoleId { get; set; }

        [Key(2)] public RoleDto? Role { get; set; }

        [Key(3)] public string? CopyFromRoleId { get; set; }
    }

    public static class RoleAdminActions
    {
        public const string List = "list";
        public const string Create = "create";
        public const string Update = "update";
        public const string Copy = "copy";
        public const string Delete = "delete";
    }

    [MessagePackObject]
    public class RoleDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string Name { get; set; } = string.Empty;

        [Key(2)] public string[] Permissions { get; set; } = Array.Empty<string>();

        [Key(3)] public bool IsBuiltIn { get; set; }

        [Key(4)] public int RowVersion { get; set; }

        [Key(5)] public int MemberCount { get; set; }
    }

    /// <summary>Engine → Web (252).</summary>
    [MessagePackObject]
    public class RoleAdminResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public RoleDto[] Roles { get; set; } = Array.Empty<RoleDto>();

        [Key(2)] public string[] Problems { get; set; } = Array.Empty<string>();

        [Key(3)] public string? Message { get; set; }

        [Key(4)] public bool Conflict { get; set; }
    }

    // ---------------------------------------------------------------- Shared connections (253/254)

    /// <summary>Web → Engine (253). connections.manage. Never returns a stored password.</summary>
    [MessagePackObject]
    public class SharedConnectionAdminRequest
    {
        [Key(0)] public string Action { get; set; } = SharedConnectionAdminActions.List;

        [Key(1)] public string? ConnectionId { get; set; }

        [Key(2)] public SharedConnectionDto? Connection { get; set; }

        /// <summary>Write-only. Null or empty keeps the stored password.</summary>
        [Key(3)] public string? NewPassword { get; set; }

        [Key(4)] public ConnectionGrantDto[] Grants { get; set; } = Array.Empty<ConnectionGrantDto>();

        /// <summary>
        /// <c>setGrants</c>: the <see cref="SharedConnectionAdminResponse.GrantsVersion"/> the change was made from; the list is
        /// kept as it is when it changed since. Null, as a page from before this key sends: no check.
        /// </summary>
        [Key(5)] public string? GrantsVersion { get; set; }
    }

    public static class SharedConnectionAdminActions
    {
        public const string List = "list";
        public const string Get = "get";
        public const string Create = "create";
        public const string Update = "update";
        public const string Test = "test";
        public const string Delete = "delete";
        public const string GetGrants = "getGrants";
        public const string SetGrants = "setGrants";
    }

    [MessagePackObject]
    public class SharedConnectionDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string Name { get; set; } = string.Empty;

        /// <summary>One of <see cref="ConnectionKinds"/>.</summary>
        [Key(2)] public string Kind { get; set; } = ConnectionKinds.SqlServer;

        [Key(3)] public string Server { get; set; } = string.Empty;

        [Key(4)] public int? Port { get; set; }

        [Key(5)] public string DefaultDatabase { get; set; } = string.Empty;

        /// <summary>Empty: any database the login can open.</summary>
        [Key(6)] public string[] AllowedDatabases { get; set; } = Array.Empty<string>();

        /// <summary>One of <see cref="SharedConnectionAuthModes"/>.</summary>
        [Key(7)] public string AuthMode { get; set; } = SharedConnectionAuthModes.Sql;

        [Key(8)] public string? Login { get; set; }

        /// <summary>Response only: a password is stored. The password itself is never sent.</summary>
        [Key(9)] public bool HasPassword { get; set; }

        /// <summary>JSON: <c>encrypt</c>, <c>trustServerCertificate</c>, PostgreSQL <c>sslMode</c>.</summary>
        [Key(10)] public string? Options { get; set; }

        [Key(11)] public int RowVersion { get; set; }

        /// <summary>
        /// Response only, SQL Server: the server is the AKML server's own computer (by its machine name too, which a browser cannot
        /// know). The engine never validates the certificate of such a server, whatever <see cref="Options"/> say.
        /// </summary>
        [Key(12)] public bool OnEngineComputer { get; set; }
    }

    public static class ConnectionKinds
    {
        public const string SqlServer = "sqlserver";
        public const string PostgreSql = "postgresql";
    }

    public static class SharedConnectionAuthModes
    {
        public const string Sql = "sql";
        public const string EngineWindows = "engineWindows";
    }

    [MessagePackObject]
    public class ConnectionGrantDto
    {
        /// <summary>One of <see cref="PrincipalTypes"/>.</summary>
        [Key(0)] public string PrincipalType { get; set; } = PrincipalTypes.Role;

        [Key(1)] public string PrincipalId { get; set; } = string.Empty;

        /// <summary>One of <c>AkmlSql.Core.Team.GrantLevels</c>.</summary>
        [Key(2)] public string Level { get; set; } = "read";
    }

    public static class PrincipalTypes
    {
        public const string Role = "role";
        public const string User = "user";
    }

    [MessagePackObject]
    public class ConnectionTestDto
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public string? Message { get; set; }

        /// <summary>Research R12: the login can change data on the default database (null when not checked, or unknown).</summary>
        [Key(2)] public bool? LoginCanWrite { get; set; }

        /// <summary>
        /// Live QA 2026-12-02 (QA-05): where the write permission comes from when <see cref="LoginCanWrite"/> is true —
        /// <see cref="LoginWriteScopes.Database"/> or <see cref="LoginWriteScopes.Objects"/> (granted on tables or views only).
        /// Null otherwise, and from engines before this key.
        /// </summary>
        [Key(3)] public string? LoginWriteScope { get; set; }
    }

    /// <summary>Values of <see cref="ConnectionTestDto.LoginWriteScope"/>.</summary>
    public static class LoginWriteScopes
    {
        /// <summary>INSERT, UPDATE, DELETE or ALTER on the whole database (a database grant or a role such as db_datawriter).</summary>
        public const string Database = "database";

        /// <summary>INSERT, UPDATE, DELETE or ALTER on some tables or views only (object or schema grants).</summary>
        public const string Objects = "objects";
    }

    /// <summary>Engine → Web (254).</summary>
    [MessagePackObject]
    public class SharedConnectionAdminResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public SharedConnectionDto[] Connections { get; set; } = Array.Empty<SharedConnectionDto>();

        [Key(2)] public ConnectionGrantDto[] Grants { get; set; } = Array.Empty<ConnectionGrantDto>();

        [Key(3)] public string[] Problems { get; set; } = Array.Empty<string>();

        [Key(4)] public ConnectionTestDto? Test { get; set; }

        [Key(5)] public bool Conflict { get; set; }

        [Key(6)] public string? Message { get; set; }

        /// <summary>Which list <see cref="Grants"/> is (<c>get</c>, <c>getGrants</c>, <c>setGrants</c>), to send back with a change of it. Null from engines before this key.</summary>
        [Key(7)] public string? GrantsVersion { get; set; }
    }

    // ---------------------------------------------------------------- Policy (255/256)

    /// <summary>Web → Engine (255). team.manage (<c>get</c>: any administrator permission).</summary>
    [MessagePackObject]
    public class TeamPolicyRequest
    {
        /// <summary><c>get</c> or <c>set</c>.</summary>
        [Key(0)] public string Action { get; set; } = "get";

        [Key(1)] public TeamPolicyDto? Policy { get; set; }
    }

    /// <summary>The security policy; ranges in data-model §1.2.</summary>
    [MessagePackObject]
    public class TeamPolicyDto
    {
        [Key(0)] public int PasswordMinLength { get; set; } = 12;

        [Key(1)] public int LockoutThreshold { get; set; } = 5;

        [Key(2)] public int LockoutMinutes { get; set; } = 15;

        [Key(3)] public int IdleMinutes { get; set; } = 120;

        [Key(4)] public int MaxSessionHours { get; set; } = 12;

        [Key(5)] public int AuditRetentionDays { get; set; } = 365;

        [Key(6)] public int RowVersion { get; set; }
    }

    /// <summary>Engine → Web (256).</summary>
    [MessagePackObject]
    public class TeamPolicyResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public TeamPolicyDto? Policy { get; set; }

        [Key(2)] public string[] Problems { get; set; } = Array.Empty<string>();

        [Key(3)] public bool Conflict { get; set; }
    }

    // ---------------------------------------------------------------- Backups (257/258)

    /// <summary>Web → Engine (257). team.manage.</summary>
    [MessagePackObject]
    public class BackupRequest
    {
        [Key(0)] public string Action { get; set; } = BackupActions.Status;

        /// <summary><c>setPassphrase</c>: at least 12 characters. Never stored.</summary>
        [Key(1)] public string? Passphrase { get; set; }

        /// <summary><c>setFolder</c>: an absolute path on the AKML server.</summary>
        [Key(2)] public string? Folder { get; set; }

        /// <summary><c>download</c>: the file name from the list.</summary>
        [Key(3)] public string? BackupName { get; set; }

        [Key(4)] public long Offset { get; set; }

        /// <summary><c>download</c>: at most 4 MB.</summary>
        [Key(5)] public int Length { get; set; }
    }

    public static class BackupActions
    {
        public const string Status = "status";
        public const string SetPassphrase = "setPassphrase";
        public const string SetFolder = "setFolder";
        public const string BackupNow = "backupNow";
        public const string List = "list";
        public const string Download = "download";
    }

    [MessagePackObject]
    public class BackupStatusDto
    {
        [Key(0)] public string Folder { get; set; } = string.Empty;

        [Key(1)] public bool HasPassphrase { get; set; }

        [Key(2)] public DateTimeOffset? LastSuccessUtc { get; set; }

        [Key(3)] public DateTimeOffset? LastFailureUtc { get; set; }

        [Key(4)] public string? LastError { get; set; }

        [Key(5)] public DateTimeOffset? NextDueUtc { get; set; }
    }

    [MessagePackObject]
    public class BackupFileDto
    {
        [Key(0)] public string Name { get; set; } = string.Empty;

        [Key(1)] public DateTimeOffset CreatedUtc { get; set; }

        [Key(2)] public long SizeBytes { get; set; }

        /// <summary><c>scheduled</c> or <c>manual</c>.</summary>
        [Key(3)] public string Kind { get; set; } = "manual";

        [Key(4)] public string AkmlVersion { get; set; } = string.Empty;
    }

    /// <summary>Engine → Web (258).</summary>
    [MessagePackObject]
    public class BackupResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public BackupStatusDto? Status { get; set; }

        [Key(2)] public BackupFileDto[] Backups { get; set; } = Array.Empty<BackupFileDto>();

        [Key(3)] public byte[]? Chunk { get; set; }

        [Key(4)] public long TotalLength { get; set; }

        [Key(5)] public string? Message { get; set; }
    }

    // ---------------------------------------------------------------- Audit (259/260)

    /// <summary>Web → Engine (259). activity.review.</summary>
    [MessagePackObject]
    public class AuditSearchRequest
    {
        [Key(0)] public string? UserId { get; set; }

        [Key(1)] public string[] Events { get; set; } = Array.Empty<string>();

        [Key(2)] public string? ConnectionName { get; set; }

        [Key(3)] public DateTimeOffset? FromUtc { get; set; }

        [Key(4)] public DateTimeOffset? ToUtc { get; set; }

        /// <summary>Statement text contains.</summary>
        [Key(5)] public string? Text { get; set; }

        [Key(6)] public int Offset { get; set; }

        /// <summary>At most 1,000.</summary>
        [Key(7)] public int Limit { get; set; } = 100;

        /// <summary>The first page of an export: audited as <c>audit.exported</c>.</summary>
        [Key(8)] public bool ForExport { get; set; }

        /// <summary>Snapshot returned by the first page; new writes are excluded from later pages.</summary>
        [Key(9)] public long? SnapshotId { get; set; }

        /// <summary>
        /// UI test 2026-12-29, AD-21: only entries that failed or were refused. False, as a page from before this key sends: every
        /// outcome. An engine from before it answers every outcome too, and without <see cref="AuditSearchResponse.FailedOnly"/>.
        /// </summary>
        [Key(10)] public bool FailedOnly { get; set; }
    }

    /// <summary>Engine → Web (260).</summary>
    [MessagePackObject]
    public class AuditSearchResponse
    {
        [Key(0)] public AuditEntryDto[] Entries { get; set; } = Array.Empty<AuditEntryDto>();

        [Key(1)] public int Total { get; set; }

        [Key(2)] public long SnapshotId { get; set; }

        [Key(3)] public string? Message { get; set; }

        /// <summary><see cref="AuditSearchRequest.FailedOnly"/> was asked and applied.</summary>
        [Key(4)] public bool FailedOnly { get; set; }
    }

    [MessagePackObject]
    public class AuditEntryDto
    {
        [Key(0)] public long Id { get; set; }

        [Key(1)] public DateTimeOffset AtUtc { get; set; }

        [Key(2)] public string Event { get; set; } = string.Empty;

        [Key(3)] public string? UserId { get; set; }

        [Key(4)] public string? Username { get; set; }

        [Key(5)] public string? SourceAddress { get; set; }

        [Key(6)] public string Outcome { get; set; } = string.Empty;

        [Key(7)] public string? Target { get; set; }

        /// <summary>JSON; never a secret.</summary>
        [Key(8)] public string? Details { get; set; }

        [Key(9)] public string? ConnectionName { get; set; }

        [Key(10)] public string? Server { get; set; }

        [Key(11)] public string? Database { get; set; }

        [Key(12)] public string? StatementText { get; set; }

        [Key(13)] public bool Shortened { get; set; }

        [Key(14)] public long? RowsAffected { get; set; }

        [Key(15)] public long? DurationMs { get; set; }
    }

    // ---------------------------------------------------------------- Directory (275/276)

    /// <summary>Web → Engine (275). folders.share or any administrator permission; <see cref="IncludeDeleted"/> needs activity.review.</summary>
    [MessagePackObject]
    public class DirectoryRequest
    {
        [Key(0)] public bool IncludeDeleted { get; set; }
    }

    /// <summary>Engine → Web (276).</summary>
    [MessagePackObject]
    public class DirectoryResponse
    {
        [Key(0)] public DirectoryUserDto[] Users { get; set; } = Array.Empty<DirectoryUserDto>();

        /// <summary>Id and name only.</summary>
        [Key(1)] public RoleDto[] Roles { get; set; } = Array.Empty<RoleDto>();
    }

    [MessagePackObject]
    public class DirectoryUserDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string Username { get; set; } = string.Empty;

        [Key(2)] public string DisplayName { get; set; } = string.Empty;

        /// <summary>A tombstoned account, listed only with <see cref="DirectoryRequest.IncludeDeleted"/>; shown as "{username} (deleted account)".</summary>
        [Key(3)] public bool IsDeleted { get; set; }
    }
}
