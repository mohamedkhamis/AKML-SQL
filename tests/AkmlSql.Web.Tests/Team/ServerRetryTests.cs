using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>UI test 2026-12-29, CN-9 and SI-16: when the next try comes, and the button that makes it now.</summary>
public sealed class ServerRetryTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeEngineBridge _bridge = new();
    private readonly FakeEngineAutoConnect _auto = new();

    public ServerRetryTests()
    {
        _ctx.Services.AddSingleton<IEngineBridge>(_bridge);
        _ctx.Services.AddSingleton<IEngineAutoConnect>(_auto);
    }

    public void Dispose() => _ctx.Dispose();

    private static string When(IRenderedComponent<ServerRetry> cut) => cut.Find("[data-testid=server-retry-when]").TextContent;

    [Fact]
    public void After_a_link_drop_it_counts_down_to_the_bridges_next_attempt()
    {
        _auto.Fail(EngineConnectFailureKind.Unreachable, DateTimeOffset.UtcNow.AddSeconds(500));   // an old one says nothing now
        _bridge.SetReconnecting(true, DateTimeOffset.UtcNow.AddSeconds(20));

        var cut = _ctx.Render<ServerRetry>();

        Assert.Matches(@"^Next try in (19|20) s\.$", When(cut));
        _bridge.SetReconnecting(true, null);
        cut.WaitForAssertion(() => Assert.Equal("Trying now…", When(cut)));
    }

    [Fact]
    public void Before_the_first_connection_it_counts_down_to_auto_connects_next_attempt()
    {
        _auto.Fail(EngineConnectFailureKind.Unreachable, DateTimeOffset.UtcNow.AddSeconds(5));

        Assert.Matches(@"^Next try in [45] s\.$", When(_ctx.Render<ServerRetry>()));
    }

    [Fact]
    public void Try_now_tries_once_and_says_so()
    {
        _auto.Fail(EngineConnectFailureKind.Unreachable, DateTimeOffset.UtcNow.AddSeconds(40));
        var cut = _ctx.Render<ServerRetry>();

        cut.Find("[data-testid=server-retry-now]").Click();
        var button = cut.Find("[data-testid=server-retry-now]");
        button.Click();

        Assert.Equal(1, _auto.Retries);
        Assert.Equal("Trying now…", When(cut));
        Assert.Equal("true", button.GetAttribute("aria-disabled"));
        Assert.False(button.HasAttribute("disabled"), "the button keeps its focus");
        cut.WaitForAssertion(() => Assert.Matches(@"^Next try in \d+ s\.$", When(cut)), TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void The_seconds_are_no_announcement()
    {
        _auto.Fail(EngineConnectFailureKind.Unreachable, DateTimeOffset.UtcNow.AddSeconds(5));

        Assert.Empty(_ctx.Render<ServerRetry>().FindAll("[role=status], [role=alert], [aria-live]"));
    }
}
