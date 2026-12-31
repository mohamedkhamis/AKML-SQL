using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Library;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// UI test 2026-12-29, LN-1 and LN-2: a change on Saved queries whose answer was lost with the connection may have been made. The page says so,
/// reads the list again when the connection is back, and then says what became of it; the row cannot be used until then. A change that
/// takes longer than a second says that it is on its way.
/// </summary>
public sealed class SavedQueriesLostAnswerTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeLibrary _library = new();
    private readonly LossyLibrary _lossy;
    private readonly FakeDialogService _dialogs = new();
    private readonly FakeNotificationService _notifications = new();
    private readonly FakeEngineBridge _bridge = new();

    private sealed class Downloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    public SavedQueriesLostAnswerTests()
    {
        _lossy = new LossyLibrary(_library) { Lost = () => { _lossy!.Down = true; _bridge.SetState(BridgeState.Reconnecting); } };
        _bridge.SetState(BridgeState.Open);
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        var downloads = new Downloads();
        _ctx.Services.AddSingleton<ILibraryService>(_lossy);
        _ctx.Services.AddSingleton<IEngineBridge>(_bridge);
        _ctx.Services.AddSingleton<IDialogService>(_dialogs);
        _ctx.Services.AddSingleton<INotificationService>(_notifications);
        _ctx.Services.AddSingleton<IFileDownloader>(downloads);
        _ctx.Services.AddSingleton<IQueryTabs>(new QueryTabs(new EditorSessionStore(new InMemoryIndexedDbAdapter()),
            new SqlConnectionService(_bridge, new FakeDiagnosticsRingBuffer()), _dialogs, _notifications, downloads));
        _ctx.Services.AddSingleton<ITeamAccount>(_ => new FakeTeamAccount());
        _ctx.Services.AddSingleton<ITeamAdminClient>(new FakeTeamAdminClient());
        _ctx.Services.AddSingleton(new LibraryEditorFlow(_lossy, new LibraryDialogs(), _dialogs, _notifications));
    }

    public void Dispose() => _ctx.Dispose();

    private IRenderedComponent<SavedQueries> Page()
    {
        var page = _ctx.Render<SavedQueries>();
        page.WaitForElement("[data-testid=library-tree]");
        return page;
    }

    private Task BackAsync(IRenderedComponent<SavedQueries> page)
    {
        _lossy.Down = false;
        return page.InvokeAsync(() => _bridge.SetState(BridgeState.Open));
    }

    private static string Row(QueryDto q) => $"[data-testid=library-query-{q.Id}]";

    /// <param name="action">What is pressed.</param>
    /// <param name="said">When the list shows that it was made.</param>
    /// <param name="undone">When it shows that it was not.</param>
    [Theory]
    [InlineData("delete", "Moved Daily orders to Recently deleted.", "Daily orders was deleted")]
    [InlineData("rename", null, "Daily orders was renamed")]
    [InlineData("move", "Moved Daily orders to My queries / Sales.", "Daily orders was moved")]
    [InlineData("duplicate", "Saved Daily orders (copy).", "Daily orders was copied")]
    public async Task A_change_of_a_query_is_settled_from_the_list_when_the_connection_is_back(string action, string? said, string undone)
    {
        foreach (var reached in new[] { true, false })
        {
            _notifications.Sent.Clear();
            _lossy.Reaches = reached;
            var folder = _library.Folders.FirstOrDefault(f => f.Name == "Sales") ?? _library.AddFolder("Sales");
            _library.Queries.Clear();
            _library.Deleted.Clear();
            var query = _library.Add("Daily orders", "SELECT 1;");
            _dialogs.PromptAnswer = _ => "Weekly orders";
            var page = Page();
            _library.Requests.Clear();
            _lossy.Lose = 1;

            if (action == "delete") page.Find($"{Row(query)} [data-testid=library-delete]").Click();
            else
            {
                page.Find($"{Row(query)} [data-testid=library-more]").Click();
                if (action == "move") page.WaitForElement("[data-testid=library-move]").Click();
                page.WaitForElement(action == "move" ? $"[data-testid=library-move-to-{folder.Id}]" : $"[data-testid=library-{action}]").Click();
            }

            page.WaitForAssertion(() => Assert.StartsWith(LostAnswer.Text, page.Find("[data-testid=library-error]").TextContent));
            Assert.Equal("true", page.Find($"{Row(query)} [data-testid=library-delete]").GetAttribute("aria-disabled"));
            page.Find($"{Row(query)} [data-testid=library-delete]").Click();   // nothing until it is known
            Assert.Empty(_notifications.Sent);

            await BackAsync(page);

            if (reached)
            {
                page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=library-error]")));
                if (said != null) page.WaitForAssertion(() => Assert.Equal((said, NotificationKind.Success), _notifications.Sent.Single()));
                else page.WaitForAssertion(() => Assert.Equal("Weekly orders", page.Find($"{Row(query)} .akml-library-row-name").TextContent));
            }
            else
            {
                page.WaitForAssertion(() => Assert.Equal($"The connection was lost before {undone}. Try again.", page.Find("[data-testid=library-error]").TextContent));
                Assert.Empty(_notifications.Sent);
                page.WaitForAssertion(() => Assert.Null(page.Find($"{Row(query)} [data-testid=library-delete]").GetAttribute("aria-disabled")));
            }
            Assert.Equal(reached ? 1 : 0, _library.Sent<LibraryActionRequest>().Count());
            page.Instance.Dispose();
        }
    }

    [Theory]
    [InlineData("library-restore", true)]
    [InlineData("library-restore", false)]
    [InlineData("library-purge", true)]
    [InlineData("library-purge", false)]
    public async Task A_change_in_Recently_deleted_is_settled_too(string button, bool reached)
    {
        var query = _library.Add("Daily orders", "SELECT 1;");
        _library.Deleted.Add(query.Id);
        var page = Page();
        page.Find("[data-testid=library-node-deleted]").Click();
        (_lossy.Lose, _lossy.Reaches) = (1, reached);

        page.WaitForElement($"{Row(query)} [data-testid={button}]").Click();
        page.WaitForAssertion(() => Assert.StartsWith(LostAnswer.Text, page.Find("[data-testid=library-error]").TextContent));
        await BackAsync(page);

        var purge = button == "library-purge";
        if (reached)
        {
            page.WaitForAssertion(() => Assert.Equal(purge ? "Deleted Daily orders permanently." : "Restored Daily orders to My queries.", _notifications.Sent.Single().Text));
            page.WaitForAssertion(() => Assert.Empty(page.FindAll(Row(query))));
            Assert.Empty(page.FindAll("[data-testid=library-error]"));
        }
        else
        {
            page.WaitForAssertion(() => Assert.Equal($"The connection was lost before Daily orders was {(purge ? "deleted permanently" : "restored")}. Try again.",
                page.Find("[data-testid=library-error]").TextContent));
            Assert.Empty(_notifications.Sent);
        }
    }

    /// <summary>The name typed for a folder is not lost, and a second press makes no second folder.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_folder_is_settled_or_asked_for_again_with_the_name_typed(bool reached)
    {
        var page = Page();
        (_lossy.Lose, _lossy.Reaches) = (1, reached);
        var answers = new Queue<string?>(new[] { "Monthly", null });
        _dialogs.PromptAnswer = _ => answers.Dequeue();

        page.Find("[data-testid=library-new-folder]").Click();
        page.WaitForAssertion(() => Assert.StartsWith(LostAnswer.Text, page.Find("[data-testid=library-error]").TextContent));
        Assert.Single(_dialogs.Prompts);
        await BackAsync(page);

        if (reached)
        {
            page.WaitForAssertion(() => Assert.Equal("Monthly", page.Find("[data-testid=library-list-title]").TextContent));   // shown, as after an answer
            Assert.Single(_dialogs.Prompts);
        }
        else
        {
            page.WaitForAssertion(() => Assert.Equal(2, _dialogs.Prompts.Count));
            Assert.Equal("Monthly", _dialogs.Prompts[1].InitialValue);
            Assert.StartsWith("The connection was lost before the folder Monthly was created. Try again.", _dialogs.Prompts[1].Message);
        }
        Assert.Equal(reached ? 1 : 0, _library.Folders.Count(f => f.Name == "Monthly"));
    }

    [Theory]
    [InlineData("rename", true)]
    [InlineData("delete", true)]
    [InlineData("delete", false)]
    public async Task A_change_of_a_folder_is_settled_from_the_list(string action, bool reached)
    {
        var folder = _library.AddFolder("Sales");
        _dialogs.PromptAnswer = _ => "Sales 2026";
        var page = Page();
        page.Find($"[data-testid=library-folder-{folder.Id}]").Click();
        (_lossy.Lose, _lossy.Reaches) = (1, reached);

        page.WaitForElement("[data-testid=library-folder-actions]").Click();
        page.WaitForElement($"[data-testid=library-folder-{action}]").Click();
        page.WaitForAssertion(() => Assert.StartsWith(LostAnswer.Text, page.Find("[data-testid=library-error]").TextContent));
        var saidGone = false;
        page.OnMarkupUpdated += (_, _) => saidGone |= page.Markup.Contains(SavedQueries.FolderGone);
        await BackAsync(page);

        if (!reached)
            page.WaitForAssertion(() => Assert.Equal("The connection was lost before Sales was deleted. Try again.", page.Find("[data-testid=library-error]").TextContent));
        else if (action == "rename") page.WaitForAssertion(() => Assert.Equal("Sales 2026", page.Find("[data-testid=library-list-title]").TextContent));
        else page.WaitForAssertion(() => Assert.Equal("Moved Sales to Recently deleted.", _notifications.Sent.Single().Text));
        if (reached) page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=library-error]")));
        Assert.False(saidGone);   // "you no longer have access to it", about the folder one has just deleted
    }

    /// <summary>The page was left while the change was on its way: the message stays until it was read.</summary>
    [Fact]
    public void An_answer_lost_after_the_page_was_left_is_said_all_the_same()
    {
        var query = _library.Add("Daily orders", "SELECT 1;");
        var page = Page();
        _lossy.Lose = 1;
        _lossy.Slow = new TaskCompletionSource();
        page.Find($"{Row(query)} [data-testid=library-delete]").Click();

        page.Instance.Dispose();
        _lossy.Slow.SetResult();

        page.WaitForAssertion(() => Assert.StartsWith(LostAnswer.Text, _notifications.Staying.Single().Text));
    }

    /// <summary>LN-2.</summary>
    [Fact]
    public void A_change_that_takes_long_says_so_and_so_does_a_second_press()
    {
        var query = _library.Add("Daily orders", "SELECT 1;");
        var page = Page();
        _lossy.Slow = new TaskCompletionSource();

        page.Find($"{Row(query)} [data-testid=library-delete]").Click();
        Assert.Equal(string.Empty, page.Find("[data-testid=library-working]").TextContent.Trim());   // most answers come at once

        page.WaitForAssertion(() => Assert.Equal("Deleting “Daily orders”…", page.Find("[data-testid=library-working]").TextContent.Trim()), TimeSpan.FromSeconds(5));
        page.Find($"{Row(query)} [data-testid=library-delete]").Click();
        page.WaitForAssertion(() => Assert.Equal("Still deleting “Daily orders”…", page.Find("[data-testid=library-working]").TextContent.Trim()));
        _lossy.Slow.SetResult();

        page.WaitForAssertion(() => Assert.Equal(string.Empty, page.Find("[data-testid=library-working]").TextContent.Trim()));
        Assert.Equal("Moved Daily orders to Recently deleted.", _notifications.Sent.Single().Text);
        Assert.Single(_library.Sent<LibraryActionRequest>());
    }

    // ── Versions ────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_restore_without_an_answer_is_settled_from_the_versions(bool reached)
    {
        var query = _library.Add("Daily orders", "SELECT 1;");
        await _library.ActAsync(new LibraryActionRequest { Action = LibraryActions.Save, QueryId = query.Id, SqlText = "SELECT 2;", BaseVersion = 1 });
        var page = Page();
        page.Find($"{Row(query)} [data-testid=library-versions]").Click();
        page.WaitForElement("[data-testid=library-version-pick-1]").Change(true);
        (_lossy.Lose, _lossy.Reaches) = (1, reached);

        page.Find("[data-testid=library-versions-restore]").Click();
        page.WaitForAssertion(() => Assert.StartsWith(LostAnswer.Text, page.Find("[data-testid=library-versions-message]").TextContent));
        await BackAsync(page);

        if (reached)
        {
            page.WaitForAssertion(() => Assert.Equal("Restored as version 3 of Daily orders.", _notifications.Sent.Single().Text));
            page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=library-versions-dialog]")));
        }
        else
        {
            page.WaitForAssertion(() => Assert.Equal("The connection was lost before the version was restored. Try again.", page.Find("[data-testid=library-versions-message]").TextContent));
            Assert.Empty(_notifications.Sent);
        }
        Assert.Equal(reached ? 3 : 2, query.Version);
    }
}
