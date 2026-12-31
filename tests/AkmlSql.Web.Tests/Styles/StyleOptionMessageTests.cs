using System.Linq;
using AkmlSql.Formatting.SqlPrompt;
using StylesPage = AkmlSql.Web.Pages.Styles;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Styles;

/// <summary>
/// UI review 2026-12-03 (PS12): a number option that is cleared (or given text that is not a number) says in plain words
/// what it takes. Before, the status line showed the formatter's exception text: "'' is not a valid value for
/// whitespace.numberOfSpacesInTabs. Arg_ParamName_Name, value".
/// </summary>
public sealed class StyleOptionMessageTests : BunitContext
{
    private const string Defaults = "SQL Prompt defaults";

    public StyleOptionMessageTests()
    {
        var store = new ProfileStore(new InMemoryIndexedDbAdapter());
        store.SaveDocumentAsync(null, SqlPromptStyleDocument.CreateDefault(Defaults)).GetAwaiter().GetResult();
        Services.AddSingleton<IProfileStore>(store);
        Services.AddSingleton<IFormatterService>(new FormatterService());
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private IRenderedComponent<StylesPage> OpenWhitespace()
    {
        var page = Render<StylesPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=style-row]")));
        page.FindAll("[data-testid=style-row]").First(b => b.GetAttribute("data-style") == Defaults).Click();
        page.WaitForAssertion(() => Assert.Equal(Defaults, page.Find("[data-testid=style-name]").TextContent));
        page.Find("[data-testid=page-whitespace]").Click();
        return page;
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    public void A_number_option_that_is_not_a_number_says_what_it_takes(string typed)
    {
        var page = OpenWhitespace();

        page.Find("[data-testid='option-whitespace.numberOfSpacesInTabs']").Change(typed);

        var status = page.Find("[data-testid=styles-status]");
        Assert.Equal("Spaces per tab needs a whole number from 1 to 16.", status.TextContent.Trim());
        Assert.Contains("error", status.ClassList);
        Assert.DoesNotContain("Arg_", status.TextContent);
        Assert.DoesNotContain("whitespace.", status.TextContent);
        Assert.Empty(page.FindAll("[data-testid=style-dirty]"));
    }
}
