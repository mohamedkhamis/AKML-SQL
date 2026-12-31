using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>
/// UI test 2026-12-29 (AI-17): Retry replaced what the user had typed since the failure with the failed question. It sends what is in
/// the box, and asks the failed question again only when the box holds nothing else.
/// </summary>
public sealed class AiChatRetryTests : BunitContext
{
    private readonly FakeAiClientFactory _client = new();
    private readonly FakeChatHistoryStore _history = new();

    public AiChatRetryTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IAiClientFactory>(_client);
        Services.AddSingleton<IAiPreference>(new FakeAiPreference("ollama"));
        Services.AddSingleton<IAiFeatureSettings>(new FakeAiFeatureSettings());
        Services.AddSingleton<IChatHistoryStore>(_history);
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
    }

    /// <summary>Asks a question whose answer fails, before the first word or after some of it.</summary>
    private IRenderedComponent<AiChatPanel> FailedQuestion(bool afterSomeText)
    {
        _client.Throw = new AiStreamException(AiStreamFailure.Truncated);
        _client.ThrowAfterText = afterSomeText;
        var cut = Render<AiChatPanel>();
        cut.Find("textarea").Input("First question");
        cut.Find(".akml-chat-send").Click();
        cut.WaitForElement("[data-testid=ai-chat-retry]");
        _client.Throw = null;
        return cut;
    }

    // Found and used on the renderer's own thread: a render of the failed answer may still be on its way.
    private static void Type(IRenderedComponent<AiChatPanel> cut, string text) => cut.InvokeAsync(() => cut.Find("textarea").Input(text));

    private static string Value(IRenderedComponent<AiChatPanel> cut) => cut.Find("textarea").GetAttribute("value") ?? string.Empty;

    private void Retry(IRenderedComponent<AiChatPanel> cut)
    {
        cut.InvokeAsync(() => cut.Find("[data-testid=ai-chat-retry]").Click());
        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, _client.Requests.Count);
            Assert.Empty(cut.FindAll(".akml-chat-thinking"));
        });
    }

    [Fact]
    public void Retry_sends_the_question_as_it_was_rewritten()
    {
        var cut = FailedQuestion(afterSomeText: false);
        Assert.Equal("First question", Value(cut));
        Assert.Equal("Ask the same question again", cut.Find("[data-testid=ai-chat-retry]").GetAttribute("title"));

        Type(cut, "My much better question");
        cut.WaitForAssertion(() => Assert.Equal("Send the question as it is in the box now", cut.Find("[data-testid=ai-chat-retry]").GetAttribute("title")));
        Retry(cut);

        Assert.Equal("My much better question", _client.Requests[1].UserPrompt);
        Assert.Equal(new[] { "My much better question", "It lists databases." }, _history.Saved!.Turns.Select(t => t.Content));
        Assert.Equal(string.Empty, Value(cut));
    }

    [Theory]
    [InlineData("First question")]
    [InlineData("  First question \n")]
    [InlineData("")]
    [InlineData("   ")]
    public void Retry_asks_the_same_question_again_when_the_box_holds_nothing_else(string box)
    {
        var cut = FailedQuestion(afterSomeText: false);
        Type(cut, box);
        Retry(cut);

        Assert.Equal("First question", _client.Requests[1].UserPrompt);
        Assert.Equal(2, _history.Saved!.Turns.Count);
    }

    [Fact]
    public void After_a_broken_off_answer_a_new_question_in_the_box_is_sent_and_nothing_is_thrown_away()
    {
        var cut = FailedQuestion(afterSomeText: true);
        Assert.Equal(string.Empty, Value(cut));

        Type(cut, "Another question");
        Retry(cut);

        Assert.Equal("Another question", _client.Requests[1].UserPrompt);
        Assert.Equal(new[] { "First question", "It lists ", "Another question", "It lists databases." }, _history.Saved!.Turns.Select(t => t.Content));
    }

    [Fact]
    public void After_a_broken_off_answer_an_empty_box_repeats_the_question_in_place()
    {
        var cut = FailedQuestion(afterSomeText: true);
        Retry(cut);

        Assert.Equal("First question", _client.Requests[1].UserPrompt);
        Assert.Equal(new[] { "First question", "It lists databases." }, _history.Saved!.Turns.Select(t => t.Content));
    }

    // ── Review of the fixes: Retry that brings nothing, and the starters ────────────

    public static IEnumerable<object[]> NothingCame() => new[]
    {
        new object[] { new AiStreamException(AiStreamFailure.Empty) },
        new object[] { new System.Net.Http.HttpRequestException("unreachable") },
        new object[] { new AiAgentNeedsKeyException("Work") },
    };

    [Theory]
    [MemberData(nameof(NothingCame))]
    public void A_Retry_without_an_answer_leaves_the_broken_off_answer_as_it_was(Exception failure)
    {
        var cut = FailedQuestion(afterSomeText: true);
        _client.Throw = failure;
        _client.ThrowAfterText = false;
        Retry(cut);

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".akml-chat-turn").Count));
        Assert.Contains("It lists", cut.Find(".akml-chat-role-assistant").TextContent);
        Assert.Single(cut.FindAll("[data-testid=ai-chat-incomplete]"));
        Assert.Equal(string.Empty, Value(cut));   // the question is in the conversation, not a second time in the box

        _client.Throw = null;
        cut.InvokeAsync(() => cut.Find("[data-testid=ai-chat-retry]").Click());
        cut.WaitForAssertion(() => Assert.Equal(new[] { "First question", "It lists databases." }, _history.Saved!.Turns.Select(t => t.Content)));
        Assert.Equal("First question", _client.Requests[2].UserPrompt);
    }

    [Fact]
    public async Task A_Retry_that_is_refused_leaves_the_broken_off_answer_and_its_Retry()
    {
        var cut = FailedQuestion(afterSomeText: true);
        var settings = new AiFeatureSettings { GlobalDefaultMode = AiPrivacyMode.FullyLocal };
        await Services.GetRequiredService<IAiFeatureSettings>().SetAsync(settings);
        await Services.GetRequiredService<IAiPreference>().SetActiveAsync("gemini");

        await cut.InvokeAsync(() => cut.Find("[data-testid=ai-chat-retry]").Click());

        cut.WaitForAssertion(() => Assert.StartsWith("Chat is set to Fully local", cut.Find("[data-testid=ai-chat-error]").TextContent));
        Assert.Equal(2, cut.FindAll(".akml-chat-turn").Count);
        Assert.Single(cut.FindAll("[data-testid=ai-chat-retry]"));
        Assert.Single(_client.Requests);
    }

    [Fact]
    public void Retry_does_not_take_an_earlier_finished_answer_to_the_same_question_away()
    {
        var cut = Render<AiChatPanel>();
        void Ask() => cut.InvokeAsync(() => { cut.Find("textarea").Input("Same question"); cut.Find(".akml-chat-send").Click(); });
        Ask();
        cut.WaitForAssertion(() => Assert.Equal(2, _history.Saved?.Turns.Count));
        _client.Throw = new AiStreamException(AiStreamFailure.Empty);
        Ask();
        cut.WaitForElement("[data-testid=ai-chat-retry]");
        _client.Throw = null;
        cut.InvokeAsync(() => cut.Find("[data-testid=ai-chat-retry]").Click());
        cut.WaitForAssertion(() => Assert.Equal(4, _history.Saved!.Turns.Count));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_starter_question_leaves_what_is_typed_in_the_box(bool fails)
    {
        var cut = FailedQuestion(afterSomeText: false);
        Type(cut, "A long question, rewritten with care");
        if (fails) _client.Throw = new AiStreamException(AiStreamFailure.Empty);

        cut.InvokeAsync(() => cut.FindAll("[data-testid=chat-starter]")[1].Click());

        cut.WaitForAssertion(() =>
        {
            Assert.Equal(2, _client.Requests.Count);
            Assert.Empty(cut.FindAll(".akml-chat-thinking"));
        });
        Assert.Equal(AiChatPanel.StarterQuestions[1], _client.Requests[1].UserPrompt);
        Assert.Equal("A long question, rewritten with care", Value(cut));
    }

    /// <summary>Retry sent the draft, which nobody had asked to send, and the starter question was not asked again.</summary>
    [Fact]
    public void Retry_after_a_failed_starter_asks_the_starter_again_and_leaves_the_draft()
    {
        var cut = Render<AiChatPanel>();
        Type(cut, "half a thought about salaries");
        _client.Throw = new System.Net.Http.HttpRequestException("500");
        cut.InvokeAsync(() => cut.FindAll("[data-testid=chat-starter]")[1].Click());
        cut.WaitForElement("[data-testid=ai-chat-retry]");
        Assert.Equal("Ask the same question again", cut.Find("[data-testid=ai-chat-retry]").GetAttribute("title"));

        cut.InvokeAsync(() => cut.Find("[data-testid=ai-chat-retry]").Click());   // fails too: the draft is still no answer to it
        cut.WaitForAssertion(() => { Assert.Equal(2, _client.Requests.Count); Assert.Empty(cut.FindAll(".akml-chat-thinking")); });
        _client.Throw = null;
        cut.WaitForElement("[data-testid=ai-chat-retry]");
        cut.InvokeAsync(() => cut.Find("[data-testid=ai-chat-retry]").Click());

        cut.WaitForAssertion(() => Assert.Equal(new[] { AiChatPanel.StarterQuestions[1], "It lists databases." }, _history.Saved?.Turns.Select(t => t.Content)));
        Assert.All(_client.Requests, r => Assert.Equal(AiChatPanel.StarterQuestions[1], r.UserPrompt));
        Assert.Equal("half a thought about salaries", Value(cut));
    }

    [Fact]
    public void A_draft_that_changed_since_the_starter_failed_is_what_Retry_sends()
    {
        var cut = Render<AiChatPanel>();
        Type(cut, "half a thought");
        _client.Throw = new System.Net.Http.HttpRequestException("500");
        cut.InvokeAsync(() => cut.FindAll("[data-testid=chat-starter]")[0].Click());
        cut.WaitForElement("[data-testid=ai-chat-retry]");
        _client.Throw = null;

        Type(cut, "a whole thought");
        Retry(cut);

        Assert.Equal("a whole thought", _client.Requests[1].UserPrompt);
    }
}
