using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Settings;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test 2026-12-29 (CA-2, CA-3): two windows of one browser with Settings › AI assistance open. What one of them changed or deleted
/// was undone by the form of the other, or its buttons did nothing without a word. What is written to the store here stands for the
/// other window.
/// </summary>
public sealed class AiAgentOtherWindowTests : IDisposable
{
    private readonly SettingsPageHost _host = new();

    public AiAgentOtherWindowTests() => ((FakeAiClientFactory)_host.Ctx.Services.GetRequiredService<IAiClientFactory>()).DesktopOnly.Add("openai");

    public void Dispose() => _host.Dispose();

    private async Task AgentAsync(string id, string provider = "anthropic", bool on = true, string? key = "test-key", string? name = null, string model = "m", string? endpoint = null) =>
        await _host.Stores.Vault.SaveAgentAsync(
            new AiProviderConfig { Id = id, ProviderId = provider, DisplayName = name ?? id, Model = model, Endpoint = endpoint, Enabled = on, CreatedUtc = id }, key);

    private async Task<IRenderedComponent<AiAssistanceSection>> OpenAsync(string selected, string active)
    {
        await _host.Stores.Preference.SetActiveAsync(active);
        var cut = _host.Open("settings/ai-assistance").FindComponent<AiAssistanceSection>();
        cut.Find($"[data-testid=ai-agent-item-{selected}]").Click();
        return cut;
    }

    private static void Press(IRenderedComponent<AiAssistanceSection> cut, string button) => cut.Find($"[data-testid=ai-agent-{button}]").Click();

    private static AngleSharp.Dom.IElement Box(IRenderedComponent<AiAssistanceSection> cut, int index) => cut.FindAll("form input.akml-input")[index];

    private static void Save(IRenderedComponent<AiAssistanceSection> cut)
    {
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']")));
    }

    private async Task<AiProviderConfig> StoredAsync(string id) => (await _host.Stores.Vault.GetConfigAsync(id))!;

    private IEnumerable<string> Said => _host.Notifications.Sent.Select(n => n.Text);

    /// <param name="openedBefore">The form was open already when the other window turned the agent off.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_name_does_not_turn_an_agent_on_again_that_another_window_turned_off(bool openedBefore)
    {
        await AgentAsync("cloud");
        var cut = await OpenAsync("cloud", active: "cloud");
        if (openedBefore) Press(cut, "edit");
        await AgentAsync("cloud", on: false, key: null, model: "newer-model");
        await _host.Stores.Preference.SetActiveAsync(string.Empty);
        if (!openedBefore)
        {
            Press(cut, "edit");
            Assert.False(cut.Find("form input[type=checkbox]").HasAttribute("checked"));   // the form shows what is stored
            Assert.Equal("newer-model", Box(cut, 1).GetAttribute("value"));
        }

        Box(cut, 0).Change("Renamed");
        Save(cut);

        var stored = await StoredAsync("cloud");
        Assert.Equal(("Renamed", false, "newer-model", true), (stored.DisplayName, stored.Enabled, stored.Model, stored.HasKey));
        Assert.Equal(string.Empty, await _host.Stores.Preference.GetActiveAsync());
        Assert.DoesNotContain(Said, t => t.StartsWith("Active agent", StringComparison.Ordinal));
    }

    /// <summary>The server, its model and its key go together: half of each window's would be an agent nobody made.</summary>
    [Fact]
    public async Task A_connection_changed_here_is_saved_as_the_form_shows_it_and_the_rest_stays_as_stored()
    {
        await AgentAsync("company", "custom", endpoint: "https://one.example.test/v1");
        var cut = await OpenAsync("company", active: "company");
        Press(cut, "edit");
        await AgentAsync("company", "custom", key: "other-key", name: "Renamed there", endpoint: "https://two.example.test/v1");

        Box(cut, 1).Change("my-model");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("Enter the key for the server above again.", cut.Find("form [role=alert]").TextContent));
        cut.Find("form input[type=password]").Change("my-key");
        Save(cut);
        var stored = await StoredAsync("company");
        Assert.Equal(("Renamed there", "my-model", "https://one.example.test/v1"), (stored.DisplayName, stored.Model, stored.Endpoint));
    }

    [Fact]
    public async Task An_agent_deleted_in_another_window_while_its_form_is_open_does_not_come_back_unasked()
    {
        await AgentAsync("cloud");
        await AgentAsync("local", "ollama", key: null, endpoint: "http://localhost:11434");
        var cut = await OpenAsync("local", active: "cloud");
        Press(cut, "edit");
        await _host.Stores.Vault.RemoveAsync("local");
        Box(cut, 0).Change("Renamed");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Equal("local was deleted in another window. Save again to add it as a new agent.",
            cut.Find("form [role=alert]").TextContent.Trim()));
        Assert.Equal("New agent", cut.Find("form h4").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=ai-agent-templates]"));   // they pushed the message out of sight
        cut.Find("[data-testid=ai-agent-add]").Click();                  // the form stays, with what was typed
        Assert.Equal("Renamed", Box(cut, 0).GetAttribute("value"));
        Assert.Equal("cloud", Assert.Single(await _host.Stores.Vault.ListAsync()).Id);
        Save(cut);
        Assert.Contains(await _host.Stores.Vault.ListAsync(), a => a.DisplayName == "Renamed" && a.Id != "local");
        Assert.Contains("Added Renamed.", Said);
    }

    /// <summary>For a server of its own the key is optional: without a word the agent came back without it.</summary>
    [Fact]
    public async Task An_agent_deleted_in_another_window_says_that_its_key_is_gone_too()
    {
        await AgentAsync("company", "custom", endpoint: "https://one.example.test/v1");
        var cut = await OpenAsync("company", active: "company");
        Press(cut, "edit");
        await _host.Stores.Vault.RemoveAsync("company");

        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.EndsWith("Its key was deleted with it: enter the key again.", cut.Find("form [role=alert]").TextContent.Trim()));
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("set-active")]
    [InlineData("duplicate")]
    [InlineData("delete")]
    [InlineData("key-show")]
    public async Task A_button_of_an_agent_that_another_window_deleted_says_so(string button)
    {
        await AgentAsync("cloud");
        await AgentAsync("other");
        var cut = await OpenAsync("cloud", active: "other");
        await _host.Stores.Vault.RemoveAsync("cloud");

        Press(cut, button);

        cut.WaitForAssertion(() => Assert.Equal("cloud was deleted in another window.", Assert.Single(Said)));
        Assert.Empty(_host.Dialogs.Confirms);
        Assert.Empty(cut.FindAll("[data-testid=ai-agent-item-cloud], [data-testid=ai-agent-form]"));
        Assert.Equal("other", Assert.Single(await _host.Stores.Vault.ListAsync()).Id);
        Assert.Equal("other", await _host.Stores.Preference.GetActiveAsync());
    }

    [Fact]
    public async Task An_agent_deleted_in_another_window_while_the_question_is_open_is_not_said_to_be_deleted_here()
    {
        await AgentAsync("cloud");
        await AgentAsync("other");
        var cut = await OpenAsync("cloud", active: "cloud");
        _host.Dialogs.ConfirmAnswer = _ =>
        {
            _host.Stores.Vault.RemoveAsync("cloud").GetAwaiter().GetResult();
            _host.Stores.Preference.SetActiveAsync("other").GetAwaiter().GetResult();
            return true;
        };

        Press(cut, "delete");

        cut.WaitForAssertion(() => Assert.Equal("cloud was deleted in another window.", Assert.Single(Said)));
        Assert.Equal("other", await _host.Stores.Preference.GetActiveAsync());
    }

    /// <summary>OpenAI's service takes no calls from a browser ("Desktop only"): AI stopped although another agent worked.</summary>
    [Theory]
    [InlineData("delete")]
    [InlineData("off")]
    public async Task The_agent_that_takes_over_is_one_this_browser_can_call(string how)
    {
        await AgentAsync("a1");
        await AgentAsync("a2", "openai");
        await AgentAsync("a3", "gemini");
        var cut = await OpenAsync("a1", active: "a1");

        if (how == "delete")
        {
            Press(cut, "delete");
            Assert.Contains("AI features use a3 instead", Assert.Single(Assert.Single(_host.Dialogs.Confirms).Details!));
        }
        else
        {
            Press(cut, "edit");
            cut.Find("form input[type=checkbox]").Change(false);
            Save(cut);
        }

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid=ai-agent-active-a3]")));
        Assert.Equal("a3", await _host.Stores.Preference.GetActiveAsync());
    }

    /// <summary>The page reads the store before it asks: a second press in that moment asked a second time and said "Deleted" twice.</summary>
    [Theory]
    [InlineData("delete", "Deleted cloud.")]
    [InlineData("set-active", "Active agent: cloud.")]
    public async Task Two_presses_at_once_count_once(string button, string said)
    {
        await AgentAsync("cloud");
        await AgentAsync("other");
        var cut = await OpenAsync("cloud", active: "other");
        var answer = new TaskCompletionSource();
        _host.Stores.Db.Slow["_active"] = answer.Task;

        Press(cut, button);
        Press(cut, button);
        Assert.Empty(Said);   // the second one did not start, let alone overtake the first
        Assert.Empty(_host.Dialogs.Confirms);
        await cut.InvokeAsync(answer.SetResult);

        cut.WaitForAssertion(() => Assert.Contains(said, Said));
        Assert.Single(Said, said);
        Assert.Equal(button == "delete" ? 1 : 0, _host.Dialogs.Confirms.Count);
    }
}
