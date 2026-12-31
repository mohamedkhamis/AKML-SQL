using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>UI test 2026-12-29, AD-50: the one state of a list that is read from the engine.</summary>
public sealed class ListStateTests : IDisposable
{
    private readonly BunitContext _ctx = new();

    public ListStateTests() => _ctx.JSInterop.Mode = JSRuntimeMode.Loose;

    public void Dispose() => _ctx.Dispose();

    private IRenderedComponent<ListState> Render(bool loaded, string? error, bool isEmpty, Func<Task>? retry = null) =>
        _ctx.Render<ListState>(p =>
        {
            p.Add(c => c.Loaded, loaded).Add(c => c.Error, error).Add(c => c.IsEmpty, isEmpty).Add(c => c.TestId, "things")
                .Add(c => c.Empty, "<p data-testid='nothing'>No things yet.</p>").AddChildContent("<ul data-testid='content'></ul>");
            if (retry != null) p.Add(c => c.OnRetry, EventCallback.Factory.Create(this, retry));
        });

    [Theory]
    [InlineData(false, null, true, "things-loading")]
    [InlineData(false, null, false, "things-loading")]
    [InlineData(false, "Can't reach the AKML server.", true, "things-error")]
    [InlineData(true, null, true, "nothing")]
    [InlineData(true, null, false, "content")]
    [InlineData(true, "Can't reach the AKML server.", true, "things-error")]
    [InlineData(true, "Can't reach the AKML server.", false, "things-error,content")]
    public void Only_a_good_answer_may_say_that_there_is_nothing(bool loaded, string? error, bool isEmpty, string shown)
    {
        var cut = Render(loaded, error, isEmpty);

        Assert.Equal(shown.Split(','), cut.FindAll("[data-testid]").Select(e => e.GetAttribute("data-testid")!));
    }

    [Fact]
    public void Try_again_keeps_its_place_while_it_runs_and_cannot_be_pressed_twice()
    {
        var answer = new TaskCompletionSource();
        var calls = 0;
        var cut = Render(false, "Can't reach the AKML server.", true, () => { calls++; return answer.Task; });

        cut.Find("[data-testid=things-retry]").Click();
        var busy = cut.Find("[data-testid=things-retry]");
        busy.Click();

        Assert.Equal(1, calls);
        Assert.Equal("true", busy.GetAttribute("aria-disabled"));
        Assert.False(busy.HasAttribute("disabled"));   // a disabled button would drop the focus
        Assert.Contains("Can't reach", cut.Find("[data-testid=things-error]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=things-loading]"));

        answer.SetResult();
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=things-retry]").HasAttribute("aria-disabled")));
    }

    /// <summary>CC-1: "Can't reach the AKML server." stayed on the page beside "Engine connected", until somebody pressed Try again.</summary>
    [Fact]
    public async Task A_list_that_could_not_be_read_is_read_again_when_the_connection_is_back()
    {
        var bridge = Bridge();
        var calls = 0;
        var cut = Render(false, "Can't reach the AKML server.", true, () => { calls++; return Task.CompletedTask; });

        foreach (var state in new[] { BridgeState.Reconnecting, BridgeState.Connecting })
        {
            await cut.InvokeAsync(() => bridge.SetState(state));
            Assert.Equal(0, calls);
        }
        await cut.InvokeAsync(() => bridge.SetState(BridgeState.Open));
        Assert.Equal(1, calls);

        // Still not read: again with the next connection, and never two reads at once.
        var answer = new TaskCompletionSource();
        cut.Render(p => p.Add(c => c.OnRetry, EventCallback.Factory.Create(this, () => { calls++; return answer.Task; })));
        await cut.InvokeAsync(() => { bridge.SetState(BridgeState.Open); bridge.SetState(BridgeState.Open); });
        Assert.Equal(2, calls);
        answer.SetResult();
        cut.WaitForAssertion(() => Assert.False(cut.Find("[data-testid=things-retry]").HasAttribute("aria-disabled")));

        cut.Render(p => p.Add(c => c.Error, (string?)null).Add(c => c.Loaded, true));
        await cut.InvokeAsync(() => bridge.SetState(BridgeState.Open));
        Assert.Equal(2, calls);   // it is read: what was typed or opened since stays
        await _ctx.DisposeComponentsAsync();
        bridge.SetState(BridgeState.Open);
    }

    /// <summary>CC-2: a change without an answer may have been made, so what is on screen is not certain any more.</summary>
    [Fact]
    public async Task A_list_that_may_be_out_of_date_is_read_again_without_an_error()
    {
        var bridge = Bridge();
        var answer = new TaskCompletionSource();
        var calls = 0;
        var cut = Render(true, null, false, () => { calls++; return answer.Task; });
        cut.Render(p => p.Add(c => c.Stale, true));

        await cut.InvokeAsync(() => bridge.SetState(BridgeState.Open));
        Assert.Equal(1, calls);
        Assert.Equal(new[] { "content" }, cut.FindAll("[data-testid]").Select(e => e.GetAttribute("data-testid")!));   // nothing to say meanwhile
        answer.SetResult();
    }

    /// <summary>The Try again button goes by itself: its focus goes to what was read, and focus that is somewhere else stays there.</summary>
    [Fact]
    public async Task Reading_again_by_itself_does_not_take_the_focus()
    {
        var bridge = Bridge();
        var module = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        module.Mode = JSRuntimeMode.Loose;
        IRenderedComponent<ListState>? cut = null;
        cut = Render(true, "Can't reach the AKML server.", false, () => { cut!.Render(p => p.Add(c => c.Error, (string?)null)); return Task.CompletedTask; });

        await cut.InvokeAsync(() => bridge.SetState(BridgeState.Open));

        cut.WaitForAssertion(() => Assert.Single(module.Invocations["focusElementIfLost"]));
        Assert.DoesNotContain(_ctx.JSInterop.Invocations, i => i.Identifier == "Blazor._internal.domWrapper.focus");
    }

    private FakeEngineBridge Bridge()
    {
        var bridge = new FakeEngineBridge();
        _ctx.Services.AddSingleton<IEngineBridge>(bridge);
        return bridge;
    }
}
