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
    private Func<HandshakeRequest, HandshakeResponse> _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok };
    private Func<RpcMessage, RpcMessage?> _other = _ => null;
    private FakeBridgeWebSocket? _socket;

    public void Dispose() => _ctx.Dispose();

    private async Task<(EngineBridge Bridge, TeamAccount Team, NavigationManager Nav)> StartAsync()
    {
        await _store.AddAsync(new EngineConnection { Id = "engine-1", Name = "Server", Host = "127.0.0.1", Port = 5081, IsLocalhost = true });
        await _store.SetActiveIdAsync("engine-1");
        _userData = new BrowserUserData(_db, _store, new InMemoryWebCryptoWrapper());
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
        Assert.Equal("token-1", await _userData.GetSessionTokenAsync("engine-1"));
        var record = await _userData.GetRecordAsync("engine-1");
        Assert.Equal("u1", record!.UserId);
        Assert.True(record.FirstSignInNotice);
        Assert.True(((BunitNavigationManager)nav).History.Count > before);
        Assert.True(((BunitNavigationManager)nav).History.First().Options.ForceLoad);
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
