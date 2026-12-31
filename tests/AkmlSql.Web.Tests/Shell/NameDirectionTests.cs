using System.Text.RegularExpressions;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Shared;
using AkmlSql.Web.Shared.Admin;
using AkmlSql.Web.Shared.Library;
using AkmlSql.Web.Tests.Bridge;
using AkmlSql.Web.Tests.Library;
using AkmlSql.Web.Tests.Team;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Shell;

/// <summary>UI test 2026-12-29 (VA-2): names of people, folders, queries, roles and connections have dir="auto" wherever they are shown.</summary>
public sealed class NameDirectionTests : AdminPageTestBase
{
    private const string Name = NameText.Arabic;
    private readonly FakeLibrary _library = new();

    public NameDirectionTests()
    {
        var tabs = new QueryTabs(new EditorSessionStore(new InMemoryIndexedDbAdapter()),
            new SqlConnectionService(Bridge, new FakeDiagnosticsRingBuffer()), Dialogs, Notes, new Downloader());
        Ctx.Services.AddSingleton<ILibraryService>(_library);
        Ctx.Services.AddSingleton<IQueryTabs>(tabs);
        Ctx.Services.AddSingleton(new LibraryEditorFlow(_library, new LibraryDialogs(), Dialogs, Notes));
        Team.As("owner", TeamPermissions.UsersManage, TeamPermissions.RolesManage, TeamPermissions.ActivityReview);
    }

    private sealed class Downloader : IFileDownloader
    {
        public Task DownloadTextAsync(string fileName, string mimeType, string text, bool withBom) => Task.CompletedTask;
    }

    private IRenderedComponent<SavedQueries> Page()
    {
        var page = Ctx.Render<SavedQueries>();
        page.WaitForElement("[data-testid=library-tree]");
        return page;
    }

    [Fact]
    public void A_saved_query_in_the_list_and_the_preview()
    {
        var q = _library.Add(Name, "SELECT 1;");
        q.Description = Name;
        q.ModifiedBy = Name;
        var page = Page();
        page.Find($"[data-testid=library-query-{q.Id}] [data-testid=library-select]").Click();
        page.WaitForElement("[data-testid=library-preview-description]");

        NameText.AssertFollowsItsOwnDirection(page);
        Assert.Equal("auto", page.Find("[data-testid=library-preview-name]").GetAttribute("dir"));
    }

    [Fact]
    public void A_folder_in_the_tree_and_in_the_title_of_the_list()
    {
        var folder = _library.AddFolder(Name);
        var page = Page();
        page.Find($"[data-testid=library-folder-{folder.Id}]").Click();
        page.WaitForAssertion(() => Assert.Equal(Name, page.Find("[data-testid=library-list-title]").TextContent));

        NameText.AssertFollowsItsOwnDirection(page);
    }

    [Fact]
    public void A_shared_folder_and_the_person_whose_queries_are_reviewed()
    {
        _library.Folders.Add(new FolderDto { Id = "shared", Name = Name, Kind = FolderKinds.Shared, OwnerUserId = "ana", Access = "view" });
        Admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "ana", Username = "ana", DisplayName = Name } };
        _library.Reviewed["ana"] = new List<QueryDto>();
        var page = Page();
        page.Find("[data-testid=library-node-shared]").Click();
        NameText.AssertFollowsItsOwnDirection(page);

        page.WaitForElement("[data-testid=library-review-user]").Change("ana");
        page.WaitForElement("[data-testid=library-review-banner]");
        NameText.AssertFollowsItsOwnDirection(page);
    }

    [Fact]
    public void The_open_picker_the_save_dialog_and_the_versions()
    {
        var q = _library.Add(Name, "SELECT 1;");
        var picker = Ctx.Render<LibraryOpenPicker>();
        picker.WaitForElement($"[data-testid=library-open-item-{q.Id}]");
        NameText.AssertFollowsItsOwnDirection(picker);

        var save = Ctx.Render<LibrarySaveDialog>(p => p.Add(d => d.Question, new LibrarySaveQuestion(
            "Save", "x", new[] { new LibraryFolderChoice("f1", Name) }, "f1", null, CanLink: false, Link: false, null, "Not connected")));
        NameText.AssertFollowsItsOwnDirection(save);
        Assert.Equal("auto", save.Find("[data-testid=library-save-name]").GetAttribute("dir"));

        var versions = Ctx.Render<LibraryVersionsDialog>(p => p.Add(d => d.Query, new QueryHeaderDto { Id = q.Id, Name = Name, Version = 1 }));
        versions.WaitForElement("[data-testid=library-version-1]");
        NameText.AssertFollowsItsOwnDirection(versions);
    }

    [Fact]
    public void The_account_menu_and_a_query_tab()
    {
        Team.Account!.DisplayName = Name;
        NameText.AssertFollowsItsOwnDirection(Ctx.Render<AccountMenu>());

        foreach (var closable in new[] { true, false })
            NameText.AssertFollowsItsOwnDirection(Ctx.Render<TabStrip>(p => p
                .Add(t => t.Tabs, new[] { new TabItem("a", Name) }).Add(t => t.ActiveId, "a").Add(t => t.AriaLabel, "Tabs").Add(t => t.Closable, closable)));
    }

    [Fact]
    public void Users_and_their_roles()
    {
        Admin.Users.Add(new UserDto { Id = "u1", Username = "u1", DisplayName = Name, RoleIds = new[] { "r1", "r2" }, Status = UserStatuses.Active });
        Admin.Roles = new[] { new RoleDto { Id = "r1", Name = Name }, new RoleDto { Id = "r2", Name = "Second" } };
        var users = Ctx.Render<AdminUsers>();
        users.WaitForElement("[data-testid=admin-user-u1]");
        NameText.AssertFollowsItsOwnDirection(users);
        Assert.Contains(Name + ", Second", users.Find("[data-testid=admin-user-u1]").TextContent);

        var roles = Ctx.Render<AdminRoles>();
        roles.WaitForElement("[data-testid=admin-role-r1]");
        NameText.AssertFollowsItsOwnDirection(roles);

        var editor = Ctx.Render<UserEditorDialog>(p => p.Add(d => d.Roles, Admin.Roles));
        NameText.AssertFollowsItsOwnDirection(editor);
    }

    /// <summary>
    /// A name written into the markup, as <c>@folder.Name</c>, without dir="auto" on its line. Names that no person types are
    /// left out, and so is AI assistance, whose providers and templates have names of our own.
    /// </summary>
    [Fact]
    public void No_markup_shows_a_name_without_a_direction_of_its_own()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !Directory.Exists(Path.Combine(root.FullName, "src", "AkmlSql.Web"))) root = root.Parent;
        Assert.NotNull(root);
        var web = Path.Combine(root!.FullName, "src", "AkmlSql.Web");
        var others = new[]
        {
            "SchemaTreeComponent.razor", "CodeAnalysisSection.razor", "AdminBackups.razor", "Spike.razor",
            "AiAssistanceSection.razor",
        };
        var name = new Regex(@">[^<@""]*@(?!nameof)[A-Za-z_]+\??\.(Name|DisplayName)\b(?!\()", RegexOptions.CultureInvariant);

        var found = new List<string>();
        foreach (var file in Directory.EnumerateFiles(web, "*.razor", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(web, file);
            if (relative.StartsWith("obj", StringComparison.Ordinal) || others.Contains(Path.GetFileName(file))) continue;
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
                if (name.IsMatch(lines[i]) && !lines[i].Contains("dir=\"auto\"", StringComparison.Ordinal)) found.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
        }
        Assert.True(found.Count == 0, "Put dir=\"auto\" on the element that shows the name:\n" + string.Join("\n", found));
    }
}
