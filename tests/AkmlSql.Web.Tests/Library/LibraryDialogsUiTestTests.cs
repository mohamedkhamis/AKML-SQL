using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Library;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// UI test 2026-12-29, the saved-query dialogs: Save and Saved meanwhile keep the keyboard and give it back (LQ-5); the save form
/// opens before the library has answered and nothing it reads later changes what was typed (LQ-9), its name is selected (LQ-30) and an empty one says
/// what is wrong (LQ-36); in Versions a failed Compare or Restore leaves the list, the ticks and the focus (LQ-35).
/// </summary>
public sealed class LibraryDialogsUiTestTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeLibrary _library = new();
    private readonly LibraryDialogs _dialogs = new();
    private readonly BunitJSModuleInterop _ui;

    public LibraryDialogsUiTestTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ui = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
        _ui.Setup<bool>("stashFocus", _ => true).SetResult(true);
        _ctx.Services.AddSingleton<ILibraryService>(_library);
        _ctx.Services.AddSingleton<ILibraryDialogs>(_dialogs);
    }

    public void Dispose() => _ctx.Dispose();

    private static LibrarySaveQuestion SaveQuestion(string name = "SQLQuery1") => new("Save to Saved queries", name,
        new[] { new LibraryFolderChoice(FakeLibrary.RootId, "My queries") }, FakeLibrary.RootId, null, false, false, null, "Connect the tab to link its connection.");

    private List<string> Calls => _ui.Invocations.Select(i => i.Identifier).ToList();

    // ── LQ-5: the keyboard ──────────────────────────────────────────────────────────────────────────────

    /// <summary>An answer that could not be saved comes back: the reason stands over what was typed, and is read with the dialog.</summary>
    [Fact]
    public void A_question_that_comes_back_says_why()
    {
        var host = _ctx.Render<LibraryDialogHost>();
        _ = _dialogs.AskSaveAsync(SaveQuestion("The answer") with { Problem = "The folder was deleted.", Description = "Why it is 42" });

        var problem = host.WaitForElement("[data-testid=library-save-problem]");

        Assert.Equal("Not saved. The folder was deleted.", problem.TextContent);
        Assert.Equal(problem.Id, host.Find("[role=dialog]").GetAttribute("aria-describedby"));
        Assert.Equal("The answer", host.Find("[data-testid=library-save-name]").GetAttribute("value"));
        Assert.Contains("Why it is 42", host.Find("[data-testid=library-save-description]").TextContent + host.Find("[data-testid=library-save-description]").GetAttribute("value"));
    }

    /// <summary>LN-1: "Not saved." only when that is known; when the connection is back the dialog reads the list again and says what became of it.</summary>
    [Fact]
    public async Task A_lost_answer_is_not_called_a_failure_and_is_settled_when_the_connection_is_back()
    {
        var bridge = new AkmlSql.Web.Tests.Bridge.FakeEngineBridge();
        _ctx.Services.AddSingleton<IEngineBridge>(bridge);
        var host = _ctx.Render<LibraryDialogHost>();
        var lost = LostAnswer.OfLibrary(LibraryActions.SaveAs)!;
        var question = SaveQuestion("The answer") with { Problem = lost };
        var reads = 0;
        _ = _dialogs.AskSaveAsync(question with
        {
            Read = () => Task.FromResult(++reads == 1
                ? question with { ReadError = "Can't reach the AKML server." }
                : question with { Problem = "The answer was saved before the connection was lost.", Saved = true }),
        });
        Assert.Equal(lost, host.WaitForElement("[data-testid=library-save-problem]").TextContent);
        host.Find("[data-testid=library-save-name]").Input("Typed meanwhile");

        await host.InvokeAsync(() => bridge.SetState(BridgeState.Open));

        host.WaitForAssertion(() => Assert.Equal("The answer was saved before the connection was lost.", host.Find("[data-testid=library-save-problem]").TextContent));
        Assert.Empty(host.FindAll("[data-testid=library-save-read-error]"));
        Assert.Equal("Typed meanwhile", host.Find("[data-testid=library-save-name]").GetAttribute("value"));
        Assert.Equal(2, reads);
    }

    /// <summary>The review of LN-1: begun anew, the box named the tab, and Save made a second query. Save pressed before the list was read waits for
    /// the words about it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_name_of_the_query_that_was_saved_after_all_stands_in_the_box(bool pressedEarly)
    {
        var host = _ctx.Render<LibraryDialogHost>();
        var question = SaveQuestion();
        var read = new TaskCompletionSource<LibrarySaveQuestion>();
        var answer = _dialogs.AskSaveAsync(question with { Read = () => read.Task });
        host.WaitForElement("[data-testid=library-save-name]");
        if (pressedEarly) await host.Find("[data-testid=library-save-confirm]").ClickAsync(new());

        await host.InvokeAsync(() => read.SetResult(question with { Name = "The answer", Problem = "The answer was saved before the connection was lost.", Saved = true }));

        host.WaitForAssertion(() => Assert.Equal("The answer", host.Find("[data-testid=library-save-name]").GetAttribute("value")));
        Assert.False(answer.IsCompleted);
        host.Find("[data-testid=library-save-confirm]").Click();
        Assert.Equal("The answer", (await answer)!.Name);
    }

    /// <summary>
    /// The host of these dialogs lends them its script module. When the session ends both go with the workspace, the host first,
    /// and the page said "Something went wrong" over the sign-in form.
    /// </summary>
    [Fact]
    public async Task A_dialog_that_goes_with_the_workspace_leaves_the_module_that_is_gone_alone()
    {
        var module = new LentModule();
        var focus = new DialogFocus(_ctx.JSInterop.JSRuntime);
        await focus.OpenAsync(module, default, default, selectText: true);
        Assert.Contains("trapTab", module.Calls);
        await module.DisposeAsync();

        await focus.DisposeAsync();

        Assert.DoesNotContain("restoreFocus", module.Calls);
    }

    /// <summary>As the browser's own: after it is disposed every call throws.</summary>
    private sealed class LentModule : IJSObjectReference
    {
        private bool _gone;
        public List<string> Calls { get; } = new();

        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args)
        {
            ObjectDisposedException.ThrowIf(_gone, this);
            Calls.Add(identifier);
            return ValueTask.FromResult(typeof(T) == typeof(bool) ? (T)(object)true : default(T)!);
        }

        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<T>(identifier, args);
        public ValueTask DisposeAsync() { _gone = true; return ValueTask.CompletedTask; }
    }

    [Theory]
    [InlineData("save", "confirm")]
    [InlineData("save", "cancel")]
    [InlineData("save", "escape")]
    [InlineData("save", "enter")]
    [InlineData("save", "signed-out")]
    [InlineData("conflict", "newest")]
    [InlineData("conflict", "copy")]
    [InlineData("conflict", "cancel")]
    [InlineData("conflict", "escape")]
    [InlineData("conflict", "signed-out")]
    public async Task The_dialog_keeps_the_keyboard_and_gives_it_back_once(string kind, string how)
    {
        var host = _ctx.Render<LibraryDialogHost>();
        object question = kind == "save" ? SaveQuestion() : new LibraryConflictQuestion("Daily orders", 1, 2);
        Task answer = question is LibrarySaveQuestion save ? _dialogs.AskSaveAsync(save) : _dialogs.AskConflictAsync((LibraryConflictQuestion)question);
        var panel = host.WaitForElement($"[data-testid=library-{kind}-dialog]");
        host.WaitForAssertion(() => Assert.Single(_ui.Invocations["trapTab"]));

        var panelRef = panel.GetAttribute("blazor:elementReference");
        Assert.Equal(panelRef, Assert.IsType<ElementReference>(Assert.Single(_ui.Invocations["stashFocus"]).Arguments[0]).Id);
        Assert.Equal(panelRef, Assert.IsType<ElementReference>(_ui.Invocations["trapTab"][0].Arguments[0]).Id);
        Assert.Empty(_ui.Invocations["restoreFocus"]);

        switch (how)
        {
            case "escape": panel.KeyDown(new KeyboardEventArgs { Key = "Escape" }); break;
            case "enter": host.Find("[data-testid=library-save-name]").KeyDown(new KeyboardEventArgs { Key = "Enter" }); break;
            case "signed-out": _dialogs.Complete(question, null); break;   // the host does it when the session ends
            default: host.Find($"[data-testid=library-{kind}-{how}]").Click(); break;
        }

        host.WaitForAssertion(() => Assert.Empty(host.FindAll("[role=dialog]")));
        await answer.WaitAsync(TimeSpan.FromSeconds(15));   // it completes without a render, which is what WaitForAssertion looks at
        await host.InvokeAsync(() => { });
        Assert.Single(_ui.Invocations["restoreFocus"]);
    }

    [Fact]
    public void Enter_saves_only_from_a_press_of_its_own()
    {
        var host = _ctx.Render<LibraryDialogHost>();
        var answer = _dialogs.AskSaveAsync(SaveQuestion());
        var name = host.WaitForElement("[data-testid=library-save-name]");
        host.WaitForAssertion(() => Assert.Single(_ui.Invocations["suppressEnterDefault"]));

        name.KeyDown(new KeyboardEventArgs { Key = "Enter", Repeat = true });        // the key that opened the dialog is still down
        name.KeyDown(new KeyboardEventArgs { Key = "Enter", IsComposing = true });   // it ends a word of an input method
        Assert.False(answer.IsCompleted);

        name.KeyDown(new KeyboardEventArgs { Key = "Enter" });
        Assert.Equal("SQLQuery1", answer.Result!.Name);
    }

    // ── LQ-9, LQ-30: the name ───────────────────────────────────────────────────────────────────────────

    private readonly TaskCompletionSource<LibrarySaveQuestion> _read = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static readonly LibrarySaveQuestion Unread = SaveQuestion() with { Folders = Array.Empty<LibraryFolderChoice>(), FolderId = null, LinkUnavailableReason = null };

    /// <summary>What the library says: two folders, and a query named "Monthly report" in the one that is chosen.</summary>
    private static LibrarySaveQuestion Known => SaveQuestion() with
    {
        Folders = new[] { new LibraryFolderChoice(FakeLibrary.RootId, "My queries"), new LibraryFolderChoice("f1", "My queries / Sales") },
        FolderId = "f1",
        Description = "Morning check",
        CanLink = true, Link = true, LinkDescription = "Northwind dev — Northwind",
        Existing = new[] { new QueryHeaderDto { Id = "q1", FolderId = "f1", Name = "Monthly report" } },
    };

    private readonly List<LibrarySaveAnswer?> _answers = new();

    private IRenderedComponent<LibrarySaveDialog> SaveDialog(Func<Task<LibrarySaveQuestion>>? read = null) => _ctx.Render<LibrarySaveDialog>(p => p
        .Add(c => c.Question, Unread with { Read = read ?? (() => _read.Task) })
        .Add(c => c.OnDone, EventCallback.Factory.Create<LibrarySaveAnswer?>(this, a => _answers.Add(a))));

    [Fact]
    public void The_dialog_is_there_before_the_folders_and_they_change_nothing_typed()
    {
        var dialog = SaveDialog();
        Assert.Equal("SQLQuery1", dialog.Find("[data-testid=library-save-name]").GetAttribute("value"));
        Assert.Equal("Loading…", dialog.Find("[data-testid=library-save-folder]").TextContent.Trim());
        Assert.False(dialog.Find("[data-testid=library-save-confirm]").HasAttribute("disabled"));   // no "Choose a folder."
        dialog.Find("[data-testid=library-save-name]").Input("Monthly report 100");
        dialog.Find("[data-testid=library-save-description]").Input("Mine");

        _read.SetResult(Known);

        dialog.WaitForAssertion(() => Assert.Equal(new[] { "My queries", "My queries / Sales" }, dialog.FindAll("[data-testid=library-save-folder] option").Select(o => o.TextContent)));
        Assert.Equal("Monthly report 100", dialog.Find("[data-testid=library-save-name]").GetAttribute("value"));
        Assert.Equal("Northwind dev — Northwind", dialog.Find("[data-testid=library-save-link-detail]").TextContent.Trim());
        Assert.Empty(_answers);
        dialog.Find("[data-testid=library-save-confirm]").Click();
        // The answer comes once the dialog has given the focus back, which can be after the click returned.
        dialog.WaitForAssertion(() => Assert.Equal(new LibrarySaveAnswer("Monthly report 100", "f1", "Mine", true), Assert.Single(_answers)));
    }

    [Fact]
    public void A_description_nobody_wrote_comes_from_the_saved_query()
    {
        var dialog = SaveDialog();
        _read.SetResult(Known);
        dialog.WaitForAssertion(() => Assert.Contains("Morning check", dialog.Find("[data-testid=library-save-description]").TextContent));
    }

    [Fact]
    public void Save_waits_for_the_folders_says_so_and_saves_once()
    {
        var dialog = SaveDialog();
        dialog.Find("[data-testid=library-save-name]").Input("Orders");

        dialog.Find("[data-testid=library-save-name]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        dialog.Find("[data-testid=library-save-confirm]").Click();

        Assert.Empty(_answers);
        Assert.Equal("Saves as soon as the folders are loaded…", dialog.Find("[data-testid=library-save-status]").TextContent);
        Assert.Equal("true", dialog.Find("[data-testid=library-save-confirm]").GetAttribute("aria-disabled"));
        _read.SetResult(Known);
        dialog.WaitForAssertion(() => Assert.Equal(new LibrarySaveAnswer("Orders", "f1", "Morning check", true), Assert.Single(_answers)));
    }

    /// <summary>That the folder has a query of that name could not be seen when Enter was pressed: it is shown, not saved over their head.</summary>
    [Fact]
    public void An_Enter_before_the_folders_does_not_save_a_second_query_of_that_name_unseen()
    {
        var dialog = SaveDialog();
        dialog.Find("[data-testid=library-save-name]").Input("Monthly report");
        dialog.Find("[data-testid=library-save-name]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        // What is typed on is meant for the query, not for the name that was confirmed.
        Assert.True(dialog.Find("[data-testid=library-save-name]").HasAttribute("readonly"));

        _read.SetResult(Known);

        dialog.WaitForElement("[data-testid=library-save-name-taken]");
        Assert.Empty(_answers);
        Assert.False(dialog.Find("[data-testid=library-save-name]").HasAttribute("readonly"));
        Assert.Equal(string.Empty, dialog.Find("[data-testid=library-save-status]").TextContent);
        dialog.Find("[data-testid=library-save-confirm]").Click();
        Assert.Equal("Monthly report", Assert.Single(_answers)!.Name);
    }

    [Fact]
    public async Task Escape_takes_back_an_Enter_that_waits_for_the_folders()
    {
        var dialog = SaveDialog();
        dialog.Find("[data-testid=library-save-name]").KeyDown(new KeyboardEventArgs { Key = "Enter" });
        dialog.Find("[data-testid=library-save-dialog]").KeyDown(new KeyboardEventArgs { Key = "Escape" });

        _read.SetResult(Known);

        await Task.Delay(50);
        Assert.Null(Assert.Single(_answers));
    }

    [Theory]
    [InlineData("library-save-retry")]
    [InlineData("library-save-confirm")]
    public void Folders_that_cannot_be_read_are_said_and_the_name_stays_for_the_next_try(string button)
    {
        var fails = true;
        var dialog = SaveDialog(() => Task.FromResult(fails ? Unread with { ReadError = "Can't reach the AKML server." } : Known));
        dialog.Find("[data-testid=library-save-name]").Input("Orders");
        Assert.Contains("Can't reach the AKML server.", dialog.Find("[data-testid=library-save-read-error]").TextContent);
        dialog.Find("[data-testid=library-save-confirm]").Click();
        Assert.Empty(_answers);

        fails = false;
        dialog.Find($"[data-testid={button}]").Click();

        Assert.Empty(dialog.FindAll("[data-testid=library-save-read-error]"));
        if (button == "library-save-retry") dialog.Find("[data-testid=library-save-confirm]").Click();
        Assert.Equal(new LibrarySaveAnswer("Orders", "f1", "Morning check", true), Assert.Single(_answers));
    }

    [Fact]
    public void The_suggested_name_is_selected_so_typing_replaces_it()
    {
        var host = _ctx.Render<LibraryDialogHost>();
        _ = _dialogs.AskSaveAsync(SaveQuestion());

        var name = host.WaitForElement("[data-testid=library-save-name]").GetAttribute("blazor:elementReference");
        host.WaitForAssertion(() => Assert.Single(_ui.Invocations["selectText"]));

        Assert.Equal(name, Assert.IsType<ElementReference>(_ui.Invocations["selectText"][0].Arguments[0]).Id);
        Assert.True(Calls.IndexOf("stashFocus") < Calls.IndexOf("selectText"));   // afterwards the box itself would be remembered
    }

    // ── LQ-15: a long folder path ───────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_path_too_long_for_the_box_is_written_out_below_it()
    {
        var deep = "My queries / Finance / 2026 / Quarterly closing / Working copies / Monthly statements";
        var dialog = _ctx.Render<LibrarySaveDialog>(p => p.Add(c => c.Question, SaveQuestion() with
        {
            Folders = new[] { new LibraryFolderChoice(FakeLibrary.RootId, "My queries"), new LibraryFolderChoice("deep", deep) },
        }));
        Assert.Empty(dialog.FindAll("[data-testid=library-save-folder-path]"));

        dialog.Find("[data-testid=library-save-folder]").Change("deep");

        Assert.Equal("Saves in " + deep, dialog.Find("[data-testid=library-save-folder-path]").TextContent);
    }

    // ── LQ-36: an empty name ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_cleared_name_says_what_is_wrong_where_it_is_wrong()
    {
        var dialog = _ctx.Render<LibrarySaveDialog>(p => p.Add(c => c.Question, SaveQuestion()));
        Assert.Equal("false", dialog.Find("[data-testid=library-save-name]").GetAttribute("aria-invalid"));

        dialog.Find("[data-testid=library-save-name]").Input("");

        var error = dialog.Find("[data-testid=library-save-name-error]");
        Assert.Equal("Enter a name.", error.TextContent);
        Assert.Equal("alert", error.GetAttribute("role"));
        Assert.Equal("true", dialog.Find("[data-testid=library-save-name]").GetAttribute("aria-invalid"));
        Assert.Equal(error.Id, dialog.Find("[data-testid=library-save-name]").GetAttribute("aria-describedby"));

        dialog.Find("[data-testid=library-save-name]").Input("Orders");
        Assert.Empty(dialog.FindAll("[data-testid=library-save-name-error]"));
        Assert.Equal("false", dialog.Find("[data-testid=library-save-name]").GetAttribute("aria-invalid"));
    }

    // ── LQ-35: Versions ─────────────────────────────────────────────────────────────────────────────────

    private const string Refused = "You have view access to this shared folder.";

    private readonly List<QueryHeaderDto> _restored = new();

    private (IRenderedComponent<LibraryVersionsDialog> Dialog, QueryDto Query) Versions(params int[] ticked)
    {
        var q = _library.Add("Daily orders", "SELECT 1;");
        q.SqlText = "SELECT 2;";
        q.Version = 2;
        _library.Versions[q.Id].Add(new VersionDto { Version = 2, Name = q.Name, SavedUtc = DateTimeOffset.UtcNow, SqlText = "SELECT 2;", Length = 9 });
        var dialog = _ctx.Render<LibraryVersionsDialog>(p => p
            .Add(c => c.Query, new QueryHeaderDto { Id = q.Id, FolderId = q.FolderId, Name = q.Name, Version = 2 })
            .Add(c => c.OnRestored, EventCallback.Factory.Create<QueryHeaderDto>(this, r => _restored.Add(r))));
        dialog.WaitForElement("[data-testid=library-version-2]");
        foreach (var version in ticked) dialog.Find($"[data-testid=library-version-pick-{version}]").Change(true);
        return (dialog, q);
    }

    private static string? Message(IRenderedComponent<LibraryVersionsDialog> dialog) =>
        dialog.FindAll("[data-testid=library-versions-message]").SingleOrDefault()?.TextContent.Trim();

    [Fact]
    public void A_refused_Restore_keeps_the_list_and_the_tick_and_the_message_goes_with_the_next_that_works()
    {
        var (dialog, _) = Versions(1);
        _library.ActAnswer = _ => new LibraryActionResponse { Ok = false, Status = LibraryStatuses.Refused, Message = Refused };

        dialog.Find("[data-testid=library-versions-restore]").Click();

        dialog.WaitForAssertion(() => Assert.Equal(Refused, Message(dialog)));
        Assert.True(dialog.Find("[data-testid=library-version-pick-1]").HasAttribute("checked"));
        // Not inside the part that scrolls: with a long list it was above what is on screen.
        Assert.Null(dialog.Find("[data-testid=library-versions-message]").Closest(".akml-library-versions-body"));

        _library.ActAnswer = null;
        dialog.Find("[data-testid=library-versions-restore]").Click();
        dialog.WaitForAssertion(() => Assert.Single(_restored));
        Assert.Null(Message(dialog));
    }

    [Fact]
    public void A_failed_Compare_keeps_the_list_and_Back_to_the_list_shows_it_without_the_old_error()
    {
        var (dialog, _) = Versions(1, 2);
        _library.ReadAnswer = r => r.Action == LibraryReadActions.GetVersion ? new LibraryResponse { Ok = false, Message = "Can't reach the AKML server." } : null;

        dialog.Find("[data-testid=library-versions-compare]").Click();

        dialog.WaitForAssertion(() => Assert.Equal("Can't reach the AKML server.", Message(dialog)));
        Assert.Equal(2, dialog.FindAll("[data-testid^=library-version-pick-][checked]").Count);

        _library.ReadAnswer = null;
        dialog.Find("[data-testid=library-versions-compare]").Click();
        dialog.WaitForElement("[data-testid=library-versions-compare-view]");
        Assert.Null(Message(dialog));
        dialog.Find("[data-testid=library-versions-back]").Click();
        dialog.WaitForElement("[data-testid=library-versions-list]");
        Assert.Null(Message(dialog));
    }

    /// <summary>A disabled button drops the focus to the page, where Escape does not close the dialog; the guard does the rest.</summary>
    [Fact]
    public async Task A_second_press_of_Restore_restores_nothing_more_and_the_button_keeps_the_focus()
    {
        var slow = new SlowActs(_library);
        _ctx.Services.AddSingleton<ILibraryService>(slow);
        var (dialog, _) = Versions(1);

        var restore = dialog.Find("[data-testid=library-versions-restore]");
        var first = restore.ClickAsync(new MouseEventArgs());
        var second = restore.ClickAsync(new MouseEventArgs());

        var busy = dialog.Find("[data-testid=library-versions-restore]");
        Assert.False(busy.HasAttribute("disabled"));
        Assert.Equal("true", busy.GetAttribute("aria-disabled"));
        slow.Go.SetResult();
        await Task.WhenAll(first, second);
        Assert.Single(_library.Sent<LibraryActionRequest>());
        Assert.Single(_restored);
        Assert.Null(dialog.Find("[data-testid=library-versions-restore]").GetAttribute("aria-disabled"));
    }

    /// <summary>The library, its answers to writes held until the test lets them go.</summary>
    private sealed class SlowActs(FakeLibrary inner) : ILibraryService
    {
        public TaskCompletionSource Go { get; } = new();
        public bool IsAvailable => true;
        public Task<LibraryResponse> ReadAsync(LibraryRequest request) => inner.ReadAsync(request);
        public Task<LibraryActionResponse> ImportAsync(string? folderId, IReadOnlyList<ImportFileDto> files) => inner.ImportAsync(folderId, files);

        public async Task<LibraryActionResponse> ActAsync(LibraryActionRequest request)
        {
            var reply = await inner.ActAsync(request);
            await Go.Task;
            return reply;
        }
    }
}
