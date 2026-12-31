using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>
/// UI test 2026-12-29. AI-6: an answer that never comes, or comes empty, is said and can be retried, in Chat and in Actions; only
/// a cancellation by the panel itself is silent. AI-7: a running answer can be stopped (Stop, or Escape) and what arrived is
/// kept, with the rest of the conversation. Nothing that has the focus is disabled or taken away while an answer runs.
/// </summary>
public sealed class AiStopAndTimeoutTests : BunitContext
{
    /// <summary>One answer: tokens, then an exception, or a wait that only a cancellation ends.</summary>
    private sealed class Script : IAiClientFactory, IAiPromptService
    {
        public string[] Tokens { get; set; } = Array.Empty<string>();
        public Exception? Then { get; set; }
        public bool Hang { get; set; }
        public int Calls { get; private set; }
        public bool Cancelled { get; private set; }

        private async IAsyncEnumerable<string> Run([EnumeratorCancellation] CancellationToken ct)
        {
            Calls++;
            foreach (var token in Tokens) yield return token;
            if (Hang)
            {
                try { await Task.Delay(Timeout.Infinite, ct); }
                catch (OperationCanceledException) { Cancelled = true; throw; }
            }
            await Task.Yield();
            if (Then != null) throw Then;
        }

        public IAsyncEnumerable<string> StreamAsync(string id, AiChatRequest request, CancellationToken ct) => Run(ct);
        public Task<string> SendAsync(string id, AiChatRequest request, CancellationToken ct) => Task.FromResult("");
        public bool IsOriginAllowed(string id, string origin) => true;
        public bool IsBrowserDirectCapable(string id) => true;

        public Task<string> ExplainAsync(string s, CancellationToken ct) => Task.FromResult("");
        public Task<string> FixAsync(string s, string e, int n, CancellationToken ct) => Task.FromResult("");
        public Task<string> OptimizeAsync(string s, CancellationToken ct) => Task.FromResult("");
        public Task<string> TextToSqlAsync(string s, CancellationToken ct) => Task.FromResult("");
        public Task<string> IndexAnalysisAsync(string s, CancellationToken ct) => Task.FromResult("");
        public IAsyncEnumerable<string> ExplainStreamAsync(string s, CancellationToken ct) => Run(ct);
        public IAsyncEnumerable<string> FixStreamAsync(string s, string e, int n, CancellationToken ct) => Run(ct);
        public IAsyncEnumerable<string> OptimizeStreamAsync(string s, CancellationToken ct) => Run(ct);
        public IAsyncEnumerable<string> TextToSqlStreamAsync(string s, CancellationToken ct) => Run(ct);
        public IAsyncEnumerable<string> IndexAnalysisStreamAsync(string s, CancellationToken ct) => Run(ct);
    }

    private readonly Script _script = new();
    private readonly FakeChatHistoryStore _history = new();

    public AiStopAndTimeoutTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IAiClientFactory>(_script);
        Services.AddSingleton<IAiPromptService>(_script);
        Services.AddSingleton<IAiPreference>(new FakeAiPreference("ollama"));
        Services.AddSingleton<IAiFeatureSettings>(new FakeAiFeatureSettings());
        Services.AddSingleton<IChatHistoryStore>(_history);
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
    }

    /// <summary>What HttpClient throws at its time limit: a cancellation nobody asked for.</summary>
    private static Exception HttpTimeout() => new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout.", new TimeoutException());

    // Found and used on the renderer's own thread: a render of the answer before may still be on its way.
    private static void Ask(IRenderedComponent<AiChatPanel> cut, string question) => cut.InvokeAsync(() =>
    {
        cut.Find("textarea").Input(question);
        cut.Find(".akml-chat-send").Click();
    });

    private static string Value(IRenderedComponent<AiChatPanel> cut) => cut.Find("textarea").GetAttribute("value") ?? string.Empty;

    private static AngleSharp.Dom.IElement Action(IRenderedComponent<AiPanel> cut, string name) =>
        cut.FindAll(".akml-ai-buttons button").Single(b => b.TextContent.Trim() == name);

    // ── AI-6 ────────────────────────────────────────────────────────────────────────

    public static IEnumerable<object[]> NoAnswers() => new[]
    {
        new object[] { "timeout", "No answer from the provider" },
        new object[] { "typed-timeout", "No answer from the provider after 100 seconds." },
        new object[] { "empty", "The provider sent an empty answer." },
    };

    private static Exception Failure(string kind) => kind switch
    {
        "timeout" => HttpTimeout(),
        "typed-timeout" => new AiStreamException(AiStreamFailure.TimedOut, waited: TimeSpan.FromSeconds(100)),
        _ => new AiStreamException(AiStreamFailure.Empty),
    };

    [Theory]
    [MemberData(nameof(NoAnswers))]
    public void Chat_says_that_no_answer_came_keeps_the_question_and_offers_Retry(string kind, string expected)
    {
        _script.Then = Failure(kind);
        var cut = Render<AiChatPanel>();

        Ask(cut, "What is slow?");

        cut.WaitForAssertion(() => Assert.StartsWith(expected, cut.Find("[data-testid=ai-chat-error]").TextContent));
        Assert.DoesNotContain("cancel", cut.Find("[data-testid=ai-chat-error]").TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("What is slow?", Value(cut));

        _script.Then = null;
        _script.Tokens = new[] { "The scan is." };
        cut.Find("[data-testid=ai-chat-retry]").Click();
        cut.WaitForAssertion(() => Assert.Contains("The scan is.", cut.Markup));
        Assert.Empty(cut.FindAll("[data-testid=ai-chat-error]"));
    }

    [Theory]
    [MemberData(nameof(NoAnswers))]
    public void Actions_says_that_no_answer_came_and_offers_Retry(string kind, string expected)
    {
        _script.Then = Failure(kind);
        var cut = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "SELECT 1"));

        Action(cut, "Explain").Click();

        cut.WaitForAssertion(() => Assert.StartsWith(expected, cut.Find("[data-testid=ai-error]").TextContent));
        _script.Then = null;
        _script.Tokens = new[] { "It selects 1." };
        cut.Find("[data-testid=ai-retry]").Click();
        cut.WaitForAssertion(() => Assert.Contains("It selects 1.", cut.Markup));
        Assert.Empty(cut.FindAll("[data-testid=ai-error]"));
    }

    // ── AI-7: Chat ──────────────────────────────────────────────────────────────────

    private IRenderedComponent<AiChatPanel> ChatWithOneAnswerAndASecondRunning(params string[] tokens)
    {
        _script.Tokens = new[] { "First answer." };
        var cut = Render<AiChatPanel>();
        Ask(cut, "First question");
        cut.WaitForAssertion(() =>
        {
            Assert.Contains("First answer.", cut.Markup);
            Assert.Empty(cut.FindAll(".akml-chat-thinking"));
        });

        _script.Tokens = tokens;
        _script.Hang = true;
        Ask(cut, "Second question");
        cut.WaitForAssertion(() => Assert.Equal(2, _script.Calls));
        return cut;
    }

    [Fact]
    public void While_an_answer_runs_Send_is_Stop_and_nothing_focused_is_disabled()
    {
        var cut = ChatWithOneAnswerAndASecondRunning("Half ");

        var stop = cut.Find(".akml-chat-send");
        Assert.Equal("Stop", stop.TextContent.Trim());
        Assert.Equal("Stop the answer (Esc)", stop.GetAttribute("title"));
        Assert.False(stop.HasAttribute("disabled"));
        Assert.Null(stop.GetAttribute("aria-disabled"));
        Assert.False(cut.Find("textarea").HasAttribute("disabled"));   // a disabled box drops the focus, and Escape with it
        Assert.True(cut.Find("textarea").HasAttribute("readonly"));
    }

    [Theory]
    [InlineData("click")]
    [InlineData("escape in the box")]
    [InlineData("escape on the button")]
    public void Stop_ends_the_answer_and_keeps_the_conversation_and_what_arrived(string how)
    {
        var cut = ChatWithOneAnswerAndASecondRunning("Half an answer ");

        if (how == "click") cut.Find(".akml-chat-send").Click();
        else if (how == "escape in the box") cut.Find("textarea").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        else cut.Find(".akml-chat-send").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        cut.WaitForAssertion(() => Assert.Equal("Send", cut.Find(".akml-chat-send").TextContent.Trim()));
        Assert.True(_script.Cancelled);
        Assert.Equal(4, cut.FindAll(".akml-chat-turn").Count);
        Assert.Contains("Half an answer", cut.Markup);
        Assert.Contains("stopped", cut.Find("[data-testid=ai-chat-incomplete]").TextContent);
        Assert.StartsWith("Stopped", cut.Find("[data-testid=chat-stopped]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=ai-chat-error]"));
        Assert.Equal(4, _history.Saved!.Turns.Count);
        Assert.False(cut.Find("textarea").HasAttribute("readonly"));
    }

    [Fact]
    public void Stop_before_the_first_word_puts_the_question_back_and_keeps_the_conversation()
    {
        var cut = ChatWithOneAnswerAndASecondRunning();

        cut.Find(".akml-chat-send").Click();

        cut.WaitForAssertion(() => Assert.Equal("Second question", Value(cut)));
        Assert.Equal(2, cut.FindAll(".akml-chat-turn").Count);
        Assert.Contains("Your question is back in the box", cut.Find("[data-testid=chat-stopped]").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=ai-chat-error]"));
    }

    [Fact]
    public async Task The_second_click_of_a_double_click_does_nothing()
    {
        // On Send it would stop the answer just asked for; on Stop it would send the question that came back.
        var cut = ChatWithOneAnswerAndASecondRunning();
        cut.Find(".akml-chat-send").Click(new MouseEventArgs { Detail = 2 });
        Assert.False(_script.Cancelled);

        cut.Find(".akml-chat-send").Click(new MouseEventArgs { Detail = 1 });
        cut.WaitForAssertion(() =>
        {
            Assert.Equal("Second question", Value(cut));
            Assert.Equal("Send", cut.Find(".akml-chat-send").TextContent.Trim());
        });
        await cut.InvokeAsync(() => cut.Find(".akml-chat-send").Click(new MouseEventArgs { Detail = 2 }));   // behind the last render of the stopped answer
        Assert.Equal(2, _script.Calls);
    }

    [Fact]
    public void Escape_without_a_running_answer_keeps_what_is_typed()
    {
        var cut = Render<AiChatPanel>();
        cut.Find("textarea").Input("half a question");
        cut.Find("textarea").KeyDown(new KeyboardEventArgs { Key = "Escape" });
        Assert.Equal("half a question", Value(cut));
        Assert.Empty(cut.FindAll("[data-testid=chat-stopped]"));
    }

    // ── Review of the fixes: leaving the chat, Escape everywhere, a long silence ────

    [Fact]
    public async Task Leaving_the_chat_keeps_the_question_and_what_arrived()
    {
        ChatWithOneAnswerAndASecondRunning("Half an answer ");
        await DisposeComponentsAsync();   // the Actions tab, or another page

        Assert.True(SpinWait.SpinUntil(() => _script.Cancelled, TimeSpan.FromSeconds(10)));
        Assert.Equal(new[] { "First question", "First answer.", "Second question", "Half an answer " }, _history.Saved!.Turns.Select(t => t.Content));
        Assert.Equal(AiChatPanel.StoppedReason, _history.Saved.Turns[3].IncompleteReason);
        Assert.Null(_history.Saved.Draft);

        var scrolls = JSInterop.Invocations["scrollToBottom"].Count;
        var again = Render<AiChatPanel>();
        Assert.Equal(4, again.FindAll(".akml-chat-turn").Count);
        again.WaitForAssertion(() => Assert.True(JSInterop.Invocations["scrollToBottom"].Count > scrolls));   // opens at its end
        Assert.Single(again.FindAll("[data-testid=ai-chat-incomplete]"));
        Assert.Equal(string.Empty, Value(again));
    }

    [Fact]
    public async Task Leaving_the_chat_before_the_first_word_puts_the_question_back_in_the_box()
    {
        ChatWithOneAnswerAndASecondRunning();
        await DisposeComponentsAsync();
        Assert.Equal(2, _history.Saved!.Turns.Count);   // never an empty turn
        Assert.DoesNotContain("Second question", _history.Saved.ToMarkdown());

        var again = Render<AiChatPanel>();
        Assert.Equal("Second question", Value(again));
        Assert.Equal("Your question is back in the box.", again.Find("[data-testid=chat-stopped]").TextContent);

        _script.Hang = false;
        _script.Tokens = new[] { "Second answer." };
        await again.InvokeAsync(() => again.Find(".akml-chat-send").Click());
        again.WaitForAssertion(() => Assert.Equal(4, _history.Saved.Turns.Count));
        Assert.Null(_history.Saved.Draft);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("Second question, rewritten", "Second question, rewritten")]
    public async Task A_question_that_came_back_does_not_come_back_again_as_it_was(string typed, string? kept)
    {
        ChatWithOneAnswerAndASecondRunning();
        await DisposeComponentsAsync();
        Assert.True(SpinWait.SpinUntil(() => _history.Saved?.Draft == "Second question", TimeSpan.FromSeconds(10)));
        Render<AiChatPanel>().Find("textarea").Input(typed);
        await DisposeComponentsAsync();
        Assert.Equal(kept, _history.Saved!.Draft);
        Assert.Equal(2, _history.Saved.Turns.Count);
    }

    [Fact]
    public async Task A_question_that_came_back_failed_and_was_deleted_stays_away()
    {
        // The real store: the fake one hands out the very object the chat changes.
        var store = new ChatHistoryStore(new InMemoryIndexedDbAdapter());
        Services.AddSingleton<IChatHistoryStore>(store);
        await store.SaveAsync(new ChatConversation { Id = "c", Draft = "Second question" });
        _script.Then = Failure("empty");
        var cut = Render<AiChatPanel>();
        cut.WaitForAssertion(() => Assert.Equal("Second question", Value(cut)));

        await cut.InvokeAsync(() => cut.Find(".akml-chat-send").Click());
        cut.WaitForElement("[data-testid=ai-chat-error]");
        cut.WaitForAssertion(() =>   // again after a render: the box may just have got a new handler, and the input is then lost
        {
            cut.Find("textarea").Input("");
            Assert.Equal("", Value(cut));
        });
        await DisposeComponentsAsync();

        Assert.Null((await store.GetAsync())!.Draft);
    }

    [Fact]
    public async Task Leaving_the_chat_when_nothing_runs_writes_nothing()
    {
        Render<AiChatPanel>();
        await DisposeComponentsAsync();
        Assert.Null(_history.Saved);
    }

    [Fact]
    public void Stop_after_Retry_brings_the_earlier_answer_back()
    {
        _script.Tokens = new[] { "Half an answer " };
        _script.Then = new AiStreamException(AiStreamFailure.Truncated);
        var cut = Render<AiChatPanel>();
        Ask(cut, "First question");
        cut.WaitForElement("[data-testid=ai-chat-retry]");

        _script.Tokens = Array.Empty<string>();
        _script.Hang = true;
        cut.InvokeAsync(() => cut.Find("[data-testid=ai-chat-retry]").Click());
        cut.WaitForAssertion(() => Assert.Equal(2, _script.Calls));
        cut.InvokeAsync(() => cut.Find(".akml-chat-send").Click());

        cut.WaitForAssertion(() => Assert.Equal("Stopped. The earlier answer is back.", cut.Find("[data-testid=chat-stopped]").TextContent));
        Assert.Equal(2, cut.FindAll(".akml-chat-turn").Count);
        Assert.Contains("Half an answer", cut.Find(".akml-chat-role-assistant").TextContent);
        Assert.Equal(string.Empty, Value(cut));
        Assert.Single(cut.FindAll("[data-testid=ai-chat-retry]"));
    }

    [Theory]
    [InlineData(".akml-chat-log")]       // a click in an answer puts the focus on the panel
    [InlineData(".akml-chat-copy")]
    [InlineData(".akml-chat")]
    public void Escape_stops_the_answer_from_anywhere_in_the_chat(string from)
    {
        var cut = ChatWithOneAnswerAndASecondRunning("Half ");
        Assert.Equal("-1", cut.Find(".akml-chat").GetAttribute("tabindex"));
        Assert.Equal("-1", cut.Find(".akml-chat-log").GetAttribute("tabindex"));   // the log itself, or Page Up would not scroll it
        cut.InvokeAsync(() => cut.Find(from).KeyDown(new KeyboardEventArgs { Key = "Escape" }));
        cut.WaitForAssertion(() => Assert.True(_script.Cancelled));
    }

    [Fact]
    public void Escape_that_closes_the_agent_list_does_not_stop_the_answer()
    {
        var vault = new FakeAiKeyVault();
        vault.Configs.Add(new AiProviderConfig { Id = "ollama", ProviderId = "ollama", DisplayName = "Local", Model = "m", Enabled = true });
        Services.AddSingleton<IAiKeyVault>(vault);
        var cut = ChatWithOneAnswerAndASecondRunning("Half ");

        cut.InvokeAsync(() => cut.Find("select").KeyDown(new KeyboardEventArgs { Key = "Escape" }));
        Assert.False(_script.Cancelled);

        cut.InvokeAsync(() => cut.Find("textarea").KeyDown(new KeyboardEventArgs { Key = "Escape" }));
        cut.WaitForAssertion(() => Assert.True(_script.Cancelled));
    }

    [Theory]
    [InlineData]
    [InlineData("Half ")]
    public void A_long_silence_is_said_and_does_not_end_the_call(params string[] tokens)
    {
        _script.Tokens = tokens;
        _script.Hang = true;
        var chat = Render<AiChatPanel>(p => p.Add(x => x.SilenceAfter, TimeSpan.FromMilliseconds(50)));
        Ask(chat, "What is slow?");
        chat.WaitForElement("[role=status] [data-testid=chat-silent]");
        var actions = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "SELECT 1").Add(x => x.SilenceAfter, TimeSpan.FromMilliseconds(50)));
        Action(actions, "Explain").Click();
        actions.WaitForElement("[role=status] [data-testid=ai-silent]");
        Assert.False(_script.Cancelled);

        chat.InvokeAsync(() => chat.Find(".akml-chat-send").Click());
        chat.WaitForAssertion(() => Assert.Empty(chat.FindAll("[data-testid=chat-silent]")));
        actions.InvokeAsync(() => actions.Find("[data-testid=ai-stop]").Click());
        actions.WaitForAssertion(() => Assert.Empty(actions.FindAll("[data-testid=ai-silent]")));
    }

    [Fact]
    public async Task Silence_ends_when_something_arrives()
    {
        var told = new TaskCompletionSource();
        using var silence = new AiSilence(TimeSpan.FromMilliseconds(30), () => { told.TrySetResult(); return Task.CompletedTask; });
        await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(silence.IsLong);
        silence.Dispose();
        Assert.False(silence.IsLong);

        using var talking = new AiSilence(TimeSpan.FromHours(1), () => Task.CompletedTask);
        talking.Heard();
        Assert.False(talking.IsLong);
    }

    // ── AI-7: Actions ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)]
    [InlineData(".akml-ai-buttons .akml-btn")]
    [InlineData(".akml-ai-result")]   // a click in the result puts the focus on the panel
    [InlineData(".akml-ai-panel")]
    public void Actions_can_be_stopped_and_keep_the_partial_result(string? escapeFrom)
    {
        _script.Tokens = new[] { "Half a result " };
        _script.Hang = true;
        var cut = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "SELECT 1").Add(x => x.SilenceAfter, TimeSpan.FromMilliseconds(50)));
        Action(cut, "Explain").Click();
        cut.WaitForElement(".akml-ai-result");   // the words that came last are shown although no other follows
        var stop = cut.WaitForElement("[data-testid=ai-stop]");

        // The pressed button keeps the focus: aria-disabled, and a click on any action starts nothing.
        Assert.False(Action(cut, "Explain").HasAttribute("disabled"));
        Assert.Equal("true", Action(cut, "Explain").GetAttribute("aria-disabled"));
        Action(cut, "Optimize").Click();
        Assert.Equal(1, _script.Calls);

        Assert.Equal("-1", cut.Find(".akml-ai-panel").GetAttribute("tabindex"));
        if (escapeFrom != null) cut.InvokeAsync(() => cut.Find(escapeFrom).KeyDown(new KeyboardEventArgs { Key = "Escape" }));
        else stop.Click();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=ai-stop]")));
        Assert.True(_script.Cancelled);
        Assert.Equal("Stopped. The result below is incomplete.", cut.Find("[data-testid=ai-stopped]").TextContent.Trim());
        Assert.Contains("Half a result", cut.Find(".akml-ai-result").TextContent);
        Assert.Empty(cut.FindAll("[data-testid=ai-error]"));
        Assert.Null(Action(cut, "Explain").GetAttribute("aria-disabled"));
    }

    [Fact]
    public void An_action_stopped_before_the_first_word_leaves_no_result()
    {
        _script.Hang = true;
        var cut = Render<AiPanel>(p => p.Add(x => x.SelectedSql, "SELECT 1"));
        Action(cut, "Explain").Click();
        cut.WaitForElement("[data-testid=ai-stop]").Click();

        cut.WaitForAssertion(() => Assert.Equal("Stopped.", cut.Find("[data-testid=ai-stopped]").TextContent.Trim()));
        Assert.Empty(cut.FindAll(".akml-ai-result"));
    }
}
