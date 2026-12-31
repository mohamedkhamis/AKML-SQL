using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Services;

/// <summary>
/// Spec 021 (web edition) -- M3 task T068. Production <see cref="IBridgeWebSocket"/>
/// backed by the browser's WebSocket via <c>wwwroot/js/akml-bridge.js</c>. Each
/// instance manages one underlying socket; <see cref="EngineBridge"/> creates a fresh
/// one per <see cref="EngineBridge.ConnectAsync"/> call.
/// </summary>
internal sealed class JsBridgeWebSocket : IBridgeWebSocket
{
    private readonly IJSRuntime _js;
    private readonly Lazy<Task<IJSObjectReference>> _moduleLoader;
    private string? _socketId;

    public JsBridgeWebSocket(IJSRuntime js)
    {
        _js = js ?? throw new ArgumentNullException(nameof(js));
        _moduleLoader = new Lazy<Task<IJSObjectReference>>(() =>
            _js.InvokeAsync<IJSObjectReference>("import", "./js/akml-bridge.js").AsTask());
    }

    /// <summary>
    /// Tracked optimistically on connect/dispose. We don't poll the JS side per-call
    /// because the receive loop already surfaces a null frame on close, which
    /// EngineBridge uses to drive its state machine.
    /// </summary>
    public BridgeWebSocketState State { get; private set; } = BridgeWebSocketState.Closed;

    public async Task ConnectAsync(string url, CancellationToken ct)
    {
        State = BridgeWebSocketState.Connecting;
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        var opening = mod.InvokeAsync<string>("connect", url).AsTask();
        try { _socketId = await opening.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            _ = CloseLateAsync(mod, opening);
            throw;
        }
        State = BridgeWebSocketState.Open;
    }

    /// <summary>The browser goes on opening a socket nobody waits for any more; it is closed when it opens.</summary>
    private static async Task CloseLateAsync(IJSObjectReference mod, Task<string> opening)
    {
        try { await mod.InvokeVoidAsync("close", await opening.ConfigureAwait(false)).ConfigureAwait(false); }
        catch (Exception) { /* it never opened, or the page is going away */ }
    }

    public async Task SendAsync(byte[] frame, CancellationToken ct)
    {
        if (_socketId == null) throw new InvalidOperationException("Socket is not connected.");
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        await mod.InvokeVoidAsync("send", ct, _socketId, frame).ConfigureAwait(false);
    }

    public async Task<byte[]?> ReceiveAsync(CancellationToken ct)
    {
        if (_socketId == null) return null;
        var mod = await _moduleLoader.Value.ConfigureAwait(false);
        return await mod.InvokeAsync<byte[]?>("receive", ct, _socketId).ConfigureAwait(false);
    }

    /// <summary>UI test 2026-12-29, LN-2: akml-bridge.js <c>unsentBytes</c>.</summary>
    public async Task<long> UnsentBytesAsync()
    {
        if (_socketId == null) return 0;
        try
        {
            var mod = await _moduleLoader.Value.ConfigureAwait(false);
            return await mod.InvokeAsync<long>("unsentBytes", _socketId).ConfigureAwait(false);
        }
        catch (JSException) { return 0; }
        catch (JSDisconnectedException) { return 0; }
    }

    /// <summary>Spec 047 (ENG-001): akml-bridge.js <c>pageBrowserLabel</c> — browser family, OS and this page's origin.</summary>
    public async Task<string?> GetBrowserLabelAsync()
    {
        try
        {
            var mod = await _moduleLoader.Value.ConfigureAwait(false);
            return await mod.InvokeAsync<string?>("pageBrowserLabel").ConfigureAwait(false);
        }
        catch (JSException) { return null; }
        catch (JSDisconnectedException) { return null; }
    }

    public async ValueTask DisposeAsync()
    {
        State = BridgeWebSocketState.Closing;
        if (_socketId == null) { State = BridgeWebSocketState.Closed; return; }
        try
        {
            var mod = await _moduleLoader.Value.ConfigureAwait(false);
            await mod.InvokeVoidAsync("close", _socketId).ConfigureAwait(false);
        }
        catch (JSDisconnectedException) { /* tab closing */ }
        catch { /* swallow on disposal */ }
        _socketId = null;
        State = BridgeWebSocketState.Closed;
    }
}

/// <summary>
/// Test-only loopback WebSocket. Hands frames back to a server-side callback the
/// test provides; the server's responses are queued for the bridge to read. Lets
/// HandshakeClientTests round-trip the handshake without spinning up a real engine.
/// </summary>
public sealed class FakeBridgeWebSocket : IBridgeWebSocket
{
    private readonly Func<byte[], byte[]?> _serverHandler;
    private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> _inbox = new();
    private readonly SemaphoreSlim _signal = new(0);
    public BridgeWebSocketState State { get; private set; } = BridgeWebSocketState.Closed;

    public string? BrowserLabel { get; init; }

    /// <summary>LN-2 (tests): what <see cref="UnsentBytesAsync"/> answers.</summary>
    public Func<long>? Unsent { get; set; }

    public Task<long> UnsentBytesAsync() => Task.FromResult(Unsent?.Invoke() ?? 0L);

    public Task<string?> GetBrowserLabelAsync() => Task.FromResult(BrowserLabel);

    public FakeBridgeWebSocket(Func<byte[], byte[]?> serverHandler)
    {
        _serverHandler = serverHandler ?? throw new ArgumentNullException(nameof(serverHandler));
    }

    public Task ConnectAsync(string url, CancellationToken ct)
    {
        State = BridgeWebSocketState.Open;
        return Task.CompletedTask;
    }

    /// <summary>UI test 2026-12-29 (tests): the browser refuses to send, because the socket is closing.</summary>
    public bool FailSends { get; set; }

    public Task SendAsync(byte[] frame, CancellationToken ct)
    {
        if (FailSends) throw new JSException("WebSocket is not open.");
        if (State != BridgeWebSocketState.Open) throw new InvalidOperationException("Not open.");
        // Invoke the test's server handler synchronously and queue the response.
        var response = _serverHandler(frame);
        if (response != null)
        {
            _inbox.Enqueue(response);
            _signal.Release();
        }
        return Task.CompletedTask;
    }

    public async Task<byte[]?> ReceiveAsync(CancellationToken ct)
    {
        try
        {
            await _signal.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { return null; }
        return _inbox.TryDequeue(out var frame) ? frame : null;
    }

    public ValueTask DisposeAsync()
    {
        State = BridgeWebSocketState.Closed;
        _signal.Release();    // unblock any pending Receive
        return default;
    }

    /// <summary>Spec 048 (tests): the engine sends a frame on its own (a notice with request id 0).</summary>
    public void Push(byte[] frame)
    {
        _inbox.Enqueue(frame);
        _signal.Release();
    }
}
