using System;
using System.Threading;
using System.Threading.Tasks;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, LN-2: a change whose answer takes longer than about a second says that it is on its way, where its result will
/// appear. The dialog closed as if it had worked, and nothing on the page said that the server had not answered yet. An answer that comes
/// at once shows nothing: a line that flashes by is no help.
/// </summary>
internal static class SlowAnswer
{
    public static readonly TimeSpan After = TimeSpan.FromSeconds(1);

    public static async Task SayAsync(Task answer, Action say) =>
        await SayAsync(DoneAsync(answer), say);

    private static async Task<bool> DoneAsync(Task answer)
    {
        await answer;
        return true;
    }

    /// <summary>The answer; <paramref name="say"/> runs once when it is not there after <see cref="After"/>.</summary>
    public static async Task<T> SayAsync<T>(Task<T> answer, Action say)
    {
        if (!answer.IsCompleted)
        {
            using var enough = new CancellationTokenSource();
            if (await Task.WhenAny(answer, Task.Delay(After, enough.Token)) != answer) say();
            else await enough.CancelAsync();
        }
        return await answer;
    }
}
