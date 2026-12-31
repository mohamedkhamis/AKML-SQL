using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    /// <summary>
    /// Spec 021 (web edition) -- M3 task T060. Response to a <see cref="HandshakeRequest"/>.
    /// See <c>specs/021-web-edition/contracts/rpc-handshake.md</c>.
    /// </summary>
    [MessagePackObject]
    public sealed class HandshakeResponse
    {
        /// <summary>One of <see cref="HandshakeStatus"/> values.</summary>
        [Key(0)] public string Status { get; set; } = HandshakeStatus.Ok;

        /// <summary>Engine version (semver).</summary>
        [Key(1)] public string EngineVersion { get; set; } = string.Empty;

        /// <summary>
        /// Protocol version chosen for this connection. Always within the intersection of
        /// client min/max and engine min/max.
        /// </summary>
        [Key(2)] public int ChosenProtocolVersion { get; set; }

        /// <summary>Flat list of capability identifiers the engine supports.</summary>
        [Key(3)] public string[] EngineCapabilities { get; set; } = System.Array.Empty<string>();

        /// <summary>
        /// Set ONLY in response to a successful PairingPin handshake. The browser stores
        /// it (wrapped) and uses it on future connections.
        /// </summary>
        [Key(4)] public string? NewBearerToken { get; set; }

        /// <summary>
        /// Server canonical identity for any SQL Server currently selected by this engine,
        /// used as the schema-cache key (M5). Null if engine has no DB connection.
        /// </summary>
        [Key(5)] public string? ServerCanonicalIdentity { get; set; }

        /// <summary>Human-readable detail on error; null on success.</summary>
        [Key(6)] public string? ErrorMessage { get; set; }

        /// <summary>
        /// Spec 025 (M3 bridge closure) FR-006. SHA-1 hex thumbprint of the server's TLS
        /// certificate, populated only when the bound transport is non-loopback. The browser
        /// uses this to pin the cert on first connect and log a diagnostic warning when
        /// a subsequent connect observes a different value (e.g., after an installer re-run
        /// regenerated the cert). User-facing fingerprint-mismatch dialog is a deferred
        /// follow-up; this field is the closure-spec diagnostic surface. Older engines
        /// (pre-spec-025) omit this field — MessagePack returns null and the browser
        /// records nothing, preserving the existing localhost-only behaviour.
        /// </summary>
        [Key(7)] public string? ServerTlsThumbprint { get; set; }

        /// <summary>
        /// Spec 041 (R29, FR-063): how the engine runs — <c>ide</c> (started by SSMS over the named pipe, as the
        /// signed-in user), <c>service</c> (the Windows service), <c>console</c> (an interactive <c>--web</c>); null
        /// from an older engine. The web calls the engine's styles "Shared with SSMS" only for <c>ide</c>.
        /// </summary>
        [Key(8)] public string? HostKind { get; set; }

        /// <summary>Spec 041 (R29): the account the engine runs as (shown on hover and in Diagnostics).</summary>
        [Key(9)] public string? RunsAs { get; set; }

        /// <summary>Spec 048: <c>never</c>, <c>on</c> or <c>off</c> (<see cref="TeamStates"/>); null from engines without <c>team.v1</c>.</summary>
        [Key(10)] public string? TeamMode { get; set; }

        /// <summary>Spec 048: the signed-in account, on an accepted Team-mode handshake.</summary>
        [Key(11)] public AccountDto? Account { get; set; }

        /// <summary>Spec 048 (research R23): the caller's peer address is one of this computer's, so it may turn Team mode on or off.</summary>
        [Key(12)] public bool CanManageTeamHere { get; set; }

        /// <summary>
        /// UI test 2026-12-29, CN-10: a value the engine takes when it starts. A page that comes back to the same engine compares it: another
        /// value means that the engine was restarted and holds none of the page's sessions, the same one that only the link was
        /// down. Null from an older engine: not known.
        /// </summary>
        [Key(13)] public string? InstanceId { get; set; }
    }

    /// <summary>
    /// Stable string values for <see cref="HandshakeResponse.Status"/>. See
    /// <c>specs/021-web-edition/contracts/rpc-handshake.md</c>.
    /// </summary>
    public static class HandshakeStatus
    {
        public const string Ok = "ok";
        public const string PinInvalid = "pin_invalid";
        public const string PinRequired = "pin_required";
        public const string ProtocolMismatch = "protocol_mismatch";
        public const string ServerBusy = "server_busy";

        /// <summary>
        /// Spec 048: Team mode is on and the connection has no valid session. It stays open, but may send only a
        /// <c>SignInRequest</c> until it signs in; <see cref="HandshakeResponse.ErrorMessage"/> says why, in words for the sign-in page.
        /// </summary>
        public const string SignInRequired = "sign_in_required";
    }
}
