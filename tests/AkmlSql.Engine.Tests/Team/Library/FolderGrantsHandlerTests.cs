using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Sessions;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Library;

[Collection(BridgeConnectionCollection.Name)]
public sealed class FolderGrantsHandlerTests : IDisposable
{
    private readonly TeamEngineHarness _h = new();
    private readonly TeamTestKit.CapturingAuditLog _audit = new();
    public FolderGrantsHandlerTests() => _h.Team.Audit = _audit;
    public void Dispose() => _h.Dispose();
    private LibraryActionResponse Act(TeamPrincipal? me, LibraryActionRequest r) => _h.Send<LibraryActionRequest, LibraryActionResponse>(me, MessageTypes.LibraryActionRequest, r)!;
    private FolderGrantsResponse Grants(TeamPrincipal? me, string id, string action = "get", params FolderGrantDto[] grants) =>
        _h.Send<FolderGrantsRequest, FolderGrantsResponse>(me, MessageTypes.FolderGrantsRequest, new() { Action = action, FolderId = id, Grants = grants })!;

    [Fact]
    public void Owner_and_administrator_get_and_set_grants_and_changes_are_audited_once_with_before_and_after()
    {
        var (_, owner, _) = _h.SignedInUser("creator", BuiltInRoles.Developer);
        var created = Act(owner, new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" });
        Assert.True(created.Ok, created.Message);
        var id = created.Folder!.Id;
        Assert.True(Grants(owner, id).Ok);
        var grant = new FolderGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = BuiltInRoles.Analyst, Access = "view" };
        Assert.True(Grants(owner, id, "set", grant).Ok);
        Assert.Equal("view", Assert.Single(Grants(_h.OwnerSession, id).Grants).Access);
        Assert.True(Grants(_h.OwnerSession, id, "set").Ok);
        Assert.True(Act(owner, new() { Action = LibraryActions.DeleteFolder, FolderId = id }).Ok);
        Assert.Single(_audit.Of(AuditEvents.FolderCreated), e => e.Outcome == AuditOutcomes.Succeeded);
        Assert.Single(_audit.Of(AuditEvents.FolderDeleted), e => e.Outcome == AuditOutcomes.Succeeded);
        var changes = _audit.Of(AuditEvents.FolderGrantsChanged).Where(e => e.Outcome == AuditOutcomes.Succeeded).ToArray();
        Assert.Equal(2, changes.Length);
        Assert.All(changes, e => { Assert.Contains("before", e.Details); Assert.Contains("after", e.Details); });
    }

    [Fact]
    public void Editors_cannot_change_grants_and_invalid_grants_leave_existing_grants_untouched()
    {
        var (_, editor, _) = _h.SignedInUser("editor", BuiltInRoles.Developer);
        var root = Act(_h.OwnerSession, new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" });
        Assert.True(root.Ok, root.Message);
        var id = root.Folder!.Id;
        var grant = new FolderGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = editor.UserId, Access = "edit" };
        Assert.True(Grants(_h.OwnerSession, id, "set", grant).Ok);
        Assert.False(Grants(editor, id).Ok);
        Assert.False(Grants(editor, id, "set").Ok);
        foreach (var invalid in new[] {
                     new FolderGrantDto { PrincipalType = "group", PrincipalId = editor.UserId },
                     new FolderGrantDto { PrincipalType = "user", PrincipalId = "missing" },
                     new FolderGrantDto { PrincipalType = "role", PrincipalId = BuiltInRoles.Analyst, Access = "owner" } })
            Assert.False(Grants(_h.OwnerSession, id, "set", invalid).Ok);
        Assert.Equal(editor.UserId, Assert.Single(Grants(_h.OwnerSession, id).Grants).PrincipalId);
        var child = Act(_h.OwnerSession, new() { Action = LibraryActions.CreateFolder, FolderId = id, Name = "Child" });
        Assert.False(Grants(_h.OwnerSession, child.Folder!.Id).Ok);
    }

    [Fact]
    public void Folder_grants_register_only_on_web_engines_and_team_off_refuses_them()
    {
        Assert.True(_h.Engine.Router.IsRegistered(MessageTypes.FolderGrantsRequest));
        using var desktop = new TeamTestKit(webMode: false);
        Assert.False(EngineComposition.Build(team: desktop.Services).Router.IsRegistered(MessageTypes.FolderGrantsRequest));
        using var off = new TeamEngineHarness(on: false);
        Assert.False(off.Send<FolderGrantsRequest, FolderGrantsResponse>(TeamPrincipal.Owner, MessageTypes.FolderGrantsRequest, new())!.Ok);
    }

    [Fact]
    public void An_owner_keeps_the_directory_for_grants_after_losing_the_permission_to_create_more_folders()
    {
        var (_, creator, _) = _h.SignedInUser("creator", BuiltInRoles.Developer);
        var root = Act(creator, new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" });
        Assert.True(root.Ok, root.Message);
        _h.Kit.Exec("DELETE FROM user_roles WHERE user_id=$u", ("$u", creator.UserId));
        _h.Kit.Exec("INSERT INTO user_roles (user_id,role_id) VALUES ($u,'analyst')", ("$u", creator.UserId));
        _h.Team.Permissions.Invalidate(creator.UserId);
        Assert.False(Act(creator, new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Another" }).Ok);
        var directory = _h.Send<DirectoryRequest, DirectoryResponse>(creator, MessageTypes.DirectoryRequest, new());
        Assert.Contains(directory!.Users, u => u.Id == creator.UserId);
        Assert.True(Grants(creator, root.Folder!.Id, "set", new FolderGrantDto { PrincipalId = BuiltInRoles.Analyst }).Ok);
    }
}
