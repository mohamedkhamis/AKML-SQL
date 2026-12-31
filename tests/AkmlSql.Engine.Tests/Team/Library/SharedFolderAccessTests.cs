using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Accounts;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Library;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Library;

/// <summary>Spec 048 (T133): grants, inheritance, shared writes, conflicts, recycle and ownership on account deletion.</summary>
public sealed class SharedFolderAccessTests : IDisposable
{
    private readonly TeamTestKit _kit = new();
    private readonly Dictionary<string, LibraryCaller> _people = new();
    private readonly LibraryStore _library;
    private const string Shared = "reports";
    private const string Child = "monthly";
    private const string Query = "report-query";

    public SharedFolderAccessTests()
    {
        _kit.SetState(TeamStates.On);
        _library = _kit.Services.Library;
        var reviewRole = _kit.AddRole("Review", TeamPermissions.ActivityReview);
        foreach (var (name, role) in new[] { ("owner", BuiltInRoles.Developer), ("editor", BuiltInRoles.Developer),
                     ("viewer", BuiltInRoles.Analyst), ("admin", BuiltInRoles.Administrator), ("reviewer", reviewRole), ("none", BuiltInRoles.Developer) })
            _people[name] = new LibraryCaller(_kit.AddUser("test-" + name, role), name is "reviewer" or "admin");
        _kit.Exec("INSERT INTO folders (id,parent_id,kind,owner_user_id,name,created_utc) VALUES ($id,NULL,'shared',$u,'Reports',$t)",
            ("$id", Shared), ("$u", Who("owner").UserId), ("$t", TeamStore.Iso(_kit.Now)));
        _kit.Exec("INSERT INTO folders (id,parent_id,kind,owner_user_id,name,created_utc) VALUES ($id,$p,'shared',$u,'Monthly',$t)",
            ("$id", Child), ("$p", Shared), ("$u", Who("owner").UserId), ("$t", TeamStore.Iso(_kit.Now)));
        _kit.Exec("INSERT INTO folder_grants (folder_id,principal_type,principal_id,access) VALUES ($f,'role',$r,'view')", ("$f", Shared), ("$r", BuiltInRoles.Analyst));
        _kit.Exec("INSERT INTO folder_grants (folder_id,principal_type,principal_id,access) VALUES ($f,'user',$u,'edit')", ("$f", Shared), ("$u", Who("editor").UserId));
        _kit.Exec("INSERT INTO queries (id,folder_id,name,description,sql_text,kind,created_utc,created_by,modified_utc,modified_by) " +
                  "VALUES ($id,$f,'Revenue','monthly margin','SELECT 048 AS sharedneedle;','sqlserver',$t,$u,$t,$u)",
            ("$id", Query), ("$f", Child), ("$t", TeamStore.Iso(_kit.Now)), ("$u", Who("owner").UserId));
    }

    public void Dispose() => _kit.Dispose();
    private LibraryCaller Who(string name) => _people[name];
    private LibraryActionResponse Act(string name, LibraryActionRequest request) => _library.Act(Who(name), request);

    [Theory]
    [InlineData("owner", "owner", true)]
    [InlineData("editor", "edit", true)]
    [InlineData("viewer", "view", false)]
    [InlineData("admin", "owner", true)]
    [InlineData("reviewer", "owner", true)]
    [InlineData("none", null, false)]
    public void The_access_matrix_applies_to_the_root_child_query_and_versions(string who, string? access, bool write)
    {
        var tree = _library.Tree(Who(who), null);
        Assert.Equal(access != null, tree.Folders.Any(f => f.Id == Shared));
        Assert.Equal(access != null, tree.Queries.Any(q => q.Id == Query));
        if (access != null)
        {
            Assert.Equal(access, tree.Folders.Single(f => f.Id == Child).Access);
            Assert.Equal(access, tree.Folders.Single(f => f.Id == Shared).Access);
        }
        Assert.Equal(access != null, _library.Get(Who(who), null, Query).Ok);
        Assert.Equal(access != null, _library.Versions(Who(who), null, Query).Ok);
        Assert.Equal(access != null, _library.GetVersion(Who(who), null, Query, 1).Ok);
        var saved = Act(who, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = Query, BaseVersion = 1, SqlText = "SELECT 2;" });
        Assert.Equal(write, saved.Ok);
        if (access == null) Assert.Equal(LibraryStatuses.NotFound, saved.Status);
    }

    /// <summary>UI test 2026-12-29, LQ-20: a deleted shared query is read by those who can restore it, not by viewers.</summary>
    [Theory]
    [InlineData("owner", true)]
    [InlineData("editor", true)]
    [InlineData("admin", true)]
    [InlineData("viewer", false)]
    [InlineData("none", false)]
    public void A_deleted_shared_query_is_read_by_those_whose_recently_deleted_shows_it(string who, bool reads)
    {
        Assert.True(Act("editor", new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = Query }).Ok);
        Assert.Equal(reads, _library.Deleted(Who(who), null).Queries.Any(q => q.Id == Query));
        Assert.Equal(reads, _library.GetDeleted(Who(who), null, Query).Ok);
    }

    [Theory]
    [InlineData("Revenue")]
    [InlineData("margin")]
    [InlineData("sharedneedle")]
    public void Search_includes_visible_shared_folders_but_no_ungranted_folder(string text)
    {
        foreach (var who in new[] { "owner", "editor", "viewer", "admin", "reviewer" })
            Assert.Equal(Query, Assert.Single(_library.Search(Who(who), null, text, 0, 50).Queries).Id);
        foreach (var who in new[] { "none" })
            Assert.Empty(_library.Search(Who(who), null, text, 0, 50).Queries);
        Assert.Empty(_library.Search(Who("admin"), Who("owner").UserId, text, 0, 50).Queries);
    }

    [Fact]
    public void Creating_a_shared_root_needs_the_permission_and_a_child_inherits_its_kind_and_owner()
    {
        Assert.False(Act("viewer", new LibraryActionRequest { Action = LibraryActions.CreateFolder, Shared = true, Name = "Denied" }).Ok);
        var root = Act("owner", new LibraryActionRequest { Action = LibraryActions.CreateFolder, Shared = true, Name = "New team" });
        Assert.True(root.Ok, root.Message);
        Assert.Null(root.Folder!.ParentId);
        Assert.Equal(FolderKinds.Shared, root.Folder.Kind);
        var child = Act("editor", new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = Child, Name = "Nested" });
        Assert.True(child.Ok, child.Message);
        Assert.Equal(FolderKinds.Shared, child.Folder!.Kind);
        Assert.Equal(Who("owner").UserId, child.Folder.OwnerUserId);
    }

    [Fact]
    public void The_most_generous_user_or_role_grant_wins_and_revocation_applies_on_the_next_request()
    {
        _kit.Exec("INSERT INTO folder_grants (folder_id,principal_type,principal_id,access) VALUES ($f,'user',$u,'edit')", ("$f", Shared), ("$u", Who("viewer").UserId));
        Assert.Equal("edit", _library.Tree(Who("viewer"), null).Folders.Single(f => f.Id == Child).Access);
        _kit.Exec("DELETE FROM folder_grants WHERE folder_id=$f AND principal_type='user' AND principal_id=$u", ("$f", Shared), ("$u", Who("viewer").UserId));
        Assert.Equal("view", _library.Tree(Who("viewer"), null).Folders.Single(f => f.Id == Child).Access);
        _kit.Exec("DELETE FROM user_roles WHERE user_id=$u", ("$u", Who("viewer").UserId));
        Assert.False(_library.Get(Who("viewer"), null, Query).Ok);
    }

    [Fact]
    public void Two_editors_get_a_conflict_and_versions_keep_the_actual_saver()
    {
        Assert.True(Act("editor", new LibraryActionRequest { Action = LibraryActions.Save, QueryId = Query, SqlText = "SELECT 2;", BaseVersion = 1 }).Ok);
        Assert.Equal(LibraryStatuses.Conflict, Act("owner", new LibraryActionRequest { Action = LibraryActions.Save, QueryId = Query, SqlText = "SELECT 3;", BaseVersion = 1 }).Status);
        Assert.True(Act("owner", new LibraryActionRequest { Action = LibraryActions.Save, QueryId = Query, SqlText = "SELECT 3;", BaseVersion = 1, Force = true }).Ok);
        var versions = _library.Versions(Who("viewer"), null, Query).Versions;
        Assert.Equal(new[] { "test-owner", "test-editor", "test-owner" }, versions.Select(v => v.SavedBy));
        Assert.Equal("SELECT 2;", _library.GetVersion(Who("viewer"), null, Query, 2).Versions.Single().SqlText);
    }

    /// <summary>UI test 2026-12-29, LQ-16: a rename made the person who renamed the author of the text, for good at the next save.</summary>
    [Fact]
    public void A_rename_leaves_who_wrote_the_text_and_when()
    {
        _kit.Advance(TimeSpan.FromMinutes(5));
        var written = _kit.Now;
        Assert.True(Act("editor", new LibraryActionRequest { Action = LibraryActions.Save, QueryId = Query, SqlText = "SELECT 2;", BaseVersion = 1 }).Ok);
        _kit.Advance(TimeSpan.FromMinutes(5));

        var renamed = Act("owner", new LibraryActionRequest { Action = LibraryActions.Rename, QueryId = Query, Name = "Revenue by month" });

        Assert.Equal("Revenue by month", renamed.Query!.Name);
        Assert.Equal(("test-editor", written), (renamed.Query.ModifiedBy, renamed.Query.ModifiedUtc));
        void VersionTwoIsTheEditors()
        {
            var two = _library.Versions(Who("viewer"), null, Query).Versions.Single(v => v.Version == 2);
            Assert.Equal(("test-editor", written), (two.SavedBy, two.SavedUtc));
        }
        VersionTwoIsTheEditors();
        _kit.Advance(TimeSpan.FromMinutes(5));
        Assert.True(Act("owner", new LibraryActionRequest { Action = LibraryActions.Save, QueryId = Query, SqlText = "SELECT 3;", BaseVersion = 2 }).Ok);
        VersionTwoIsTheEditors();
    }

    /// <summary>UI test 2026-12-29, LQ-12: only who can restore the query is told that it was deleted.</summary>
    [Fact]
    public void Who_may_restore_a_deleted_shared_query_is_told_so_and_nobody_else()
    {
        Assert.True(Act("owner", new LibraryActionRequest { Action = LibraryActions.DeleteFolder, FolderId = Shared }).Ok);
        LibraryActionResponse Save(string who) =>
            Act(who, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = Query, SqlText = "SELECT 2;", BaseVersion = 1 });

        foreach (var who in new[] { "owner", "editor", "admin" })
        {
            Assert.Equal((LibraryStatuses.NotFound, "This saved query was deleted, and so was the folder Reports it was in. You can restore the folder from Recently deleted on the Saved queries page."),
                (Save(who).Status, Save(who).Message));
            Assert.Contains(_library.Deleted(Who(who), null).Folders, f => f.Name == "Reports");
        }
        Assert.Equal((LibraryStatuses.NotFound, LibraryTexts.NotFound), (Save("none").Status, Save("none").Message));
        Assert.Equal(LibraryTexts.NotFound, _library.Get(Who("none"), null, Query).Message);
        Assert.Equal(LibraryTexts.NotFound, _library.Get(Who("viewer"), null, Query).Message);
        Assert.DoesNotContain(_library.Deleted(Who("viewer"), null).Folders, f => f.Name == "Reports");
    }

    /// <summary>UI test 2026-12-29, LQ-10: a colleague's save that changed nothing made everybody else's next save a conflict.</summary>
    [Fact]
    public void A_colleagues_save_without_changes_is_no_conflict_for_the_next_saver()
    {
        Assert.True(Act("editor", new LibraryActionRequest { Action = LibraryActions.Save, QueryId = Query, SqlText = "SELECT 048 AS sharedneedle;", BaseVersion = 1 }).Ok);

        var saved = Act("owner", new LibraryActionRequest { Action = LibraryActions.Save, QueryId = Query, SqlText = "SELECT 2;", BaseVersion = 1 });

        Assert.True(saved.Ok, saved.Message);
        Assert.Equal(2, saved.Query!.Version);
        Assert.Equal(new[] { "test-owner", "test-owner" }, _library.Versions(Who("viewer"), null, Query).Versions.Select(v => v.SavedBy));
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("editor")]
    [InlineData("admin")]
    public void Shared_queries_and_folders_can_be_restored_by_writers_within_thirty_days(string who)
    {
        Assert.True(Act("owner", new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = Query }).Ok);
        Assert.Contains(_library.Deleted(Who(who), null).Queries, q => q.Id == Query);
        Assert.Empty(_library.Deleted(Who("viewer"), null).Queries);
        Assert.False(Act("viewer", new LibraryActionRequest { Action = LibraryActions.Restore, QueryId = Query }).Ok);
        _kit.Advance(TimeSpan.FromDays(29));
        Assert.True(Act(who, new LibraryActionRequest { Action = LibraryActions.Restore, QueryId = Query }).Ok);
        Assert.True(Act(who, new LibraryActionRequest { Action = LibraryActions.DeleteFolder, FolderId = Shared }).Ok);
        Assert.False(_library.Get(Who("viewer"), null, Query).Ok);
        Assert.Contains(_library.Deleted(Who(who), null).Folders, f => f.Id == Shared);
        Assert.True(Act(who, new LibraryActionRequest { Action = LibraryActions.Restore, FolderId = Shared }).Ok);
        Assert.True(_library.Get(Who("viewer"), null, Query).Ok);
    }

    [Fact]
    public void Expired_shared_items_cannot_be_restored_even_before_the_purge_runs()
    {
        Assert.True(Act("editor", new LibraryActionRequest { Action = LibraryActions.DeleteFolder, FolderId = Shared }).Ok);
        _kit.Advance(TimeSpan.FromDays(30));
        Assert.False(Act("owner", new LibraryActionRequest { Action = LibraryActions.Restore, FolderId = Shared }).Ok);
        Assert.True(_library.PurgeExpired() > 0);
        Assert.Empty(_library.Deleted(Who("owner"), null).Folders);
    }

    /// <summary>
    /// Review R14 (data-model §1.8, FR-039): an edit grant recycles and restores. Removing a shared folder for good, with its
    /// queries, their versions and the grants, is for the root's owner and administrators.
    /// </summary>
    [Theory]
    [InlineData(Shared)]
    [InlineData(Child)]
    public void An_editor_recycles_and_restores_a_shared_folder_but_cannot_remove_it_for_good(string folderId)
    {
        Assert.True(Act("editor", new() { Action = LibraryActions.DeleteFolder, FolderId = folderId }).Ok);

        var refused = Act("editor", new() { Action = LibraryActions.Purge, FolderId = folderId });

        Assert.False(refused.Ok);
        Assert.Equal(LibraryStatuses.Refused, refused.Status);
        Assert.Equal(LibraryTexts.SharedPurgeNeeded, refused.Message);
        Assert.Contains(_library.Deleted(Who("owner"), null).Folders, f => f.Id == folderId);
        Assert.True(Act("editor", new() { Action = LibraryActions.Restore, FolderId = folderId }).Ok);
        Assert.True(_library.Get(Who("viewer"), null, Query).Ok);   // the query and the role's view grant are still there
        Assert.Equal(2, _library.Grants(Who("owner"), new() { FolderId = Shared, Action = "get" }).Grants.Length);
    }

    [Theory]
    [InlineData("owner", Shared)]
    [InlineData("admin", Shared)]
    [InlineData("owner", Child)]
    [InlineData("admin", Child)]
    public void The_owner_and_an_administrator_remove_a_recycled_shared_folder_for_good_and_it_is_audited(string who, string folderId)
    {
        var audit = new TeamTestKit.CapturingAuditLog();
        _kit.Services.Audit = audit;
        Assert.True(Act("editor", new() { Action = LibraryActions.DeleteFolder, FolderId = folderId }).Ok);

        var purged = Act(who, new() { Action = LibraryActions.Purge, FolderId = folderId });

        Assert.True(purged.Ok, purged.Message);
        Assert.DoesNotContain(_library.Deleted(Who("owner"), null).Folders, f => f.Id == folderId);
        var entry = Assert.Single(audit.Of(AuditEvents.FolderDeleted), e => e.Details!.Contains("\"permanent\":true"));
        Assert.Equal(Who(who).UserId, entry.UserId);
        Assert.Equal("folder:" + folderId, entry.Target);
        Assert.Equal(AuditOutcomes.Succeeded, entry.Outcome);
    }

    [Fact]
    public void A_viewer_can_copy_into_my_queries_but_cannot_move_or_write_into_the_shared_folder()
    {
        var copy = Act("viewer", new LibraryActionRequest { Action = LibraryActions.Duplicate, QueryId = Query });
        Assert.True(copy.Ok, copy.Message);
        Assert.NotEqual(Child, copy.Query!.FolderId);
        Assert.Equal("SELECT 048 AS sharedneedle;", _library.Get(Who("viewer"), null, copy.Query.Id).Query!.SqlText);
        Assert.False(Act("viewer", new LibraryActionRequest { Action = LibraryActions.Move, QueryId = copy.Query.Id, TargetFolderId = Child }).Ok);
        Assert.False(Act("viewer", new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = Query }).Ok);
    }

    [Fact]
    public void Moving_a_subtree_across_shared_roots_changes_inherited_access_and_owner()
    {
        var target = Act("editor", new LibraryActionRequest { Action = LibraryActions.CreateFolder, Shared = true, Name = "Other team" });
        Assert.True(target.Ok, target.Message);
        Assert.True(Act("editor", new LibraryActionRequest { Action = LibraryActions.MoveFolder, FolderId = Child, TargetFolderId = target.Folder!.Id }).Ok);
        Assert.False(_library.Get(Who("viewer"), null, Query).Ok);
        Assert.Equal(Who("editor").UserId, _library.Tree(Who("editor"), null).Folders.Single(f => f.Id == Child).OwnerUserId);
    }

    [Fact]
    public void Deleting_an_owner_transfers_all_shared_folders_including_deleted_ones_without_losing_queries()
    {
        var recycled = Act("owner", new LibraryActionRequest { Action = LibraryActions.CreateFolder, Shared = true, Name = "Recycled" });
        Assert.True(recycled.Ok, recycled.Message);
        var recycledId = recycled.Folder!.Id;
        Assert.True(Act("owner", new LibraryActionRequest { Action = LibraryActions.DeleteFolder, FolderId = recycledId }).Ok);
        var result = TeamUserDeletion.Delete(_kit.Services, Who("owner").UserId,
            new UserDeletionChoice(Who("admin").UserId, null, true));
        Assert.True(result.Ok);
        var tree = _library.Tree(Who("admin"), null);
        Assert.Equal(Who("admin").UserId, tree.Folders.Single(f => f.Id == Shared).OwnerUserId);
        Assert.Equal(Who("admin").UserId, tree.Folders.Single(f => f.Id == Child).OwnerUserId);
        Assert.True(_library.Get(Who("viewer"), null, Query).Ok);
        Assert.Equal(Who("admin").UserId, _library.Deleted(Who("admin"), null).Folders.Single(f => f.Id == recycledId).OwnerUserId);
        Assert.True(Act("admin", new LibraryActionRequest { Action = LibraryActions.Restore, FolderId = recycledId }).Ok);
    }

    /// <summary>Holds a deletion after its tombstone, before any other step, until the test lets it go on.</summary>
    private sealed class PauseStep(ManualResetEventSlim reached, ManualResetEventSlim release) : ITeamUserDeletionStep
    {
        public void Run(TeamServices team, UserRecord user, UserDeletionChoice choice)
        {
            reached.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        }
    }

    /// <summary>
    /// Review R36: the recipient of a private library is checked before the tombstone, and the library moves after it, in
    /// separate transactions. A second deletion in between could delete the recipient, and the library then went under a
    /// root that no account can open. Deletions run one at a time, so the recipient is an account until the library is there.
    /// </summary>
    [Fact]
    public void The_recipient_of_a_private_library_cannot_be_deleted_while_that_library_is_on_its_way()
    {
        var (leaver, recipient, admin) = (Who("none"), Who("editor"), Who("admin"));
        var saved = Act("none", new() { Action = LibraryActions.SaveAs, Name = "Mine", SqlText = "SELECT 1;" });
        Assert.True(saved.Ok, saved.Message);
        using var tombstoned = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        AccountResult? first = null, second = null;
        var failures = new Exception?[2];
        var moving = new Thread(() =>
        {
            try
            {
                first = TeamUserDeletion.Delete(_kit.Services, leaver.UserId, new UserDeletionChoice(admin.UserId, recipient.UserId, false),
                    new ITeamUserDeletionStep[] { new PauseStep(tombstoned, release) }.Concat(TeamUserDeletion.DefaultSteps));
            }
            catch (Exception ex) { failures[0] = ex; }
        }) { IsBackground = true };
        var deleting = new Thread(() =>
        {
            try { second = TeamUserDeletion.Delete(_kit.Services, recipient.UserId, new UserDeletionChoice(admin.UserId, admin.UserId, false)); }
            catch (Exception ex) { failures[1] = ex; }
        }) { IsBackground = true };

        moving.Start();
        Assert.True(tombstoned.Wait(TimeSpan.FromSeconds(30)));   // the leaver is a tombstone; its library has not moved yet
        deleting.Start();
        var deletedMeanwhile = deleting.Join(TimeSpan.FromMilliseconds(1500));
        release.Set();
        Assert.True(moving.Join(TimeSpan.FromSeconds(60)));
        Assert.True(deleting.Join(TimeSpan.FromSeconds(60)));

        Assert.All(failures, Assert.Null);
        Assert.False(deletedMeanwhile);
        Assert.True(first!.Ok);
        Assert.True(second!.Ok);
        // The library reached the recipient while it was an account, and then went on with the recipient's own library.
        using var conn = _kit.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT u.status FROM queries q JOIN folders f ON f.id = q.folder_id JOIN users u ON u.id = f.owner_user_id WHERE q.id = $q";
        cmd.Parameters.AddWithValue("$q", saved.Query!.Id);
        Assert.Equal(UserStatuses.Active, cmd.ExecuteScalar() as string);
        Assert.Contains(_library.Tree(admin, null).Queries, q => q.Id == saved.Query.Id);
    }

    [Fact]
    public void Restoring_a_shared_root_after_its_name_was_reused_keeps_names_unique()
    {
        Assert.True(Act("owner", new() { Action = LibraryActions.DeleteFolder, FolderId = Shared }).Ok);
        Assert.True(Act("owner", new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" }).Ok);
        Assert.True(Act("owner", new() { Action = LibraryActions.Restore, FolderId = Shared }).Ok);
        var names = _library.Tree(Who("owner"), null).Folders.Where(f => f.Kind == FolderKinds.Shared && f.ParentId == null).Select(f => f.Name).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData(LibraryActions.Rename)]
    [InlineData(LibraryActions.RestoreVersion)]
    [InlineData(LibraryActions.Delete)]
    [InlineData(LibraryActions.Move)]
    [InlineData(LibraryActions.Save)]
    public void A_viewer_cannot_change_the_shared_query_through_any_write_action(string action)
    {
        var result = Act("viewer", new() { Action = action, QueryId = Query, BaseVersion = 1, Version = 1, Name = "Changed", SqlText = "SELECT 2;", TargetFolderId = _library.Tree(Who("viewer"), null).Folders.Single(f => f.Kind == FolderKinds.Private).Id });
        Assert.False(result.Ok);
        Assert.Contains("view access", result.Message);
        Assert.Equal("Revenue", _library.Get(Who("owner"), null, Query).Query!.Name);
    }

    public static IEnumerable<object[]> AdministratorPermissions => TeamPermissions.Administration.Select(p => new object[] { p });

    [Theory]
    [MemberData(nameof(AdministratorPermissions))]
    public void Each_administration_permission_sees_and_manages_every_shared_folder(string permission)
    {
        var role = _kit.AddRole("Only " + permission, permission);
        var user = new LibraryCaller(_kit.AddUser("specific-admin", role), false);
        Assert.Contains(_library.Tree(user, null).Folders, f => f.Id == Shared && f.Access == FolderAccessLevels.Owner);
        Assert.True(_library.Act(user, new() { Action = LibraryActions.Save, QueryId = Query, SqlText = "SELECT 2;", BaseVersion = 1 }).Ok);
        Assert.True(_library.Grants(user, new() { FolderId = Shared, Action = "set" }).Ok);
    }
}
