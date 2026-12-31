using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using MessagePack;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, LN-2: the bridge finds out that its line is dead (<see cref="LineWatch"/>), not each page. The socket is closed then:
/// everything that waits ends as "sent, no answer", and the reconnect takes over where the person sees it. While the engine gives any
/// sign of life, a long statement, an import or a backup goes on without a limit. Nothing is sent while nothing waits.
/// </summary>
internal sealed partial class EngineBridge
{
    internal LineWatch Line { get; init; } = new();

    private readonly object _watchLock = new();
    private IBridgeWebSocket? _watched;
    private int _probeId;

    /// <summary>A request was given up by its caller (a time limit of its own) and nothing has arrived since: the line is still in question.</summary>
    private volatile bool _givenUp;

    /// <summary>Something was asked on this socket, with a frame of so many bytes.</summary>
    private void WatchLine(IBridgeWebSocket socket, int bytes)
    {
        lock (_watchLock)
        {
            if (ReferenceEquals(_watched, socket))
            {
                Line.Sent(bytes);
                return;
            }
            _watched = socket;
            _givenUp = false;
            Line.Heard();
            Line.Sent(bytes);
        }
        _ = WatchAsync(socket);
    }

    /// <summary>Every frame is a sign of life. True for one that says nothing else.</summary>
    private bool HeardFrame(RpcMessage envelope)
    {
        _givenUp = false;
        var coming = 0;
        if (envelope is { RequestId: 0, MessageType: MessageTypes.AnswerComing })
        {
            try { coming = MessagePackSerializer.Deserialize<AnswerComingMessage>(envelope.Payload).Bytes; }
            catch (MessagePackSerializationException) { /* a sign of life all the same */ }
        }
        Line.Heard(coming);
        return coming > 0 || (envelope.RequestId != 0 && envelope.RequestId == _probeId);
    }

    private async Task WatchAsync(IBridgeWebSocket socket)
    {
        try
        {
            var clock = Stopwatch.StartNew();
            long unsent = 0;
            while (true)
            {
                var before = clock.Elapsed;
                await Task.Delay(Line.Every).ConfigureAwait(false);
                lock (_watchLock)
                {
                    if (!ReferenceEquals(_watched, socket)) return;
                    if (!ReferenceEquals(socket, _socket) || (_pendingRequests.IsEmpty && !Line.Asked && !_givenUp))
                    {
                        _watched = null;
                        return;
                    }
                }

                // A big request on a slow line: nothing can come back before all of it is there.
                var left = await socket.UnsentBytesAsync().ConfigureAwait(false);
                if (left < unsent) Line.Moving();
                unsent = left;

                switch (Line.Pass(clock.Elapsed - before))
                {
                    case LineVerdict.Ask:
                        await AskForASignAsync(socket).ConfigureAwait(false);
                        break;
                    case LineVerdict.Lost:
                        _diagnostics.Log(DiagnosticLevel.Warn, "bridge", "The engine gave no sign of life: the connection counts as lost.");
                        await socket.DisposeAsync().ConfigureAwait(false);   // the receive loop ends, and does the rest
                        return;
                }
            }
        }
        catch (Exception ex)
        {
            _diagnostics.Log(DiagnosticLevel.Warn, "bridge", $"The line is not watched any more: {ex.Message}");
        }
        finally
        {
            lock (_watchLock)
                if (ReferenceEquals(_watched, socket)) _watched = null;
        }
    }

    /// <summary>
    /// The cheapest request the engine answers at once, whatever else it is doing; a refusal is a sign of life too. In Team mode it is not
    /// <c>Ping</c>: that says that somebody is at the page, and would keep the sign-in session. While the handshake is on its way the engine
    /// takes no other request.
    /// </summary>
    private async Task AskForASignAsync(IBridgeWebSocket socket)
    {
        if (State is not (BridgeState.Open or BridgeState.SignInRequired)) return;
        var team = TeamMode == TeamStates.On;
        _probeId = Interlocked.Increment(ref _nextRequestId);
        var envelope = new RpcMessage
        {
            MessageType = team ? MessageTypes.AccountGetRequest : MessageTypes.Ping,
            RequestId = _probeId,
            Payload = team ? MessagePackSerializer.Serialize(new AccountGetRequest()) : MessagePackSerializer.Serialize(new EngineStatusInfo()),
        };
        try { await socket.SendAsync(MessagePackSerializer.Serialize(envelope), CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { _diagnostics.Log(DiagnosticLevel.Trace, "bridge", $"The question for a sign of life was not sent: {ex.Message}"); }
    }
}
