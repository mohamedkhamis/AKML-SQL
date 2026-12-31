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
    private readonly FullBrowserAdapter _browser;
    private BrowserUserData _userData = null!;
    private IWebCryptoWrapper _crypto = new InMemoryWebCryptoWrapper();
    private Func<HandshakeRequest, HandshakeResponse> _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok };
    private Func<RpcMessage, RpcMessage?> _other = _ => null;
    private FakeBridgeWebSocket? _socket;
    private string? _browserLabel;
    private readonly UnappliedEdits _edits = new();

    public TeamAccountTests() => _browser = new FullBrowserAdapter(_db);

    public void Dispose() => _ctx.Dispose();

    private async Task<string?> RememberedTokenAfterReloadAsync()
    {
        var page = new BrowserUserData(_db, _store, _crypto);
        await page.InitializeAsync();
        return await page.GetSessionTokenAsync();
    }

    private async Task<(EngineBridge Bridge, TeamAccount Team, NavigationManager Nav)> StartAsync()
    {
        if (await _store.GetAsync("engine-1") == null)
            await _store.AddAsync(new EngineConnection { Id = "engine-1", Name = "Server", Host = "127.0.0.1", Port = 5081, IsLocalhost = true });
        await _store.SetActiveIdAsync("engine-1");
        _userData = new BrowserUserData(_browser, _store, _crypto);
        await _userData.InitializeAsync();
        var bridge = new EngineBridge(() => _socket = new FakeBridgeWebSocket(Serve) { BrowserLabel = _browserLabel }, new FakeDiagnosticsRingBuffer());
        var nav = _ctx.Services.GetRequiredService<NavigationManager>();
        return (bridge, new TeamAccount(bridge, _userData, _store, nav, edits: _edits) { NextLinkWindow = TimeSpan.FromMilliseconds(50), SecondLook = TimeSpan.FromMilliseconds(200) }, nav);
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

    // UI test 2026-12-29, AD-2: the notice that a new password is due can be late, or lost with the link; a refused request says it too.
    [Fact]
    public async Task A_request_refused_for_a_due_password_change_asks_for_the_account()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, Account = new AccountDto { UserId = "u1", Username = "ana" } };
        var asked = 0;
        _other = m =>
        {
            if (m.MessageType != MessageTypes.AccountGetRequest) return Reply(m, MessageTypes.Error, new ErrorInfo { Message = PasswordChangeTexts.Due });
            asked++;
            return Reply(m, MessageTypes.AccountGetResponse, new AccountGetResponse { Ok = true, Account = new AccountDto { UserId = "u1", Username = "ana", MustChangePassword = true } });
        };
        var (bridge, team, _) = await StartAsync();
        using var ana = team;
        await using var link = bridge;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);
        Assert.False(team.Account!.MustChangePassword);

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<EngineRefusedException>(() => bridge.SendAsync<ExecuteQueryRequest, ExecuteQueryResult>(
                MessageTypes.ExecuteQuery, new ExecuteQueryRequest(), CancellationToken.None));

        for (var i = 0; i < 100 && team.Account!.MustChangePassword != true; i++) await Task.Delay(20);
        Assert.True(team.Account!.MustChangePassword);
        Assert.InRange(asked, 1, 2);
    }

    /// <summary>SI-1: the reload after a sign-out asks nothing about the grid's changes; there is nothing left to keep them for.</summary>
    [Fact]
    public async Task Signing_out_tells_the_editor_that_the_page_goes()
    {
        var (bridge, _, nav) = await StartAsync();
        await using var link = bridge;
        var edits = new UnappliedEdits();
        using var team = new TeamAccount(bridge, _userData, _store, nav, edits: edits);
        Assert.False(edits.IsLeaving);

        await team.SignOutAsync();

        Assert.True(edits.IsLeaving);
    }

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

    // UI test 2026-12-29, AD-42: the filter text in the address stood on the sign-in page and was applied for the next person.
    [Fact]
    public async Task Signing_out_leaves_what_the_address_said_behind_and_a_sign_in_keeps_it()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = m => m.MessageType == MessageTypes.SignInRequest
            ? Reply(m, MessageTypes.SignInResponse, new SignInResponse { Status = SignInStatus.Ok, SessionToken = "token-1", Account = new AccountDto { UserId = "u1", Username = "ana" } })
            : null;
        var (bridge, team, nav) = await StartAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        nav.NavigateTo("admin/activity?text=salary%20of%20Dina");

        await team.SignInAsync("ana", "violet river lantern");
        Assert.EndsWith("/admin/activity?text=salary%20of%20Dina", nav.Uri);   // a bookmark opens after the sign-in

        await team.SignOutAsync();
        Assert.EndsWith("/admin/activity", nav.Uri);
        var last = ((BunitNavigationManager)nav).History.First().Options;
        Assert.True(last.ForceLoad);
        Assert.True(last.ReplaceHistoryEntry);   // else Back on the sign-in page opens it again
    }

    // UI test 2026-12-29, SI-6: every session was called "Web edition".
    [Theory]
    [InlineData("Edge on Windows · http://server:47291", "Edge on Windows")]
    [InlineData(null, "Web edition")]
    public async Task A_sign_in_and_turning_team_mode_on_name_the_browser(string? label, string expected)
    {
        _browserLabel = label;
        SignInRequest? signIn = null;
        TeamEnableRequest? enable = null;
        _other = m =>
        {
            if (m.MessageType == MessageTypes.TeamEnableRequest)
            {
                enable = MessagePackSerializer.Deserialize<TeamEnableRequest>(m.Payload!);
                return Reply(m, MessageTypes.TeamEnableResponse, new TeamEnableResponse { Ok = false });
            }
            signIn = MessagePackSerializer.Deserialize<SignInRequest>(m.Payload!);
            return Reply(m, MessageTypes.SignInResponse, new SignInResponse { Status = SignInStatus.Failed });
        };
        var (bridge, team, _) = await StartAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);

        await team.SignInAsync("ana", "violet river lantern");
        await team.EnableTeamModeAsync(new TeamEnableRequest { OwnerPassword = "violet river lantern" });

        Assert.Equal(expected, signIn!.BrowserLabel);
        Assert.Equal(expected, enable!.BrowserLabel);
    }

    // UI test 2026-12-29, SI-14: the sign-in page fills in who was signed in here, until the browser's data is removed.
    [Fact]
    public async Task The_last_username_is_known_after_the_session_ended_and_forgotten_with_the_browsers_data()
    {
        var ended = false;
        _answer = _ => ended
            ? new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On }
            : new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, Account = new AccountDto { UserId = "u1", Username = "ana" } };
        var (bridge, team, _) = await StartAsync();
        Assert.Null(team.LastUsername);
        var engine = (await _store.GetAsync("engine-1"))!;
        await _userData.SaveSignInAsync("engine-1", "u1", "ana", "token-1");
        await _userData.InitializeAsync();
        await bridge.ConnectAsync(engine, null, null, CancellationToken.None);

        // Another tab of this browser signs in as somebody else meanwhile: this page's own account comes first.
        await _userData.SaveSignInAsync("engine-1", "u2", "ben", "token-2");
        ended = true;
        await bridge.ConnectAsync(engine, null, null, CancellationToken.None);
        Assert.Equal(BridgeState.SignInRequired, bridge.State);
        Assert.Equal("ana", team.LastUsername);

        // After a reload the browser's record says it; removing the data forgets it.
        var (_, reloaded, _) = await StartAsync();
        Assert.Equal("ben", reloaded.LastUsername);
        await _userData.RemoveThisBrowsersDataAsync();
        Assert.Null(reloaded.LastUsername);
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
        Assert.True(_edits.IsLeaving, "the member's session is over: no question about the grid may keep the page");
    }

    // UI test 2026-12-29, SI-23: a server that is open to the network then wants its PIN, so the bridge never opens to say it.
    [Theory]
    [InlineData(HandshakeStatus.PinRequired, true)]
    [InlineData(HandshakeStatus.PinInvalid, true)]
    [InlineData(HandshakeStatus.ServerBusy, false)]
    public async Task Team_mode_off_on_a_server_that_wants_a_PIN_ends_the_session_here_too(string status, bool leaves)
    {
        var (bridge, _, nav) = await StartAsync();
        await _userData.SaveSignInAsync("engine-1", "u1", "ana", "token-1");
        _answer = _ => new HandshakeResponse { Status = status, TeamMode = TeamStates.Off };

        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);

        for (var i = 0; i < (leaves ? 300 : 20) && ((BunitNavigationManager)nav).History.Count == 0; i++) await Task.Delay(10);
        Assert.Equal(leaves, ((BunitNavigationManager)nav).History.Count > 0);
        Assert.Equal(!leaves, (await _userData.GetRecordAsync("engine-1"))!.TeamMode);
        Assert.Equal(leaves, _edits.IsLeaving);
    }

    // SI-16: the link went down while the sign-in was on its way.
    [Fact]
    public async Task A_sign_in_without_an_answer_is_told_from_one_the_engine_refused()
    {
        var (bridge, team, _) = await StartAsync();
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);

        var pending = team.SignInAsync("ana", "violet tangerine harbor");
        await Task.Delay(50);
        await _socket!.DisposeAsync();
        var lost = await pending;

        Assert.False(lost.Ok);
        Assert.True(lost.NothingRefused);
        Assert.Equal(TeamAccount.NoAnswerMessage, lost.Message);
        await bridge.DisconnectAsync();
    }

    // UI test 2026-12-29, SI-1: the account menu asked before the sign-out; the reload that ends it must not ask again.
    [Fact]
    public async Task The_reload_of_a_sign_out_asks_nothing_about_the_grids_changes()
    {
        var (_, team, nav) = await StartAsync();
        bool? leaving = null;
        using var handler = nav.RegisterLocationChangingHandler(_ => { leaving = _edits.IsLeaving; return ValueTask.CompletedTask; });
        Assert.False(_edits.IsLeaving);

        await team.SignOutAsync();

        Assert.True(leaving ?? _edits.IsLeaving);
        Assert.True(((BunitNavigationManager)nav).History.First().Options.ForceLoad);
    }

    // ---- UI test 2026-12-29, FS-2: the answer to a password change was lost ---------------------------------------------------

    private async Task<(EngineBridge Bridge, TeamAccount Team)> SignedInAsync(Func<bool> due)
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, Account = new AccountDto { UserId = "u1", Username = "ana", MustChangePassword = due() } };
        var (bridge, team, _) = await StartAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);
        return (bridge, team);
    }

    private async Task<PasswordChangeResponse> LoseTheAnswerAsync(TeamAccount team)
    {
        _other = _ => null;
        var pending = team.ChangePasswordAsync("old phrase here", "a long new passphrase");
        await Task.Delay(50);
        await _socket!.DisposeAsync();
        return await pending;
    }

    [Fact]
    public async Task A_password_change_without_an_answer_says_that_it_may_have_been_made_until_the_old_password_is_taken()
    {
        var (bridge, team) = await SignedInAsync(() => false);
        await using var link = bridge;

        var lost = await LoseTheAnswerAsync(team);
        Assert.False(lost.Ok);
        Assert.Equal("The connection was lost before the AKML server answered. Your password may have been changed: if the old one no longer works, sign in with the new one.", lost.Message);
        Assert.Equal(LostPasswordChange.Unknown, team.LostPasswordChange);

        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);
        Assert.Equal(LostPasswordChange.Unknown, team.LostPasswordChange);   // the account does not say when its password was changed

        // The second press with the same two, when the first was made.
        _other = m => m.MessageType == MessageTypes.PasswordChangeRequest
            ? Reply(m, MessageTypes.PasswordChangeResponse, new PasswordChangeResponse { Problems = new[] { "The current password is not correct." }, Message = "The current password is not correct.", CurrentPasswordRefused = true })
            : null;
        var refused = await team.ChangePasswordAsync("old phrase here", "a long new passphrase");
        Assert.True(refused.CurrentPasswordRefused);
        Assert.Equal(new[] { "The current password is not correct.", LostAnswer.OwnPasswordBefore }, refused.Problems);

        // Once the server took a current password there is nothing left to wonder about.
        _other = m => m.MessageType == MessageTypes.PasswordChangeRequest
            ? Reply(m, MessageTypes.PasswordChangeResponse, new PasswordChangeResponse { Problems = new[] { "This password is too common. Choose another one." } })
            : null;
        await team.ChangePasswordAsync("a long new passphrase", "passwordpassword");
        Assert.Equal(LostPasswordChange.None, team.LostPasswordChange);
    }

    [Fact]
    public async Task A_password_change_that_was_never_sent_changed_nothing()
    {
        var (bridge, team, _) = await StartAsync();
        await using var link = bridge;

        var reply = await team.ChangePasswordAsync("old phrase here", "a long new passphrase");

        Assert.Equal("Can't reach the AKML server.", reply.Message);
        Assert.Equal(LostPasswordChange.None, team.LostPasswordChange);
    }

    [Fact]
    public async Task A_due_change_that_was_made_without_an_answer_is_known_when_the_server_is_back()
    {
        var due = true;
        var (bridge, team) = await SignedInAsync(() => due);
        await using var link = bridge;
        await LoseTheAnswerAsync(team);
        Assert.Equal(LostPasswordChange.Unknown, team.LostPasswordChange);

        due = false;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);

        Assert.Equal(LostPasswordChange.Made, team.LostPasswordChange);
    }

    /// <summary>The server as it is after a lost link: it answers for the account, and refuses the old password once the change was made.</summary>
    private Func<RpcMessage, RpcMessage?> AfterTheLoss(Func<bool> due, Action? accountRead = null, Action? pressed = null) => m =>
    {
        if (m.MessageType == MessageTypes.AccountGetRequest)
        {
            accountRead?.Invoke();
            return Reply(m, MessageTypes.AccountGetResponse, new AccountGetResponse { Ok = true, Account = new AccountDto { UserId = "u1", Username = "ana", MustChangePassword = due() } });
        }
        if (m.MessageType != MessageTypes.PasswordChangeRequest) return null;
        pressed?.Invoke();
        return Reply(m, MessageTypes.PasswordChangeResponse, due()
            ? new PasswordChangeResponse { Ok = true }
            : new PasswordChangeResponse { Problems = new[] { "The current password is not correct." }, Message = "The current password is not correct.", CurrentPasswordRefused = true });
    };

    private static async Task UntilAsync(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(20);
        Assert.True(done());
    }

    // The page is back sooner than a slow server has made the change: that it is still due says nothing yet, and never that it was not made.
    [Fact]
    public async Task A_due_change_that_the_server_still_makes_is_open_until_a_second_look_and_known_when_it_is_made()
    {
        var due = true;
        var (bridge, team) = await SignedInAsync(() => due);
        await using var link = bridge;
        await LoseTheAnswerAsync(team);
        var looks = 0;
        _other = AfterTheLoss(() => due, accountRead: () => looks++);

        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);
        Assert.Equal(LostPasswordChange.Unknown, team.LostPasswordChange);

        await UntilAsync(() => team.LostPasswordChange == LostPasswordChange.StillDue);
        Assert.Equal(1, looks);

        due = false;                  // made now: the server tells everybody who is signed in as this person
        _socket!.Push(MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = MessageTypes.AccountNotice, Payload = MessagePackSerializer.Serialize(new AccountNoticeMessage { Kind = AccountNoticeKinds.PermissionsChanged }),
        }));
        await UntilAsync(() => team.LostPasswordChange == LostPasswordChange.Made);
        Assert.False(team.Account!.MustChangePassword);
    }

    [Fact]
    public async Task A_second_press_after_a_due_change_was_made_after_all_guesses_no_password()
    {
        var due = true;
        var (bridge, team) = await SignedInAsync(() => due);
        await using var link = bridge;
        await LoseTheAnswerAsync(team);
        var presses = 0;
        _other = AfterTheLoss(() => due, pressed: () => presses++);
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);

        due = false;
        var reply = await team.ChangePasswordAsync("old phrase here", "a long new passphrase");

        Assert.True(reply.Ok);
        Assert.Equal(0, presses);     // a refused password counts towards the lock of the account
        Assert.Equal(LostPasswordChange.Made, team.LostPasswordChange);
    }

    [Fact]
    public async Task A_due_change_that_is_made_while_the_second_press_is_on_its_way_is_no_wrong_password()
    {
        var due = true;
        var (bridge, team) = await SignedInAsync(() => due);
        await using var link = bridge;
        await LoseTheAnswerAsync(team);
        _other = AfterTheLoss(() => due, pressed: () => due = false);
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);

        var reply = await team.ChangePasswordAsync("old phrase here", "a long new passphrase");

        Assert.True(reply.Ok);
        Assert.Equal(LostPasswordChange.Made, team.LostPasswordChange);
    }

    [Fact]
    public async Task A_second_press_makes_a_due_change_that_was_not_made()
    {
        var due = true;
        var (bridge, team) = await SignedInAsync(() => due);
        await using var link = bridge;
        await LoseTheAnswerAsync(team);
        var presses = 0;
        _other = AfterTheLoss(() => due, pressed: () => presses++);
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);

        Assert.True((await team.ChangePasswordAsync("old phrase here", "a long new passphrase")).Ok);
        Assert.Equal(1, presses);
        Assert.Equal(LostPasswordChange.None, team.LostPasswordChange);
    }

    [Fact]
    public async Task Turning_Team_mode_on_without_an_answer_says_that_it_may_be_on()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.Never };
        var (bridge, team, _) = await StartAsync();
        await using var link = bridge;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);

        var pending = team.EnableTeamModeAsync(new TeamEnableRequest { OwnerUsername = "ana", OwnerPassword = "violet river lantern" });
        await Task.Delay(50);
        await _socket!.DisposeAsync();

        Assert.Equal(new[] { LostAnswer.OfTeamOn }, (await pending).Problems);
    }

    // ---- UI test 2026-12-29, FS-1: the browser's storage is full -------------------------------------------------------------

    private int _signOuts;

    /// <summary>Signs in as ana, counts the sign-outs, and tells the page about the ended session first, as the engine can.</summary>
    private Func<RpcMessage, RpcMessage?> Sessions() => m =>
    {
        if (m.MessageType == MessageTypes.SignOutRequest)
        {
            _signOuts++;
            return Reply(m, MessageTypes.SignOutResponse, new SignOutResponse { Ok = true, SessionsEnded = 1 });
        }
        if (m.MessageType == MessageTypes.TeamEnableRequest)
            return Reply(m, MessageTypes.TeamEnableResponse, new TeamEnableResponse { Ok = true, SessionToken = "token-1", Account = new AccountDto { UserId = "u1", Username = "ana" } });
        return SignInAnswers("token-1", "u1", "ana")(m);
    };

    [Theory]
    [InlineData(FullBrowserAdapter.Quota, TeamAccount.StorageFullMessage)]
    [InlineData("AbortError: The write was not stored.", TeamAccount.NotStoredMessage)]
    public async Task A_sign_in_that_the_browser_cannot_keep_is_ended_at_the_server_and_can_be_tried_again(string refusal, string message)
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = Sessions();
        var (bridge, team, nav) = await StartAsync();
        await using var link = bridge;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        _browser.Refusal = refusal;

        var result = await team.SignInAsync("ana", "violet river lantern");

        Assert.False(result.Ok);
        Assert.True(result.NothingRefused, "the password was right and stays in its box");
        Assert.Equal(message, result.Message);
        Assert.Equal(1, _signOuts);
        Assert.False(team.IsLeaving);
        Assert.Empty(((BunitNavigationManager)nav).History);

        _browser.Refusal = null;
        Assert.True((await team.SignInAsync("ana", "violet river lantern")).Ok);
        Assert.Equal("token-1", await RememberedTokenAfterReloadAsync());
    }

    // The page that opens after the sign-in would wait behind the deletion and say that the server is out of reach.
    [Fact]
    public async Task Whose_data_another_window_still_holds_is_signed_in_once_it_is_removed()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = Sessions();
        var (bridge, team, nav) = await StartAsync();
        await using var link = bridge;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        var database = BrowserUserData.UserDatabaseFor("engine-1", "u1");
        await _db.SelectUserDatabaseAsync(database);
        await _db.SetAsync(StoreNames.EditorTabs, "set", "{}");
        _db.DeletesAreHeldUp = true;
        await _db.DeleteUserDatabaseAsync(database, "ana");

        var result = await team.SignInAsync("ana", "violet river lantern");

        Assert.False(result.Ok);
        Assert.True(result.NothingRefused, "the password was right and stays in its box");
        Assert.Equal(TeamAccount.DataHeldMessage, result.Message);
        Assert.Equal(1, _signOuts);
        Assert.False(team.IsLeaving);
        Assert.Empty(((BunitNavigationManager)nav).History);
        Assert.Equal("ana", (await team.UnremovedDataAsync())!.Username);   // the page goes on saying what to do
        Assert.Null(await RememberedTokenAfterReloadAsync());

        _db.DeletesAreHeldUp = false;
        Assert.True((await team.SignInAsync("ana", "violet river lantern")).Ok);
        Assert.False(_db.HasDatabase(database), "what was to be removed does not come back");
        Assert.Null(await team.UnremovedDataAsync());
        Assert.Equal("token-1", await RememberedTokenAfterReloadAsync());
    }

    [Fact]
    public async Task Data_of_somebody_else_that_is_still_held_keeps_nobody_out()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = Sessions();
        var (bridge, team, _) = await StartAsync();
        await using var link = bridge;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        var database = BrowserUserData.UserDatabaseFor("engine-1", "u2");
        await _db.SelectUserDatabaseAsync(database);
        await _db.SetAsync(StoreNames.EditorTabs, "set", "{}");
        _db.DeletesAreHeldUp = true;
        await _db.DeleteUserDatabaseAsync(database, "ben");

        Assert.True((await team.SignInAsync("ana", "violet river lantern")).Ok);
        Assert.Equal("ben", (await team.UnremovedDataAsync())!.Username);
    }

    // The record of a server that this browser never met is stored before the sign-in, and its refusal has words of its own (CA-4).
    [Fact]
    public async Task The_first_sign_in_of_a_full_browser_says_so_too()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = Sessions();
        var connections = new ConnectionStore(_browser);
        var userData = new BrowserUserData(_browser, connections, _crypto);
        await userData.InitializeAsync();
        await using var bridge = new EngineBridge(() => _socket = new FakeBridgeWebSocket(Serve), new FakeDiagnosticsRingBuffer());
        var nav = (BunitNavigationManager)_ctx.Services.GetRequiredService<NavigationManager>();
        var team = new TeamAccount(bridge, userData, connections, nav, edits: _edits) { NextLinkWindow = TimeSpan.FromMilliseconds(50) };
        await bridge.ConnectAsync(new EngineConnection { Id = "page", Name = "This computer", Host = "127.0.0.1", Port = 5081, IsLocalhost = true }, null, null, CancellationToken.None);
        _browser.Refusal = FullBrowserAdapter.Quota;

        var result = await team.SignInAsync("ana", "violet river lantern");

        Assert.False(result.Ok);
        Assert.True(result.NothingRefused);
        Assert.Equal(TeamAccount.StorageFullMessage, result.Message);
        Assert.Equal(1, _signOuts);
        Assert.False(team.IsLeaving);
        Assert.Empty(nav.History);
        Assert.Empty(await connections.ListAsync());

        _browser.Refusal = null;
        Assert.True((await team.SignInAsync("ana", "violet river lantern")).Ok);
        Assert.Single(await connections.ListAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Signing_out_of_a_full_browser_loads_the_page_again_and_removes_the_data_when_asked(bool removeData, bool refusesDeletes)
    {
        await _store.AddAsync(new EngineConnection { Id = "engine-1", Name = "Server", Host = "127.0.0.1", Port = 5081, IsLocalhost = true });
        await _store.SetActiveIdAsync("engine-1");
        await new BrowserUserData(_db, _store, _crypto).SaveSignInAsync("engine-1", "u1", "ana", "token-1");
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, Account = new AccountDto { UserId = "u1", Username = "ana" } };
        _other = Sessions();
        var (bridge, team, nav) = await StartAsync();
        await using var link = bridge;
        var database = _userData.UserDatabase!;
        await _db.SetAsync(StoreNames.EditorTabs, "set", "{}");
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);
        _browser.Refusal = FullBrowserAdapter.Quota;
        _browser.RefusesDeletes = refusesDeletes;

        await team.SignOutAsync(removeData: removeData);

        Assert.Equal(1, _signOuts);
        Assert.True(((BunitNavigationManager)nav).History.First().Options.ForceLoad);
        Assert.Equal(removeData, !_db.HasDatabase(database));
        Assert.Null(await RememberedTokenAfterReloadAsync());
    }

    [Fact]
    public async Task What_the_server_says_about_a_session_that_this_page_ended_is_no_news()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = Sessions();
        var (bridge, team, _) = await StartAsync();
        await using var link = bridge;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        _browser.Refusal = FullBrowserAdapter.Quota;
        await team.SignInAsync("ana", "violet river lantern");

        var told = 0;
        bridge.NotificationReceived += _ => told++;
        _socket!.Push(MessagePackSerializer.Serialize(new RpcMessage
        {
            MessageType = MessageTypes.AccountNotice,
            Payload = MessagePackSerializer.Serialize(new AccountNoticeMessage { Kind = AccountNoticeKinds.SessionEnding, Text = "Your session ended: you signed out in another tab or browser." }),
        }));
        for (var i = 0; i < 100 && told == 0; i++) await Task.Delay(20);

        Assert.Equal(1, told);
        Assert.Null(team.SignInReason);

        // The page of a sign-out asks with the token it had, and hears it once more.
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On, ErrorMessage = "Your session has ended because you signed out in another tab or browser. Sign in again." };
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        Assert.Null(team.SignInReason);
    }

    [Fact]
    public async Task Team_mode_turned_on_in_a_full_browser_goes_on_to_the_sign_in_page_without_a_session()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.Never };
        _other = Sessions();
        var (bridge, team, nav) = await StartAsync();
        await using var link = bridge;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
        _browser.Refusal = FullBrowserAdapter.Quota;

        var reply = await team.EnableTeamModeAsync(new TeamEnableRequest { OwnerUsername = "ana", OwnerPassword = "violet river lantern" });

        Assert.True(reply.Ok);
        Assert.Equal(1, _signOuts);
        Assert.True(((BunitNavigationManager)nav).History.First().Options.ForceLoad);
    }

    // The record that cannot be changed says at every start that Team mode is on; the page must not load again for that for ever.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Team_mode_off_in_a_full_browser_loads_the_page_again_once(bool refusesDeletes)
    {
        await _store.AddAsync(new EngineConnection { Id = "engine-1", Name = "Server", Host = "127.0.0.1", Port = 5081, IsLocalhost = true });
        await _store.SetActiveIdAsync("engine-1");
        await new BrowserUserData(_db, _store, _crypto).SaveSignInAsync("engine-1", "u1", "ana", "token-1");
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.Off };
        _browser.Refusal = FullBrowserAdapter.Quota;
        _browser.RefusesDeletes = refusesDeletes;

        var reloads = 0;
        for (var start = 0; start < 3; start++)
        {
            var (bridge, team, nav) = await StartAsync();
            using var page = team;
            await using var link = bridge;
            var before = ((BunitNavigationManager)nav).History.Count;
            await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);
            for (var i = 0; i < 20 && ((BunitNavigationManager)nav).History.Count == before; i++) await Task.Delay(10);
            if (((BunitNavigationManager)nav).History.Count > before) reloads++;
        }

        Assert.Equal(1, reloads);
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

    // UI test 2026-12-29, SI-12: a browser that was in use became a bare sign-in page when Team mode went on.

    private static HandshakeResponse Classic(HandshakeRequest _) => new() { Status = HandshakeStatus.Ok, TeamMode = TeamStates.Never };

    private static HandshakeResponse AsksForASignIn(HandshakeRequest _) =>
        new() { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On, ErrorMessage = "Sign in to continue." };

    /// <summary>What auto-connect does with each handshake.</summary>
    private async Task ConnectAsync(EngineBridge bridge, string engineId = "engine-1")
    {
        var reply = await bridge.ConnectAsync((await _store.GetAsync(engineId))!, null, null, CancellationToken.None);
        if (reply.TeamMode != null) await _userData.RememberTeamModeAsync(engineId, reply.TeamMode == TeamStates.On);
    }

    [Fact]
    public async Task A_page_that_was_open_when_team_mode_went_on_says_so_and_still_does_after_reloads()
    {
        _answer = Classic;
        var (bridge, team, _) = await StartAsync();
        await ConnectAsync(bridge);
        Assert.Null(team.SignInReason);

        _answer = AsksForASignIn;
        string? shown = null;
        bridge.StateChanged += s => { if (s == BridgeState.SignInRequired) shown = team.SignInReason; };
        await ConnectAsync(bridge);

        Assert.Equal(TeamAccount.TeamModeTurnedOnMessage, shown);
        Assert.Contains("Team mode", team.SignInReason);
        Assert.Contains("administrator", team.SignInReason);
        for (var reload = 0; reload < 2; reload++)
        {
            (bridge, team, _) = await StartAsync();
            await ConnectAsync(bridge);
            Assert.Equal(TeamAccount.TeamModeTurnedOnMessage, team.SignInReason);
        }
    }

    [Fact]
    public async Task A_page_connected_from_settings_remembers_that_the_engine_had_no_team_mode()
    {
        _answer = Classic;
        var (bridge, _, _) = await StartAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, CancellationToken.None);   // nothing but the bridge heard the answer
        for (var i = 0; i < 300 && await _userData.GetRecordAsync("engine-1") == null; i++) await Task.Delay(10);

        _answer = AsksForASignIn;
        var (after, team, _) = await StartAsync();
        await ConnectAsync(after);

        Assert.Equal(TeamAccount.TeamModeTurnedOnMessage, team.SignInReason);
    }

    [Fact]
    public async Task A_browser_that_never_used_the_server_is_not_told_that_team_mode_was_turned_on()
    {
        _answer = AsksForASignIn;
        var (bridge, team, _) = await StartAsync();

        await ConnectAsync(bridge);

        Assert.Equal(BridgeState.SignInRequired, bridge.State);
        Assert.Null(team.SignInReason);
    }

    // SI-12, review 1: a version from before Team mode left its connection record and no Team record.
    [Fact]
    public async Task A_browser_that_used_the_engine_before_there_was_team_mode_is_told_that_it_was_turned_on()
    {
        await _store.AddAsync(new EngineConnection { Id = "engine-1", Host = "127.0.0.1", Port = 5081, LastConnectedAt = DateTimeOffset.UtcNow.AddDays(-3) });
        _answer = AsksForASignIn;
        for (var load = 0; load < 3; load++)
        {
            var (bridge, team, _) = await StartAsync();
            string? shown = null;
            bridge.StateChanged += s => { if (s == BridgeState.SignInRequired) shown = team.SignInReason; };
            Assert.False(team.IsTeamKnown && load == 0);
            await ConnectAsync(bridge);
            Assert.Equal(TeamAccount.TeamModeTurnedOnMessage, shown);
            Assert.Equal(TeamAccount.TeamModeTurnedOnMessage, team.SignInReason);
        }
    }

    [Fact]
    public async Task A_browser_that_only_ever_saw_the_sign_in_page_is_not_told_so_after_a_reload_either()
    {
        _answer = AsksForASignIn;
        for (var load = 0; load < 3; load++)
        {
            var (bridge, team, _) = await StartAsync();
            await ConnectAsync(bridge);
            // What auto-connect does after it told the record.
            var connection = (await _store.GetAsync("engine-1"))!;
            connection.LastConnectedAt = DateTimeOffset.UtcNow;
            await _store.UpdateAsync(connection);

            Assert.Null(team.SignInReason);
        }
    }

    // UI test 2026-12-29, CD-2: another tab signs in while this page asks for the sign-in.
    [Theory]
    [InlineData("alice", true)]    // the same person keeps the page they were on
    [InlineData("bob", false)]     // AD-42: what the address says is for alice
    public async Task A_sign_in_in_another_tab_is_taken_over_by_a_reload(string username, bool sameAddress)
    {
        _answer = r => r.SessionToken == "token-1"
            ? new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, Account = new AccountDto { UserId = "u1", Username = "alice" } }
            : new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        await _store.AddAsync(new EngineConnection { Id = "engine-1", Name = "Server", Host = "127.0.0.1", Port = 5081, IsLocalhost = true });
        await new BrowserUserData(_db, _store, _crypto).SaveSignInAsync("engine-1", "u1", "alice", "token-1");
        var (bridge, account, nav) = await StartAsync();
        using var team = account;
        await using var link = bridge;
        nav.NavigateTo("/history?q=alices");
        var history = ((BunitNavigationManager)nav).History;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);
        Assert.Null(await team.SignedInElsewhereAsync());

        await _userData.ForgetEndedSessionAsync("engine-1", null);
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, null, CancellationToken.None);
        Assert.Equal(BridgeState.SignInRequired, bridge.State);
        Assert.Null(await team.SignedInElsewhereAsync());
        Assert.False(await team.ContinueElsewhereAsync());
        Assert.False(history.First().Options.ForceLoad);

        var otherTab = new BrowserUserData(_db.OpenTab(), _store, _crypto);
        await otherTab.SaveSignInAsync("engine-1", username == "alice" ? "u1" : "u2", username, "token-2");

        Assert.Equal(username, await team.SignedInElsewhereAsync());
        Assert.True(await team.ContinueElsewhereAsync());
        Assert.True(team.IsLeaving);
        Assert.True(history.First().Options.ForceLoad);
        Assert.EndsWith(sameAddress ? "/history?q=alices" : "/history", nav.Uri);
        Assert.Equal("token-2", await RememberedTokenAfterReloadAsync());
    }

    // CD-2: the browser refused to write; the page stays, so it must go on looking and must not count as leaving.
    [Fact]
    public async Task A_sign_in_elsewhere_that_could_not_be_taken_over_can_be_tried_again()
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        var (bridge, _, nav) = await StartAsync();
        await using var link = bridge;
        var sessions = new FakeEditorSessionStore { FlushFails = true };
        using var team = new TeamAccount(bridge, _userData, _store, nav, edits: _edits, sessions: sessions);
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, null, CancellationToken.None);
        await new BrowserUserData(_db.OpenTab(), _store, _crypto).SaveSignInAsync("engine-1", "u1", "alice", "token-2");

        await Assert.ThrowsAsync<Microsoft.JSInterop.JSException>(() => team.ContinueElsewhereAsync());
        Assert.False(team.IsLeaving);
        Assert.Equal("alice", await team.SignedInElsewhereAsync());

        sessions.FlushFails = false;
        Assert.True(await team.ContinueElsewhereAsync());
        Assert.True(team.IsLeaving);
    }

    // CD-2: signing out ends the session, so the sign-in page shows before the reload. Another tab with a session of its own must not
    // sign this one in again.
    [Fact]
    public async Task A_page_that_signs_out_follows_nobody()
    {
        _answer = r => r.SessionToken == "token-1"
            ? new HandshakeResponse { Status = HandshakeStatus.Ok, TeamMode = TeamStates.On, Account = new AccountDto { UserId = "u1", Username = "alice" } }
            : new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        _other = m => m.MessageType == MessageTypes.SignOutRequest ? Reply(m, MessageTypes.SignOutResponse, new SignOutResponse()) : null;
        await _store.AddAsync(new EngineConnection { Id = "engine-1", Name = "Server", Host = "127.0.0.1", Port = 5081, IsLocalhost = true });
        await new BrowserUserData(_db, _store, _crypto).SaveSignInAsync("engine-1", "u1", "alice", "token-1");
        var (bridge, account, _) = await StartAsync();
        using var team = account;
        await using var link = bridge;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, "token-1", CancellationToken.None);
        await new BrowserUserData(_db.OpenTab(), _store, _crypto).SaveSignInAsync("engine-1", "u1", "alice", "token-2");

        await team.SignOutAsync();
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, null, CancellationToken.None);

        Assert.Equal(BridgeState.SignInRequired, bridge.State);
        Assert.Null(await team.SignedInElsewhereAsync());
        Assert.False(await team.ContinueElsewhereAsync());
        Assert.Null(await RememberedTokenAfterReloadAsync());
    }

    // CD-2: two pages that found the server by themselves have a record of it each; the one that signed in made its own active.
    [Theory]
    [InlineData(5081, "alice")]
    [InlineData(6000, null)]    // the browser went on to another server: that sign-in is not for this page
    public async Task The_other_tabs_record_of_the_same_server_counts(int port, string? expected)
    {
        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On };
        var (bridge, account, _) = await StartAsync();
        using var team = account;
        await using var link = bridge;
        await bridge.ConnectAsync((await _store.GetAsync("engine-1"))!, null, null, null, CancellationToken.None);

        await _store.AddAsync(new EngineConnection { Id = "engine-2", Name = "Server", Host = "127.0.0.1", Port = port, IsLocalhost = true });
        await _store.SetActiveIdAsync("engine-2");
        await new BrowserUserData(_db.OpenTab(), _store, _crypto).SaveSignInAsync("engine-2", "u1", "alice", "token-2");

        Assert.Equal(expected, await team.SignedInElsewhereAsync());
    }

    // SI-13, review 1: the engine can say why a session ended only while the token is there to ask about, and the first page that
    // hears it forgets the token. The second reload, or the browser opened again the next day, showed no reason.
    private const string Reset = "Your session has ended because an administrator reset your password. Ask them for the temporary password and sign in with it.";

    /// <summary>A page load with auto-connect, against an engine that refuses every session it is asked about.</summary>
    private async Task<TeamAccount> LoadAfterTheResetAsync()
    {
        _answer = r => new HandshakeResponse
        {
            Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On,
            ErrorMessage = string.IsNullOrEmpty(r.SessionToken) ? "Sign in to continue." : Reset,
        };
        var (bridge, team, _) = await StartAsync();
        await using var auto = new EngineAutoConnect(bridge, _store, new FakePairingTokenVault(), new FakeDiagnosticsRingBuffer(), null, _userData);
        await auto.StartAsync();
        for (var i = 0; i < 300 && bridge.State != BridgeState.SignInRequired; i++) await Task.Delay(10);
        for (var i = 0; i < 300 && (await _userData.GetRecordAsync("engine-1"))?.WrappedToken != null; i++) await Task.Delay(10);
        Assert.Equal(BridgeState.SignInRequired, bridge.State);
        return team;
    }

    [Fact]
    public async Task Why_the_session_ended_is_said_until_somebody_signs_in()
    {
        await StartAsync();
        await _userData.SaveSignInAsync("engine-1", "u1", "ana", "token-1");

        for (var reload = 0; reload < 3; reload++) Assert.Equal(Reset, (await LoadAfterTheResetAsync()).SignInReason);
        Assert.Null(await RememberedTokenAfterReloadAsync());

        await _userData.SaveSignInAsync("engine-1", "u1", "ana", "token-2");
        await _userData.InitializeAsync();
        Assert.Equal("token-2", await _userData.GetSessionTokenAsync());
        await _userData.ClearSignInAsync("engine-1");
        Assert.Null((await _userData.GetRecordAsync("engine-1"))!.EndedReason);
        Assert.Null((await LoadAfterTheResetAsync()).SignInReason);   // signed out here
    }

    [Fact]
    public async Task Why_a_session_ended_goes_when_team_mode_is_turned_off()
    {
        await StartAsync();
        await _userData.SaveSignInAsync("engine-1", "u1", "ana", "token-1");
        await LoadAfterTheResetAsync();

        await _userData.RememberTeamModeAsync("engine-1", teamMode: false);

        Assert.Equal(TeamAccount.TeamModeTurnedOnMessage, (await LoadAfterTheResetAsync()).SignInReason);
    }

    [Fact]
    public async Task Another_engine_that_has_team_mode_was_not_turned_on_meanwhile()
    {
        _answer = Classic;
        var (bridge, team, _) = await StartAsync();
        await ConnectAsync(bridge);
        await _store.AddAsync(OtherEngine("engine-2"));

        _answer = AsksForASignIn;
        await ConnectAsync(bridge, "engine-2");

        Assert.Null(team.SignInReason);
    }

    [Fact]
    public async Task After_a_sign_in_the_sign_in_page_no_longer_says_that_team_mode_was_turned_on()
    {
        _answer = Classic;
        var (bridge, _, _) = await StartAsync();
        await ConnectAsync(bridge);
        _answer = AsksForASignIn;
        await ConnectAsync(bridge);
        await _userData.SaveSignInAsync("engine-1", "u1", "ana", "token-1");
        await _userData.ClearSignInAsync("engine-1");

        var (after, team, _) = await StartAsync();
        await ConnectAsync(after);

        Assert.Null(team.SignInReason);
    }

    [Fact]
    public async Task The_engines_own_reason_comes_before_the_sentence_about_team_mode()
    {
        _answer = Classic;
        var (bridge, team, _) = await StartAsync();
        await ConnectAsync(bridge);

        _answer = _ => new HandshakeResponse { Status = HandshakeStatus.SignInRequired, TeamMode = TeamStates.On, ErrorMessage = "Your session has expired. Sign in again." };
        await ConnectAsync(bridge);

        Assert.Equal("Your session has expired. Sign in again.", team.SignInReason);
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
