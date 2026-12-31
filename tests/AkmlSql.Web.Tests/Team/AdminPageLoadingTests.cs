using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Web.Pages.Admin;
using AkmlSql.Web.Services;
using AkmlSql.Web.Tests.Library;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AkmlSql.Web.Tests.Team;

/// <summary>
/// UI test 2026-12-29. AD-50: an Administration page says "Loading…" until the answer is there, never that there is nothing;
/// when the list cannot be read it says so and offers Try again. AD-51: a page whose permission is granted while its refusal
/// is on screen loads its content by itself.
/// </summary>
public sealed class AdminPageLoadingTests : AdminPageTestBase
{
    private readonly FakeLibrary _library = new();

    public AdminPageLoadingTests()
    {
        Ctx.Services.AddSingleton<ILibraryService>(_library);
        _library.Folders.Add(new FolderDto { Id = "s1", Name = "Team reports", Kind = FolderKinds.Shared, OwnerUserId = "u1", Access = FolderAccessLevels.Owner });
        Admin.SharedConnections.Add(new SharedConnectionDto { Id = "c1", Name = "Reports", Server = "sql1", DefaultDatabase = "Sales" });
        Admin.Users.Add(new UserDto { Id = "u1", Username = "sara", DisplayName = "Sara", RoleIds = new[] { BuiltInRoles.Analyst }, Status = UserStatuses.Active });
        Admin.DirectoryUsers = new[] { new DirectoryUserDto { Id = "u1", Username = "sara", DisplayName = "Sara" } };
        Admin.AuditAnswer = _ => new AuditSearchResponse { Total = 1, Entries = new[] { new AuditEntryDto { Id = 7, Event = "signin.ok", Username = "sara", Outcome = "ok" } } };
        Admin.Status = new TeamStatusResponse { Ok = true, State = TeamStates.On, OwnerUsername = "sara" };
    }

    /// <summary>Each page, the element that shows its content, and what it must not say before the answer is there.</summary>
    public static TheoryData<Type, string, string> Pages => new()
    {
        { typeof(AdminUsers), "[data-testid=admin-user-u1]", "[data-testid=admin-users]" },
        { typeof(AdminRoles), "[data-testid=admin-role-" + BuiltInRoles.Analyst + "]", "[data-testid=admin-roles]" },
        { typeof(AdminConnections), "[data-testid=admin-connection-c1]", "[data-testid=admin-connections-empty]" },
        { typeof(AdminFolders), "[data-testid=admin-folder-row-s1]", "[data-testid=admin-folders-empty]" },
        { typeof(AdminActivity), "[data-testid=audit-row-7]", "[data-testid=admin-audit]" },
        { typeof(AdminBackups), "[data-testid=admin-backup-status]", "[data-testid=admin-backup-list]" },
        { typeof(AdminSecurity), "[data-testid=admin-policy]", "[data-testid=admin-policy-problems]" },
        { typeof(AdminTeamMode), "[data-testid=admin-team-state]", "[data-testid=admin-team-owner]" },
    };

    private IRenderedComponent<IComponent> Open(Type page) => Ctx.Render(builder => { builder.OpenComponent(0, page); builder.CloseComponent(); });

    [Theory]
    [MemberData(nameof(Pages))]
    public void A_page_says_loading_until_the_answer_is_there(Type page, string content, string notYet)
    {
        Team.As("owner", TeamPermissions.All.ToArray());
        Admin.Gate = _library.Gate = new TaskCompletionSource();

        var cut = Open(page);

        Assert.Contains("Loading…", cut.Find("[data-testid$=-loading][role=status]").TextContent);
        Assert.Empty(cut.FindAll(content));
        Assert.Empty(cut.FindAll(notYet));

        Admin.Gate.SetResult();
        cut.WaitForElement(content);
        Assert.Empty(cut.FindAll("[data-testid$=-loading]"));
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void A_list_that_could_not_be_read_says_so_and_can_be_tried_again(Type page, string content, string notYet)
    {
        Team.As("owner", TeamPermissions.All.ToArray());
        Admin.Unreachable = "Can't reach the AKML server.";

        var cut = Open(page);

        Assert.NotEmpty(cut.WaitForElement("[role=alert].akml-field-error").TextContent.Trim());
        Assert.Empty(cut.FindAll("[data-testid$=-loading]"));
        Assert.Empty(cut.FindAll("[data-testid$=-empty]"));
        if (page != typeof(AdminFolders) && page != typeof(AdminSecurity)) Assert.Empty(cut.FindAll(notYet));   // the folders are there, without their people's names

        Admin.Unreachable = null;
        cut.Find("[data-testid$=-retry]").Click();

        cut.WaitForElement(content);
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll("[role=alert].akml-field-error")));
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void A_page_that_becomes_available_loads_its_content(Type page, string content, string notYet)
    {
        _ = notYet;
        Team.As("ana", TeamPermissions.RunRead);
        var cut = Open(page);
        Assert.NotNull(cut.Find("[data-testid=admin-not-available]"));
        Assert.Empty(Admin.Calls);

        Team.As("ana", TeamPermissions.All.ToArray());
        Team.RaiseChanged();

        cut.WaitForElement(content);
    }

    [Fact]
    public void The_focus_that_went_with_the_refusal_goes_to_the_page_title()
    {
        Team.As("ana", TeamPermissions.RunRead);
        var ui = Ctx.JSInterop.SetupModule("./js/akml-ui.js");
        ui.Mode = JSRuntimeMode.Loose;
        var cut = Open(typeof(AdminConnections));
        Assert.Empty(ui.Invocations["focusIfLost"]);

        Team.As("ana", TeamPermissions.ConnectionsManage);
        Team.RaiseChanged();

        cut.WaitForElement("[data-testid=admin-connection-c1]");
        Assert.Equal("#admin-title", Assert.Single(ui.Invocations["focusIfLost"]).Arguments[1]);
        Assert.Equal("-1", cut.Find("#admin-title").GetAttribute("tabindex"));
    }

    [Fact]
    public void A_page_that_stays_available_is_not_loaded_again_when_the_account_changes()
    {
        Team.As("ana", TeamPermissions.ConnectionsManage);
        var cut = Open(typeof(AdminConnections));
        cut.WaitForElement("[data-testid=admin-connection-c1]");

        Team.RaiseChanged();
        Team.RaiseChanged();

        cut.WaitForAssertion(() => Assert.Single(Admin.Calls, "SharedConnectionAdmin:list"));
    }

    [Fact]
    public void A_permission_taken_and_granted_again_reads_the_list_again()
    {
        Team.As("ana", TeamPermissions.ConnectionsManage);
        var cut = Open(typeof(AdminConnections));
        cut.WaitForElement("[data-testid=admin-connection-c1]");

        Team.As("ana", TeamPermissions.RunRead);
        Team.RaiseChanged();
        cut.WaitForElement("[data-testid=admin-not-available]");
        Admin.SharedConnections.Add(new SharedConnectionDto { Id = "c2", Name = "Archive", Server = "sql2" });
        Team.As("ana", TeamPermissions.ConnectionsManage);
        Team.RaiseChanged();

        cut.WaitForElement("[data-testid=admin-connection-c2]");
    }

    [Fact]
    public void A_page_opened_before_the_account_is_known_loads_when_it_is()
    {
        var cut = Open(typeof(AdminUsers));   // a reload at /admin/users: the handshake has not answered yet
        Assert.Empty(Admin.Calls);

        Team.As("owner", TeamPermissions.All.ToArray());
        Team.RaiseChanged();

        cut.WaitForElement("[data-testid=admin-user-u1]");
    }
}
