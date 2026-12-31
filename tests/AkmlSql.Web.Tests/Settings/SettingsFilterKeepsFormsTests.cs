using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using Bunit;
using Xunit;
using SettingsPage = AkmlSql.Web.Pages.Settings;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test 2026-12-29, CA-6: a word in the search box of Settings hid the section with an open form, and what was typed in the form
/// was gone without a question.
/// </summary>
public sealed class SettingsFilterKeepsFormsTests : IDisposable
{
    private readonly SettingsPageHost _host = new();

    public void Dispose() => _host.Dispose();

    private const string Form = "[data-testid=ai-agent-form]";

    private static void Search(IRenderedComponent<SettingsPage> cut, string text) => cut.Find("[data-testid=settings-filter]").Input(text);

    private static AngleSharp.Dom.IElement NameBox(IRenderedComponent<SettingsPage> cut) => cut.Find(Form + " input[dir=auto]");

    private IRenderedComponent<SettingsPage> OpenWithTypedAgent(string route = "settings/ai-assistance")
    {
        var cut = _host.Open(route);
        if (route != "settings/ai-assistance") Search(cut, "AI agents");
        cut.WaitForElement("[data-testid=ai-agent-add]");
        if (cut.FindAll(Form).Count == 0) cut.Find("[data-testid=ai-agent-add]").Click();
        NameBox(cut).Change("Typed name");
        return cut;
    }

    [Theory]
    [InlineData("font size")]   // another section
    [InlineData("ghost text")]   // the same section, another row
    [InlineData("zzz")]   // nothing
    public void An_agent_form_with_unsaved_text_stays_while_the_settings_are_searched(string text)
    {
        var cut = OpenWithTypedAgent();

        Search(cut, text);
        Assert.Equal("Typed name", NameBox(cut).GetAttribute("value"));
        Assert.Equal(text == "zzz", cut.FindAll("[data-testid=settings-no-match]").Count == 1);

        Search(cut, "");
        Assert.Equal("Typed name", NameBox(cut).GetAttribute("value"));
    }

    [Fact]
    public void A_form_that_was_reached_by_a_search_stays_when_the_search_is_emptied_and_a_section_that_is_chosen_asks_first()
    {
        var cut = OpenWithTypedAgent("settings/general");
        Search(cut, "");
        Assert.Equal("Typed name", NameBox(cut).GetAttribute("value"));
        cut.Find("[data-testid=settings-section-general]");
        cut.Find("[data-testid=settings-nav-general]").Click();   // the section that is open anyway
        Assert.Equal("Typed name", NameBox(cut).GetAttribute("value"));
        Assert.Empty(_host.Dialogs.Confirms);

        _host.Dialogs.ConfirmAnswer = _ => false;
        cut.Find("[data-testid=settings-nav-editor]").Click();
        cut.WaitForAssertion(() => Assert.Equal("Unsaved changes", Assert.Single(_host.Dialogs.Confirms).Title));
        Assert.Equal("Typed name", NameBox(cut).GetAttribute("value"));

        _host.Dialogs.ConfirmAnswer = _ => true;
        cut.Find("[data-testid=settings-nav-editor]").Click();
        cut.WaitForAssertion(() => Assert.EndsWith("settings/editor", _host.Nav.Uri));
        cut.Render(p => p.Add(x => x.Section, "editor"));   // as the router does
        cut.WaitForAssertion(() => cut.Find("[data-testid=settings-section-editor]"));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=settings-section-ai-assistance]")));
    }

    [Fact]
    public void Choosing_the_section_of_the_form_itself_asks_nothing_and_keeps_the_form()
    {
        var cut = OpenWithTypedAgent("settings/general");
        Search(cut, "");
        cut.Find("[data-testid=settings-nav-ai-assistance]").Click();
        cut.WaitForAssertion(() => Assert.EndsWith("settings/ai-assistance", _host.Nav.Uri));
        cut.Render(p => p.Add(x => x.Section, "ai-assistance"));   // as the router does

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=settings-section-general]")));
        Assert.Equal("Typed name", NameBox(cut).GetAttribute("value"));
        Assert.Empty(_host.Dialogs.Confirms);
    }

    [Fact]
    public void A_form_without_a_change_is_hidden_as_before()
    {
        var cut = _host.Open("settings/ai-assistance");
        cut.WaitForElement("[data-testid=ai-agent-add]");

        Search(cut, "font size");

        Assert.Empty(cut.FindAll("[data-testid=settings-section-ai-assistance]"));
    }

    [Fact]
    public void An_engine_address_that_was_typed_stays_too()
    {
        var cut = _host.Open("settings/connections");
        cut.WaitForElement("[data-testid=engine-add]").Click();
        cut.Find("[data-testid=engine-add-name]").Change("Office engine");

        Search(cut, "font size");

        Assert.Equal("Office engine", cut.Find("[data-testid=engine-add-name]").GetAttribute("value"));
        Assert.Empty(cut.FindAll("[data-testid=setting-connections-sql]"));

        cut.Find("[data-testid=settings-nav-editor]").Click();
        cut.Render(p => p.Add(x => x.Section, "editor"));   // as the router does
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=settings-section-connections]")));
    }

    [Fact]
    public void Restoring_another_section_leaves_the_form_and_restoring_everything_says_that_it_goes()
    {
        var cut = OpenWithTypedAgent();
        Search(cut, "theme");
        _host.Dialogs.ConfirmAnswer = _ => true;
        cut.Find("[data-testid=settings-restore-general]").Click();
        cut.WaitForAssertion(() => Assert.Single(_host.Dialogs.Confirms));
        Assert.Equal("Typed name", NameBox(cut).GetAttribute("value"));

        _host.Dialogs.ConfirmAnswer = _ => false;
        cut.Find("[data-testid=settings-restore-all]").Click();
        cut.WaitForAssertion(() => Assert.Equal(2, _host.Dialogs.Confirms.Count));
        Assert.Contains("What you typed for the AI agent is not saved and is lost.", _host.Dialogs.Confirms[1].Details!);
        Assert.Equal("Typed name", NameBox(cut).GetAttribute("value"));
    }

    [Fact]
    public void An_import_asks_before_it_drops_the_form()
    {
        var cut = OpenWithTypedAgent();
        _host.Dialogs.ConfirmAnswer = _ => false;

        cut.FindComponents<Microsoft.AspNetCore.Components.Forms.InputFile>()[0]
            .UploadFiles(InputFileContent.CreateFromText("{}", "settings.json"));

        cut.WaitForAssertion(() => Assert.Equal("Unsaved changes", Assert.Single(_host.Dialogs.Confirms).Title));
        Assert.Equal("Typed name", NameBox(cut).GetAttribute("value"));
        Assert.Empty(_host.Notifications.Sent);
    }
}
