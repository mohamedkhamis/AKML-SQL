using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using MessagePack;
using Microsoft.AspNetCore.Components;

namespace AkmlSql.Web.Services;

/// <summary>The outcome of a sign-in attempt, as the sign-in page shows it.</summary>
public sealed record SignInAttempt(bool Ok, string? Message);

/// <summary>
/// Spec 048 (T064, contracts/web-ui.md §1–§2, research R5/R19): the signed-in Team account as this page knows it — from the
/// bridge's handshake, the browser's remembered Team record and the page manifest. Signing in, signing out and switching
/// account store or clear the token and then reload the page, so the browser database follows the account (R19).
/// </summary>
public interface ITeamAccount
{
    /// <summary>The engine says Team mode is on.</summary>
    bool IsTeamOn { get; }

    /// <summary>Team mode is on as far as this page can tell before the engine answers: the manifest, or remembered.</summary>
    bool IsTeamKnown { get; }

    /// <summary>The engine can run Team mode (<c>team.v1</c>).</summary>
    bool IsSupported { get; }

    AccountDto? Account { get; }

    bool CanManageTeamHere { get; }

    /// <summary>Why the sign-in page is shown, in words (an ended session's reason), or null.</summary>
    string? SignInReason { get; }

    /// <summary>The first sign-in's notice is still to be shown once.</summary>
    bool ShowFirstSignInNotice { get; }

    bool HasPermission(string permission);

    /// <summary>Holds any administrator permission (data-model §1.4), so the Administration place is shown.</summary>
    bool IsAdministrator { get; }

    event Action? Changed;

    Task InitializeAsync();

    /// <summary>
    /// Review R41: whether this page can keep a sign-in. False when it was opened over plain HTTP by a name other than
    /// localhost: <see cref="SignInAsync"/> then refuses before the password is sent, and the sign-in page says so first.
    /// </summary>
    Task<bool> CanSignInHereAsync() => Task.FromResult(true);

    Task<SignInAttempt> SignInAsync(string username, string password);

    Task<PasswordChangeResponse> ChangePasswordAsync(string currentPassword, string newPassword);

    Task SignOutAsync(bool everywhere = false, bool removeData = false);

    Task DismissFirstSignInNoticeAsync();

    /// <summary>
    /// Turns Team mode on from this browser (on the server only). On success the owner's session is stored and the page reloads,
    /// so this browser is the owner's, signed in; otherwise the engine's problems are returned.
    /// </summary>
    Task<TeamEnableResponse> EnableTeamModeAsync(TeamEnableRequest request);

    /// <summary>Reads the account again (<c>AccountGet</c>), after its permissions changed.</summary>
    Task RefreshAsync();
}

internal sealed class TeamAccount : ITeamAccount, IDisposable
{
    private readonly IEngineBridge _bridge;
    private readonly IBrowserUserData _userData;
    private readonly IConnectionStore _connections;
    private readonly IPageEngine? _pageEngine;
    private readonly NavigationManager _nav;
    private AccountDto? _refreshed;
    private string? _noticeReason;
    private bool _manifestTeamMode;

    public TeamAccount(IEngineBridge bridge, IBrowserUserData userData, IConnectionStore connections, NavigationManager nav,
        IPageEngine? pageEngine = null)
    {
        _bridge = bridge;
        _userData = userData;
        _connections = connections;
        _nav = nav;
        _pageEngine = pageEngine;
        _bridge.StateChanged += OnBridgeStateChanged;
        _bridge.NotificationReceived += OnNotification;
    }

    public event Action? Changed;

    /// <summary>
    /// Review R41 (FR-017): a page that is not a secure context can keep the session token in memory only, and the reload
    /// that follows a sign-in (research R19) discards it, so the sign-in page came back each time with one more session
    /// left on the server. Said before the password is sent, in the words of the pairing dialog (review WEB-03).
    /// </summary>
    internal const string InsecureSignInMessage =
        "This page was opened over plain HTTP from another computer, so the browser cannot keep your sign-in. " +
        "Open the site's HTTPS address, then sign in.";

    /// <summary>Review R41: the same for turning Team mode on, which is done on the server itself and signs the owner in.</summary>
    internal const string InsecureEnableMessage =
        "This page was opened over plain HTTP by a name other than localhost, so the browser cannot keep the owner's sign-in. " +
        "Open it as localhost on the AKML server, or by its HTTPS address, then turn on Team mode.";

    public Task<bool> CanSignInHereAsync() => _userData.CanKeepSignInAsync();

    public bool IsTeamOn => _bridge.TeamMode == TeamStates.On;

    public bool IsTeamKnown => IsTeamOn || _manifestTeamMode || (BridgeIsOnStartUpEngine && _userData.Current?.TeamMode == true);

    public bool IsSupported => _bridge.Advertises("team.v1");

    public AccountDto? Account => IsTeamOn ? _refreshed ?? _bridge.Account : null;

    public bool CanManageTeamHere => _bridge.CanManageTeamHere;

    public string? SignInReason =>
        _bridge.State == BridgeState.SignInRequired
            ? (_noticeReason ?? (_bridge.LastHandshake?.ErrorMessage is { } m && m != "Sign in to continue." ? m : null))
            : _noticeReason;

    public bool ShowFirstSignInNotice => IsTeamOn && Account != null && _userData.Current?.FirstSignInNotice == true;

    public bool HasPermission(string permission) => Account?.Permissions.Contains(permission, StringComparer.Ordinal) == true;

    public bool IsAdministrator => IsTeamOn && TeamPermissions.Administration.Any(HasPermission);

    public async Task InitializeAsync()
    {
        if (_pageEngine == null) return;
        try
        {
            var page = await _pageEngine.GetAsync().ConfigureAwait(false);
            _manifestTeamMode = page.TeamMode;
        }
        catch (Exception)
        {
            _manifestTeamMode = false;
        }
        Changed?.Invoke();
    }

    public async Task<SignInAttempt> SignInAsync(string username, string password)
    {
        if (!await _userData.CanKeepSignInAsync().ConfigureAwait(false)) return new SignInAttempt(false, InsecureSignInMessage);

        SignInResponse reply;
        try
        {
            reply = await _bridge.SendAsync<SignInRequest, SignInResponse>(MessageTypes.SignInRequest,
                new SignInRequest { Username = username?.Trim() ?? string.Empty, Password = password ?? string.Empty, BrowserLabel = "Web edition" },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return new SignInAttempt(false, "Can't reach the AKML server. Try again when it's available.");
        }

        if (reply == null || reply.Status != SignInStatus.Ok || reply.SessionToken == null || reply.Account == null)
            return new SignInAttempt(false, reply?.Message ?? "The username or password is not correct, or the account cannot sign in now.");

        var engineId = await AdoptConnectedEngineAsync().ConfigureAwait(false);
        if (engineId != null)
        {
            await _userData.SaveSignInAsync(engineId, reply.Account.UserId, reply.Account.Username, reply.SessionToken).ConfigureAwait(false);
            if (reply.Account.IsFirstSignIn) await _userData.SetFirstSignInNoticeAsync(engineId, true).ConfigureAwait(false);
        }
        Reload();
        return new SignInAttempt(true, null);
    }

    public async Task<PasswordChangeResponse> ChangePasswordAsync(string currentPassword, string newPassword)
    {
        try
        {
            var reply = await _bridge.SendAsync<PasswordChangeRequest, PasswordChangeResponse>(MessageTypes.PasswordChangeRequest,
                new PasswordChangeRequest { CurrentPassword = currentPassword, NewPassword = newPassword }, CancellationToken.None).ConfigureAwait(false);
            if (reply?.Ok == true) await RefreshAsync().ConfigureAwait(false);
            return reply ?? new PasswordChangeResponse { Ok = false, Message = "The engine did not answer." };
        }
        catch (EngineRefusedException ex)
        {
            return new PasswordChangeResponse { Ok = false, Message = ex.Message, Problems = new[] { ex.Message } };
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return new PasswordChangeResponse { Ok = false, Message = "Can't reach the AKML server.", Problems = new[] { "Can't reach the AKML server." } };
        }
    }

    public async Task SignOutAsync(bool everywhere = false, bool removeData = false)
    {
        try
        {
            if (_bridge.State == BridgeState.Open)
                await _bridge.SendAsync<SignOutRequest, SignOutResponse>(MessageTypes.SignOutRequest, new SignOutRequest { Everywhere = everywhere },
                    CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // Signed out here whatever the engine says; the token is forgotten below.
        }

        var engineId = await EngineIdAsync().ConfigureAwait(false);
        await _userData.ClearSignInAsync(engineId).ConfigureAwait(false);
        if (removeData) await _userData.RemoveThisBrowsersDataAsync().ConfigureAwait(false);
        Reload();
    }

    public async Task<TeamEnableResponse> EnableTeamModeAsync(TeamEnableRequest request)
    {
        if (!await _userData.CanKeepSignInAsync().ConfigureAwait(false))
            return new TeamEnableResponse { Ok = false, Message = InsecureEnableMessage, Problems = new[] { InsecureEnableMessage } };

        TeamEnableResponse reply;
        try
        {
            reply = await _bridge.SendAsync<TeamEnableRequest, TeamEnableResponse>(MessageTypes.TeamEnableRequest, request, CancellationToken.None)
                .ConfigureAwait(false) ?? new TeamEnableResponse { Ok = false, Message = "The engine did not answer." };
        }
        catch (EngineRefusedException ex)
        {
            return new TeamEnableResponse { Ok = false, Message = ex.Message, Problems = new[] { ex.Message } };
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return new TeamEnableResponse { Ok = false, Message = "Can't reach the AKML server.", Problems = new[] { "Can't reach the AKML server." } };
        }
        if (!reply.Ok || reply.SessionToken == null || reply.Account == null) return reply;

        var engineId = await AdoptConnectedEngineAsync().ConfigureAwait(false);
        if (engineId != null)
            await _userData.SaveSignInAsync(engineId, reply.Account.UserId, reply.Account.Username, reply.SessionToken).ConfigureAwait(false);
        Reload();
        return reply;
    }

    public async Task DismissFirstSignInNoticeAsync()
    {
        var engineId = await EngineIdAsync().ConfigureAwait(false);
        if (engineId != null) await _userData.SetFirstSignInNoticeAsync(engineId, false).ConfigureAwait(false);
        Changed?.Invoke();
    }

    public async Task RefreshAsync()
    {
        try
        {
            var reply = await _bridge.SendAsync<AccountGetRequest, AccountGetResponse>(MessageTypes.AccountGetRequest, new AccountGetRequest(),
                CancellationToken.None).ConfigureAwait(false);
            if (reply?.Ok == true && reply.Account != null) _refreshed = reply.Account;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // The account stays as the handshake gave it; a closed session shows the sign-in page by itself.
        }
        Changed?.Invoke();
    }

    /// <summary>
    /// The engine this page talks to. Review R44: that is the bridge's, which Settings › Connections can point at another
    /// engine than the one that was active at start-up; before any connect it is the start-up engine.
    /// </summary>
    private async Task<string?> EngineIdAsync() =>
        _bridge.ConnectedEngine?.Id ?? _userData.ActiveEngineId ?? await _connections.GetActiveIdAsync().ConfigureAwait(false);

    /// <summary>
    /// Review R44: a sign-in belongs to the engine that answered it. That engine becomes the active one (and is saved when
    /// Settings › Connections had not stored it, as happens for an engine that answers "sign in required"), so the page that
    /// reloads next starts on it with this sign-in. Returns its record id.
    /// </summary>
    private async Task<string?> AdoptConnectedEngineAsync()
    {
        var engine = _bridge.ConnectedEngine;
        if (engine == null) return await EngineIdAsync().ConfigureAwait(false);
        if (await _connections.GetAsync(engine.Id).ConfigureAwait(false) == null) await _connections.AddAsync(engine).ConfigureAwait(false);
        if (!string.Equals(await _connections.GetActiveIdAsync().ConfigureAwait(false), engine.Id, StringComparison.Ordinal))
            await _connections.SetActiveIdAsync(engine.Id).ConfigureAwait(false);
        return engine.Id;
    }

    /// <summary>
    /// Review R44: the remembered record (<see cref="IBrowserUserData.Current"/>) is the start-up engine's. It says nothing
    /// about another engine the bridge was pointed at since.
    /// </summary>
    private bool BridgeIsOnStartUpEngine =>
        _bridge.ConnectedEngine is not { } engine || string.Equals(engine.Id, _userData.ActiveEngineId, StringComparison.Ordinal);

    private void Reload() => _nav.NavigateTo(_nav.Uri, forceLoad: true);

    private void OnBridgeStateChanged(BridgeState state)
    {
        if (state == BridgeState.Open)
        {
            _refreshed = null;
            // Team mode was turned off (in the browser elsewhere, or by the support tool) while this page was open: the
            // reconnected bridge says so. Forget the sign-in and reload, so the page uses the browser's shared data again.
            // Only the page's own engine can say so (review R44): another engine's state is not this record's.
            if (BridgeIsOnStartUpEngine && _bridge.TeamMode is { } mode && mode != TeamStates.On && _userData.Current?.TeamMode == true)
                _ = LeaveTeamModeAsync();
        }
        Changed?.Invoke();
    }

    private async Task LeaveTeamModeAsync()
    {
        try
        {
            var engineId = await EngineIdAsync().ConfigureAwait(false);
            if (engineId != null)
            {
                await _userData.RememberTeamModeAsync(engineId, false).ConfigureAwait(false);
                await _userData.ClearSignInAsync(engineId).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // The next start reads the engine's state again in any case.
        }
        Reload();
    }

    private void OnNotification(RpcMessage message)
    {
        if (message.MessageType != MessageTypes.AccountNotice || message.Payload == null) return;
        AccountNoticeMessage notice;
        try { notice = MessagePackSerializer.Deserialize<AccountNoticeMessage>(message.Payload); }
        catch (MessagePackSerializationException) { return; }

        switch (notice.Kind)
        {
            case AccountNoticeKinds.PermissionsChanged:
                _ = RefreshAsync();
                break;
            case AccountNoticeKinds.SessionEnding:
                _noticeReason = notice.Text;
                Changed?.Invoke();
                break;
        }
    }

    public void Dispose()
    {
        _bridge.StateChanged -= OnBridgeStateChanged;
        _bridge.NotificationReceived -= OnNotification;
    }
}
