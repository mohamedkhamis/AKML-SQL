using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using SnippetsPage = AkmlSql.Web.Pages.Snippets;

namespace AkmlSql.Web.Tests.Snippets;

/// <summary>
/// UI test 2026-12-29, LN-1 and LN-2: a snippet that was saved or deleted while the answer got lost was "Save failed" and "Delete failed",
/// and the list went on without it. A change that takes long said nothing.
/// </summary>
public sealed class SnippetsLostAnswerTests : BunitContext
{
    private const string Lost = "The connection was lost before the AKML server answered.";
    private readonly FakeEngineBridge _bridge = new() { EngineCapabilities = new[] { "snippets.write" }, LastHandshake = new() { TeamMode = TeamStates.On } };
    private readonly List<SnippetInfo> _stored = new() { Info("m1", "Mine", "mine", "SELECT 1;") };
    private readonly FakeDialogService _dialogs = new() { ConfirmAnswer = _ => true };
    private bool _cut, _made = true;
    private int _saves;

    private static SnippetInfo Info(string id, string title, string code, string body) => new() { Id = id, Name = title, Shortcode = code, Source = 1,
        SnippetJson = System.Text.Json.JsonSerializer.Serialize(new { metadata = new { id, shortcode = code, title }, body = body.Split('\n') }) };

    public SnippetsLostAnswerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        _bridge.SetState(BridgeState.Open);
        _bridge.RequestAnswer = Answer;
        var db = new InMemoryIndexedDbAdapter();
        Services.AddSingleton<ITeamAccount>(new FakeTeamAccount().As("ana", TeamPermissions.RunRead));
        Services.AddSingleton<IEngineBridge>(_bridge);
        Services.AddSingleton<ISnippetStore>(new SnippetStore(db, _bridge));
        Services.AddSingleton<IDiagnosticsRingBuffer>(new DiagnosticsRingBuffer(db));
        Services.AddSingleton<IDialogService>(_dialogs);
    }

    private object? Answer(int type, object request)
    {
        if (_bridge.State != BridgeState.Open) throw new EngineLinkLostException();
        switch (request)
        {
            case SnippetListRequest list: return new SnippetListResponse { Snippets = list.Kind == 0 ? _stored.ToArray() : Array.Empty<SnippetInfo>() };
            case SnippetSaveRequest save:
                _saves++;
                if (!_cut || _made)
                {
                    var sent = System.Text.Json.JsonDocument.Parse(save.SnippetJson).RootElement;
                    var meta = sent.GetProperty("metadata");
                    var id = meta.GetProperty("id").GetString()!;
                    _stored.RemoveAll(s => s.Id == id);
                    _stored.Add(new() { Id = id, Name = meta.GetProperty("title").GetString()!, Shortcode = meta.GetProperty("shortcode").GetString()!, Source = 1, SnippetJson = save.SnippetJson });
                }
                return Cut(new SnippetSaveResponse { Success = true });
            case SnippetDeleteRequest delete:
                if (!_cut || _made) _stored.RemoveAll(s => s.Id == delete.SnippetId);
                return Cut(new SnippetDeleteResponse { Success = true });
            default: return null;
        }
    }

    private object Cut(object reply)
    {
        if (!_cut) return reply;
        _cut = false;
        _bridge.SetState(BridgeState.Reconnecting);
        throw new EngineLinkLostException(sent: true);
    }

    private static string? Status(IRenderedComponent<SnippetsPage> page) => page.Find("[data-testid=snippet-status]").TextContent.Trim();

    private void Back(IRenderedComponent<SnippetsPage> page) => page.InvokeAsync(() => _bridge.SetState(BridgeState.Open));

    private IRenderedComponent<SnippetsPage> New(string code)
    {
        var page = Render<SnippetsPage>();
        page.WaitForElement("[data-shortcode=mine]");
        page.Find("[data-testid=snippet-new]").Click();
        page.Find("#akml-snippet-shortcode").Input(code);
        page.Find("#akml-snippet-body").Input("SELECT 2;");
        return page;
    }

    private IRenderedComponent<SnippetsPage> OpenMine()
    {
        var page = Render<SnippetsPage>();
        page.WaitForElement("[data-shortcode=mine]").Click();
        return page;
    }

    [Fact]
    public void A_new_snippet_whose_answer_was_lost_is_found_when_the_line_is_back()
    {
        var page = New("fresh");
        _cut = true;

        page.Find("[data-testid=snippet-save]").Click();

        page.WaitForAssertion(() => Assert.Equal(Lost + " The snippet may have been saved. Save again to be sure; there will not be two.", Status(page)));
        Back(page);
        page.WaitForAssertion(() => Assert.Equal("Saved 'fresh'.", Status(page)));
        Assert.Single(page.FindAll("[data-shortcode=fresh]"));

        page.Find("#akml-snippet-title").Input("Later title");   // and it goes on as the stored one
        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.Equal(2, _saves));
        page.WaitForAssertion(() => Assert.Equal("Saved 'fresh'.", Status(page)));
        Assert.Equal(2, _stored.Count);
        Assert.Empty(_dialogs.Confirms);
    }

    [Fact]
    public void A_snippet_that_was_not_saved_is_said_when_the_line_is_back()
    {
        var page = New("fresh");
        (_cut, _made) = (true, false);
        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.StartsWith(Lost, Status(page)));

        Back(page);

        page.WaitForAssertion(() => Assert.Equal("'fresh' was not saved, because the connection was lost first. Save it again.", Status(page)));
        Assert.Equal("fresh", page.Find("#akml-snippet-shortcode").GetAttribute("value"));
        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.Equal("Saved 'fresh'.", Status(page)));
        Assert.Equal(2, _stored.Count);
    }

    /// <summary>The own text is in the store: that is not "changed in another window".</summary>
    [Fact]
    public void Text_typed_after_a_lost_save_stays_and_is_saved_without_a_question()
    {
        var page = OpenMine();
        page.Find("#akml-snippet-title").Input("First");
        _cut = true;
        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.StartsWith(Lost, Status(page)));
        page.Find("#akml-snippet-title").Input("Second");

        Back(page);

        page.WaitForAssertion(() => Assert.Equal("Saved 'mine'.", Status(page)));
        Assert.Equal("Second", page.Find("#akml-snippet-title").GetAttribute("value"));
        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.Equal("Second", _stored.Single().Name));
        Assert.Empty(_dialogs.Confirms);
    }

    [Fact]
    public void A_deleted_snippet_whose_answer_was_lost_goes_from_the_list_when_the_line_is_back()
    {
        var page = OpenMine();
        _cut = true;

        page.Find("[data-testid=snippet-delete]").Click();

        page.WaitForAssertion(() => Assert.Equal(Lost + " The snippet may have been deleted: see whether it is still in the list.", Status(page)));
        Back(page);
        page.WaitForAssertion(() => Assert.Equal("Deleted 'mine'.", Status(page)));
        Assert.Empty(page.FindAll("[data-shortcode=mine]"));
        page.Find("[data-testid=snippet-editor-empty]");
    }

    [Fact]
    public void A_snippet_that_was_not_deleted_stays_and_says_so()
    {
        var page = OpenMine();
        (_cut, _made) = (true, false);
        page.Find("[data-testid=snippet-delete]").Click();
        page.WaitForAssertion(() => Assert.StartsWith(Lost, Status(page)));

        Back(page);

        page.WaitForAssertion(() => Assert.Equal("'mine' was not deleted, because the connection was lost first. Delete it again.", Status(page)));
        Assert.NotEmpty(page.FindAll("[data-shortcode=mine]"));
    }

    [Fact]
    public void An_import_whose_answer_was_lost_is_found_when_the_line_is_back()
    {
        var page = Render<SnippetsPage>();
        page.WaitForElement("[data-shortcode=mine]");
        _cut = true;

        page.FindComponent<InputFile>().UploadFiles(InputFileContent.CreateFromText("{\"metadata\":{\"shortcode\":\"imp\",\"title\":\"Imp\"},\"body\":[\"SELECT 3;\"]}", "a.akmlsnippet"));

        page.WaitForAssertion(() => Assert.Equal(Lost + " The snippet may have been added: see whether it is in the list before you import it again.", Status(page)));
        Back(page);
        page.WaitForAssertion(() => Assert.Equal("Imported 'imp'.", Status(page)));
        Assert.Single(page.FindAll("[data-shortcode=imp]"));
    }

    [Fact]
    public void A_list_that_could_not_be_read_is_read_again_when_the_line_is_back()
    {
        _bridge.SetState(BridgeState.Reconnecting);
        var page = Render<SnippetsPage>();
        page.WaitForElement("[data-testid=snippets-error]");

        Back(page);

        page.WaitForElement("[data-shortcode=mine]");
        Assert.Empty(page.FindAll("[data-testid=snippets-error]"));
    }

    [Fact]
    public void A_save_that_takes_long_says_so_and_a_second_press_is_answered()
    {
        var page = New("fresh");
        var hold = new TaskCompletionSource();
        _bridge.Hold = type => type == MessageTypes.SnippetSave ? hold.Task : null;

        page.Find("[data-testid=snippet-save]").Click();

        page.WaitForAssertion(() => Assert.Equal("Saving 'fresh'…", Status(page)), TimeSpan.FromSeconds(5));
        page.Find("[data-testid=snippet-save]").Click();
        page.WaitForAssertion(() => Assert.Equal("Still saving 'fresh'…", Status(page)));
        hold.SetResult();
        page.WaitForAssertion(() => Assert.Equal("Saved 'fresh'.", Status(page)));
        Assert.Equal(1, _saves);
    }
}
