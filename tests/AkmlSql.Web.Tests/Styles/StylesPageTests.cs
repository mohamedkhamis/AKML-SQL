using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Formatting.SqlPrompt;
using StylesPage = AkmlSql.Web.Pages.Styles;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Styles;

/// <summary>
/// The Format styles page as a user drives it: pick a style, open an option page, change an
/// option — the preview changes and says so — save, and the change is still there next time.
/// </summary>
public sealed class StylesPageTests : BunitContext
{
    /// <summary>The store, with saves that wait for <see cref="Go"/>.</summary>
    public class HeldSaves : System.Reflection.DispatchProxy
    {
        private IProfileStore _inner = null!;
        public TaskCompletionSource Go { get; } = new();
        public int Count { get; private set; }
        public IProfileStore Store => (IProfileStore)(object)this;

        public static HeldSaves Around(IProfileStore inner)
        {
            var proxy = (HeldSaves)(object)Create<IProfileStore, HeldSaves>();
            proxy._inner = inner;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name != nameof(IProfileStore.SaveDocumentAsync)) return method.Invoke(_inner, args);
            Count++;
            return SaveAsync((string?)args![0], (SqlPromptStyleDocument)args[1]!);
        }

        private async Task<ProfileRecord> SaveAsync(string? id, SqlPromptStyleDocument document)
        {
            await Go.Task;
            return await _inner.SaveDocumentAsync(id, document);
        }
    }

    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly ProfileStore _store;
    private const string Defaults = "SQL Prompt defaults";

    public StylesPageTests()
    {
        _store = new ProfileStore(_db);
        // A style at SQL Prompt's defaults, so each test starts from SQL Prompt's own baseline.
        _store.SaveDocumentAsync(null, SqlPromptStyleDocument.CreateDefault(Defaults)).GetAwaiter().GetResult();
        Services.AddSingleton<IProfileStore>(_store);
        Services.AddSingleton<IFormatterService>(new FormatterService());
        Services.AddSingleton<IDialogService>(new FakeDialogService());   // spec 041: the page asks in the app
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    private IRenderedComponent<StylesPage> Open(string style)
    {
        var page = Render<StylesPage>();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=style-row]")));
        page.FindAll("[data-testid=style-row]").First(b => b.GetAttribute("data-style") == style).Click();
        page.WaitForAssertion(() => Assert.Equal(style, page.Find("[data-testid=style-name]").TextContent));
        return page;
    }

    private static string Preview(IRenderedComponent<StylesPage> page) => page.Find("[data-testid=preview]").TextContent;

    [Fact]
    public void Shows_sql_prompts_four_categories_and_fourteen_pages()
    {
        var page = Open("Khamis Style");
        foreach (var section in SqlPromptOptionCatalog.Sections)
            Assert.NotNull(page.Find($"[data-testid=page-{section.Id}]"));
        // (spec 041 T203: the shared page-header / page-title / page-actions ids are not option pages)
        Assert.Equal(14, page.FindAll("[data-testid^=page-]").Count(e => e.GetAttribute("data-testid") is not ("page-header" or "page-title" or "page-actions")));
    }

    [Fact]
    public void Every_page_shows_its_options_with_sql_prompts_names()
    {
        var page = Open("Khamis Style");
        foreach (var section in SqlPromptOptionCatalog.Sections)
        {
            page.Find($"[data-testid=page-{section.Id}]").Click();
            foreach (var option in section.Options)
                Assert.NotNull(page.Find($"[data-testid='option-{option.Path}']"));
        }
    }

    [Fact]
    public void Changing_an_option_changes_the_preview_and_marks_the_style_unsaved()
    {
        var page = Open(Defaults);
        page.Find("[data-testid=page-lists]").Click();
        var before = Preview(page);
        Assert.Empty(page.FindAll("[data-testid=style-dirty]"));

        page.Find("[data-testid='option-lists.placeCommasBeforeItems']").Change(true);

        var after = Preview(page);
        Assert.NotEqual(before, after);
        Assert.Contains(after.Replace("\r\n", "\n").Split('\n'), line => line.TrimStart().StartsWith(", c.CompanyName AS Company"));
        Assert.Matches(@"Preview updated · \d+ lines? changed", page.Find("[data-testid=preview-status]").TextContent);
        Assert.NotEmpty(page.FindAll("[data-testid=preview] .moved"));
        Assert.NotEmpty(page.FindAll("[data-testid=style-dirty]"));
    }

    [Fact]
    public void Every_choice_on_a_page_reaches_the_preview()
    {
        var page = Open(Defaults);
        page.Find("[data-testid=page-caseExpressions]").Click();
        var baseline = Preview(page);

        page.Find("[data-testid='option-caseExpressions.placeThenOnNewLine']").Change(true);
        var thenOnNewLine = Preview(page);
        Assert.NotEqual(baseline, thenOnNewLine);

        page.Find("[data-testid='option-caseExpressions.thenAlignment']").Change("toWhenExpression");
        Assert.NotEqual(thenOnNewLine, Preview(page));
    }

    [Fact]
    public async Task Saving_keeps_the_change_for_next_time()
    {
        var page = Open(Defaults);
        page.Find("[data-testid=page-casing]").Click();
        page.Find("[data-testid='option-casing.reservedKeywords']").Change("lowercase");
        page.Find("[data-testid=style-save]").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=style-dirty]")));
        Assert.Contains("Saved", page.Find("[data-testid=styles-status]").TextContent);

        var saved = (await _store.ListAsync()).Single(r => r.Name == Defaults);
        Assert.Equal("lowercase", (await _store.GetDocumentAsync(saved.Id))!.Get("casing.reservedKeywords"));

        // A fresh page (a reload) shows the saved value.
        var reopened = Open(Defaults);
        reopened.Find("[data-testid=page-casing]").Click();
        Assert.Equal("lowercase", reopened.Find("[data-testid='option-casing.reservedKeywords']").GetAttribute("value"));
    }

    /// <summary>UI test 2026-12-29, WD-1: a second press while the save runs saved again, and an option changed meanwhile was taken for saved.</summary>
    [Fact]
    public void A_running_save_ignores_a_second_press_and_keeps_what_changes_meanwhile()
    {
        var held = HeldSaves.Around(_store);
        Services.AddSingleton(held.Store);
        var page = Open(Defaults);
        page.Find("[data-testid=page-casing]").Click();
        page.Find("[data-testid='option-casing.reservedKeywords']").Change("lowercase");

        page.Find("[data-testid=style-save]").Click();
        Assert.Equal("true", page.Find("[data-testid=style-save]").GetAttribute("aria-disabled"));
        page.Find("[data-testid=style-save]").Click();
        page.Find("[data-testid=style-set-active]").Click();
        page.Find("[data-testid=style-delete]").Click();
        page.Find("[data-testid='option-casing.reservedKeywords']").Change("uppercase");
        held.Go.SetResult();

        page.WaitForAssertion(() => Assert.Contains("Saved", page.Find("[data-testid=styles-status]").TextContent));
        Assert.Equal(1, held.Count);
        Assert.NotEmpty(page.FindAll("[data-testid=style-set-active]"));
        Assert.NotEmpty(page.FindAll("[data-testid=style-dirty]"));   // "uppercase" is not stored
        Assert.Null(page.Find("[data-testid=style-save]").GetAttribute("aria-disabled"));
    }

    /// <summary>Discard read the stored style again while the save was on its way, and left the older one on the screen as if it were stored.</summary>
    [Fact]
    public async Task Discard_waits_for_a_running_save()
    {
        var held = HeldSaves.Around(_store);
        Services.AddSingleton(held.Store);
        var page = Open(Defaults);
        page.Find("[data-testid=page-casing]").Click();
        page.Find("[data-testid='option-casing.reservedKeywords']").Change("lowercase");
        page.Find("[data-testid=style-save]").Click();

        Assert.Equal("true", page.Find("[data-testid=style-discard]").GetAttribute("aria-disabled"));
        page.Find("[data-testid=style-discard]").Click();
        held.Go.SetResult();

        page.WaitForAssertion(() => Assert.Contains("Saved", page.Find("[data-testid=styles-status]").TextContent));
        Assert.Equal("lowercase", page.Find("[data-testid='option-casing.reservedKeywords']").GetAttribute("value"));
        Assert.Equal("lowercase", (await _store.GetDocumentAsync((await _store.ListAsync()).Single(s => s.Name == Defaults).Id))!.Get("casing.reservedKeywords"));
    }

    /// <summary>"Use in editor" saves first. Another style opened meanwhile is not the one that was meant.</summary>
    [Fact]
    public async Task Use_in_editor_does_not_take_the_style_that_was_opened_meanwhile()
    {
        var held = HeldSaves.Around(_store);
        Services.AddSingleton(held.Store);
        var page = Open(Defaults);
        var before = await _store.GetActiveIdAsync();
        page.Find("[data-testid=page-casing]").Click();
        page.Find("[data-testid='option-casing.reservedKeywords']").Change("lowercase");
        page.Find("[data-testid=style-set-active]").Click();
        page.FindAll("[data-testid=style-row]").First(b => b.GetAttribute("data-style") == "Collapsed").Click();
        page.WaitForAssertion(() => Assert.Equal("Collapsed", page.Find("[data-testid=style-name]").TextContent));

        held.Go.SetResult();

        page.WaitForAssertion(() => Assert.Contains("Saved", page.Find("[data-testid=styles-status]").TextContent));
        Assert.Equal(before, await _store.GetActiveIdAsync());
    }

    /// <summary>UI test 2026-12-29, WD-1: "Use in editor" goes with its press, and the second click of a double click opened Save as….</summary>
    [Fact]
    public void The_second_click_of_a_double_click_is_held_back_in_the_toolbar()
    {
        var ui = JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        Open(Defaults);
        Assert.IsType<Microsoft.AspNetCore.Components.ElementReference>(Assert.Single(ui.Invocations["holdSecondPress"]).Arguments[0]);
    }

    /// <summary>UI test 2026-12-29: each of these buttons goes away with its press, and the keyboard was on the page body.</summary>
    [Theory]
    [InlineData("style-discard")]
    [InlineData("style-set-active")]
    [InlineData("style-reset")]
    public void The_row_of_the_style_catches_the_focus_of_a_button_that_went(string button)
    {
        var ui = JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var page = Open(button == "style-reset" ? "Collapsed" : Defaults);
        page.Find("[data-testid=page-lists]").Click();
        page.Find("[data-testid='option-lists.alignAliases']").Change(true);
        if (button != "style-discard") page.Find("[data-testid=style-save]").Click();
        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll($"[data-testid={button}]")));
        Assert.Empty(ui.Invocations["focusIfLost"]);

        page.Find($"[data-testid={button}]").Click();

        page.WaitForAssertion(() => Assert.Equal(".akml-styles-row.selected", Assert.Single(ui.Invocations["focusIfLost"]).Arguments[1]));
        Assert.Empty(page.FindAll($"[data-testid={button}]"));
    }

    [Fact]
    public void The_box_of_an_option_catches_the_focus_of_its_reset_button()
    {
        var ui = JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var page = Open(Defaults);
        page.Find("[data-testid=page-lists]").Click();
        page.Find("[data-testid='option-lists.alignAliases']").Change(true);

        page.Find("[data-testid='reset-lists.alignAliases']").Click();

        var box = page.Find("[data-testid='option-lists.alignAliases']").Id;
        page.WaitForAssertion(() => Assert.Equal("#" + box, Assert.Single(ui.Invocations["focusIfLost"]).Arguments[1]));
        Assert.Empty(page.FindAll("[data-testid='reset-lists.alignAliases']"));
    }

    [Fact]
    public async Task Editing_a_built_in_saves_an_edited_copy_that_can_be_reset()
    {
        var page = Open("Collapsed");
        page.Find("[data-testid=page-lists]").Click();
        page.Find("[data-testid='option-lists.alignAliases']").Change(true);
        page.Find("[data-testid=style-save]").Click();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=style-reset]")));
        Assert.True((await _store.GetDocumentAsync("builtin.collapsed"))!.GetBool("lists.alignAliases"));
        Assert.True((await _store.GetAsync("builtin.collapsed"))!.IsCustomizedBuiltIn);
    }

    [Fact]
    public void Resetting_an_option_returns_it_to_sql_prompts_default()
    {
        var page = Open(Defaults);
        page.Find("[data-testid=page-whitespace]").Click();
        var original = Preview(page);
        page.Find("[data-testid='option-whitespace.numberOfSpacesInTabs']").Change("8");
        Assert.NotEqual(original, Preview(page));

        page.Find("[data-testid='reset-whitespace.numberOfSpacesInTabs']").Click();
        Assert.Equal(original, Preview(page));
        Assert.Empty(page.FindAll("[data-testid=style-dirty]"));
    }

    [Fact]
    public void A_gated_option_is_disabled_until_its_switch_is_on()
    {
        var page = Open(Defaults);
        page.Find("[data-testid=page-dml]").Click();
        var threshold = page.Find("[data-testid='option-dml.collapseStatementsShorterThan']");
        Assert.True(threshold.HasAttribute("disabled"));

        page.Find("[data-testid='option-dml.collapseShortStatements']").Change(true);
        Assert.False(page.Find("[data-testid='option-dml.collapseStatementsShorterThan']").HasAttribute("disabled"));
    }

    [Fact]
    public void Classic_styles_say_saving_makes_them_sql_prompt_styles()
    {
        var page = Open("Khamis Style");
        Assert.NotNull(page.Find("[data-testid=style-classic-notice]"));
    }

    [Fact]
    public void My_sql_previews_what_the_user_pastes()
    {
        var page = Open(Defaults);
        page.Find("[data-testid=preview-mysql]").Click();
        page.Find("[data-testid=preview-input]").Input("select a,b from t where x=1");
        page.WaitForAssertion(() => Assert.Contains("x = 1", Preview(page)), System.TimeSpan.FromSeconds(3));
    }

    [Fact]
    public void Use_in_editor_makes_the_style_active()
    {
        var page = Open("Collapsed");
        page.Find("[data-testid=style-set-active]").Click();
        page.WaitForAssertion(() => Assert.Equal("builtin.collapsed", _store.GetActiveIdAsync().Result));
    }

    [Fact]
    public void The_preview_tabs_are_the_shared_tab_strip_and_keep_their_ids()
    {
        // Spec 041 (T167, R58, FR-070): one tab strip everywhere — role tablist, aria-selected, arrow keys.
        var page = Open(Defaults);

        var list = page.Find(".akml-styles-preview [role=tablist]");
        Assert.Contains("akml-tablist", list.ClassName);
        Assert.Equal("true", page.Find("[data-testid=preview-sample]").GetAttribute("aria-selected"));
        Assert.Equal("false", page.Find("[data-testid=preview-mysql]").GetAttribute("aria-selected"));

        list.KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "ArrowRight" });

        page.WaitForAssertion(() => Assert.Equal("true", page.Find("[data-testid=preview-mysql]").GetAttribute("aria-selected")));
        Assert.NotNull(page.Find("[data-testid=preview-input]"));
    }

    // Spec 041 (T203, FR-085) — the one page header every page shares.
    private static void HasThePageHeader(AngleSharp.Dom.IParentNode page, string title)
    {
        var header = page.QuerySelector("[data-testid=page-header]")!;
        Assert.Contains("akml-page-header", header.ClassList);
        var h1 = header.QuerySelector("[data-testid=page-title]")!;
        Assert.Equal("H1", h1.TagName);
        Assert.Contains("akml-page-title", h1.ClassList);
        Assert.Equal(title, h1.TextContent.Trim());
        Assert.Contains("akml-page-actions", header.QuerySelector("[data-testid=page-actions]")!.ClassList);
    }

    [Fact]
    public void Format_styles_has_the_shared_page_header()
    {
        var page = Open("Khamis Style");

        HasThePageHeader(page.Find("[data-testid=styles-page]"), "Format styles");
        Assert.NotNull(page.Find("[data-testid=page-actions] [data-testid=style-new]"));
    }
}
