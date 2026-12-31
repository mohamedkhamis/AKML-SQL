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

    /// <summary>UI test 2026-12-29, LE-1: Administration reads who has access to every folder at once. Those reads took the write lock
    /// in turn, and 31 folders took up to two seconds.</summary>
    [Fact]
    public async Task Who_has_access_is_read_without_waiting_for_a_writer()
    {
        var id = Act(_h.OwnerSession, new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" }).Folder!.Id;
        using var writer = _h.Team.Store.Open();
        using var writing = writer.BeginTransaction();   // immediate: it has the write lock

        var read = Task.Run(() => Grants(_h.OwnerSession, id));

        Assert.Same(read, await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(4))));   // a writer in its way is waited for 5 seconds and longer
        Assert.True((await read).Ok);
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

    private long StoredGrants(string folderId)
    {
        using var conn = _h.Kit.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM folder_grants WHERE folder_id = $f";
        cmd.Parameters.AddWithValue("$f", folderId);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    /// <summary>
    /// Review R34: a deleted account's and a deleted role's folder grants go with them (as their shared-connection grants
    /// do), so the dialog's next save, which sends back every row it read, is not refused for a principal that is gone.
    /// </summary>
    [Fact]
    public void Deleting_a_user_or_a_role_removes_its_folder_grants_and_the_next_save_works()
    {
        var (bob, _, _) = _h.SignedInUser("bob", BuiltInRoles.Developer);
        var (alice, _, _) = _h.SignedInUser("alice", BuiltInRoles.Developer);
        var auditors = _h.Kit.AddRole("Auditors");
        var root = Act(_h.OwnerSession, new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" });
        Assert.True(root.Ok, root.Message);
        var id = root.Folder!.Id;
        Assert.True(Grants(_h.OwnerSession, id, "set",
            new FolderGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = bob, Access = "edit" },
            new FolderGrantDto { PrincipalType = PrincipalTypes.Role, PrincipalId = auditors, Access = "view" }).Ok);

        Assert.True(_h.Send<UserAdminRequest, UserAdminResponse>(_h.OwnerSession, MessageTypes.UserAdminRequest,
            new() { Action = UserAdminActions.Delete, UserId = bob, DeletePrivateQueries = true })!.Ok);
        Assert.True(_h.Send<RoleAdminRequest, RoleAdminResponse>(_h.OwnerSession, MessageTypes.RoleAdminRequest,
            new() { Action = RoleAdminActions.Delete, RoleId = auditors })!.Ok);
        Assert.Equal(0, StoredGrants(id));   // the rows went with the account and the role

        // What "Who has access" does: read the rows, add one, send them all back.
        var read = Grants(_h.OwnerSession, id).Grants;
        var saved = Grants(_h.OwnerSession, id, "set",
            read.Append(new FolderGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = alice, Access = "view" }).ToArray());

        Assert.True(saved.Ok, saved.Message);
        Assert.Empty(read);
        Assert.Equal(alice, Assert.Single(Grants(_h.OwnerSession, id).Grants).PrincipalId);
        Assert.Equal(1, StoredGrants(id));
    }

    /// <summary>
    /// Review R34: a store that already holds grants of a deleted account or a removed role (deleted before the rows went
    /// with their principal) does not list them, and the next save removes them. The audit record still shows them.
    /// </summary>
    [Fact]
    public void Grants_left_by_an_earlier_deletion_are_not_listed_and_go_with_the_next_save()
    {
        var (alice, _, _) = _h.SignedInUser("alice", BuiltInRoles.Developer);
        var gone = _h.Kit.AddUser("gone", BuiltInRoles.Developer);
        _h.Kit.Exec("UPDATE users SET status = 'deleted' WHERE id = $u", ("$u", gone));
        var root = Act(_h.OwnerSession, new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" });
        Assert.True(root.Ok, root.Message);
        var id = root.Folder!.Id;
        _h.Kit.Exec("INSERT INTO folder_grants (folder_id,principal_type,principal_id,access) VALUES ($f,'user',$u,'edit')", ("$f", id), ("$u", gone));
        _h.Kit.Exec("INSERT INTO folder_grants (folder_id,principal_type,principal_id,access) VALUES ($f,'role','removed-role','view')", ("$f", id));

        Assert.Empty(Grants(_h.OwnerSession, id).Grants);
        var saved = Grants(_h.OwnerSession, id, "set", new FolderGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = alice, Access = "view" });

        Assert.True(saved.Ok, saved.Message);
        Assert.Equal(1, StoredGrants(id));
        var change = Assert.Single(_audit.Of(AuditEvents.FolderGrantsChanged));
        Assert.Contains(gone, change.Details);
        Assert.Contains("removed-role", change.Details);
        // A principal that is not there is still refused when it is sent (ipc-team.md: `set` validates the whole replacement).
        Assert.False(Grants(_h.OwnerSession, id, "set", new FolderGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = gone, Access = "view" }).Ok);
        Assert.Equal(1, StoredGrants(id));
    }

    [Fact]
    public void Folder_grants_register_only_on_web_engines_and_team_off_refuses_them()
    {
        Assert.True(_h.Engine.Router.IsRegistered(MessageTypes.FolderGrantsRequest));
        using var desktop = new TeamTestKit(webMode: false);
        Assert.False(EngineComposition.Build(team: desktop.Services).Router.IsRegistered(MessageTypes.FolderGrantsRequest));
        using var off = new TeamEngineHarness(on: false);
        // Review R01: a Team-only request is refused by the access guard before its handler ("Team mode is off.").
        var refused = Assert.Throws<TeamEngineHarness.RefusedException>(() =>
            off.Send<FolderGrantsRequest, FolderGrantsResponse>(TeamPrincipal.Owner, MessageTypes.FolderGrantsRequest, new()));
        Assert.Equal(AkmlSql.Engine.Team.Access.AccessGuard.TeamModeOffText, refused.Message);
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
