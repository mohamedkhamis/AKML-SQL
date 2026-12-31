using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using MessagePack;
using Xunit;

namespace AkmlSql.Web.Tests.Bridge;

/// <summary>UI test 2026-12-29, ER-7 (R44): an engine is asked about the sign-in kept for it before a page starts on it.</summary>
public sealed class KeptSignInTests
{
    /// <summary>A socket to a Team engine that takes the session tokens <paramref name="accepts"/> says yes to.</summary>
    internal static FakeBridgeWebSocket Engine(Func<string?, bool> accepts, bool teamOn = true) => new(frame =>
    {
        var envelope = MessagePackSerializer.Deserialize<RpcMessage>(frame);
        var request = MessagePackSerializer.Deserialize<HandshakeRequest>(envelope.Payload);
        var ok = accepts(request.SessionToken);
        return MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = MessageTypes.HandshakeResponse,
            RequestId = envelope.RequestId,
            Payload = MessagePackSerializer.Serialize(new HandshakeResponse
            {
                Status = ok ? HandshakeStatus.Ok : HandshakeStatus.SignInRequired,
                EngineVersion = "1.0.0",
                ServerTlsThumbprint = "AABB",
                Account = ok && teamOn ? new AccountDto { UserId = "u1", Username = "dev" } : null,
            }),
        });
    });

    private readonly InMemoryWebCryptoWrapper _crypto = new();
    private readonly EngineConnection _engine = new() { Name = "Team engine", Host = "localhost", Port = 47424 };
    private readonly BrowserUserData _userData;
    private readonly List<FakeBridgeWebSocket> _sockets = new();
    private readonly List<string?> _asked = new();

    public KeptSignInTests() =>
        _userData = new BrowserUserData(new InMemoryIndexedDbAdapter(), new ConnectionStore(new InMemoryIndexedDbAdapter()), _crypto);

    private KeptSignIn Subject(Func<string?, bool> accepts, bool teamOn = true, IWebCryptoWrapper? crypto = null) =>
        new(_userData, crypto ?? _crypto, () =>
        {
            var socket = Engine(token => { _asked.Add(token); return accepts(token); }, teamOn);
            _sockets.Add(socket);
            return socket;
        }, new FakeDiagnosticsRingBuffer());

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(false, true, false)]    // the session ended
    [InlineData(true, false, false)]    // Team mode was turned off there: the plain connect does it, without a sign-in
    public async Task The_engine_is_asked_on_a_connection_that_is_closed_again(bool accepts, bool teamOn, bool expected)
    {
        await _userData.SaveSignInAsync(_engine.Id, "u1", "dev", "token");

        Assert.Equal(expected, await Subject(_ => accepts, teamOn).IsAcceptedAsync(_engine, null, CancellationToken.None));

        Assert.Equal(new[] { "token" }, _asked);
        Assert.Equal(BridgeWebSocketState.Closed, Assert.Single(_sockets).State);
        Assert.Null(_engine.TlsFingerprint);     // the certificate is pinned by the connect the person sees
        Assert.Null(_engine.ResolvedScheme);
        Assert.NotNull((await _userData.GetRecordAsync(_engine.Id))!.WrappedToken);   // asking forgets nothing
    }

    [Fact]
    public async Task Without_a_sign_in_that_can_be_read_no_engine_is_asked()
    {
        Assert.False(await Subject(_ => true).IsAcceptedAsync(_engine, null, CancellationToken.None));

        await _userData.SaveSignInAsync(_engine.Id, "u1", "dev", "token");
        Assert.False(await Subject(_ => true, crypto: new BrokenCrypto()).IsAcceptedAsync(_engine, null, CancellationToken.None));

        await _userData.ClearSignInAsync(_engine.Id);
        Assert.False(await Subject(_ => true).IsAcceptedAsync(_engine, null, CancellationToken.None));
        Assert.Empty(_sockets);
    }

    [Fact]
    public async Task An_attempt_that_is_stopped_closes_its_connection()
    {
        await _userData.SaveSignInAsync(_engine.Id, "u1", "dev", "token");
        var silent = new FakeBridgeWebSocket(_ => null);
        var subject = new KeptSignIn(_userData, _crypto, () => silent, new FakeDiagnosticsRingBuffer());
        using var stop = new CancellationTokenSource(50);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => subject.IsAcceptedAsync(_engine, null, stop.Token));

        Assert.Equal(BridgeWebSocketState.Closed, silent.State);
    }

    private sealed class BrokenCrypto : IWebCryptoWrapper
    {
        public Task<WrappedSecret> WrapAsync(string plaintext, string aadString) => throw new NotSupportedException();
        public Task<string> UnwrapAsync(WrappedSecret wrapped) => throw new InvalidOperationException("The key is gone.");
        public Task<string> Sha256HexAsync(string text) => throw new NotSupportedException();
    }
}
