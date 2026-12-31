using AkmlSql.Web.Shared.Library;
using Bunit;
using Microsoft.JSInterop;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// UI test 2026-12-29, LE-6: the session ends while Save to Saved queries is open. The module that the host of the dialogs lent them
/// is gone before the dialog is, and giving the focus back through it showed "Something went wrong" under the sign-in form.
/// </summary>
public sealed class DialogFocusEndedSessionTests
{
    [Fact]
    public async Task A_dialog_that_outlives_the_module_it_was_lent_goes_without_an_error()
    {
        await using var ctx = new BunitContext();
        var module = new GoneModule();
        var focus = new DialogFocus(ctx.JSInterop.JSRuntime);
        await focus.OpenAsync(module, default, default, selectText: true);
        Assert.Contains("stashFocus", module.Calls);

        module.IsGone = true;
        await focus.DisposeAsync();

        Assert.DoesNotContain("restoreFocus", module.Calls);
    }

    /// <summary>A module that throws after it was disposed, as the one of the browser does.</summary>
    private sealed class GoneModule : IJSObjectReference
    {
        public bool IsGone { get; set; }
        public List<string> Calls { get; } = new();

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
        {
            ObjectDisposedException.ThrowIf(IsGone, this);
            Calls.Add(identifier);
            return ValueTask.FromResult(typeof(T) == typeof(bool) ? (T)(object)true : default(T)!);
        }

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<T>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
