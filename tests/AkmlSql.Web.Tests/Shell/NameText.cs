using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// UI test 2026-12-29 (VA-2): a name typed by a person takes its direction from its own letters. In a left-to-right box a long
/// Arabic name lost its beginning to the ellipsis.
/// </summary>
internal static class NameText
{
    public const string Arabic = "تقرير المبيعات الشهري (2026) - Monthly sales";

    /// <summary>Every element whose own text holds <paramref name="name"/> has dir="auto", or is inside one that has it.</summary>
    public static void AssertFollowsItsOwnDirection<T>(IRenderedComponent<T> page, string name = Arabic) where T : IComponent
    {
        var holders = page.FindAll("*").Where(e =>
            e.LocalName != "style" && e.ChildNodes.OfType<IText>().Any(t => t.Data.Contains(name, StringComparison.Ordinal))).ToList();
        Assert.True(holders.Count > 0, $"“{name}” is not on the page.");
        var wrong = holders.Where(e => e.Closest("[dir=auto]") == null).Select(e => e.OuterHtml).ToList();
        Assert.True(wrong.Count == 0, "Without dir=\"auto\":\n" + string.Join("\n", wrong));
    }
}
