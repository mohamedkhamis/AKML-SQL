using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Pairing;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Transports;

namespace AkmlSql.Engine.Handlers.Handshake
{
    /// <summary>
    /// Spec 021 (web edition) -- M3 task T060. First-frame handshake for the WebSocket
    /// bridge. Validates the protocol-version range, optional pairing PIN / bearer token,
    /// and emits the engine's capability list. See contracts/rpc-handshake.md.
    ///
    /// Wiring (M3 follow-up): for LAN-mode connections the constructor will take a
    /// <c>PairingService</c> (T063) + <c>BearerTokenStore</c> (T064) and validate the
    /// inbound PIN / token. Until those land, this handler accepts unauthenticated
    /// localhost handshakes only -- the transport enforces loopback-only by default.
    /// </summary>
    public sealed class HandshakeHandler : IRpcRequestHandler<HandshakeRequest, HandshakeResponse>
    {
        /// <summary>Engine version string baked from the assembly informational-version attribute.</summary>
        private static readonly string EngineVersion = ResolveEngineVersion();

        private readonly Func<bool> _pairingRequiredProvider;
        private readonly Func<string, bool> _pinValidator;
        private readonly Func<string, bool> _bearerValidator;
        private readonly Func<string, string?> _bearerMinter;
        private readonly Func<string?> _serverCanonicalIdentityProvider;

        /// <summary>
        /// Construct a localhost-only handshake handler that accepts any inbound. Used by
        /// the engine's localhost transport before the pairing infrastructure lands.
        /// </summary>
        public HandshakeHandler()
            : this(
                pairingRequired: () => false,
                pinValidator: _ => true,
                bearerValidator: _ => true,
                bearerMinter: _ => null,
                serverCanonicalIdentityProvider: () => null)
        {
        }

        /// <summary>
        /// Full constructor: takes callbacks for the pairing-service integration that
        /// lands in T063+. The handler does not depend on the concrete service types so
        /// it can be unit-tested without standing up the full engine.
        /// </summary>
        public HandshakeHandler(
            Func<bool> pairingRequired,
            Func<string, bool> pinValidator,
            Func<string, bool> bearerValidator,
            Func<string, string?> bearerMinter,
            Func<string?> serverCanonicalIdentityProvider)
        {
            _pairingRequiredProvider = pairingRequired ?? throw new ArgumentNullException(nameof(pairingRequired));
            _pinValidator = pinValidator ?? throw new ArgumentNullException(nameof(pinValidator));
            _bearerValidator = bearerValidator ?? throw new ArgumentNullException(nameof(bearerValidator));
            _bearerMinter = bearerMinter ?? throw new ArgumentNullException(nameof(bearerMinter));
            _serverCanonicalIdentityProvider = serverCanonicalIdentityProvider ?? throw new ArgumentNullException(nameof(serverCanonicalIdentityProvider));
        }

        /// <summary>
        /// Spec 042: the settings that decide which optional capabilities to advertise. A context
        /// without a usable loader (unit tests, a half-built host) yields <c>null</c>, which
        /// <see cref="Capabilities.For"/> reads as the defaults; a handshake must never fail on it.
        /// </summary>
        private static AkmlSql.Core.Config.AppSettings? SafeSettings(RpcContext? ctx)
        {
            if (ctx == null) return null;
            try { return ctx.EnsureSettings(); }
            catch { return null; }
        }

        public int RequestMessageType => MessageTypes.HandshakeRequest;
        public int ResponseMessageType => MessageTypes.HandshakeResponse;

        /// <remarks>
        /// Spec 043 follow-up (review): an accepted handshake — and only an accepted one — records the page id the client sent
        /// (<see cref="HandshakeRequest.ClientInstanceId"/>) on the connection (<see cref="BridgeConnection.Adopt"/>), so a page
        /// that reconnects after a link drop is still the page that connected its tabs' sessions. A refused handshake records
        /// nothing.
        /// </remarks>
        /// <remarks>
        /// Spec 048 (T058, contracts/ipc-team.md §2): every reply carries the Team state and whether the browser runs on the
        /// server. With Team mode on, the session token decides — the PIN and the loopback shortcut no longer do; with Team mode
        /// not on, an accepted handshake binds <see cref="TeamPrincipal.Owner"/> to the connection.
        /// </remarks>
        public Task<HandshakeResponse> HandleAsync(HandshakeRequest request, RpcContext ctx, CancellationToken ct)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            var team = ctx?.Team is { WebMode: true } t ? t : null;

            var response = team != null && team.Mode.IsOn && Negotiate(request, out var chosen)
                ? HandleTeam(request, ctx!, team, chosen)
                : HandleClassic(request, ctx);
            if (response.Status == HandshakeStatus.Ok) response.InstanceId = EngineIdentity.InstanceId;

            if (team != null)
            {
                response.TeamMode = team.Mode.State;
                response.CanManageTeamHere = BridgeConnection.IsOnServer;
                // Data-model §1.1: with Team mode not on, every accepted browser acts for the owner.
                if (!team.Mode.IsOn && response.Status == HandshakeStatus.Ok) BridgeConnection.SetPrincipal(TeamPrincipal.Owner);
            }
            return Task.FromResult(response);
        }

        private static bool Negotiate(HandshakeRequest request, out int chosen)
        {
            chosen = Math.Min(request.ProtocolVersionMax, Capabilities.ProtocolVersionMax);
            return chosen >= Math.Max(request.ProtocolVersionMin, Capabilities.ProtocolVersionMin);
        }

        /// <summary>
        /// Spec 048 (T058): Team mode is on. A valid session token is accepted, binding its user and session to the connection
        /// and opening the transport's gate; anything else is <see cref="HandshakeStatus.SignInRequired"/> with the reason.
        /// </summary>
        private HandshakeResponse HandleTeam(HandshakeRequest request, RpcContext ctx, AkmlSql.Engine.Team.TeamServices team, int chosen)
        {
            var capabilities = Capabilities.For(SafeSettings(ctx), team: true, library: true);
            var session = team.Sessions.Validate(request.SessionToken, request.ClientInstanceId, out var reconnected);
            var user = session == null ? null : team.Accounts.Get(session.UserId);
            if (session == null || user == null || !user.IsActive)
            {
                BridgeConnection.SetSignInPage(request.ClientInstanceId);
                var text = string.IsNullOrEmpty(request.SessionToken)
                    ? Team.TeamDtos.SignInToContinueText
                    : Team.TeamDtos.EndedText(session == null ? team.Sessions.WhyNotValid(request.SessionToken) : "disabled");
                return new HandshakeResponse
                {
                    Status = HandshakeStatus.SignInRequired,
                    EngineVersion = EngineVersion,
                    ChosenProtocolVersion = chosen,
                    EngineCapabilities = capabilities,
                    ErrorMessage = text,
                    HostKind = EngineIdentity.HostKind,
                    ServerTlsThumbprint = Transports.WebSocketTransport.LanTlsThumbprint,
                };
            }

            BridgeConnection.Adopt(request.ClientInstanceId);
            BridgeConnection.SetPrincipal(new TeamPrincipal(user.Id, session.SessionId));
            BridgeConnection.SetAuthenticated(true);
            if (reconnected) BridgeConnection.SetReconnected();   // SI-21: nor do the reads that follow count as activity
            return new HandshakeResponse
            {
                Status = HandshakeStatus.Ok,
                EngineVersion = EngineVersion,
                ChosenProtocolVersion = chosen,
                EngineCapabilities = capabilities,
                ServerCanonicalIdentity = _serverCanonicalIdentityProvider(),
                HostKind = EngineIdentity.HostKind,
                // Windows sign-in to SQL Server from a Team session uses only shared connections the administrator marked (§7).
                RunsAs = EngineIdentity.RunsAs,
                ServerTlsThumbprint = Transports.WebSocketTransport.LanTlsThumbprint,
                Account = Team.TeamDtos.Account(team, user, session.SessionId),
            };
        }

        private HandshakeResponse HandleClassic(HandshakeRequest request, RpcContext? ctx)
        {
            var team = ctx?.Team is { WebMode: true };
            var library = ctx?.Team != null;

            // 1. Protocol-version negotiation: pick the highest version both peers support.
            var chosen = Math.Min(request.ProtocolVersionMax, Capabilities.ProtocolVersionMax);
            if (chosen < Math.Max(request.ProtocolVersionMin, Capabilities.ProtocolVersionMin))
            {
                return new HandshakeResponse
                {
                    Status = HandshakeStatus.ProtocolMismatch,
                    EngineVersion = EngineVersion,
                    ErrorMessage =
                        $"No protocol-version overlap. Client wants {request.ProtocolVersionMin}..{request.ProtocolVersionMax}; " +
                        $"engine supports {Capabilities.ProtocolVersionMin}..{Capabilities.ProtocolVersionMax}.",
                };
            }

            // 2. Pairing validation (LAN mode).
            if (_pairingRequiredProvider())
            {
                if (!string.IsNullOrEmpty(request.PairingPin))
                {
                    if (!_pinValidator(request.PairingPin!))
                    {
                        return new HandshakeResponse
                        {
                            Status = HandshakeStatus.PinInvalid,
                            EngineVersion = EngineVersion,
                            ChosenProtocolVersion = chosen,
                            ErrorMessage = "Pairing PIN was wrong or expired.",
                        };
                    }

                    var minted = _bearerMinter(request.BrowserLabel ?? string.Empty);
                    BridgeConnection.Adopt(request.ClientInstanceId);
                    // Spec 047 (ENG-001): the connection is this pairing's, so the list can mark it and a revoke can close it.
                    if (!string.IsNullOrEmpty(minted)) BridgeConnection.SetTokenHash(BearerTokenStore.HashToken(minted!));
                    return new HandshakeResponse
                    {
                        Status = HandshakeStatus.Ok,
                        EngineVersion = EngineVersion,
                        ChosenProtocolVersion = chosen,
                        EngineCapabilities = Capabilities.For(SafeSettings(ctx), team, library),
                        NewBearerToken = minted,
                        ServerCanonicalIdentity = _serverCanonicalIdentityProvider(),
                        HostKind = EngineIdentity.HostKind,
                        RunsAs = BridgeCaller.Current?.Name ?? EngineIdentity.RunsAs,   // owner request 2026-11-23: who Windows authentication signs in as
                        // Spec 025 (M3 bridge closure) FR-006: publish the LAN-mode cert
                        // thumbprint so the browser can pin it on first connect and warn
                        // on drift. Null on localhost transports -- WebSocketTransport
                        // does not populate the static when bound to loopback.
                        ServerTlsThumbprint = Transports.WebSocketTransport.LanTlsThumbprint,
                    };
                }

                if (!string.IsNullOrEmpty(request.BearerToken))
                {
                    if (!_bearerValidator(request.BearerToken!))
                    {
                        return new HandshakeResponse
                        {
                            Status = HandshakeStatus.PinRequired,
                            EngineVersion = EngineVersion,
                            ChosenProtocolVersion = chosen,
                            ErrorMessage =
                                "Bearer token unknown or revoked. Re-pair with a fresh PIN " +
                                "from the engine's Pairing UI.",
                        };
                    }

                    BridgeConnection.Adopt(request.ClientInstanceId);
                    BridgeConnection.SetTokenHash(BearerTokenStore.HashToken(request.BearerToken!));   // spec 047 (ENG-001)
                    return new HandshakeResponse
                    {
                        Status = HandshakeStatus.Ok,
                        EngineVersion = EngineVersion,
                        ChosenProtocolVersion = chosen,
                        EngineCapabilities = Capabilities.For(SafeSettings(ctx), team, library),
                        ServerCanonicalIdentity = _serverCanonicalIdentityProvider(),
                        HostKind = EngineIdentity.HostKind,
                        RunsAs = BridgeCaller.Current?.Name ?? EngineIdentity.RunsAs,   // owner request 2026-11-23: who Windows authentication signs in as
                        // Spec 025 (M3 bridge closure) FR-006: publish the LAN-mode cert
                        // thumbprint so the browser can pin it on first connect and warn
                        // on drift. Null on localhost transports -- WebSocketTransport
                        // does not populate the static when bound to loopback.
                        ServerTlsThumbprint = Transports.WebSocketTransport.LanTlsThumbprint,
                    };
                }

                // LAN mode but neither PIN nor token supplied.
                return new HandshakeResponse
                {
                    Status = HandshakeStatus.PinRequired,
                    EngineVersion = EngineVersion,
                    ChosenProtocolVersion = chosen,
                    ErrorMessage = "LAN mode requires a pairing PIN or bearer token.",
                };
            }

            // 3. Localhost mode: accept any inbound.
            BridgeConnection.Adopt(request.ClientInstanceId);
            return new HandshakeResponse
            {
                Status = HandshakeStatus.Ok,
                EngineVersion = EngineVersion,
                ChosenProtocolVersion = chosen,
                EngineCapabilities = Capabilities.For(SafeSettings(ctx), team, library),
                ServerCanonicalIdentity = _serverCanonicalIdentityProvider(),
                // Spec 041 (R29): how the engine runs, so the web names its styles truthfully (FR-063).
                HostKind = EngineIdentity.HostKind,
                RunsAs = BridgeCaller.Current?.Name ?? EngineIdentity.RunsAs,   // owner request 2026-11-23: who Windows authentication signs in as
            };
        }

        private static string ResolveEngineVersion()
        {
            var asm = typeof(HandshakeHandler).Assembly;
            var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            return string.IsNullOrEmpty(info) ? asm.GetName().Version?.ToString() ?? "0.0.0" : info!;
        }
    }
}
