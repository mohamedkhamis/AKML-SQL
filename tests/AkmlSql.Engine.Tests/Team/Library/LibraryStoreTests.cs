using System.Text;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Library;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Library;

/// <summary>
/// Spec 048 (T073, data-model §1.8–§1.9, FR-033–FR-039, FR-041): a user's private library. The root ("My queries") is
/// made on first use; folders have names unique among their siblings; every save is a numbered version (the last 100 are
/// kept) and a save from an old version is a conflict unless forced; deleting is a soft delete purged after 30 days; text
/// is limited to 10 MB; import names queries after their files; search covers name, description and text. Another user's
/// private items do not exist for a caller, except read-only for a reviewer, whose every look is audited.
/// </summary>
public sealed class LibraryStoreTests : IDisposable
{
    private readonly TeamTestKit _kit = new();
    private readonly TeamTestKit.CapturingAuditLog _audit = new();
    private readonly LibraryStore _library;
    private readonly LibraryCaller _ana;
    private readonly LibraryCaller _ben;
    private readonly LibraryCaller _reviewer;

    public LibraryStoreTests()
    {
        _library = new LibraryStore(_kit.Store, _audit);
        _ana = new LibraryCaller(_kit.AddUser("ana", BuiltInRoles.Developer), CanReview: false);
        _ben = new LibraryCaller(_kit.AddUser("ben", BuiltInRoles.Developer), CanReview: false);
        _reviewer = new LibraryCaller(_kit.AddUser("rae", BuiltInRoles.Administrator), CanReview: true);
    }

    public void Dispose() => _kit.Dispose();

    private LibraryActionResponse Act(LibraryCaller caller, LibraryActionRequest request) => _library.Act(caller, request);

    private QueryHeaderDto SaveAs(LibraryCaller caller, string name, string sql, string? folderId = null)
    {
        var reply = Act(caller, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = name, SqlText = sql, FolderId = folderId, Kind = ConnectionKinds.SqlServer });
        Assert.True(reply.Ok, reply.Message);
        return reply.Query!;
    }

    private FolderDto Root(LibraryCaller caller) => _library.Tree(caller, null).Folders.Single(f => f.ParentId == null);

    // --- folders --------------------------------------------------------------------------------------------

    [Fact]
    public void The_private_root_is_made_on_first_use()
    {
        var tree = _library.Tree(_ana, null);

        var root = Assert.Single(tree.Folders);
        Assert.Null(root.ParentId);
        Assert.Equal("My queries", root.Name);
        Assert.Equal(FolderKinds.Private, root.Kind);
        Assert.Equal(FolderAccessLevels.Owner, root.Access);
        Assert.Equal(root.Id, _library.Tree(_ana, null).Folders.Single().Id);   // made once
    }

    /// <summary>
    /// Review R37: the tree read makes the root without a transaction, and the bridge answers requests at the same time, so
    /// two first reads (two restored windows) could each find no root and each make one. The second could never be removed.
    /// Another writer holds the store here until both reads have looked, which is the order that made two.
    /// </summary>
    [Fact]
    public void Two_first_tree_reads_at_once_make_one_private_root()
    {
        var nia = new LibraryCaller(_kit.AddUser("nia", BuiltInRoles.Developer), CanReview: false);
        var trees = new LibraryResponse?[2];
        var failures = new Exception?[2];   // an exception that leaves a thread would end the test host, not fail the test
        var readers = trees.Select((_, i) => new Thread(() =>
        {
            try { trees[i] = _library.Tree(nia, null); }
            catch (Exception ex) { failures[i] = ex; }
        }) { IsBackground = true }).ToArray();

        using (var conn = _kit.Store.Open())
        using (var held = conn.BeginTransaction(deferred: false))
        {
            foreach (var reader in readers) reader.Start();
            Thread.Sleep(1500);   // both have read "no root" and wait to write; well under the store's 5 s busy timeout
            held.Rollback();
        }
        foreach (var reader in readers) Assert.True(reader.Join(TimeSpan.FromSeconds(60)));
        Assert.All(failures, Assert.Null);

        using var check = _kit.Store.Open();
        using var count = check.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM folders WHERE owner_user_id = $u AND kind = 'private' AND parent_id IS NULL";
        count.Parameters.AddWithValue("$u", nia.UserId);
        Assert.Equal(1L, Convert.ToInt64(count.ExecuteScalar()));
        Assert.All(trees, tree => Assert.True(tree!.Ok, tree.Message));
        Assert.Single(trees.Select(tree => Assert.Single(tree!.Folders).Id).Distinct());
        Assert.Single(_library.Tree(nia, null).Folders);
    }

    /// <summary>
    /// Plants a second "My queries" root for <paramref name="caller"/>, as a store written before the R37 fix can hold: made
    /// at the same moment as the first, with a folder and a query whose names are taken in the first root, and a recycled query.
    /// </summary>
    private string PlantSecondRoot(LibraryCaller caller, string firstRootId)
    {
        var second = Guid.NewGuid().ToString("N");
        using var conn = _kit.Store.Open();
        void Exec(string sql, params (string, object)[] args)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            cmd.ExecuteNonQuery();
        }
        Exec("INSERT INTO folders (id, parent_id, kind, owner_user_id, name, created_utc) " +
             "SELECT $id, NULL, 'private', owner_user_id, name, created_utc FROM folders WHERE id = $first", ("$id", second), ("$first", firstRootId));
        Exec("INSERT INTO folders (id, parent_id, kind, owner_user_id, name, created_utc) " +
             "SELECT $id, $p, 'private', owner_user_id, 'Reports', created_utc FROM folders WHERE id = $p", ("$id", Guid.NewGuid().ToString("N")), ("$p", second));
        return second;
    }

    private long CountRoots(string userId)
    {
        using var conn = _kit.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM folders WHERE owner_user_id = $u AND kind = 'private' AND parent_id IS NULL";
        cmd.Parameters.AddWithValue("$u", userId);
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    /// <summary>
    /// Review R37 (residual): a store that already holds two roots — made before the conditional insert — is repaired. The
    /// next tree read folds the later root into the first: its folders and queries move over, names that are taken get the
    /// usual " (2)", recycled items stay recycled, and the user is left with one "My queries" they can work in.
    /// </summary>
    [Fact]
    public void A_second_root_left_by_an_earlier_race_is_folded_into_the_first_at_the_next_tree_read()
    {
        var first = Root(_ana);
        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = first.Id, Name = "Reports" }).Ok);
        SaveAs(_ana, "Totals", "SELECT 1;", first.Id);
        var second = PlantSecondRoot(_ana, first.Id);
        var stray = SaveAs(_ana, "Totals", "SELECT 2;", second);
        var recycled = SaveAs(_ana, "Old", "SELECT 3;", second);
        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = recycled.Id }).Ok);
        Assert.Equal(2, CountRoots(_ana.UserId));

        var tree = _library.Tree(_ana, null);

        Assert.Equal(1, CountRoots(_ana.UserId));
        var root = Assert.Single(tree.Folders, f => f.ParentId == null);
        Assert.Equal(new[] { "Reports", "Reports (2)" }, tree.Folders.Where(f => f.ParentId == root.Id).Select(f => f.Name).OrderBy(n => n));
        Assert.Equal(new[] { "Totals", "Totals (2)" }, tree.Queries.Where(q => q.FolderId == root.Id).Select(q => q.Name).OrderBy(n => n));
        Assert.Equal(root.Id, tree.Queries.Single(q => q.Id == stray.Id).FolderId);
        Assert.Contains(_library.Deleted(_ana, null).Queries, q => q.Id == recycled.Id);
        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.Restore, QueryId = recycled.Id }).Ok);
        Assert.Equal(root.Id, _library.Get(_ana, null, recycled.Id).Query!.FolderId);
    }

    /// <summary>Review R37 (residual): two tree reads that find the two roots at once both answer, and leave one.</summary>
    [Fact]
    public void Two_tree_reads_at_once_repair_two_roots_once()
    {
        var first = Root(_ana);
        var second = PlantSecondRoot(_ana, first.Id);
        var stray = SaveAs(_ana, "Stray", "SELECT 2;", second);
        var trees = new LibraryResponse?[2];
        var failures = new Exception?[2];
        var readers = trees.Select((_, i) => new Thread(() =>
        {
            try { trees[i] = _library.Tree(_ana, null); }
            catch (Exception ex) { failures[i] = ex; }
        }) { IsBackground = true }).ToArray();

        using (var conn = _kit.Store.Open())
        using (var held = conn.BeginTransaction(deferred: false))
        {
            foreach (var reader in readers) reader.Start();
            Thread.Sleep(1500);   // both have counted two roots and wait to write
            held.Rollback();
        }
        foreach (var reader in readers) Assert.True(reader.Join(TimeSpan.FromSeconds(60)));

        Assert.All(failures, Assert.Null);
        Assert.Equal(1, CountRoots(_ana.UserId));
        Assert.All(trees, tree => Assert.Contains(tree!.Queries, q => q.Id == stray.Id && q.FolderId == first.Id));
    }

    /// <summary>
    /// Review R37 (residual): deleting an account with two roots handled one of them. Deleting the queries left the other
    /// under the tombstone; a transfer gave the recipient a second "My queries".
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Deleting_an_account_with_two_roots_takes_both_with_it(bool transfer)
    {
        var first = Root(_ana);
        SaveAs(_ana, "In the first", "SELECT 1;", first.Id);
        var second = PlantSecondRoot(_ana, first.Id);
        var stray = SaveAs(_ana, "In the second", "SELECT 2;", second);
        Root(_ben);

        _library.TransferOrDeletePrivate(_ana.UserId, transfer ? _ben.UserId : null);

        using var conn = _kit.Store.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM folders WHERE owner_user_id = $u";
        cmd.Parameters.AddWithValue("$u", _ana.UserId);
        Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
        Assert.Equal(1, CountRoots(_ben.UserId));
        var benTree = _library.Tree(_ben, null);
        if (transfer) Assert.Contains(benTree.Queries, q => q.Id == stray.Id);
        else Assert.DoesNotContain(benTree.Queries, q => q.Id == stray.Id);
    }

    [Fact]
    public void Folders_are_created_renamed_moved_and_deleted_with_unique_sibling_names()
    {
        var root = Root(_ana);
        var reports = Act(_ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = root.Id, Name = "Reports" }).Folder!;
        var archive = Act(_ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = root.Id, Name = "Archive" }).Folder!;

        var duplicate = Act(_ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = root.Id, Name = "REPORTS" });
        Assert.Equal(LibraryStatuses.Refused, duplicate.Status);
        Assert.Equal(LibraryTexts.FolderNameTaken, duplicate.Message);

        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.RenameFolder, FolderId = reports.Id, Name = "Monthly" }).Ok);
        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.MoveFolder, FolderId = reports.Id, TargetFolderId = archive.Id }).Ok);
        var tree = _library.Tree(_ana, null);
        Assert.Equal(archive.Id, tree.Folders.Single(f => f.Id == reports.Id).ParentId);
        Assert.Equal("Monthly", tree.Folders.Single(f => f.Id == reports.Id).Name);

        // A folder cannot move into itself or below itself.
        Assert.Equal(LibraryStatuses.Refused, Act(_ana, new LibraryActionRequest { Action = LibraryActions.MoveFolder, FolderId = archive.Id, TargetFolderId = reports.Id }).Status);

        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.DeleteFolder, FolderId = archive.Id }).Ok);
        Assert.DoesNotContain(_library.Tree(_ana, null).Folders, f => f.Id == archive.Id || f.Id == reports.Id);
    }

    [Fact]
    public void The_root_cannot_be_renamed_moved_or_deleted()
    {
        var root = Root(_ana);

        Assert.Equal(LibraryStatuses.Refused, Act(_ana, new LibraryActionRequest { Action = LibraryActions.RenameFolder, FolderId = root.Id, Name = "Mine" }).Status);
        Assert.Equal(LibraryStatuses.Refused, Act(_ana, new LibraryActionRequest { Action = LibraryActions.DeleteFolder, FolderId = root.Id }).Status);
    }

    [Fact]
    public void A_shared_folder_cannot_be_created_with_team_mode_off()
    {
        var reply = Act(_ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, Name = "Team", Shared = true });

        Assert.Equal(LibraryStatuses.Refused, reply.Status);
    }

    // --- saving and versions -----------------------------------------------------------------------------------

    [Fact]
    public void A_save_as_creates_version_one_in_my_queries()
    {
        var query = SaveAs(_ana, "Top customers", "SELECT TOP 10 * FROM dbo.Customers;");

        Assert.Equal(1, query.Version);
        Assert.Equal(Root(_ana).Id, query.FolderId);
        var got = _library.Get(_ana, null, query.Id).Query!;
        Assert.Equal("SELECT TOP 10 * FROM dbo.Customers;", got.SqlText);
        Assert.Empty(_library.Versions(_ana, null, query.Id).Versions.Where(v => v.Version != 1));
    }

    private sealed class AuditDuringRead(Action onRead) : IAuditLog
    {
        public long Write(AuditEvent auditEvent) { onRead(); return 1; }
        public void Complete(long id, string outcome, long? rowsAffected, long? durationMs, string? details) { }
    }

    [Fact]
    public void Reading_while_the_owner_saves_returns_matching_text_and_version()
    {
        var query = SaveAs(_ana, "Orders", "SELECT 1;");
        var audit = new AuditDuringRead(() => Assert.True(Act(_ana, new LibraryActionRequest
        {
            Action = LibraryActions.Save, QueryId = query.Id, SqlText = "SELECT 2;", BaseVersion = 1,
        }).Ok));
        var reader = new LibraryStore(_kit.Store, audit);
        var read = reader.Get(_reviewer, _ana.UserId, query.Id).Query!;
        Assert.Equal((1, "SELECT 1;"), (read.Version, read.SqlText));
        Assert.Equal(2, _library.Get(_ana, null, query.Id).Query!.Version);
    }

    [Fact]
    public void A_save_from_the_current_version_adds_one_and_keeps_the_prior_text()
    {
        var query = SaveAs(_ana, "Orders", "SELECT 1;");

        var saved = Act(_ana, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = query.Id, SqlText = "SELECT 2;", BaseVersion = 1 });

        Assert.True(saved.Ok);
        Assert.Equal(2, saved.Query!.Version);
        var versions = _library.Versions(_ana, null, query.Id).Versions;
        Assert.Equal(new[] { 2, 1 }, versions.Select(v => v.Version));
        Assert.Equal("SELECT 1;", _library.GetVersion(_ana, null, query.Id, 1).Versions.Single().SqlText);
        Assert.Equal("SELECT 2;", _library.GetVersion(_ana, null, query.Id, 2).Versions.Single().SqlText);
    }

    [Fact]
    public void A_save_from_an_older_version_is_a_conflict_and_force_keeps_both()
    {
        var query = SaveAs(_ana, "Orders", "SELECT 1;");
        Act(_ana, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = query.Id, SqlText = "SELECT 'other window';", BaseVersion = 1 });

        var conflict = Act(_ana, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = query.Id, SqlText = "SELECT 'mine';", BaseVersion = 1 });
        Assert.False(conflict.Ok);
        Assert.Equal(LibraryStatuses.Conflict, conflict.Status);
        Assert.Equal(2, conflict.CurrentVersion);
        Assert.Equal("SELECT 'other window';", _library.Get(_ana, null, query.Id).Query!.SqlText);

        var forced = Act(_ana, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = query.Id, SqlText = "SELECT 'mine';", BaseVersion = 1, Force = true });
        Assert.True(forced.Ok);
        Assert.Equal(3, forced.Query!.Version);
        Assert.Equal("SELECT 'other window';", _library.GetVersion(_ana, null, query.Id, 2).Versions.Single().SqlText);
    }

    [Fact]
    public void Versions_are_capped_at_100_the_oldest_dropped()
    {
        var query = SaveAs(_ana, "Busy", "v1");
        for (var v = 2; v <= 105; v++)
            Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = query.Id, SqlText = "v" + v, BaseVersion = v - 1 }).Ok);

        var versions = _library.Versions(_ana, null, query.Id).Versions;

        Assert.Equal(100, versions.Length);
        Assert.Equal(105, versions.First().Version);
        Assert.Equal(6, versions.Last().Version);
    }

    [Fact]
    public void Restoring_a_version_saves_it_as_the_newest()
    {
        var query = SaveAs(_ana, "Orders", "SELECT 1;");
        Act(_ana, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = query.Id, SqlText = "SELECT 2;", BaseVersion = 1 });

        var restored = Act(_ana, new LibraryActionRequest { Action = LibraryActions.RestoreVersion, QueryId = query.Id, Version = 1 });

        Assert.True(restored.Ok);
        Assert.Equal(3, restored.Query!.Version);
        Assert.Equal("SELECT 1;", _library.Get(_ana, null, query.Id).Query!.SqlText);
    }

    [Fact]
    public void Rename_move_and_duplicate()
    {
        var query = SaveAs(_ana, "Orders", "SELECT 1;");
        var folder = Act(_ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = Root(_ana).Id, Name = "Sales" }).Folder!;

        Assert.Equal("Orders by month", Act(_ana, new LibraryActionRequest { Action = LibraryActions.Rename, QueryId = query.Id, Name = "Orders by month" }).Query!.Name);
        Assert.Equal(folder.Id, Act(_ana, new LibraryActionRequest { Action = LibraryActions.Move, QueryId = query.Id, TargetFolderId = folder.Id }).Query!.FolderId);
        var copy = Act(_ana, new LibraryActionRequest { Action = LibraryActions.Duplicate, QueryId = query.Id }).Query!;
        Assert.Equal("Orders by month (copy)", copy.Name);
        Assert.Equal(1, copy.Version);
        Assert.Equal("SELECT 1;", _library.Get(_ana, null, copy.Id).Query!.SqlText);
    }

    // --- deleting ------------------------------------------------------------------------------------------------

    [Fact]
    public void Deleting_is_soft_restorable_and_purged_after_30_days()
    {
        var keep = SaveAs(_ana, "Keep", "SELECT 1;");
        var gone = SaveAs(_ana, "Gone", "SELECT 2;");

        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = keep.Id }).Ok);
        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = gone.Id }).Ok);
        Assert.DoesNotContain(_library.Tree(_ana, null).Queries, q => q.Id == keep.Id);
        Assert.Equal(2, _library.Deleted(_ana, null).Queries.Length);

        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.Restore, QueryId = keep.Id }).Ok);
        Assert.Contains(_library.Tree(_ana, null).Queries, q => q.Id == keep.Id);

        _kit.Advance(TimeSpan.FromDays(29));
        Assert.Equal(0, _library.PurgeExpired());
        _kit.Advance(TimeSpan.FromDays(2));
        Assert.Equal(1, _library.PurgeExpired());
        Assert.Empty(_library.Deleted(_ana, null).Queries);
        Assert.Equal(LibraryStatuses.NotFound, Act(_ana, new LibraryActionRequest { Action = LibraryActions.Restore, QueryId = gone.Id }).Status);
    }

    [Fact]
    public void Purge_removes_a_deleted_query_at_once_and_a_live_one_is_not_purged()
    {
        var query = SaveAs(_ana, "Temp", "SELECT 1;");
        Assert.Equal(LibraryStatuses.Refused, Act(_ana, new LibraryActionRequest { Action = LibraryActions.Purge, QueryId = query.Id }).Status);

        Act(_ana, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = query.Id });
        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.Purge, QueryId = query.Id }).Ok);

        Assert.Empty(_library.Deleted(_ana, null).Queries);
    }

    [Fact]
    public void Deleting_a_folder_deletes_what_is_in_it_and_restoring_it_brings_it_back()
    {
        var folder = Act(_ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = Root(_ana).Id, Name = "Old" }).Folder!;
        var query = SaveAs(_ana, "Inside", "SELECT 1;", folder.Id);

        Act(_ana, new LibraryActionRequest { Action = LibraryActions.DeleteFolder, FolderId = folder.Id });
        Assert.DoesNotContain(_library.Tree(_ana, null).Queries, q => q.Id == query.Id);
        Assert.Contains(_library.Deleted(_ana, null).Folders, f => f.Id == folder.Id);

        Assert.True(Act(_ana, new LibraryActionRequest { Action = LibraryActions.Restore, FolderId = folder.Id }).Ok);
        Assert.Contains(_library.Tree(_ana, null).Queries, q => q.Id == query.Id);
    }

    [Fact]
    public void A_query_restored_from_a_deleted_folder_goes_to_my_queries()
    {
        var folder = Act(_ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = Root(_ana).Id, Name = "Old" }).Folder!;
        var query = SaveAs(_ana, "Inside", "SELECT 1;", folder.Id);
        Act(_ana, new LibraryActionRequest { Action = LibraryActions.DeleteFolder, FolderId = folder.Id });

        Assert.Equal(Root(_ana).Id, Act(_ana, new LibraryActionRequest { Action = LibraryActions.Restore, QueryId = query.Id }).Query!.FolderId);
    }

    // --- limits and import ---------------------------------------------------------------------------------------

    [Fact]
    public void Text_over_10_MB_in_characters_or_utf8_bytes_is_refused()
    {
        var chars = new string('x', 10 * 1024 * 1024 + 1);
        var bytes = new string('é', 6 * 1024 * 1024);   // 6M characters, 12 MB of UTF-8

        foreach (var text in new[] { chars, bytes })
        {
            var reply = Act(_ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "Huge", SqlText = text });
            Assert.Equal(LibraryStatuses.Refused, reply.Status);
            Assert.Equal(LibraryTexts.TooLarge, reply.Message);
        }
    }

    [Fact]
    public void Names_and_descriptions_have_limits()
    {
        Assert.Equal(LibraryTexts.QueryNameRule, Act(_ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "", SqlText = "x" }).Message);
        Assert.Equal(LibraryTexts.QueryNameRule, Act(_ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = new string('n', 201), SqlText = "x" }).Message);
        Assert.Equal(LibraryTexts.DescriptionRule, Act(_ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "ok", Description = new string('d', 2001), SqlText = "x" }).Message);
        Assert.Equal(LibraryTexts.FolderNameRule, Act(_ana, new LibraryActionRequest { Action = LibraryActions.CreateFolder, FolderId = Root(_ana).Id, Name = new string('f', 101) }).Message);
    }

    [Fact]
    public void Import_names_queries_after_their_files_numbers_duplicates_and_skips_oversize_files()
    {
        SaveAs(_ana, "daily", "existing");

        var reply = Act(_ana, new LibraryActionRequest
        {
            Action = LibraryActions.Import,
            Files = new[]
            {
                new ImportFileDto { Name = "daily.sql", Content = "SELECT 'daily';" },
                new ImportFileDto { Name = "weekly.SQL", Content = "SELECT 'weekly';" },
                new ImportFileDto { Name = "daily.sql", Content = "SELECT 'daily again';" },
                new ImportFileDto { Name = "huge.sql", Content = new string('x', 10 * 1024 * 1024 + 1) },
            },
        });

        Assert.True(reply.Ok);
        Assert.Equal(3, reply.Imported);
        Assert.Equal(new[] { "huge.sql (over 10 MB)" }, reply.Skipped);
        var names = _library.Tree(_ana, null).Queries.Select(q => q.Name).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "daily", "daily (2)", "daily (3)", "weekly" }, names);
    }

    // --- linked connection -------------------------------------------------------------------------------------

    [Fact]
    public void Classic_library_resolves_browser_connections_and_leaves_shared_links_disconnected()
    {
        Act(_ana, new LibraryActionRequest
        {
            Action = LibraryActions.SaveAs, Name = "Mine", SqlText = "SELECT 1;", ConnectionRef = "personal:c1", Database = "Sales",
            Kind = ConnectionKinds.SqlServer,
        });
        Act(_ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "Team", SqlText = "SELECT 2;", ConnectionRef = "shared:s1" });
        SaveAs(_ana, "None", "SELECT 3;");

        var queries = _library.Tree(_ana, null).Queries.ToDictionary(q => q.Name);

        Assert.True(queries["Mine"].ConnectionUsable);
        Assert.Equal("personal:c1", queries["Mine"].ConnectionRef);
        Assert.Equal("Sales", queries["Mine"].Database);
        Assert.False(queries["Team"].ConnectionUsable);
        Assert.True(queries["None"].ConnectionUsable);
    }

    [Theory]
    [InlineData("shared:", PrincipalTypes.Role)]
    [InlineData("personal:shared:", PrincipalTypes.User)]
    public void Shared_query_links_follow_current_grants(string prefix, string principalType)
    {
        _kit.SetState(TeamStates.On);
        var shared = _kit.Services.Connections.Shared;
        var connection = shared.Create(new() { Name = "Reports", Kind = ConnectionKinds.SqlServer,
            Server = "localhost", DefaultDatabase = "Sales", AuthMode = SharedConnectionAuthModes.EngineWindows }, null);
        Assert.True(connection.Ok, connection.Message);
        var id = connection.Connection!.Id;
        var principalId = principalType == PrincipalTypes.Role ? BuiltInRoles.Developer : _ana.UserId;
        Assert.True(shared.SetGrants(id, new[] { new ConnectionGrantDto { PrincipalType = principalType, PrincipalId = principalId } }).Ok);
        var library = _kit.Services.Library;
        var saved = library.Act(_ana, new() { Action = LibraryActions.SaveAs, Name = "Report", SqlText = "SELECT 1;", ConnectionRef = prefix + id });
        Assert.True(saved.Query!.ConnectionUsable);
        Assert.True(Assert.Single(library.Search(_ana, null, "Report", 0, 10).Queries).ConnectionUsable);
        Assert.True(shared.SetGrants(id, Array.Empty<ConnectionGrantDto>()).Ok);
        Assert.False(library.Get(_ana, null, saved.Query.Id).Query!.ConnectionUsable);
    }

    // --- search --------------------------------------------------------------------------------------------------

    [Fact]
    public void Search_covers_name_description_and_text_with_an_excerpt()
    {
        SaveAs(_ana, "Revenue by region", "SELECT region, SUM(amount) FROM dbo.Sales GROUP BY region;");
        var described = Act(_ana, new LibraryActionRequest { Action = LibraryActions.SaveAs, Name = "Monthly", Description = "Finance close checklist", SqlText = "SELECT 1;" }).Query!;
        SaveAs(_ana, "Stock", "SELECT * FROM dbo.Inventory WHERE quantity < reorder_level;");

        Assert.Equal("Revenue by region", Assert.Single(_library.Search(_ana, null, "revenue", 0, 50).Queries).Name);
        Assert.Equal(described.Id, Assert.Single(_library.Search(_ana, null, "finance", 0, 50).Queries).Id);
        var hit = Assert.Single(_library.Search(_ana, null, "reorder", 0, 50).Queries);
        Assert.Contains("reorder", hit.Excerpt, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(_library.Search(_ana, null, "nothing-like-this", 0, 50).Queries);
    }

    [Fact]
    public void Search_text_with_quotes_or_operators_is_taken_literally()
    {
        SaveAs(_ana, "Quoted", "SELECT 'a\"b' AS x;");

        Assert.Empty(_library.Search(_ana, null, "\" OR *", 0, 50).Queries);
        Assert.Single(_library.Search(_ana, null, "quoted", 0, 50).Queries);
    }

    [Fact]
    public void Search_finds_only_the_callers_queries_and_not_deleted_ones()
    {
        SaveAs(_ana, "Ana secret", "SELECT 'ana';");
        var gone = SaveAs(_ben, "Ben secret", "SELECT 'ben';");
        SaveAs(_ben, "Ben kept", "SELECT 'secret kept';");
        Act(_ben, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = gone.Id });

        Assert.Equal(new[] { "Ana secret" }, _library.Search(_ana, null, "secret", 0, 50).Queries.Select(q => q.Name));
        Assert.Equal(new[] { "Ben kept" }, _library.Search(_ben, null, "secret", 0, 50).Queries.Select(q => q.Name));
    }

    // --- isolation and review ------------------------------------------------------------------------------------

    [Fact]
    public void Another_users_private_query_does_not_exist_for_the_caller()
    {
        var anas = SaveAs(_ana, "Private", "SELECT 'ana';");

        Assert.Equal(LibraryStatuses.NotFound, LibraryResponseStatus(_library.Get(_ben, null, anas.Id)));
        Assert.Equal(LibraryStatuses.NotFound, Act(_ben, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = anas.Id, SqlText = "x", BaseVersion = 1 }).Status);
        Assert.Equal(LibraryStatuses.NotFound, Act(_ben, new LibraryActionRequest { Action = LibraryActions.Delete, QueryId = anas.Id }).Status);
        Assert.Equal(LibraryStatuses.NotFound, Act(_ben, new LibraryActionRequest { Action = LibraryActions.SaveAs, FolderId = anas.FolderId, Name = "in her folder", SqlText = "x" }).Status);
        Assert.DoesNotContain(_library.Tree(_ben, null).Queries, q => q.Id == anas.Id);
        Assert.Equal("SELECT 'ana';", _library.Get(_ana, null, anas.Id).Query!.SqlText);
    }

    [Fact]
    public void Another_users_library_needs_activity_review()
    {
        SaveAs(_ana, "Private", "SELECT 'ana';");

        var refused = _library.Tree(_ben, _ana.UserId);

        Assert.False(refused.Ok);
        Assert.Empty(refused.Queries);
    }

    [Fact]
    public void A_reviewer_reads_another_users_library_read_only_and_each_look_is_audited()
    {
        var anas = SaveAs(_ana, "Private", "SELECT 'ana';");

        var tree = _library.Tree(_reviewer, _ana.UserId);
        Assert.True(tree.Ok);
        Assert.Equal(FolderAccessLevels.Review, tree.Folders.Single().Access);
        Assert.Contains(tree.Queries, q => q.Id == anas.Id);
        Assert.Single(_audit.Of(AuditEvents.ReviewLibrary));

        Assert.Equal("SELECT 'ana';", _library.Get(_reviewer, _ana.UserId, anas.Id).Query!.SqlText);
        _library.Get(_reviewer, _ana.UserId, anas.Id);
        Assert.Equal(2, _audit.Of(AuditEvents.ReviewQuery).Count());
        Assert.All(_audit.Of(AuditEvents.ReviewQuery), e => Assert.Equal("query:" + anas.Id, e.Target));

        // Writes are refused for a reviewer, whether through the review or directly.
        Assert.Equal(LibraryStatuses.NotFound, Act(_reviewer, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = anas.Id, SqlText = "x", BaseVersion = 1 }).Status);
        Assert.Equal("SELECT 'ana';", _library.Get(_ana, null, anas.Id).Query!.SqlText);
    }

    [Fact]
    public void A_reviewer_sees_versions_and_recently_deleted_read_only()
    {
        var anas = SaveAs(_ana, "Private", "SELECT 1;");
        Act(_ana, new LibraryActionRequest { Action = LibraryActions.Save, QueryId = anas.Id, SqlText = "SELECT 2;", BaseVersion = 1 });

        Assert.Equal(2, _library.Versions(_reviewer, _ana.UserId, anas.Id).Versions.Length);
        Assert.Equal("SELECT 1;", _library.GetVersion(_reviewer, _ana.UserId, anas.Id, 1).Versions.Single().SqlText);
        Assert.True(_library.Deleted(_reviewer, _ana.UserId).Ok);
    }

    // --- transfer on account deletion ----------------------------------------------------------------------------

    [Fact]
    public void Deleting_an_account_transfers_its_private_queries_or_deletes_them()
    {
        SaveAs(_ana, "Ana work", "SELECT 'ana';");
        SaveAs(_ben, "Ben work", "SELECT 'ben';");

        _library.TransferOrDeletePrivate(_ana.UserId, _ben.UserId);
        Assert.Contains(_library.Tree(_ben, null).Queries, q => q.Name == "Ana work");
        Assert.Contains(_library.Tree(_ben, null).Folders, f => f.Name == "From ana");

        _library.TransferOrDeletePrivate(_ben.UserId, null);
        Assert.Empty(_library.Tree(_ben, null).Queries);
    }

    private static string LibraryResponseStatus(LibraryResponse reply) => reply.Ok ? LibraryStatuses.Ok : reply.Message == LibraryTexts.NotFound ? LibraryStatuses.NotFound : "refused";
}
