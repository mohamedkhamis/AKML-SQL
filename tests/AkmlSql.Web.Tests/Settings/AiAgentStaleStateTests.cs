using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Settings;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test 2026-12-29 (AI-1, AI-3, AI-4, AI-18, AI-23) — Settings › AI assistance: what is on screen, and what is saved,
/// belongs to the agent and the values it came from. A shown key never stands under another agent; a connection test that ends
/// late never brings back an agent edited or deleted meanwhile, never counts for values it did not test and never appears
/// under another agent; copies get names of their own. Runs over the real vault, as <see cref="AiAssistanceSectionTests"/>
/// does, with a tester and a Web Crypto whose answers each test holds back.
/// </summary>
public sealed class AiAgentStaleStateTests : BunitContext
{
    private const string Endpoint = "https://one.example.test/v1";

    private readonly GatedStore _db = new();
    private readonly GatedCrypto _crypto = new();
    private readonly AiKeyVault _vault;
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly GatedTester _tester = new();

    public AiAgentStaleStateTests()
    {
        _vault = new AiKeyVault(_db, _crypto);
        Services.AddSingleton<IAiKeyVault>(_vault);
        Services.AddSingleton<IAiPreference>(new AiPreference(_db));
        Services.AddSingleton<IAiFeatureSettings>(new Settings());
        Services.AddSingleton<IAiClientFactory>(new Client());
        Services.AddSingleton<IAiConnectionTester>(_tester);
        Services.AddSingleton<IDialogService>(_dialogs);
        Services.AddSingleton<INotificationService>(_notifications);
    }

    /// <summary>Review of PO-4: "Delete agent" stayed open over "Your role does not include AI assistance", and could still be answered.</summary>
    [Theory]
    [InlineData("ai-agent-delete", "Delete agent")]
    [InlineData("other", "Unsaved changes")]
    public async Task A_question_of_the_section_goes_with_it_when_AI_is_taken_away(string pressed, string title)
    {
        var agent = await SeedAsync("One", "key-1");
        var other = await SeedAsync("Two", "key-2");
        var team = new FakeTeamAccount().As("ana", TeamPermissions.RunRead, TeamPermissions.AiUse);
        var dialogs = new DialogService();
        Services.AddSingleton<ITeamAccount>(team);
        Services.AddSingleton<IDialogService>(dialogs);
        var gone = 0;
        DialogEntry? openThen = null;
        var cut = Render<AiAssistanceSection>(p => p.Add(x => x.OnTakenAway, () => { gone++; openThen = dialogs.Current; }));
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid^='ai-agent-item-']")));
        Item(cut, agent).Click();
        if (pressed == "other")
        {
            cut.Find("[data-testid='ai-agent-edit']").Click();
            Box(cut, 0).Change("Typed name");
            Item(cut, other).Click();
        }
        else cut.Find($"[data-testid='{pressed}']").Click();
        cut.WaitForAssertion(() => Assert.Equal(title, dialogs.Current?.Confirm?.Title));

        team.Account!.Permissions = new[] { TeamPermissions.RunRead };
        team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.Equal(1, gone));
        Assert.Null(openThen);
        cut.Find("[data-testid='ai-not-permitted']");
        Assert.Equal(2, (await _vault.ListAsync()).Count);
        Assert.Empty(_notifications.Sent);
    }

    [Fact]
    public async Task A_question_somebody_else_asked_stays_when_AI_is_taken_away()
    {
        await SeedAsync("One", "key-1");
        var team = new FakeTeamAccount().As("ana", TeamPermissions.RunRead, TeamPermissions.AiUse);
        var dialogs = new DialogService();
        Services.AddSingleton<ITeamAccount>(team);
        Services.AddSingleton<IDialogService>(dialogs);
        var cut = Render<AiAssistanceSection>();
        cut.WaitForAssertion(() => cut.Find("[data-testid='ai-agent-delete']"));
        var other = dialogs.ConfirmAsync(new DialogRequest { Title = "Sign out" });
        cut.Find("[data-testid='ai-agent-delete']").Click();   // waits behind it

        team.Account!.Permissions = new[] { TeamPermissions.RunRead };
        team.RaiseChanged();
        cut.WaitForAssertion(() => cut.Find("[data-testid='ai-not-permitted']"));
        Assert.Equal("Sign out", dialogs.Current?.Confirm?.Title);

        dialogs.Complete(dialogs.Current!, true);
        Assert.True(await other);
        dialogs.Complete(dialogs.Current!, true);   // a yes that comes too late deletes nothing
        await Task.Delay(50);
        Assert.Single(await _vault.ListAsync());
        Assert.Empty(_notifications.Sent);
    }

    private int _seeded;

    private async Task<AiProviderConfig> SeedAsync(string name, string key, string endpoint = Endpoint, string model = "model-1")
    {
        var agent = new AiProviderConfig
        {
            Id = Guid.NewGuid().ToString("N"),
            ProviderId = "custom",
            DisplayName = name,
            Model = model,
            Endpoint = endpoint,
            CreatedUtc = new DateTime(2026, 1, 1, 0, 0, _seeded++, DateTimeKind.Utc).ToString("O"),
        };
        await _vault.SaveAgentAsync(agent, key);
        return agent;
    }

    private IRenderedComponent<AiAssistanceSection> RenderOn(AiProviderConfig agent)
    {
        var cut = Render<AiAssistanceSection>();
        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll("[data-testid^='ai-agent-item-']")));
        Item(cut, agent).Click();
        return cut;
    }

    private static AngleSharp.Dom.IElement Item(IRenderedComponent<AiAssistanceSection> cut, AiProviderConfig agent) =>
        cut.Find($"[data-testid='ai-agent-item-{agent.Id}']");

    private static string Title(IRenderedComponent<AiAssistanceSection> cut) => cut.Find("[data-testid='ai-agent-title']").TextContent;

    // Name, Model, Endpoint, [API key] — as the other suites read the form.
    private static AngleSharp.Dom.IElement Box(IRenderedComponent<AiAssistanceSection> cut, int index) =>
        cut.FindAll("form input.akml-input")[index];

    /// <summary>A busy button is aria-disabled, so it keeps the focus (AI-10).</summary>
    private static bool IsBusy(IRenderedComponent<AiAssistanceSection> cut, string testId) =>
        cut.Find($"[data-testid='{testId}']").GetAttribute("aria-disabled") == "true";

    private static void ShowKey(IRenderedComponent<AiAssistanceSection> cut, string expected)
    {
        cut.Find("[data-testid='ai-agent-key-show']").Click();
        cut.WaitForAssertion(() => Assert.Equal(expected, cut.Find("[data-testid='ai-agent-key-value']").TextContent));
    }

    private async Task<string?> StoredKeyAsync(string agentId)
    {
        if (!await _vault.HasKeyAsync(agentId)) return null;
        using var key = await _vault.UnwrapForCallAsync(agentId);
        return key.Value;
    }

    // ── AI-1: a shown key belongs to one agent ──────────────────────────────────────

    [Fact]
    public async Task Delete_pressed_on_another_agent_and_cancelled_does_not_show_the_first_agents_key_under_it()
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var bravo = await SeedAsync("Bravo", "BRAVO-SECRET");
        _dialogs.ConfirmAnswer = _ => false;
        var cut = RenderOn(alpha);
        ShowKey(cut, "ALPHA-SECRET");

        Item(cut, bravo).KeyDown("Delete");

        Assert.Contains("Delete Bravo", Assert.Single(_dialogs.Confirms).Message);
        cut.WaitForAssertion(() => Assert.Equal("Bravo", Title(cut)));
        Assert.DoesNotContain("ALPHA-SECRET", cut.Markup);
        Assert.Single(cut.FindAll("[data-testid='ai-agent-key-show']"));

        Item(cut, alpha).Click();
        Assert.DoesNotContain("ALPHA-SECRET", cut.Markup);   // hidden, not kept for the way back
    }

    [Fact]
    public async Task A_key_that_is_read_late_does_not_open_in_the_form_of_another_agent()
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var bravo = await SeedAsync("Bravo", "BRAVO-SECRET");
        var cut = RenderOn(alpha);
        cut.Find("[data-testid='ai-agent-edit']").Click();
        _crypto.Hold();
        cut.Find("[data-testid='ai-agent-key-toggle']").Click();   // the browser is still unwrapping…
        cut.Find("[data-testid='ai-agent-cancel']").Click();
        Item(cut, bravo).Click();
        cut.Find("[data-testid='ai-agent-edit']").Click();

        await cut.InvokeAsync(_crypto.Release);

        cut.WaitForAssertion(() => Assert.False(IsBusy(cut, "ai-agent-key-toggle")));
        Assert.DoesNotContain("ALPHA-SECRET", cut.Markup);
        Assert.Single(cut.FindAll("form input[type=password]"));
    }

    /// <summary>Show and at once Edit: the key that is read now is the one a new key replaces, so it must not be on screen after Save.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stored_key_that_is_read_late_is_not_shown_after_a_new_key_was_saved(bool readBeforeSave)
    {
        var agent = await SeedAsync("Alpha", "OLD-SECRET");
        var cut = RenderOn(agent);
        _crypto.Hold();
        cut.Find("[data-testid='ai-agent-key-show']").Click();
        cut.Find("[data-testid='ai-agent-edit']").Click();
        cut.Find("form input[type=password]").Change("NEW-SECRET");

        if (readBeforeSave) await cut.InvokeAsync(_crypto.Release);
        Save(cut);
        if (!readBeforeSave) await cut.InvokeAsync(_crypto.Release);

        cut.WaitForAssertion(() => Assert.False(IsBusy(cut, "ai-agent-key-show")));
        Assert.DoesNotContain("OLD-SECRET", cut.Markup);
        ShowKey(cut, "NEW-SECRET");
    }

    // ── AI-3: a test that ends after the agent was changed or deleted ───────────────

    private static readonly AiConnectionTestResult Ok = new(true, "Connected — it answered in 7 ms.", 7);
    private static readonly AiConnectionTestResult TimedOut = new(false, "The provider did not answer within 30 seconds.", 0);

    /// <summary>Starts Test connection in the details of the selected agent and returns the running call.</summary>
    private GatedTester.Call StartTest(IRenderedComponent<AiAssistanceSection> cut)
    {
        cut.Find("[data-testid='ai-agent-test']").Click();
        return _tester.Calls[^1];
    }

    private static Task AnswerAsync(IRenderedComponent<AiAssistanceSection> cut, GatedTester.Call call, AiConnectionTestResult result) =>
        cut.InvokeAsync(() => call.Answer.SetResult(result));

    private static void Save(IRenderedComponent<AiAssistanceSection> cut)
    {
        cut.Find("form").Submit();
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']")));
    }

    [Fact]
    public async Task An_agent_edited_while_its_test_runs_keeps_the_edit_and_the_new_key()
    {
        var agent = await SeedAsync("Company AI", "OLD-KEY");
        var cut = RenderOn(agent);
        var test = StartTest(cut);

        cut.Find("[data-testid='ai-agent-edit']").Click();
        Box(cut, 1).Change("good-model");
        Box(cut, 2).Change("https://two.example.test/v1");
        cut.Find("form input[type=password]").Change("NEW-KEY");
        Save(cut);
        await AnswerAsync(cut, test, TimedOut);

        var stored = Assert.Single(await _vault.ListAsync());
        Assert.Equal("good-model", stored.Model);
        Assert.Equal("https://two.example.test/v1", stored.Endpoint);
        Assert.Equal("NEW-KEY", await StoredKeyAsync(agent.Id));
        Assert.Null(stored.LastCheck);                    // the old server's answer says nothing about the new one
        Assert.Empty(cut.FindAll("[data-testid='ai-agent-test-result']"));
        Assert.Contains("Not tested", Item(cut, agent).TextContent);
        Assert.False(IsBusy(cut, "ai-agent-test"));
    }

    [Fact]
    public async Task An_agent_deleted_while_its_test_runs_stays_deleted()
    {
        var agent = await SeedAsync("Company AI", "OLD-KEY");
        var other = await SeedAsync("Second agent", "OTHER-KEY");
        var cut = RenderOn(agent);
        var test = StartTest(cut);

        cut.Find("[data-testid='ai-agent-delete']").Click();
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid^='ai-agent-item-']")));
        await AnswerAsync(cut, test, Ok);

        Assert.Equal(other.Id, Assert.Single(await _vault.ListAsync()).Id);
        Assert.Single(cut.FindAll("[data-testid^='ai-agent-item-']"));
        Assert.Empty(cut.FindAll("[data-testid='ai-agent-test-result']"));
    }

    /// <summary>The check is recorded in two steps, a read and a write: what the user does between them must not be undone.</summary>
    [Theory]
    [InlineData("delete")]
    [InlineData("key")]
    [InlineData("name")]
    public async Task A_change_made_while_the_result_is_being_recorded_stays(string change)
    {
        var agent = await SeedAsync("Company AI", "OLD-KEY");
        var other = await SeedAsync("Second agent", "OTHER-KEY");
        var cut = RenderOn(agent);
        var test = StartTest(cut);
        if (change != "delete") cut.Find("[data-testid='ai-agent-edit']").Click();
        if (change == "key") cut.Find("form input[type=password]").Change("NEW-KEY");
        if (change == "name") Box(cut, 0).Change("Renamed");
        _db.HoldNextWrite();
        await AnswerAsync(cut, test, Ok);   // its write is on the way

        if (change == "delete") cut.Find("[data-testid='ai-agent-delete']").Click();
        else cut.Find("form").Submit();
        await cut.InvokeAsync(_db.Release);

        if (change == "delete")
        {
            cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid^='ai-agent-item-']")));
            Assert.Equal(other.Id, Assert.Single(await _vault.ListAsync()).Id);
            return;
        }
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']")));
        var stored = (await _vault.ListAsync()).Single(a => a.Id == agent.Id);
        Assert.Equal(change == "name" ? "Renamed" : "Company AI", stored.DisplayName);
        Assert.Equal(change == "name" ? AiAgentCheck.Ready : null, stored.LastCheck?.Status);   // the old key's result is not the new key's
        Assert.Equal(change == "key" ? "NEW-KEY" : "OLD-KEY", await StoredKeyAsync(agent.Id));
    }

    [Fact]
    public async Task A_new_key_saved_while_the_old_one_is_tested_leaves_the_agent_not_tested()
    {
        var agent = await SeedAsync("Company AI", "OLD-KEY");
        var cut = RenderOn(agent);
        var test = StartTest(cut);

        cut.Find("[data-testid='ai-agent-edit']").Click();
        cut.Find("form input[type=password]").Change("NEW-KEY");
        Save(cut);
        await AnswerAsync(cut, test, Ok);

        Assert.Null(Assert.Single(await _vault.ListAsync()).LastCheck);
        Assert.Equal("NEW-KEY", await StoredKeyAsync(agent.Id));
    }

    [Fact]
    public async Task An_agent_renamed_while_its_test_runs_keeps_the_new_name_and_gets_the_result()
    {
        var agent = await SeedAsync("Company AI", "OLD-KEY");
        var cut = RenderOn(agent);
        var test = StartTest(cut);

        cut.Find("[data-testid='ai-agent-edit']").Click();
        Box(cut, 0).Change("Company AI renamed");
        Save(cut);
        await AnswerAsync(cut, test, Ok);

        cut.WaitForAssertion(() => Assert.Contains("answered in 7 ms", cut.Find("[data-testid='ai-agent-test-result']").TextContent));
        var stored = Assert.Single(await _vault.ListAsync());
        Assert.Equal("Company AI renamed", stored.DisplayName);
        Assert.Equal(AiAgentCheck.Ready, stored.LastCheck?.Status);
        Assert.Equal("OLD-KEY", await StoredKeyAsync(agent.Id));
        Assert.Contains("Ready", Item(cut, agent).TextContent);
    }

    [Fact]
    public async Task A_test_does_not_bring_back_what_another_window_changed_or_deleted()
    {
        // This page cannot know: only the store can tell what changed.
        var changed = await SeedAsync("Changed", "OLD-KEY");
        var removed = await SeedAsync("Removed", "GONE-KEY");
        var cut = RenderOn(changed);
        var first = StartTest(cut);
        Item(cut, removed).Click();
        var second = StartTest(cut);
        await _vault.SaveAgentAsync(new AiProviderConfig
        {
            Id = changed.Id, ProviderId = "custom", DisplayName = "Changed", Model = "model-1", Endpoint = "https://two.example.test/v1", CreatedUtc = changed.CreatedUtc,
        }, "NEW-KEY");
        await _vault.RemoveAsync(removed.Id);

        await AnswerAsync(cut, first, Ok);
        await AnswerAsync(cut, second, Ok);

        var stored = Assert.Single(await _vault.ListAsync());
        Assert.Equal("https://two.example.test/v1", stored.Endpoint);
        Assert.Null(stored.LastCheck);
        Assert.Equal("NEW-KEY", await StoredKeyAsync(changed.Id));
        // CA-2: "Testing…" ended without a word.
        Assert.Equal(new[] { "Changed was changed in another window. Test it again.", "Removed was deleted in another window." }, _notifications.Sent.Select(n => n.Text));
    }

    [Fact]
    public async Task Leaving_the_section_ends_its_tests_and_records_nothing()
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var bravo = await SeedAsync("Bravo", "BRAVO-SECRET");
        var cut = RenderOn(alpha);
        var first = StartTest(cut);
        Item(cut, bravo).Click();
        var second = StartTest(cut);

        cut.Instance.Dispose();
        Assert.True(first.Token.IsCancellationRequested);
        Assert.True(second.Token.IsCancellationRequested);
        // A cancelled request ends with an exception, one that was just finished with its answer.
        await cut.InvokeAsync(() => first.Answer.SetException(new TaskCanceledException()));
        await AnswerAsync(cut, second, Ok);

        Assert.All(await _vault.ListAsync(), a => Assert.Null(a.LastCheck));
    }

    // ── AI-23: a result stands under the agent that was tested ──────────────────────

    [Fact]
    public async Task A_result_that_arrives_while_another_agent_is_selected_stays_with_the_tested_one()
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var bravo = await SeedAsync("Bravo", "BRAVO-SECRET");
        var cut = RenderOn(alpha);
        var test = StartTest(cut);
        Assert.Equal("Testing…", cut.Find("[data-testid='ai-agent-test']").TextContent);

        Item(cut, bravo).Click();
        var button = cut.Find("[data-testid='ai-agent-test']");
        Assert.Equal("Test connection", button.TextContent);   // Bravo is not being tested
        Assert.False(IsBusy(cut, "ai-agent-test"));
        await AnswerAsync(cut, test, Ok);

        cut.WaitForAssertion(() => Assert.Contains("Ready", Item(cut, alpha).TextContent));
        Assert.Equal("Bravo", Title(cut));
        Assert.Empty(cut.FindAll("[data-testid='ai-agent-test-result']"));
        Assert.Contains("Not tested", Item(cut, bravo).TextContent);
    }

    [Fact]
    public async Task Two_agents_can_be_tested_at_once_and_each_gets_its_own_result()
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var bravo = await SeedAsync("Bravo", "BRAVO-SECRET");
        var cut = RenderOn(alpha);
        var first = StartTest(cut);
        Item(cut, bravo).Click();
        var second = StartTest(cut);
        Assert.Equal(new[] { alpha.Id, bravo.Id }, _tester.Calls.Select(c => c.Config.Id));

        await AnswerAsync(cut, first, Ok);
        Assert.Equal("Testing…", cut.Find("[data-testid='ai-agent-test']").TextContent);   // Bravo's own is still running
        await AnswerAsync(cut, second, TimedOut);

        cut.WaitForAssertion(() => Assert.Contains("within 30 seconds", cut.Find("[data-testid='ai-agent-test-result']").TextContent));
        Assert.Contains("Ready", Item(cut, alpha).TextContent);
        Assert.Contains("Failed", Item(cut, bravo).TextContent);
    }

    [Fact]
    public async Task A_result_does_not_move_to_the_agent_that_is_opened_for_editing_from_the_list()
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var bravo = await SeedAsync("Bravo", "BRAVO-SECRET");
        var cut = RenderOn(alpha);
        await AnswerAsync(cut, StartTest(cut), Ok);
        cut.WaitForAssertion(() => Assert.Single(cut.FindAll("[data-testid='ai-agent-test-result']")));

        Item(cut, bravo).KeyDown("F2");
        cut.Find("[data-testid='ai-agent-cancel']").Click();

        Assert.Equal("Bravo", Title(cut));
        Assert.Empty(cut.FindAll("[data-testid='ai-agent-test-result']"));
    }

    // ── AI-4: a test in the form counts for the values it tested ────────────────────

    private GatedTester.Call StartFormTest(IRenderedComponent<AiAssistanceSection> cut)
    {
        cut.Find("[data-testid='ai-agent-form-test']").Click();
        return _tester.Calls[^1];
    }

    private static bool HasFormResult(IRenderedComponent<AiAssistanceSection> cut) =>
        cut.FindAll("[data-testid='ai-agent-form-test-result']").Count > 0;

    [Theory]
    [InlineData("model")]
    [InlineData("key")]
    [InlineData("endpoint")]
    public async Task Changing_a_tested_value_removes_the_result_and_the_agent_is_saved_as_not_tested(string what)
    {
        var agent = await SeedAsync("Company AI", "OLD-KEY");
        var cut = RenderOn(agent);
        cut.Find("[data-testid='ai-agent-edit']").Click();
        Box(cut, 1).Change("good-model");
        cut.Find("form input[type=password]").Change("GOOD-KEY");
        await AnswerAsync(cut, StartFormTest(cut), Ok);
        cut.WaitForAssertion(() => Assert.True(HasFormResult(cut)));

        if (what == "model") Box(cut, 1).Change("missing-model");
        else if (what == "key") cut.Find("form input[type=password]").Change("WRONG-KEY");
        else Box(cut, 2).Change("https://two.example.test/v1");

        Assert.False(HasFormResult(cut));
        Save(cut);
        Assert.Null(Assert.Single(await _vault.ListAsync()).LastCheck);
        Assert.Contains("Not tested", Item(cut, agent).TextContent);
    }

    /// <summary>
    /// While typing, not on leaving the box: a result that goes at the press on Save moves the button away from under the mouse,
    /// and the click is lost (review of the UI test fixes). AiAgentFormPressTests presses it in a browser.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Typing_in_a_tested_box_removes_the_result_at_once(int box)
    {
        var agent = await SeedAsync("Company AI", "OLD-KEY");
        var cut = RenderOn(agent);
        cut.Find("[data-testid='ai-agent-edit']").Click();
        await AnswerAsync(cut, StartFormTest(cut), Ok);
        cut.WaitForAssertion(() => Assert.True(HasFormResult(cut)));

        Box(cut, box).Input("https://two.example.test/v");

        Assert.False(HasFormResult(cut));
        // Another server: what the form says about the stored key follows the typing too.
        Assert.Equal(box == 2, cut.Find("form").TextContent.Contains("The stored key belongs to"));
    }

    [Fact]
    public async Task Another_name_does_not_undo_a_test()
    {
        var agent = await SeedAsync("Company AI", "OLD-KEY");
        var cut = RenderOn(agent);
        cut.Find("[data-testid='ai-agent-edit']").Click();
        Box(cut, 1).Change("good-model");
        await AnswerAsync(cut, StartFormTest(cut), Ok);

        Box(cut, 0).Change("Better name");

        Assert.True(HasFormResult(cut));
        Save(cut);
        Assert.Equal(AiAgentCheck.Ready, Assert.Single(await _vault.ListAsync()).LastCheck?.Status);
    }

    [Fact]
    public async Task A_template_picked_while_the_form_test_runs_drops_the_result_of_the_old_values()
    {
        var cut = Render<AiAssistanceSection>();
        cut.Find("[data-testid='ai-template-groq']").Click();
        cut.Find("form input[type=password]").Change("groq-key");
        var test = StartFormTest(cut);
        Assert.True(IsBusy(cut, "ai-agent-form-test"));

        cut.Find("[data-testid='ai-template-openrouter']").Click();
        Assert.False(IsBusy(cut, "ai-agent-form-test"));   // the new values can be tested now
        Assert.True(test.Token.IsCancellationRequested);
        await AnswerAsync(cut, test, Ok);

        Assert.False(HasFormResult(cut));
        Save(cut);
        Assert.Null(Assert.Single(await _vault.ListAsync()).LastCheck);
    }

    [Fact]
    public async Task The_result_of_a_form_that_was_cancelled_does_not_appear_in_the_next_one()
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var bravo = await SeedAsync("Bravo", "BRAVO-SECRET");
        var cut = RenderOn(alpha);
        cut.Find("[data-testid='ai-agent-edit']").Click();
        var test = StartFormTest(cut);
        cut.Find("[data-testid='ai-agent-cancel']").Click();
        Item(cut, bravo).Click();
        cut.Find("[data-testid='ai-agent-edit']").Click();

        await AnswerAsync(cut, test, Ok);

        Assert.False(HasFormResult(cut));
        Save(cut);
        Assert.All(await _vault.ListAsync(), a => Assert.Null(a.LastCheck));
    }

    [Fact]
    public async Task A_form_test_replaced_by_a_newer_one_does_not_answer_for_it()
    {
        var agent = await SeedAsync("Company AI", "OLD-KEY");
        var cut = RenderOn(agent);
        cut.Find("[data-testid='ai-agent-edit']").Click();
        var first = StartFormTest(cut);
        Box(cut, 1).Change("good-model");
        var second = StartFormTest(cut);

        await AnswerAsync(cut, first, TimedOut);
        Assert.False(HasFormResult(cut));
        Assert.True(IsBusy(cut, "ai-agent-form-test"));
        await AnswerAsync(cut, second, Ok);

        cut.WaitForAssertion(() => Assert.Contains("answered in 7 ms", cut.Find("[data-testid='ai-agent-form-test-result']").TextContent));
    }

    // ── AI-18: names of copies, and the list while the form is open ─────────────────

    [Fact]
    public async Task Copies_of_an_agent_with_a_full_length_name_get_names_of_their_own_and_can_be_edited()
    {
        var agent = await SeedAsync("Corporate assistant for the reports team", "KEY");
        Assert.Equal(40, agent.DisplayName.Length);
        var cut = RenderOn(agent);

        for (var n = 2; n <= 4; n++)
        {
            Item(cut, agent).Click();
            cut.Find("[data-testid='ai-agent-duplicate']").Click();
            cut.WaitForAssertion(() => Assert.Equal(n, cut.FindAll("[data-testid^='ai-agent-item-']").Count));
        }

        Assert.Equal(new[]
        {
            "Corporate assistant for the reports team",
            "Corporate assistant for the repor (copy)",
            "Corporate assistant for the rep (copy 2)",
            "Corporate assistant for the rep (copy 3)",
        }, (await _vault.ListAsync()).Select(a => a.DisplayName));

        cut.Find("[data-testid='ai-agent-edit']").Click();   // the last copy is the selected one
        Box(cut, 1).Change("another-model");
        Save(cut);
        Assert.Equal("another-model", (await _vault.ListAsync())[3].Model);
    }

    [Fact]
    public async Task A_double_click_on_duplicate_makes_one_copy()
    {
        var agent = await SeedAsync("Alpha", "KEY");
        var cut = RenderOn(agent);
        _crypto.Hold();   // the first copy is still being written

        cut.Find("[data-testid='ai-agent-duplicate']").Click();
        cut.Find("[data-testid='ai-agent-duplicate']").Click();
        await cut.InvokeAsync(_crypto.Release);

        cut.WaitForAssertion(() => Assert.Equal("Alpha (copy)", Title(cut)));
        Assert.Equal(new[] { "Alpha", "Alpha (copy)" }, (await _vault.ListAsync()).Select(a => a.DisplayName));
    }

    /// <summary>At a person's speed the first copy is made and selected before the second click arrives, which copied the copy.</summary>
    [Fact]
    public async Task The_second_click_of_a_double_click_on_duplicate_does_not_copy_the_copy()
    {
        var agent = await SeedAsync("Alpha", "KEY");
        var cut = RenderOn(agent);

        cut.Find("[data-testid='ai-agent-duplicate']").Click(new MouseEventArgs { Detail = 1 });
        cut.WaitForAssertion(() => Assert.Equal("Alpha (copy)", Title(cut)));
        cut.Find("[data-testid='ai-agent-duplicate']").Click(new MouseEventArgs { Detail = 2 });
        Assert.Equal(2, cut.FindAll("[data-testid^='ai-agent-item-']").Count);

        cut.Find("[data-testid='ai-agent-duplicate']").Click(new MouseEventArgs { Detail = 0 });   // the keyboard
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[data-testid^='ai-agent-item-']").Count));
    }

    [Fact]
    public async Task Enter_held_on_duplicate_makes_one_copy()
    {
        var agent = await SeedAsync("Alpha", "KEY");
        var cut = RenderOn(agent);

        for (var press = 1; press <= 4; press++)
        {
            var at = press;
            cut.Find("[data-testid='ai-agent-duplicate']").KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = at > 1 });
            cut.Find("[data-testid='ai-agent-duplicate']").Click(new MouseEventArgs { Detail = 0 });
            cut.WaitForAssertion(() => Assert.Equal("Alpha (copy)", Title(cut)));
        }

        Assert.Equal(new[] { "Alpha", "Alpha (copy)" }, (await _vault.ListAsync()).Select(a => a.DisplayName));

        cut.Find("[data-testid='ai-agent-duplicate']").Click(new MouseEventArgs { Detail = 1 });   // the next click copies again
        cut.WaitForAssertion(() => Assert.Equal(3, cut.FindAll("[data-testid^='ai-agent-item-']").Count));
    }

    [Fact]
    public async Task A_double_click_on_save_adds_one_agent()
    {
        await SeedAsync("Alpha", "KEY");
        var cut = Render<AiAssistanceSection>();
        cut.Find("[data-testid='ai-agent-add']").Click();
        cut.Find("[data-testid='ai-template-groq']").Click();
        cut.Find("form input[type=password]").Change("groq-key");
        _crypto.Hold(writing: true);   // the key is still being encrypted

        var clicks = new[] { cut.Find("form").SubmitAsync(), cut.Find("form").SubmitAsync() };
        cut.WaitForAssertion(() => Assert.Equal("true", cut.Find("form button[type=submit]").GetAttribute("aria-disabled")));
        cut.Find("[data-testid='ai-agent-cancel']").Click();   // too late: it is being saved, and says so in a moment
        await cut.InvokeAsync(_crypto.Release);
        // To the end of both: the form is gone before the save has read the list again and made the agent the active one.
        await Task.WhenAll(clicks);

        Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']"));
        Assert.Equal(new[] { "Alpha", "Groq" }, (await _vault.ListAsync()).Select(a => a.DisplayName));
        Assert.Equal("Added Groq.", Assert.Single(_notifications.Sent, n => n.Text.Contains("Groq") && !n.Text.StartsWith("Active")).Text);
    }

    [Fact]
    public async Task A_shortened_name_does_not_cut_a_character_in_two()
    {
        // 32 letters, then an emoji of two UTF-16 units across the cut at 33.
        var agent = await SeedAsync(new string('a', 32) + "\U0001F600" + "bbbbbb", "KEY");
        var cut = RenderOn(agent);

        cut.Find("[data-testid='ai-agent-duplicate']").Click();

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll("[data-testid^='ai-agent-item-']").Count));
        Assert.Equal(new string('a', 32) + " (copy)", (await _vault.ListAsync())[1].DisplayName);
    }

    [Fact]
    public async Task Another_agent_opens_from_the_list_while_an_untouched_form_is_open()
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var bravo = await SeedAsync("Bravo", "BRAVO-SECRET");
        var cut = RenderOn(alpha);
        cut.Find("[data-testid='ai-agent-edit']").Click();

        Item(cut, bravo).Click();

        Assert.Empty(_dialogs.Confirms);   // nothing typed, nothing to ask
        Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']"));
        Assert.Equal("Bravo", Title(cut));
    }

    [Theory]
    [InlineData("click")]
    [InlineData("doubleclick")]
    [InlineData("F2")]
    [InlineData("Delete")]
    public async Task Another_agent_in_the_list_asks_before_what_was_typed_in_the_form_is_lost(string how)
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var bravo = await SeedAsync("Bravo", "BRAVO-SECRET");
        var cut = RenderOn(alpha);
        cut.Find("[data-testid='ai-agent-edit']").Click();
        Box(cut, 1).Change("typed-model");
        _dialogs.ConfirmAnswer = _ => false;

        void Press()
        {
            if (how == "click") Item(cut, bravo).Click();
            else if (how == "doubleclick") Item(cut, bravo).DoubleClick();
            else Item(cut, bravo).KeyDown(how);
        }

        Press();
        var asked = Assert.Single(_dialogs.Confirms);
        Assert.Equal("Unsaved changes", asked.Title);
        Assert.Contains("Alpha", asked.Message);
        Assert.Equal("typed-model", Box(cut, 1).GetAttribute("value"));   // still editing Alpha
        Assert.Contains("Edit agent: Alpha", cut.Markup);

        _dialogs.ConfirmAnswer = r => r.Title == "Unsaved changes";   // discard; the Delete question is answered with Cancel
        Press();
        cut.WaitForAssertion(() => Assert.Equal("true", Item(cut, bravo).GetAttribute("aria-current")));
        Assert.Equal(how is "doubleclick" or "F2", cut.Markup.Contains("Edit agent: Bravo"));
        Assert.Equal(2, (await _vault.ListAsync()).Count);
    }

    /// <summary>The settings menu and the top menu dropped the form without a word, while another agent in the list asked.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]   // the keyboard is still in the box (Alt+Left)
    public async Task Another_page_asks_before_what_was_typed_in_the_form_is_lost(bool stillTyping)
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        var cut = RenderOn(alpha);
        cut.Find("[data-testid='ai-agent-edit']").Click();
        Assert.False(cut.HasComponent<UnsavedLock>());

        if (stillTyping) Box(cut, 1).Input("typed-mod");
        else Box(cut, 1).Change("typed-model");
        cut.WaitForAssertion(() => Assert.True(cut.HasComponent<UnsavedLock>()));
        _dialogs.ConfirmAnswer = _ => false;
        nav.NavigateTo("settings/general");
        cut.WaitForAssertion(() => Assert.Equal("Unsaved changes", Assert.Single(_dialogs.Confirms).Title));
        Assert.DoesNotContain("settings/general", nav.Uri);
        cut.Find("[data-testid='ai-agent-form']");

        _dialogs.ConfirmAnswer = _ => true;
        nav.NavigateTo("settings/general");
        cut.WaitForAssertion(() => Assert.EndsWith("settings/general", nav.Uri));
        Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']"));
        Assert.Equal("model-1", Assert.Single(await _vault.ListAsync()).Model);
    }

    [Fact]
    public async Task A_form_without_a_change_or_a_saved_one_lets_the_page_go()
    {
        var alpha = await SeedAsync("Alpha", "ALPHA-SECRET");
        var nav = Services.GetRequiredService<Microsoft.AspNetCore.Components.NavigationManager>();
        var cut = RenderOn(alpha);
        cut.Find("[data-testid='ai-agent-edit']").Click();
        Box(cut, 1).Input("model-1");
        Box(cut, 1).FocusOut();   // typed and taken back
        nav.NavigateTo("settings/general");
        Assert.EndsWith("settings/general", nav.Uri);

        Box(cut, 1).Input("model-2");
        Box(cut, 1).Change("model-2");
        Save(cut);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid='ai-agent-form']")));
        nav.NavigateTo("settings/editor");
        Assert.EndsWith("settings/editor", nav.Uri);
        Assert.Empty(_dialogs.Confirms);
    }

    // ── Fakes ───────────────────────────────────────────────────────────────────────

    /// <summary>A tester whose answers the test gives, in any order; it does not notice a cancelled call by itself.</summary>
    private sealed class GatedTester : IAiConnectionTester
    {
        public sealed record Call(AiProviderConfig Config, string? Key, CancellationToken Token, TaskCompletionSource<AiConnectionTestResult> Answer);

        public List<Call> Calls { get; } = new();

        public Task<AiConnectionTestResult> TestAsync(AiProviderConfig config, string? apiKeyPlain, CancellationToken ct)
        {
            var call = new Call(config, string.IsNullOrEmpty(apiKeyPlain) ? null : apiKeyPlain, ct, new TaskCompletionSource<AiConnectionTestResult>());
            Calls.Add(call);
            return call.Answer.Task;
        }
    }

    /// <summary>The in-memory store, of which one write can be held back; the writes after it go ahead.</summary>
    private sealed class GatedStore : IIndexedDbAdapter
    {
        private readonly InMemoryIndexedDbAdapter _inner = new();
        private TaskCompletionSource? _gate;
        private bool _hold;

        public void HoldNextWrite() => (_gate, _hold) = (new TaskCompletionSource(), true);
        public void Release() => _gate?.SetResult();

        public async Task SetAsync(string store, string key, string valueJson)
        {
            if (_hold)
            {
                _hold = false;
                await _gate!.Task;
            }
            await _inner.SetAsync(store, key, valueJson);
        }

        public string? SelectedUserDatabase => _inner.SelectedUserDatabase;
        public Task<string?> GetAsync(string store, string key) => _inner.GetAsync(store, key);
        public Task DeleteAsync(string store, string key) => _inner.DeleteAsync(store, key);
        public Task<IReadOnlyList<KeyValuePair<string, string>>> ListAsync(string store) => _inner.ListAsync(store);
        public Task ClearAsync(string store) => _inner.ClearAsync(store);
    }

    /// <summary>The in-memory Web Crypto, whose answers can be held back.</summary>
    private sealed class GatedCrypto : IWebCryptoWrapper
    {
        private readonly InMemoryWebCryptoWrapper _inner = new();
        private TaskCompletionSource? _gate;
        private bool _writing;

        /// <summary>Holds back reading a key or, with <paramref name="writing"/>, only writing one.</summary>
        public void Hold(bool writing = false) => (_gate, _writing) = (new TaskCompletionSource(), writing);

        public void Release()
        {
            var gate = _gate;
            _gate = null;
            gate?.SetResult();
        }

        public async Task<WrappedSecret> WrapAsync(string plaintext, string aadString)
        {
            if (_writing && _gate is { } gate) await gate.Task;
            return await _inner.WrapAsync(plaintext, aadString);
        }

        public async Task<string> UnwrapAsync(WrappedSecret wrapped)
        {
            if (!_writing && _gate is { } gate) await gate.Task;
            return await _inner.UnwrapAsync(wrapped);
        }

        public Task<string> Sha256HexAsync(string text) => _inner.Sha256HexAsync(text);
    }

    private sealed class Settings : IAiFeatureSettings
    {
        public Task<AiFeatureSettings> GetAsync() => Task.FromResult(new AiFeatureSettings());
        public Task SetAsync(AiFeatureSettings settings) => Task.CompletedTask;
        public Task<AiPrivacyMode> ResolveModeAsync(string featureId) => Task.FromResult(AiPrivacyMode.FullSchema);
        public Task ResetAsync() => Task.CompletedTask;
        public Task ReloadAsync() => Task.CompletedTask;
    }

    private sealed class Client : IAiClientFactory
    {
        public Task<string> SendAsync(string providerId, AiChatRequest request, CancellationToken ct) => Task.FromResult(string.Empty);
#pragma warning disable CS1998
        public async IAsyncEnumerable<string> StreamAsync(string providerId, AiChatRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) { yield break; }
#pragma warning restore CS1998
        public bool IsOriginAllowed(string providerId, string origin) => true;
        public bool IsBrowserDirectCapable(string providerId) => true;
    }
}
