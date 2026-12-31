using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Settings;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test 2026-12-29 (AI-8, AI-10, AI-11, AI-13, SS-6) — Settings › AI assistance: Fully local allows every agent on this
/// computer; the keyboard focus follows the form in and out and never falls to the page; a new agent starts with no service
/// chosen and the ones a browser cannot call say so; another provider does not keep a template's address; the help names only
/// what is on screen. Runs over the real vault, settings store and client gates; no request leaves the test.
/// </summary>
public sealed class AiAgentFormTests : BunitContext
{
    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly AiKeyVault _vault;
    private readonly AiPreference _preference;
    private readonly AiFeatureSettingsStore _settings;
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly WaitingTester _tester = new();

    public AiAgentFormTests()
    {
        _vault = new AiKeyVault(_db, new InMemoryWebCryptoWrapper());
        _preference = new AiPreference(_db);
        _settings = new AiFeatureSettingsStore(_db);
        Services.AddSingleton<IAiKeyVault>(_vault);
        Services.AddSingleton<IAiPreference>(_preference);
        Services.AddSingleton<IAiFeatureSettings>(_settings);
        Services.AddSingleton<IAiClientFactory>(new AiClientFactory(_vault, new HttpClient(new NoNetwork()), new DiagnosticsRingBuffer(_db)));
        Services.AddSingleton<IAiConnectionTester>(_tester);
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<INotificationService>(_notifications);
    }

    private const string LocalServer = "http://localhost:8000/v1";
    private const string Groq = "https://api.groq.com/openai/v1";

    private int _seeded;

    private async Task<AiProviderConfig> SeedAsync(string name, string provider = "custom", string? endpoint = LocalServer, string? key = null, bool active = false)
    {
        var agent = new AiProviderConfig
        {
            Id = Guid.NewGuid().ToString("N"),
            ProviderId = provider,
            DisplayName = name,
            Model = "model-1",
            Endpoint = endpoint,
            CreatedUtc = new DateTime(2026, 1, 1, 0, 0, _seeded++, DateTimeKind.Utc).ToString("O"),
        };
        await _vault.SaveAgentAsync(agent, key);
        if (active) await _preference.SetActiveAsync(agent.Id);
        return agent;
    }

    private IRenderedComponent<AiAssistanceSection> RenderList()
    {
        var cut = Render<AiAssistanceSection>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid='ai-agents']")));
        return cut;
    }

    private static AngleSharp.Dom.IElement ById(IRenderedComponent<AiAssistanceSection> cut, string testId) => cut.Find($"[data-testid='{testId}']");

    private static AngleSharp.Dom.IElement Item(IRenderedComponent<AiAssistanceSection> cut, AiProviderConfig agent) => ById(cut, $"ai-agent-item-{agent.Id}");

    // Name, Model, Endpoint, [API key] — as the other suites read the form.
    private static AngleSharp.Dom.IElement Box(IRenderedComponent<AiAssistanceSection> cut, int index) => cut.FindAll("form input.akml-input")[index];

    private static string Value(IRenderedComponent<AiAssistanceSection> cut, int index) => Box(cut, index).GetAttribute("value") ?? string.Empty;

    private static string[] PressedTemplates(IRenderedComponent<AiAssistanceSection> cut) =>
        cut.FindAll("[data-testid^='ai-template-'][aria-pressed=true]").Select(e => e.GetAttribute("data-testid")!).ToArray();

    // ── AI-8: Fully local ───────────────────────────────────────────────────────────

    [Fact]
    public async Task A_server_on_this_computer_stays_active_when_fully_local_is_chosen()
    {
        var agent = await SeedAsync("My local model", active: true);
        var cut = RenderList();

        cut.FindAll("select").First(s => s.ParentElement!.TextContent.Contains("Global default")).Change("FullyLocal");

        cut.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text == "Global privacy mode: Fully local."));
        Assert.Equal(agent.Id, await _preference.GetActiveAsync());
        Assert.Single(cut.FindAll($"[data-testid='ai-agent-active-{agent.Id}']"));
    }

    [Fact]
    public async Task A_cloud_agent_is_switched_off_by_fully_local_and_the_message_says_which_and_why()
    {
        await SeedAsync("Groq", endpoint: Groq, key: "k", active: true);
        var cut = RenderList();

        cut.FindAll("select").First(s => s.ParentElement!.TextContent.Contains("Global default")).Change("FullyLocal");

        cut.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text.Contains("Groq does not run on this computer") && n.Kind == NotificationKind.Warning));
        Assert.Equal(string.Empty, await _preference.GetActiveAsync());
    }

    [Fact]
    public async Task Fully_local_lets_a_server_on_this_computer_become_active_and_refuses_a_cloud_one()
    {
        await _settings.SetAsync(new AiFeatureSettings { GlobalDefaultMode = AiPrivacyMode.FullyLocal });
        var local = await SeedAsync("My local model");
        var cloud = await SeedAsync("Groq", endpoint: Groq, key: "k");
        var cut = RenderList();

        Item(cut, cloud).Click();
        ById(cut, "ai-agent-set-active").Click();
        cut.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text.Contains("Groq does not run on this computer")));
        Assert.Equal(string.Empty, await _preference.GetActiveAsync());

        Item(cut, local).Click();
        ById(cut, "ai-agent-set-active").Click();
        cut.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text == "Active agent: My local model."));
        Assert.Equal(local.Id, await _preference.GetActiveAsync());
    }

    [Fact]
    public async Task Fully_local_chosen_in_another_window_counts_here_too()
    {
        var cloud = await SeedAsync("Cloud", endpoint: Groq, key: "k");
        var cut = RenderList();
        Item(cut, cloud).Click();
        await new AiFeatureSettingsStore(_db).SetAsync(new AiFeatureSettings { GlobalDefaultMode = AiPrivacyMode.FullyLocal });

        ById(cut, "ai-agent-set-active").Click();

        cut.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text.StartsWith("Fully local is on, and Cloud does not run on this computer")));
        Assert.Equal(string.Empty, await _preference.GetActiveAsync());
        Assert.Contains("Fully local is on: only an agent", cut.Markup);
    }

    [Fact]
    public async Task Deleting_the_active_agent_under_fully_local_hands_over_to_the_server_on_this_computer()
    {
        await _settings.SetAsync(new AiFeatureSettings { GlobalDefaultMode = AiPrivacyMode.FullyLocal });
        var first = await SeedAsync("Ollama", "ollama", "http://localhost:11434", active: true);
        await SeedAsync("Groq", endpoint: Groq, key: "k");
        var local = await SeedAsync("My local model");
        var cut = RenderList();

        Item(cut, first).KeyDown("Delete");

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid^='ai-agent-item-']").Count));
        Assert.Equal(local.Id, await _preference.GetActiveAsync());
    }

    [Fact]
    public async Task Under_fully_local_an_active_agent_moved_to_a_cloud_address_does_not_stay_active()
    {
        await _settings.SetAsync(new AiFeatureSettings { GlobalDefaultMode = AiPrivacyMode.FullyLocal });
        var agent = await SeedAsync("My model", active: true);
        var cut = RenderList();

        ById(cut, "ai-agent-edit").Click();
        Box(cut, 2).Change("https://llm.example.test/v1");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains(_notifications.Sent, n => n.Text.Contains("My model does not run on this computer")));
        Assert.Equal("https://llm.example.test/v1", (await _vault.GetConfigAsync(agent.Id))!.Endpoint);
        Assert.Equal(string.Empty, await _preference.GetActiveAsync());
    }

    // ── AI-10: the keyboard focus ───────────────────────────────────────────────────

    private const string FocusCall = "Blazor._internal.domWrapper.focus";

    private int FocusCalls => JSInterop.Invocations[FocusCall].Count;

    private void AssertFocused(IRenderedComponent<AiAssistanceSection> cut, Func<AngleSharp.Dom.IElement> element) =>
        cut.WaitForAssertion(() =>
        {
            Assert.True(FocusCalls > 0, "nothing was focused");
            JSInterop.Invocations[FocusCall][^1].Arguments[0].ShouldBeElementReferenceTo(element());
        });

    /// <summary>bUnit drops an element's reference from the markup when it renders again, so the ones that stay on the page are read from the section.</summary>
    private void AssertFocusOn(IRenderedComponent<AiAssistanceSection> cut, AiProviderConfig? agent)
    {
        cut.WaitForAssertion(() =>
        {
            var items = (Dictionary<string, ElementReference>)typeof(AiAssistanceSection).GetField("_items", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(cut.Instance)!;
            Assert.True(FocusCalls > 0, "nothing was focused");
            Assert.Equal(agent == null ? Reference(cut, "_addButton").Id : items[agent.Id].Id, ((ElementReference)JSInterop.Invocations[FocusCall][^1].Arguments[0]!).Id);
        });
    }

    private static ElementReference Reference(IRenderedComponent<AiAssistanceSection> cut, string field) =>
        (ElementReference)typeof(AiAssistanceSection).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(cut.Instance)!;

    private void AssertFocusOnBox(IRenderedComponent<AiAssistanceSection> cut, string field) =>
        cut.WaitForAssertion(() => Assert.Equal(Reference(cut, field).Id, ((ElementReference)JSInterop.Invocations[FocusCall][^1].Arguments[0]!).Id));

    [Theory]
    [InlineData("click")]
    [InlineData("F2")]
    [InlineData("doubleclick")]
    public async Task Editing_an_agent_moves_the_focus_to_its_name(string how)
    {
        var agent = await SeedAsync("Alpha");
        var cut = RenderList();

        if (how == "click") ById(cut, "ai-agent-edit").Click();
        else if (how == "F2") Item(cut, agent).KeyDown("F2");
        else Item(cut, agent).DoubleClick();

        AssertFocused(cut, () => Box(cut, 0));
    }

    [Fact]
    public async Task Adding_an_agent_moves_the_focus_to_the_first_template_but_a_form_that_opens_by_itself_takes_none()
    {
        var first = RenderList();
        Assert.Single(first.FindAll("[data-testid='ai-agent-form']"));   // no agent yet: open with the section
        Assert.Equal(0, FocusCalls);
        await SeedAsync("Alpha");
        var cut = RenderList();
        Assert.Equal(0, FocusCalls);

        ById(cut, "ai-agent-add").Click();

        AssertFocused(cut, () => cut.FindAll("[data-testid^='ai-template-']")[0]);
    }

    [Fact]
    public async Task Add_pressed_again_keeps_what_was_typed()
    {
        await SeedAsync("Alpha");
        var cut = RenderList();
        ById(cut, "ai-agent-add").Click();
        Box(cut, 0).Change("Typed name");

        ById(cut, "ai-agent-add").Click();

        Assert.Equal("Typed name", Value(cut, 0));
        Assert.Equal(2, FocusCalls);   // and leads back into the form
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("save")]
    public async Task Leaving_the_form_returns_the_focus_to_the_agent_in_the_list(string how)
    {
        await SeedAsync("Alpha");
        var bravo = await SeedAsync("Bravo");
        var cut = RenderList();
        Item(cut, bravo).Click();
        ById(cut, "ai-agent-edit").Click();
        AssertFocused(cut, () => Box(cut, 0));

        if (how == "cancel") ById(cut, "ai-agent-cancel").Click();
        else if (how == "escape") cut.Find("form").KeyDown("Escape");
        else cut.Find("form").Submit();

        AssertFocusOn(cut, bravo);
    }

    [Fact]
    public async Task Saving_a_new_agent_moves_the_focus_to_it()
    {
        await SeedAsync("Alpha");
        var cut = RenderList();
        ById(cut, "ai-agent-add").Click();
        ById(cut, "ai-template-ollama").Click();
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid^='ai-agent-item-']").Count));
        var added = (await _vault.ListAsync()).Single(a => a.ProviderId == "ollama");
        AssertFocusOn(cut, added);
    }

    [Fact]
    public void Cancelling_the_very_first_agent_returns_the_focus_to_add()
    {
        var cut = RenderList();

        ById(cut, "ai-agent-cancel").Click();

        AssertFocusOn(cut, null);
    }

    [Fact]
    public async Task After_a_deletion_the_focus_is_on_the_next_agent_or_on_add()
    {
        var alpha = await SeedAsync("Alpha");
        var bravo = await SeedAsync("Bravo");
        var charlie = await SeedAsync("Charlie");
        var cut = RenderList();

        Item(cut, bravo).KeyDown("Delete");
        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid^='ai-agent-item-']").Count));
        AssertFocusOn(cut, charlie);

        ById(cut, "ai-agent-delete").Click();   // Charlie, the last one
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid^='ai-agent-item-']")));
        AssertFocusOn(cut, alpha);

        ById(cut, "ai-agent-delete").Click();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid^='ai-agent-item-']")));
        AssertFocusOn(cut, null);
    }

    /// <summary>A pressed button that is switched off with "disabled" drops the focus to the page; aria-disabled keeps it.</summary>
    [Fact]
    public async Task The_pressed_buttons_stay_focusable_and_a_second_press_does_nothing()
    {
        var agent = await SeedAsync("Alpha", key: "KEY");
        var cut = RenderList();

        ById(cut, "ai-agent-test").Click();
        ById(cut, "ai-agent-test").Click();
        AssertBusy(ById(cut, "ai-agent-test"));
        Assert.Single(_tester.Calls);

        ById(cut, "ai-agent-set-active").Click();
        cut.WaitForAssertion(() => Assert.Equal(agent.Id, _preference.GetActiveAsync().Result));
        var said = _notifications.Sent.Count;
        ById(cut, "ai-agent-set-active").Click();
        AssertBusy(ById(cut, "ai-agent-set-active"));
        Assert.Equal(said, _notifications.Sent.Count);

        ById(cut, "ai-agent-edit").Click();
        ById(cut, "ai-agent-form-test").Click();
        ById(cut, "ai-agent-form-test").Click();
        AssertBusy(ById(cut, "ai-agent-form-test"));
        Assert.Equal(2, _tester.Calls.Count);
    }

    private static void AssertBusy(AngleSharp.Dom.IElement button)
    {
        Assert.Equal("true", button.GetAttribute("aria-disabled"));
        Assert.False(button.HasAttribute("disabled"));
    }

    /// <summary>Two buttons in two branches are two elements: the pressed one leaves the page and takes the focus with it.</summary>
    [Fact]
    public async Task Show_and_hide_of_the_stored_key_are_one_button()
    {
        await SeedAsync("Alpha", key: "KEY");
        var cut = RenderList();
        var place = Position(ById(cut, "ai-agent-key-show"));

        ById(cut, "ai-agent-key-show").Click();
        cut.WaitForAssertion(() => Assert.Equal("KEY", ById(cut, "ai-agent-key-value").TextContent));
        Assert.Equal(place, Position(ById(cut, "ai-agent-key-hide")));
        Assert.Empty(cut.FindAll("[data-testid='ai-agent-key-show']"));

        ById(cut, "ai-agent-key-hide").Click();
        Assert.DoesNotContain("KEY", cut.Markup);
        Assert.Equal(place, Position(ById(cut, "ai-agent-key-show")));
    }

    private static int Position(AngleSharp.Dom.IElement e) => e.ParentElement!.Children.ToList().IndexOf(e);

    [Fact]
    public async Task Enter_held_down_on_edit_does_not_save_the_form_it_opened()
    {
        await SeedAsync("Alpha");
        var cut = RenderList();
        ById(cut, "ai-agent-edit").Click();

        cut.Find("form").KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = true });   // the press goes on in the Name box
        cut.Find("form").Submit();
        Assert.Single(cut.FindAll("[data-testid='ai-agent-form']"));

        cut.Find("form").KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = true });
        cut.Find("form").KeyUp("Enter");
        cut.Find("form").KeyDown("Enter");
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']")));
    }

    // ── AI-11: no service is chosen for the user ────────────────────────────────────

    [Fact]
    public async Task A_new_agent_starts_with_no_service_chosen_and_asks_for_one()
    {
        var cut = RenderList();

        Assert.Empty(PressedTemplates(cut));
        Assert.Equal(string.Empty, cut.Find("form select").GetAttribute("value") ?? string.Empty);
        Assert.Equal("Choose a provider…", cut.Find("form select option").TextContent);
        Assert.DoesNotContain("can't be used directly from the browser", cut.Markup);
        Assert.DoesNotContain("does not use an API key", cut.Markup);
        Assert.DoesNotContain("Optional for this endpoint", cut.Markup);

        cut.Find("form").Submit();
        Assert.Equal(new[] { "Choose a template or a provider." }, cut.FindAll("form .akml-field-error li").Select(e => e.TextContent));
        Assert.Empty(await _vault.ListAsync());

        ById(cut, "ai-template-gemini").Click();
        Assert.Equal(new[] { "ai-template-gemini" }, PressedTemplates(cut));
        Assert.Empty(cut.FindAll("form .akml-field-error li"));
        Assert.Empty(cut.FindAll("form select option[value='']"));   // chosen: "none" is no longer offered
    }

    [Fact]
    public void Choosing_a_provider_takes_the_message_that_asked_for_one_away()
    {
        var cut = RenderList();
        cut.Find("form").Submit();
        Assert.Single(cut.FindAll("form .akml-field-error li"));

        cut.Find("form select").Change("gemini");

        Assert.Empty(cut.FindAll("form .akml-field-error li"));
    }

    /// <summary>
    /// A refused Save says so where the user looks: the message stands above the button that was pressed (below it, it was under the
    /// status bar at 1440 x 900), and the focus goes to the first wrong field, which names the message.
    /// </summary>
    [Fact]
    public void A_refused_save_shows_its_message_above_the_button_and_moves_to_the_field()
    {
        var cut = RenderList();

        cut.Find("form").Submit();

        AssertFocusOnBox(cut, "_providerBox");
        AssertTied(cut, () => cut.Find("form select"), "Choose a template or a provider.");
        var children = cut.Find("form").Children.ToList();
        Assert.True(children.FindIndex(e => e.ClassList.Contains("akml-field-error")) < children.FindIndex(e => e.QuerySelector("button[type=submit]") != null));

        cut.Find("form").Submit();   // pressed again: it leads there again
        Assert.Equal(2, FocusCalls);

        ById(cut, "ai-template-custom").Click();
        Box(cut, 0).Change(new string('n', 41));
        Box(cut, 2).Change("ftp://x");
        cut.Find("form").Submit();
        AssertFocusOnBox(cut, "_nameBox");
        AssertTied(cut, () => Box(cut, 0), "Name must be 40 characters or fewer.");
        AssertTied(cut, () => Box(cut, 1), "Model is required.");
        AssertTied(cut, () => Box(cut, 2), "Endpoint must be a full URL such as https://api.example.com/v1.");
        Assert.False(Box(cut, 3).HasAttribute("aria-invalid"));
        // Listed as the fields stand; the list is inside the alert, because an alert that is itself the list is none (axe: listitem).
        Assert.Equal(new[] { "Name", "Model", "Endpoint" }, cut.FindAll("form [role=alert] > ul > li").Select(e => e.TextContent.Split(' ')[0]));

        Box(cut, 1).Input("m");   // what is being corrected is no longer wrong; the rest still is
        Assert.False(Box(cut, 1).HasAttribute("aria-invalid"));
        AssertTied(cut, () => Box(cut, 0), "Name must be 40 characters or fewer.");
        Assert.Equal(2, cut.FindAll("form .akml-field-error li").Count);
    }

    /// <summary>Both are "Custom (OpenAI-compatible)": the servers' names say whose key is meant.</summary>
    [Fact]
    public async Task Moving_a_custom_agent_names_the_two_servers_in_the_note_about_its_key()
    {
        var agent = await SeedAsync("One", endpoint: "https://one.example.test/v1", key: "k");
        var cut = RenderList();
        Item(cut, agent).Click();
        ById(cut, "ai-agent-edit").Click();

        Box(cut, 2).Input("https://two.example.test/v1");

        Assert.Contains("The stored key belongs to one.example.test and is removed. Enter a key for two.example.test.", cut.Markup);
    }

    [Fact]
    public void A_missing_key_leads_to_the_key_box()
    {
        var cut = RenderList();
        ById(cut, "ai-template-groq").Click();

        cut.Find("form").Submit();

        AssertFocusOnBox(cut, "_keyBox");
        AssertTied(cut, () => cut.Find("form input[type=password]"), "API key is required.");
        cut.Find("form input[type=password]").Input("k");
        Assert.Empty(cut.FindAll("form .akml-field-error"));
    }

    private static void AssertTied(IRenderedComponent<AiAssistanceSection> cut, Func<AngleSharp.Dom.IElement> field, string message)
    {
        Assert.Equal("true", field().GetAttribute("aria-invalid"));
        Assert.Equal(message, cut.Find("#" + field().GetAttribute("aria-describedby")).TextContent);
    }

    [Fact]
    public void The_services_a_browser_cannot_call_say_desktop_only()
    {
        var cut = RenderList();

        Assert.Equal(new[] { "ai-template-openai", "ai-template-azure" },
            cut.FindAll("[data-testid^='ai-template-']").Where(e => e.TextContent.Contains("desktop only")).Select(e => e.GetAttribute("data-testid")));
        Assert.Equal(new[] { "OpenAI (desktop only)", "Azure OpenAI (desktop only)" },
            cut.FindAll("form select option").Select(e => e.TextContent).Where(t => t.Contains("desktop only")));
    }

    // ── AI-13: another provider does not keep a template's address ──────────────────

    [Theory]
    [InlineData("groq", "ollama", "ai-template-ollama")]
    [InlineData("groq", "lmstudio", "ai-template-lmstudio")]
    [InlineData("groq", "azure", "ai-template-azure")]
    [InlineData("kimi", "ollama", "ai-template-ollama")]
    [InlineData("ollama", "lmstudio", "ai-template-lmstudio")]
    [InlineData("local-openai", "ollama", "ai-template-ollama")]
    public void Another_provider_clears_the_address_of_the_template(string template, string provider, string pressed)
    {
        var cut = RenderList();
        ById(cut, $"ai-template-{template}").Click();
        Assert.NotEqual(string.Empty, Value(cut, 2));

        cut.Find("form select").Change(provider);

        Assert.Equal(string.Empty, Value(cut, 2));
        Assert.Equal(new[] { pressed }, PressedTemplates(cut));
        Assert.DoesNotContain("Get your Groq key", cut.Markup);
    }

    [Fact]
    public async Task Another_provider_for_a_saved_agent_clears_its_service_address_too()
    {
        await SeedAsync("Groq", endpoint: Groq + "/", key: "k");
        var cut = RenderList();
        ById(cut, "ai-agent-edit").Click();

        cut.Find("form select").Change("ollama");

        Assert.Equal(string.Empty, Value(cut, 2));
    }

    [Fact]
    public void An_address_the_user_typed_is_kept()
    {
        var cut = RenderList();
        ById(cut, "ai-template-custom").Click();
        Box(cut, 2).Change("http://127.0.0.1:11434/v1");

        cut.Find("form select").Change("ollama");

        Assert.Equal("http://127.0.0.1:11434/v1", Value(cut, 2));
    }

    /// <summary>Custom may call any server on this computer, so an address of Ollama or LM Studio stays; Ollama's bare one gets the /v1 it stands for.</summary>
    [Theory]
    [InlineData("ollama", "http://localhost:11434/v1", "http://localhost:11434/v1")]
    [InlineData("ollama", "http://localhost:11434", "http://localhost:11434/v1")]
    [InlineData("ollama", "http://127.0.0.1:11434/", "http://127.0.0.1:11434/v1")]
    [InlineData("ollama", "http://localhost:11434/v1/chat/completions", "http://localhost:11434/v1/chat/completions")]
    [InlineData("ollama", "http://localhost:11434?x=1", "http://localhost:11434?x=1")]
    [InlineData("ollama", "", "")]
    [InlineData("lmstudio", "http://localhost:1234/v1", "http://localhost:1234/v1")]
    public async Task Custom_keeps_the_address_of_a_server_on_this_computer_and_calls_it_as_before(string provider, string typed, string kept)
    {
        var cut = RenderList();
        ById(cut, $"ai-template-{provider}").Click();
        Box(cut, 1).Change("my-model");
        Box(cut, 2).Change(typed);

        cut.Find("form select").Change("custom");

        Assert.Equal(kept, Value(cut, 2));
        if (typed.Length == 0) return;
        Assert.Equal(AiProviders.ChatCompletionsUrl(provider, typed), AiProviders.ChatCompletionsUrl("custom", kept));
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']")));
        Assert.Equal(kept, Assert.Single(await _vault.ListAsync()).Endpoint);
    }

    /// <summary>The message told the user to choose Custom, and stayed when they did.</summary>
    [Theory]
    [InlineData("custom")]
    [InlineData("lmstudio")]
    [InlineData("typing")]
    public void A_refused_address_is_not_held_against_the_next_provider_or_address(string next)
    {
        var cut = RenderList();
        ById(cut, "ai-template-ollama").Click();
        Box(cut, 2).Change("http://192.168.1.9:11434");
        cut.Find("form").Submit();
        Assert.Contains("choose the Custom provider", Assert.Single(cut.FindAll("form .akml-field-error li")).TextContent);

        if (next == "typing") Box(cut, 2).Input("http://localhost:11434");
        else cut.Find("form select").Change(next);

        Assert.Empty(cut.FindAll("form .akml-field-error li"));
        Assert.Empty(cut.FindAll("form [aria-invalid]"));
    }

    [Theory]
    [InlineData("ollama", "http://localhost:11434")]
    [InlineData("lmstudio", "http://localhost:1234/v1")]
    public async Task An_empty_address_of_a_local_provider_means_the_one_the_box_shows(string provider, string endpoint)
    {
        var cut = RenderList();
        cut.Find("form select").Change(provider);
        Assert.Equal(endpoint, Box(cut, 2).GetAttribute("placeholder"));
        Box(cut, 1).Change("m");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']")));
        Assert.Equal(endpoint, Assert.Single(await _vault.ListAsync()).Endpoint);
    }

    [Fact]
    public async Task An_address_the_provider_may_never_use_from_a_browser_is_refused_on_save()
    {
        var cut = RenderList();
        ById(cut, "ai-template-ollama").Click();
        Box(cut, 2).Change("https://llm.example.test/v1");

        cut.Find("form").Submit();

        Assert.Contains("http://localhost:11434", Assert.Single(cut.FindAll("form .akml-field-error li")).TextContent);
        Assert.Empty(await _vault.ListAsync());
    }

    [Fact]
    public void A_template_is_chosen_only_when_its_provider_is()
    {
        var cut = RenderList();
        ById(cut, "ai-template-ollama").Click();

        Box(cut, 2).Change(Groq);
        Assert.Empty(PressedTemplates(cut));   // was: the Groq chip, for an Ollama agent

        cut.Find("form select").Change("custom");
        Assert.Equal(Groq, Value(cut, 2));
        Assert.Equal(new[] { "ai-template-groq" }, PressedTemplates(cut));
    }

    // ── SS-6: the help names only what is on screen ─────────────────────────────────

    [Fact]
    public async Task The_custom_hint_mentions_the_templates_only_where_they_are_shown()
    {
        await SeedAsync("My model");
        var cut = RenderList();

        ById(cut, "ai-agent-edit").Click();
        var hint = ById(cut, "ai-agent-custom-hint").TextContent;
        Assert.Contains("must allow calls from this page (CORS)", hint);
        Assert.DoesNotContain("above", hint);
        Assert.DoesNotContain("template", ById(cut, "ai-agent-form").TextContent);
        cut.Find("form select").Change("openai");
        Assert.DoesNotContain("template", ById(cut, "ai-agent-form").TextContent);
        ById(cut, "ai-agent-cancel").Click();

        ById(cut, "ai-agent-add").Click();
        ById(cut, "ai-template-custom").Click();
        Assert.Contains("The OpenAI-compatible services above do.", ById(cut, "ai-agent-custom-hint").TextContent);
    }

    // ── Fakes ───────────────────────────────────────────────────────────────────────

    /// <summary>A tester that never answers by itself.</summary>
    private sealed class WaitingTester : IAiConnectionTester
    {
        public List<AiProviderConfig> Calls { get; } = new();

        public Task<AiConnectionTestResult> TestAsync(AiProviderConfig config, string? apiKeyPlain, CancellationToken ct)
        {
            Calls.Add(config);
            return new TaskCompletionSource<AiConnectionTestResult>().Task;
        }
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            throw new InvalidOperationException("a test must not send");
    }
}
