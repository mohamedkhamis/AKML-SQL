using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Bunit.TestDoubles;
using MessagePack;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// Spec 048 (T064): the account service over a real bridge. It follows the handshake, signs in (storing the token and
/// reloading), leaves Team mode when the engine says it is off, and reads the account again when its permissions change.
/// </summary>
public sealed class TeamAccountTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeConnectionStore _store = new();
    private readonly InMemoryIndexedDbAdapter _db = new();
    private BrowserUserData _userData = null!;
    private IWebCryptoWrapper _crypto = new InMemoryWebCryptoWrapper();
    private Func<HandshakeRequest, HandshakeResponse> _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok };
    private Func<RpcMessage, RpcMessage?> _other = _ => null;
    private FakeBridgeWebSocket? _socket;

    public void Dispose() => _ctx.Dispose();

    private async Task<string?> RememberedTokenAfterReloadAsync()
    {
        var page = new BrowserUserData(_db, _store, _crypto);
        await page.InitializeAsync();
        return await page.GetSessionTokenAsync();
    }

    private async Task<(EngineBridge Bridge, TeamAccount Team, NavigationManager Nav)> StartAsync()
    {
        await _store.AddAsync(new EngineConnection { Id = "engine-1", Name = "Server", Host = "127.0.0.1", Port = 5081, IsLocalhost = true });
        await _store.SetActiveIdAsync("engine-1");
        _userData = new BrowserUserData(_db, _store, _crypto);
        await _userData.InitializeAsync();
        var bridge = new EngineBridge(() => _socket = new FakeBridgeWebSocket(Serve), new FakeDiagnosticsRingBuffer());
        var nav = _ctx.Services.GetRequiredService<NavigationManager>();
        return (bridge, new TeamAccount(bridge, _userData, _store, nav), nav);
    }

    private byte[]? Serve(byte[] frame)
    {
        var envelope = MessagePackSerializer.Deserialize<RpcMessage>(frame);
        RpcMessage? reply = envelope.MessageType == MessageTypes.HandshakeRequest
            ? new RpcMessage
            {
                MessageType = MessageTypes.HandshakeResponse,
                RequestId = envelope.RequestId,
                Payload = MessagePackSerializer.Serialize(_answer(MessagePackSerializer.Deserialize<HandshakeRequest>(envelope.Payload!))),
            }
            : _other(envelope);
        return reply == null ? null : MessagePackSerializer.Serialize(reply);
    }

    private static RpcMessage Reply<T>(RpcMessage request, int type, T payload) =>
        new() { MessageType = type, RequestId = request.RequestId, Payload = MessagePackSerializer.Serialize(payload) };

    [Fact]
    public async Task A_sign_in_stores_the_token_and_reloads()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = m => m.MessageType == MessageTypes.SignInRequest
            ? Reply(m, MessageTypes.SignInResponse, new SignInResponse
            {
                Status = SignInStatus.Ok, SessionToken = "token-1",
                Account = new AccountDto { UserId = "u1", Username = "ana", IsFirstSignIn = true },
            })
            : null;
        var (bridge, team, nav) = await StartAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        var before = ((BunitNavigationManager)nav).History.Count;

        var result = await team.SignInAsync("ana", "violet river lantern");

        Assert.True(result.Ok);
        Assert.Equal("token-1", await RememberedTokenAfterReloadAsync());
        var record = await _userData.GetRecordAsync("engine-1");
        Assert.Equal("u1", record!.UserId);
        Assert.True(record.FirstSignInNotice);
        Assert.True(((BunitNavigationManager)nav).History.Count > before);
        Assert.True(((BunitNavigationManager)nav).History.First().Options.ForceLoad);
    }

    /// <summary>
    /// A page that is not a secure context: opened over plain HTTP by a name other than localhost. The browser gives it no
    /// Web Crypto, so nothing can be stored wrapped.
    /// </summary>
    private sealed class PlainHttpCrypto : IWebCryptoWrapper
    {
        private readonly InMemoryWebCryptoWrapper _inner = new();
        public Task<WrappedSecret> WrapAsync(string plaintext, string aadString) => _inner.WrapAsync(plaintext, aadString);
        public Task<string> UnwrapAsync(WrappedSecret wrapped) => _inner.UnwrapAsync(wrapped);
        public Task<string> Sha256HexAsync(string text) => _inner.Sha256HexAsync(text);
        public Task<bool> IsSecureStorageAvailableAsync() => Task.FromResult(false);
    }

    /// <summary>
    /// Review R41: such a page can keep the session token in memory only, and the reload that follows every sign-in
    /// (research R19) discards it. The sign-in page then came back, each time, with nothing said and one more session left
    /// on the server. The sign-in is refused before the password is sent, in words that say where to go (FR-017).
    /// </summary>
    [Fact]
    public async Task A_page_over_plain_http_refuses_the_sign_in_before_the_password_is_sent_and_does_not_reload()
    {
        _crypto = new PlainHttpCrypto();
        var passwordsSent = 0;
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = m =>
        {
            if (m.MessageType != MessageTypes.SignInRequest) return null;
            passwordsSent++;
            return Reply(m, MessageTypes.SignInResponse, new SignInResponse
            {
                Status = SignInStatus.Ok, SessionToken = "token-1", Account = new AccountDto { UserId = "u1", Username = "ana" },
            });
        };
        var (bridge, team, nav) = await StartAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        var before = ((BunitNavigationManager)nav).History.Count;

        var result = await team.SignInAsync("ana", "violet river lantern");

        Assert.False(result.Ok);
        Assert.Equal("This page was opened over plain HTTP from another computer, so the browser cannot keep your sign-in. " +
            "Open the site's HTTPS address, then sign in.", result.Message);
        Assert.Equal(0, passwordsSent);
        Assert.Equal(before, ((BunitNavigationManager)nav).History.Count);
        Assert.Null((await _userData.GetRecordAsync("engine-1"))?.UserId);
        Assert.False(await team.CanSignInHereAsync(), "the sign-in page can say so before anything is typed");
    }

    [Fact]
    public async Task A_page_in_a_secure_context_can_sign_in()
    {
        var (_, team, _) = await StartAsync();

        Assert.True(await team.CanSignInHereAsync());
    }

    /// <summary>Review R41: turning Team mode on signs the owner in on this page, with the same reload.</summary>
    [Fact]
    public async Task A_page_over_plain_http_does_not_turn_team_mode_on_and_says_where_to_do_it()
    {
        _crypto = new PlainHttpCrypto();
        var enablesSent = 0;
        _answer = _ => new HandshakeResponse
        {
            Status = HandshakeStatus.Ok, TeamMode = TeamStates.Never, CanManageTeamHere = true, EngineCapabilities = new[] { "team.v1" },
        };
        _other = m =>
        {
            if (m.MessageType != MessageTypes.TeamEnableRequest) return null;
            enablesSent++;
            return Reply(m, MessageTypes.TeamEnableResponse, new TeamEnableResponse
            {
                Ok = true, SessionToken = "owner-token", Account = new AccountDto { UserId = "owner", Username = "owner" },
            });
        };
        var (bridge, team, nav) = await StartAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        var before = ((BunitNavigationManager)nav).History.Count;

        var reply = await team.EnableTeamModeAsync(new TeamEnableRequest { OwnerUsername = "owner", OwnerPassword = "violet river lantern" });

        Assert.False(reply.Ok);
        var problem = Assert.Single(reply.Problems);
        Assert.Contains("plain HTTP", problem);
        Assert.Contains("localhost", problem);
        Assert.Equal(problem, reply.Message);
        Assert.Equal(0, enablesSent);
        Assert.Equal(before, ((BunitNavigationManager)nav).History.Count);
    }

    [Fact]
    public async Task A_refused_sign_in_returns_the_engines_words_and_stores_nothing()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = m => Reply(m, MessageTypes.SignInResponse, new SignInResponse { Status = SignInStatus.Failed, Message = "The username or password is not correct, or the account cannot sign in now." });
        var (bridge, team, _) = await StartAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);

        var result = await team.SignInAsync("ana", "wrong");

        Assert.False(result.Ok);
        Assert.Equal("The username or password is not correct, or the account cannot sign in now.", result.Message);
        Assert.Null(await _userData.GetSessionTokenAsync("engine-1"));
    }

    [Fact]
    public async Task The_account_and_permissions_come_from_the_handshake()
    {
        _answer = _ => new HandshakeResponse
        {
            Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, CanManageTeamHere = true,
            EngineCapabilities = new[] { "team.v1" },
            Account = new AccountDto { UserId = "u1", Username = "ana", Permissions = new[] { TeamPermissions.UsersManage, TeamPermissions.RunRead } },
        };
        var (bridge, team, _) = await StartAsync();

        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token", CancellationToken.None);

        Assert.True(team.IsTeamOn);
        Assert.True(team.IsSupported);
        Assert.True(team.CanManageTeamHere);
        Assert.Equal("ana", team.Account!.Username);
        Assert.True(team.HasPermission(TeamPermissions.UsersManage));
        Assert.True(team.IsAdministrator);
    }

    [Fact]
    public async Task An_engine_whose_team_mode_went_off_makes_the_page_forget_the_sign_in_and_reload()
    {
        var (bridge, team, nav) = await StartAsync();
        await _userData.SaveSignInAsync("engine-1", "u1", "ana", "token-1");
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.Off };
        var before = ((BunitNavigationManager)nav).History.Count;

        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);

        for (var i = 0; i < 300 && ((BunitNavigationManager)nav).History.Count == before; i++) await Task.Delay(10);
        Assert.True(((BunitNavigationManager)nav).History.Count > before, "the page reloads");
        var record = await _userData.GetRecordAsync("engine-1");
        Assert.False(record!.TeamMode);
        Assert.Null(record.WrappedToken);
        Assert.False(team.IsTeamOn);
    }

    private static EngineConnection OtherEngine(string id) => new() { Id = id, Name = "Other server", Host = "127.0.0.1", Port = 5082, IsLocalhost = true };

    private Func<RpcMessage, RpcMessage?> SignInAnswers(string token, string userId, string username) => m =>
        m.MessageType == MessageTypes.SignInRequest
            ? Reply(m, MessageTypes.SignInResponse, new SignInResponse
            {
                Status = SignInStatus.Ok, SessionToken = token, Account = new AccountDto { UserId = userId, Username = username },
            })
            : null;

    // Review R44: the page started on engine-1; Settings › Connections then pointed the bridge at a Team engine. The sign-in
    // is that engine's: filed under its record and made the active one, so the reloaded page starts on it.
    [Fact]
    public async Task A_sign_in_is_filed_under_the_engine_the_bridge_is_connected_to_and_makes_it_the_active_one()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = SignInAnswers("token-2", "u2", "ben");
        var (bridge, team, nav) = await StartAsync();
        await _store.AddAsync(OtherEngine("engine-2"));
        await bridge.ConnectAsync((await _store.GetAsync("engine-2"))!, null, null, CancellationToken.None);
        var before = ((BunitNavigationManager)nav).History.Count;

        var result = await team.SignInAsync("ben", "violet river lantern");

        Assert.True(result.Ok);
        Assert.Equal("token-2", await RememberedTokenAfterReloadAsync());
        Assert.Equal("u2", (await _userData.GetRecordAsync("engine-2"))!.UserId);
        Assert.Null(await _userData.GetRecordAsync("engine-1"));
        Assert.Equal("engine-2", await _store.GetActiveIdAsync());
        Assert.True(((BunitNavigationManager)nav).History.Count > before, "the page reloads");
    }

    [Fact]
    public async Task A_sign_in_on_an_engine_that_was_not_saved_yet_saves_it_and_makes_it_the_active_one()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = SignInAnswers("token-3", "u3", "cy");
        var (bridge, team, _) = await StartAsync();
        await bridge.ConnectAsync(OtherEngine("engine-new"), null, null, CancellationToken.None);   // Add engine…: not stored on SignInRequired

        var result = await team.SignInAsync("cy", "violet river lantern");

        Assert.True(result.Ok);
        Assert.NotNull(await _store.GetAsync("engine-new"));
        Assert.Equal("engine-new", await _store.GetActiveIdAsync());
        Assert.Equal("token-3", await RememberedTokenAfterReloadAsync());
        Assert.Null(await _userData.GetRecordAsync("engine-1"));
    }

    // Review R44, the other direction: signed in on Team engine-1, the bridge is pointed at a classic engine. Its "Team mode
    // is not on" says nothing about engine-1: that sign-in and Team flag stay.
    [Fact]
    public async Task Another_engine_without_team_mode_does_not_make_the_page_forget_the_sign_in_of_its_own_engine()
    {
        var (bridge, team, nav) = await StartAsync();
        await _userData.SaveSignInAsync("engine-1", "u1", "ana", "token-1");
        await _store.AddAsync(OtherEngine("engine-2"));
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.Never };
        var before = ((BunitNavigationManager)nav).History.Count;

        await bridge.ConnectAsync((await _store.GetAsync("engine-2"))!, null, null, CancellationToken.None);
        await Task.Delay(200);

        Assert.Equal(before, ((BunitNavigationManager)nav).History.Count);
        var record = await _userData.GetRecordAsync("engine-1");
        Assert.True(record!.TeamMode);
        Assert.NotNull(record.WrappedToken);
        Assert.Equal("token-1", await RememberedTokenAfterReloadAsync());
        Assert.False(team.IsTeamKnown, "engine-1's remembered Team mode is not this engine's");
    }

    [Fact]
    public async Task Without_team_mode_remembered_an_ordinary_handshake_reloads_nothing()
    {
        var (bridge, _, nav) = await StartAsync();
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.Never };
        var before = ((BunitNavigationManager)nav).History.Count;

        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        await Task.Delay(100);

        Assert.Equal(before, ((BunitNavigationManager)nav).History.Count);
    }

    [Fact]
    public async Task A_permissions_changed_notice_reads_the_account_again()
    {
        _answer = _ => new HandshakeResponse
        {
            Status = HandshakeStatus.Ok, TeamMode = TeamStates.On,
            Account = new AccountDto { UserId = "u1", Username = "ana", Permissions = new[] { TeamPermissions.RunRead } },
        };
        _other = m => m.MessageType == MessageTypes.AccountGetRequest
            ? Reply(m, MessageTypes.AccountGetResponse, new AccountGetResponse
            {
                Ok = true, TeamMode = TeamStates.On,
                Account = new AccountDto { UserId = "u1", Username = "ana", Permissions = new[] { TeamPermissions.RunRead, TeamPermissions.UsersManage } },
            })
            : null;
        var (bridge, team, _) = await StartAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token", CancellationToken.None);
        Assert.False(team.IsAdministrator);
        var changed = new TaskCompletionSource();
        team.Changed += () => { if (team.IsAdministrator) changed.TrySetResult(); };

        _socket!.Push(MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = MessageTypes.AccountNotice,
            RequestId = 0,
            Payload = MessagePackSerializer.Serialize(new AccountNoticeMessage { Kind = AccountNoticeKinds.PermissionsChanged }),
        }));

        await changed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(team.HasPermission(TeamPermissions.UsersManage));
    }
}
