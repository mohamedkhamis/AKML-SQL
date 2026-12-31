using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared.Library;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Library;

/// <summary>Spec 048 (T135): shared tree, permission-gated creation, Directory grants and administration.</summary>
public sealed class SharedFoldersTests : AdminPageTestBase
{
    private readonly FakeLibrary _library = new();
    private readonly FakeNotificationService _notifications = new();

    public SharedFoldersTests()
    {
        var tabs = new QueryTabs(new EditorSessionStore(new InMemoryIndexedDbAdapter()),
            new SqlConnectionService(Bridge, new FakeDiagnosticsRingBuffer()), Dialogs, _notifications, new Downloader());
        Ctx.Services.AddSingleton<ILibraryService>(_library);
        Ctx.Services.AddSingleton<INotificationService>(_notifications);
        Ctx.Services.AddSingleton<IQueryTabs>(tabs);
        Ctx.Services.AddSingleton<IFileDownloader>(new Downloader());
        Ctx.Services.AddSingleton(new LibraryEditorFlow(_library, new LibraryDialogs(), Dialogs, _notifications));
    }

    private sealed class Downloader : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    private FolderDto Shared(string access = "owner")
    {
        var root = new FolderDto { Id = "shared", Name = "Reports", Kind = FolderKinds.Shared, OwnerUserId = "id-creator", Access = access };
        _library.Folders.Add(root);
        _library.Folders.Add(new FolderDto { Id = "child", ParentId = root.Id, Name = "Monthly", Kind = FolderKinds.Shared, OwnerUserId = root.OwnerUserId, Access = access });
        return root;
    }

    [Fact]
    public void Shared_roots_and_children_appear_under_the_shared_node()
    {
        Shared();
        var tree = Ctx.Render<LibraryTree>(p => p.Add(x => x.Folders, _library.Folders));
        var shared = tree.Find("[data-testid=library-node-shared]").ParentElement!;
        Assert.NotNull(shared.QuerySelector("[data-testid=library-folder-shared]"));
        Assert.NotNull(shared.QuerySelector("[data-testid=library-folder-child]"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void New_shared_folder_is_shown_only_with_folders_share(bool allowed)
    {
        Team.As("creator", allowed ? new[] { TeamPermissions.FoldersShare } : Array.Empty<string>());
        var page = Ctx.Render<SavedQueries>();
        Assert.Equal(allowed ? 1 : 0, page.FindAll("[data-testid=library-new-shared]").Count);
    }

    [Fact]
    public void A_viewer_has_a_reason_no_write_actions_and_can_copy_into_my_queries()
    {
        Team.As("viewer", TeamPermissions.RunRead);
        Shared("view");
        var query = _library.Add("Revenue", "SELECT 1;", "child");
        var page = Ctx.Render<SavedQueries>();
        page.Find("[data-testid=library-folder-child]").Click();
        Assert.Contains("view", page.Find("[data-testid=library-readonly-reason]").TextContent, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(page.FindAll("[data-testid=library-delete]"));
        Assert.Empty(page.FindAll("[data-testid=library-new-folder]"));
        Assert.Empty(page.FindAll("[data-testid=library-import]"));
        page.Find($"[data-testid=library-query-{query.Id}] [data-testid=library-copy]").Click();
        Assert.Contains(_library.Sent<LibraryActionRequest>(), r => r.Action == LibraryActions.Duplicate && r.QueryId == query.Id && r.TargetFolderId == FakeLibrary.RootId);
    }

    [Fact]
    public void Creating_a_shared_folder_starts_at_the_root_and_immediately_offers_grants()
    {
        Team.As("creator", TeamPermissions.FoldersShare);
        Dialogs.PromptAnswer = _ => "Reports";
        var page = Ctx.Render<SavedQueries>();
        page.Find("[data-testid=library-new-shared]").Click();
        var create = Assert.Single(_library.Sent<LibraryActionRequest>());
        Assert.True(create.Shared);
        Assert.Null(create.FolderId);
        Assert.Equal("Reports", create.Name);
        page.WaitForElement("[data-testid=folder-grants-editor]");
    }

    [Fact]
    public void A_refused_copy_keeps_the_engines_reason_visible()
    {
        Team.As("viewer", TeamPermissions.RunRead);
        Shared("view");
        _library.Add("Revenue", "SELECT 1;", "child");
        _library.ActAnswer = _ => new() { Status = LibraryStatuses.NotFound, Message = "Your access was removed." };
        var page = Ctx.Render<SavedQueries>();
        page.Find("[data-testid=library-folder-child]").Click();
        page.Find("[data-testid=library-copy]").Click();
        Assert.Contains("Your access was removed.", page.Find("[data-testid=library-error]").TextContent);
    }

    [Fact]
    public void Who_has_access_opens_a_directory_picker_and_saves_the_grants()
    {
        Team.As("creator", TeamPermissions.FoldersShare);
        var shared = Shared();
        Admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "ana", Username = "ana", DisplayName = "Ana" } };
        var page = Ctx.Render<SavedQueries>();
        page.Find($"[data-testid=library-folder-{shared.Id}]").Click();
        page.Find("[data-testid=folder-grants]").Click();
        var picker = page.Find("[data-testid=folder-grant-principal]");
        Assert.Contains("Analyst", picker.TextContent);
        Assert.Contains("Ana", picker.TextContent);
        picker.Change("role:analyst");
        page.Find("[data-testid=folder-grant-add]").Click();
        page.Find("[data-testid=folder-grant-access]").Change("edit");
        page.Find("[data-testid=folder-grants-save]").Click();
        var set = Assert.Single(_library.Sent<FolderGrantsRequest>().Where(r => r.Action == "set"));
        Assert.Equal("edit", Assert.Single(set.Grants).Access);
        Assert.Contains("Directory", Admin.Calls);
    }

    [Theory]
    [InlineData(TeamPermissions.UsersManage, true)]
    [InlineData(TeamPermissions.TeamManage, true)]
    [InlineData(TeamPermissions.RolesManage, true)]
    [InlineData(TeamPermissions.ActivityReview, true)]
    [InlineData(TeamPermissions.RunRead, false)]
    public void Administration_lists_all_shared_roots_and_owners_only_for_shared_folder_administrators(string permission, bool allowed)
    {
        Team.As("admin", permission);
        Shared();
        _library.Folders.Add(new FolderDto { Id = "ungranted", Name = "Other reports", Kind = FolderKinds.Shared, OwnerUserId = "another", Access = "owner" });
        Admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "id-creator", DisplayName = "Creator", Username = "creator" } };
        var page = Ctx.Render<AdminFolders>();
        if (allowed)
        {
            page.WaitForElement("[data-testid=admin-folders]");
            Assert.Equal(2, page.FindAll("[data-testid^=admin-folder-row-]").Count);
            Assert.Contains("Creator", page.Markup);
        }
        else
        {
            Assert.NotNull(page.Find("[data-testid=admin-not-available]"));
            Assert.Empty(_library.Requests);
            Assert.Empty(Admin.Calls);
        }
    }

    // UI review 2026-12-03, TA15: "No shared folders." gave no hint where shared folders are made.
    [Fact]
    public void Administration_without_shared_folders_says_where_they_are_made()
    {
        Team.As("admin", TeamPermissions.UsersManage);
        var page = Ctx.Render<AdminFolders>();

        var empty = page.WaitForElement("[data-testid=admin-folders-empty]");
        Assert.Contains("New shared folder", empty.TextContent);
        Assert.Equal("saved-queries", page.Find("[data-testid=admin-folders-open-library]").GetAttribute("href"));
    }

    // ── UI test 2026-12-29, LQ-29: Administration › Shared folders leads to the folder and says that access was saved. ──

    private IRenderedComponent<AdminFolders> AdminPage()
    {
        Team.As("admin", TeamPermissions.UsersManage);
        Admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "id-creator", DisplayName = "Creator", Username = "creator" } };
        var page = Ctx.Render<AdminFolders>();
        page.WaitForElement("[data-testid=admin-folders]");
        return page;
    }

    [Fact]
    public void A_row_links_to_its_own_folder_and_names_what_it_shows()
    {
        Shared();
        var page = AdminPage();

        var link = page.Find("[data-testid=admin-folder-row-shared] [data-testid=admin-folder-open]");
        Assert.Equal("saved-queries?folder=shared", link.GetAttribute("href"));
        Assert.Contains("Reports", link.GetAttribute("aria-label"));
        Assert.StartsWith(link.TextContent.Trim(), link.GetAttribute("aria-label"));
        Assert.Equal("Who has access", page.FindAll("[data-testid=admin-folders] th")[2].TextContent);
        Assert.Equal("Who has access", page.FindAll("[data-testid=admin-folder-row-shared] td")[2].GetAttribute("data-label"));
        Assert.Contains("Reports", page.Find("[data-testid=admin-folder-access]").GetAttribute("aria-label"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Saving_who_has_access_is_confirmed_with_the_folders_name(bool fromAdministration)
    {
        Shared();
        IRenderedComponent<IComponent> page = fromAdministration ? AdminPage() : Ctx.Render<SavedQueries>();
        if (!fromAdministration) page.Find("[data-testid=library-folder-shared]").Click();
        page.Find(fromAdministration ? "[data-testid=admin-folder-access]" : "[data-testid=folder-grants]").Click();
        page.WaitForElement("[data-testid=folder-grants-empty]");

        page.Find("[data-testid=folder-grant-principal]").Change("role:" + BuiltInRoles.Analyst);
        page.Find("[data-testid=folder-grants-save]").Click();

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=folder-grants-editor]")));
        Assert.Equal(("Saved who has access to Reports. Added Analyst: view.", NotificationKind.Success), Assert.Single(_notifications.Sent));
    }

    /// <summary>UI test 2026-12-29, LE-3: the folder was deleted meanwhile. The page reads the library again, says so once, and the
    /// focus stays in the page.</summary>
    [Theory]
    [InlineData(true)]    // refused when the list is read
    [InlineData(false)]   // refused when it is saved
    public void Who_has_access_of_a_folder_that_is_gone_closes_and_the_tree_loses_it(bool whenOpened)
    {
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        Shared();
        var page = Ctx.Render<SavedQueries>();
        page.Find("[data-testid=library-folder-shared]").Click();
        void Delete()
        {
            _library.Folders.RemoveAll(f => f.Kind == FolderKinds.Shared);
            _library.GrantsAnswer = _ => new FolderGrantsResponse { Message = "You do not have access to this folder." };
        }

        if (whenOpened) Delete();
        page.Find("[data-testid=folder-grants]").Click();
        if (!whenOpened)
        {
            page.WaitForElement("[data-testid=folder-grants-empty]");
            Delete();
            page.Find("[data-testid=folder-grants-save]").Click();
        }

        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=folder-grants-editor]")));
        Assert.Empty(page.FindAll("[data-testid=library-folder-shared]"));
        Assert.Equal("Reports was deleted meanwhile, or you no longer have access to it.", page.Find("[data-testid=library-error]").TextContent);
        Assert.Empty(_notifications.Sent);
        page.WaitForAssertion(() => Assert.Equal(".akml-library-node[aria-current]", ui.Invocations["focusIfLost"].Last().Arguments[1]));
    }

    /// <summary>LE-3: the person still sees the folder and may no longer say who has access. The button that opened the dialog went when
    /// the library was read again, and with it the place the focus goes back to.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Who_has_access_closes_into_the_tree_when_its_button_is_gone(bool byKey)
    {
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var folder = Shared();
        var page = Ctx.Render<SavedQueries>();
        page.Find("[data-testid=library-folder-shared]").Click();
        page.Find("[data-testid=folder-grants]").Click();
        page.WaitForElement("[data-testid=folder-grants-empty]");
        folder.Access = FolderAccessLevels.View;
        _library.GrantsAnswer = _ => new FolderGrantsResponse { Message = "Only the folder's owner or an administrator can change who has access." };
        page.Find("[data-testid=folder-grants-save]").Click();
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=folder-grants]")));
        Assert.NotNull(page.Find("[data-testid=folder-grants-editor]"));

        if (byKey) page.Find("[data-testid=folder-grants-editor]").KeyDown("Escape");
        else page.Find("[data-testid=folder-grants-cancel]").Click();

        Assert.Empty(page.FindAll("[data-testid=folder-grants-editor]"));
        page.WaitForAssertion(() => Assert.Equal(".akml-library-node[aria-current]", ui.Invocations["focusIfLost"].Last().Arguments[1]));
    }

    [Fact]
    public void Who_has_access_stays_open_when_its_folder_is_still_there()
    {
        Shared();
        var page = Ctx.Render<SavedQueries>();
        page.Find("[data-testid=library-folder-shared]").Click();
        page.Find("[data-testid=folder-grants]").Click();
        page.WaitForElement("[data-testid=folder-grants-empty]");
        _library.GrantsAnswer = _ => new FolderGrantsResponse { Conflict = true, Message = "Changed meanwhile." };

        page.Find("[data-testid=folder-grants-save]").Click();

        page.WaitForAssertion(() => Assert.Contains("Changed meanwhile.", page.Find("[data-testid=folder-grants-error]").TextContent));
        Assert.NotNull(page.Find("[data-testid=folder-grants-editor]"));
        Assert.NotNull(page.Find("[data-testid=library-folder-shared]"));
    }
}
