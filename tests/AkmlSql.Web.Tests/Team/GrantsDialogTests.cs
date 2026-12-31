using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Admin;
using AkmlSql.Web.Shared.Library;
using AkmlSql.Web.Tests.Library;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29: the two dialogs that say who may use something — "Who can use" a shared connection and "Who has access" to
/// a shared folder. AD-6: until the list was read they say so, and nothing can be saved over it. AD-7: Save takes the role or
/// user still chosen in the picker along. AD-8: a change made from an older list is refused with a way to the current one.
/// </summary>
public sealed class GrantsDialogTests : AdminPageTestBase
{
    private const string Lost = "Can't reach the AKML server.";

    private readonly BunitJSModuleInterop _ui;
    private readonly DialogAdminClient _admin;
    private readonly DialogLibrary _library = new();
    private int _saved;
    private string? _alsoAdded;
    private int _refused;

    public GrantsDialogTests()
    {
        _ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        _ui.Mode = JSRuntimeMode.Loose;
        _admin = new DialogAdminClient(Admin);
        Ctx.Services.AddSingleton<ITeamAdminClient>(_admin);
        Ctx.Services.AddSingleton<ILibraryService>(_library);
        Team.As("khamis", TeamPermissions.All.ToArray());
        Admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "u-ana", Username = "ana", DisplayName = "Ana" } };
        Admin.SharedGrants["c1"] = new[] { Role(BuiltInRoles.Analyst) };
        _library.Inner.Grants = new[] { FolderRole(BuiltInRoles.Analyst) };
    }

    private static ConnectionGrantDto Role(string id) => new() { PrincipalType = PrincipalTypes.Role, PrincipalId = id, Level = GrantLevels.Full };

    private static FolderGrantDto FolderRole(string id) => new() { PrincipalType = PrincipalTypes.Role, PrincipalId = id, Access = FolderAccessLevels.Edit };

    /// <summary>The same steps on both dialogs: their test ids, and how the engine's answers are set.</summary>
    private sealed class Dialog
    {
        public required Func<IRenderedComponent<IComponent>> Open { get; init; }
        public required string Prefix { get; init; }
        public required string Row { get; init; }
        public required string Empty { get; init; }
        public required string Problems { get; init; }
        public required Action<string?> RefuseReading { get; init; }
        public required Func<int> Saves { get; init; }
        public required Func<string[]> LastSaved { get; init; }
        public required Func<string?> LastVersion { get; init; }
        public required Action<string, string[]> StoredNow { get; init; }
        public required Action<bool> Conflict { get; init; }
        /// <summary>The next save gets no answer; after it, one from another list than the stored one is refused.</summary>
        public required Action LoseAnswer { get; init; }

        public string Id(string part) => $"[data-testid={Prefix}{part}]";
        public string RowId(string principal) => $"[data-testid={Row}-{principal}]";
    }

    public static TheoryData<string> Both => new() { "connection", "folder" };

    private Dialog Of(string which) => which == "connection" ? Connection() : Folder();

    private Dialog Connection()
    {
        string? refuse = null, version = null;
        bool conflict = false, lose = false, checks = false;
        _admin.ConnectionAnswer = r => r.Action switch
        {
            SharedConnectionAdminActions.SetGrants when lose => Unanswered(),
            SharedConnectionAdminActions.SetGrants when checks && r.GrantsVersion != version => Refused(r),
            SharedConnectionAdminActions.GetGrants when refuse != null => new SharedConnectionAdminResponse { Ok = false, Message = refuse, Problems = new[] { refuse } },
            SharedConnectionAdminActions.GetGrants when version != null =>
                new SharedConnectionAdminResponse { Ok = true, Grants = Admin.SharedGrants["c1"], GrantsVersion = version },
            SharedConnectionAdminActions.SetGrants when conflict => Refused(r),
            _ => null,
        };
        SharedConnectionAdminResponse Unanswered()
        {
            lose = false;
            var text = LostAnswer.OfConnection(SharedConnectionAdminActions.SetGrants)!;
            return new SharedConnectionAdminResponse { Ok = false, Message = text, Problems = new[] { text } };
        }
        SharedConnectionAdminResponse Refused(SharedConnectionAdminRequest r)
        {
            Admin.ConnectionRequests.Add(r);
            return new SharedConnectionAdminResponse { Ok = false, Conflict = true, Message = "Changed meanwhile.", Problems = new[] { "Changed meanwhile." } };
        }
        SharedConnectionAdminRequest Last() => Admin.ConnectionRequests.Last(r => r.Action == SharedConnectionAdminActions.SetGrants);
        return new Dialog
        {
            Open = () => Ctx.Render(b =>
            {
                b.OpenComponent<ConnectionGrantsEditor>(0);
                b.AddAttribute(1, nameof(ConnectionGrantsEditor.Connection), new SharedConnectionDto { Id = "c1", Name = "Sales", DefaultDatabase = "Sales" });
                b.AddAttribute(2, nameof(ConnectionGrantsEditor.OnSaved), EventCallback.Factory.Create<string?>(this, also => { _saved++; _alsoAdded = also; }));
                b.AddAttribute(3, nameof(ConnectionGrantsEditor.OnRefused), EventCallback.Factory.Create(this, () => { _refused++; }));
                b.AddAttribute(4, nameof(ConnectionGrantsEditor.LoginCanWrite), true);
                b.CloseComponent();
            }),
            Prefix = "admin-connection-grants-", Row = "admin-connection-grant", Empty = "admin-connection-grants-empty", Problems = "admin-connection-grants-problems",
            RefuseReading = text => refuse = text,
            Saves = () => Admin.ConnectionRequests.Count(r => r.Action == SharedConnectionAdminActions.SetGrants),
            LastSaved = () => Last().Grants.Select(g => $"{g.PrincipalType}-{g.PrincipalId}:{g.Level}").ToArray(),
            LastVersion = () => Last().GrantsVersion,
            StoredNow = (v, roles) => { version = v; Admin.SharedGrants["c1"] = roles.Select(Role).ToArray(); },
            Conflict = on => conflict = on,
            LoseAnswer = () => lose = checks = true,
        };
    }

    private Dialog Folder()
    {
        string? refuse = null, version = null;
        bool conflict = false, lose = false, checks = false;
        _library.Inner.GrantsAnswer = r => r.Action switch
        {
            "set" when lose => Unanswered(),
            "set" when checks && r.GrantsVersion != version => new FolderGrantsResponse { Conflict = true, Message = "Changed meanwhile." },
            "get" when refuse != null => new FolderGrantsResponse { Message = refuse },
            "get" when version != null => new FolderGrantsResponse { Ok = true, Grants = _library.Inner.Grants, GrantsVersion = version },
            "set" when conflict => new FolderGrantsResponse { Conflict = true, Message = "Changed meanwhile." },
            _ => null,
        };
        FolderGrantsResponse Unanswered()
        {
            lose = false;
            return new FolderGrantsResponse { Message = LostAnswer.OfFolderGrants("set") };
        }
        FolderGrantsRequest Last() => _library.Inner.Sent<FolderGrantsRequest>().Last(r => r.Action == "set");
        return new Dialog
        {
            Open = () => Ctx.Render(b =>
            {
                b.OpenComponent<FolderGrantsEditor>(0);
                b.AddAttribute(1, nameof(FolderGrantsEditor.Folder), new FolderDto { Id = "shared", Name = "Reports", Kind = FolderKinds.Shared });
                b.AddAttribute(2, nameof(FolderGrantsEditor.OnSaved), EventCallback.Factory.Create<string?>(this, also => { _saved++; _alsoAdded = also; }));
                b.AddAttribute(3, nameof(FolderGrantsEditor.OnRefused), EventCallback.Factory.Create(this, () => { _refused++; }));
                b.CloseComponent();
            }),
            Prefix = "folder-grants-", Row = "folder-grant", Empty = "folder-grants-empty", Problems = "folder-grants-error",
            RefuseReading = text => refuse = text,
            Saves = () => _library.Inner.Sent<FolderGrantsRequest>().Count(r => r.Action == "set"),
            LastSaved = () => Last().Grants.Select(g => $"{g.PrincipalType}-{g.PrincipalId}:{g.Access}").ToArray(),
            LastVersion = () => Last().GrantsVersion,
            StoredNow = (v, roles) => { version = v; _library.Inner.Grants = roles.Select(FolderRole).ToArray(); },
            Conflict = on => conflict = on,
            LoseAnswer = () => lose = checks = true,
        };
    }

    // ── AD-6 ─────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Both))]
    public void Until_the_list_is_read_the_dialog_says_loading_and_nothing_can_be_saved(string which)
    {
        var dialog = Of(which);
        Admin.Gate = new TaskCompletionSource();

        var cut = dialog.Open();

        Assert.Contains("Loading…", cut.Find(dialog.Id("loading")).TextContent);
        Assert.Empty(cut.FindAll($"[data-testid={dialog.Empty}]"));
        AssertCannotSave(cut, dialog);

        Admin.Gate.SetResult();
        cut.WaitForElement(dialog.RowId("role-analyst"));
        Assert.False(cut.Find(dialog.Id("save")).HasAttribute("disabled"));
    }

    [Theory]
    [MemberData(nameof(Both))]
    public void A_list_that_could_not_be_read_is_not_an_empty_one_and_can_be_read_again(string which)
    {
        var dialog = Of(which);
        dialog.RefuseReading(Lost);

        var cut = dialog.Open();

        Assert.Contains(Lost, cut.WaitForElement($"[data-testid={dialog.Problems}]").TextContent);
        Assert.Empty(cut.FindAll($"[data-testid={dialog.Empty}]"));
        AssertCannotSave(cut, dialog);

        dialog.RefuseReading(null);
        cut.Find(dialog.Id("retry")).Click();

        cut.WaitForElement(dialog.RowId("role-analyst"));
        Assert.Empty(cut.FindAll($"[data-testid={dialog.Problems}]"));
        cut.Find(dialog.Id("save")).Click();
        cut.WaitForAssertion(() => Assert.Equal(1, dialog.Saves()));
        Assert.StartsWith("role-analyst", Assert.Single(dialog.LastSaved()));
    }

    /// <summary>Without the names every row would be an internal id, and the picker empty.</summary>
    [Theory]
    [MemberData(nameof(Both))]
    public void Names_that_could_not_be_read_keep_the_list_back_too(string which)
    {
        var dialog = Of(which);
        Admin.Unreachable = Lost;

        var cut = dialog.Open();

        Assert.NotEmpty(cut.WaitForElement($"[data-testid={dialog.Problems}]").TextContent.Trim());
        AssertCannotSave(cut, dialog);
    }

    private static void AssertCannotSave(IRenderedComponent<IComponent> cut, Dialog dialog)
    {
        Assert.True(cut.Find(dialog.Id("save")).HasAttribute("disabled"));
        Assert.True(cut.Find($"[data-testid={dialog.Row}-principal]").HasAttribute("disabled"));
        cut.Find(dialog.Id("save")).Click();
        Assert.Equal(0, dialog.Saves());
    }

    // ── AD-7 ─────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(Both))]
    public void Save_takes_along_who_is_chosen_but_not_added_yet_and_says_so(string which)
    {
        var dialog = Of(which);
        var cut = dialog.Open();
        cut.WaitForElement(dialog.RowId("role-analyst"));

        cut.Find($"[data-testid={dialog.Row}-principal]").Change("user:u-ana");
        cut.Find(dialog.Id("save")).Click();

        cut.WaitForAssertion(() => Assert.Equal(1, _saved));
        Assert.Equal(which == "connection" ? new[] { "role-analyst:full", "user-u-ana:read" } : new[] { "role-analyst:edit", "user-u-ana:view" }, dialog.LastSaved());
        Assert.Contains("Ana (ana)", _alsoAdded);
        Assert.Contains(which == "connection" ? "read only" : "view", _alsoAdded);
    }

    [Theory]
    [MemberData(nameof(Both))]
    public void Save_with_nothing_chosen_adds_nobody(string which)
    {
        var dialog = Of(which);
        var cut = dialog.Open();
        cut.WaitForElement(dialog.RowId("role-analyst"));

        cut.Find(dialog.Id("save")).Click();

        cut.WaitForAssertion(() => Assert.Equal(1, _saved));
        Assert.Single(dialog.LastSaved());
        Assert.Null(_alsoAdded);
    }

    /// <summary>Save gives whoever is chosen read only (AD-7), so the warning about it cannot wait for Add.</summary>
    [Fact]
    public void The_warning_about_the_login_shows_as_soon_as_somebody_is_chosen()
    {
        var dialog = Connection();
        var cut = dialog.Open();
        cut.WaitForElement(dialog.RowId("role-analyst"));
        Assert.Empty(cut.FindAll(dialog.Id("canwrite")));   // full access only

        cut.Find($"[data-testid={dialog.Row}-principal]").Change("user:u-ana");
        cut.Find(dialog.Id("canwrite"));

        cut.Find($"[data-testid={dialog.Row}-principal]").Change(string.Empty);
        Assert.Empty(cut.FindAll(dialog.Id("canwrite")));
    }

    // ── AD-8 ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The pressed button is in the part that cannot be used while the list is read, so the focus fell to the page.</summary>
    [Theory]
    [MemberData(nameof(Both))]
    public void Loading_the_current_list_keeps_the_focus_in_the_dialog_also_when_it_fails(string which)
    {
        var dialog = Of(which);
        dialog.StoredNow("v1", new[] { BuiltInRoles.Analyst });
        var cut = dialog.Open();
        cut.WaitForElement(dialog.RowId("role-analyst"));
        dialog.Conflict(true);
        cut.Find(dialog.Id("save")).Click();
        var reload = cut.WaitForElement(dialog.Id("reload")).Id;
        int Focused() => Ctx.JSInterop.Invocations.Count(i => i.Identifier == "Blazor._internal.domWrapper.focus");
        var (focused, refused) = (Focused(), _refused);
        dialog.RefuseReading(Lost);

        cut.Find(dialog.Id("reload")).Click();

        cut.WaitForAssertion(() => Assert.Contains(Lost, cut.Find($"[data-testid={dialog.Problems}]").TextContent));
        Assert.Equal(focused + 1, Focused());                                          // the dialog itself, while it loads
        cut.WaitForAssertion(() => Assert.Contains(_ui.Invocations["focusById"], i => Equals(i.Arguments[0], reload)));
        Assert.Equal(refused + 1, _refused);                                           // the page looks whether it is still there
    }

    [Theory]
    [MemberData(nameof(Both))]
    public void A_change_refused_because_the_list_changed_offers_the_current_list(string which)
    {
        var dialog = Of(which);
        dialog.StoredNow("v1", new[] { BuiltInRoles.Analyst });
        var cut = dialog.Open();
        cut.WaitForElement(dialog.RowId("role-analyst"));
        cut.Find($"[data-testid={dialog.Row}-principal]").Change("user:u-ana");
        cut.Find($"[data-testid={dialog.Row}-add]").Click();

        dialog.StoredNow("v2", new[] { BuiltInRoles.Developer });
        dialog.Conflict(true);
        cut.Find(dialog.Id("save")).Click();

        cut.WaitForAssertion(() => Assert.Contains("Changed meanwhile.", cut.Find($"[data-testid={dialog.Problems}]").TextContent));
        Assert.Equal("v1", dialog.LastVersion());
        Assert.Equal(0, _saved);
        Assert.NotEmpty(cut.FindAll(dialog.RowId("user-u-ana")));        // what was about to be saved can still be read

        cut.Find(dialog.Id("reload")).Click();

        cut.WaitForElement(dialog.RowId("role-developer"));
        Assert.Empty(cut.FindAll(dialog.RowId("role-analyst")));
        Assert.Empty(cut.FindAll(dialog.RowId("user-u-ana")));
        Assert.Empty(cut.FindAll($"[data-testid={dialog.Problems}]"));
        Assert.Empty(cut.FindAll(dialog.Id("reload")));                  // the pressed button is gone: focus goes to the picker
        cut.WaitForAssertion(() => Assert.Contains(_ui.Invocations["focusById"], i => Equals(i.Arguments[0], cut.Find($"[data-testid={dialog.Row}-principal]").Id)));
        Assert.Contains("current list", cut.Find(dialog.Id("reloaded")).TextContent);

        dialog.Conflict(false);
        cut.Find(dialog.Id("save")).Click();
        cut.WaitForAssertion(() => Assert.Equal(1, _saved));
        Assert.Equal("v2", dialog.LastVersion());
    }

    [Theory]
    [MemberData(nameof(Both))]
    public void Any_other_refusal_offers_no_reload(string which)
    {
        var dialog = Of(which);
        var cut = dialog.Open();
        cut.WaitForElement(dialog.RowId("role-analyst"));
        _admin.ConnectionAnswer = _ => new SharedConnectionAdminResponse { Ok = false, Message = Lost, Problems = new[] { Lost } };
        _library.Inner.GrantsAnswer = _ => new FolderGrantsResponse { Message = Lost };

        cut.Find(dialog.Id("save")).Click();

        cut.WaitForAssertion(() => Assert.Contains(Lost, cut.Find($"[data-testid={dialog.Problems}]").TextContent));
        Assert.Empty(cut.FindAll(dialog.Id("reload")));
    }

    // ── CC-2 ─────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The first save was stored and its answer lost; one more change, and the second was refused as "someone else"'s.</summary>
    [Theory]
    [InlineData("connection", false)]
    [InlineData("folder", false)]
    [InlineData("connection", true)]
    [InlineData("folder", true)]
    public void A_list_changed_again_after_a_save_without_an_answer_is_saved_unless_a_colleague_changed_it(string which, bool colleague)
    {
        var dialog = Of(which);
        dialog.StoredNow("v1", new[] { BuiltInRoles.Analyst });
        var cut = dialog.Open();
        cut.WaitForElement(dialog.RowId("role-analyst"));
        void Add(string who)
        {
            cut.Find($"[data-testid={dialog.Row}-principal]").Change(who);
            cut.Find($"[data-testid={dialog.Row}-add]").Click();
        }
        Add("role:" + BuiltInRoles.Developer);
        cut.Find($"{dialog.RowId("role-developer")} select").Change(which == "connection" ? GrantLevels.Full : FolderAccessLevels.Edit);
        dialog.LoseAnswer();
        cut.Find(dialog.Id("save")).Click();
        cut.WaitForAssertion(() => Assert.Contains("The list may have been saved.", cut.Find($"[data-testid={dialog.Problems}]").TextContent));

        dialog.StoredNow("v2", colleague ? new[] { BuiltInRoles.Developer } : new[] { BuiltInRoles.Developer, BuiltInRoles.Analyst });
        Add("user:u-ana");
        cut.Find(dialog.Id("save")).Click();

        if (colleague)
        {
            cut.WaitForAssertion(() => Assert.Contains("Changed meanwhile.", cut.Find($"[data-testid={dialog.Problems}]").TextContent));
            Assert.Equal((0, "v1"), (_saved, dialog.LastVersion()));
            return;
        }
        cut.WaitForAssertion(() => Assert.Equal(1, _saved));
        Assert.Equal("v2", dialog.LastVersion());
        Assert.Equal(3, dialog.LastSaved().Length);
    }

    // ── The page behind ──────────────────────────────────────────────────────────────────────────────────

    /// <summary>Saving takes seconds with many accounts: Cancel meanwhile closes the dialog, and the answer still names the connection.</summary>
    [Fact]
    public void A_save_whose_dialog_was_closed_meanwhile_still_says_what_was_saved()
    {
        Admin.SharedConnections.Add(new SharedConnectionDto { Id = "c1", Name = "Sales", DefaultDatabase = "Sales" });
        var page = Ctx.Render<AdminConnections>();
        page.WaitForElement("[data-testid=admin-connection-access]").Click();
        page.WaitForElement("[data-testid=admin-connection-grant-role-analyst]");
        _admin.Gate = new TaskCompletionSource();
        page.Find("[data-testid=admin-connection-grants-save]").Click();
        page.Find("[data-testid=admin-connection-grants-cancel]").Click();
        Assert.Empty(page.FindAll("[data-testid=admin-connection-grants]"));

        _admin.Gate.SetResult();

        page.WaitForAssertion(() => Assert.StartsWith("Saved who can use Sales.", Assert.Single(Notes.Sent).Text));
    }

    /// <summary>The late answer to the save of the first dialog closed the second one, and what was changed in it was gone.</summary>
    [Theory]
    [MemberData(nameof(Both))]
    public void A_dialog_opened_again_stays_when_the_save_of_the_one_before_is_answered(string which)
    {
        var dialog = Of(which);
        Admin.SharedConnections.Add(new SharedConnectionDto { Id = "c1", Name = "Sales", DefaultDatabase = "Sales" });
        _library.Inner.Folders.Add(new FolderDto { Id = "shared", Name = "Reports", Kind = FolderKinds.Shared, OwnerUserId = "u-ana", Access = FolderAccessLevels.Owner });
        IRenderedComponent<IComponent> page = which == "connection" ? Ctx.Render<AdminConnections>() : Ctx.Render<AdminFolders>();
        var open = which == "connection" ? "[data-testid=admin-connection-access]" : "[data-testid=admin-folder-access]";
        page.WaitForElement(open).Click();
        page.WaitForElement(dialog.RowId("role-analyst"));
        var first = _admin.Gate = _library.Gate = new TaskCompletionSource();
        page.Find(dialog.Id("save")).Click();
        page.Find(dialog.Id("cancel")).Click();
        _admin.Gate = _library.Gate = null;
        page.Find(open).Click();
        page.WaitForElement(dialog.RowId("role-analyst"));
        page.Find($"[data-testid={dialog.Row}-principal]").Change("user:u-ana");
        page.Find($"[data-testid={dialog.Row}-add]").Click();

        first.SetResult();

        page.WaitForAssertion(() => Assert.StartsWith("Saved who", Assert.Single(Notes.Sent).Text));
        page.Find(dialog.RowId("user-u-ana"));
    }

    private IRenderedComponent<AdminFolders> FoldersPage(params string[] ids)
    {
        foreach (var id in ids)
            _library.Inner.Folders.Add(new FolderDto { Id = id, Name = "Folder " + id, Kind = FolderKinds.Shared, OwnerUserId = "u-ana", Access = FolderAccessLevels.Owner });
        var page = Ctx.Render<AdminFolders>();
        page.WaitForElement($"[data-testid=admin-folder-row-{ids[0]}]");
        return page;
    }

    /// <summary>As a connection since AD-10: the dialog said that the folder does not exist, and its row stayed until a reload.</summary>
    [Fact]
    public void A_shared_folder_deleted_elsewhere_leaves_the_list_with_its_dialog()
    {
        var page = FoldersPage("f-a", "f-b");
        _library.Inner.Folders.RemoveAll(f => f.Id == "f-a");
        _library.Inner.GrantsAnswer = r => r.FolderId == "f-a" ? new FolderGrantsResponse { Message = "The saved query or folder does not exist." } : null;

        page.Find("[data-testid=admin-folder-row-f-a] [data-testid=admin-folder-access]").Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=admin-folder-row-f-a]")));
        Assert.Empty(page.FindAll("[data-testid=folder-grants-editor]"));
        var said = Assert.Single(Notes.Staying).Text;
        Assert.Contains("Folder f-a", said);
        Assert.Contains("deleted", said);
        page.WaitForAssertion(() => Assert.Equal("[data-testid='admin-folder-row-f-b'] a", _ui.VerifyInvoke("focusIfLost").Arguments[1]));
    }

    [Fact]
    public void A_refusal_for_another_reason_keeps_the_dialog_and_the_row()
    {
        var page = FoldersPage("f-a");
        _library.Inner.GrantsAnswer = _ => new FolderGrantsResponse { Message = Lost };

        page.Find("[data-testid=admin-folder-access]").Click();

        Assert.Contains(Lost, page.WaitForElement("[data-testid=folder-grants-error]").TextContent);
        page.Find("[data-testid=folder-grants-editor]");
        page.Find("[data-testid=admin-folder-row-f-a]");
        Assert.Empty(Notes.Sent);
    }

    /// <summary>CC-2: a save whose answer was lost: the folders are read again when the connection is back, and the dialog stays.</summary>
    [Fact]
    public async Task After_a_save_without_an_answer_the_folders_are_read_again_when_the_connection_is_back()
    {
        var page = FoldersPage("f-a", "f-b");
        page.Find("[data-testid=admin-folder-row-f-a] [data-testid=admin-folder-access]").Click();
        page.WaitForElement("[data-testid=folder-grants-editor]");
        _library.Inner.GrantsAnswer = _ => new FolderGrantsResponse { Message = Lost };
        _library.Inner.ReadAnswer = _ => new LibraryResponse { Ok = false, Message = Lost };
        page.Find("[data-testid=folder-grants-save]").Click();
        page.WaitForAssertion(() => Assert.Equal(Lost, page.Find("[data-testid=admin-folders-error]").TextContent));

        _library.Inner.GrantsAnswer = null;
        _library.Inner.ReadAnswer = null;
        _library.Inner.Folders.Single(f => f.Id == "f-b").Name = "Renamed meanwhile";
        await page.InvokeAsync(() => Bridge.SetState(BridgeState.Open));

        page.WaitForAssertion(() => Assert.Contains("Renamed meanwhile", page.Find("[data-testid=admin-folder-row-f-b]").TextContent));
        Assert.Empty(page.FindAll("[data-testid=admin-folders-error]"));
        page.Find("[data-testid=folder-grants-editor]");
    }

    [Fact]
    public void The_folder_dialog_goes_with_the_page_when_the_permission_is_taken_away_and_stays_closed()
    {
        var page = FoldersPage("f-a");
        page.Find("[data-testid=admin-folder-access]").Click();
        page.WaitForElement("[data-testid=folder-grants-editor]");

        Team.As("khamis", TeamPermissions.RunRead);
        Team.RaiseChanged();

        page.WaitForElement("[data-testid=admin-not-available]");
        Assert.Empty(page.FindAll("[role=dialog]"));

        Team.As("khamis", TeamPermissions.All.ToArray());
        Team.RaiseChanged();

        page.WaitForElement("[data-testid=admin-folder-row-f-a]");
        Assert.Empty(page.FindAll("[role=dialog]"));
    }
}
