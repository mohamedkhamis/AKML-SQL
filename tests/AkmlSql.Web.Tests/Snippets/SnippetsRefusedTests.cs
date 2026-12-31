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
/// UI test 2026-12-29, PO-2: in Team mode the engine can refuse the request itself (a password change became due, the session ended),
/// and the link can go. The list then threw through the page, and a list that could not be read again after a save said "Save failed".
/// </summary>
public sealed class SnippetsRefusedTests : BunitContext
{
    private const string Refusal = "Change your password before you continue.";
    private const string NoLink = "Can't reach the AKML server.";
    private readonly FakeEngineBridge _bridge = new() { EngineCapabilities = new[] { "snippets.write" }, LastHandshake = new() { TeamMode = TeamStates.On } };
    private readonly HashSet<int> _refused = new();
    private bool _linkLost;

    public SnippetsRefusedTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _bridge.SetState(BridgeState.Open);
        _bridge.RequestAnswer = (type, _) =>
            _linkLost ? throw new InvalidOperationException("Bridge disconnected.")
            : _refused.Contains(type) ? throw new EngineRefusedException(Refusal)
            : type switch
            {
                MessageTypes.SnippetList => new SnippetListResponse { Snippets = new[] { new SnippetInfo { Id = "m1", Name = "Mine", Shortcode = "mine", Source = 1,
                    SnippetJson = "{\"metadata\":{\"id\":\"m1\",\"shortcode\":\"mine\"},\"body\":[\"SELECT 1;\"]}" } } },
                MessageTypes.SnippetSave => new SnippetSaveResponse { Success = true },
                MessageTypes.SnippetDelete => new SnippetDeleteResponse { Success = true },
                _ => null,
            };
        var db = new InMemoryIndexedDbAdapter();
        Services.AddSingleton<ITeamAccount>(new FakeTeamAccount().As("ana", TeamPermissions.RunRead));
        Services.AddSingleton<ISnippetStore>(new SnippetStore(db, _bridge));
        Services.AddSingleton<IDiagnosticsRingBuffer>(new DiagnosticsRingBuffer(db));
        Services.AddSingleton<IDialogService>(new FakeDialogService { ConfirmAnswer = _ => true });
    }

    private static string? Text(IRenderedComponent<SnippetsPage> page, string id) => page.FindAll($"[data-testid={id}]").SingleOrDefault()?.TextContent.Trim();

    private IRenderedComponent<SnippetsPage> OpenMine()
    {
        var page = Render<SnippetsPage>();
        page.WaitForElement("[data-shortcode=mine]").Click();
        page.Find("#akml-snippet-title").Input("Typed title");
        return page;
    }

    [Theory]
    [InlineData(false, Refusal)]
    [InlineData(true, NoLink)]
    public void A_list_that_cannot_be_read_says_why_and_can_be_tried_again(bool linkLost, string why)
    {
        _linkLost = linkLost;
        _refused.Add(MessageTypes.SnippetList);

        var page = Render<SnippetsPage>();

        page.WaitForAssertion(() => Assert.Equal("The snippets could not be read. " + why, Text(page, "snippets-error")));
        Assert.Equal("alert", page.Find("[data-testid=snippets-error]").GetAttribute("role"));
        Assert.Empty(page.FindAll("[data-testid=snippet-loading]"));
        Assert.Equal("false", page.Find("[data-testid=snippet-list]").GetAttribute("aria-busy"));

        _linkLost = false;
        _refused.Clear();
        page.Find("[data-testid=snippets-retry]").Click();

        page.WaitForElement("[data-shortcode=mine]");
        Assert.Null(Text(page, "snippets-error"));
    }

    /// <summary>The file chosen for Import was moved meanwhile: the browser says so, and the server has nothing to do with it.</summary>
    [Fact]
    public void A_file_the_browser_cannot_read_is_not_a_lost_link() =>
        Assert.Equal("The file could not be read.", Services.GetRequiredService<ISnippetStore>().Failure(new Microsoft.JSInterop.JSException("The file could not be read.")));

    [Fact]
    public void A_refused_Refresh_keeps_the_list_and_says_why()
    {
        var page = Render<SnippetsPage>();
        page.WaitForElement("[data-shortcode=mine]");
        _refused.Add(MessageTypes.SnippetList);

        page.Find("[data-testid=snippet-refresh]").Click();

        page.WaitForAssertion(() => Assert.Equal("The snippets could not be read. " + Refusal, Text(page, "snippets-error")));
        Assert.NotEmpty(page.FindAll("[data-shortcode=mine]"));
    }

    /// <summary>The discarded text stayed in the form under "Saved 'mine'." and was no longer asked about (review of PO-2).</summary>
    [Fact]
    public void Refresh_and_Discard_show_the_stored_text_also_when_the_list_cannot_be_read()
    {
        var page = OpenMine();
        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.Equal("Saved 'mine'.", Text(page, "snippet-status")));
        page.Find("#akml-snippet-title").Input("Not wanted");
        page.Find("#akml-snippet-body").Input("SELECT 999;");
        var stored = page.Find("[data-shortcode=mine] .akml-snippets-name").TextContent;
        _refused.Add(MessageTypes.SnippetList);

        page.Find("[data-testid=snippet-refresh]").Click();   // the question is answered with Discard

        page.WaitForAssertion(() => Assert.NotNull(Text(page, "snippets-error")));
        Assert.Equal(stored, page.Find("#akml-snippet-title").GetAttribute("value"));
        Assert.Equal("SELECT 1;", page.Find("#akml-snippet-body").GetAttribute("value"));
        Assert.Equal(string.Empty, Text(page, "snippet-status"));
    }

    [Fact]
    public void A_new_snippet_that_was_never_stored_goes_with_Refresh_and_Discard()
    {
        var page = Render<SnippetsPage>();
        page.WaitForElement("[data-shortcode=mine]");
        page.Find("[data-testid=snippet-new]").Click();
        page.Find("#akml-snippet-shortcode").Input("fresh");
        page.Find("#akml-snippet-body").Input("SELECT 2;");
        _refused.Add(MessageTypes.SnippetSave);
        _refused.Add(MessageTypes.SnippetList);
        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.Equal("Save failed: " + Refusal, Text(page, "snippet-status")));
        Assert.Equal("fresh", page.Find("#akml-snippet-shortcode").GetAttribute("value"));

        page.Find("[data-testid=snippet-refresh]").Click();

        page.WaitForAssertion(() => Assert.NotNull(Text(page, "snippets-error")));
        page.Find("[data-testid=snippet-editor-empty]");   // it was an empty form, as if a snippet without a name were stored
    }

    [Theory]
    [InlineData(false, Refusal)]
    [InlineData(true, NoLink)]
    public void A_refused_Save_keeps_what_was_typed_and_leaves_the_list_as_it_is_stored(bool linkLost, string why)
    {
        var page = OpenMine();
        page.Find("#akml-snippet-shortcode").Input("other");
        _linkLost = linkLost;
        _refused.Add(MessageTypes.SnippetSave);

        page.Find("[data-testid=snippet-save]").Click();

        page.WaitForAssertion(() => Assert.Equal("Save failed: " + why, Text(page, "snippet-status")));
        Assert.Equal("Typed title", page.Find("#akml-snippet-title").GetAttribute("value"));
        Assert.Equal("other", page.Find("#akml-snippet-shortcode").GetAttribute("value"));
        // The row showed the unsaved shortcode, and opening it again showed the unsaved text as if it were stored.
        Assert.NotEmpty(page.FindAll("[data-shortcode=mine]"));
    }

    [Fact]
    public void A_save_whose_list_cannot_be_read_again_is_still_a_save()
    {
        var page = OpenMine();
        _refused.Add(MessageTypes.SnippetList);

        page.Find("[data-testid=snippet-save]").Click();

        page.WaitForAssertion(() => Assert.Equal("Saved 'mine'.", Text(page, "snippet-status")));
        Assert.Equal("The snippets could not be read. " + Refusal, Text(page, "snippets-error"));
    }

    [Fact]
    public void A_delete_whose_list_cannot_be_read_again_is_still_a_delete()
    {
        var page = OpenMine();
        _refused.Add(MessageTypes.SnippetList);

        page.Find("[data-testid=snippet-delete]").Click();

        page.WaitForAssertion(() => Assert.Equal("Deleted 'mine'.", Text(page, "snippet-status")));
        Assert.Empty(page.FindAll("[data-shortcode=mine]"));   // not offered as if it were still there
        Assert.NotNull(Text(page, "snippets-error"));
    }

    [Fact]
    public void A_refused_Delete_keeps_the_snippet_and_says_why()
    {
        var page = OpenMine();
        _refused.Add(MessageTypes.SnippetDelete);

        page.Find("[data-testid=snippet-delete]").Click();

        page.WaitForAssertion(() => Assert.Equal("Delete failed: " + Refusal, Text(page, "snippet-status")));
        Assert.Equal("Typed title", page.Find("#akml-snippet-title").GetAttribute("value"));
    }
}
