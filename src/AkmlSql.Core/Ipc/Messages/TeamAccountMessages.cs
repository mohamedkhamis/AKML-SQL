using System;
using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    // Spec 048 (team.v1) — accounts and sign-in sessions over the web bridge. Keys exactly as
    // specs/048-web-user-management/contracts/ipc-team.md §3, §4.1 and §4.7; append-only from here on.

    /// <summary>Web → Engine (231): sign in with an AKML account. Allowed before the connection is authenticated.</summary>
    [MessagePackObject]
    public class SignInRequest
    {
        [Key(0)] public string Username { get; set; } = string.Empty;

        /// <summary>Never logged, never echoed.</summary>
        [Key(1)] public string Password { get; set; } = string.Empty;

        /// <summary>The browser's description ("Edge on Windows · https://server:59417"), shown in the sessions list.</summary>
        [Key(2)] public string? BrowserLabel { get; set; }
    }

    /// <summary>Engine → Web (232).</summary>
    [MessagePackObject]
    public class SignInResponse
    {
        /// <summary>One of <see cref="SignInStatus"/>.</summary>
        [Key(0)] public string Status { get; set; } = SignInStatus.Failed;

        /// <summary>The raw session token on <see cref="SignInStatus.Ok"/>; the engine keeps only its SHA-256.</summary>
        [Key(1)] public string? SessionToken { get; set; }

        [Key(2)] public AccountDto? Account { get; set; }

        /// <summary>The text the sign-in page shows. The same text for every kind of failure (FR-011).</summary>
        [Key(3)] public string? Message { get; set; }
    }

    /// <summary>Values of <see cref="SignInResponse.Status"/>.</summary>
    public static class SignInStatus
    {
        public const string Ok = "ok";
        public const string Failed = "failed";
        public const string Throttled = "throttled";
    }

    /// <summary>Web → Engine (233): end this sign-in session, or every session of the account.</summary>
    [MessagePackObject]
    public class SignOutRequest
    {
        [Key(0)] public bool Everywhere { get; set; }
    }

    /// <summary>Engine → Web (234).</summary>
    [MessagePackObject]
    public class SignOutResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public int SessionsEnded { get; set; }
    }

    /// <summary>Web → Engine (235): the signed-in account. Allowed while a password change is due.</summary>
    [MessagePackObject]
    public class AccountGetRequest
    {
    }

    /// <summary>Engine → Web (236).</summary>
    [MessagePackObject]
    public class AccountGetResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public AccountDto? Account { get; set; }

        /// <summary>One of <see cref="TeamStates"/>.</summary>
        [Key(2)] public string? TeamMode { get; set; }
    }

    /// <summary>Web → Engine (237): change the signed-in account's own password.</summary>
    [MessagePackObject]
    public class PasswordChangeRequest
    {
        [Key(0)] public string CurrentPassword { get; set; } = string.Empty;

        [Key(1)] public string NewPassword { get; set; } = string.Empty;
    }

    /// <summary>Engine → Web (238).</summary>
    [MessagePackObject]
    public class PasswordChangeResponse
    {
        [Key(0)] public bool Ok { get; set; }

        /// <summary>The policy rules the new password breaks, as the change-password page lists them.</summary>
        [Key(1)] public string[] Problems { get; set; } = Array.Empty<string>();

        [Key(2)] public string? Message { get; set; }

        /// <summary>
        /// The refusal is about the current password (missing, wrong, or too many wrong ones), not the new one: the page marks
        /// that box. False from older engines.
        /// </summary>
        [Key(3)] public bool CurrentPasswordRefused { get; set; }
    }

    /// <summary>Web → Engine (239): sign-in sessions of the account, or of another account (users.manage).</summary>
    [MessagePackObject]
    public class SessionListRequest
    {
        [Key(0)] public string? UserId { get; set; }
    }

    /// <summary>Engine → Web (240).</summary>
    [MessagePackObject]
    public class SessionListResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public SessionDto[] Sessions { get; set; } = Array.Empty<SessionDto>();

        [Key(2)] public string? Message { get; set; }
    }

    /// <summary>Web → Engine (241): end sign-in sessions; with <see cref="UserId"/>, every session of that account (users.manage).</summary>
    [MessagePackObject]
    public class SessionEndRequest
    {
        [Key(0)] public string[] SessionIds { get; set; } = Array.Empty<string>();

        [Key(1)] public string? UserId { get; set; }
    }

    /// <summary>Engine → Web (242).</summary>
    [MessagePackObject]
    public class SessionEndResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public int Ended { get; set; }

        [Key(2)] public string? Message { get; set; }
    }

    /// <summary>The signed-in account, as the web edition needs it to decide what to show.</summary>
    [MessagePackObject]
    public class AccountDto
    {
        [Key(0)] public string UserId { get; set; } = string.Empty;

        [Key(1)] public string Username { get; set; } = string.Empty;

        [Key(2)] public string DisplayName { get; set; } = string.Empty;

        [Key(3)] public string[] RoleIds { get; set; } = Array.Empty<string>();

        /// <summary>Effective permission ids (<c>AkmlSql.Core.Team.TeamPermissions</c>).</summary>
        [Key(4)] public string[] Permissions { get; set; } = Array.Empty<string>();

        [Key(5)] public bool MustChangePassword { get; set; }

        [Key(6)] public bool IsOwner { get; set; }

        /// <summary>The current sign-in session, marked "This session" in lists.</summary>
        [Key(7)] public string SignInSessionId { get; set; } = string.Empty;

        /// <summary>True on the account's first sign-in: the browser shows the administrator-visibility notice once (FR-044).</summary>
        [Key(8)] public bool IsFirstSignIn { get; set; }

        /// <summary>The policy's minimum password length, for the change-password form.</summary>
        [Key(9)] public int PasswordMinLength { get; set; }
    }

    /// <summary>One sign-in session.</summary>
    [MessagePackObject]
    public class SessionDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string BrowserLabel { get; set; } = string.Empty;

        [Key(2)] public string SourceAddress { get; set; } = string.Empty;

        [Key(3)] public DateTimeOffset SignedInUtc { get; set; }

        [Key(4)] public DateTimeOffset LastActiveUtc { get; set; }

        /// <summary>The earlier of the idle and the absolute expiry.</summary>
        [Key(5)] public DateTimeOffset ExpiresUtc { get; set; }

        [Key(6)] public bool IsCurrent { get; set; }
    }

    /// <summary>Engine → Web notification (277, request id 0).</summary>
    [MessagePackObject]
    public class AccountNoticeMessage
    {
        /// <summary>One of <see cref="AccountNoticeKinds"/>.</summary>
        [Key(0)] public string Kind { get; set; } = string.Empty;

        /// <summary>The text the browser shows.</summary>
        [Key(1)] public string? Text { get; set; }

        /// <summary>The engine sessions (query tabs) the notice concerns, for <see cref="AccountNoticeKinds.ConnectionRevoked"/>.</summary>
        [Key(2)] public string[] SessionIds { get; set; } = Array.Empty<string>();
    }

    /// <summary>Engine → Web notification (278, request id 0): how big the next frame is. Classic mode sends it too.</summary>
    [MessagePackObject]
    public class AnswerComingMessage
    {
        [Key(0)] public int Bytes { get; set; }
    }

    /// <summary>Values of <see cref="AccountNoticeMessage.Kind"/>.</summary>
    public static class AccountNoticeKinds
    {
        public const string PermissionsChanged = "permissionsChanged";
        public const string ConnectionRevoked = "connectionRevoked";
        public const string SessionEnding = "sessionEnding";

        /// <summary>UI test 2026-12-29, SI-21: the receiving browser's session goes idle in about a minute; <c>Text</c> says so.</summary>
        public const string IdleWarning = "idleWarning";

        /// <summary>Somebody used the warned session again, in this window or another one: the warning is over.</summary>
        public const string IdleCleared = "idleCleared";
    }

    /// <summary>Team-mode states (<c>team_state.state</c>; <c>HandshakeResponse.TeamMode</c>).</summary>
    public static class TeamStates
    {
        public const string Never = "never";
        public const string On = "on";
        public const string Off = "off";
    }
}
