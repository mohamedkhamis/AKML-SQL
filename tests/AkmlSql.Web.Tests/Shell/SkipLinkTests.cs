using AkmlSql.Web.Shared;
using Bunit;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>UI test 2026-12-29, CD-5: "Skip to content". Where the focus goes is akml-ui.js's (akml-ui.focus.test.mjs).</summary>
public sealed class SkipLinkTests
{
    [Fact]
    public void Skip_to_content_moves_the_focus_when_pressed_and_not_before()
    {
        using var ctx = new BunitContext();
        ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        ctx.JSInterop.SetupModule("./js/akml-ui.js").Mode = JSRuntimeMode.Loose;
        var cut = ctx.Render<SkipLink>();

        var skip = cut.Find("button[type=button][data-testid=skip-to-content]");
        Assert.Equal("Skip to content", skip.TextContent.Trim());
        Assert.Empty(ctx.JSInterop.Invocations["skipToContent"]);
        Assert.Single(ctx.JSInterop.Invocations["holdEnterRepeats"]);

        skip.Click();

        Assert.Single(ctx.JSInterop.Invocations["skipToContent"]);
    }
}
