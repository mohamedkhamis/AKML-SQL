using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Pairing;
using MessagePack;
using Serilog;

namespace AkmlSql.Engine.Transports
{
    /// <summary>
    /// Spec 021 (web edition) -- M3 task T056. WebSocket transport for the engine bridge:
    /// the browser-side <c>EngineConnection</c> (M3 T068) connects to this. One WebSocket
    /// binary message = one MessagePack <see cref="RpcMessage"/> payload. The WebSocket
    /// protocol handles framing; there is no additional <c>[length][CRC]</c> envelope (the
    /// named-pipe envelope was a hand-rolled framing layer that WebSocket replaces).
    ///
    /// Localhost vs LAN
    ///   localhost (default): plaintext ws://, no pairing token required, accepts any
    ///                        loopback connection.
    ///   LAN (T058+):         wss:// only, with installer-generated self-signed cert,
    ///                        pairing-PIN handshake required (T060 -> T063).
    ///
    /// Implementation note: uses <see cref="HttpListener"/> for the HTTP-upgrade dance and
    /// <see cref="WebSocket"/> for the post-upgrade framed stream. This avoids the
    /// Kestrel/AspNetCore dependency on the engine's lightweight console-host model. TLS
    /// support (T058) will add a parallel Kestrel-hosted variant for the LAN-exposed mode;
    /// the localhost path stays on HttpListener since it doesn't need TLS.
    /// </summary>
    public sealed class WebSocketTransport : IRpcTransport
    {
        private readonly WebSocketTransportOptions _options;
        private HttpListener? _listener;
        private CancellationTokenSource? _acceptCts;
        private Task? _acceptLoop;
        private StaticWebResponder? _webResponder;
        private volatile bool _disposed;

        public WebSocketTransport(WebSocketTransportOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));

            // Spec 021 T056: LAN-mode TLS check. Implementation lands in T058.
            if (!_options.IsLoopback && string.IsNullOrEmpty(_options.TlsCertPath))
            {
                throw new InvalidOperationException(
                    "WebSocketTransport: LAN-mode binding (BindAddress != loopback) requires TlsCertPath. " +
                    "Spec 021 FR-013a forbids plaintext WebSocket over LAN. Set TlsCertPath in config.json " +
                    "or bind to 127.0.0.1 for localhost-only mode.");
            }
        }

        /// <inheritdoc />
        public event Func<RpcMessage, CancellationToken, Task<RpcMessage?>>? RequestReceived;

        /// <inheritdoc />
        public Task StartAsync(CancellationToken ct)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(WebSocketTransport));
            if (_listener != null) throw new InvalidOperationException("WebSocketTransport already started.");

            var prefix = BuildPrefix(_options);

            if (!_options.IsLoopback)
            {
                ValidateCertBindingOrThrow(_options.TlsCertPath, _options.Port);
            }

            _listener = new HttpListener();
            _listener.Prefixes.Add(prefix);

            try
            {
                _listener.Start();
            }
            catch (HttpListenerException ex)
            {
                _listener.Close();
                _listener = null;
                if (ex.NativeErrorCode is 183 or 32)
                    throw new InvalidOperationException($"port {_options.Port} is held by another process", ex);
                throw new InvalidOperationException(
                    $"WebSocketTransport: failed to bind {prefix}. " +
                    "On Windows, non-localhost prefixes may need 'netsh http add urlacl' or admin rights. " +
                    "See the installer's LAN-mode setup (T088).",
                    ex);
            }

            _webResponder = StaticWebResponder.Create(_options);
            _acceptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _acceptLoop = Task.Run(() => AcceptLoopAsync(_acceptCts.Token));

            Log.Information("WebSocketTransport listening on {Prefix} ({Mode})",
                prefix, _options.IsLoopback ? "localhost" : "LAN");
            return Task.CompletedTask;
        }

        /// <summary>
        /// Builds the <see cref="HttpListener"/> URI prefix for these options.
        ///
        /// <para>Spec 025 (M3 bridge closure) FR-001..FR-004: non-loopback bindings use
        /// <c>https://</c> so HTTP.SYS terminates TLS via the cert the installer bound with
        /// <c>netsh http add sslcert ipport=&lt;addr&gt;:&lt;port&gt; certhash=&lt;thumb&gt;</c>
        /// (spec 021 T088 — web-tls-setup.ps1). Loopback stays <c>http://</c>; it needs no TLS
        /// and the existing engine tests rely on that.</para>
        ///
        /// <para>The all-interfaces address MUST become the strong wildcard <c>+</c> rather than
        /// the literal <c>0.0.0.0</c>. HTTP.SYS refuses an IP literal as the host of an HTTPS
        /// prefix: <c>HttpListener.Start()</c> throws <c>HttpListenerException 50</c>
        /// (ERROR_NOT_SUPPORTED) from <c>AddPrefixCore</c> — even running as LocalSystem, and
        /// even when the sslcert binding for that exact ip:port already exists. An sslcert
        /// binding on <c>0.0.0.0:&lt;port&gt;</c> is precisely the binding <c>+</c> pairs with.
        /// Shipping the literal made the AkmlSqlWebEngine service crash on every start, which
        /// left the web edition permanently "Offline"; the LAN round-trip test that would have
        /// caught it is still an unimplemented skip.</para>
        ///
        /// <para>A specific host (a real hostname) is passed through untouched — narrowing to one
        /// interface is a legitimate configuration and HTTP.SYS accepts a hostname for HTTPS.</para>
        ///
        /// <para>Finding 9 (PR #249 review): only the literal IP forms (<c>0.0.0.0</c>, <c>::</c>)
        /// are rewritten to <c>+</c>. <c>*</c> (HTTP.SYS's WEAK wildcard) and <c>+</c> (STRONG)
        /// are ALREADY valid prefix hosts in their own right and must pass through UNCHANGED —
        /// folding <c>*</c> into <c>+</c> changes prefix-registration precedence (<c>+</c> claims
        /// the prefix ahead of another service's specific-host registration) or fails with
        /// ERROR_ALREADY_EXISTS where <c>*</c> previously coexisted with that specific-host
        /// registration.</para>
        /// </summary>
        internal static string BuildPrefix(WebSocketTransportOptions options)
        {
            if (options.IsLoopback)
                return $"http://127.0.0.1:{options.Port}/";

            var host = NormalizeAllInterfacesHost(options.BindAddress);
            return $"https://{host}:{options.Port}/";
        }

        /// <summary>
        /// Rewrites the literal all-interfaces spellings the installer/config can produce
        /// (<c>0.0.0.0</c>, and its IPv6 equivalent <c>::</c>) to HTTP.SYS's strong wildcard
        /// <c>+</c>. <c>*</c> and <c>+</c> are HTTP.SYS's OWN wildcard syntax, already valid as a
        /// prefix host, and pass through unchanged (see the Finding 9 remarks on
        /// <see cref="BuildPrefix"/> for why folding <c>*</c> into <c>+</c> is unsafe). Anything
        /// else (a hostname, or null) also passes through unchanged.
        /// </summary>
        private static string? NormalizeAllInterfacesHost(string? bindAddress) =>
            bindAddress is "0.0.0.0" or "::" ? "+" : bindAddress;

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _listener?.IsListening == true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (HttpListenerException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                if (!context.Request.IsWebSocketRequest)
                {
                    _ = Task.Run(() => RespondToHttpAsync(context));
                    continue;
                }

                // Optional: reject non-loopback connections in localhost mode.
                if (_options.IsLoopback && !IsLoopback(context.Request.RemoteEndPoint?.Address))
                {
                    Log.Warning("WebSocketTransport: rejected non-loopback connection from {Addr}",
                        context.Request.RemoteEndPoint);
                    context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                    context.Response.Close();
                    continue;
                }

                // Localhost mode has no PIN, so the only thing between an arbitrary website the user
                // happens to visit and this engine is the browser's Origin header: browsers let any
                // page open a WebSocket to 127.0.0.1. Without this check such a page could drive the
                // engine -- including SQL connections under the engine's Windows identity. LAN mode is
                // gated by the pairing PIN / bearer token instead, and its pages legitimately come from
                // other hosts, so it is not origin-restricted.
                if (_options.IsLoopback && !IsAllowedLocalOrigin(context.Request.Headers["Origin"]))
                {
                    Log.Warning("WebSocketTransport: rejected connection from foreign origin {Origin}",
                        context.Request.Headers["Origin"]);
                    context.Response.StatusCode = (int)HttpStatusCode.Forbidden;
                    context.Response.Close();
                    continue;
                }

                _ = Task.Run(() => HandleConnectionAsync(context, ct));
            }
        }

        private static bool IsLoopback(IPAddress? addr) =>
            addr != null && IPAddress.IsLoopback(addr);

        private async Task RespondToHttpAsync(HttpListenerContext context)
        {
            try
            {
                if (context.Request.Url == null)
                {
                    if (_webResponder != null) await StaticWebResponder.RefuseAsync(context, 400, "Bad request.").ConfigureAwait(false);
                    else { context.Response.StatusCode = 400; context.Response.Close(); }
                    return;
                }
                if (_webResponder == null) { RespondToPlainRequest(context); return; }
                if (context.Request.HttpMethod is not "GET" and not "HEAD")
                {
                    context.Response.Headers["Allow"] = "GET, HEAD";
                    await StaticWebResponder.RefuseAsync(context, 405, "Method not allowed.").ConfigureAwait(false);
                    return;
                }
                if (_options.IsLoopback && !IsAllowedLocalHost(context.Request.Headers["Host"]))
                {
                    await StaticWebResponder.RefuseAsync(context, 400, "Bad host.").ConfigureAwait(false);
                    return;
                }
                var path = context.Request.Url.AbsolutePath;
                if (path.Equals("/akmlsql", StringComparison.OrdinalIgnoreCase) || path.Equals("/akmlsql/", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.Headers["X-AKML-Host"] = "engine";
                    RespondToPlainRequest(context);
                    return;
                }
                await _webResponder.RespondAsync(context).ConfigureAwait(false);
            }
            catch
            {
                try { context.Response.Abort(); } catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException) { }
            }
        }

        internal static bool IsAllowedLocalHost(string? host)
        {
            if (string.IsNullOrEmpty(host) || host.IndexOfAny(new[] { '/', '\\', '?', '#', '@' }) >= 0 ||
                !Uri.TryCreate("http://" + host, UriKind.Absolute, out var address)) return false;
            var name = address.Host.Trim('[', ']');
            return name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || name == "127.0.0.1" || name == "::1";
        }

        /// <summary>
        /// True when a localhost-mode WebSocket upgrade may proceed for this <c>Origin</c> header.
        /// <list type="bullet">
        ///   <item><description>No Origin: not a browser (tests, tools). Browsers always send one on a
        ///   WebSocket upgrade, so its absence cannot be a drive-by web page.</description></item>
        ///   <item><description>A page served from this machine: <c>localhost</c>, a loopback IP, or
        ///   this machine's own name (the IIS site answers on it too).</description></item>
        /// </list>
        /// Everything else -- including the literal <c>null</c> origin that sandboxed frames and
        /// <c>file://</c> pages send -- is refused.
        /// </summary>
        internal static bool IsAllowedLocalOrigin(string? origin)
        {
            if (string.IsNullOrEmpty(origin))
            {
                return true;
            }

            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return false;
            }

            var host = uri.Host.Trim('[', ']');
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
                || host.Equals(Environment.MachineName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address);
        }

        /// <summary>
        /// A request that is not a WebSocket upgrade -- in practice, a person opening the bridge
        /// address in a browser. For a LAN engine that is the step that accepts its self-signed
        /// certificate, after which the browser can open <c>wss://</c> to it; a bare 400 made that
        /// step look like a failure. So GET gets a short explanation; nothing else is served.
        /// </summary>
        private static void RespondToPlainRequest(HttpListenerContext context)
        {
            try
            {
                var method = context.Request.HttpMethod;
                if (method != "GET" && method != "HEAD")
                {
                    context.Response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
                    context.Response.AddHeader("Allow", "GET");
                    context.Response.Close();
                    return;
                }

                var body = System.Text.Encoding.UTF8.GetBytes(PlainRequestPage);
                context.Response.StatusCode = (int)HttpStatusCode.OK;
                context.Response.ContentType = "text/html; charset=utf-8";
                context.Response.AddHeader("Cache-Control", "no-store");
                context.Response.AddHeader("X-Content-Type-Options", "nosniff");
                context.Response.AddHeader("Content-Security-Policy", "default-src 'none'; style-src 'unsafe-inline'");
                context.Response.ContentLength64 = body.Length;
                if (method == "GET")
                {
                    context.Response.OutputStream.Write(body, 0, body.Length);
                }

                context.Response.Close();
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
            {
                // The browser went away mid-response; nothing to report.
            }
        }

        /// <summary>
        /// The page a browser sees at the bridge address. Static, no script, and nothing about this
        /// machine beyond the fact that an engine answers here -- it is reachable without pairing.
        /// </summary>
        internal const string PlainRequestPage =
            "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
            "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
            "<title>AKML SQL engine</title>" +
            "<style>body{font:16px/1.6 system-ui,sans-serif;max-width:40rem;margin:3rem auto;padding:0 1rem;color:#1f2937}" +
            "h1{font-size:1.4rem}code{background:#f3f4f6;padding:0 .25rem;border-radius:3px}</style></head><body>" +
            "<h1>AKML SQL engine: reachable</h1>" +
            "<p>This address is the connection point for AKML SQL Web. There is nothing to use here directly.</p>" +
            "<p>If you opened it to accept its certificate, that is done: this browser can now connect. " +
            "Go back to AKML SQL Web and pair with the PIN from the engine machine " +
            "(<code>%ProgramData%\\AKML SQL Web\\pairing-pin.txt</code>).</p>" +
            "</body></html>";

        private async Task HandleConnectionAsync(HttpListenerContext context, CancellationToken ct)
        {
            WebSocketContext? wsContext = null;
            try
            {
                wsContext = await context.AcceptWebSocketAsync(subProtocol: null).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebSocketTransport: AcceptWebSocketAsync failed");
                try { context.Response.Close(); } catch { /* ignore */ }
                return;
            }

            using var ws = wsContext.WebSocket;
            // Spec 048 (research R23): whether this browser runs on this computer, decided once when the connection opens.
            var onServer = IsPeerOnServer(context);
            var (caller, sameUser) = ResolveCaller(context, onServer);

            // Spec 026 (M4 closure) FR-013a: publish this connection's remote IP as a
            // per-connection ambient so the handshake's pinValidator uses the real source
            // as PairingService's rate-limit bucket key. The scope restores the previous
            // value on connection end so values never leak across connections.
            using (BridgeSourceIp.Set(context.Request.RemoteEndPoint?.Address))
            // Spec 043 follow-up: whose sessions a copy may read — this socket, then the page an accepted handshake names
            // (BridgeConnection.Adopt), so the page's tabs keep their passwords across a reconnect.
            using (BridgeConnection.Set(Guid.NewGuid().ToString("N")))
            // Owner request 2026-11-23: who this browser's Windows authentication signs in to SQL Server as (null: the engine's account).
            using (BridgeCaller.Set(caller))
            {
                BridgeConnection.SetOnServer(onServer);
                BridgeConnection.SetBrowserIsTheEngineUser(sameUser);
                await ServeAsync(ws, ct).ConfigureAwait(false);
            }
        }

        /// <summary>
        /// Owner request of 2026-11-23 ("automatic like SSMS"): the Windows user a browser on this computer signs in to SQL Server
        /// as (<see cref="LoopbackCaller"/>), or null for the engine's own account — a browser on another computer, a caller that
        /// cannot be placed, or <c>bridge.windowsSignInAsBrowserUser</c> off. The identity is not disposed with the connection:
        /// a schema refresh registered for it (<c>SchemaCacheManager</c>) may still use it, and its token closes when it is collected.
        /// </summary>
        /// <param name="onServer">
        /// Spec 048 (T125, research R14): the peer is one of this computer's addresses. With Team mode on, such a browser is placed
        /// through the TCP table as a loopback one is; classic mode keeps the loopback-only rule.
        /// </param>
        private (System.Security.Principal.WindowsIdentity? Identity, bool SameUser) ResolveCaller(HttpListenerContext context, bool onServer)
        {
            if (!_options.WindowsSignInAsBrowserUser || !OperatingSystem.IsWindows()) return (null, false);
            try
            {
                var teamOn = _options.RequireSignIn?.Invoke() == true;
                var resolution = LoopbackCaller.Resolve(context.Request.RemoteEndPoint, context.Request.LocalEndPoint, ownAddress: teamOn && onServer);
                if (resolution.Identity != null)
                    Log.Information("WebSocketTransport: browser process {Pid} signs in to SQL Server as {User}",
                        resolution.ProcessId, resolution.Identity.Name);
                else
                    Log.Information("WebSocketTransport: Windows authentication for {Remote} uses the engine's account ({Reason})",
                        context.Request.RemoteEndPoint, resolution.Reason);
                return (resolution.Identity, resolution.SameUserAsEngine);
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebSocketTransport: could not tell who the browser at {Remote} is; using the engine's account",
                    context.Request.RemoteEndPoint);
                return (null, false);
            }
        }

        private bool IsPeerOnServer(HttpListenerContext context)
        {
            try
            {
                return _options.LocalAddresses?.IsLocal(context.Request.RemoteEndPoint?.Address) ?? false;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebSocketTransport: could not tell whether {Remote} is this computer; treating it as remote",
                    context.Request.RemoteEndPoint);
                return false;
            }
        }

        /// <summary>
        /// Spec 048 (contracts/ipc-team.md §2.2): the requests a connection may send before the Team gate opens. Both are
        /// answered on the read loop.
        /// </summary>
        private static bool IsAdmittedBeforeSignIn(int messageType) =>
            messageType == MessageTypes.HandshakeRequest || messageType == MessageTypes.SignInRequest;

        private async Task ServeAsync(WebSocket socket, CancellationToken ct)
        {
            // Spec 026 (M4 closure) C1 / FR-013c / SC-010: per-connection authentication gate.
            // When the transport requires pairing (LAN mode -- RequirePairingToken is forced true
            // for any non-loopback binding, see EngineHost.BuildWebSocketTransport), a connection
            // may send ONLY a HandshakeRequest until it completes a successful (Status == Ok)
            // handshake. Every other message before that is rejected WITHOUT being dispatched to the
            // router, so the PIN/bearer handshake is a hard precondition for every data-plane RPC --
            // not an advisory message an attacker can skip. Loopback / named-pipe deployments leave
            // RequirePairingToken false, so the gate opens immediately and their behaviour is unchanged.
            //
            // Spec 048 (contracts/ipc-team.md §2.2): with Team mode on (decided when the connection opens; a Team transition
            // closes every connection), every connection — loopback too — starts closed and may send only HandshakeRequest and
            // SignInRequest. The gate opens only when a handler marks the connection (BridgeConnection.IsAuthenticated); a reply
            // that merely reads as "ok" does not count. A connection open when Team mode turns on is refused by the access guard
            // until it closes.
            var teamGate = RequiresSignIn();
            var authenticated = !_options.RequirePairingToken && !teamGate;

            // Spec 043 (research R3, contracts/ipc.md §2): one browser keeps one socket for every query tab, so a request is
            // answered off this read loop and a long query in one tab no longer holds up the others' completion, execute or
            // cancel. Every write goes through this lock (a WebSocket allows one send at a time); replies may leave out of
            // order, and the browser matches them by request id. Notifications (request id 0: DocumentChanged,
            // ConnectionChanged) and the handshake stay on the loop, in arrival order, so anything read after a notification
            // sees it applied. Two runs on one session still queue on that session's connection gate.
            var sendLock = new SemaphoreSlim(1, 1);

            // Spec 047 (ENG-001): a revoke of the pairing this connection authenticated with closes it at once.
            BridgeConnection.SetCloser(reason => CloseWithReasonAsync(socket, sendLock, reason));

            // Spec 048 (contracts/ipc-team.md §4.7): engine-to-browser notices (request id 0) go out under the same lock.
            BridgeConnection.SetNotifier(message => NotifyAsync(socket, sendLock, message, ct));

            while (socket.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                RpcMessage? request;
                try
                {
                    request = await ReadMessageAsync(socket, ct).ConfigureAwait(false);
                }
                catch (WebSocketException) { break; }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    Log.Warning(ex, "WebSocketTransport: read failed");
                    break;
                }

                if (request == null) break;   // peer closed

                // Auth gate: refuse any non-handshake frame until this connection is authenticated.
                // The frame is never handed to the router, so unauthenticated callers cannot reach
                // formatting / schema / AI / session handlers.
                var admitted = teamGate
                    ? IsAdmittedBeforeSignIn(request.MessageType)
                    : request.MessageType == MessageTypes.HandshakeRequest;
                if (!authenticated && !admitted)
                {
                    Log.Warning(
                        "WebSocketTransport: rejected pre-handshake MessageType={Type} from unauthenticated connection",
                        request.MessageType);
                    try
                    {
                        await SendLockedAsync(
                            socket,
                            sendLock,
                            RpcResponseFactory.CreateErrorResponse(
                                teamGate
                                    ? "Authentication required: sign in before sending requests."
                                    : "Authentication required: complete the pairing handshake before sending requests.",
                                request.RequestId),
                            ct).ConfigureAwait(false);
                    }
                    catch (WebSocketException) { break; }
                    continue;
                }

                var handler = RequestReceived;

                // A request on an authenticated connection: answered on the thread pool (R3). The loop reads the next frame
                // at once; the handler keeps the transport's lifetime token, as it did on the loop, so a browser that reloads
                // mid-query does not cancel the statement (its late reply to the closed socket is dropped). The handshake and
                // (spec 048) sign-in stay on the loop, so whatever they settle holds for the next frame.
                if (authenticated && request.RequestId != 0 && request.MessageType != MessageTypes.HandshakeRequest
                    && !(teamGate && request.MessageType == MessageTypes.SignInRequest))
                {
                    var queued = request;
                    _ = Task.Run(() => AnswerAsync(socket, sendLock, handler, queued, ct));
                    continue;
                }

                RpcMessage? response = null;
                if (handler != null)
                {
                    try
                    {
                        response = await handler(request, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                    catch (Exception ex)
                    {
                        Log.Error(ex, "WebSocketTransport: handler failed for MessageType={Type}", request.MessageType);
                        response = RpcResponseFactory.CreateErrorResponse(ex.Message, request.RequestId);
                    }
                }

                // Open the gate ONLY on a genuine, successful handshake response. The MessageType
                // check is load-bearing: HandshakeResponse.Status defaults to "ok", so an error
                // envelope (or any other response) blindly deserialised as a HandshakeResponse would
                // otherwise read as authenticated and re-open the bypass this fix closes.
                //
                // Spec 048: with the Team gate only the handler's mark on the connection opens it (an accepted Team handshake or
                // sign-in sets BridgeConnection.IsAuthenticated).
                if (!authenticated && teamGate)
                {
                    authenticated = BridgeConnection.IsAuthenticated;
                }
                else if (!authenticated &&
                    request.MessageType == MessageTypes.HandshakeRequest &&
                    response != null &&
                    response.MessageType == MessageTypes.HandshakeResponse)
                {
                    authenticated = TryReadHandshakeOk(response);
                }

                if (response != null)
                {
                    try
                    {
                        await SendLockedAsync(socket, sendLock, response, ct).ConfigureAwait(false);
                    }
                    catch (WebSocketException) { break; }
                }
            }

            if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
            {
                try
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "transport shutting down", CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch { /* best effort */ }
            }
        }

        /// <summary>
        /// Spec 043 (R3): one request answered off the read loop. A failing handler still answers its own request id with an
        /// error envelope; a socket that closed while the handler ran just drops the reply.
        /// </summary>
        private static async Task AnswerAsync(
            WebSocket socket,
            SemaphoreSlim sendLock,
            Func<RpcMessage, CancellationToken, Task<RpcMessage?>>? handler,
            RpcMessage request,
            CancellationToken ct)
        {
            if (handler == null) return;
            RpcMessage? response;
            try
            {
                response = await handler(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                Log.Error(ex, "WebSocketTransport: handler failed for MessageType={Type}", request.MessageType);
                response = RpcResponseFactory.CreateErrorResponse(ex.Message, request.RequestId);
            }
            if (response == null) return;

            try
            {
                await SendLockedAsync(socket, sendLock, response, ct).ConfigureAwait(false);
            }
            catch (WebSocketException) { /* the browser went away while this request ran */ }
            catch (ObjectDisposedException) { /* the socket was torn down */ }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { /* the transport is stopping */ }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebSocketTransport: could not write the reply to MessageType={Type} RequestId={Id}", request.MessageType, request.RequestId);
            }
        }

        /// <summary>
        /// Spec 047 (ENG-001), spec 048: sends the close frame (1008 with <paramref name="reason"/>: "pairing revoked", "team mode
        /// turned on", "session ended: …"; contracts/ipc-team.md §2.3) under the connection's send lock. It waits a moment first so
        /// a page that caused its own close still receives the reply; the read loop then sees the peer's close and ends.
        /// </summary>
        private static async Task CloseWithReasonAsync(WebSocket socket, SemaphoreSlim sendLock, string reason)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
            await sendLock.WaitAsync().ConfigureAwait(false);
            try
            {
                if (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseReceived)
                    await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, reason, CancellationToken.None)
                        .ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException)
            {
                // The browser went away first; nothing is left to close.
            }
            finally
            {
                sendLock.Release();
            }
        }

        /// <summary>Spec 048: whether Team mode requires sign-in now; a failing check fails closed.</summary>
        private bool RequiresSignIn()
        {
            if (_options.RequireSignIn == null) return false;
            try
            {
                return _options.RequireSignIn();
            }
            catch (Exception ex)
            {
                Log.Error(ex, "WebSocketTransport: could not read the Team state; this connection must sign in");
                return true;
            }
        }

        /// <summary>
        /// Spec 048 (contracts/ipc-team.md §4.7): writes one engine-to-browser notice. A socket that closed meanwhile drops it.
        /// </summary>
        private static async Task NotifyAsync(WebSocket socket, SemaphoreSlim sendLock, RpcMessage message, CancellationToken ct)
        {
            try
            {
                await SendLockedAsync(socket, sendLock, message, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException)
            {
                // The browser went away; the notice has no one to read it.
            }
        }

        /// <summary>Spec 043 (R3): a WebSocket allows one send at a time; every write of a connection goes through its lock.</summary>
        private static async Task SendLockedAsync(WebSocket socket, SemaphoreSlim sendLock, RpcMessage message, CancellationToken ct)
        {
            await sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (socket.State != WebSocketState.Open && socket.State != WebSocketState.CloseReceived)
                    throw new WebSocketException(WebSocketError.InvalidState, "The socket is no longer open.");
                await WriteMessageAsync(socket, message, ct).ConfigureAwait(false);
            }
            finally
            {
                sendLock.Release();
            }
        }

        /// <summary>
        /// Spec 026 (M4 closure) C1. Returns true only when <paramref name="response"/>'s payload
        /// deserialises to a <see cref="HandshakeResponse"/> whose <c>Status</c> is
        /// <see cref="HandshakeStatus.Ok"/>. Any deserialise failure or non-Ok status returns false
        /// (fail-closed). Callers MUST already have verified the envelope MessageType is
        /// <see cref="MessageTypes.HandshakeResponse"/> before trusting the result.
        /// </summary>
        private static bool TryReadHandshakeOk(RpcMessage response)
        {
            try
            {
                var payload = response.Payload;
                if (payload == null || payload.Length == 0) return false;
                var hs = MessagePackSerializer.Deserialize<HandshakeResponse>(payload);
                return hs != null && hs.Status == HandshakeStatus.Ok;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "WebSocketTransport: could not read handshake response status; treating as unauthenticated");
                return false;
            }
        }

        // ----- Frame I/O ------------------------------------------------------
        // One WebSocket binary message = one MessagePack(RpcMessage) payload.
        // Per contracts/rpc-transport-abstraction.md, no [length][CRC] envelope
        // here -- WebSocket provides framing already.

        private const int InitialReceiveBufferSize = 4 * 1024;
        private const int MaxMessageSize = 16 * 1024 * 1024;   // 16 MB to match named pipe

        private static async Task<RpcMessage?> ReadMessageAsync(WebSocket socket, CancellationToken ct)
        {
            using var ms = new System.IO.MemoryStream();
            var buffer = new byte[InitialReceiveBufferSize];
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                if (result.MessageType != WebSocketMessageType.Binary)
                {
                    throw new InvalidDataException(
                        $"WebSocketTransport: expected binary message, got {result.MessageType}.");
                }
                ms.Write(buffer, 0, result.Count);
                if (ms.Length > MaxMessageSize)
                {
                    throw new InvalidDataException(
                        $"WebSocketTransport: message exceeds {MaxMessageSize} bytes.");
                }
            }
            while (!result.EndOfMessage);

            return MessagePackSerializer.Deserialize<RpcMessage>(ms.ToArray(), cancellationToken: ct);
        }

        private static async Task WriteMessageAsync(WebSocket socket, RpcMessage message, CancellationToken ct)
        {
            var payload = MessagePackSerializer.Serialize(message, cancellationToken: ct);
            // UI test 2026-12-29, LN-2: the page takes a line without a sign of life for a dead one, and sees a frame only when it is complete.
            if (payload.Length > AnnouncedFrameBytes)
            {
                await SendFrameAsync(socket, MessagePackSerializer.Serialize(new RpcMessage
                {
                    MessageType = MessageTypes.AnswerComing,
                    Payload = MessagePackSerializer.Serialize(new AnswerComingMessage { Bytes = payload.Length }, cancellationToken: ct),
                }, cancellationToken: ct), ct).ConfigureAwait(false);
            }
            await SendFrameAsync(socket, payload, ct).ConfigureAwait(false);
        }

        private const int AnnouncedFrameBytes = 256 * 1024;

        private static Task SendFrameAsync(WebSocket socket, byte[] frame, CancellationToken ct) =>
            socket.SendAsync(new ArraySegment<byte>(frame), WebSocketMessageType.Binary, endOfMessage: true, cancellationToken: ct);

        // ----- LAN-mode cert binding validation -----------------------------
        // Spec 025 (M3 bridge closure) FR-002 + Research Decision 5: before opening
        // the HTTPS listener, verify the configured PFX exists on disk and its
        // thumbprint matches the active `netsh http show sslcert ipport=<port>`
        // binding. Mismatch throws with both thumbprints in the message so the
        // operator can diagnose without re-running the installer.

        /// <summary>
        /// Spec 025 (M3 bridge closure) FR-006. SHA-1 hex thumbprint of the LAN-mode
        /// TLS certificate the transport is currently serving. Set by
        /// <see cref="ValidateCertBindingOrThrow"/> when a non-loopback transport starts;
        /// null on localhost-only deployments. <see cref="HandshakeHandler"/> reads it and
        /// publishes it on every <c>HandshakeResponse</c> so the browser can pin / detect drift.
        /// </summary>
        public static string? LanTlsThumbprint { get; private set; }

        internal static void ValidateCertBindingOrThrow(string? pfxPath, int port)
        {
            if (string.IsNullOrWhiteSpace(pfxPath))
            {
                throw new InvalidOperationException(
                    $"WebSocketTransport: TlsCertPath is empty for a non-loopback binding on port {port}. " +
                    "Spec 021 FR-013a forbids plaintext WebSocket over LAN. Set TlsCertPath in config.json " +
                    "or bind to 127.0.0.1 for localhost-only mode.");
            }

            if (!File.Exists(pfxPath))
            {
                throw new InvalidOperationException(
                    $"WebSocketTransport: TlsCertPath does not exist on disk: '{pfxPath}'. " +
                    "Re-run AKMLSQLSetup.exe or check `%ProgramData%/AKML SQL Web/certs/bridge.cer`.");
            }

            string pfxThumb;
            try
            {
                // The installer's web-tls-setup.ps1 emits `bridge.cer` (public part
                // only) because the LocalMachine\My private key is NonExportable --
                // no PFX file is written in production. We accept either:
                //   * CER (the installer's default) via LoadCertificateFromFile
                //   * PFX (user-supplied path) via LoadPkcs12FromFile
                // We only need the thumbprint to compare against the netsh binding,
                // so the private key is not required.
                var raw = File.ReadAllBytes(pfxPath);
                X509Certificate2 cert;
                try
                {
                    cert = X509CertificateLoader.LoadCertificate(raw);
                }
                catch
                {
                    cert = X509CertificateLoader.LoadPkcs12(
                        raw, password: null, X509KeyStorageFlags.EphemeralKeySet);
                }
                using (cert)
                {
                    pfxThumb = cert.Thumbprint;
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"WebSocketTransport: failed to load certificate at '{pfxPath}': {ex.Message}. " +
                    "TlsCertPath accepts either a `.cer` (the installer default) or a `.pfx`. " +
                    "Check the file is a valid certificate and the engine user has read access.", ex);
            }

            string? netshThumb = ReadNetshThumbprint(port);
            if (string.IsNullOrEmpty(netshThumb))
            {
                throw new InvalidOperationException(
                    $"WebSocketTransport: no netsh http sslcert binding found for port {port}. " +
                    "Run `web-tls-setup.ps1` or re-run AKMLSQLSetup.exe to bind the cert.");
            }

            if (!string.Equals(pfxThumb, netshThumb, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "WebSocketTransport: certificate thumbprint mismatch with netsh binding. " +
                    $"TlsCertPath ('{pfxPath}') reports {pfxThumb}; netsh binding for 0.0.0.0:{port} " +
                    $"reports {netshThumb}. Re-run `web-tls-setup.ps1` or update TlsCertPath.");
            }

            // Publish the validated thumbprint so HandshakeHandler can include it in
            // the response per FR-006. The static is set once at LAN startup and never
            // mutated thereafter -- thread-safe by virtue of being write-once.
            LanTlsThumbprint = pfxThumb;
        }

        /// <summary>
        /// Reads the bound cert thumbprint from `netsh http show sslcert ipport=0.0.0.0:&lt;port&gt;`.
        /// Returns null when no binding exists. Locale-dependent on the English label
        /// "Certificate Hash" -- see `contracts/lan-https-binding-contract.md` §"Locale-dependency note".
        /// </summary>
        private static string? ReadNetshThumbprint(int port)
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "netsh.exe",
                    Arguments = $"http show sslcert ipport=0.0.0.0:{port}",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                };
                using var p = Process.Start(psi);
                if (p == null) return null;
                var stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(5000);
                if (p.ExitCode != 0) return null;

                // `Certificate Hash    : <40-hex>` (English Windows). The regex below
                // tolerates extra whitespace and case variation in the label.
                var match = Regex.Match(stdout, @"Certificate\s+Hash\s*:\s*([0-9A-Fa-f]{40})",
                    RegexOptions.IgnoreCase);
                return match.Success ? match.Groups[1].Value : null;
            }
            catch
            {
                return null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed) return;
            _disposed = true;

            try { _acceptCts?.Cancel(); } catch { /* ignore */ }
            try { _listener?.Stop(); } catch { /* ignore */ }
            try { _listener?.Close(); } catch { /* ignore */ }

            if (_acceptLoop != null)
            {
                try { await _acceptLoop.ConfigureAwait(false); }
                catch { /* swallow accept-loop shutdown errors */ }
            }

            _acceptCts?.Dispose();
        }
    }
}
