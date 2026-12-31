using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Library;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// UI test 2026-12-29, "Open saved query…" (Ctrl+K, Ctrl+O): Enter opens what was typed, never what the list showed before
/// (LQ-6), and only from the search box (LQ-7); the marked query stays in view (LQ-8); a list that is cut says so (LQ-13);
/// a row says which folder it is from (LQ-21).
/// </summary>
public sealed class LibraryOpenPickerTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeLibrary _library = new();
    private readonly BunitJSModuleInterop _ui;
    private readonly List<string> _opened = new();
    private int _closed;

    public LibraryOpenPickerTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ui = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
        _ui.Setup<bool>("stashFocus", _ => true).SetResult(true);
        _ctx.Services.AddSingleton<ILibraryService>(_library);
    }

    public void Dispose() => _ctx.Dispose();

    private static readonly DateTimeOffset Noon = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Three queries; "Scratch" is the most recently changed, so it leads the list that opens.</summary>
    private (QueryDto Products, QueryDto Prices, QueryDto Scratch) Three()
    {
        var products = _library.Add("Products list", "SELECT 1;");
        var prices = _library.Add("Product prices", "SELECT 2;");
        var scratch = _library.Add("Scratch", "SELECT 3;");
        (products.ModifiedUtc, prices.ModifiedUtc, scratch.ModifiedUtc) = (Noon.AddHours(-2), Noon.AddHours(-1), Noon);
        return (products, prices, scratch);
    }

    private IRenderedComponent<LibraryOpenPicker> Render() => _ctx.Render<LibraryOpenPicker>(p => p
        .Add(c => c.OnPick, (id, _) => { _opened.Add(id); return Task.FromResult(true); })
        .Add(c => c.OnClose, EventCallback.Factory.Create(this, () => _closed++)));

    private IRenderedComponent<LibraryOpenPicker> Open()
    {
        var picker = Render();
        picker.WaitForElement("[role=option]");
        return picker;
    }

    private static void Type(IRenderedComponent<LibraryOpenPicker> picker, string text) => picker.Find("[data-testid=library-open-search]").Input(text);

    private static void Press(IRenderedComponent<LibraryOpenPicker> picker, string key, bool repeat = false, bool composing = false) =>
        picker.Find("[data-testid=library-open-search]").KeyDown(new KeyboardEventArgs { Key = key, Repeat = repeat, IsComposing = composing });

    private static string? Marked(IRenderedComponent<LibraryOpenPicker> picker) =>
        picker.FindAll("[role=option][aria-selected=true]").SingleOrDefault()?.QuerySelector(".akml-picker-title")!.TextContent;

    private int Searches => _library.Sent<LibraryRequest>().Count(r => r.Action == LibraryReadActions.Search);

    // ── LQ-6: Enter and the words typed ─────────────────────────────────────────────────────────────────

    [Fact]
    public void Enter_right_after_the_last_letter_opens_what_was_typed()
    {
        var (products, _, _) = Three();
        var picker = Open();

        Type(picker, "Products list");
        Press(picker, "Enter");

        picker.WaitForAssertion(() => Assert.Equal(products.Id, Assert.Single(_opened)));
    }

    [Fact]
    public async Task Enter_while_the_search_is_on_its_way_waits_for_it_and_says_so()
    {
        var (products, _, _) = Three();
        var picker = Open();
        var gate = _library.Gate = new TaskCompletionSource();

        Type(picker, "Products list");
        await picker.WaitForAssertionAsync(() => Assert.Equal(1, Searches));   // the pause is over, the answer is not here
        Press(picker, "Enter");
        Press(picker, "Enter");

        Assert.Empty(_opened);
        picker.WaitForAssertion(() => Assert.Equal("Searching…", picker.Find("[data-testid=library-open-status]").TextContent.Trim()));
        Assert.Null(Marked(picker));   // nothing on the old list is what Enter opens

        gate.SetResult();
        picker.WaitForAssertion(() => Assert.Equal(products.Id, Assert.Single(_opened)));
        Assert.Equal(1, Searches);
    }

    [Fact]
    public void Enter_opens_nothing_when_nothing_matches()
    {
        Three();
        var picker = Open();

        Type(picker, "no such query");
        Press(picker, "Enter");

        picker.WaitForAssertion(() => Assert.Contains("No saved query matches", picker.Find("[data-testid=library-open-message]").TextContent));
        Press(picker, "Enter");
        Assert.Empty(_opened);
        Assert.Equal(0, _closed);
    }

    [Fact]
    public async Task Typing_on_after_Enter_takes_the_Enter_back()
    {
        Three();
        var picker = Open();
        var gate = _library.Gate = new TaskCompletionSource();
        Type(picker, "Prod");
        Press(picker, "Enter");
        Type(picker, "Product p");

        gate.SetResult();

        picker.WaitForAssertion(() => Assert.Equal("Product prices", Marked(picker)));
        await Task.Delay(50);
        Assert.Empty(_opened);
    }

    [Theory]
    [InlineData("library-open-cancel")]
    [InlineData("escape")]
    public async Task A_closed_picker_opens_nothing_when_the_search_is_answered(string how)
    {
        Three();
        var picker = Open();
        var gate = _library.Gate = new TaskCompletionSource();
        Type(picker, "Products list");
        Press(picker, "Enter");
        if (how == "escape") Press(picker, "Escape");
        else picker.Find($"[data-testid={how}]").Click();
        picker.WaitForAssertion(() => Assert.Equal(1, _closed));

        gate.SetResult();

        await Task.Delay(100);
        Assert.Equal(1, _closed);
        Assert.Empty(_opened);
    }

    /// <summary>Two match, so one step either way is the second. In the list on screen "up" is another query.</summary>
    [Theory]
    [InlineData("ArrowDown")]
    [InlineData("ArrowUp")]
    public void An_arrow_and_Enter_before_the_answer_open_the_match_next_to_the_first(string arrow)
    {
        Three();
        var picker = Open();

        Type(picker, "Product");
        Press(picker, arrow);
        Press(picker, "Enter");

        picker.WaitForAssertion(() => Assert.Equal("Product prices", _library.Queries.Single(q => q.Id == Assert.Single(_opened)).Name));
    }

    [Fact]
    public async Task The_list_that_opens_does_not_replace_a_search_answered_before_it()
    {
        var (products, _, _) = Three();
        var first = _library.Gate = new TaskCompletionSource();
        var picker = Render();
        Assert.Empty(picker.FindAll("[role=option]"));
        picker.WaitForAssertion(() => Assert.Equal("Loading…", picker.Find("[data-testid=library-open-status]").TextContent.Trim()));
        Press(picker, "Enter");   // nothing is named yet: nothing to open
        _library.Gate = null;
        Type(picker, "Products list");
        picker.WaitForAssertion(() => Assert.Equal("Products list", Marked(picker)));

        first.SetResult();

        await Task.Delay(50);
        Assert.Single(picker.FindAll("[role=option]"));
        // Its folders were still needed.
        picker.WaitForAssertion(() => Assert.Equal("My queries", picker.Find("[data-testid=library-open-folder]").TextContent.Trim()));
        Assert.Empty(_opened);
        Press(picker, "Enter");
        Assert.Equal(products.Id, Assert.Single(_opened));
    }

    [Fact]
    public void Enter_opens_once_and_not_while_a_word_is_composed()
    {
        var (_, _, scratch) = Three();
        var picker = Open();

        Press(picker, "Enter", composing: true);
        Press(picker, "Enter", repeat: true);
        Assert.Empty(_opened);

        Press(picker, "Enter");
        picker.Find("[role=option]").Click();
        Assert.Equal(scratch.Id, Assert.Single(_opened));
    }

    [Fact]
    public void After_a_failed_search_Enter_searches_again()
    {
        var (products, _, _) = Three();
        var picker = Open();
        _library.ReadAnswer = _ => new LibraryResponse { Ok = false, Message = "Can't reach the AKML server." };
        Type(picker, "Products list");
        Press(picker, "Enter");
        picker.WaitForAssertion(() => Assert.Equal("Can't reach the AKML server.", picker.Find("[data-testid=library-open-message]").TextContent));
        Assert.Empty(_opened);

        _library.ReadAnswer = null;
        Press(picker, "Enter");

        picker.WaitForAssertion(() => Assert.Equal(products.Id, Assert.Single(_opened)));
    }

    /// <summary>Until the box has the focus, what is typed goes into the query in the editor: the script module is the page's own, and
    /// only the call that remembers the editor comes first, whose answer is not waited for.</summary>
    [Fact]
    public async Task The_box_takes_the_focus_without_waiting_for_the_script_module()
    {
        Three();
        var module = await _ctx.JSInterop.JSRuntime.InvokeAsync<IJSObjectReference>("import", "./js/akml-ui.js");
        var slow = _ui.Setup<bool>("stashFocus", _ => true);   // never answered
        var before = _ctx.JSInterop.Invocations["import"].Count;

        var picker = _ctx.Render<LibraryOpenPicker>(p => p.Add(c => c.Ui, module));

        var box = picker.Find("[data-testid=library-open-search]").GetAttribute("blazor:elementReference");
        var focus = _ctx.JSInterop.Invocations.Single(i => i.Identifier.EndsWith(".focus", StringComparison.Ordinal));
        Assert.Equal(box, Assert.IsType<ElementReference>(focus.Arguments[0]).Id);
        Assert.Single(slow.Invocations);
        Assert.Equal(before, _ctx.JSInterop.Invocations["import"].Count);
    }

    // ── LQ-5: the keyboard stays inside and goes back ───────────────────────────────────────────────────

    [Theory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("scrim")]
    [InlineData("removed")]
    public async Task Closing_gives_the_focus_back_once(string how)
    {
        Three();
        var picker = Open();
        picker.WaitForAssertion(() => Assert.Single(_ui.Invocations["trapTab"]));
        var panel = picker.Find("[data-testid=library-open-picker]").GetAttribute("blazor:elementReference");
        Assert.Equal(panel, Assert.IsType<ElementReference>(_ui.Invocations["trapTab"][0].Arguments[0]).Id);
        Assert.Equal(panel, Assert.IsType<ElementReference>(Assert.Single(_ui.Invocations["stashFocus"]).Arguments[0]).Id);

        if (how == "cancel") picker.Find("[data-testid=library-open-cancel]").Click();
        else if (how == "escape") Press(picker, "Escape");
        else if (how == "scrim") picker.Find(".akml-scrim").Click();
        await _ctx.DisposeComponentsAsync();
        SpinWait.SpinUntil(() => _ui.Invocations["restoreFocus"].Count > 0, TimeSpan.FromSeconds(15));

        Assert.Equal(how == "removed" ? 0 : 1, _closed);
        Assert.Single(_ui.Invocations["restoreFocus"]);
    }

    /// <summary>Given back at once, the keyboard was in the tab before, and what was typed next went into that query.</summary>
    [Fact]
    public void The_picker_keeps_the_keyboard_until_the_query_is_open_and_says_so_when_that_takes_long()
    {
        Three();
        var page = _ctx.Render<PickerPage>(p => p.Add(c => c.OpenAsync, (id, _) => { _opened.Add(id); return _open.Task; }));
        page.WaitForElement("[role=option]");
        var box = page.Find("[data-testid=library-open-search]");
        page.WaitForAssertion(() => Assert.Single(_ui.Invocations["trapTab"]));

        box.KeyDown(new KeyboardEventArgs { Key = "Enter" });
        box.KeyDown(new KeyboardEventArgs { Key = "Enter" });

        page.WaitForAssertion(() => Assert.Equal("Opening…", page.Find("[data-testid=library-open-status]").TextContent.Trim()));
        Assert.Empty(_ui.Invocations["restoreFocus"]);
        Assert.Single(_opened);

        _open.SetResult(true);

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=dialog]")));
        Assert.Single(_ui.Invocations["restoreFocus"]);
        // In the query, wherever the list was opened from: a grid of the tab before is hidden now.
        Assert.Single(_ui.Invocations["focusSqlEditor"]);
    }

    /// <summary>"Opening…" stands beside a Cancel button: the query opened all the same, under what was typed by then.</summary>
    [Theory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("removed")]
    public async Task Closing_the_list_while_the_query_is_on_its_way_takes_the_pick_back(string how)
    {
        Three();
        CancellationToken token = default;
        var page = _ctx.Render<PickerPage>(p => p.Add(c => c.OpenAsync, (_, cancel) => { token = cancel; return _open.Task; }));
        page.WaitForElement("[role=option]").Click();
        page.WaitForAssertion(() => Assert.Equal("Opening…", page.Find("[data-testid=library-open-status]").TextContent.Trim()));
        Assert.False(token.IsCancellationRequested);

        if (how == "cancel") page.Find("[data-testid=library-open-cancel]").Click();
        else if (how == "escape") page.Find("[data-testid=library-open-search]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        else await page.InvokeAsync(() => page.Instance.Show(false));
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[role=dialog]")));
        page.WaitForAssertion(() => Assert.True(token.IsCancellationRequested));

        // A list opened by then is another one: the late end of the first pick does not close it.
        await page.InvokeAsync(() => page.Instance.Show(true));
        _open.SetResult(false);
        await Task.Delay(50);
        Assert.Single(page.FindAll("[role=dialog]"));
        Assert.Single(_ui.Invocations["restoreFocus"]);
    }

    /// <summary>A fresh page, or a tab that is hidden now: nothing can take the focus back, and what is typed went nowhere.</summary>
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    public void The_editor_has_the_keyboard_when_nothing_else_can_take_it_back(bool returned, int editor)
    {
        Three();
        _ui.Setup<bool>("restoreFocus").SetResult(returned);
        var picker = Open();
        picker.WaitForAssertion(() => Assert.Single(_ui.Invocations["trapTab"]));

        picker.Find("[data-testid=library-open-cancel]").Click();

        picker.WaitForAssertion(() => Assert.Equal(1, _closed));
        Assert.Equal(editor, _ui.Invocations["focusSqlEditor"].Count);
    }

    private readonly TaskCompletionSource<bool> _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>What the editor page does: the picker is there while the page shows it, and asks the page to take it away.</summary>
    private sealed class PickerPage : ComponentBase
    {
        private bool _shown = true;

        [Parameter] public Func<string, CancellationToken, Task<bool>> OpenAsync { get; set; } = default!;

        public void Show(bool shown) { _shown = shown; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (!_shown) return;
            builder.OpenComponent<LibraryOpenPicker>(0);
            builder.AddComponentParameter(1, nameof(LibraryOpenPicker.OnPick), OpenAsync);
            builder.AddComponentParameter(2, nameof(LibraryOpenPicker.OnClose), EventCallback.Factory.Create(this, () => _shown = false));
            builder.CloseComponent();
        }
    }

    // ── LQ-7: the keys of the search box are not those of the buttons ───────────────────────────────────

    [Fact]
    public void Enter_on_Cancel_opens_nothing()
    {
        Three();
        var picker = Open();

        picker.Find("[data-testid=library-open-cancel]").KeyDown(new KeyboardEventArgs { Key = "Enter" });   // the click that follows closes it

        Assert.Empty(_opened);
        picker.Find("[data-testid=library-open-cancel]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Equal(1, _closed);
    }

    // ── LQ-8: the marked query stays in view ────────────────────────────────────────────────────────────

    [Fact]
    public void Up_and_Down_bring_the_marked_query_into_view()
    {
        Three();
        var picker = Open();
        picker.WaitForAssertion(() => Assert.Single(_ui.Invocations["trapUpDown"]));

        Press(picker, "ArrowDown");
        picker.WaitForAssertion(() => Assert.Equal("library-open-item-1", _ui.Invocations["revealInList"][^1].Arguments[1]));
        Assert.Equal("library-open-item-1", picker.Find("[data-testid=library-open-search]").GetAttribute("aria-activedescendant"));

        Press(picker, "ArrowUp");
        Press(picker, "ArrowUp");   // from the first to the last
        picker.WaitForAssertion(() => Assert.Equal("library-open-item-2", _ui.Invocations["revealInList"][^1].Arguments[1]));
        Assert.Equal("Products list", Marked(picker));
    }

    // ── LQ-13: a list that is cut says so ───────────────────────────────────────────────────────────────

    [Fact]
    public void A_list_that_is_cut_says_how_many_there_are()
    {
        for (var i = 0; i < 60; i++) _library.Add($"Bulk query {i:000}", "SELECT 1;");
        _library.Add("Other", "SELECT 2;");
        var picker = Open();

        string Status() => picker.Find("[data-testid=library-open-status]").TextContent.Trim();
        Assert.Equal(50, picker.FindAll("[role=option]").Count);
        Assert.Equal("The 50 most recently changed of 61. Type to search them all.", Status());

        Type(picker, "bulk");
        picker.WaitForAssertion(() => Assert.Equal("First 50 of 60. Type more to narrow the list.", Status()));

        Type(picker, "bulk query 00");
        picker.WaitForAssertion(() => Assert.Equal(10, picker.FindAll("[role=option]").Count));
        Assert.Equal(string.Empty, Status());
    }

    // ── LQ-21: where a query is ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Two_queries_of_one_name_say_where_they_are()
    {
        var finance = _library.AddFolder("Finance");
        var closing = _library.AddFolder("Closing", finance.Id);
        _library.Folders.Add(new FolderDto { Id = "shared", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = FolderAccessLevels.View });
        var mine = _library.Add("Products list", "SELECT 1;", closing.Id);
        var theirs = _library.Add("Products list", "SELECT * FROM Products AS list;", "shared", database: "Northwind");
        mine.ModifiedUtc = theirs.ModifiedUtc = Noon;
        theirs.ModifiedBy = "Ana";
        var picker = Open();
        Type(picker, "products");
        picker.WaitForElement("[data-testid=library-open-excerpt]");

        string Folder(QueryDto q) => picker.Find($"[data-testid=library-open-item-{q.Id}] [data-testid=library-open-folder]").TextContent.Trim();
        Assert.Equal("My queries / Finance / Closing", Folder(mine));
        Assert.Equal("Team reports", Folder(theirs));
        var row = picker.Find($"[data-testid=library-open-item-{theirs.Id}]");
        Assert.Contains(LocalTime.Stamp(Noon) + " by Ana", row.TextContent);
        Assert.Contains("Northwind", row.TextContent);
        // An excerpt that only repeats the name says nothing.
        Assert.Empty(picker.FindAll($"[data-testid=library-open-item-{mine.Id}] [data-testid=library-open-excerpt]"));
        Assert.Equal("SELECT * FROM Products AS list;", row.QuerySelector("[data-testid=library-open-excerpt]")!.TextContent);
    }
}
