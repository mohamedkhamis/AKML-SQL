using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using Xunit;

namespace AkmlSql.Web.Tests.Editor;

/// <summary>
/// UI test 2026-12-29, CX-2 — "Surround selection with…" (Ctrl+K, Ctrl+S) by keyboard. Before, the list was clickable list items
/// only and the focus stayed in the editor, where what was typed replaced the selected SQL.
/// </summary>
public sealed class SurroundPickerTests : BunitContext
{
    private readonly BunitJSModuleInterop _ui;
    private readonly List<string> _events = new();
    private Func<Task<IReadOnlyList<WebSnippet>>> _load;

    public SurroundPickerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _ui = JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
        _ui.Setup<bool>("stashFocus", _ => true).SetResult(true);
        _ui.Setup<bool>("restoreFocus", _ => true).SetResult(true);
        _load = () => Task.FromResult<IReadOnlyList<WebSnippet>>(new[]
        {
            Snippet("be", "BEGIN…END block"), Snippet("iftest", "IF block"), Snippet("trycatch", "TRY…CATCH", "Errors of a block"), Snippet("tran", "Transaction with TRY"),
        });
    }

    private static WebSnippet Snippet(string code, string title, string? description = null) =>
        new() { Metadata = new() { Shortcode = code, Title = title, Description = description, SurroundsWith = true } };

    private IRenderedComponent<SurroundPicker> Open() => Render<SurroundPicker>(p => p
        .Add(c => c.Load, () => _load())
        .Add(c => c.OnPick, (WebSnippet s) => _events.Add("pick " + s.Metadata.Shortcode))
        .Add(c => c.OnClose, () => _events.Add("close")));

    private static void Type(IRenderedComponent<SurroundPicker> picker, string text) => picker.Find("[data-testid=surround-search]").Input(text);

    private static void Press(IRenderedComponent<SurroundPicker> picker, string key, bool repeat = false, bool composing = false) =>
        picker.Find("[data-testid=surround-search]").KeyDown(new KeyboardEventArgs { Key = key, Repeat = repeat, IsComposing = composing });

    private static string[] Codes(IRenderedComponent<SurroundPicker> picker) => picker.FindAll("[role=option] .akml-picker-code").Select(e => e.TextContent).ToArray();

    private static string Marked(IRenderedComponent<SurroundPicker> picker) =>
        picker.FindAll("[role=option][aria-selected=true]").Single().QuerySelector(".akml-picker-code")!.TextContent;

    private static string Message(IRenderedComponent<SurroundPicker> picker) => picker.Find("[data-testid=surround-message]").TextContent;

    [Fact]
    public void It_is_a_named_dialog_with_a_search_box_that_owns_the_list()
    {
        var picker = Open();

        var dialog = picker.Find("[role=dialog]");
        Assert.Equal("Surround selection with…", picker.Find("#" + dialog.GetAttribute("aria-labelledby")).TextContent);
        var box = picker.Find("[role=combobox]");
        Assert.Equal("Search snippets", box.GetAttribute("aria-label"));
        Assert.Equal("listbox", picker.Find("#" + box.GetAttribute("aria-controls")).GetAttribute("role"));
        Assert.Equal(picker.Find("[aria-selected=true]").Id, box.GetAttribute("aria-activedescendant"));
        Assert.Equal("", Message(picker));
    }

    [Fact]
    public void The_box_has_the_keyboard_before_the_snippets_are_read()
    {
        var reading = new TaskCompletionSource<IReadOnlyList<WebSnippet>>();
        var focusedFirst = false;
        _load = () => { focusedFirst = JSInterop.Invocations.Any(i => i.Identifier.EndsWith("focus", StringComparison.OrdinalIgnoreCase)); return reading.Task; };

        var picker = Open();

        Assert.True(focusedFirst);
        _ui.VerifyInvoke("stashFocus");
        _ui.VerifyInvoke("trapTab");
        picker.WaitForAssertion(() => Assert.Equal("Loading…", Message(picker)));
    }

    [Fact]
    public void Up_and_Down_move_the_mark_and_Enter_takes_it()
    {
        var picker = Open();
        Assert.Equal("be", Marked(picker));

        Press(picker, "ArrowDown");
        Assert.Equal("iftest", Marked(picker));
        Press(picker, "ArrowUp");
        Press(picker, "ArrowUp");
        Assert.Equal("tran", Marked(picker));

        Press(picker, "Enter");
        Assert.Equal(new[] { "close", "pick tran" }, _events);
        _ui.VerifyInvoke("restoreFocus");   // before the snippet is put in: the editor has the keyboard for its places to fill in
    }

    [Fact]
    public void Typing_searches_and_a_shortcode_comes_first()
    {
        var picker = Open();

        Type(picker, "tr");
        Assert.Equal(new[] { "trycatch", "tran" }, Codes(picker));
        Type(picker, "TRAN");
        Assert.Equal(new[] { "tran" }, Codes(picker));
        Type(picker, "block");
        Assert.Equal(new[] { "be", "iftest", "trycatch" }, Codes(picker));   // title or description

        Type(picker, "nothing like it");
        Assert.Empty(Codes(picker));
        Assert.Equal("No snippet matches “nothing like it”.", Message(picker));
        Press(picker, "Enter");
        Assert.Empty(_events);
    }

    [Fact]
    public void Enter_before_the_snippets_are_here_takes_the_first_match_then()
    {
        var reading = new TaskCompletionSource<IReadOnlyList<WebSnippet>>();
        var snippets = _load().Result;
        _load = () => reading.Task;
        var picker = Open();

        Type(picker, "try");
        Press(picker, "Enter");
        Assert.Empty(_events);

        reading.SetResult(snippets);
        picker.WaitForAssertion(() => Assert.Equal(new[] { "close", "pick trycatch" }, _events));
    }

    [Fact]
    public void A_held_Enter_and_the_Enter_of_an_IME_take_nothing()
    {
        var picker = Open();
        Press(picker, "Enter", repeat: true);
        Press(picker, "Enter", composing: true);
        Assert.Empty(_events);
    }

    [Fact]
    public void Escape_and_Cancel_close_it_and_give_the_focus_back()
    {
        var picker = Open();
        picker.Find("[role=dialog]").KeyDown("Escape");
        Assert.Equal(new[] { "close" }, _events);
        _ui.VerifyInvoke("restoreFocus");

        Open().Find("[data-testid=surround-cancel]").Click();
        Assert.Equal(new[] { "close", "close" }, _events);
    }

    [Fact]
    public void A_second_click_puts_the_snippet_in_once()
    {
        var picker = Open();
        picker.FindAll("[role=option]")[1].Click();
        picker.FindAll("[role=option]")[1].Click();
        Assert.Equal(new[] { "close", "pick iftest" }, _events);
    }

    [Fact]
    public void Snippets_that_cannot_be_read_are_said_in_the_dialog()
    {
        _load = () => Task.FromException<IReadOnlyList<WebSnippet>>(new InvalidOperationException("The engine is gone."));
        var picker = Open();
        Assert.Equal("The snippets could not be read. The engine is gone.", Message(picker));
        Press(picker, "Enter");
        Assert.Empty(_events);
    }

    [Fact]
    public void No_snippets_at_all_is_said()
    {
        _load = () => Task.FromResult<IReadOnlyList<WebSnippet>>(Array.Empty<WebSnippet>());
        Assert.Equal("No surround-with snippets available.", Message(Open()));
    }
}
