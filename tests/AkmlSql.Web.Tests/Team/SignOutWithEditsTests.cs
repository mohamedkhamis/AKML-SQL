using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Admin;
using AkmlSql.Web.Tests.Bridge;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29, SI-1: signing out with changes in the results grid that are not applied. The question comes before the
/// session ends, so "Keep editing" keeps the grid, and the reload that follows a sign-out asks nothing more.
/// </summary>
public sealed class SignOutWithEditsTests : IDisposable
{
    private readonly BunitContext _ctx = new();
    private readonly FakeTeamAccount _team = new();
    private readonly FakeDialogService _dialogs = new();
    private readonly UnappliedEdits _edits = new();
    private int _count;

    public SignOutWithEditsTests()
    {
        _ctx.JSInterop.Mode = JSRuntimeMode.Loose;
        _ctx.Services.AddSingleton<ITeamAccount>(_team);
        _ctx.Services.AddSingleton<IDialogService>(_dialogs);
        _ctx.Services.AddSingleton<IUnappliedEdits>(_edits);
        _edits.Track(() => _count);
        _team.As("dev");
    }

    public void Dispose() => _ctx.Dispose();

    private static void Choose(IRenderedComponent<AccountMenu> cut, string item)
    {
        cut.Find("[data-testid=status-account]").Click();
        cut.Find($"[data-testid={item}]").Click();
    }

    [Fact]
    public void Keep_editing_leaves_the_session_open()
    {
        _count = 2;
        _dialogs.ConfirmAnswer = _ => false;
        var cut = _ctx.Render<AccountMenu>();

        Choose(cut, "account-menu-signout");

        var question = Assert.Single(_dialogs.Confirms);
        Assert.Equal("Discard 2 pending edits?", question.Title);
        Assert.Equal("Keep editing", question.CancelLabel);
        Assert.Equal("Discard and sign out", question.ConfirmLabel);
        Assert.True(question.Destructive);
        Assert.Empty(_team.SignOuts);
    }

    [Fact]
    public void Discard_signs_out_and_nothing_to_discard_asks_nothing()
    {
        _count = 1;
        var cut = _ctx.Render<AccountMenu>();
        Choose(cut, "account-menu-signout");
        Assert.Equal("Discard 1 pending edit?", Assert.Single(_dialogs.Confirms).Title);
        Assert.Single(_team.SignOuts);

        _count = 0;
        Choose(cut, "account-menu-signout");
        Assert.Single(_dialogs.Confirms);
        Assert.Equal(2, _team.SignOuts.Count);
    }

    [Fact]
    public void Removing_the_browsers_data_names_the_edits_in_its_one_question()
    {
        _count = 1;
        _dialogs.ConfirmAnswer = _ => false;
        var cut = _ctx.Render<AccountMenu>();

        Choose(cut, "account-menu-signout-remove");

        var question = Assert.Single(_dialogs.Confirms);
        Assert.Contains("1 pending edit", Assert.Single(question.Details!), StringComparison.Ordinal);
        Assert.Empty(_team.SignOuts);
    }

    /// <summary>CC-7: a temporary password is no change to save, so the question has its own words.</summary>
    [Fact]
    public void Signing_out_names_a_temporary_password_that_was_not_copied()
    {
        _dialogs.ConfirmAnswer = _ => false;
        var cut = _ctx.Render<AccountMenu>();
        var page = _ctx.Render<TemporaryPasswordLock>(p => p.Add(l => l.Usernames, new[] { "erin" }));
        const string said = "The temporary password of erin is shown only on the Users page. If you have not copied it, you have to reset the password again.";

        Choose(cut, "account-menu-signout");
        Assert.Equal(said, Assert.Single(_dialogs.Confirms).Message);
        Choose(cut, "account-menu-signout-remove");
        Assert.Equal(said, Assert.Single(_dialogs.Confirms.Last().Details!));
        _count = 2;
        Choose(cut, "account-menu-signout");
        Assert.Equal(new[] { "2 pending edits in the results grid", "the temporary password of erin, shown only on the Users page" }, _dialogs.Confirms.Last().Details!);

        page.Render(p => p.Add(l => l.Usernames, Array.Empty<string>()));
        _count = 0;
        Choose(cut, "account-menu-signout");
        Assert.Equal(3, _dialogs.Confirms.Count);
    }

    /// <summary>AD-35: the unsaved changes of the open page went with the sign-out, without a word.</summary>
    [Fact]
    public void Unsaved_work_of_the_open_page_is_asked_about_too_and_all_of_it_in_one_question()
    {
        _dialogs.ConfirmAnswer = _ => false;
        var cut = _ctx.Render<AccountMenu>();
        var page = _ctx.Render<UnsavedLock>(p => p.Add(l => l.What, "the security policy"));

        Choose(cut, "account-menu-signout");
        var one = Assert.Single(_dialogs.Confirms);
        Assert.Equal("Sign out without saving?", one.Title);
        Assert.Equal("Your changes to the security policy are not saved.", one.Message);
        Assert.Equal("Sign out", one.ConfirmLabel);
        Assert.True(one.Destructive);

        _count = 2;
        Choose(cut, "account-menu-signout");
        var both = _dialogs.Confirms.Last();
        Assert.Equal("Sign out without saving?", both.Title);
        Assert.Equal(new[] { "2 pending edits in the results grid", "your changes to the security policy" }, both.Details!);

        Choose(cut, "account-menu-signout-remove");
        Assert.Equal(new[] { "2 pending edits in the results grid are discarded.", "Your changes to the security policy are discarded." }, _dialogs.Confirms.Last().Details!);
        Assert.Empty(_team.SignOuts);

        // The page was saved or left: nothing is asked any more.
        page.Instance.Dispose();
        _count = 0;
        Choose(cut, "account-menu-signout");
        Assert.Equal(3, _dialogs.Confirms.Count);
        Assert.Single(_team.SignOuts);
    }

    /// <summary>XC-5: over an empty tab the question did not say where the changes are.</summary>
    [Theory]
    [InlineData(new[] { "SQLQuery1" }, "results grid of SQLQuery1")]
    [InlineData(new[] { "a.sql", "SQLQuery2" }, "results grids of a.sql and SQLQuery2")]
    public void Changes_in_other_tabs_are_named_by_their_tab(string[] tabs, string where)
    {
        _edits.Track(() => 2, null, () => tabs);
        _dialogs.ConfirmAnswer = _ => false;
        var cut = _ctx.Render<AccountMenu>();

        Choose(cut, "account-menu-signout");
        Assert.Equal($"The changes in the {where} have not been applied. Signing out discards them.", Assert.Single(_dialogs.Confirms).Message);
        Choose(cut, "account-menu-signout-remove");
        Assert.Equal($"2 pending edits in the {where} are discarded.", Assert.Single(_dialogs.Confirms.Last().Details!));
        _edits.Hold(this, "the security policy");
        Choose(cut, "account-menu-signout");
        Assert.Equal($"2 pending edits in the {where}", _dialogs.Confirms.Last().Details![0]);
    }

    /// <summary>GR-6: the changes of an Apply without an answer may be in the table; the question does not say that they are not.</summary>
    [Fact]
    public void Changes_that_may_be_saved_already_are_not_called_unapplied()
    {
        _edits.Track(() => 1, () => true);
        _dialogs.ConfirmAnswer = _ => false;
        var cut = _ctx.Render<AccountMenu>();

        Choose(cut, "account-menu-signout");
        var question = Assert.Single(_dialogs.Confirms);
        Assert.Contains("may already be saved", question.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("not been applied", question.Message, StringComparison.Ordinal);

        Choose(cut, "account-menu-signout-remove");
        Assert.Equal("1 pending edit in the results grid is discarded, but may already be saved.", Assert.Single(_dialogs.Confirms.Last().Details!));
    }

    /// <summary>CN-11: a browser that can't keep the SQL loses a query only when one is not saved.</summary>
    [Fact]
    public async Task A_full_browser_is_a_reason_to_ask_only_while_a_query_is_not_saved()
    {
        var store = new FullStore();
        var tabs = new QueryTabs(store, new SqlConnectionService(new FakeEngineBridge(), new DiagnosticsRingBuffer(new InMemoryIndexedDbAdapter())), _dialogs, new FakeNotificationService(), new NoDownloads());
        await tabs.LoadAsync();
        _ctx.Services.AddSingleton<IEditorSessionStore>(store);
        _ctx.Services.AddSingleton<IQueryTabs>(tabs);
        var cut = _ctx.Render<AccountMenu>();

        Choose(cut, "account-menu-signout");
        Assert.Empty(_dialogs.Confirms);
        Assert.Single(_team.SignOuts);

        tabs.Active!.Document.OnTextChanged("SELECT 1");
        _dialogs.ConfirmAnswer = _ => false;
        Choose(cut, "account-menu-signout");
        Assert.Contains("every query that is not saved is lost", Assert.Single(_dialogs.Confirms).Message, StringComparison.Ordinal);
        Assert.Single(_team.SignOuts);
    }

    private sealed class FullStore : IEditorSessionStore
    {
        public EditorStoreFailure Failure => EditorStoreFailure.StorageFull;
        public Task SaveAsync(EditorSessionRecord record) => Task.CompletedTask;
        public Task FlushAsync() => Task.CompletedTask;
        public Task<EditorSessionRecord?> RestoreAsync() => Task.FromResult<EditorSessionRecord?>(null);
        public Task ClearAsync() => Task.CompletedTask;
    }

    private sealed class NoDownloads : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    /// <summary>The session ended, or another person signed in, while the question was open: its answer is not theirs.</summary>
    [Fact]
    public void An_answer_that_comes_after_the_account_changed_signs_nobody_out()
    {
        _count = 1;
        _dialogs.ConfirmAnswer = _ => { _team.As("someone-else"); return true; };
        var cut = _ctx.Render<AccountMenu>();

        Choose(cut, "account-menu-signout");

        Assert.Empty(_team.SignOuts);
    }

    [Fact]
    public void An_old_editor_page_does_not_take_the_count_of_the_new_one_away()
    {
        Func<int> first = () => 1, second = () => 2;
        _edits.Track(first);
        _edits.Track(second);
        _edits.Untrack(first);
        Assert.Equal(2, _edits.Count);
        _edits.Untrack(second);
        Assert.Equal(0, _edits.Count);
    }
}
