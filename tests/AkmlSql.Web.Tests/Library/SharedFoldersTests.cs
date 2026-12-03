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
}
