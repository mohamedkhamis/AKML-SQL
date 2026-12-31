using System.Reflection;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using StylesPage = AkmlSql.Web.Pages.Styles;

namespace AkmlSql.Web.Tests.Styles;

/// <summary>UI test 2026-12-29, AD-50: on a slow link Format styles showed its group headings with nothing under them, and asked
/// to select a style, before the list was there.</summary>
public sealed class StylesLoadingTests : BunitContext
{
    /// <summary>A profile store whose first list, and first opened style, wait for the test.</summary>
    public class SlowStore : DispatchProxy
    {
        internal IProfileStore Inner { get; set; } = default!;
        internal TaskCompletionSource List { get; } = new();
        internal TaskCompletionSource Style { get; } = new();

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            nameof(IProfileStore.ListAsync) => After(List, () => Inner.ListAsync()),
            nameof(IProfileStore.OpenAsync) => After(Style, () => Inner.OpenAsync((string)args![0]!)),
            _ => method.Invoke(Inner, args),
        };

        private static async Task<T> After<T>(TaskCompletionSource gate, Func<Task<T>> read)
        {
            await gate.Task;
            return await read();
        }
    }

    /// <summary>Only a limit: the page draws every option of the style, and one second was too short while other suites ran.</summary>
    private static readonly TimeSpan Patient = TimeSpan.FromSeconds(15);

    [Fact]
    public void The_page_says_loading_until_the_list_and_then_the_style_are_there()
    {
        var store = DispatchProxy.Create<IProfileStore, SlowStore>();
        var slow = (SlowStore)(object)store;
        slow.Inner = new ProfileStore(new InMemoryIndexedDbAdapter());
        Services.AddSingleton(store);
        Services.AddSingleton<IFormatterService>(new FormatterService());
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        JSInterop.Mode = JSRuntimeMode.Loose;

        var page = Render<StylesPage>();
        Assert.NotNull(page.Find("[data-testid=styles-list-loading]"));
        Assert.Empty(page.FindAll(".akml-styles-group"));
        Assert.DoesNotContain("Select a style", page.Markup);

        slow.List.SetResult();
        page.WaitForElement("[data-testid=style-row]", Patient);   // the list does not wait for the style
        Assert.Empty(page.FindAll("[data-testid=styles-list-loading]"));
        Assert.NotNull(page.Find("[data-testid=style-loading]"));
        Assert.DoesNotContain("Select a style", page.Markup);

        slow.Style.SetResult();
        page.WaitForElement("[data-testid=style-name]", Patient);
        Assert.Empty(page.FindAll("[data-testid=style-loading]"));
    }
}
