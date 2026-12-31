using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Library;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// Review of PR #262 (2026-12-03), the library's dialogs. The Versions dialog takes the focus, keeps it through Compare and
/// Back to the list, and hands it back to the button that opened it (PS6, TM8): its Escape handler only hears keys while the
/// focus is inside. The save dialog says when the name is already used in the folder chosen (PS11): the engine keeps
/// both, on purpose or not, so it is a warning and Save still works.
/// </summary>
public sealed class LibraryDialogsReviewFixTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeLibrary _library = new();
    private readonly BunitJSModuleInterop _ui;

    public LibraryDialogsReviewFixTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ui = _ctx.JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<ILibraryService>(_library);
    }

    public void Dispose() => _ctx.Dispose();

    private static QueryHeaderDto Header(QueryDto q) => new() { Id = q.Id, FolderId = q.FolderId, Name = q.Name, Version = q.Version, ModifiedUtc = q.ModifiedUtc };

    private QueryDto TwoVersions()
    {
        var q = _library.Add("Daily orders", "SELECT 1;");
        q.SqlText = "SELECT 2;";
        q.Version = 2;
        _library.Versions[q.Id].Add(new VersionDto { Version = 2, Name = q.Name, SavedUtc = DateTimeOffset.UtcNow, SqlText = "SELECT 2;", Length = 9 });
        return q;
    }

    private IRenderedComponent<LibraryVersionsDialog> Versions(QueryDto q, Action? onClose = null)
    {
        var dialog = _ctx.Render<LibraryVersionsDialog>(p => p
            .Add(c => c.Query, Header(q))
            .Add(c => c.OnClose, EventCallback.Factory.Create(this, () => onClose?.Invoke())));
        dialog.WaitForElement("[data-testid=library-version-2]");
        return dialog;
    }

    private string? Preferred(int call) => _ui.Invocations["focusFirst"][call].Arguments.ElementAtOrDefault(1) as string;

    /// <summary>UI test 2026-12-29 (VA-3): year first in local time; in a review UTC, named in the column's heading. Someone who
    /// may only view a shared folder reviews nobody: local time, as in the row the dialog was opened from.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Versions_say_when_they_were_saved_year_first(bool review, bool readOnly)
    {
        var at = new DateTimeOffset(2026, 12, 3, 21, 5, 0, TimeSpan.Zero);
        var q = TwoVersions();
        _library.Versions[q.Id][1].SavedUtc = at;
        q.ModifiedUtc = at;
        _library.Reviewed["ana"] = new List<QueryDto> { q };
        var dialog = _ctx.Render<LibraryVersionsDialog>(p => p
            .Add(c => c.Query, Header(q))
            .Add(c => c.ReadOnly, readOnly)
            .Add(c => c.ForUserId, review ? "ana" : null));

        var row = dialog.WaitForElement("[data-testid=library-version-2]");
        Assert.Equal(review ? "2026-12-03 21:05" : LocalTime.Stamp(at), row.QuerySelectorAll("td")[2].TextContent);
        Assert.Equal(review ? "Saved (UTC)" : "Saved", dialog.FindAll("[data-testid=library-versions-list] th")[2].TextContent);
    }

    /// <summary>UI test 2026-12-29, RT-10: a colleague saved version 3 after the page read the query at version 2. Version 2 was called
    /// the current one and could not be restored, and version 3 could.</summary>
    [Fact]
    public void The_newest_version_in_the_list_is_the_current_one()
    {
        var q = TwoVersions();
        _library.Versions[q.Id].Add(new VersionDto { Version = 3, Name = q.Name, SavedUtc = DateTimeOffset.UtcNow, SqlText = "SELECT 3;", Length = 9 });

        var dialog = Versions(q);

        Assert.Equal("3 (current)", dialog.FindAll("[data-testid=library-version-3] td")[1].TextContent.Trim());
        Assert.Equal("2", dialog.FindAll("[data-testid=library-version-2] td")[1].TextContent.Trim());
        dialog.Find("[data-testid=library-version-pick-2]").Change(true);
        Assert.False(dialog.Find("[data-testid=library-versions-restore]").HasAttribute("disabled"));
        dialog.Find("[data-testid=library-version-pick-2]").Change(false);
        dialog.Find("[data-testid=library-version-pick-3]").Change(true);
        Assert.True(dialog.Find("[data-testid=library-versions-restore]").HasAttribute("disabled"));
    }

    // ── PS6: the Versions dialog and the focus ──────────────────────────────────────────────────────────

    [Fact]
    public void Versions_remembers_who_opened_it_and_keeps_Tab_inside()
    {
        var dialog = Versions(TwoVersions());

        dialog.WaitForAssertion(() => Assert.Single(_ui.Invocations["trapTab"]));
        Assert.Equal(".akml-library-versions", Assert.Single(_ui.Invocations["stashFocus"]).Arguments[0]);
        Assert.Empty(_ui.Invocations["restoreFocus"]);
    }

    [Fact]
    public void Compare_and_Back_to_the_list_put_the_focus_on_the_button_that_replaced_the_one_pressed()
    {
        var dialog = Versions(TwoVersions());
        dialog.Find("[data-testid=library-version-pick-1]").Change(true);
        dialog.Find("[data-testid=library-version-pick-2]").Change(true);

        dialog.Find("[data-testid=library-versions-compare]").Click();

        dialog.WaitForElement("[data-testid=library-versions-compare-view]");
        dialog.WaitForAssertion(() => Assert.Single(_ui.Invocations["focusFirst"]));
        Assert.Equal("[data-testid=library-versions-back]", Preferred(0));

        dialog.Find("[data-testid=library-versions-back]").Click();

        dialog.WaitForAssertion(() => Assert.Equal(2, _ui.Invocations["focusFirst"].Count));
        Assert.Equal("[data-testid=library-versions-compare]", Preferred(1));
    }

    [Theory]
    [InlineData("close")]
    [InlineData("escape")]
    [InlineData("escape-in-compare")]
    public async Task Closing_gives_the_focus_back_once(string how)
    {
        int closed = 0;
        var dialog = Versions(TwoVersions(), () => closed++);
        dialog.WaitForAssertion(() => Assert.Single(_ui.Invocations["stashFocus"]));

        switch (how)
        {
            case "close":
                dialog.Find("[data-testid=library-versions-close]").Click();
                break;
            case "escape":
                dialog.Find("[data-testid=library-versions-dialog]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
                break;
            default:
                dialog.Find("[data-testid=library-version-pick-1]").Change(true);
                dialog.Find("[data-testid=library-version-pick-2]").Change(true);
                dialog.Find("[data-testid=library-versions-compare]").Click();
                dialog.WaitForElement("[data-testid=library-versions-compare-view]");
                dialog.Find("[data-testid=library-versions-dialog]").KeyDown(new KeyboardEventArgs { Key = "Escape" });
                break;
        }

        dialog.WaitForAssertion(() => Assert.Equal(1, closed));
        Assert.Single(_ui.Invocations["restoreFocus"]);

        await _ctx.DisposeComponentsAsync();   // the page removes it: the focus is not handed back a second time
        Assert.Single(_ui.Invocations["restoreFocus"]);
    }

    [Fact]
    public async Task A_dialog_the_page_removes_gives_the_focus_back()
    {
        var dialog = Versions(TwoVersions());
        dialog.WaitForAssertion(() => Assert.Single(_ui.Invocations["stashFocus"]));

        await _ctx.DisposeComponentsAsync();   // a version was restored: the page takes the dialog away without Close

        Assert.Single(_ui.Invocations["restoreFocus"]);
    }

    // ── PS11: the same name twice in one folder ─────────────────────────────────────────────────────────

    private IRenderedComponent<LibrarySaveDialog> SaveDialog(string name, string folderId, Action<LibrarySaveAnswer?>? done = null)
    {
        var question = new LibrarySaveQuestion(
            Title: "Save to Saved queries",
            Name: name,
            Folders: LibraryEditorFlow.FolderChoices(_library.Folders),
            FolderId: folderId,
            Description: null,
            CanLink: false,
            Link: false,
            LinkDescription: null,
            LinkUnavailableReason: "Connect the tab to link its connection.")
        {
            Existing = _library.Queries.Where(q => !_library.Deleted.Contains(q.Id)).Select(Header).ToArray(),
        };
        return _ctx.Render<LibrarySaveDialog>(p => p
            .Add(c => c.Question, question)
            .Add(c => c.OnDone, EventCallback.Factory.Create<LibrarySaveAnswer?>(this, a => done?.Invoke(a))));
    }

    [Fact]
    public void Save_says_when_the_folder_already_has_a_query_of_that_name_and_still_saves()
    {
        _library.Add("Top customers", "SELECT 1;");
        LibrarySaveAnswer? answer = null;
        var dialog = SaveDialog("top customers ", FakeLibrary.RootId, a => answer = a);

        var warning = dialog.WaitForElement("[data-testid=library-save-name-taken]");
        Assert.Contains("already has a saved query named", warning.TextContent);
        Assert.Equal("status", warning.GetAttribute("role"));
        Assert.Contains("library-save-name-taken", dialog.Find("[data-testid=library-save-name]").GetAttribute("aria-describedby"));
        Assert.Equal("false", dialog.Find("[data-testid=library-save-name]").GetAttribute("aria-invalid"));   // a warning, not an error

        var save = dialog.Find("[data-testid=library-save-confirm]");
        Assert.False(save.HasAttribute("disabled"));
        save.Click();
        Assert.Equal("top customers", answer!.Name);
    }

    [Fact]
    public void The_warning_follows_the_name_and_the_folder()
    {
        var sales = _library.AddFolder("Sales");
        _library.Add("Top customers", "SELECT 1;");
        var dialog = SaveDialog("Top customers", FakeLibrary.RootId);
        dialog.WaitForElement("[data-testid=library-save-name-taken]");

        dialog.Find("[data-testid=library-save-folder]").Change(sales.Id);
        Assert.Empty(dialog.FindAll("[data-testid=library-save-name-taken]"));   // Sales has none of that name

        dialog.Find("[data-testid=library-save-folder]").Change(FakeLibrary.RootId);
        Assert.NotEmpty(dialog.FindAll("[data-testid=library-save-name-taken]"));

        dialog.Find("[data-testid=library-save-name]").Input("Top customers by country");
        Assert.Empty(dialog.FindAll("[data-testid=library-save-name-taken]"));
    }

    [Fact]
    public void Without_a_library_the_dialog_opens_as_before()
    {
        using var bare = new BunitContext();
        bare.JSInterop.Mode = JSRuntimeMode.Loose;
        var question = new LibrarySaveQuestion("Save to Saved queries", "Q", new[] { new LibraryFolderChoice(FakeLibrary.RootId, "My queries") },
            FakeLibrary.RootId, null, false, false, null, "Connect the tab to link its connection.");

        var dialog = bare.Render<LibrarySaveDialog>(p => p.Add(c => c.Question, question));

        Assert.Equal("Q", dialog.Find("[data-testid=library-save-name]").GetAttribute("value"));
        Assert.Empty(dialog.FindAll("[data-testid=library-save-name-taken]"));
    }
}
