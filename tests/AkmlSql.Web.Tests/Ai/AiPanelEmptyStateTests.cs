using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Ai;

/// <summary>
/// UI review 2026-12-03 (IT8, TH10, TH7) — with no AI agent the two tabs of the AI panel say so the same way: the shared
/// empty state (spec 041 FR-088) with one title and the way to add an agent. Before, the Chat tab put an orange
/// sentence (3.25:1 in light) into its header beside a heading squeezed onto two lines, and left the tab empty.
/// Both panel headings are h2: they follow the page's h1 (axe: heading-order).
/// </summary>
public sealed class AiPanelEmptyStateTests : BunitContext
{
    private sealed class Prompts : IAiPromptService
    {
        public Task<string> ExplainAsync(string s, CancellationToken ct) => Task.FromResult("");
        public Task<string> FixAsync(string s, string e, int n, CancellationToken ct) => Task.FromResult("");
        public Task<string> OptimizeAsync(string s, CancellationToken ct) => Task.FromResult("");
        public Task<string> TextToSqlAsync(string s, CancellationToken ct) => Task.FromResult("");
        public Task<string> IndexAnalysisAsync(string s, CancellationToken ct) => Task.FromResult("");
        public IAsyncEnumerable<string> ExplainStreamAsync(string s, CancellationToken ct) => Empty();
        public IAsyncEnumerable<string> FixStreamAsync(string s, string e, int n, CancellationToken ct) => Empty();
        public IAsyncEnumerable<string> OptimizeStreamAsync(string s, CancellationToken ct) => Empty();
        public IAsyncEnumerable<string> TextToSqlStreamAsync(string s, CancellationToken ct) => Empty();
        public IAsyncEnumerable<string> IndexAnalysisStreamAsync(string s, CancellationToken ct) => Empty();
#pragma warning disable CS1998
        private static async IAsyncEnumerable<string> Empty() { yield break; }
#pragma warning restore CS1998
    }

    private void Use(string activeAgent)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddSingleton<IAiClientFactory>(new FakeAiClientFactory());
        Services.AddSingleton<IAiPreference>(new FakeAiPreference(activeAgent));
        Services.AddSingleton<IAiFeatureSettings>(new FakeAiFeatureSettings());
        Services.AddSingleton<IChatHistoryStore>(new FakeChatHistoryStore());
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<INotificationService>(new FakeNotificationService());
        Services.AddSingleton<IAiPromptService>(new Prompts());
    }

    [Fact]
    public void With_no_agent_the_Chat_tab_shows_the_shared_empty_state_with_the_way_to_add_one()
    {
        Use(activeAgent: "");
        var cut = Render<AiChatPanel>();

        var empty = cut.Find("[data-testid=chat-no-agent]");
        Assert.Contains("akml-empty", empty.ClassList);
        Assert.Equal("No AI agent configured", empty.QuerySelector(".akml-empty-title")!.TextContent);
        Assert.Equal("settings/ai-assistance", empty.QuerySelector("a")!.GetAttribute("href"));
        // Nothing of it is left in the header, where it squeezed the heading onto two lines.
        Assert.Empty(cut.FindAll(".akml-chat-no-provider"));
        Assert.Null(cut.Find(".akml-chat-header").QuerySelector("a"));
        Assert.Empty(cut.FindAll("textarea"));
    }

    [Fact]
    public void Both_tabs_name_the_missing_agent_with_the_same_words()
    {
        Use(activeAgent: "");
        var chat = Render<AiChatPanel>().Find(".akml-empty-title").TextContent;
        var actions = Render<AiPanel>().Find("[data-testid=ai-empty] .akml-empty-title").TextContent;

        Assert.Equal(actions, chat);
        Assert.Equal("No AI agent configured", actions);   // Settings calls them agents (spec 037)
    }

    [Fact]
    public void With_an_agent_the_Chat_tab_shows_no_missing_agent_state()
    {
        Use(activeAgent: "anthropic");
        var cut = Render<AiChatPanel>();

        Assert.Empty(cut.FindAll("[data-testid=chat-no-agent]"));
        Assert.Single(cut.FindAll("textarea"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("anthropic")]
    public void The_panel_headings_are_second_level_so_they_follow_the_page_heading(string activeAgent)
    {
        Use(activeAgent);

        var chat = Render<AiChatPanel>();
        Assert.Equal("AI chat", chat.Find(".akml-chat-header h2").TextContent);
        Assert.Empty(chat.FindAll("h3"));

        var actions = Render<AiPanel>();
        Assert.Equal("AI assistance", actions.Find(".akml-ai-header h2").TextContent);
        Assert.Empty(actions.FindAll(".akml-ai-header h3"));
    }
}
