using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>
/// Spec 041 (T022, research R7) — the one pointer-positioned, keyboard-operable menu: the grid's cell
/// and header menus and the editor's View menu. Items show their keys; a disabled item says why; a
/// submenu opens with Right and closes with Left or Escape.
/// </summary>
public sealed class ContextMenuTests : BunitContext
{
    private readonly List<string> _ran = new();
    private int _closed;

    public ContextMenuTests() => JSInterop.Mode = JSRuntimeMode.Loose;

    private MenuItem Item(string label, string? shortcut = null, bool disabled = false, string? reason = null, bool? isChecked = null)
        => new()
        {
            Label = label,
            Shortcut = shortcut,
            Disabled = disabled,
            DisabledReason = reason,
            IsChecked = isChecked,
            TestId = "item-" + label.Replace(' ', '-').ToLowerInvariant(),
            OnSelect = () => { _ran.Add(label); return Task.CompletedTask; },
        };

    private IRenderedComponent<ContextMenu> RenderMenu(params MenuItem[] items)
        => Render<ContextMenu>(p => p
            .Add(m => m.Items, items)
            .Add(m => m.X, 120)
            .Add(m => m.Y, 80)
            .Add(m => m.TestId, "results-context-menu")
            .Add(m => m.AriaLabel, "Cell")
            .Add(m => m.OnClose, EventCallback.Factory.Create(this, () => _closed++)));

    private MenuItem[] Standard() => new[]
    {
        Item("Copy", "Ctrl+C"),
        Item("Copy with headers", "Ctrl+Shift+C"),
        MenuItem.Separator(),
        Item("Set to NULL", "Ctrl+0", disabled: true, reason: "This column does not allow NULL."),
        Item("Select all", "Ctrl+A"),
    };

    /// <summary>UI test 2026-12-29 (LQ-25): folders deep in the tree all read "My queries / Level 1 …"; the last one stays readable
    /// (shell.css gives way in the first part) and the whole path is the tooltip, in the menu and in a submenu.</summary>
    [Fact]
    public void A_path_keeps_its_last_folder_and_has_the_whole_text_as_its_tooltip()
    {
        const string path = "My queries / Level 1 of the folder / المستوى الثاني";
        var move = new MenuItem { Label = "Move to", TestId = "move", Children = new[] { Item(path), Item("Trash") } };
        var cut = RenderMenu(Item(path), move);

        void Check(AngleSharp.Dom.IElement label)
        {
            Assert.Equal(path, label.TextContent);
            Assert.Equal(path, label.GetAttribute("title"));
            Assert.Equal("My queries / Level 1 of the folder", label.QuerySelector(".akml-menu-label-head")!.TextContent);
            Assert.Equal("--akml-menu-head: 34", label.GetAttribute("style"));   // how much shell.css keeps for the first part
            Assert.DoesNotContain("is-short", label.ClassList);
            var tail = label.QuerySelector(".akml-menu-label-tail")!;
            Assert.Equal("المستوى الثاني", tail.TextContent);
            Assert.Equal("auto", tail.GetAttribute("dir"));
        }

        Check(cut.FindAll(".akml-menu-label")[0]);
        cut.Find("[data-testid=move]").Click();
        var labels = cut.FindAll(".akml-menu .akml-menu .akml-menu-label");
        Check(labels[0]);
        Assert.Null(labels[1].GetAttribute("title"));          // a short word is all there
        Assert.Equal("auto", labels[1].GetAttribute("dir"));
    }

    [Fact]
    public void The_reason_of_a_disabled_item_is_not_covered_by_the_tooltip_of_its_label()
    {
        var cut = RenderMenu(Item("My queries / Reports", disabled: true, reason: "You can only read this folder."));

        Assert.Equal("You can only read this folder.", cut.Find("[role=menuitem]").GetAttribute("title"));
        Assert.Null(cut.Find(".akml-menu-label").GetAttribute("title"));
        Assert.Contains("is-short", cut.Find(".akml-menu-label").ClassList);   // "My queries" stays whole
    }

    [Fact]
    public void Renders_a_labelled_menu_of_menu_items_with_their_keys()
    {
        var cut = RenderMenu(Standard());

        var menu = cut.Find("[data-testid=results-context-menu]");
        Assert.Equal("menu", menu.GetAttribute("role"));
        Assert.Equal("Cell", menu.GetAttribute("aria-label"));
        var items = cut.FindAll("[role=menuitem]");
        Assert.Equal(new[] { "Copy", "Copy with headers", "Set to NULL", "Select all" },
            items.Select(i => i.QuerySelector(".akml-menu-label")!.TextContent));
        Assert.Equal("Ctrl+Shift+C", items[1].QuerySelector(".akml-menu-shortcut")!.TextContent);
        Assert.Single(cut.FindAll("[role=separator]"));
    }

    [Fact]
    public void Clicking_an_item_runs_it_and_closes_the_menu()
    {
        var cut = RenderMenu(Standard());

        cut.Find("[data-testid=item-copy]").Click();

        Assert.Equal(new[] { "Copy" }, _ran);
        Assert.Equal(1, _closed);
    }

    [Fact]
    public void A_disabled_item_says_why_and_does_nothing()
    {
        var cut = RenderMenu(Standard());

        var item = cut.Find("[data-testid=item-set-to-null]");
        Assert.Equal("true", item.GetAttribute("aria-disabled"));
        Assert.Equal("This column does not allow NULL.", item.GetAttribute("title"));

        item.Click();
        Assert.Empty(_ran);
        Assert.Equal(0, _closed);
    }

    [Fact]
    public void Up_and_Down_move_the_roving_focus_and_skip_separators()
    {
        var cut = RenderMenu(Standard());
        var menu = cut.Find("[role=menu]");

        Assert.Equal("0", cut.Find("[data-testid=item-copy]").GetAttribute("tabindex"));
        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal("0", cut.Find("[data-testid=item-set-to-null]").GetAttribute("tabindex"));
        Assert.Equal("-1", cut.Find("[data-testid=item-copy]").GetAttribute("tabindex"));

        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowUp" });
        Assert.Equal("0", cut.Find("[data-testid=item-copy-with-headers]").GetAttribute("tabindex"));

        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowUp" });
        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowUp" });   // wraps to the last item
        Assert.Equal("0", cut.Find("[data-testid=item-select-all]").GetAttribute("tabindex"));
    }

    [Fact]
    public void Enter_activates_the_focused_item()
    {
        var cut = RenderMenu(Standard());
        var menu = cut.Find("[role=menu]");

        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        menu.KeyDown(new KeyboardEventArgs { Key = "Enter" });

        Assert.Equal(new[] { "Copy with headers" }, _ran);
        Assert.Equal(1, _closed);
    }

    [Fact]
    public void Space_activates_too_but_not_on_a_disabled_item()
    {
        var cut = RenderMenu(Standard());
        var menu = cut.Find("[role=menu]");

        menu.KeyDown(new KeyboardEventArgs { Key = "End" });          // Select all
        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowUp" });      // Set to NULL (disabled)
        menu.KeyDown(new KeyboardEventArgs { Key = " " });
        Assert.Empty(_ran);

        menu.KeyDown(new KeyboardEventArgs { Key = "Home" });
        menu.KeyDown(new KeyboardEventArgs { Key = " " });
        Assert.Equal(new[] { "Copy" }, _ran);
    }

    [Fact]
    public void Escape_closes_without_running_anything()
    {
        var cut = RenderMenu(Standard());

        cut.Find("[role=menu]").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        Assert.Empty(_ran);
        Assert.Equal(1, _closed);
    }

    [Fact]
    public void Type_ahead_moves_to_the_next_item_starting_with_the_letter()
    {
        var cut = RenderMenu(Standard());
        var menu = cut.Find("[role=menu]");

        menu.KeyDown(new KeyboardEventArgs { Key = "s" });
        Assert.Equal("0", cut.Find("[data-testid=item-set-to-null]").GetAttribute("tabindex"));
        menu.KeyDown(new KeyboardEventArgs { Key = "S" });
        Assert.Equal("0", cut.Find("[data-testid=item-select-all]").GetAttribute("tabindex"));
        menu.KeyDown(new KeyboardEventArgs { Key = "c" });
        Assert.Equal("0", cut.Find("[data-testid=item-copy]").GetAttribute("tabindex"));
    }

    // ── UI test 2026-12-29 (RT-15): the toolbar's list of databases is such a menu ──────────────────────────────────────
    // Each letter was looked up alone: "northwind" went by way of the items with n, o, r … and Enter switched to another database.

    private IRenderedComponent<ContextMenu> Databases(TimeSpan pause)
    {
        var cut = RenderMenu(Item("master"), Item("My Shop"), Item("Northwind"), Item("Northwind_AutoTest"), Item("tempdb"), Item("Orders"));
        cut.Instance.TypingPause = pause;
        return cut;
    }

    private static void Type(IRenderedComponent<ContextMenu> cut, string text)
    {
        foreach (var letter in text) cut.Find("[role=menu]").KeyDown(new KeyboardEventArgs { Key = letter.ToString() });
    }

    private static string Marked(IRenderedComponent<ContextMenu> cut) =>
        cut.FindAll("[role=menuitem]").Single(i => i.GetAttribute("tabindex") == "0").QuerySelector(".akml-menu-label")!.TextContent;

    [Theory]
    [InlineData("northwind", "Northwind")]
    [InlineData("northwind_a", "Northwind_AutoTest")]
    [InlineData("northwimd", "Northwind")]      // a slip keeps what the letters before it found
    [InlineData("master", "master")]            // the marked one itself, after "m" went on to the next
    [InlineData("my shop", "My Shop")]          // a space inside a name does not run the item
    [InlineData("mm", "master")]                // the same letter again: the next one
    [InlineData("mmm", "My Shop")]
    public void A_typed_name_marks_that_item(string typed, string expected)
    {
        var cut = Databases(TimeSpan.FromMinutes(1));

        Type(cut, typed);

        Assert.Equal(expected, Marked(cut));
        Assert.Empty(_ran);
        Assert.Equal(0, _closed);
    }

    [Fact]
    public void A_name_typed_in_full_wins_over_a_longer_one()
    {
        var cut = Databases(TimeSpan.FromMinutes(1));
        cut.Find("[role=menu]").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        cut.Find("[role=menu]").KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal("Northwind", Marked(cut));

        Type(cut, "northwin");
        Assert.Equal("Northwind_AutoTest", Marked(cut));   // "n" went on to the next one
        Type(cut, "d");

        Assert.Equal("Northwind", Marked(cut));
    }

    [Fact]
    public void After_a_pause_a_letter_starts_a_new_search()
    {
        var cut = Databases(TimeSpan.Zero);

        Type(cut, "nt");

        Assert.Equal("tempdb", Marked(cut));
    }

    [Fact]
    public void A_space_that_is_no_part_of_a_name_runs_the_item_that_was_typed()
    {
        var cut = Databases(TimeSpan.FromMinutes(1));

        Type(cut, "te ");

        Assert.Equal(new[] { "tempdb" }, _ran);
    }

    [Fact]
    public void Typing_starts_anew_in_a_submenu()
    {
        var move = new MenuItem { Label = "Move to", TestId = "move", Children = new[] { Item("Reports"), Item("Trash") } };
        var cut = RenderMenu(Item("Rename"), move);
        cut.Instance.TypingPause = TimeSpan.FromMinutes(1);

        Type(cut, "m");
        cut.Find("[role=menu]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Type(cut, "t");

        Assert.Equal("0", cut.Find("[data-testid=item-trash]").GetAttribute("tabindex"));
    }

    [Fact]
    public void Right_opens_a_submenu_and_Left_or_Escape_closes_it()
    {
        var copyAs = new MenuItem
        {
            Label = "Copy as",
            TestId = "item-copy-as",
            Children = new[] { Item("CSV"), Item("JSON") },
        };
        var cut = RenderMenu(Item("Copy", "Ctrl+C"), copyAs);
        var menu = cut.Find("[data-testid=results-context-menu]");

        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal("true", cut.Find("[data-testid=item-copy-as]").GetAttribute("aria-haspopup"));
        Assert.Equal("false", cut.Find("[data-testid=item-copy-as]").GetAttribute("aria-expanded"));

        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        Assert.Equal("true", cut.Find("[data-testid=item-copy-as]").GetAttribute("aria-expanded"));
        Assert.Equal(2, cut.FindAll("[role=menu]").Count);
        Assert.Equal("0", cut.Find("[data-testid=item-csv]").GetAttribute("tabindex"));

        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        Assert.Equal("0", cut.Find("[data-testid=item-json]").GetAttribute("tabindex"));

        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowLeft" });
        Assert.Single(cut.FindAll("[role=menu]"));
        Assert.Equal("0", cut.Find("[data-testid=item-copy-as]").GetAttribute("tabindex"));

        menu.KeyDown(new KeyboardEventArgs { Key = "Enter" });       // Enter on a parent opens it
        Assert.Equal(2, cut.FindAll("[role=menu]").Count);
        menu.KeyDown(new KeyboardEventArgs { Key = "Escape" });      // Escape closes only the submenu
        Assert.Single(cut.FindAll("[role=menu]"));
        Assert.Equal(0, _closed);

        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowRight" });
        menu.KeyDown(new KeyboardEventArgs { Key = "ArrowDown" });
        menu.KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal(new[] { "JSON" }, _ran);
        Assert.Equal(1, _closed);
    }

    [Fact]
    public void Clicking_a_parent_item_opens_its_submenu()
    {
        var copyAs = new MenuItem { Label = "Copy as", TestId = "item-copy-as", Children = new[] { Item("CSV") } };
        var cut = RenderMenu(copyAs);

        cut.Find("[data-testid=item-copy-as]").Click();
        cut.Find("[data-testid=item-csv]").Click();

        Assert.Equal(new[] { "CSV" }, _ran);
    }

    [Fact]
    public void A_checked_item_shows_the_check_icon()
    {
        var cut = RenderMenu(Item("Schema panel", "F8", isChecked: true), Item("AI panel", isChecked: false));

        var items = cut.FindAll("[role=menuitemcheckbox]");
        Assert.Equal(2, items.Count);
        Assert.Equal("true", items[0].GetAttribute("aria-checked"));
        Assert.Equal("false", items[1].GetAttribute("aria-checked"));
        Assert.NotNull(items[0].QuerySelector("use[href$='akml-icon-check']"));
        Assert.Null(items[1].QuerySelector("use[href$='akml-icon-check']"));
    }

    [Fact]
    public void Clicking_the_scrim_closes_the_menu()
    {
        var cut = RenderMenu(Standard());

        cut.Find(".akml-menu-scrim").Click();

        Assert.Equal(1, _closed);
        Assert.Empty(_ran);
    }

    // ── UI test 2026-12-29 (LQ-4): one press of Enter, one command ───────────────────────────────────────
    // The command ran on the key-down and the focus moved on, so the browser gave the rest of the same press to the next
    // control: the menu opened again, or "Delete folder…" was cancelled. Blazor cannot cancel a default for one key only.

    [Fact]
    public void The_menu_owns_its_keys_before_an_item_takes_the_focus()
    {
        var module = JSInterop.SetupModule("./js/akml-ui.js");
        module.Mode = JSRuntimeMode.Loose;
        RenderMenu(Standard());

        Assert.IsType<ElementReference>(module.VerifyInvoke("trapMenuKeys").Arguments[0]);
        var order = module.Invocations.Select(i => i.Identifier).ToList();
        Assert.True(order.IndexOf("trapMenuKeys") < order.IndexOf("placeMenu"), "an item has the focus right after placeMenu");
    }

    [Theory]
    [InlineData("Enter")]
    [InlineData(" ")]
    public void The_repeats_of_the_key_that_opened_the_menu_run_nothing(string key)
    {
        var cut = RenderMenu(Standard());

        cut.Find("[role=menu]").KeyDown(new KeyboardEventArgs { Key = key, Repeat = true });

        Assert.Empty(_ran);
        Assert.Equal(0, _closed);
    }

    [Fact]
    public void A_command_runs_once_however_often_it_is_activated()
    {
        var cut = RenderMenu(Standard());
        var item = cut.Find("[data-testid=item-copy]");

        cut.Find("[role=menu]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        item.Click();

        Assert.Equal(new[] { "Copy" }, _ran);
    }

    [Fact]
    public void Tab_closes_the_menu_without_running_anything()
    {
        var cut = RenderMenu(Standard());

        cut.Find("[role=menu]").KeyDown(new KeyboardEventArgs { Key = "Tab" });

        Assert.Empty(_ran);
        Assert.Equal(1, _closed);
    }

    [Fact]
    public void No_item_takes_the_focus_before_the_opener_is_remembered()
    {
        // The database selector draws its menu again while the script loads: an item had the focus by then, nothing was stored, and
        // closing the menu, by a choice or by Escape, left the keyboard on the page body.
        var module = JSInterop.SetupModule("./js/akml-ui.js");
        module.Mode = JSRuntimeMode.Loose;
        var stash = module.SetupVoid("stashFocus", _ => true);
        var cut = RenderMenu(Standard());
        cut.Render(p => p.Add(m => m.X, 121));

        Assert.DoesNotContain(JSInterop.Invocations, i => i.Identifier.Contains("focus", StringComparison.Ordinal));
        stash.SetVoidResult();

        cut.WaitForAssertion(() => JSInterop.VerifyFocusAsyncInvoke());
    }

    [Fact]
    public void The_menu_is_placed_through_the_ui_module()
    {
        var module = JSInterop.SetupModule("./js/akml-ui.js");
        module.SetupVoid("stashFocus", _ => true).SetVoidResult();
        module.SetupVoid("trapMenuKeys", _ => true).SetVoidResult();
        module.SetupVoid("placeMenu", _ => true);

        RenderMenu(Standard());

        var call = module.VerifyInvoke("placeMenu");
        Assert.Equal(120.0, Convert.ToDouble(call.Arguments[1]));
        Assert.Equal(80.0, Convert.ToDouble(call.Arguments[2]));
    }
}
