using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>Keeps the engine bridge connected without the user having to ask.</summary>
public interface IEngineAutoConnect
{
    /// <summary>Why the last attempt did not end in a live bridge. Null while things are fine.</summary>
    EngineConnectFailure? LastFailure { get; }

    /// <summary>Raised whenever <see cref="LastFailure"/> or <see cref="SignInRequired"/> changes, so the status bar can re-render.</summary>
    event Action? FailureChanged;

    /// <summary>
    /// Spec 048: the engine has Team mode on and this browser must sign in. Not a failure: nothing retries, and the sign-in
    /// page takes over on the socket the bridge keeps open.
    /// </summary>
    bool SignInRequired => false;

    /// <summary>
    /// Begin keeping the bridge up. Idempotent — safe to call from every page that loads.
    /// </summary>
    Task StartAsync();

    /// <summary>
    /// Try again right now, cancelling any scheduled backoff. This is what the "Retry" button in the
    /// status bar calls, and what a tab regaining focus triggers.
    /// </summary>
    Task RetryNowAsync();

    /// <summary>
    /// Connect to this page's engine when present (the engine that serves the page, or the one its installer declared next to
    /// it), otherwise the local engine at the default port. Reuses a saved pairing. Spec 047 (WEB-001): the result names the
    /// address tried and why it failed, so the status bar can offer Add engine… with that address.
    /// </summary>
    Task<LocalPairResult> PairLocalEngineAsync() =>
        Task.FromResult(new LocalPairResult(false, $"localhost:{EngineEndpoint.DefaultPort}", LocalPairFailure.NotReachable));
}

/// <summary>Spec 047 (WEB-001): why "Use this computer's engine" did not pair.</summary>
public enum LocalPairFailure
{
    /// <summary>Nothing answered at the address tried.</summary>
    NotReachable,

    /// <summary>The engine requires its pairing PIN; the page's pairing form is pre-filled.</summary>
    PinRequired,

    /// <summary>The engine refused the handshake for another reason (protocol, a server busy).</summary>
    Rejected,
}

/// <summary>Spec 047 (WEB-001): the outcome of <see cref="IEngineAutoConnect.PairLocalEngineAsync"/>.</summary>
/// <param name="Ok">The bridge is open on that engine.</param>
/// <param name="TriedAddress"><c>host:port</c> of the engine tried.</param>
/// <param name="Failure">Why not, when <paramref name="Ok"/> is false.</param>
public sealed record LocalPairResult(bool Ok, string TriedAddress, LocalPairFailure? Failure);

/// <summary>
/// Why the bridge is not up, in terms a person can act on.
/// </summary>
/// <param name="Kind">What went wrong.</param>
/// <param name="Message">One sentence, written for the status bar.</param>
/// <param name="NextAttemptAt">When the next automatic attempt is due, if one is scheduled.</param>
public sealed record EngineConnectFailure(
    EngineConnectFailureKind Kind,
    string Message,
    DateTimeOffset? NextAttemptAt);

/// <summary>The distinct situations worth telling the user apart.</summary>
public enum EngineConnectFailureKind
{
    /// <summary>No engine has ever been paired in this browser.</summary>
    NotPaired,

    /// <summary>Paired, but nothing is listening — the service is probably stopped.</summary>
    Unreachable,

    /// <summary>Reached the engine, but it wants a pairing PIN (the stored token was rejected).</summary>
    PairingRequired,

    /// <summary>Reached the engine and something else went wrong.</summary>
    Rejected,
}

/// <summary>
/// The single owner of "is the bridge up, and if not, keep trying".
///
/// <para>
/// Before this existed, startup fired one connect attempt and forgot about it. That is fine on the
/// happy path and useless otherwise: open the browser a moment before the engine service finishes
/// starting — after a reboot, say — and the page sits Offline indefinitely, no matter how healthy
/// the engine becomes a second later. The only way out was for the user to know to go to Settings
/// and click Connect, which is precisely the manual step this is meant to remove.
/// </para>
///
/// <para>
/// So attempts repeat on a bounded backoff, and two cheap signals short-circuit the wait: the tab
/// becoming visible again, and the browser reporting it is back online. Between them they cover
/// almost every real recovery — a user who fixes the engine then switches back to the tab gets a
/// live bridge by the time they have looked at it.
/// </para>
///
/// <para>
/// Backoff is capped rather than infinite-doubling, because the failure this is most often riding
/// out is "the service takes twenty seconds to start", not "the server is gone for an hour". A cap
/// of one minute keeps a forgotten tab cheap while still recovering promptly.
/// </para>
/// </summary>
internal sealed class EngineAutoConnect : IEngineAutoConnect, IAsyncDisposable
{
    private static readonly TimeSpan[] Backoff =
    [
        TimeSpan.FromSeconds(2),
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(20),
        TimeSpan.FromSeconds(40),
        TimeSpan.FromSeconds(60),
    ];

    private readonly IEngineBridge _bridge;
    private readonly IConnectionStore _connections;
    private readonly IPairingTokenVault _vault;
    private readonly IDiagnosticsRingBuffer _diagnostics;
    private readonly IPageEngine? _pageEngine;
    private readonly IBrowserUserData? _userData;

    // Released by RetryNowAsync to cut a backoff wait short. A semaphore rather than a
    // CancellationToken because a wake must INTERRUPT the delay, not tear the loop down: an earlier
    // version cancelled and restarted the loop, and the restart raced the old loop's cleanup — the
    // new call found the gate still held, returned immediately, and the retry loop silently stopped
    // existing. A page that fired a wake on focus (which every page does) then never retried again.
    private readonly SemaphoreSlim _wake = new(0);

    // Guards loop ownership only; never held across a wait.
    private readonly object _lifecycle = new();
    private bool _loopRunning;
    private bool _disposed;
    private CancellationTokenSource? _shutdown;

    public EngineAutoConnect(
        IEngineBridge bridge,
        IConnectionStore connections,
        IPairingTokenVault vault,
        IDiagnosticsRingBuffer diagnostics,
        IPageEngine? pageEngine = null,
        IBrowserUserData? userData = null)
    {
        _bridge = bridge ?? throw new ArgumentNullException(nameof(bridge));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _vault = vault ?? throw new ArgumentNullException(nameof(vault));
        _diagnostics = diagnostics ?? throw new ArgumentNullException(nameof(diagnostics));
        _pageEngine = pageEngine;
        _userData = userData;
        _bridge.StateChanged += OnBridgeStateChanged;
    }

    /// <summary>Spec 048: the bridge waits for a sign-in (its own state, never a failure).</summary>
    public bool SignInRequired => _bridge.State == BridgeState.SignInRequired;

    private const string PinNeededText = "This engine needs its pairing PIN. Pair it in Settings › Connections.";

    private bool _wasSignInRequired;

    /// <summary>
    /// A working connection ends whatever failed before it. Pairing from Settings › Connections opens the bridge without this
    /// loop (which stopped at "No engine paired yet."), and the stale failure came back the moment that engine stopped: the
    /// status bar said "No engine paired yet." about an engine that was paired and only restarting (UX pass, 2026-11-23).
    /// </summary>
    private void OnBridgeStateChanged(BridgeState state)
    {
        if (state is BridgeState.Open or BridgeState.SignInRequired) SetFailure(null);
        // UI test 2026-12-29, SI-23: the bridge ends its own reconnect at an engine that wants its PIN, and nobody else reports it.
        else if (state == BridgeState.Failed && _bridge.IsReconnecting && _bridge.LastHandshake?.Status == HandshakeStatus.PinRequired)
            SetFailure(new(EngineConnectFailureKind.PairingRequired, PinNeededText, null));

        // Spec 048: entering or leaving "sign in required" re-renders the status bar like a failure change does.
        var signIn = state == BridgeState.SignInRequired;
        if (signIn != _wasSignInRequired)
        {
            _wasSignInRequired = signIn;
            FailureChanged?.Invoke();
        }
    }

    public EngineConnectFailure? LastFailure { get; private set; }

    public event Action? FailureChanged;

    public Task StartAsync()
    {
        EnsureLoop();
        return Task.CompletedTask;
    }

    public Task RetryNowAsync()
    {
        // UI test 2026-12-29, CN-9: after a link drop the bridge dials by itself, and a second dialler beside it made the page
        // change its message with every attempt. It only wakes the bridge now.
        if (_bridge.IsReconnecting)
        {
            _bridge.RetryNow();
            return Task.CompletedTask;
        }

        // If a loop is already running, just cut its wait short. If it has finished — because the
        // bridge went live, or because the pairing needs a human — start a fresh one.
        lock (_lifecycle)
        {
            if (_disposed) return Task.CompletedTask;
            if (_loopRunning)
            {
                // Release at most one permit; extra wakes while already awake are meaningless.
                // A permit can still be left behind if the loop exits between this check and the
                // next wait -- harmless, because the next loop's first backoff simply returns
                // immediately, which is the same thing a wake would have done anyway.
                if (_wake.CurrentCount == 0) _wake.Release();
                return Task.CompletedTask;
            }
        }
        EnsureLoop();
        return Task.CompletedTask;
    }

    private void EnsureLoop()
    {
        CancellationToken ct;
        lock (_lifecycle)
        {
            if (_disposed) return;
            if (_loopRunning) return;
            _loopRunning = true;
            _shutdown ??= new CancellationTokenSource();

            // Read the token HERE, under the lock, and hand it to the loop.
            //
            // Reading it inside RunLoopAsync was a latent trap: that read sat before the try, so if
            // DisposeAsync had raced in between and disposed the source, .Token threw
            // ObjectDisposedException, the finally that clears _loopRunning never ran, and the flag
            // stayed true forever -- after which EnsureLoop and RetryNowAsync both early-return and
            // auto-connect is silently dead for the rest of the page's life. The exception went
            // unobserved too, so nothing said why. That is exactly the failure this class exists to
            // prevent, so it is worth the extra parameter.
            ct = _shutdown.Token;
        }
        _ = RunLoopAsync(ct);
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        try
        {
            var attempt = 0;
            while (!ct.IsCancellationRequested)
            {
                // Spec 048: a bridge waiting for a sign-in keeps its socket; reconnecting would only throw it away.
                // CN-9: nor is one that dials a lost engine again by itself dialled beside.
                if (_bridge.State is BridgeState.Open or BridgeState.SignInRequired || _bridge.IsReconnecting)
                {
                    SetFailure(null);
                    return;
                }

                // CN-9: somebody else is dialling (an engine the person adds in Settings). A second dialler would close that
                // socket, for instance when the window gets the focus back. Every attempt ends by itself, so look again later.
                if (_bridge.State == BridgeState.Connecting)
                {
                    try { await _wake.WaitAsync(Backoff[0], ct).ConfigureAwait(false); }
                    catch (OperationCanceledException) { return; }
                    continue;
                }

                var outcome = await TryOnceAsync(ct).ConfigureAwait(false);
                if (outcome is null)
                {
                    SetFailure(null);
                    return;
                }

                // A missing pairing is not something waiting will fix, and hammering it would just
                // trip the engine's PIN rate-limiter. Report and stop; RetryNowAsync restarts the
                // loop once the user has done their part.
                if (outcome.Kind is EngineConnectFailureKind.NotPaired or EngineConnectFailureKind.PairingRequired)
                {
                    SetFailure(outcome);
                    return;
                }

                var wait = Backoff[Math.Min(attempt, Backoff.Length - 1)];
                attempt++;
                SetFailure(outcome with { NextAttemptAt = DateTimeOffset.UtcNow.Add(wait) });

                // Wait for the backoff OR a wake, whichever comes first. A wake also resets the
                // schedule: someone who just started the engine should get a prompt attempt, not
                // the forty-second step the loop had climbed to.
                bool woken;
                try { woken = await _wake.WaitAsync(wait, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                if (woken) attempt = 0;
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        finally
        {
            lock (_lifecycle) { _loopRunning = false; }
        }
    }

    /// <summary>One attempt. Returns null on success, or why it failed.</summary>
    private async Task<EngineConnectFailure?> TryOnceAsync(CancellationToken ct)
    {
        // Installed-product run F4: the address dialled, so a failure to reach it can name it.
        string? tried = null;
        try
        {
            var activeId = await _connections.GetActiveIdAsync().ConfigureAwait(false);
            var conn = string.IsNullOrEmpty(activeId) ? null : await _connections.GetAsync(activeId).ConfigureAwait(false);
            var isNew = false;
            PageEngineInfo? pageInfo = null;
            if (conn is null)
            {
                if (!string.IsNullOrEmpty(activeId)) await _connections.SetActiveIdAsync(null).ConfigureAwait(false);
                var page = _pageEngine == null ? new PageEngineResult(PageEngineKind.Static) : await _pageEngine.GetAsync(ct).ConfigureAwait(false);
                if (page.Kind == PageEngineKind.Unknown)
                    return new(EngineConnectFailureKind.Unreachable, "Checking this page's engine…", null);
                if (page.Kind != PageEngineKind.Engine || page.Engine == null)
                    return new(EngineConnectFailureKind.NotPaired, "No engine paired yet.", null);
                pageInfo = page.Engine;
                (conn, isNew) = await RecordForAsync(NewPageConnection(pageInfo)).ConfigureAwait(false);
                conn.ResolvedScheme = pageInfo.Scheme;
                conn.StrictScheme = pageInfo.Scheme == "wss";
                if (!isNew)
                {
                    // Keep the scheme on disk before making this record active for the next retry.
                    await KeepRecordAsync(conn, isNew: false).ConfigureAwait(false);
                    await _connections.SetActiveIdAsync(conn.Id).ConfigureAwait(false);
                }
            }

            string? bearer = null;
            if (!conn.IsLocalhost)
            {
                // A missing or unreadable token is not fatal here: the engine will answer
                // PinRequired and we report that, which is far more useful than a raw exception.
                try { bearer = await _vault.RetrieveAsync(conn.Id).ConfigureAwait(false); }
                catch (Exception) { bearer = null; }
            }

            // Spec 048: the Team session this browser remembers for the engine, if any.
            string? sessionToken = null;
            if (_userData != null && !isNew)
            {
                try { sessionToken = await _userData.GetSessionTokenAsync(conn.Id).ConfigureAwait(false); }
                catch (Exception) { sessionToken = null; }
            }

            tried = $"{conn.Host}:{conn.Port}";
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(EngineBridge.AttemptTimeout);
            var response = await _bridge.ConnectAsync(conn, bearer, pairingPin: null, sessionToken, attempt.Token).ConfigureAwait(false);
            await RememberTeamModeAsync(conn, response).ConfigureAwait(false);

            if (response.Status == HandshakeStatus.SignInRequired)
            {
                // Spec 048: the engine is reachable and wants a sign-in. Keep the record (the sign-in is saved against it) and
                // stop: the sign-in page takes over on the open socket. Not a failure.
                await ApplyHandshakeAsync(conn, response).ConfigureAwait(false);
                await KeepRecordAsync(conn, isNew).ConfigureAwait(false);
                if (pageInfo != null) await _connections.SetActiveIdAsync(conn.Id).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(sessionToken) && _userData != null)
                {
                    // The remembered session was refused (expired or ended): forget it, keep the user name for the form and why.
                    try { await _userData.ForgetEndedSessionAsync(conn.Id, response.ErrorMessage).ConfigureAwait(false); } catch (Exception) { }
                }
                _diagnostics.Log(DiagnosticLevel.Info, "bridge", "The engine has Team mode on: waiting for a sign-in.");
                return null;
            }

            if (response.Status == HandshakeStatus.Ok)
            {
                // Persist whichever scheme answered so the next startup is a single attempt.
                await ApplyHandshakeAsync(conn, response).ConfigureAwait(false);
                await KeepRecordAsync(conn, isNew).ConfigureAwait(false);
                if (pageInfo != null)
                {
                    await _connections.SetActiveIdAsync(conn.Id).ConfigureAwait(false);
                    if (_pageEngine != null) _pageEngine.PairingPrefill = null;
                }
                _diagnostics.Log(DiagnosticLevel.Info, "bridge",
                    $"Engine connected automatically ({_bridge.ConnectedUrl}).");
                return null;
            }

            if (pageInfo != null && response.Status is HandshakeStatus.PinRequired or HandshakeStatus.PinInvalid)
            {
                if (_pageEngine != null) _pageEngine.PairingPrefill = pageInfo;
                return new(EngineConnectFailureKind.PairingRequired, PinNeededText, null);
            }
            return response.Status switch
            {
                HandshakeStatus.PinRequired or HandshakeStatus.PinInvalid => new EngineConnectFailure(
                    EngineConnectFailureKind.PairingRequired,
                    "The engine needs pairing again — open Settings to enter a new PIN.",
                    null),
                _ => new EngineConnectFailure(
                    EngineConnectFailureKind.Rejected,
                    response.ErrorMessage ?? "The engine declined the connection.",
                    null),
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Trace, "bridge", $"Auto-connect attempt failed: {ex.Message}");
            return new EngineConnectFailure(
                EngineConnectFailureKind.Unreachable,
                tried == null
                    ? "The engine is not responding — it may be starting up or stopped."
                    : $"The engine is not responding at {tried} — it may be starting up or stopped.",
                null);
        }
    }

    public async Task<LocalPairResult> PairLocalEngineAsync()
    {
        var connection = new EngineConnection
        {
            Name = "This computer",
            Host = "localhost",
            Port = EngineEndpoint.DefaultPort,
            IsLocalhost = true,
        };
        var tried = $"{connection.Host}:{connection.Port}";
        try
        {
            PageEngineInfo? pageInfo = null;
            if (_pageEngine != null && await _pageEngine.GetAsync().ConfigureAwait(false) is { Kind: PageEngineKind.Engine, Engine: { } info })
            {
                pageInfo = info;
                connection = NewPageConnection(info);
            }
            tried = $"{connection.Host}:{connection.Port}";
            (connection, var isNew) = await RecordForAsync(connection).ConfigureAwait(false);
            if (pageInfo != null)
            {
                connection.ResolvedScheme = pageInfo.Scheme;
                connection.StrictScheme = pageInfo.Scheme == "wss";
            }
            string? bearer = null;
            if (!connection.IsLocalhost)
            {
                try { bearer = await _vault.RetrieveAsync(connection.Id).ConfigureAwait(false); }
                catch (Exception) { /* The engine can request a PIN when the saved token is unavailable. */ }
            }
            using var attempt = new CancellationTokenSource(EngineBridge.AttemptTimeout);
            var response = await _bridge.ConnectAsync(connection, bearer, pairingPin: null, attempt.Token).ConfigureAwait(false);
            if (response.Status != HandshakeStatus.Ok)
            {
                var pin = response.Status is HandshakeStatus.PinRequired or HandshakeStatus.PinInvalid;
                if (pageInfo != null && pin)
                    _pageEngine!.PairingPrefill = pageInfo;
                _diagnostics.Log(DiagnosticLevel.Info, "connections", $"The local engine at {tried} answered {response.Status}.");
                return new LocalPairResult(false, tried, pin ? LocalPairFailure.PinRequired : LocalPairFailure.Rejected);
            }
            await ApplyHandshakeAsync(connection, response).ConfigureAwait(false);
            await KeepRecordAsync(connection, isNew).ConfigureAwait(false);
            await _connections.SetActiveIdAsync(connection.Id).ConfigureAwait(false);
            if (_pageEngine != null) _pageEngine.PairingPrefill = null;
            _diagnostics.Log(DiagnosticLevel.Info, "connections", "Paired with the engine on this computer.");
            SetFailure(null);
            return new LocalPairResult(true, tried, null);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Info, "connections", $"No local engine answered at {tried}: {ex.Message}");
            return new LocalPairResult(false, tried, LocalPairFailure.NotReachable);
        }
    }

    /// <summary>
    /// The saved record of this address, else <paramref name="fresh"/> with the id the address had here before (UI test
    /// 2026-12-29, SI-3): an account's query tabs in this browser are kept under that id.
    /// </summary>
    private async Task<(EngineConnection Connection, bool IsNew)> RecordForAsync(EngineConnection fresh)
    {
        var saved = (await _connections.ListAsync().ConfigureAwait(false)).FirstOrDefault(c =>
            c.Host.Equals(fresh.Host, StringComparison.OrdinalIgnoreCase) && c.Port == fresh.Port);
        if (saved != null) return (saved, false);
        fresh.Id = await _connections.IdForAddressAsync(fresh.Host, fresh.Port).ConfigureAwait(false);
        return (fresh, true);
    }

    /// <summary>
    /// The page is connected: a record this browser cannot store (its storage is full) does not make that "no engine answered"
    /// (UI test 2026-12-29, CA-4). The next visit finds the engine again.
    /// </summary>
    private async Task KeepRecordAsync(EngineConnection connection, bool isNew)
    {
        try { await (isNew ? _connections.AddAsync(connection) : _connections.UpdateAsync(connection)).ConfigureAwait(false); }
        catch (Exception ex) { _diagnostics.Log(DiagnosticLevel.Warn, "connections", $"The engine's record was not stored: {ex.Message}"); }
    }

    private static EngineConnection NewPageConnection(PageEngineInfo info) => new()
    {
        Host = info.Host, Port = info.Port, ResolvedScheme = info.Scheme, StrictScheme = info.Scheme == "wss",
        IsLocalhost = EngineEndpoint.IsLoopbackHost(info.Host),
        Name = EngineEndpoint.IsLoopbackHost(info.Host) ? "This computer" : info.Host,
    };

    private async Task ApplyHandshakeAsync(EngineConnection connection, HandshakeResponse response)
    {
        if (!string.IsNullOrEmpty(response.NewBearerToken))
        {
            connection.IsLocalhost = false;
            connection.BearerTokenWrappedRef = await _vault.StoreAsync(connection.Id, response.NewBearerToken,
                DateTimeOffset.UtcNow.AddDays(60)).ConfigureAwait(false);
        }
        connection.LastConnectedAt = DateTimeOffset.UtcNow;
        connection.LastKnownEngineVersion = response.EngineVersion;
        connection.LastKnownCapabilities = response.EngineCapabilities;
    }

    /// <summary>Spec 048: remembers whether the engine runs Team mode, from each handshake that says.</summary>
    private async Task RememberTeamModeAsync(EngineConnection conn, HandshakeResponse response)
    {
        if (_userData == null || response.TeamMode == null) return;
        try
        {
            await _userData.RememberTeamModeAsync(conn.Id, response.TeamMode == TeamStates.On).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "bridge", $"Could not remember the engine's Team mode: {ex.Message}");
        }
    }

    private void SetFailure(EngineConnectFailure? failure)
    {
        var changed = LastFailure?.Kind != failure?.Kind
                      || LastFailure?.NextAttemptAt != failure?.NextAttemptAt;
        LastFailure = failure;
        if (changed) FailureChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        _bridge.StateChanged -= OnBridgeStateChanged;
        CancellationTokenSource? shutdown;
        lock (_lifecycle) { _disposed = true; shutdown = _shutdown; _shutdown = null; }

        if (shutdown is not null)
        {
            try { await shutdown.CancelAsync().ConfigureAwait(false); } catch (ObjectDisposedException) { }
            shutdown.Dispose();
        }
        _wake.Dispose();
    }
}
