using AkmlSql.Web.Services;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using SnippetsPage = AkmlSql.Web.Pages.Snippets;

namespace AkmlSql.Web.Tests.Snippets;

/// <summary>
/// UI review 2026-12-03, PS14: a built-in's fields say "duplicate this snippet to edit it", so there is a Duplicate; a
/// shortcode is checked next to its field (required, one word), and a shortcode a built-in or another of your snippets
/// already uses is a warning (a user snippet replaces the built-in of its shortcode, ICompletionService), not a refusal.
/// Save is the page's primary button.
/// </summary>
public sealed class SnippetsReviewFixTests : BunitContext
{
    private readonly SnippetStore _store;

    public SnippetsReviewFixTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var adapter = new InMemoryIndexedDbAdapter();
        _store = new SnippetStore(adapter);
        Services.AddSingleton<ISnippetStore>(_store);
        Services.AddSingleton<IDiagnosticsRingBuffer>(new DiagnosticsRingBuffer(adapter));
        Services.AddSingleton<IDialogService>(new FakeDialogService { ConfirmAnswer = _ => true });
    }

    private IRenderedComponent<SnippetsPage> Open()
    {
        var page = Render<SnippetsPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=snippet-row]")));
        return page;
    }

    private sealed class SlowList : ISnippetStore
    {
        public TaskCompletionSource<IReadOnlyList<WebSnippet>> Answer { get; } = new();
        public Task<IReadOnlyList<WebSnippet>> ListAsync() => Answer.Task;
        public Task<IReadOnlyList<WebSnippet>> ListAsync(AkmlSql.Core.DatabaseKind kind) => Answer.Task;
        public Task<WebSnippet?> GetByIdAsync(string id) => Task.FromResult<WebSnippet?>(null);
        public Task<WebSnippet?> GetByShortcodeAsync(string shortcode) => Task.FromResult<WebSnippet?>(null);
        public Task<WebSnippet?> GetByShortcodeAsync(string shortcode, AkmlSql.Core.DatabaseKind kind) => Task.FromResult<WebSnippet?>(null);
        public Task SaveAsync(WebSnippet snippet) => Task.CompletedTask;
        public Task DeleteAsync(string id) => Task.CompletedTask;
        public event Action? Changed { add { } remove { } }
    }

    /// <summary>UI test 2026-12-29. RT-3: the empty form of New closed when the list came after it. RT-4: "Loading snippets…" stood in the
    /// list box, which holds options only.</summary>
    [Fact]
    public async Task A_form_opened_while_the_list_is_read_stays_open_when_it_comes()
    {
        var store = new SlowList();
        Services.AddSingleton<ISnippetStore>(store);
        var page = Render<SnippetsPage>();
        Assert.Equal("status", page.Find("[data-testid=snippet-loading]").GetAttribute("role"));
        Assert.Empty(page.Find("[data-testid=snippet-list]").Children);

        page.Find("[data-testid=snippet-new]").Click();
        Assert.Empty(page.FindAll("[data-testid=snippet-editor-empty]"));
        await page.InvokeAsync(() => store.Answer.SetResult(new[] { new WebSnippet { Metadata = new() { Id = "m1", Shortcode = "mine", Title = "Mine" } } }));

        page.WaitForElement("[data-shortcode=mine]");
        Assert.Empty(page.FindAll("[data-testid=snippet-loading]"));
        Assert.Equal("", page.Find("#akml-snippet-shortcode").GetAttribute("value") ?? "");
    }

    private static void SelectBuiltIn(IRenderedComponent<SnippetsPage> page, string shortcode) =>
        page.FindAll($"[data-testid=snippet-row][data-shortcode={shortcode}]")[0].Click();

    private async Task<int> PersonalCountAsync() => (await _store.ListAsync()).Count(s => !s.IsBuiltIn);

    [Fact]
    public async Task A_built_in_offers_Duplicate_which_opens_an_editable_copy_that_saves_as_your_own()
    {
        var page = Open();
        SelectBuiltIn(page, "ssf");
        Assert.Empty(page.FindAll("[data-testid=snippet-save]"));

        page.Find("[data-testid=snippet-duplicate]").Click();

        var shortcode = page.Find("#akml-snippet-shortcode");
        Assert.False(shortcode.HasAttribute("disabled"));
        Assert.Equal("ssf", shortcode.GetAttribute("value"));
        Assert.Contains("SELECT * FROM", page.Find("#akml-snippet-body").GetAttribute("value"));
        Assert.Contains("ssf", page.Find("#akml-snippet-shortcode").GetAttribute("value"));

        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("Saved", page.Find("[data-testid=snippet-status]").TextContent));
        Assert.Equal(1, await PersonalCountAsync());
        Assert.Contains((await _store.ListAsync()), s => s.IsBuiltIn && s.Metadata.Shortcode == "ssf");
    }

    [Fact]
    public async Task A_missing_shortcode_is_shown_at_the_field_and_marks_it_invalid()
    {
        var page = Open();
        page.Find("[data-testid=snippet-new]").Click();

        page.Find("[data-testid=snippet-save]").Click();

        var error = page.Find("[data-testid=snippet-shortcode-error]");
        Assert.Equal("A shortcode is required.", error.TextContent.Trim());
        var input = page.Find("#akml-snippet-shortcode");
        Assert.Equal("true", input.GetAttribute("aria-invalid"));
        Assert.Contains(error.Id!, input.GetAttribute("aria-describedby"));
        Assert.Equal(0, await PersonalCountAsync());
    }

    [Theory]
    [InlineData("has space!")]
    [InlineData("two words")]
    [InlineData("semi;colon")]
    [InlineData("sel-2")]      // the editor's word before the caret is [@#\w]+ (akml-editor.js wordBefore): '-' ends it
    [InlineData("café")]       // \w there is ASCII
    public async Task A_shortcode_that_cannot_be_typed_as_one_word_is_refused(string shortcode)
    {
        var page = Open();
        page.Find("[data-testid=snippet-new]").Click();
        page.Find("#akml-snippet-shortcode").Input(shortcode);

        page.Find("[data-testid=snippet-save]").Click();

        Assert.Contains("letters, digits and '_' only", page.Find("[data-testid=snippet-shortcode-error]").TextContent);
        Assert.Equal("true", page.Find("#akml-snippet-shortcode").GetAttribute("aria-invalid"));
        Assert.Equal(0, await PersonalCountAsync());
    }

    [Theory]
    [InlineData("my_snip")]
    [InlineData("Sel2")]
    public async Task A_one_word_shortcode_saves(string shortcode)
    {
        var page = Open();
        page.Find("[data-testid=snippet-new]").Click();
        page.Find("#akml-snippet-shortcode").Input(shortcode);

        page.Find("[data-testid=snippet-save]").Click();

        page.WaitForAssertion(() => Assert.Contains("Saved", page.Find("[data-testid=snippet-status]").TextContent));
        Assert.Empty(page.FindAll("[data-testid=snippet-shortcode-error]"));
        Assert.Equal(1, await PersonalCountAsync());
    }

    [Fact]
    public async Task A_built_ins_shortcode_is_a_warning_that_it_replaces_the_built_in_and_still_saves()
    {
        var page = Open();
        page.Find("[data-testid=snippet-new]").Click();
        page.Find("#akml-snippet-shortcode").Input("SSF");

        var warning = page.Find("[data-testid=snippet-shortcode-taken]");
        Assert.Equal("status", warning.GetAttribute("role"));
        Assert.Contains("replaces the built-in", warning.TextContent);
        Assert.Contains(warning.Id!, page.Find("#akml-snippet-shortcode").GetAttribute("aria-describedby"));
        Assert.NotEqual("true", page.Find("#akml-snippet-shortcode").GetAttribute("aria-invalid"));

        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("Saved", page.Find("[data-testid=snippet-status]").TextContent));
        Assert.Equal(1, await PersonalCountAsync());
    }

    [Fact]
    public void Another_of_your_snippets_with_the_shortcode_is_a_warning_but_the_snippet_itself_is_not()
    {
        var page = Open();
        page.Find("[data-testid=snippet-new]").Click();
        page.Find("#akml-snippet-shortcode").Input("mine1");
        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.Contains("Saved", page.Find("[data-testid=snippet-status]").TextContent));
        Assert.Empty(page.FindAll("[data-testid=snippet-shortcode-taken]"));   // the open snippet does not count against itself

        page.Find("[data-testid=snippet-new]").Click();
        page.Find("#akml-snippet-shortcode").Input("mine1");

        Assert.Contains("Another of your snippets", page.Find("[data-testid=snippet-shortcode-taken]").TextContent);
    }

    [Fact]
    public void Save_is_the_primary_button()
    {
        var page = Open();
        page.Find("[data-testid=snippet-new]").Click();

        Assert.Contains("akml-btn--primary", page.Find("[data-testid=snippet-save]").ClassList);
    }
}
