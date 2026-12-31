using System;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Services;

/// <summary>UI test 2026-12-29, ER-7 (R44): whether an engine still takes the sign-in this browser keeps for it.</summary>
public interface IKeptSignIn
{
    /// <summary>
    /// False when no sign-in is kept, when it cannot be read, and when the engine does not take it any more. Throws as
    /// <see cref="IEngineBridge.ConnectAsync(EngineConnection, string?, string?, CancellationToken)"/> does when no engine answers.
    /// </summary>
    Task<bool> IsAcceptedAsync(EngineConnection engine, string? bearerToken, CancellationToken ct);
}

/// <summary>
/// Asks on a connection of its own, which is closed again: the page keeps the engine it uses, and the token never goes over the
/// page's own bridge, whose reconnects would send it again from the browser data of another account.
/// </summary>
internal sealed class KeptSignIn : IKeptSignIn
{
    private readonly IBrowserUserData _userData;
    private readonly IWebCryptoWrapper _crypto;
    private readonly Func<IBridgeWebSocket> _sockets;
    private readonly IDiagnosticsRingBuffer _diagnostics;

    public KeptSignIn(IBrowserUserData userData, IWebCryptoWrapper crypto, Func<IBridgeWebSocket> sockets, IDiagnosticsRingBuffer diagnostics)
    {
        _userData = userData;
        _crypto = crypto;
        _sockets = sockets;
        _diagnostics = diagnostics;
    }

    public async Task<bool> IsAcceptedAsync(EngineConnection engine, string? bearerToken, CancellationToken ct)
    {
        if (await _userData.GetRecordAsync(engine.Id).ConfigureAwait(false) is not { TeamMode: true, UserId.Length: > 0, WrappedToken: { } wrapped })
            return false;
        string token;
        try { token = await _crypto.UnwrapAsync(wrapped).ConfigureAwait(false); }
        catch (Exception) { return false; }   // the browser's key changed: the person signs in again
        ct.ThrowIfCancellationRequested();

        // A copy: a connect pins the certificate and the scheme on the record it is given, which belongs to the real one.
        var target = new EngineConnection
        {
            Id = engine.Id,
            Name = engine.Name,
            Host = engine.Host,
            Port = engine.Port,
            IsLocalhost = engine.IsLocalhost,
            TlsFingerprint = engine.TlsFingerprint,
            ResolvedScheme = engine.ResolvedScheme,
            StrictScheme = engine.StrictScheme,
        };
        await using var bridge = new EngineBridge(_sockets, _diagnostics);
        var answer = await bridge.ConnectAsync(target, bearerToken, pairingPin: null, sessionToken: token, ct).ConfigureAwait(false);
        return answer is { Status: HandshakeStatus.Ok, Account: not null };
    }
}
