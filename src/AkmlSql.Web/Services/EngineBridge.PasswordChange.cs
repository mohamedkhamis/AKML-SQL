using System;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29 (AD-2): requests on their way when an administrator asks for a new password. The engine refuses them until
/// it is chosen, and the change-password page covers the workspace. A page that was loading took the refusal for its answer: under
/// "Your work on this page is kept" it stayed empty, or broken, after the change. So a request that is refused for this reason
/// waits for the change and is sent again; to the page it is an answer that took long.
/// </summary>
internal sealed partial class EngineBridge
{
    /// <summary>A guard that goes on refusing after the account says that nothing is due: then the refusal is the answer.</summary>
    private const int MostRepeats = 5;

    /// <summary>True when the change is done, false when the engine was left, cancelled when the session is over.</summary>
    private TaskCompletionSource<bool> _passwordChange = NewPasswordChange();

    public event Action? PasswordChangeRequired;

    private static TaskCompletionSource<bool> NewPasswordChange() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// A statement and the changes of a results grid never run by themselves minutes after they were asked for: their refusal is
    /// shown where the results are, and the user runs them again.
    /// </summary>
    private static bool MayWait(int requestMessageType) => requestMessageType is not
        (MessageTypes.ExecuteQuery or MessageTypes.ExecuteParse or MessageTypes.ExecuteCancel or MessageTypes.ApplyChanges);

    public Task<TResponse> SendAsync<TRequest, TResponse>(int requestMessageType, TRequest request, CancellationToken ct)
        where TRequest : class
        where TResponse : class =>
        SendAsync<TRequest, TResponse>(requestMessageType, request, Timeout.InfiniteTimeSpan, ct);

    public async Task<TResponse> SendAsync<TRequest, TResponse>(int requestMessageType, TRequest request, TimeSpan answerWithin, CancellationToken ct)
        where TRequest : class
        where TResponse : class
    {
        for (var repeats = 0; ; repeats++)
        {
            // Taken before the request goes: a change that is done before the refusal is read here counts too.
            var change = _passwordChange.Task;
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                if (answerWithin != Timeout.InfiniteTimeSpan) limit.CancelAfter(answerWithin);
                var answer = await SendOnceAsync<TRequest, TResponse>(requestMessageType, request, limit.Token).ConfigureAwait(false);
                if (answer is AccountGetResponse { Ok: true, Account.MustChangePassword: false }) EndPasswordWait(changed: true);
                return answer;
            }
            catch (EngineRefusedException ex) when (ex.Message == PasswordChangeTexts.Due)
            {
                PasswordChangeRequired?.Invoke();
                if (repeats == MostRepeats || !MayWait(requestMessageType) || !await change.WaitAsync(ct).ConfigureAwait(false)) throw;
            }
        }
    }

    /// <summary>
    /// A link drop keeps the requests waiting: the account of the next handshake says whether the change is still due. An attempt
    /// to reconnect that is lost before its handshake is "disconnected" for a moment too; the engine is left only when nobody dials
    /// it any more. The end of the session cancels them: the pages that asked are gone, and an error for them would be shown over
    /// the sign-in page.
    /// </summary>
    private void FollowPasswordWait(BridgeState state)
    {
        if (state == BridgeState.Open && Account?.MustChangePassword != true) EndPasswordWait(changed: true);
        else if (state == BridgeState.SignInRequired) NextPasswordWait().TrySetCanceled();
        else if (state == BridgeState.Disconnected && (_userDisconnectRequested || !IsReconnecting)) EndPasswordWait(changed: false);
    }

    private void EndPasswordWait(bool changed) => NextPasswordWait().TrySetResult(changed);

    private TaskCompletionSource<bool> NextPasswordWait() => Interlocked.Exchange(ref _passwordChange, NewPasswordChange());
}
