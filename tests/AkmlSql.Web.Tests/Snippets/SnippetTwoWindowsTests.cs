using System.Text.Json.Nodes;
using AkmlSql.Core;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using SnippetsPage = AkmlSql.Web.Pages.Snippets;

namespace AkmlSql.Web.Tests.Snippets;

/// <summary>
/// UI test 2026-12-29, CB-5: one snippet open in two windows. The last save won without a word, and deleting what the other window had
/// deleted said "Snippet not found" over a row that stayed. In Team mode the engine holds the snippets, otherwise this browser does.
/// </summary>
public sealed class SnippetTwoWindowsTests : IDisposable
{
    private readonly FakeDialogService _dialogs = new();
    private readonly InMemoryIndexedDbAdapter _db = new();
    private readonly Dictionary<string, (string Code, string Json)> _engine = new();
    private readonly List<BunitContext> _windows = new();
    private bool _team;

    /// <summary>A slow link, and one that breaks after the store has done what it was asked.</summary>
    private readonly Link _link = new();

    private sealed class Link
    {
        public TaskCompletionSource? Reads { get; set; }
        public bool LoseAnswerOfSave { get; set; }
        public int Deletes { get; set; }
    }

    private sealed class LinkedStore(ISnippetStore inner, Link link) : ISnippetStore
    {
        public Task<IReadOnlyList<WebSnippet>> ListAsync() => inner.ListAsync();
        public Task<IReadOnlyList<WebSnippet>> ListAsync(DatabaseKind kind) => inner.ListAsync(kind);
        public Task<WebSnippet?> GetByShortcodeAsync(string shortcode) => inner.GetByShortcodeAsync(shortcode);
        public Task<WebSnippet?> GetByShortcodeAsync(string shortcode, DatabaseKind kind) => inner.GetByShortcodeAsync(shortcode, kind);
        public event Action? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }

        public async Task<WebSnippet?> GetByIdAsync(string id)
        {
            if (link.Reads is { } gate) await gate.Task;
            return await inner.GetByIdAsync(id);
        }

        public async Task SaveAsync(WebSnippet snippet)
        {
            await inner.SaveAsync(snippet);
            if (!link.LoseAnswerOfSave) return;
            link.LoseAnswerOfSave = false;
            throw new EngineLinkLostException(sent: true);
        }

        public Task DeleteAsync(string id) { link.Deletes++; return inner.DeleteAsync(id); }
    }

    public void Dispose() => _windows.ForEach(w => w.Dispose());

    /// <summary>A window of the same person: its own store over what both share.</summary>
    private IRenderedComponent<SnippetsPage> Window()
    {
        var bridge = new FakeEngineBridge();
        if (_team)
        {
            bridge.EngineCapabilities = new[] { "snippets.write" };
            bridge.LastHandshake = new() { TeamMode = TeamStates.On };
            bridge.SetState(BridgeState.Open);
            bridge.RequestAnswer = (type, request) => type switch
            {
                MessageTypes.SnippetList => new SnippetListResponse { Snippets = ((SnippetListRequest)request!).Kind != 0 ? Array.Empty<SnippetInfo>()
                    : _engine.Select(s => new SnippetInfo { Id = s.Key, Name = s.Value.Code, Shortcode = s.Value.Code, Source = 1, SnippetJson = s.Value.Json }).ToArray() },
                MessageTypes.SnippetSave => Store(((SnippetSaveRequest)request!).SnippetJson),
                MessageTypes.SnippetDelete => _engine.Remove(((SnippetDeleteRequest)request!).SnippetId)
                    ? new SnippetDeleteResponse { Success = true } : new SnippetDeleteResponse { Success = false, ErrorMessage = "Snippet not found" },
                _ => null,
            };
        }
        var context = new BunitContext();
        _windows.Add(context);
        context.JSInterop.Mode = JSRuntimeMode.Loose;
        context.Services.AddSingleton<ISnippetStore>(new LinkedStore(new SnippetStore(_db, bridge), _link));
        context.Services.AddSingleton<IDiagnosticsRingBuffer>(new DiagnosticsRingBuffer(_db));
        context.Services.AddSingleton<IDialogService>(_dialogs);
        if (_team) context.Services.AddSingleton<ITeamAccount>(new FakeTeamAccount().As("ana", TeamPermissions.RunRead));
        return context.Render<SnippetsPage>();
    }

    private SnippetSaveResponse Store(string json)
    {
        var metadata = JsonNode.Parse(json)!["metadata"]!;
        _engine[(string)metadata["id"]!] = ((string)metadata["shortcode"]!, json);
        return new() { Success = true };
    }

    private async Task<(IRenderedComponent<SnippetsPage> First, IRenderedComponent<SnippetsPage> Second)> OpenInTwoAsync(bool team)
    {
        _team = team;
        var first = Window();
        first.Find("[data-testid=snippet-new]").Click();
        first.Find("#akml-snippet-shortcode").Input("mine");
        Body(first, "SELECT 1;");
        Save(first);
        first.WaitForElement("[data-shortcode=mine]");
        var second = Window();
        await second.WaitForElement("[data-shortcode=mine]").ClickAsync(new());
        return (first, second);
    }

    private static void Body(IRenderedComponent<SnippetsPage> page, string sql) => page.Find("#akml-snippet-body").Input(sql);

    private static void Save(IRenderedComponent<SnippetsPage> page) => page.Find("[data-testid=snippet-save]").Click();

    private static string Status(IRenderedComponent<SnippetsPage> page) => page.Find("[data-testid=snippet-status]").TextContent.Trim();

    private async Task<string> StoredAsync()
    {
        var page = Window();
        await page.WaitForElement("[data-shortcode=mine]").ClickAsync(new());
        return page.Find("#akml-snippet-body").GetAttribute("value")!;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_second_save_asks_and_the_person_decides(bool team)
    {
        var (first, second) = await OpenInTwoAsync(team);
        Body(first, "SELECT 'first';");
        Save(first);
        Body(second, "SELECT 'second';");

        _dialogs.ChooseAnswer = _ => DialogChoice.Cancel;
        Save(second);
        var question = Assert.Single(_dialogs.Confirms);
        Assert.Contains("“mine” was changed", question.Message);
        Assert.Equal("SELECT 'second';", second.Find("#akml-snippet-body").GetAttribute("value"));   // still there, still unsaved
        Assert.Equal("SELECT 'first';", await StoredAsync());

        _dialogs.ChooseAnswer = _ => DialogChoice.Confirm;
        Save(second);
        second.WaitForAssertion(() => Assert.Equal("Saved 'mine'.", Status(second)));
        Assert.Equal("SELECT 'second';", await StoredAsync());

        Body(second, "SELECT 'third';");   // its own save is not somebody else's
        Save(second);
        Assert.Equal(2, _dialogs.Confirms.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_other_version_can_be_shown_instead(bool team)
    {
        var (first, second) = await OpenInTwoAsync(team);
        Body(first, "SELECT 'first';");
        Save(first);
        Body(second, "SELECT 'second';");
        _dialogs.ChooseAnswer = _ => DialogChoice.Alternate;
        Save(second);

        second.WaitForAssertion(() => Assert.Equal("SELECT 'first';", second.Find("#akml-snippet-body").GetAttribute("value")));
        Assert.Equal("SELECT 'first';", await StoredAsync());
        Body(second, "SELECT 'mine now';");
        Save(second);
        Assert.Single(_dialogs.Confirms);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_save_of_a_snippet_deleted_meanwhile_asks_before_it_makes_it_again(bool team)
    {
        var (first, second) = await OpenInTwoAsync(team);
        first.Find("[data-testid=snippet-delete]").Click();
        first.WaitForAssertion(() => Assert.Empty(first.FindAll("[data-shortcode=mine]")));
        _dialogs.Confirms.Clear();
        Body(second, "SELECT 'second';");

        _dialogs.ConfirmAnswer = _ => false;
        Save(second);
        Assert.Contains("“mine” was deleted", Assert.Single(_dialogs.Confirms).Message);
        Assert.Empty(Window().FindAll("[data-shortcode=mine]"));

        _dialogs.ConfirmAnswer = _ => true;
        Save(second);
        second.WaitForAssertion(() => Assert.Equal("Saved 'mine'.", Status(second)));
        Assert.Equal("SELECT 'second';", await StoredAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Deleting_what_is_already_deleted_takes_the_row_away(bool team)
    {
        var (first, second) = await OpenInTwoAsync(team);
        first.Find("[data-testid=snippet-delete]").Click();
        first.WaitForAssertion(() => Assert.Empty(first.FindAll("[data-shortcode=mine]")));

        second.Find("[data-testid=snippet-delete]").Click();

        second.WaitForAssertion(() => Assert.Empty(second.FindAll("[data-shortcode=mine]")));
        Assert.Equal("'mine' was already deleted.", Status(second));
        Assert.NotEmpty(second.FindAll("[data-testid=snippet-editor-empty]"));
    }

    [Fact]
    public async Task Without_a_change_elsewhere_nothing_is_asked()
    {
        var (first, _) = await OpenInTwoAsync(team: true);
        Body(first, "SELECT 2;");
        Save(first);
        Body(first, "SELECT 3;");
        Save(first);
        Assert.Empty(_dialogs.Confirms);
        Assert.Equal("SELECT 3;", await StoredAsync());
    }

    // ── what changes while the stored snippet is read ────────────────────────────────────────────────────────

    private static void New(IRenderedComponent<SnippetsPage> page, string shortcode)
    {
        page.Find("[data-testid=snippet-new]").Click();
        page.Find("#akml-snippet-shortcode").Input(shortcode);
        Body(page, $"SELECT '{shortcode}';");
        Save(page);
        page.WaitForElement($"[data-shortcode={shortcode}]");
    }

    private static string Opened(IRenderedComponent<SnippetsPage> page) => page.Find("#akml-snippet-shortcode").GetAttribute("value") ?? "";

    /// <summary>Review of CB-5: on a slow link Delete deleted the snippet that was opened after its question was answered.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Delete_deletes_the_snippet_the_question_named_whatever_is_opened_meanwhile(bool team)
    {
        _team = team;
        var page = Window();
        New(page, "mine");
        New(page, "other");
        page.Find("[data-shortcode=mine]").Click();
        _link.Reads = new();
        page.Find("[data-testid=snippet-delete]").Click();
        Assert.Contains("“mine”", Assert.Single(_dialogs.Confirms).Message);

        page.Find("[data-testid=snippet-delete]").Click();   // impatient: neither a second question nor a second delete
        page.Find("[data-shortcode=other]").Click();
        Body(page, "SELECT 'a draft';");
        await page.InvokeAsync(() => _link.Reads.SetResult());

        page.WaitForAssertion(() => Assert.Equal("Deleted 'mine'.", Status(page)));
        Assert.Empty(page.FindAll("[data-shortcode=mine]"));
        Assert.Equal("other", Opened(page));
        Assert.Equal("SELECT 'a draft';", page.Find("#akml-snippet-body").GetAttribute("value"));
        Assert.Single(_dialogs.Confirms);
        Assert.Equal(1, _link.Deletes);
        _link.Reads = null;
        var fresh = Window();
        Assert.Empty(fresh.FindAll("[data-shortcode=mine]"));
        Assert.Single(fresh.FindAll("[data-shortcode=other]"));
    }

    [Fact]
    public async Task Delete_goes_on_when_the_filter_closes_the_snippet()
    {
        _team = true;
        var page = Window();
        New(page, "mine");
        _link.Reads = new();
        page.Find("[data-testid=snippet-delete]").Click();
        page.Find("[data-testid=snippet-kind-filter]").Change("1");
        Assert.NotEmpty(page.FindAll("[data-testid=snippet-editor-empty]"));

        await page.InvokeAsync(() => _link.Reads.SetResult());

        page.WaitForAssertion(() => Assert.Equal("Deleted 'mine'.", Status(page)));
        Assert.Empty(_engine);
    }

    [Theory]
    [InlineData(true, "SELECT 2;")]
    [InlineData(false, "SELECT 2;")]
    [InlineData(true, "SELECT 2; -- and more")]   // typed after the save that got no answer
    public async Task Ones_own_save_whose_answer_was_lost_is_not_called_another_windows(bool team, string then)
    {
        _team = team;
        var page = Window();
        New(page, "mine");
        Body(page, "SELECT 2;  ");
        page.Find("#akml-snippet-title").Input("  ");   // stored as the shortcode
        _link.LoseAnswerOfSave = true;
        Save(page);
        page.WaitForAssertion(() => Assert.StartsWith("Save failed", Status(page)));
        Body(page, then);

        Save(page);

        page.WaitForAssertion(() => Assert.Equal("Saved 'mine'.", Status(page)));
        Assert.Empty(_dialogs.Confirms);
        Assert.Equal(then, await StoredAsync());
    }

    [Fact]
    public async Task The_other_version_does_not_take_the_place_of_a_draft_opened_meanwhile()
    {
        var (first, second) = await OpenInTwoAsync(team: true);
        New(second, "other");
        await second.Find("[data-shortcode=mine]").ClickAsync(new());
        Body(first, "SELECT 'first';");
        Save(first);
        Body(second, "SELECT 'second';");
        _dialogs.Confirms.Clear();
        _link.Reads = new();
        Save(second);
        second.Find("[data-shortcode=other]").Click();   // leaves the draft that is being saved
        Body(second, "SELECT 'a draft';");
        _dialogs.ConfirmAnswer = r => r.ConfirmLabel != "Discard";
        _dialogs.ChooseAnswer = _ => DialogChoice.Alternate;

        await second.InvokeAsync(() => _link.Reads.SetResult());

        second.WaitForAssertion(() => Assert.Contains(_dialogs.Confirms, c => c.Title == "Changed meanwhile"));
        Assert.Equal("other", Opened(second));
        Assert.Equal("SELECT 'a draft';", second.Find("#akml-snippet-body").GetAttribute("value"));
    }

    [Fact]
    public async Task A_snippet_opened_again_while_it_is_saved_shows_what_was_saved()
    {
        _team = true;
        var page = Window();
        New(page, "mine");
        New(page, "other");
        page.Find("[data-shortcode=mine]").Click();
        Body(page, "SELECT 2;");
        _link.Reads = new();
        Save(page);
        page.Find("[data-shortcode=other]").Click();
        page.Find("[data-shortcode=mine]").Click();

        await page.InvokeAsync(() => _link.Reads.SetResult());

        page.WaitForAssertion(() => Assert.Equal("Saved 'mine'.", Status(page)));
        page.WaitForAssertion(() => Assert.Equal("SELECT 2;", page.Find("#akml-snippet-body").GetAttribute("value")));
    }
}
