using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Services;
using AkmlSql.Web.Services.Settings;
using AkmlSql.Web.Shared;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Xunit;
using StylesPage = AkmlSql.Web.Pages.Styles;

namespace AkmlSql.Web.Tests.Settings;

/// <summary>
/// UI test 2026-12-29, CA-4: with the browser's storage full, choosing another style, Connect in Settings, a question in the AI chat and
/// deleting an AI agent ended in "Something went wrong. Reload the page to try again."
/// </summary>
public sealed class FullStorageTests : BunitContext
{
    private const string Quota = "QuotaExceededError: The current transaction exceeded its quota limitations.";

    private readonly RecordingIndexedDbAdapter _db = new() { RefusesDeletes = false };
    private readonly NotificationService _notes = new();
    private readonly SettingsStorage _settings;

    public FullStorageTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _settings = new SettingsStorage(_db, _notes);
    }

    [Fact]
    public async Task The_chosen_style_is_used_for_this_visit_and_one_message_says_so()
    {
        var store = new ProfileStore(_db, null, _notes, _settings);
        int told = 0;
        store.StylesChanged += () => told++;
        _db.Refusal = Quota;

        await store.SetActiveIdAsync("builtin.collapsed");

        Assert.Equal("builtin.collapsed", await store.GetActiveIdAsync());
        Assert.Equal(1, told);   // the editor's picker and Settings › Format show it
        Assert.Equal(SettingsStorage.FullText, Assert.Single(_notes.Visible).Text);
        Assert.Equal(ProfileStore.DefaultActiveId, await new ProfileStore(_db).GetActiveIdAsync());   // the next visit

        _db.Refusal = null;
        await store.SetActiveIdAsync("builtin.default");
        Assert.Equal("builtin.default", await new ProfileStore(_db).GetActiveIdAsync());
        Assert.Empty(_notes.Visible);
    }

    [Fact]
    public async Task A_style_itself_that_cannot_be_stored_is_still_refused()
    {
        var store = new ProfileStore(_db, null, _notes, _settings);
        var style = (await store.GetDocumentAsync("builtin.khamis"))!.Clone();
        style.Name = "Mine";
        _db.Refusal = Quota;

        await Assert.ThrowsAsync<JSException>(() => store.SaveDocumentAsync(null, style));
        Assert.DoesNotContain(await store.ListAsync(), s => s.Name == "Mine");
    }

    [Fact]
    public async Task The_connection_used_last_is_remembered_for_this_visit_and_a_connection_that_is_not_saved_says_why()
    {
        var store = new SavedSqlConnectionStore(_db, null, _settings);
        await store.AddAsync(new SavedSqlConnection { Id = "a", Name = "Office", Server = "localhost" });
        _db.Refusal = Quota;

        await store.SetActiveIdAsync("a");
        Assert.Equal("a", await store.GetActiveIdAsync());

        var add = await Assert.ThrowsAsync<InvalidOperationException>(() => store.AddAsync(new SavedSqlConnection { Id = "b", Name = "Second", Server = "localhost" }));
        Assert.Equal("This browser's storage is full, so “Second” was not saved.", add.Message);
        Assert.Equal("a", Assert.Single(await store.ListAsync()).Id);
        var change = await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateAsync(new SavedSqlConnection { Id = "a", Name = "Office 2", Server = "localhost" }));
        Assert.Contains("“Office 2” was not saved", change.Message);
    }

    [Fact]
    public async Task An_agent_and_its_key_are_deleted_also_when_nothing_can_be_stored()
    {
        var vault = new AiKeyVault(_db, new InMemoryWebCryptoWrapper());
        await vault.SetKeyAsync("openai", new AiProviderConfig { Model = "x" }, "sk-test");
        _db.Refusal = Quota;

        await vault.RemoveAsync("openai");

        Assert.Empty(await vault.ListAsync());
        Assert.False(await vault.HasKeyAsync("openai"));
    }

    [Fact]
    public async Task The_chat_goes_on_and_says_that_the_conversation_is_not_kept()
    {
        ChatServices();
        _db.Refusal = Quota;
        var cut = Render<AiChatPanel>();
        Ask(cut, "First question");

        var note = cut.WaitForElement("[data-testid=chat-not-kept]");
        Assert.Contains("This browser's storage is full", note.TextContent);
        Assert.False(cut.Find("textarea").HasAttribute("disabled"));

        await DisposeComponentsAsync();   // Settings and back
        cut = Render<AiChatPanel>();
        Assert.Contains("First question", cut.Markup);
        Assert.NotEmpty(cut.FindAll("[data-testid=chat-not-kept]"));

        _db.Refusal = null;
        Ask(cut, "Second question");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[data-testid=chat-not-kept]")));
        Assert.Equal(4, (await new ChatHistoryStore(_db).GetAsync())!.Turns.Count);
    }

    /// <summary>The question that goes back into the box is stored without a conversation: there is no Export button then.</summary>
    [Theory]
    [InlineData(Quota, "This browser's storage is full, so what you type here is kept only until you reload or close this page.")]
    [InlineData("AbortError: The write was not stored.", "This browser could not store what you typed, so it is kept only until you reload or close this page.")]
    public async Task A_question_without_a_conversation_is_not_said_to_be_exported(string refusal, string said)
    {
        ChatServices();
        _db.Refusal = refusal;
        await Services.GetRequiredService<IChatHistoryStore>().SaveAsync(new ChatConversation { Draft = "my long question" });

        var cut = Render<AiChatPanel>();

        Assert.Equal(said, cut.WaitForElement("[data-testid=chat-not-kept]").TextContent);
        Assert.Equal("my long question", cut.Find("textarea").GetAttribute("value"));
        Assert.DoesNotContain("Export", cut.Markup);
    }

    [Fact]
    public async Task New_chat_works_when_nothing_can_be_stored()
    {
        ChatServices();
        var cut = Render<AiChatPanel>();
        Ask(cut, "First question");
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".akml-chat-thinking")));
        _db.Refusal = Quota;

        await cut.Find("[data-testid=chat-new]").ClickAsync(new());

        Assert.NotEmpty(cut.FindAll("[data-testid=chat-empty]"));
        Assert.Empty(cut.FindAll("[data-testid=chat-not-kept]"));   // it is deleted, and there is nothing to keep
        Assert.Null(await new ChatHistoryStore(_db).GetAsync());
    }

    [Fact]
    public async Task Set_active_does_not_hide_that_the_changed_style_was_not_saved()
    {
        var store = new ProfileStore(_db, null, _notes, _settings);
        Services.AddSingleton<IProfileStore>(store);
        Services.AddSingleton<IFormatterService>(new FormatterService());
        Services.AddSingleton<IDialogService>(new FakeDialogService());
        var page = Render<StylesPage>();
        page.WaitForElements("[data-testid=style-row]").First(r => r.GetAttribute("data-style") == "Collapsed").Click();
        page.WaitForAssertion(() => Assert.Equal("Collapsed", page.Find("[data-testid=style-name]").TextContent));
        page.Find("[data-testid=page-lists]").Click();
        page.Find("[data-testid='option-lists.alignAliases']").Change(true);
        _db.Refusal = Quota;

        await page.Find("[data-testid=style-set-active]").ClickAsync(new());

        Assert.Equal("This browser's storage is full, so the style was not saved.", page.Find("[data-testid=styles-status]").TextContent.Trim());
        Assert.NotEmpty(page.FindAll("[data-testid=style-dirty]"));
        Assert.Equal(ProfileStore.DefaultActiveId, await store.GetActiveIdAsync());
    }

    private void ChatServices()
    {
        Services.AddSingleton<IAiClientFactory>(new FakeAiClientFactory());
        Services.AddSingleton<IAiPreference>(new FakeAiPreference("ollama"));
        Services.AddSingleton<IAiFeatureSettings>(new FakeAiFeatureSettings());
        Services.AddSingleton<IChatHistoryStore>(new ChatHistoryStore(_db));
        Services.AddSingleton<IDiagnosticsRingBuffer>(new FakeDiagnosticsRingBuffer());
        Services.AddSingleton<INotificationService>(_notes);
    }

    private static void Ask(IRenderedComponent<AiChatPanel> cut, string question)
    {
        cut.InvokeAsync(() => cut.Find("textarea").Input(question));
        cut.InvokeAsync(() => cut.Find("[data-testid=chat-send]").Click());
        cut.WaitForAssertion(() =>
        {
            Assert.Contains(question, cut.Find(".akml-chat-log").TextContent);
            Assert.Empty(cut.FindAll(".akml-chat-thinking"));
        });
    }
}
