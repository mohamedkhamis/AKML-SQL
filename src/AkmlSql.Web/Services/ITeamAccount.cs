using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using MessagePack;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace AkmlSql.Web.Services;

/// <summary>The outcome of a sign-in attempt, as the sign-in page shows it.</summary>
/// <param name="NothingRefused">SI-16, FS-1: the server did not answer, or this browser could not keep the sign-in. Neither the
/// username nor the password was refused.</param>
public sealed record SignInAttempt(bool Ok, string? Message, bool NothingRefused = false);

/// <summary>UI test 2026-12-29, FS-2: what is known about a password change whose answer was lost with the connection.</summary>
public enum LostPasswordChange
{
    None,
    /// <summary>The server may have made it.</summary>
    Unknown,
    /// <summary>The change was due and no longer is.</summary>
    Made,
    /// <summary>The change was still due when the server was asked. A slow server may be making it all the same: Made can follow.</summary>
    StillDue,
}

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

    /// <summary>UI test 2026-12-29, SI-14: who was signed in last on this page or in this browser, to fill in; null when nobody is remembered.</summary>
    string? LastUsername => null;

    /// <summary>The first sign-in's notice is still to be shown once.</summary>
    bool ShowFirstSignInNotice { get; }

    bool HasPermission(string permission);

    /// <summary>Holds any administrator permission (data-model §1.4), so the Administration place is shown.</summary>
    bool IsAdministrator { get; }

    event Action? Changed;

    /// <summary>
    /// UI test 2026-12-29, CN-11: this page is about to be loaded again because the user signed in or out here (or turned Team mode
    /// on). They were asked before that; the browser must not hold the page back now.
    /// </summary>
    bool IsLeaving => false;

    Task InitializeAsync();

    /// <summary>
    /// Review R41: whether this page can keep a sign-in. False when it was opened over plain HTTP by a name other than
    /// localhost: <see cref="SignInAsync"/> then refuses before the password is sent, and the sign-in page says so first.
    /// </summary>
    Task<bool> CanSignInHereAsync() => Task.FromResult(true);

    Task<SignInAttempt> SignInAsync(string username, string password);

    /// <summary>
    /// UI test 2026-12-29, CD-2: who signed in to this page's server in another tab of this browser while this page asks for the
    /// sign-in; null when nobody did.
    /// </summary>
    Task<string?> SignedInElsewhereAsync() => Task.FromResult<string?>(null);

    /// <summary>CD-2: takes that sign-in for this tab too and loads the page again. False when it is gone meanwhile.</summary>
    Task<bool> ContinueElsewhereAsync() => Task.FromResult(false);

    /// <summary>CD-2: calls <paramref name="look"/> when <see cref="SignedInElsewhereAsync"/> may answer something else, until disposed.</summary>
    Task<IAsyncDisposable?> WatchSignInsAsync(Func<Task> look) => Task.FromResult<IAsyncDisposable?>(null);

    Task<PasswordChangeResponse> ChangePasswordAsync(string currentPassword, string newPassword);

    /// <summary>FS-2: the last change that got no answer. A change that was due is followed once the server is back: the account says
    /// when it is made.</summary>
    LostPasswordChange LostPasswordChange => LostPasswordChange.None;

    /// <summary>Signs out and loads the page again, whatever fails on the way (UI test 2026-12-29, FS-1).</summary>
    Task SignOutAsync(bool everywhere = false, bool removeData = false);

    /// <summary>
    /// UI test 2026-12-29, FS-1: data that was to be removed from this browser with a sign-out and that is, or may be, still here;
    /// null when there is none.
    /// </summary>
    Task<UnremovedData?> UnremovedDataAsync() => Task.FromResult<UnremovedData?>(null);

    /// <summary>FS-1: removes it now; true when it is gone.</summary>
    Task<bool> RemoveUnremovedDataAsync(UnremovedData data) => Task.FromResult(false);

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
    private readonly IUnappliedEdits? _edits;
    private readonly IEditorSessionStore? _sessions;
    private AccountDto? _refreshed;
    private string? _noticeReason;
    private bool _manifestTeamMode;

    /// <summary>The account this page was signed in with last, and on which engine.</summary>
    private (string? EngineId, string Username)? _lastAccount;

    /// <summary>The engine this page used last without Team mode.</summary>
    private string? _classicEngineId;

    public TeamAccount(IEngineBridge bridge, IBrowserUserData userData, IConnectionStore connections, NavigationManager nav,
        IPageEngine? pageEngine = null, IUnappliedEdits? edits = null, IEditorSessionStore? sessions = null)
    {
        _bridge = bridge;
        _userData = userData;
        _connections = connections;
        _nav = nav;
        _edits = edits;
        _sessions = sessions;
        _pageEngine = pageEngine;
        _bridge.StateChanged += OnBridgeStateChanged;
        _bridge.NotificationReceived += OnNotification;
        _bridge.PasswordChangeRequired += OnPasswordChangeRequired;
    }

    public event Action? Changed;

    public bool IsLeaving { get; private set; }

    private void Leave()
    {
        IsLeaving = true;
        Changed?.Invoke();
    }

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

    /// <summary>
    /// UI test 2026-12-29, SI-12: for a browser that was in use when Team mode went on. The engine only says "Sign in to
    /// continue.", and the person may never have had an account.
    /// </summary>
    internal const string TeamModeTurnedOnMessage =
        "Team mode was turned on for this AKML server, so you now sign in with an AKML account. " +
        "If you don't have one yet, ask your administrator for a username and password.";

    /// <summary>UI test 2026-12-29, SI-16: the connection was lost while the sign-in was on its way.</summary>
    internal const string NoAnswerMessage = "The AKML server did not answer, so you are not signed in. Press Sign in again when the server is back.";

    /// <summary>
    /// UI test 2026-12-29, FS-1: the server accepted the sign-in and this browser cannot store it. A page-only sign-in is no way
    /// out: the reload that opens the account's own data (research R19) would lose it.
    /// </summary>
    internal const string StorageFullMessage =
        "This browser's storage is full, so it cannot keep your sign-in, and you are not signed in. Free some space on this computer, or clear " +
        "this site's data in the browser's settings, then sign in again. Clearing it deletes the query tabs and AI agents kept in this browser.";

    internal const string NotStoredMessage =
        "This browser could not store your sign-in, so you are not signed in. Try again. If it happens again, clear this site's data in the " +
        "browser's settings. That deletes the query tabs and AI agents kept in this browser.";

    /// <summary>FS-1: data of this account was to be removed from this browser and is not gone yet, mostly because another window holds it.</summary>
    internal const string DataHeldMessage =
        "Your data in this browser is still being removed, so you are not signed in. Close the other AKML SQL tabs and windows of this " +
        "browser, then sign in again.";

    public Task<bool> CanSignInHereAsync() => _userData.CanKeepSignInAsync();

    public bool IsTeamOn => _bridge.TeamMode == TeamStates.On;

    public bool IsTeamKnown => IsTeamOn || (!EngineSaysOff && (_manifestTeamMode || (BridgeIsOnStartUpEngine && _userData.Current?.TeamMode == true)));

    /// <summary>
    /// UI test 2026-12-29, SI-23: what this page's engine answered last counts for more than the manifest and the remembered
    /// record. A browser that never had an engine starts on the page's own.
    /// </summary>
    private bool EngineSaysOff =>
        (BridgeIsOnStartUpEngine || _userData.ActiveEngineId == null) && _bridge.TeamMode is { } mode && mode != TeamStates.On;

    public bool IsSupported => _bridge.Advertises("team.v1");

    public AccountDto? Account => IsTeamOn ? _refreshed ?? _bridge.Account : null;

    public bool CanManageTeamHere => _bridge.CanManageTeamHere;

    public string? SignInReason =>
        _bridge.State == BridgeState.SignInRequired
            ? _noticeReason ?? (_endedHere ? null : Reason(_bridge.LastHandshake?.ErrorMessage)) ?? RememberedReason ?? (TeamModeWasTurnedOn ? TeamModeTurnedOnMessage : null)
            : _noticeReason;

    /// <summary>The engine's sentence, unless it only asks for the sign-in that the page asks for already.</summary>
    private static string? Reason(string? message) => string.IsNullOrWhiteSpace(message) || message == "Sign in to continue." ? null : message;

    /// <summary>UI test 2026-12-29, SI-13: the engine said why the session ended when this browser last asked, before this reload.</summary>
    private string? RememberedReason => BridgeIsOnStartUpEngine ? Reason(_userData.Current?.EndedReason) : null;

    /// <summary>
    /// This page used the engine without Team mode, or the browser remembers that it did. The record is read before
    /// auto-connect stores the answer that asks for the sign-in, and after it.
    /// </summary>
    private bool TeamModeWasTurnedOn =>
        (_classicEngineId != null && _classicEngineId == _bridge.ConnectedEngine?.Id)
        || (BridgeIsOnStartUpEngine && _userData.Current is { } record && (record.TeamModeTurnedOn || !record.TeamMode));

    public string? LastUsername =>
        _lastAccount is { } mine && mine.EngineId == _bridge.ConnectedEngine?.Id ? mine.Username
        : BridgeIsOnStartUpEngine ? _userData.Current?.Username : null;

    public bool ShowFirstSignInNotice => IsTeamOn && Account != null && _userData.Current is { FirstSignInNotice: true } record
        && record.UserId == Account.UserId;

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

    /// <summary>
    /// UI test 2026-12-29, SI-6: what the lists of sessions call this browser ("Edge on Windows"). The bridge's label also says
    /// the page's address, which is the same for everybody here.
    /// </summary>
    private string BrowserName => _bridge.BrowserLabel?.Split(" · ")[0] is { Length: > 0 } name ? name : "Web edition";

    public async Task<SignInAttempt> SignInAsync(string username, string password)
    {
        if (!await _userData.CanKeepSignInAsync().ConfigureAwait(false)) return new SignInAttempt(false, InsecureSignInMessage);

        SignInResponse reply;
        try
        {
            reply = await _bridge.SendAsync<SignInRequest, SignInResponse>(MessageTypes.SignInRequest,
                new SignInRequest { Username = username?.Trim() ?? string.Empty, Password = password ?? string.Empty, BrowserLabel = BrowserName },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (EngineRefusedException ex)
        {
            return new SignInAttempt(false, ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return new SignInAttempt(false, NoAnswerMessage, NothingRefused: true);
        }

        if (reply == null || reply.Status != SignInStatus.Ok || reply.SessionToken == null || reply.Account == null)
            return new SignInAttempt(false, reply?.Message ?? "The username or password is not correct, or the account cannot sign in now.");

        Leave();
        if (await KeepSignInAsync(reply.Account, reply.SessionToken, reply.Account.IsFirstSignIn).ConfigureAwait(false) is { } failure)
        {
            await NextLinkAsync().ConfigureAwait(false);
            IsLeaving = false;
            Changed?.Invoke();
            return new SignInAttempt(false, failure, NothingRefused: true);
        }
        Reload();
        return new SignInAttempt(true, null);
    }

    /// <summary>
    /// Stores a sign-in that the server just made, for the page that opens next; null when that worked. FS-1: when this browser cannot
    /// store it (its storage is full), or that page could not open the account's data, the answer says why, and the session, which no
    /// page could use, is ended at the server again.
    /// </summary>
    private async Task<string?> KeepSignInAsync(AccountDto account, string token, bool firstSignIn = false)
    {
        try
        {
            var engineId = await AdoptConnectedEngineAsync().ConfigureAwait(false);
            if (engineId == null) return null;
            if (!await _userData.FinishRemovalAsync(engineId, account.UserId).ConfigureAwait(false))
            {
                await EndSessionAsync().ConfigureAwait(false);
                return DataHeldMessage;
            }
            await _userData.SaveSignInAsync(engineId, account.UserId, account.Username, token, firstSignIn).ConfigureAwait(false);
            return null;
        }
        // A server this browser never met is stored first, and that refusal has words of its own, with the browser's inside (CA-4).
        catch (Exception ex) when ((ex as JSException ?? ex.InnerException) is JSException)
        {
            Console.WriteLine("[TeamAccount] could not store the sign-in: " + ex.Message);   // the error stream shows the red bar
            await EndSessionAsync().ConfigureAwait(false);
            return EditorSessionStore.FailureOf(ex as JSException ?? ex.InnerException!) == EditorStoreFailure.StorageFull ? StorageFullMessage : NotStoredMessage;
        }
    }

    /// <summary>How long <see cref="NextLinkAsync"/> waits; tests shorten it.</summary>
    internal TimeSpan NextLinkWindow { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>
    /// FS-1: the server closes the link of a session that ended, and the page has the next one a second later. The answer to the
    /// sign-in waits for it, so that the form does not say in between that the server is out of reach.
    /// </summary>
    private async Task NextLinkAsync()
    {
        var back = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Look(BridgeState state) { if (state == BridgeState.SignInRequired) back.TrySetResult(); }
        _bridge.StateChanged += Look;
        try { await Task.WhenAny(back.Task, Task.Delay(NextLinkWindow)).ConfigureAwait(false); }
        finally { _bridge.StateChanged -= Look; }
    }

    /// <summary>
    /// FS-1: this page ended its session itself. It has none again before it is loaded again, so what the server says about the end
    /// of one ("you signed out in another tab or browser") is no news here.
    /// </summary>
    private bool _endedHere;

    private async Task EndSessionAsync(bool everywhere = false)
    {
        _endedHere = true;
        try
        {
            await _bridge.SendAsync<SignOutRequest, SignOutResponse>(MessageTypes.SignOutRequest, new SignOutRequest { Everywhere = everywhere },
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // Signed out here whatever the engine says.
        }
    }

    public async Task<string?> SignedInElsewhereAsync() =>
        await EngineOfOtherTabsAsync().ConfigureAwait(false) is { } engineId ? await _userData.SignedInElsewhereAsync(engineId).ConfigureAwait(false) : null;

    public async Task<bool> ContinueElsewhereAsync()
    {
        if (await SignedInElsewhereAsync().ConfigureAwait(false) is not { } username) return false;
        Leave();
        try
        {
            // The other tab can be quicker than the delay with which the text of the query tabs is saved.
            if (_sessions != null) await _sessions.FlushAsync().ConfigureAwait(false);
            await _userData.UseSignInElsewhereAsync().ConfigureAwait(false);
        }
        catch
        {
            IsLeaving = false;   // the page stays, and asks for the sign-in again
            Changed?.Invoke();
            throw;
        }
        // AD-42: what the address says is for the person who was here.
        Reload(withoutQuery: LastUsername is { } last && !string.Equals(last, username, StringComparison.OrdinalIgnoreCase));
        return true;
    }

    public Task<IAsyncDisposable?> WatchSignInsAsync(Func<Task> look) => _userData.WatchSignInsAsync(look);

    /// <summary>
    /// The record the next start of this page uses, when it is of the engine that asks for the sign-in here. Two pages that
    /// found the server by themselves have each a record of it, so the address counts, not the id.
    /// </summary>
    private async Task<string?> EngineOfOtherTabsAsync()
    {
        // The sign-in page shows for a moment while this page signs out: another tab's sign-in must not take that back.
        if (IsLeaving || _bridge.State != BridgeState.SignInRequired || _bridge.ConnectedEngine is not { } mine) return null;
        if (await _connections.GetActiveIdAsync().ConfigureAwait(false) is not { } id) return null;
        if (id == mine.Id) return id;
        return await _connections.GetAsync(id).ConfigureAwait(false) is { } active && active.Port == mine.Port
            && string.Equals(active.Host, mine.Host, StringComparison.OrdinalIgnoreCase) ? id : null;
    }

    public LostPasswordChange LostPasswordChange { get; private set; }
    private bool _lostWhileDue;

    /// <summary>How long <see cref="LookAgainAsync"/> gives the server; tests shorten it.</summary>
    internal TimeSpan SecondLook { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>FS-2: a due change that got no answer and is not known to be made.</summary>
    private bool DueChangeIsOpen => _lostWhileDue && LostPasswordChange is LostPasswordChange.Unknown or LostPasswordChange.StillDue;

    /// <summary>What an account that was just read says about that change. "Still due" is no answer: the server may be at it.</summary>
    private void SettleLostChange(AccountDto account)
    {
        if (DueChangeIsOpen && !account.MustChangePassword) LostPasswordChange = LostPasswordChange.Made;
    }

    /// <summary>
    /// FS-2: the page can be back before a slow server has made the change. It asks once more after a while, and then says what to do.
    /// A change that is made later still is told by the server, which notifies everybody who is signed in as this person.
    /// </summary>
    private async Task LookAgainAsync()
    {
        await Task.Delay(SecondLook).ConfigureAwait(false);
        if (_bridge.State != BridgeState.Open || !DueChangeIsOpen || !await ReadAccountAsync().ConfigureAwait(false)) return;
        if (LostPasswordChange == LostPasswordChange.Unknown && Account?.MustChangePassword == true) LostPasswordChange = LostPasswordChange.StillDue;
        Changed?.Invoke();
    }

    public async Task<PasswordChangeResponse> ChangePasswordAsync(string currentPassword, string newPassword)
    {
        // FS-2: made meanwhile, the old password is a wrong one, which counts towards the lock of the account.
        if (DueChangeIsOpen)
        {
            await RefreshAsync().ConfigureAwait(false);
            if (LostPasswordChange == LostPasswordChange.Made) return new PasswordChangeResponse { Ok = true };
        }
        var sent = _bridge.State == BridgeState.Open;
        var due = Account?.MustChangePassword == true;
        PasswordChangeResponse Lost()
        {
            LostPasswordChange = LostPasswordChange.Unknown;
            _lostWhileDue = due;
            return new PasswordChangeResponse { Ok = false, Message = LostAnswer.OfOwnPassword };
        }

        try
        {
            var reply = await _bridge.SendAsync<PasswordChangeRequest, PasswordChangeResponse>(MessageTypes.PasswordChangeRequest,
                new PasswordChangeRequest { CurrentPassword = currentPassword, NewPassword = newPassword }, CancellationToken.None).ConfigureAwait(false);
            if (reply == null) return Lost();
            if (reply.CurrentPasswordRefused && DueChangeIsOpen)
            {
                await RefreshAsync().ConfigureAwait(false);   // it may have been made while this one was on its way
                if (LostPasswordChange == LostPasswordChange.Made) return new PasswordChangeResponse { Ok = true };
            }
            if (reply.CurrentPasswordRefused && LostPasswordChange == LostPasswordChange.Unknown)
            {
                // The old password is refused, which is what happens when the change without an answer was made.
                reply.Problems = (reply.Problems.Length > 0 ? reply.Problems : new[] { reply.Message ?? "The password was not changed." })
                    .Append(LostAnswer.OwnPasswordBefore).ToArray();
                return reply;
            }
            LostPasswordChange = LostPasswordChange.None;   // the server took the password that was typed: it is the one that counts
            if (reply.Ok) await RefreshAsync().ConfigureAwait(false);
            return reply;
        }
        catch (EngineRefusedException ex)
        {
            return new PasswordChangeResponse { Ok = false, Message = ex.Message };
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return sent && !LostAnswer.NeverSent(ex) ? Lost() : new PasswordChangeResponse { Ok = false, Message = "Can't reach the AKML server." };
        }
    }

    public async Task SignOutAsync(bool everywhere = false, bool removeData = false)
    {
        Leave();
        if (_bridge.State == BridgeState.Open) await EndSessionAsync(everywhere).ConfigureAwait(false);
        // UI test 2026-12-29, FS-1: a full browser failed the first of these, and the data that was to be removed stayed behind a page
        // that no longer worked. Each on its own now, the data first: that frees the space the other one needs.
        if (removeData) await TryAsync(_userData.RemoveThisBrowsersDataAsync).ConfigureAwait(false);
        await TryAsync(async () => await _userData.ClearSignInAsync(await EngineIdAsync().ConfigureAwait(false)).ConfigureAwait(false)).ConfigureAwait(false);
        // UI test 2026-12-29, AD-42: what the address said (the text of a filter, a person under review) is not for whoever signs
        // in next. A session that ends by itself keeps it: the same person comes back to the same page.
        Reload(withoutQuery: true);
    }

    /// <summary>FS-1: one step of leaving. What this browser cannot do does not keep the next one, or the reload, from happening.</summary>
    private static async Task<bool> TryAsync(Func<Task> step)
    {
        try
        {
            await step().ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine("[TeamAccount] a step of signing out failed: " + ex.Message);
            return false;
        }
    }

    public Task<UnremovedData?> UnremovedDataAsync() => _userData.UnremovedDataAsync();

    public Task<bool> RemoveUnremovedDataAsync(UnremovedData data) => _userData.RemoveUnremovedDataAsync(data);

    public async Task<TeamEnableResponse> EnableTeamModeAsync(TeamEnableRequest request)
    {
        if (!await _userData.CanKeepSignInAsync().ConfigureAwait(false))
            return new TeamEnableResponse { Ok = false, Message = InsecureEnableMessage, Problems = new[] { InsecureEnableMessage } };

        TeamEnableResponse reply;
        request.BrowserLabel ??= BrowserName;
        var sent = _bridge.State == BridgeState.Open;
        static TeamEnableResponse Refused(string message) => new() { Ok = false, Message = message, Problems = new[] { message } };
        try
        {
            reply = await _bridge.SendAsync<TeamEnableRequest, TeamEnableResponse>(MessageTypes.TeamEnableRequest, request, CancellationToken.None)
                .ConfigureAwait(false) ?? Refused(LostAnswer.OfTeamOn);
        }
        catch (EngineRefusedException ex)
        {
            return Refused(ex.Message);
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            return Refused(sent && !LostAnswer.NeverSent(ex) ? LostAnswer.OfTeamOn : "Can't reach the AKML server.");
        }
        if (!reply.Ok || reply.SessionToken == null || reply.Account == null) return reply;

        Leave();
        // FS-1: Team mode is on whether or not this browser can keep the owner's sign-in. When it cannot, the page that opens is the
        // sign-in page, which says that Team mode was turned on, and at the sign-in why it does not work here.
        await KeepSignInAsync(reply.Account, reply.SessionToken).ConfigureAwait(false);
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
        await ReadAccountAsync().ConfigureAwait(false);
        Changed?.Invoke();
    }

    private async Task<bool> ReadAccountAsync()
    {
        try
        {
            var reply = await _bridge.SendAsync<AccountGetRequest, AccountGetResponse>(MessageTypes.AccountGetRequest, new AccountGetRequest(),
                CancellationToken.None).ConfigureAwait(false);
            if (reply?.Ok != true || reply.Account == null) return false;
            _refreshed = reply.Account;
            SettleLostChange(reply.Account);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or OperationCanceledException)
        {
            // The account stays as the handshake gave it; a closed session shows the sign-in page by itself.
            return false;
        }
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

    private void Reload(bool withoutQuery = false)
    {
        // The session is over, or is another one now: a question about the grid's changes has no answer that keeps them
        // (UI test 2026-12-29, SI-1).
        _edits?.Leave();
        _nav.NavigateTo(withoutQuery ? _nav.Uri.Split('?')[0] : _nav.Uri, new NavigationOptions { ForceLoad = true, ReplaceHistoryEntry = withoutQuery });
    }

    private void OnBridgeStateChanged(BridgeState state)
    {
        if (state == BridgeState.Open)
        {
            _refreshed = null;
            if (Account is { } account)
            {
                _lastAccount = (_bridge.ConnectedEngine?.Id, account.Username);
                SettleLostChange(account);
                if (DueChangeIsOpen) _ = LookAgainAsync();
            }
            // Team mode was turned off (in the browser elsewhere, or by the support tool) while this page was open: the
            // reconnected bridge says so. Forget the sign-in and reload, so the page uses the browser's shared data again.
            // Only the page's own engine can say so (review R44): another engine's state is not this record's.
            if (BridgeIsOnStartUpEngine && _bridge.TeamMode is { } mode && mode != TeamStates.On && _userData.Current?.TeamMode == true)
                _ = LeaveTeamModeAsync();
            else if (_bridge.TeamMode is { } other && other != TeamStates.On)
                RememberClassic();
        }
        // SI-23: a server that is open to the network says it another way. Without Team mode it wants this browser to pair with
        // the PIN, so the bridge never opens, and the page used to say that the server cannot be reached.
        if (state == BridgeState.Failed && _bridge.LastHandshake?.Status is HandshakeStatus.PinRequired or HandshakeStatus.PinInvalid
            && EngineSaysOff && _userData.Current?.TeamMode == true)
            _ = LeaveTeamModeAsync();
        Changed?.Invoke();
    }

    private async void RememberClassic()
    {
        _classicEngineId = _bridge.ConnectedEngine?.Id;
        // Auto-connect stores this too; an engine connected from Settings › Connections is told here only.
        if (_classicEngineId is not { } id || (BridgeIsOnStartUpEngine && _userData.Current != null)) return;
        try { await _userData.RememberTeamModeAsync(id, false).ConfigureAwait(false); }
        catch (Exception) { /* the next handshake says it again */ }
    }

    private bool _leaving;

    private async Task LeaveTeamModeAsync()
    {
        if (_leaving) return;
        _leaving = true;
        // Read before the sign-out of this tab changes it.
        var usesAccountData = _userData.UserDatabase != null;
        var forgotten = await TryAsync(async () =>
        {
            if (await EngineIdAsync().ConfigureAwait(false) is { } id) await _userData.RememberTeamModeAsync(id, false).ConfigureAwait(false);
        }).ConfigureAwait(false);
        await TryAsync(async () => await _userData.ClearSignInAsync(await EngineIdAsync().ConfigureAwait(false)).ConfigureAwait(false)).ConfigureAwait(false);
        // FS-1: a browser that still remembers Team mode would find the same after every reload. The page uses the browser's shared data
        // already, so there is nothing to load again for.
        if (forgotten || usesAccountData) Reload();
    }

    private bool _askingAccount;

    /// <summary>AD-2: refused because a new password is due while this page knows of none: the page that asks for it comes now.</summary>
    private async void OnPasswordChangeRequired()
    {
        if (_askingAccount || Account?.MustChangePassword == true) return;
        _askingAccount = true;
        try { await RefreshAsync().ConfigureAwait(false); }
        finally { _askingAccount = false; }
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
            case AccountNoticeKinds.SessionEnding when !_endedHere:
                _noticeReason = notice.Text;
                Changed?.Invoke();
                break;
        }
    }

    public void Dispose()
    {
        _bridge.StateChanged -= OnBridgeStateChanged;
        _bridge.NotificationReceived -= OnNotification;
        _bridge.PasswordChangeRequired -= OnPasswordChangeRequired;
    }
}
