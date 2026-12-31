using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// UI test 2026-12-29, AD-2, SI-1: signing out with an unsaved snippet or style. The page's own question came after the session
/// was over, under the cover or behind the sign-in page, and the reload that ends the page waited for an answer that never came.
/// </summary>
public sealed class UnsavedLockTests
{
    [Fact]
    public async Task It_asks_until_the_session_is_over_and_then_lets_the_reload_through()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var edits = new UnappliedEdits();
        ctx.Services.AddSingleton<IUnappliedEdits>(edits);
        var nav = ctx.Services.GetRequiredService<NavigationManager>();
        var asked = 0;
        var cut = ctx.Render<UnsavedLock>(p => p.Add(x => x.OnBeforeInternalNavigation, context => { asked++; context.PreventNavigation(); }));
        var here = nav.Uri;

        await cut.InvokeAsync(() => nav.NavigateTo("history"));
        Assert.Equal((1, here), (asked, nav.Uri));

        await cut.InvokeAsync(edits.Leave);
        await cut.InvokeAsync(() => nav.NavigateTo("history"));
        Assert.Equal(1, asked);
        Assert.EndsWith("/history", nav.Uri);
    }
}
