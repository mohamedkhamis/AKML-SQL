using AkmlSql.Core.Ipc;
using AkmlSql.Web.Services;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using StylesPage = AkmlSql.Web.Pages.Styles;

namespace AkmlSql.Web.Tests.Styles;

/// <summary>UI test 2026-12-29, LN-1 and LN-2: a format style that was saved, renamed, deleted or reset while the answer got lost, or came late.</summary>
public sealed class StylesLostAnswerTests : BunitContext
{
    private const string Lost = "The connection was lost before the AKML server answered.";
    private readonly FakeStylesEngine _engine = new();
    private readonly FakeDialogService _dialogs = new() { ConfirmAnswer = _ => true };
    private readonly ProfileStore _store;

    public StylesLostAnswerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _engine.SeedCustom("Mine");
        _store = new ProfileStore(new InMemoryIndexedDbAdapter(), _engine);
        Services.AddSingleton<IProfileStore>(_store);
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<IFormatterService>(new FormatterService());
    }

    private static string Status(IRenderedComponent<StylesPage> page) => page.FindAll("[data-testid=styles-status]").SingleOrDefault()?.TextContent.Trim() ?? "";

    private static IReadOnlyList<string> Rows(IRenderedComponent<StylesPage> page) => page.FindAll("[data-testid=style-row]").Select(r => r.GetAttribute("data-style")!).ToList();

    private void Back(IRenderedComponent<StylesPage> page) => page.InvokeAsync(() => _engine.SetState(BridgeState.Open));

    private IRenderedComponent<StylesPage> Open(string style)
    {
        var page = Render<StylesPage>();
        page.WaitForElement($"[data-style='{style}']").Click();
        page.WaitForAssertion(() => Assert.Equal(style, page.Find(".akml-styles-row.selected").GetAttribute("data-style")));
        return page;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_new_style_whose_answer_was_lost_is_looked_for_and_not_made_twice(bool made)
    {
        _dialogs.PromptAnswer = _ => "Fresh";
        var page = Open("Mine");
        _engine.Cut(MessageTypes.ProfileSave, made);

        page.Find("[data-testid=style-new]").Click();

        page.WaitForAssertion(() => Assert.Equal(Lost + " The style may have been saved: see whether it is in the list before you save it again.", Status(page)));
        page.Find("[data-testid=style-new]").Click();   // again, with the line down: not a second one in this browser
        page.WaitForAssertion(() => Assert.StartsWith("“Fresh” may be on the engine already", Status(page)));
        Assert.DoesNotContain("Fresh", Rows(page));

        Back(page);

        page.WaitForAssertion(() => Assert.Equal(made ? "Created “Fresh” on the engine." : "“Fresh” was not saved, because the connection was lost first. Save it again.", Status(page)));
        Assert.Equal(made ? 1 : 0, Rows(page).Count(r => r == "Fresh"));
        if (made) Assert.Equal("Fresh", page.Find(".akml-styles-row.selected").GetAttribute("data-style"));

        if (made) return;
        page.Find("[data-testid=style-new]").Click();
        page.WaitForAssertion(() => Assert.Equal("Created “Fresh” on the engine.", Status(page)));
        Assert.Single(Rows(page), "Fresh");
    }

    /// <summary>The page said "Bridge disconnected", and went on saying it when the line was back. It opens nothing by itself then: the person may
    /// be at another style by now.</summary>
    [Fact]
    public void The_message_about_a_style_that_did_not_open_goes_when_the_line_is_back()
    {
        _engine.SeedCustom("Other");
        var page = Open("Mine");
        _engine.Cut(MessageTypes.ProfileGet, false);

        page.Find("[data-style=Other]").Click();

        page.WaitForAssertion(() => Assert.Equal("That style could not be loaded. Can't reach the AKML server.", Status(page)));

        Back(page);

        page.WaitForAssertion(() => Assert.Equal("", Status(page)));
        Assert.Equal("Mine", page.Find(".akml-styles-row.selected").GetAttribute("data-style"));
        page.Find("[data-style=Other]").Click();
        page.WaitForAssertion(() => Assert.Equal("Other", page.Find(".akml-styles-row.selected").GetAttribute("data-style")));
    }

    /// <summary>Another message that took its place stays.</summary>
    [Fact]
    public void A_later_message_stays_when_the_line_is_back()
    {
        _engine.SeedCustom("Other");
        var page = Open("Mine");
        _engine.Cut(MessageTypes.ProfileGet, false);
        page.Find("[data-style=Other]").Click();
        page.WaitForAssertion(() => Assert.StartsWith("That style could not be loaded.", Status(page)));
        ChangeAnOption(page);
        page.Find("[data-testid=style-save]").Click();
        page.WaitForAssertion(() => Assert.DoesNotContain("could not be loaded", Status(page)));
        var said = Status(page);
        Assert.NotEqual("", said);

        Back(page);

        page.WaitForAssertion(() => Assert.Contains("Mine", Rows(page)));
        Assert.Equal(said, Status(page));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Changes_whose_answer_was_lost_are_saved_or_still_unsaved(bool made)
    {
        var page = Open("Mine");
        ChangeAnOption(page);
        _engine.Cut(MessageTypes.ProfileSave, made);

        page.Find("[data-testid=style-save]").Click();

        page.WaitForAssertion(() => Assert.Equal(Lost + " The style may have been saved. Save again to be sure.", Status(page)));
        Back(page);
        page.WaitForAssertion(() => Assert.Equal(made ? "Saved “Mine” on the engine." : "The changes to “Mine” were not saved, because the connection was lost first. Save them again.", Status(page)));
        Assert.Equal(made ? "true" : null, page.Find("[data-testid=style-save]").GetAttribute("aria-disabled"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_style_whose_new_name_got_no_answer(bool made)
    {
        await _store.SetActiveIdAsync("engine:Mine");
        _dialogs.PromptAnswer = _ => "Ours";
        var page = Open("Mine");
        _engine.Cut(MessageTypes.ProfileRename, made);

        page.Find("[data-testid=style-rename]").Click();

        page.WaitForAssertion(() => Assert.Equal(Lost + " The new name may have been saved: the list shows it.", Status(page)));
        Back(page);
        page.WaitForAssertion(() => Assert.Equal(made ? "Renamed to “Ours”." : "“Mine” was not renamed, because the connection was lost first. Rename it again.", Status(page)));
        Assert.Contains(made ? "Ours" : "Mine", Rows(page));
        Assert.Equal(made ? "engine:Ours" : "engine:Mine", await _store.GetActiveIdAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_deleted_style_whose_answer_was_lost(bool made)
    {
        var page = Open("Mine");
        _engine.Cut(MessageTypes.ProfileDelete, made);

        page.Find("[data-testid=style-delete]").Click();

        page.WaitForAssertion(() => Assert.Equal(Lost + " The style may have been deleted: see whether it is still in the list.", Status(page)));
        Back(page);
        page.WaitForAssertion(() => Assert.Equal(made ? "Deleted “Mine”." : "“Mine” was not deleted, because the connection was lost first. Delete it again.", Status(page)));
        Assert.Equal(!made, Rows(page).Contains("Mine"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_reset_whose_answer_was_lost(bool made)
    {
        _engine.SeedCustom("Engine Built-in");
        var page = Open("Engine Built-in");
        _engine.Cut(MessageTypes.ProfileReset, made);

        page.Find("[data-testid=style-reset]").Click();

        page.WaitForAssertion(() => Assert.Equal(Lost + " The style may be back to the built-in one: open it again to see.", Status(page)));
        Back(page);
        page.WaitForAssertion(() => Assert.Equal(made ? "“Engine Built-in” is back to the built-in style." : "“Engine Built-in” was not reset, because the connection was lost first. Reset it again.", Status(page)));
    }

    /// <summary>The page waits 15 seconds for a style. The engine may need longer: then nothing was lost, and "not saved" is not known.</summary>
    [Fact]
    public void An_engine_that_takes_too_long_did_not_lose_the_connection()
    {
        var page = Open("Mine");
        _engine.TimeOut(MessageTypes.ProfileDelete);

        page.Find("[data-testid=style-delete]").Click();

        page.WaitForAssertion(() => Assert.Equal("The engine did not answer in time. The style may have been deleted: see whether it is still in the list.", Status(page)));
        Assert.Contains("Mine", Rows(page));
    }

    [Fact]
    public void A_delete_that_takes_long_says_so_and_a_second_press_is_answered()
    {
        var page = Open("Mine");
        var answer = _engine.HoldNext(MessageTypes.ProfileDelete);

        page.Find("[data-testid=style-delete]").Click();

        page.WaitForAssertion(() => Assert.Equal("Deleting “Mine”…", Status(page)), TimeSpan.FromSeconds(5));
        page.Find("[data-testid=style-delete]").Click();
        page.WaitForAssertion(() => Assert.Equal("Still deleting “Mine”…", Status(page)));
        answer.SetResult();
        page.WaitForAssertion(() => Assert.Equal("Deleted “Mine”.", Status(page)));
        Assert.Single(_dialogs.Confirms);
    }

    private static void ChangeAnOption(IRenderedComponent<StylesPage> page)
    {
        page.Find("[data-testid=page-lists]").Click();
        page.Find("[data-testid='option-lists.placeCommasBeforeItems']").Change(true);
        page.WaitForAssertion(() => Assert.Null(page.Find("[data-testid=style-save]").GetAttribute("aria-disabled")));
    }
}
