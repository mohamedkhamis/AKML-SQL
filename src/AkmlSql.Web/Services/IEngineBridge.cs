using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using MessagePack;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M3 task T068. The browser's bridge client: opens a
/// <see cref="IBridgeWebSocket"/> to a paired engine, performs the handshake, and
/// exposes request/response RPC. Implements exponential-backoff reconnect (FR-017)
/// and preserves the editor state across disconnect.
/// </summary>
public interface IEngineBridge : IAsyncDisposable
{
    /// <summary>Latest known state of the underlying WebSocket + handshake.</summary>
    BridgeState State { get; }

    /// <summary>
    /// The URL that actually answered, once a connect has succeeded; null before then. Exposed
    /// because the scheme is now probed rather than assumed, so "which endpoint are we actually on"
    /// is no longer derivable from the saved connection.
    ///
    /// <para>
    /// Defaulted rather than abstract: it is diagnostic detail, and the several test doubles that
    /// implement this interface have no meaningful answer for it. Forcing each of them to write
    /// <c>=> null</c> would be churn that tells the reader nothing.
    /// </para>
    /// </summary>
    string? ConnectedUrl => null;

    /// <summary>Raised whenever <see cref="State"/> changes.</summary>
    event Action<BridgeState>? StateChanged;

    /// <summary>
    /// Spec 025 (M3 closure) US3 / FR-016. Raised when the reconnect loop schedules
    /// the next retry, carrying the wall-clock instant at which the retry will fire.
    /// Sibling event to <see cref="StateChanged"/> (kept separate to avoid breaking
    /// existing subscribers — see contracts/backoff-schedule-contract.md §Status-bar).
    /// Subscribers compute the countdown locally via
    /// <c>nextRetryAt - DateTimeOffset.UtcNow</c>. A value of <c>null</c> means the
    /// loop is currently in flight ("trying now…"). The event also fires once with
    /// <c>null</c> right when the loop exits.
    /// </summary>
    event Action<DateTimeOffset?>? RetryScheduled;

    /// <summary>
    /// UI test 2026-12-29, CN-9: the bridge is dialling a lost engine again by itself, whatever <see cref="State"/> says between
    /// two attempts. Nobody else dials meanwhile: a second dialler only got in its way.
    /// </summary>
    bool IsReconnecting => false;

    /// <summary>When the next attempt of that loop is due; null while one is under way.</summary>
    DateTimeOffset? NextRetryAt => null;

    /// <summary>While <see cref="IsReconnecting"/>: the next attempt is made now, and the waits start again from the shortest.</summary>
    void RetryNow() { }

    /// <summary>
    /// Spec 025 follow-on (TLS fingerprint UI dialog — previously a deferred §Out of
    /// Scope item). Raised when a handshake response carries a <c>ServerTlsThumbprint</c>
    /// that differs from the pinned value on the same connection. The bridge still
    /// auto-trusts the new value in-memory (matches the original non-blocking-warning
    /// design); subscribers surface a banner so the user can review the drift. Args:
    /// connection name + old thumbprint + new thumbprint (both raw — UI is expected
    /// to redact to <c>Last12()</c>). The bridge fires this event before logging the
    /// Warn diagnostic, so subscribers and logs see the same drift event.
    /// </summary>
    event Action<TlsFingerprintMismatch>? FingerprintMismatchDetected;

    /// <summary>Capabilities the engine advertised on the most recent handshake. Empty when disconnected.</summary>
    string[] EngineCapabilities { get; }

    /// <summary>Engine version from the most recent handshake.</summary>
    string? EngineVersion { get; }

    /// <summary>Spec 041 (R29): how the engine runs — <c>ide</c>, <c>service</c> or <c>console</c>; null from an older
    /// engine or when disconnected.</summary>
    string? EngineHostKind => null;

    /// <summary>Spec 041 (R29): the account the engine runs as; null when unknown or disconnected.</summary>
    string? EngineRunsAs => null;

    /// <summary>
    /// Connect + handshake against <paramref name="connection"/>. When LAN mode, the
    /// caller has supplied the unwrapped <paramref name="bearerToken"/> (the bridge
    /// does not unwrap it itself). When a PIN is supplied the engine mints a new
    /// token which the caller stores via <see cref="IPairingTokenVault"/>.
    /// </summary>
    Task<HandshakeResponse> ConnectAsync(
        EngineConnection connection,
        string? bearerToken,
        string? pairingPin,
        CancellationToken ct);

    /// <summary>
    /// Spec 048 (contracts/ipc-team.md §2.1): the same, carrying the remembered Team session token (key 7). An engine with Team
    /// mode on answers <see cref="HandshakeStatus.SignInRequired"/> when the token is missing, expired or ended.
    /// </summary>
    Task<HandshakeResponse> ConnectAsync(
        EngineConnection connection,
        string? bearerToken,
        string? pairingPin,
        string? sessionToken,
        CancellationToken ct) => ConnectAsync(connection, bearerToken, pairingPin, ct);

    /// <summary>
    /// Spec 048 (review R44): the engine record the bridge was last pointed at (connected, waiting for a sign-in, or dialling
    /// again after a drop); null before a connect and after a disconnect. Settings › Connections can point the bridge at
    /// another engine than the one that was active when the page started, so a sign-in is filed under this one.
    /// </summary>
    EngineConnection? ConnectedEngine => null;

    /// <summary>
    /// UI test 2026-12-29, SI-6: this browser as the handshake named it ("Edge on Windows · http://server:47291"); null before a
    /// connect or when the page could not tell.
    /// </summary>
    string? BrowserLabel => null;

    /// <summary>Spec 048: the most recent handshake reply; null before one and after a disconnect.</summary>
    HandshakeResponse? LastHandshake => null;

    /// <summary>Spec 048: the engine's Team state from the last handshake (<c>never</c> · <c>on</c> · <c>off</c>); null when unknown.</summary>
    string? TeamMode => LastHandshake?.TeamMode;

    /// <summary>Spec 048: the signed-in account, on an accepted Team handshake.</summary>
    AccountDto? Account => LastHandshake?.Account;

    /// <summary>Spec 048 (research R23): this browser runs on the engine's computer, so Team mode may be turned on or off here.</summary>
    bool CanManageTeamHere => LastHandshake?.CanManageTeamHere ?? false;

    /// <summary>
    /// Spec 048 (contracts/ipc-team.md §4.7): a frame the engine sent on its own (request id 0), such as <c>AccountNotice</c>.
    /// </summary>
    event Action<RpcMessage>? NotificationReceived
    {
        add { }
        remove { }
    }

    /// <summary>
    /// UI test 2026-12-29 (AD-2): the engine refused a request because the account must choose a new password first. Raised for
    /// every such refusal; the notice that says so may be late, or lost with the link.
    /// </summary>
    event Action? PasswordChangeRequired
    {
        add { }
        remove { }
    }

    /// <summary>
    /// Send <paramref name="request"/> and await the matching response. Honours the
    /// per-call <paramref name="ct"/>; on disconnect during the wait, throws. A request that is refused because a new
    /// password is due waits for it and is sent again, except a statement and the changes of a grid (AD-2).
    /// </summary>
    Task<TResponse> SendAsync<TRequest, TResponse>(
        int requestMessageType,
        TRequest request,
        CancellationToken ct)
        where TRequest : class
        where TResponse : class;

    /// <summary>
    /// The same, and it throws <see cref="OperationCanceledException"/> when the engine has not answered within
    /// <paramref name="answerWithin"/>. The time the user takes to choose a new password does not count (AD-2).
    /// </summary>
    async Task<TResponse> SendAsync<TRequest, TResponse>(
        int requestMessageType,
        TRequest request,
        TimeSpan answerWithin,
        CancellationToken ct)
        where TRequest : class
        where TResponse : class
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(answerWithin);
        return await SendAsync<TRequest, TResponse>(requestMessageType, request, limit.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Spec 030 — fire-and-forget send for engine NOTIFICATIONS (ResponseMessageType = 0), e.g.
    /// <c>ConnectionChanged</c> / <c>DocumentChanged</c>. Awaits the socket <em>send</em> only; the
    /// engine sends no reply, so no pending-request entry is registered (registering one would leak
    /// and the await would hang forever). Frames are delivered in call order over the single socket,
    /// so a caller may send <c>DocumentChanged</c> then a completion request and rely on the engine
    /// seeing the document first.
    /// </summary>
    Task SendNotificationAsync<TPayload>(int messageType, TPayload payload, CancellationToken ct)
        where TPayload : class;

    Task DisconnectAsync();
}

/// <summary>
/// Spec 048: the engine answered a request with its error envelope — the access guard's refusal ("You don't have permission
/// to …"), "Your session has ended. Sign in again.", or a malformed request. The text is the engine's, meant to be shown.
/// </summary>
public sealed class EngineRefusedException(string message) : InvalidOperationException(message);

/// <summary>
/// UI test 2026-12-29, SI-4: the link to the engine is down, or went down before the answer came. It tells a request that may be
/// sent again from one the engine refused; both are <see cref="InvalidOperationException"/>s, as the callers expect.
/// </summary>
public sealed class EngineLinkLostException(string message = "Can't reach the AKML server.", bool sent = false) : InvalidOperationException(message)
{
    /// <summary>The request had left the page, so the engine may have done what it asks (UI test 2026-12-29, CB-1, CC-2); otherwise it never saw it.</summary>
    public bool Sent { get; } = sent;
}

public enum BridgeState
{
    Disconnected,
    Connecting,
    Open,
    Reconnecting,
    Failed,

    /// <summary>
    /// Spec 048: the engine has Team mode on and this browser has no valid session. The socket stays open for the sign-in;
    /// nothing reconnects or backs off while it is open. A socket that is lost in this state is dialled again like an open
    /// bridge's (review R43), and the engine's answer brings this state back.
    /// </summary>
    SignInRequired,
}

/// <summary>Spec 042 (T121): the one way to ask whether the paired engine advertises a capability.</summary>
public static class EngineBridgeCapabilities
{
    /// <summary>True when the last handshake listed <paramref name="capability"/>. False with no engine: the list is then empty.</summary>
    public static bool Advertises(this IEngineBridge bridge, string capability) =>
        Array.IndexOf(bridge.EngineCapabilities ?? Array.Empty<string>(), capability) >= 0;
}

/// <summary>
/// Spec 025 follow-on. Carries the data a TLS-fingerprint-drift UI needs.
/// </summary>
public sealed record TlsFingerprintMismatch(string ConnectionName, string OldThumbprint, string NewThumbprint);

internal sealed partial class EngineBridge : IEngineBridge
{
    private readonly Func<IBridgeWebSocket> _socketFactory;
    private readonly IDiagnosticsRingBuffer _diagnostics;
    private readonly IPairingTokenVault? _tokenVault;
    private readonly IConnectionStore? _connections;
    private readonly Func<TimeSpan, TimeSpan, TimeSpan> _jitterSource;

    private IBridgeWebSocket? _socket;
    private Task? _receiveLoop;
    private int _nextRequestId;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<RpcMessage>> _pendingRequests = new();

    // Spec 025 (M3 closure) US3 — reconnect plumbing per contracts/backoff-schedule-contract.md.
    private readonly BackoffSchedule _backoff;
    private CancellationTokenSource? _reconnectCts;
    private Task? _reconnectLoop;
    private object? _reconnecting;                 // the running loop's own token
    private TaskCompletionSource? _wakeRetry;      // cuts the wait before the next attempt short
    private bool _userDisconnectRequested;
    private EngineConnection? _lastConnection;
    private string? _lastBearerToken;
    // Spec 048: the Team session token the last connect carried; a reconnect after a link drop sends it again.
    private string? _lastSessionToken;

    // Spec 043 follow-up (review): this page, to the engine — made once per bridge (one per page), sent on every handshake so a
    // reconnect after a link drop is still the same page, and never stored. The engine copies a session's password (New query)
    // only into a request from the page that connected that session.
    private readonly string _clientInstanceId = Guid.NewGuid().ToString("N");

    /// <summary>Production-DI constructor. Token vault + connection store are required for the
    /// US3 revocation path; tests that don't exercise reconnect can use the test-only
    /// constructor below.</summary>
    public EngineBridge(
        Func<IBridgeWebSocket> socketFactory,
        IDiagnosticsRingBuffer diagnostics,
        IPairingTokenVault tokenVault,
        IConnectionStore connections)
        : this(socketFactory, diagnostics, tokenVault, connections, jitterSource: null)
    {
    }

    /// <summary>Spec 021 compatibility ctor — used by HandshakeClientTests, BridgeRoutedServicesTests.
    /// Reconnect path is still functional but revocation cleanup is a no-op (vault + store null).</summary>
    public EngineBridge(Func<IBridgeWebSocket> socketFactory, IDiagnosticsRingBuffer diagnostics)
        : this(socketFactory, diagnostics, tokenVault: null, connections: null, jitterSource: null)
    {
    }

    /// <summary>Test-only ctor with an injectable jitter source for deterministic backoff
    /// assertions. The jitter source receives <c>(-100ms, +100ms)</c> on every call and
    /// returns the per-step offset to add to the deterministic base delay.</summary>
    internal EngineBridge(
        Func<IBridgeWebSocket> socketFactory,
        IDiagnosticsRingBuffer diagnostics,
        IPairingTokenVault? tokenVault,
        IConnectionStore? connections,
        Func<TimeSpan, TimeSpan, TimeSpan>? jitterSource)
    {
        _socketFactory = socketFactory ?? throw new ArgumentNullException(nameof(socketFactory));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _tokenVault = tokenVault;
        _connections = connections;
        _jitterSource = jitterSource ?? DefaultJitter;
        _backoff = new BackoffSchedule(_jitterSource);
    }

    private static readonly Random _rng = new();
    private static TimeSpan DefaultJitter(TimeSpan min, TimeSpan max)
    {
        var range = (max - min).TotalMilliseconds;
        var offset = _rng.NextDouble() * range + min.TotalMilliseconds;
        return TimeSpan.FromMilliseconds(offset);
    }

    private BridgeState _state = BridgeState.Disconnected;
    public BridgeState State
    {
        get => _state;
        private set
        {
            if (_state == value) return;
            _state = value;
            FollowPasswordWait(value);
            StateChanged?.Invoke(_state);
        }
    }
    public event Action<BridgeState>? StateChanged;
    public event Action<DateTimeOffset?>? RetryScheduled;
    public event Action<TlsFingerprintMismatch>? FingerprintMismatchDetected;
    public event Action<RpcMessage>? NotificationReceived;

    /// <summary>An attempt that got no answer in this time counts as failed, so that it cannot hold up the next one.</summary>
    internal static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(15);

    public bool IsReconnecting => _reconnecting != null;
    public DateTimeOffset? NextRetryAt { get; private set; }

    public void RetryNow()
    {
        _backoff.Reset();
        _wakeRetry?.TrySetResult();
    }

    private void ScheduleRetry(DateTimeOffset? at)
    {
        NextRetryAt = at;
        RetryScheduled?.Invoke(at);
    }

    public EngineConnection? ConnectedEngine => _lastConnection;

    public string? BrowserLabel { get; private set; }
    public HandshakeResponse? LastHandshake { get; private set; }
    public string? TeamMode => LastHandshake?.TeamMode;
    public AccountDto? Account => LastHandshake?.Account;
    public bool CanManageTeamHere => LastHandshake?.CanManageTeamHere ?? false;

    /// <summary>
    /// The URL that actually answered, once a connect has succeeded. Surfaced for diagnostics: when
    /// somebody reports "it will not connect", the first useful question is which scheme and port
    /// were reached, and guessing that from the saved connection is exactly the mistake this class
    /// used to make.
    /// </summary>
    public string? ConnectedUrl { get; private set; }

    public string[] EngineCapabilities { get; private set; } = Array.Empty<string>();
    public string? EngineVersion { get; private set; }
    public string? EngineHostKind { get; private set; }
    public string? EngineRunsAs { get; private set; }

    public Task<HandshakeResponse> ConnectAsync(
        EngineConnection connection,
        string? bearerToken,
        string? pairingPin,
        CancellationToken ct) => ConnectAsync(connection, bearerToken, pairingPin, sessionToken: null, ct);

    public async Task<HandshakeResponse> ConnectAsync(
        EngineConnection connection,
        string? bearerToken,
        string? pairingPin,
        string? sessionToken,
        CancellationToken ct)
    {
        if (connection == null) throw new ArgumentNullException(nameof(connection));
        _lastSessionToken = sessionToken;

        // Spec 025 US3 — remember what we connected to so the reconnect loop can retry
        // the same target with the same bearer (replay path per FR-013). The user-disconnect
        // flag clears here because a fresh ConnectAsync call is a user intent, not a
        // reconnect from the previous loop.
        _lastConnection = connection;
        _lastBearerToken = bearerToken;
        _userDisconnectRequested = false;

        State = BridgeState.Connecting;
        await CloseSocketOnlyAsync().ConfigureAwait(false);    // close any prior socket, keep reconnect context

        // The scheme is probed rather than inferred from the IsLocalhost checkbox. See
        // EngineEndpoint for why: that checkbox conflated "no PIN needed" with "no TLS", so ticking
        // it against a TLS bridge produced a connection reset and a pill stuck on "Connecting…".
        var candidates = EngineEndpoint.CandidateUrls(connection.Host, connection.Port, connection.ResolvedScheme, connection.StrictScheme);
        Exception? lastFailure = null;
        var connected = false;

        foreach (var url in candidates)
        {
            _socket = _socketFactory();
            try
            {
                await _socket.ConnectAsync(url, ct).ConfigureAwait(false);
                ConnectedUrl = url;
                connection.ResolvedScheme = EngineEndpoint.SchemeOf(url);
                connected = true;
                break;
            }
            catch (Exception ex)
            {
                lastFailure = ex;
                _diagnostics.Log(DiagnosticLevel.Trace, "bridge", $"{url} did not answer: {ex.Message}");
                await CloseSocketOnlyAsync().ConfigureAwait(false);
                if (ct.IsCancellationRequested) break;
            }
        }

        if (!connected)
        {
            State = BridgeState.Failed;
            _diagnostics.Log(DiagnosticLevel.Error, "bridge",
                $"Could not reach the engine at {connection.Host}:{connection.Port}. " +
                $"Tried {string.Join(", ", candidates)}. Last error: {lastFailure?.Message}");
            ct.ThrowIfCancellationRequested();
            throw lastFailure ?? new InvalidOperationException(
                $"No reachable engine endpoint at {connection.Host}:{connection.Port}.");
        }

        var socket = _socket!;
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(socket));

        // Spec 047 (ENG-001): name this browser and page, so the engine's paired-browser list can tell them apart.
        string? label = null;
        try { label = await socket.GetBrowserLabelAsync().ConfigureAwait(false); }
        catch (Exception) { /* a label is display only; the handshake goes on without it */ }
        BrowserLabel = label;

        // Send the handshake request as the first frame.
        var handshakeRequest = new HandshakeRequest
        {
            PairingPin = pairingPin,
            BearerToken = bearerToken,
            WebVersion = AkmlSql.Core.AppVersion.Current,
            ProtocolVersionMin = 1,
            ProtocolVersionMax = 1,
            BrowserLabel = string.IsNullOrWhiteSpace(label) ? "Web edition" : label,
            ClientInstanceId = _clientInstanceId,
            SessionToken = sessionToken,
        };
        HandshakeResponse response;
        try
        {
            response = await SendAsync<HandshakeRequest, HandshakeResponse>(
                MessageTypes.HandshakeRequest, handshakeRequest, ct).ConfigureAwait(false);
        }
        catch (Exception) when (ReferenceEquals(socket, _socket))
        {
            // No answer: the attempt has failed. The page must not stay on "connecting" with a socket nobody uses.
            await CloseSocketOnlyAsync().ConfigureAwait(false);
            State = BridgeState.Failed;
            throw;
        }
        LastHandshake = response;

        if (response.Status == HandshakeStatus.SignInRequired)
        {
            // Spec 048 (contracts/ipc-team.md §2.2): the engine waits for a sign-in on this very socket. Not a failure, and
            // nothing to retry: the sign-in page takes over.
            EngineVersion = response.EngineVersion;
            await ThrowIfAlreadyLostAsync().ConfigureAwait(false);
            State = BridgeState.SignInRequired;
            _diagnostics.Log(DiagnosticLevel.Info, "bridge", "The engine has Team mode on: sign in to continue.");
            return response;
        }

        if (response.Status != HandshakeStatus.Ok)
        {
            State = BridgeState.Failed;
            _diagnostics.Log(DiagnosticLevel.Warn, "bridge",
                $"Handshake declined: {response.Status} -- {response.ErrorMessage}");
            return response;   // caller inspects Status and surfaces the right UI affordance
        }

        // Review WEB-05: a PIN pairing came in with no bearer and was issued one. The reconnect loop replays the token
        // this connection now holds — the new one — not the null it started with, which the engine would answer with
        // PinRequired (and the loop used to take that for a revoked pairing and delete the token the picker just stored).
        if (!string.IsNullOrEmpty(response.NewBearerToken)) _lastBearerToken = response.NewBearerToken;

        EngineCapabilities = response.EngineCapabilities ?? Array.Empty<string>();
        EngineVersion = response.EngineVersion;
        EngineHostKind = response.HostKind;
        EngineRunsAs = response.RunsAs;

        // Spec 025 (M3 bridge closure) FR-006: TLS fingerprint diagnostic.
        // The engine populates ServerTlsThumbprint only for non-loopback transports;
        // localhost connects leave it null and skip this entire block.
        if (!string.IsNullOrEmpty(response.ServerTlsThumbprint))
        {
            if (string.IsNullOrEmpty(connection.TlsFingerprint))
            {
                connection.TlsFingerprint = response.ServerTlsThumbprint;
                _diagnostics.Log(DiagnosticLevel.Info, "bridge",
                    $"Pinned TLS fingerprint for connection '{connection.Name}': {Last12(response.ServerTlsThumbprint)}. " +
                    "The picker persists the connection record after this call returns via IConnectionStore.AddAsync / UpdateAsync — " +
                    "no extra work required of the caller.");
            }
            else if (!string.Equals(connection.TlsFingerprint, response.ServerTlsThumbprint, StringComparison.OrdinalIgnoreCase))
            {
                // Spec 025 follow-on: fire the event BEFORE the log so subscribers and
                // log readers see the same single drift, and so the UI banner can surface
                // it (in addition to the Warn diagnostic for headless / log-only audits).
                var mismatch = new TlsFingerprintMismatch(
                    ConnectionName: connection.Name,
                    OldThumbprint: connection.TlsFingerprint ?? string.Empty,
                    NewThumbprint: response.ServerTlsThumbprint!);
                try { FingerprintMismatchDetected?.Invoke(mismatch); }
                catch (Exception ex)
                {
                    _diagnostics.Log(DiagnosticLevel.Warn, "bridge",
                        $"FingerprintMismatchDetected subscriber threw: {ex.Message}");
                }
                _diagnostics.Log(DiagnosticLevel.Warn, "bridge",
                    $"TLS fingerprint for connection '{connection.Name}' changed from {Last12(connection.TlsFingerprint)} " +
                    $"to {Last12(response.ServerTlsThumbprint)}. " +
                    "This is expected after a cert regeneration on the engine host. " +
                    "The user-facing TlsFingerprintMismatchBanner now surfaces the drift in the UI.");
                connection.TlsFingerprint = response.ServerTlsThumbprint;
            }
        }

        await ThrowIfAlreadyLostAsync().ConfigureAwait(false);
        State = BridgeState.Open;
        _diagnostics.Log(DiagnosticLevel.Info, "bridge",
            $"Connected to engine {EngineVersion} with {EngineCapabilities.Length} {(EngineCapabilities.Length == 1 ? "capability" : "capabilities")}.");
        return response;
    }

    // UI test 2026-12-29, GR-6: the socket whose receive loop ended before its connect was done.
    private IBridgeWebSocket? _lostWhileConnecting;

    /// <summary>
    /// GR-6: the engine answered the handshake and was gone before the answer was read. The receive loop saw no open link then, so it
    /// started no reconnect; calling the link open now would leave the page on "Live" with nothing behind it. The attempt has failed.
    /// </summary>
    private async Task ThrowIfAlreadyLostAsync()
    {
        if (_socket != null && !ReferenceEquals(_lostWhileConnecting, _socket)) return;
        await CloseSocketOnlyAsync().ConfigureAwait(false);
        State = BridgeState.Failed;
        throw new InvalidOperationException("The AKML server closed the connection right after it was opened.");
    }

    private static string Last12(string? thumb) =>
        string.IsNullOrEmpty(thumb) ? "<empty>" :
        thumb.Length <= 12 ? thumb : "…" + thumb.Substring(thumb.Length - 12);

    private async Task<TResponse> SendOnceAsync<TRequest, TResponse>(
        int requestMessageType,
        TRequest request,
        CancellationToken ct)
        where TRequest : class
        where TResponse : class
    {
        if (_socket is not { State: BridgeWebSocketState.Open } socket)
        {
            throw new EngineLinkLostException("Bridge is not open.");
        }

        var requestId = Interlocked.Increment(ref _nextRequestId);
        var tcs = new TaskCompletionSource<RpcMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRequests[requestId] = tcs;

        try
        {
            var envelope = new RpcMessage
            {
                MessageType = requestMessageType,
                RequestId = requestId,
                Payload = MessagePackSerializer.Serialize(request),
            };
            var frame = MessagePackSerializer.Serialize(envelope);
            try { await socket.SendAsync(frame, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is not OperationCanceledException) { throw new RequestNotSentException(ex); }
            WatchLine(socket, frame.Length);   // LN-2

            using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
            var response = await tcs.Task.ConfigureAwait(false);

            // Spec 048: a refusal (the access guard, a missing payload) is the engine's error envelope, not the reply type.
            if (response.MessageType == MessageTypes.Error && typeof(TResponse) != typeof(ErrorInfo))
            {
                string? text = null;
                try { text = response.Payload is { Length: > 0 } ? MessagePackSerializer.Deserialize<ErrorInfo>(response.Payload).Message : null; }
                catch (MessagePackSerializationException) { /* an envelope without a readable text */ }
                throw new EngineRefusedException(text ?? "The engine refused the request.");
            }

            if (response.Payload == null || response.Payload.Length == 0)
            {
                return default!;
            }
            return MessagePackSerializer.Deserialize<TResponse>(response.Payload);
        }
        finally
        {
            if (_pendingRequests.TryRemove(requestId, out _) && tcs.Task.IsCanceled) _givenUp = true;
        }
    }

    public async Task SendNotificationAsync<TPayload>(int messageType, TPayload payload, CancellationToken ct)
        where TPayload : class
    {
        if (_socket == null || _socket.State != BridgeWebSocketState.Open)
        {
            throw new EngineLinkLostException("Bridge is not open.");
        }

        // RequestId = 0: the engine routes by MessageType and the handler has ResponseMessageType = 0,
        // so no reply frame is produced. We deliberately do NOT add a _pendingRequests entry.
        var envelope = new RpcMessage
        {
            MessageType = messageType,
            RequestId = 0,
            Payload = MessagePackSerializer.Serialize(payload),
        };
        var frame = MessagePackSerializer.Serialize(envelope);
        await _socket.SendAsync(frame, ct).ConfigureAwait(false);
    }

    private async Task ReceiveLoopAsync(IBridgeWebSocket socket)
    {
        try
        {
            while (true)
            {
                var frame = await socket.ReceiveAsync(CancellationToken.None).ConfigureAwait(false);
                if (frame == null) break;

                RpcMessage envelope;
                try { envelope = MessagePackSerializer.Deserialize<RpcMessage>(frame); }
                catch (Exception ex)
                {
                    Line.Heard();
                    _diagnostics.Log(DiagnosticLevel.Warn, "bridge", $"Bad inbound frame: {ex.Message}");
                    continue;
                }

                if (HeardFrame(envelope)) continue;

                if (_pendingRequests.TryRemove(envelope.RequestId, out var tcs))
                {
                    tcs.TrySetResult(envelope);
                }
                else if (envelope.RequestId == 0 && NotificationReceived is { } notify)
                {
                    // Spec 048 (contracts/ipc-team.md §4.7): a notice the engine sent on its own.
                    try { notify(envelope); }
                    catch (Exception ex)
                    {
                        _diagnostics.Log(DiagnosticLevel.Warn, "bridge", $"A notification subscriber threw: {ex.Message}");
                    }
                }
                else
                {
                    _diagnostics.Log(DiagnosticLevel.Trace, "bridge",
                        $"Unsolicited frame: type={envelope.MessageType} requestId={envelope.RequestId}");
                }
            }
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "bridge", $"Receive loop crashed: {ex.Message}");
        }
        finally
        {
            FailAllPending(new EngineLinkLostException("Bridge disconnected.", sent: true));
        }

        // Spec 025 US3 — receive-loop exit fork (kept outside finally because C# forbids
        // `return` from inside one; the unconditional pending-request cleanup lives in
        // the finally above):
        //   1) Disowned by CloseSocketOnlyAsync (it nulled or replaced _socket) — the
        //      caller manages state; we leave without touching it.
        //   2) User called DisconnectAsync — transition to Disconnected.
        //   3) Initial handshake never reached Open (Failed/Connecting at drop) — no
        //      auto-reconnect; surface Disconnected and let the user retry manually.
        //   4) Unexpected close from an established (Open) session — reconnect.
        //   5) Spec 048 (review R43): unexpected close while waiting for a sign-in — reconnect too. The engine restarted
        //      under the sign-in page; without this the form stayed disabled ("Can't reach the AKML server") with nothing
        //      dialling again. The loop replays this page's own token and ends in SignInRequired again.
        if (!ReferenceEquals(socket, _socket)) return;

        if (_userDisconnectRequested)
        {
            State = BridgeState.Disconnected;
            return;
        }

        if (State is not (BridgeState.Open or BridgeState.SignInRequired) || _lastConnection == null)
        {
            _lostWhileConnecting = socket;
            State = BridgeState.Disconnected;
            return;
        }

        _socket = null;
        State = BridgeState.Reconnecting;
        _backoff.Reset();
        _reconnectCts = new CancellationTokenSource();
        var reconnectCt = _reconnectCts.Token;
        var loop = _reconnecting = new object();
        _reconnectLoop = Task.Run(() => ReconnectLoopAsync(loop, reconnectCt));
    }

    private async Task ReconnectLoopAsync(object loop, CancellationToken ct)
    {
        try
        {
            // The engine that was lost, also when an attempt at another one (Settings › Connections) fails meanwhile.
            if (_lastConnection is not { } target) return;
            var (targetBearer, sessionToken) = (_lastBearerToken, _lastSessionToken);
            while (!ct.IsCancellationRequested)
            {
                var delay = _backoff.NextDelay();
                var wake = _wakeRetry = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ScheduleRetry(DateTimeOffset.UtcNow + delay);

                using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    await Task.WhenAny(Task.Delay(delay, wait.Token), wake.Task).ConfigureAwait(false);
                    wait.Cancel();
                }
                if (ReferenceEquals(_wakeRetry, wake)) _wakeRetry = null;

                // A later drop has a loop of its own.
                if (ct.IsCancellationRequested || _userDisconnectRequested || !ReferenceEquals(_reconnecting, loop)) return;

                // Someone else connected during the wait (auto-connect on a wake, Settings › Connections): dialling again
                // would only close the socket a sign-in may be typed into (review R43).
                if (State is BridgeState.Open or BridgeState.SignInRequired) return;

                // This loop's own attempt is over, so somebody dials another engine right now: that one ends first (CN-9).
                if (State == BridgeState.Connecting) continue;

                ScheduleRetry(null);   // "trying now…"

                // A paired connection whose token is not in memory (the vault holds it) reconnects with the stored one.
                var bearer = targetBearer ?? await StoredBearerAsync(target).ConfigureAwait(false);

                HandshakeResponse? response = null;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attempt.CancelAfter(AttemptTimeout);
                try
                {
                    response = await ConnectAsync(target, bearer, pairingPin: null, sessionToken, attempt.Token)
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _diagnostics.Log(DiagnosticLevel.Warn, "bridge",
                        $"Reconnect attempt failed: {ex.Message}");
                    // ConnectAsync set State = Failed on throw; restore Reconnecting so the
                    // status bar's countdown comes back rather than freezing on Failed.
                    State = BridgeState.Reconnecting;
                    continue;
                }

                if (response.Status == HandshakeStatus.PinRequired && bearer == null)
                {
                    // Nothing was offered, so nothing was rejected: there is no token here to reconnect with. Terminal, but
                    // the stored pairing (if any) is left alone — only a token the engine refused is evidence of revocation.
                    _diagnostics.Log(DiagnosticLevel.Warn, "bridge",
                        $"'{target.Name}' needs its pairing PIN, and this browser holds no token for it — pair again.");
                    _userDisconnectRequested = true;
                    await CloseSocketOnlyAsync().ConfigureAwait(false);
                    State = BridgeState.Failed;
                    return;
                }

                if (response.Status == HandshakeStatus.PinRequired)
                {
                    // Bearer was revoked. Terminal — surface re-pair UI and exit.
                    _diagnostics.Log(DiagnosticLevel.Warn, "bridge",
                        $"Bearer revoked for '{target.Name}' — re-pair required.");
                    if (_tokenVault != null)
                    {
                        try { await _tokenVault.RemoveAsync(target.Id).ConfigureAwait(false); }
                        catch (Exception ex)
                        {
                            _diagnostics.Log(DiagnosticLevel.Warn, "bridge",
                                $"Token vault clear failed for '{target.Id}': {ex.Message}");
                        }
                    }
                    if (_connections != null)
                    {
                        target.BearerTokenWrappedRef = null;
                        try { await _connections.UpdateAsync(target).ConfigureAwait(false); }
                        catch (Exception ex)
                        {
                            _diagnostics.Log(DiagnosticLevel.Warn, "bridge",
                                $"Connection store update failed: {ex.Message}");
                        }
                    }
                    // Suppress the about-to-fire receive-loop reconnect on the rejected socket.
                    _userDisconnectRequested = true;
                    await CloseSocketOnlyAsync().ConfigureAwait(false);
                    State = BridgeState.Failed;
                    return;
                }

                if (response.Status == HandshakeStatus.SignInRequired)
                {
                    // Spec 048: the session ended while the link was down (or Team mode went on). ConnectAsync set the state;
                    // the sign-in page takes over and nothing retries.
                    return;
                }

                if (response.Status == HandshakeStatus.Ok)
                {
                    // ConnectAsync's success path already set State = Open. Reset the
                    // backoff so a future drop starts from 500 ms again.
                    _backoff.Reset();
                    return;
                }

                // Non-terminal failure (ProtocolMismatch, server transient) — stay Reconnecting.
                State = BridgeState.Reconnecting;
            }
        }
        finally
        {
            if (ReferenceEquals(_reconnecting, loop))
            {
                _reconnecting = null;
                ScheduleRetry(null);
            }
        }
    }

    /// <summary>The token stored for a paired connection; null when there is none or it cannot be read.</summary>
    private async Task<string?> StoredBearerAsync(EngineConnection connection)
    {
        if (_tokenVault == null || connection.BearerTokenWrappedRef == null) return null;
        try { return await _tokenVault.RetrieveAsync(connection.Id).ConfigureAwait(false); }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "bridge", $"Stored token for '{connection.Name}' could not be read: {ex.GetType().Name}");
            return null;
        }
    }

    private void FailAllPending(Exception error)
    {
        foreach (var kv in _pendingRequests)
        {
            kv.Value.TrySetException(error);
        }
        _pendingRequests.Clear();
    }

    /// <summary>Internal cleanup of just the socket + its receive loop, without touching the
    /// reconnect machinery. Used by ConnectAsync when rebinding to a fresh socket and by the
    /// reconnect-loop terminal path. The receive loop's finally sees <c>!ReferenceEquals(socket, _socket)</c>
    /// once we null <c>_socket</c> here and skips the State mutation.</summary>
    private async Task CloseSocketOnlyAsync()
    {
        var oldSocket = _socket;
        var oldLoop = _receiveLoop;
        _socket = null;
        _receiveLoop = null;
        if (oldSocket != null)
        {
            try { await oldSocket.DisposeAsync().ConfigureAwait(false); }
            catch { /* swallow */ }
        }
        if (oldLoop != null)
        {
            try { await oldLoop.ConfigureAwait(false); }
            catch { /* swallow -- the receive loop logs its own errors */ }
        }
    }

    public async Task DisconnectAsync()
    {
        _userDisconnectRequested = true;

        // Cancel any active reconnect loop first so the retry timer wakes up immediately.
        var reconnectCts = _reconnectCts;
        var reconnectLoop = _reconnectLoop;
        _reconnectCts = null;
        _reconnectLoop = null;
        if (reconnectCts != null)
        {
            try { reconnectCts.Cancel(); } catch { }
            reconnectCts.Dispose();
        }
        if (reconnectLoop != null)
        {
            try { await reconnectLoop.ConfigureAwait(false); } catch { }
        }

        await CloseSocketOnlyAsync().ConfigureAwait(false);

        _lastConnection = null;
        _lastBearerToken = null;
        _lastSessionToken = null;
        LastHandshake = null;
        State = BridgeState.Disconnected;
        EngineCapabilities = Array.Empty<string>();
        EngineVersion = null;
        EngineHostKind = null;
        EngineRunsAs = null;
        ScheduleRetry(null);
    }

    public async ValueTask DisposeAsync()
    {
        await DisconnectAsync().ConfigureAwait(false);
    }

    // ── Spec 025 US3: BackoffSchedule ────────────────────────────────────────────────
    //
    // Exponential backoff with ±100 ms jitter, capped at 30 s. The injected jitter
    // source lets ReconnectLoopTests assert the deterministic sequence
    // 500 ms, 1 s, 2 s, 4 s, 8 s, 16 s, 30 s, 30 s … with jitter set to zero.
    /// <summary>Backoff schedule per <c>contracts/backoff-schedule-contract.md</c>.</summary>
    internal sealed class BackoffSchedule
    {
        internal static readonly TimeSpan InitialDelay = TimeSpan.FromMilliseconds(500);
        internal const double Multiplier = 2.0;
        internal static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);
        internal static readonly TimeSpan JitterMin = TimeSpan.FromMilliseconds(-100);
        internal static readonly TimeSpan JitterMax = TimeSpan.FromMilliseconds(100);

        private readonly Func<TimeSpan, TimeSpan, TimeSpan> _jitter;
        private int _attemptNumber;

        public BackoffSchedule(Func<TimeSpan, TimeSpan, TimeSpan> jitter)
        {
            _jitter = jitter ?? throw new ArgumentNullException(nameof(jitter));
        }

        public int AttemptNumber => _attemptNumber;

        public void Reset() => _attemptNumber = 0;

        /// <summary>Compute the delay for the next retry. Increments AttemptNumber.</summary>
        public TimeSpan NextDelay()
        {
            _attemptNumber++;
            // delay_n = min(500ms × 2^(n-1), 30s) + Uniform(-100ms, +100ms)
            var baseMs = InitialDelay.TotalMilliseconds * Math.Pow(Multiplier, _attemptNumber - 1);
            var capped = TimeSpan.FromMilliseconds(Math.Min(baseMs, MaxDelay.TotalMilliseconds));
            var jitter = _jitter(JitterMin, JitterMax);
            var total = capped + jitter;
            if (total < TimeSpan.Zero) total = TimeSpan.Zero;
            return total;
        }
    }
}
