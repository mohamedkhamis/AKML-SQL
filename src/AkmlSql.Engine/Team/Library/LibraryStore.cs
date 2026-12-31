using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Core.Text;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Connections;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Library;

/// <summary>Who asks the library, and whether they may review other users' libraries (<c>activity.review</c>, FR-041).</summary>
public sealed record LibraryCaller(string UserId, bool CanReview);

/// <summary>
/// Spec 048 (T078, data-model §1.8): what a caller may do in a folder. <see cref="Review"/> is read-only on another user's
/// private library. Shared subfolders inherit <see cref="View"/>, <see cref="Edit"/>, owner or administrator access from their root.
/// </summary>
public enum FolderAccess { None, Review, View, Edit, Owner, Admin }

/// <summary>The words of library refusals, shown as they are.</summary>
public static class LibraryTexts
{
    // One sentence for both: a caller is not told that something they may not see exists (UI test 2026-12-29, LQ-12).
    public const string NotFound = "The saved query or folder was deleted, or you no longer have access to it.";
    public const string VersionNotFound = "This version is no longer kept.";
    // One sentence for restored, removed for good and not visible to the caller.
    public const string NotInDeleted = "This query is no longer in Recently deleted.";
    // For someone who can restore it: Recently deleted shows them the query, or the top folder it was deleted with.
    public const string Deleted = "This saved query was deleted. You can restore it from Recently deleted on the Saved queries page.";
    public const string DeletedWithFolder =
        "This saved query was deleted, and so was the folder {0} it was in. You can restore the folder from Recently deleted on the Saved queries page.";
    public const string ReviewNeeded = "You don't have permission to review another user's library. Ask an administrator.";
    public const string ShareNeeded = "You don't have permission to create shared folders. Ask an administrator.";
    public const string ViewOnly = "You have view access to this shared folder. To keep changes to a query, use Save to Saved queries in the editor.";
    public const string GrantsNeeded = "Only the folder's owner or an administrator can change who has access.";
    public const string SharedPurgeNeeded =
        "Only the folder's owner or an administrator can delete a shared folder permanently. It stays in Recently deleted for 30 days.";
    public const string FolderKindMove = "A folder can move only within My queries or between shared folders.";
    public const string RootFixed = "My queries can't be renamed, moved or deleted.";
    public const string FolderNameRule = "Use 1 to 100 characters for a folder name.";
    public const string FolderNameTaken = "A folder of that name is already here.";
    public const string QueryNameRule = "Use 1 to 200 characters for a query name.";
    public const string DescriptionRule = "Use at most 2,000 characters for the description.";
    public const string TooLarge = "The query is larger than 10 MB.";
    public const string MoveIntoItself = "A folder can't move into itself or into a folder inside it.";
    public const string NotDeleted = "Only an item in Recently deleted can be removed for good.";
    public const string TextRequired = "There is no query text to save.";
    public const string UnknownAction = "Unknown library action.";
}

/// <summary>
/// Spec 048 (T078, data-model §1.8–§1.9, FR-033–FR-039, FR-041): saved queries in the Team store — each user's private
/// library ("My queries", made on first use), plus shared folders with inherited user/role grants. A save is numbered and the last 100 versions are kept;
/// a save that started from an older version is a conflict unless forced (it then becomes the newest, and the other change
/// stays a version). Deleting moves items to Recently deleted for 30 days. Text is at most 10 MB in characters and in UTF-8
/// bytes. Another user's private items do not exist for a caller (<c>notFound</c>), except read-only for a reviewer,
/// each look audited (<c>review.library</c>, <c>review.query</c>).
/// </summary>
public sealed partial class LibraryStore
{
    public const string RootName = "My queries";
    public const int MaxVersions = 100;
    public const int MaxTextLength = 10 * 1024 * 1024;
    public static readonly TimeSpan DeletedKeptFor = TimeSpan.FromDays(30);

    private static readonly Regex Words = new(@"[\p{L}\p{N}_]+", RegexOptions.CultureInvariant);

    private readonly TeamStore _store;
    private readonly IAuditLog _audit;
    private readonly Func<bool> _isTeamOn;

    public LibraryStore(TeamStore store, IAuditLog audit, Func<bool>? isTeamOn = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _isTeamOn = isTeamOn ?? (() => false);
    }

    // ======================================================================================================== reads

    public LibraryResponse Tree(LibraryCaller caller, string? forUserId)
    {
        if (!ResolveReader(caller, forUserId, out var owner, out var access, out var refusal)) return refusal!;
        using var conn = _store.Open();
        if (access == FolderAccess.Owner)
        {
            EnsureRoot(conn, owner);
            RepairRoots(conn, owner);
        }
        if (access == FolderAccess.Review) AuditReview(AuditEvents.ReviewLibrary, caller, "user:" + owner);

        var scope = VisibleWhere(access == FolderAccess.Review);
        var folders = ReadFolders(conn, scope + " AND f.deleted_utc IS NULL", ("$u", owner));
        var queries = ReadHeaders(conn, caller.UserId,
            scope + " AND f.deleted_utc IS NULL AND q.deleted_utc IS NULL", null, ("$u", owner));
        var accessOf = AccessResolver(conn, caller, folders);
        return new LibraryResponse
        {
            Ok = true,
            Folders = folders.Select(f => Dto(f, f.Kind == FolderKinds.Private ? access : accessOf(f))).ToArray(),
            Queries = queries.ToArray(),
            Total = queries.Count,
        };
    }

    public LibraryResponse Search(LibraryCaller caller, string? forUserId, string? text, int offset, int limit)
    {
        if (!ResolveReader(caller, forUserId, out var owner, out var access, out var refusal)) return refusal!;
        if (access == FolderAccess.Review) AuditReview(AuditEvents.ReviewLibrary, caller, "user:" + owner, new { search = text });

        var match = MatchExpression(text);
        if (match == null) return new LibraryResponse { Ok = true };
        limit = Math.Clamp(limit <= 0 ? 50 : limit, 1, 500);
        offset = Math.Max(0, offset);

        using var conn = _store.Open();
        var where = "queries_fts MATCH $m AND q.deleted_utc IS NULL AND f.deleted_utc IS NULL AND " + VisibleWhere(access == FolderAccess.Review);
        int total;
        using (var count = conn.CreateCommand())
        {
            count.CommandText = "SELECT COUNT(*) FROM queries_fts JOIN queries q ON q.rowid = queries_fts.rowid JOIN folders f ON f.id = q.folder_id WHERE " + where;
            count.Parameters.AddWithValue("$m", match);
            count.Parameters.AddWithValue("$u", owner);
            total = Convert.ToInt32(count.ExecuteScalar());
        }

        var headers = new List<QueryHeaderDto>();
        using (var cmd = conn.CreateCommand())
        {
            // UI test 2026-12-29, LQ-6: a query of exactly that name leads (Enter in the picker opens the first), before those full of the word.
            // Compared here: SQLite's NOCASE knows only A to Z, and the search itself finds "Übersicht" for "übersicht".
            conn.CreateFunction("akml_same_name", (string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase));
            cmd.CommandText =
                HeaderSelect + " FROM queries_fts JOIN queries q ON q.rowid = queries_fts.rowid JOIN folders f ON f.id = q.folder_id " +
                "LEFT JOIN users u ON u.id = q.modified_by WHERE " + where + " ORDER BY akml_same_name(q.name, $name) DESC, rank LIMIT $limit OFFSET $offset";
            cmd.Parameters.AddWithValue("$m", match);
            cmd.Parameters.AddWithValue("$name", text!.Trim());
            cmd.Parameters.AddWithValue("$u", owner);
            cmd.Parameters.AddWithValue("$limit", limit);
            cmd.Parameters.AddWithValue("$offset", offset);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) headers.Add(ReadHeader(reader));
        }
        // UI test 2026-12-29, LQ-2: not FTS5's snippet(), whose cost grows with the square of the hits in one text.
        foreach (var header in headers)
            header.Excerpt = LibraryExcerpt.Build(SearchWords(text), ScalarText(conn, null, "SELECT sql_text FROM queries WHERE id = $id", ("$id", header.Id)),
                header.Description, header.Name);
        SetConnectionAccess(headers, conn, null, caller.UserId);
        return new LibraryResponse { Ok = true, Queries = headers.ToArray(), Total = total };
    }

    public LibraryResponse Get(LibraryCaller caller, string? forUserId, string queryId)
    {
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction(deferred: true);
        var row = FindQuery(conn, queryId, includeDeleted: false, tx);
        if (row == null || !CanRead(conn, caller, forUserId, row, out var access, tx))
        {
            var own = string.IsNullOrEmpty(forUserId) || forUserId == caller.UserId;
            return new LibraryResponse { Ok = false, Message = own ? QueryNotFoundText(conn, tx, caller, queryId) : LibraryTexts.NotFound };
        }
        if (access == FolderAccess.Review) AuditReview(AuditEvents.ReviewQuery, caller, "query:" + queryId);

        var header = ReadHeaders(conn, caller.UserId, "q.id = $id", tx, ("$id", queryId)).Single();
        return new LibraryResponse { Ok = true, Query = ToQuery(header, row.SqlText) };
    }

    /// <summary>
    /// UI test 2026-12-29, LQ-20: the text of a query in Recently deleted, to read before Restore or Delete permanently, for those
    /// <see cref="Deleted"/> lists it to. <see cref="Get"/> stays closed to deleted queries: Open and Save rely on that.
    /// </summary>
    public LibraryResponse GetDeleted(LibraryCaller caller, string? forUserId, string queryId)
    {
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction(deferred: true);
        var row = FindQuery(conn, queryId, includeDeleted: true, tx);
        if (row?.DeletedUtc == null || row.DeletedUtc <= _store.Now() - DeletedKeptFor
            || FindFolder(conn, tx, row.FolderId) is not { DeletedUtc: null }
            || !CanRead(conn, caller, forUserId, row, out var access, tx) || access == FolderAccess.View)
            return new LibraryResponse { Ok = false, Message = LibraryTexts.NotInDeleted };
        if (access == FolderAccess.Review) AuditReview(AuditEvents.ReviewQuery, caller, "query:" + queryId, new { deleted = true });

        var header = ReadHeaders(conn, caller.UserId, "q.id = $id", tx, ("$id", queryId)).Single();
        return new LibraryResponse { Ok = true, Query = ToQuery(header, row.SqlText) };
    }

    public LibraryResponse Versions(LibraryCaller caller, string? forUserId, string queryId)
    {
        using var conn = _store.Open();
        var row = FindQuery(conn, queryId, includeDeleted: false);
        if (row == null || !CanRead(conn, caller, forUserId, row, out var access)) return NotFoundRead();
        if (access == FolderAccess.Review) AuditReview(AuditEvents.ReviewQuery, caller, "query:" + queryId, new { versions = true });

        var versions = new List<VersionDto>
        {
            new() { Version = row.Version, SavedUtc = row.ModifiedUtc, SavedBy = DisplayName(conn, row.ModifiedBy), Name = row.Name, Length = row.SqlText.Length },
        };
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                "SELECT v.version, v.saved_utc, COALESCE(u.display_name, v.saved_by), v.name, length(v.sql_text) " +
                "FROM query_versions v LEFT JOIN users u ON u.id = v.saved_by WHERE v.query_id = $id ORDER BY v.version DESC";
            cmd.Parameters.AddWithValue("$id", queryId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                versions.Add(new VersionDto
                {
                    Version = reader.GetInt32(0),
                    SavedUtc = TeamStore.ParseIso(reader.GetValue(1)) ?? DateTimeOffset.MinValue,
                    SavedBy = reader.IsDBNull(2) ? null : reader.GetString(2),
                    Name = reader.GetString(3),
                    Length = reader.GetInt32(4),
                });
            }
        }
        return new LibraryResponse { Ok = true, Versions = versions.Take(MaxVersions).ToArray() };
    }

    public LibraryResponse GetVersion(LibraryCaller caller, string? forUserId, string queryId, int version)
    {
        using var conn = _store.Open();
        var row = FindQuery(conn, queryId, includeDeleted: false);
        if (row == null || !CanRead(conn, caller, forUserId, row, out var access)) return NotFoundRead();
        if (access == FolderAccess.Review) AuditReview(AuditEvents.ReviewQuery, caller, "query:" + queryId, new { version });

        if (version == row.Version)
        {
            return new LibraryResponse
            {
                Ok = true,
                Versions = new[] { new VersionDto { Version = row.Version, SavedUtc = row.ModifiedUtc, SavedBy = DisplayName(conn, row.ModifiedBy), Name = row.Name, Length = row.SqlText.Length, SqlText = row.SqlText } },
            };
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            "SELECT v.version, v.saved_utc, COALESCE(u.display_name, v.saved_by), v.name, v.sql_text " +
            "FROM query_versions v LEFT JOIN users u ON u.id = v.saved_by WHERE v.query_id = $id AND v.version = $v";
        cmd.Parameters.AddWithValue("$id", queryId);
        cmd.Parameters.AddWithValue("$v", version);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return new LibraryResponse { Ok = false, Message = LibraryTexts.VersionNotFound };
        var text = reader.GetString(4);
        return new LibraryResponse
        {
            Ok = true,
            Versions = new[]
            {
                new VersionDto
                {
                    Version = reader.GetInt32(0), SavedUtc = TeamStore.ParseIso(reader.GetValue(1)) ?? DateTimeOffset.MinValue,
                    SavedBy = reader.IsDBNull(2) ? null : reader.GetString(2), Name = reader.GetString(3), Length = text.Length, SqlText = text,
                },
            },
        };
    }

    /// <summary>Recently deleted: deleted folders (the top of each deleted branch) and queries deleted on their own.</summary>
    public LibraryResponse Deleted(LibraryCaller caller, string? forUserId)
    {
        if (!ResolveReader(caller, forUserId, out var owner, out var access, out var refusal)) return refusal!;
        if (access == FolderAccess.Review) AuditReview(AuditEvents.ReviewLibrary, caller, "user:" + owner, new { deleted = true });
        using var conn = _store.Open();

        var scope = VisibleWhere(access == FolderAccess.Review, writableShared: true);
        var cutoff = TeamStore.Iso(_store.Now() - DeletedKeptFor);
        var tops = scope + " AND f.deleted_utc > $cut " +
            "AND (f.parent_id IS NULL OR (SELECT p.deleted_utc FROM folders p WHERE p.id = f.parent_id) IS NULL)";
        var folders = ReadFolders(conn, tops, ("$u", owner), ("$cut", cutoff));
        var contents = CountContents(conn, tops, ("$u", owner), ("$cut", cutoff));
        var queries = ReadHeaders(conn, caller.UserId,
            scope + " AND f.deleted_utc IS NULL AND q.deleted_utc > $cut", null, ("$u", owner), ("$cut", cutoff));
        var accessOf = AccessResolver(conn, caller, folders);
        return new LibraryResponse
        {
            Ok = true,
            Folders = folders.Select(f =>
            {
                var dto = Dto(f, f.Kind == FolderKinds.Private ? access : accessOf(f));
                if (contents.TryGetValue(f.Id, out var inside)) (dto.QueryCount, dto.SubfolderCount, dto.DeletedEarlierCount) = inside;
                return dto;
            }).ToArray(),
            Queries = queries.ToArray(),
        };
    }

    /// <summary>What removing each folder of <paramref name="where"/> for good takes with it (<see cref="DeleteFolderTree"/>), by folder id.</summary>
    private static Dictionary<string, (int Queries, int Subfolders, int DeletedEarlier)> CountContents(SqliteConnection conn, string where,
        params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        // Deleting a folder gives everything it takes along the folder's own time; another time is an earlier deletion.
        cmd.CommandText =
            "WITH RECURSIVE tree(top, top_utc, id) AS (SELECT f.id, f.deleted_utc, f.id FROM folders f WHERE " + where +
            " UNION SELECT t.top, t.top_utc, c.id FROM folders c JOIN tree t ON c.parent_id = t.id) " +
            "SELECT t.top, COUNT(q.id), COUNT(DISTINCT t.id) - 1, COALESCE(SUM(q.deleted_utc <> t.top_utc), 0) " +
            "FROM tree t LEFT JOIN queries q ON q.folder_id = t.id GROUP BY t.top";
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var counts = new Dictionary<string, (int, int, int)>(StringComparer.Ordinal);
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) counts[reader.GetString(0)] = (reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3));
        return counts;
    }

    // ======================================================================================================== writes

    /// <summary>Every <c>LibraryAction</c>: private ownership or shared edit access; a private-library review stays read-only.</summary>
    public LibraryActionResponse Act(LibraryCaller caller, LibraryActionRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        var readOnly = WriteRefusal(conn, tx, caller, request);
        if (readOnly != null) return readOnly;
        var purgesFolder = request.Action == LibraryActions.Purge && string.IsNullOrEmpty(request.QueryId);
        var beforeFolder = request.Action == LibraryActions.DeleteFolder || purgesFolder ? FindFolder(conn, tx, request.FolderId) : null;
        var reply = request.Action switch
        {
            LibraryActions.CreateFolder => CreateFolder(conn, tx, caller, request),
            LibraryActions.RenameFolder => RenameFolder(conn, tx, caller, request),
            LibraryActions.MoveFolder => MoveFolder(conn, tx, caller, request),
            LibraryActions.DeleteFolder => DeleteFolder(conn, tx, caller, request),
            LibraryActions.SaveAs => SaveAs(conn, tx, caller, request.FolderId, request.Name, request.Description, request.SqlText,
                request.ConnectionRef, request.Database, request.Kind),
            LibraryActions.Save => Save(conn, tx, caller, request),
            LibraryActions.Rename => Rename(conn, tx, caller, request),
            LibraryActions.Move => Move(conn, tx, caller, request),
            LibraryActions.Duplicate => Duplicate(conn, tx, caller, request),
            LibraryActions.Delete => Delete(conn, tx, caller, request),
            LibraryActions.Restore => Restore(conn, tx, caller, request),
            LibraryActions.Purge => Purge(conn, tx, caller, request),
            LibraryActions.Import => Import(conn, tx, caller, request),
            LibraryActions.RestoreVersion => RestoreVersion(conn, tx, caller, request),
            _ => Refused(LibraryTexts.UnknownAction),
        };
        if (reply.Ok)
        {
            tx.Commit();
            if (reply.Folder is { Kind: FolderKinds.Shared } shared && request.Action is LibraryActions.CreateFolder or LibraryActions.DeleteFolder)
                AuditFolder(request.Action == LibraryActions.CreateFolder ? AuditEvents.FolderCreated : AuditEvents.FolderDeleted,
                    caller, shared.Id, new { before = beforeFolder == null ? null : Dto(beforeFolder, FolderAccess.Owner), after = shared });
            // Review R14: removing a shared folder for good is recorded too (the reply carries no folder: it is gone).
            else if (purgesFolder && beforeFolder is { Kind: FolderKinds.Shared })
                AuditFolder(AuditEvents.FolderDeleted, caller, beforeFolder.Id,
                    new { before = Dto(beforeFolder, FolderAccess.Owner), after = (FolderDto?)null, permanent = true });
        }
        else tx.Rollback();
        return reply;
    }

    /// <summary>Removes for good what has been in Recently deleted longer than 30 days; returns how many items went.</summary>
    public int PurgeExpired()
    {
        if (!_store.Exists) return 0;
        var cutoff = TeamStore.Iso(_store.Now() - DeletedKeptFor);
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        var purged = 0;

        var queryIds = Ids(conn, tx, "SELECT id FROM queries WHERE deleted_utc IS NOT NULL AND deleted_utc <= $c", ("$c", cutoff));
        foreach (var id in queryIds) DeleteQueryRow(conn, tx, id);
        purged += queryIds.Count;

        var folderIds = Ids(conn, tx, "SELECT id FROM folders WHERE deleted_utc IS NOT NULL AND deleted_utc <= $c", ("$c", cutoff));
        foreach (var id in folderIds)
        {
            if (Scalar(conn, tx, "SELECT COUNT(*) FROM folders WHERE id = $id", ("$id", id)) == 0) continue;   // gone with its parent
            purged += DeleteFolderTree(conn, tx, id);
        }
        tx.Commit();
        return purged;
    }

    /// <summary>
    /// Account deletion (data-model §1.3): the private library goes to <paramref name="toUserId"/> as a folder "From {username}"
    /// in their My queries, or, with no recipient, is deleted.
    /// </summary>
    public void TransferOrDeletePrivate(string fromUserId, string? toUserId)
    {
        if (!_store.Exists) return;
        using var conn = _store.Open();
        using var tx = conn.BeginTransaction();
        // Review R37: one root, or the other went to the recipient as a second "My queries" or stayed with the tombstone.
        MergeExtraRoots(conn, tx, fromUserId);
        var root = RootOf(conn, tx, fromUserId);
        if (root != null)
        {
            if (string.IsNullOrEmpty(toUserId))
            {
                DeleteFolderTree(conn, tx, root);
            }
            else
            {
                var target = EnsureRoot(conn, toUserId, tx);
                var username = (string?)ScalarText(conn, tx, "SELECT username FROM users WHERE id = $u", ("$u", fromUserId)) ?? "a deleted account";
                var name = UniqueFolderName(conn, tx, target, "From " + username);
                Exec(conn, tx, "UPDATE folders SET parent_id = $p, name = $n, row_version = row_version + 1 WHERE id = $id",
                    ("$p", target), ("$n", name), ("$id", root));
                Exec(conn, tx, "UPDATE folders SET owner_user_id = $to WHERE owner_user_id = $from AND kind = 'private'",
                    ("$to", toUserId), ("$from", fromUserId));
            }
        }
        tx.Commit();
    }

    // ---------------------------------------------------------------------------------------------- folder actions

    private LibraryActionResponse CreateFolder(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        if (r.Shared)
        {
            if (!_isTeamOn() || !HasPermission(conn, tx, caller.UserId, TeamPermissions.FoldersShare)) return Refused(LibraryTexts.ShareNeeded);
            if (!string.IsNullOrEmpty(r.FolderId)) return Refused("A shared folder starts at the root. Subfolders inherit their parent's access.");
            var sharedName = r.Name?.Trim() ?? string.Empty;
            if (sharedName.Length is < 1 or > 100) return Refused(LibraryTexts.FolderNameRule);
            if (SiblingNameTaken(conn, tx, null, sharedName, null)) return Refused(LibraryTexts.FolderNameTaken);
            var sharedId = Guid.NewGuid().ToString("N");
            Exec(conn, tx, "INSERT INTO folders (id,parent_id,kind,owner_user_id,name,created_utc) VALUES ($id,NULL,'shared',$u,$n,$t)",
                ("$id", sharedId), ("$u", caller.UserId), ("$n", sharedName), ("$t", Now()));
            return Done(conn, tx, caller, folderId: sharedId);
        }
        var parent = string.IsNullOrEmpty(r.FolderId) ? EnsureRoot(conn, caller.UserId, tx) : r.FolderId!;
        var parentFolder = OwnFolder(conn, tx, caller, parent);
        if (parentFolder == null) return NotFound();
        var name = r.Name?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 100) return Refused(LibraryTexts.FolderNameRule);
        if (SiblingNameTaken(conn, tx, parent, name, exceptId: null)) return Refused(LibraryTexts.FolderNameTaken);

        var id = Guid.NewGuid().ToString("N");
        Exec(conn, tx, "INSERT INTO folders (id, parent_id, kind, owner_user_id, name, created_utc) VALUES ($id, $p, $k, $o, $n, $t)",
            ("$id", id), ("$p", parent), ("$k", parentFolder.Kind), ("$o", parentFolder.Owner), ("$n", name), ("$t", Now()));
        return Done(conn, tx, caller, folderId: id);
    }

    private LibraryActionResponse RenameFolder(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var folder = OwnFolder(conn, tx, caller, r.FolderId);
        if (folder == null) return NotFound();
        if (folder.ParentId == null && folder.Kind == FolderKinds.Private) return Refused(LibraryTexts.RootFixed);
        var name = r.Name?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 100) return Refused(LibraryTexts.FolderNameRule);
        if (SiblingNameTaken(conn, tx, folder.ParentId, name, folder.Id)) return Refused(LibraryTexts.FolderNameTaken);
        Exec(conn, tx, "UPDATE folders SET name = $n, row_version = row_version + 1 WHERE id = $id", ("$n", name), ("$id", folder.Id));
        return Done(conn, tx, caller, folderId: folder.Id);
    }

    private LibraryActionResponse MoveFolder(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var folder = OwnFolder(conn, tx, caller, r.FolderId);
        if (folder == null) return NotFound();
        if (folder.ParentId == null) return Refused(folder.Kind == FolderKinds.Shared ? "A shared root can't move. Move a subfolder or a query instead." : LibraryTexts.RootFixed);
        var target = OwnFolder(conn, tx, caller, r.TargetFolderId);
        if (target == null) return NotFound();
        if (target.Kind != folder.Kind) return Refused(LibraryTexts.FolderKindMove);
        if (target.Id == folder.Id || IsBelow(conn, tx, target.Id, folder.Id)) return Refused(LibraryTexts.MoveIntoItself);
        if (SiblingNameTaken(conn, tx, target.Id, folder.Name, folder.Id)) return Refused(LibraryTexts.FolderNameTaken);
        Exec(conn, tx, "UPDATE folders SET parent_id = $p, row_version = row_version + 1 WHERE id = $id", ("$p", target.Id), ("$id", folder.Id));
        foreach (var id in Subtree(conn, tx, folder.Id))
            Exec(conn, tx, "UPDATE folders SET owner_user_id = $u WHERE id = $id", ("$u", target.Owner), ("$id", id));
        return Done(conn, tx, caller, folderId: folder.Id);
    }

    private LibraryActionResponse DeleteFolder(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var folder = OwnFolder(conn, tx, caller, r.FolderId);
        if (folder == null) return NotFound();
        if (folder.ParentId == null && folder.Kind == FolderKinds.Private) return Refused(LibraryTexts.RootFixed);
        var now = Now();
        foreach (var id in Subtree(conn, tx, folder.Id))
        {
            Exec(conn, tx, "UPDATE folders SET deleted_utc = $t WHERE id = $id AND deleted_utc IS NULL", ("$t", now), ("$id", id));
            Exec(conn, tx, "UPDATE queries SET deleted_utc = $t WHERE folder_id = $id AND deleted_utc IS NULL", ("$t", now), ("$id", id));
        }
        return Done(conn, tx, caller, folderId: folder.Id);
    }

    // ----------------------------------------------------------------------------------------------- query actions

    private LibraryActionResponse SaveAs(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, string? folderId, string? name,
        string? description, string? sql, string? connectionRef, string? database, string? kind)
    {
        var folder = string.IsNullOrEmpty(folderId) ? EnsureRoot(conn, caller.UserId, tx) : folderId!;
        if (!OwnsFolder(conn, tx, caller, folder)) return NotFound();
        var problem = CheckName(name) ?? CheckDescription(description) ?? CheckText(sql);
        if (problem != null) return Refused(problem);

        var id = Guid.NewGuid().ToString("N");
        var now = Now();
        Exec(conn, tx,
            "INSERT INTO queries (id, folder_id, name, description, sql_text, kind, connection_ref, database_name, version, created_utc, created_by, modified_utc, modified_by) " +
            "VALUES ($id, $f, $n, $d, $s, $k, $c, $db, 1, $t, $u, $t, $u)",
            ("$id", id), ("$f", folder), ("$n", name!.Trim()), ("$d", NullIfEmpty(description)), ("$s", sql), ("$k", KindOrDefault(kind)),
            ("$c", NullIfEmpty(connectionRef)), ("$db", NullIfEmpty(database)), ("$t", now), ("$u", caller.UserId));
        return Done(conn, tx, caller, queryId: id);
    }

    private LibraryActionResponse Save(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var row = OwnQuery(conn, tx, caller, r.QueryId, includeDeleted: false);
        if (row == null)
            return new LibraryActionResponse { Ok = false, Status = LibraryStatuses.NotFound, Message = QueryNotFoundText(conn, tx, caller, r.QueryId) };
        var problem = CheckText(r.SqlText) ?? (r.Name == null ? null : CheckName(r.Name)) ?? CheckDescription(r.Description);
        if (problem != null) return Refused(problem);
        // UI test 2026-12-29, LQ-10: a save that changes nothing is not a version and no conflict, whatever version it started
        // from. Ctrl+S on unchanged text pushed real versions out of the 100 that are kept.
        if (ChangesNothing(row, r)) return Done(conn, tx, caller, queryId: row.Id);
        if (!r.Force && r.BaseVersion != row.Version)
            return new LibraryActionResponse { Ok = false, Status = LibraryStatuses.Conflict, CurrentVersion = row.Version,
                Message = $"This query was saved elsewhere (version {row.Version}) after you opened version {r.BaseVersion}." };

        return SaveNewVersion(conn, tx, caller, row, r.SqlText!, r.Name?.Trim(), r.Description, r.ConnectionRef, r.Database, r.Kind);
    }

    /// <summary>
    /// UI test 2026-12-29, LQ-12: why a query cannot be opened or saved to. That it was deleted, and what to restore, is for those
    /// Recently deleted would show it to (<see cref="Deleted"/>: write access, 30 days); anyone else gets the one sentence for both.
    /// </summary>
    private string QueryNotFoundText(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, string? queryId)
    {
        var row = OwnQuery(conn, tx, caller, queryId, includeDeleted: true);
        if (row == null) return LibraryTexts.NotFound;
        var cutoff = _store.Now() - DeletedKeptFor;
        if (row.DeletedUtc <= cutoff) return LibraryTexts.NotFound;
        FolderRow? top = null;
        var seen = new HashSet<string>();
        for (var folder = FindFolder(conn, tx, row.FolderId); folder != null && seen.Add(folder.Id); folder = FindFolder(conn, tx, folder.ParentId))
        {
            if (folder.DeletedUtc == null) continue;
            if (folder.DeletedUtc <= cutoff) return LibraryTexts.NotFound;
            top = folder;
        }
        return top != null ? string.Format(CultureInfo.InvariantCulture, LibraryTexts.DeletedWithFolder, top.Name)
            : row.DeletedUtc != null ? LibraryTexts.Deleted : LibraryTexts.NotFound;
    }

    /// <summary>Everything the save sends is what the query already holds, line ends aside (the browser sends LF); a field it leaves
    /// out keeps its value.</summary>
    private static bool ChangesNothing(QueryRow row, LibraryActionRequest r) =>
        SavedQueryText.SameText(r.SqlText!, row.SqlText)
        && (r.Name == null || r.Name.Trim() == row.Name)
        && (r.Description == null || NullIfEmpty(r.Description) == row.Description)
        && (NullIfEmpty(r.ConnectionRef) ?? row.ConnectionRef) == row.ConnectionRef
        && (NullIfEmpty(r.Database) ?? row.Database) == row.Database
        && (r.Kind == null || KindOrDefault(r.Kind) == row.Kind);

    private LibraryActionResponse RestoreVersion(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var row = OwnQuery(conn, tx, caller, r.QueryId, includeDeleted: false);
        if (row == null) return NotFound();
        if (r.Version == row.Version) return Done(conn, tx, caller, queryId: row.Id);
        var text = ScalarText(conn, tx, "SELECT sql_text FROM query_versions WHERE query_id = $id AND version = $v", ("$id", row.Id), ("$v", r.Version));
        if (text == null) return new LibraryActionResponse { Ok = false, Status = LibraryStatuses.NotFound, Message = LibraryTexts.VersionNotFound };
        return SaveNewVersion(conn, tx, caller, row, text, null, null, null, null, null);
    }

    private LibraryActionResponse SaveNewVersion(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, QueryRow row, string sql,
        string? name, string? description, string? connectionRef, string? database, string? kind)
    {
        // The text as it stood becomes a version; the newest is always the query itself.
        Exec(conn, tx,
            "INSERT OR REPLACE INTO query_versions (query_id, version, name, sql_text, saved_utc, saved_by) VALUES ($id, $v, $n, $s, $t, $u)",
            ("$id", row.Id), ("$v", row.Version), ("$n", row.Name), ("$s", row.SqlText), ("$t", TeamStore.Iso(row.ModifiedUtc)), ("$u", row.ModifiedBy));
        var next = row.Version + 1;
        Exec(conn, tx,
            "UPDATE queries SET sql_text = $s, name = COALESCE($n, name), description = CASE WHEN $dset THEN $d ELSE description END, " +
            "connection_ref = COALESCE($c, connection_ref), database_name = COALESCE($db, database_name), kind = COALESCE($k, kind), " +
            "version = $v, modified_utc = $t, modified_by = $u WHERE id = $id",
            ("$s", sql), ("$n", string.IsNullOrEmpty(name) ? null : name), ("$dset", description != null ? 1 : 0), ("$d", NullIfEmpty(description)),
            ("$c", NullIfEmpty(connectionRef)), ("$db", NullIfEmpty(database)), ("$k", kind == null ? null : KindOrDefault(kind)),
            ("$v", next), ("$t", Now()), ("$u", caller.UserId), ("$id", row.Id));
        // The last 100 versions, the newest (the query itself) included.
        Exec(conn, tx, "DELETE FROM query_versions WHERE query_id = $id AND version <= $cut", ("$id", row.Id), ("$cut", next - MaxVersions));
        return Done(conn, tx, caller, queryId: row.Id);
    }

    private LibraryActionResponse Rename(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var row = OwnQuery(conn, tx, caller, r.QueryId, includeDeleted: false);
        if (row == null) return NotFound();
        if (CheckName(r.Name) is { } problem) return Refused(problem);
        // UI test 2026-12-29, LQ-16: modified_by and modified_utc say who wrote the text and when, and the next save keeps them
        // with the version; a rename changes no text.
        Exec(conn, tx, "UPDATE queries SET name = $n WHERE id = $id", ("$n", r.Name!.Trim()), ("$id", row.Id));
        return Done(conn, tx, caller, queryId: row.Id);
    }

    private LibraryActionResponse Move(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var row = OwnQuery(conn, tx, caller, r.QueryId, includeDeleted: false);
        if (row == null) return NotFound();
        var target = OwnFolder(conn, tx, caller, r.TargetFolderId);
        if (target == null) return NotFound();
        Exec(conn, tx, "UPDATE queries SET folder_id = $f WHERE id = $id", ("$f", target.Id), ("$id", row.Id));
        return Done(conn, tx, caller, queryId: row.Id);
    }

    private LibraryActionResponse Duplicate(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var row = FindQuery(conn, r.QueryId, includeDeleted: false, tx);
        if (row == null || !CanRead(conn, caller, null, row, out var access, tx)) return NotFound();
        var name = string.IsNullOrWhiteSpace(r.Name) ? SavedQueryText.CopyName(row.Name) : r.Name!;
        if (name.Length > 200) name = name[..200];
        var target = r.TargetFolderId ?? (access == FolderAccess.View ? EnsureRoot(conn, caller.UserId, tx) : row.FolderId);
        return SaveAs(conn, tx, caller, target, name, row.Description, row.SqlText, row.ConnectionRef, row.Database, row.Kind);
    }

    private LibraryActionResponse Delete(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var row = OwnQuery(conn, tx, caller, r.QueryId, includeDeleted: false);
        if (row == null) return NotFound();
        Exec(conn, tx, "UPDATE queries SET deleted_utc = $t WHERE id = $id", ("$t", Now()), ("$id", row.Id));
        return Done(conn, tx, caller, queryId: row.Id);
    }

    private LibraryActionResponse Restore(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        if (!string.IsNullOrEmpty(r.QueryId))
        {
            var row = OwnQuery(conn, tx, caller, r.QueryId, includeDeleted: true);
            if (row == null || row.DeletedUtc == null || row.DeletedUtc <= _store.Now() - DeletedKeptFor) return NotFound();
            // A query whose folder is gone comes back in My queries.
            var folderDeleted = ScalarText(conn, tx, "SELECT deleted_utc FROM folders WHERE id = $f", ("$f", row.FolderId)) != null;
            if (folderDeleted && FindFolder(conn, tx, row.FolderId)?.Kind == FolderKinds.Shared) return NotFound();
            var folder = folderDeleted ? EnsureRoot(conn, caller.UserId, tx) : row.FolderId;
            Exec(conn, tx, "UPDATE queries SET deleted_utc = NULL, folder_id = $f WHERE id = $id", ("$f", folder), ("$id", row.Id));
            return Done(conn, tx, caller, queryId: row.Id);
        }

        var deleted = OwnFolder(conn, tx, caller, r.FolderId, includeDeleted: true);
        if (deleted == null || deleted.DeletedUtc == null || deleted.DeletedUtc <= _store.Now() - DeletedKeptFor) return NotFound();
        if (deleted.Kind == FolderKinds.Shared && deleted.ParentId != null &&
            FindFolder(conn, tx, deleted.ParentId)?.DeletedUtc != null) return NotFound();
        var stamp = TeamStore.Iso(deleted.DeletedUtc.Value);
        foreach (var id in Subtree(conn, tx, deleted.Id))
        {
            // What was deleted with the folder comes back with it; what was deleted before stays in Recently deleted.
            Exec(conn, tx, "UPDATE folders SET deleted_utc = NULL WHERE id = $id AND deleted_utc = $s", ("$id", id), ("$s", stamp));
            Exec(conn, tx, "UPDATE queries SET deleted_utc = NULL WHERE folder_id = $id AND deleted_utc = $s", ("$id", id), ("$s", stamp));
        }
        var parentDeleted = deleted.ParentId == null ||
            ScalarText(conn, tx, "SELECT deleted_utc FROM folders WHERE id = $p", ("$p", deleted.ParentId)) != null;
        if (parentDeleted && deleted.ParentId != null)
        {
            var root = EnsureRoot(conn, caller.UserId, tx);
            var name = UniqueFolderName(conn, tx, root, deleted.Name);
            Exec(conn, tx, "UPDATE folders SET parent_id = $p, name = $n WHERE id = $id", ("$p", root), ("$n", name), ("$id", deleted.Id));
        }
        else if (deleted.ParentId != null && SiblingNameTaken(conn, tx, deleted.ParentId, deleted.Name, deleted.Id))
        {
            Exec(conn, tx, "UPDATE folders SET name = $n WHERE id = $id", ("$n", UniqueFolderName(conn, tx, deleted.ParentId, deleted.Name)), ("$id", deleted.Id));
        }
        else if (deleted.Kind == FolderKinds.Shared && deleted.ParentId == null && SiblingNameTaken(conn, tx, null, deleted.Name, deleted.Id))
        {
            Exec(conn, tx, "UPDATE folders SET name=$n WHERE id=$id", ("$n", UniqueFolderName(conn, tx, null, deleted.Name)), ("$id", deleted.Id));
        }
        return Done(conn, tx, caller, folderId: deleted.Id);
    }

    private LibraryActionResponse Purge(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        if (!string.IsNullOrEmpty(r.QueryId))
        {
            var row = OwnQuery(conn, tx, caller, r.QueryId, includeDeleted: true);
            if (row == null) return NotFound();
            if (row.DeletedUtc == null) return Refused(LibraryTexts.NotDeleted);
            DeleteQueryRow(conn, tx, row.Id);
            return new LibraryActionResponse { Ok = true, Status = LibraryStatuses.Ok };
        }

        var folder = OwnFolder(conn, tx, caller, r.FolderId, includeDeleted: true);
        if (folder == null) return NotFound();
        if (folder.DeletedUtc == null) return Refused(LibraryTexts.NotDeleted);
        // Review R14 (data-model §1.8, FR-039): an edit grant recycles and restores. Removing a shared folder for good, with
        // its queries, their versions and (for a root) its grants, is for the root's owner and administrators.
        if (folder.Kind == FolderKinds.Shared && AccessFor(conn, caller, folder, tx) is not (FolderAccess.Owner or FolderAccess.Admin))
            return Refused(LibraryTexts.SharedPurgeNeeded);
        DeleteFolderTree(conn, tx, folder.Id);
        return new LibraryActionResponse { Ok = true, Status = LibraryStatuses.Ok };
    }

    private LibraryActionResponse Import(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest r)
    {
        var folder = string.IsNullOrEmpty(r.FolderId) ? EnsureRoot(conn, caller.UserId, tx) : r.FolderId!;
        if (!OwnsFolder(conn, tx, caller, folder)) return NotFound();

        var imported = 0;
        var skipped = new List<string>();
        foreach (var file in r.Files ?? Array.Empty<ImportFileDto>())
        {
            var fileName = string.IsNullOrWhiteSpace(file.Name) ? "query.sql" : file.Name;
            if (CheckText(file.Content) is not null)
            {
                skipped.Add($"{fileName} (over 10 MB)");
                continue;
            }
            var baseName = Path.GetFileNameWithoutExtension(fileName).Trim();
            if (baseName.Length == 0) baseName = "Imported query";
            if (baseName.Length > 190) baseName = baseName[..190];
            var name = UniqueQueryName(conn, tx, folder, baseName);
            var result = SaveAs(conn, tx, caller, folder, name, null, file.Content, null, null, null);
            if (result.Ok) imported++;
            else skipped.Add($"{fileName} ({result.Message?.TrimEnd('.')})");
        }
        return new LibraryActionResponse { Ok = true, Status = LibraryStatuses.Ok, Imported = imported, Skipped = skipped.ToArray() };
    }

    // ========================================================================================================= helpers

    private const string HeaderSelect =
        "SELECT q.id, q.folder_id, q.name, q.description, q.connection_ref, q.database_name, q.kind, q.modified_utc, " +
        "COALESCE(u.display_name, q.modified_by), q.version, q.deleted_utc";

    private List<QueryHeaderDto> ReadHeaders(SqliteConnection conn, string callerId, string where, SqliteTransaction? tx,
        params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = HeaderSelect + " FROM queries q JOIN folders f ON f.id = q.folder_id LEFT JOIN users u ON u.id = q.modified_by WHERE " +
                          where + " ORDER BY q.name COLLATE NOCASE";
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var list = new List<QueryHeaderDto>();
        using (var reader = cmd.ExecuteReader())
            while (reader.Read()) list.Add(ReadHeader(reader));
        SetConnectionAccess(list, conn, tx, callerId);
        return list;
    }

    private void SetConnectionAccess(List<QueryHeaderDto> headers, SqliteConnection conn, SqliteTransaction? tx, string callerId)
    {
        IReadOnlyDictionary<string, string>? grants = null;
        foreach (var header in headers)
        {
            var reference = LibraryConnectionRefs.Normalize(header.ConnectionRef);
            if (reference != null && reference.StartsWith(LibraryConnectionRefs.Shared, StringComparison.Ordinal))
            {
                grants ??= _isTeamOn() ? SharedConnectionStore.LevelsFor(conn, tx, callerId) : new Dictionary<string, string>();
                header.ConnectionUsable = grants.ContainsKey(reference[LibraryConnectionRefs.Shared.Length..]);
            }
            else
            {
                // The browser resolves a personal link in the current account's saved connections.
                header.ConnectionUsable = reference == null || reference.StartsWith(LibraryConnectionRefs.Personal, StringComparison.Ordinal);
            }
        }
    }

    private static QueryHeaderDto ReadHeader(SqliteDataReader reader)
    {
        var connectionRef = reader.IsDBNull(4) ? null : reader.GetString(4);
        return new QueryHeaderDto
        {
            Id = reader.GetString(0),
            FolderId = reader.GetString(1),
            Name = reader.GetString(2),
            Description = reader.IsDBNull(3) ? null : reader.GetString(3),
            ConnectionRef = connectionRef,
            Database = reader.IsDBNull(5) ? null : reader.GetString(5),
            Kind = reader.GetString(6),
            ModifiedUtc = TeamStore.ParseIso(reader.GetValue(7)) ?? DateTimeOffset.MinValue,
            ModifiedBy = reader.IsDBNull(8) ? null : reader.GetString(8),
            Version = reader.GetInt32(9),
            DeletedUtc = TeamStore.ParseIso(reader.GetValue(10)),
        };
    }

    private static QueryDto ToQuery(QueryHeaderDto h, string sql) => new()
    {
        Id = h.Id, FolderId = h.FolderId, Name = h.Name, Description = h.Description, ConnectionRef = h.ConnectionRef,
        Database = h.Database, Kind = h.Kind, ModifiedUtc = h.ModifiedUtc, ModifiedBy = h.ModifiedBy, Version = h.Version,
        ConnectionUsable = h.ConnectionUsable, SqlText = sql, DeletedUtc = h.DeletedUtc,
    };

    private sealed record FolderRow(string Id, string? ParentId, string Kind, string Owner, string Name, DateTimeOffset? DeletedUtc);

    private sealed record QueryRow(string Id, string FolderId, string Owner, string Name, string? Description, string SqlText, string Kind,
        string? ConnectionRef, string? Database, int Version, DateTimeOffset ModifiedUtc, string? ModifiedBy, DateTimeOffset? DeletedUtc);

    private static List<FolderRow> ReadFolders(SqliteConnection conn, string where, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT f.id, f.parent_id, f.kind, f.owner_user_id, f.name, f.deleted_utc FROM folders f WHERE " + where +
                          " ORDER BY f.name COLLATE NOCASE";
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var list = new List<FolderRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            list.Add(new FolderRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), TeamStore.ParseIso(reader.GetValue(5))));
        }
        return list;
    }

    private static FolderDto Dto(FolderRow f, FolderAccess access) => new()
    {
        Id = f.Id,
        ParentId = f.ParentId,
        Name = f.Name,
        Kind = f.Kind,
        OwnerUserId = f.Owner,
        Access = access switch
        {
            FolderAccess.Review => FolderAccessLevels.Review,
            FolderAccess.View => FolderAccessLevels.View,
            FolderAccess.Edit => FolderAccessLevels.Edit,
            _ => FolderAccessLevels.Owner,
        },
        DeletedUtc = f.DeletedUtc,
    };

    private static QueryRow? FindQuery(SqliteConnection conn, string? queryId, bool includeDeleted, SqliteTransaction? tx = null)
    {
        if (string.IsNullOrEmpty(queryId)) return null;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT q.id, q.folder_id, f.owner_user_id, q.name, q.description, q.sql_text, q.kind, q.connection_ref, q.database_name, " +
            "q.version, q.modified_utc, q.modified_by, q.deleted_utc, f.kind FROM queries q JOIN folders f ON f.id = q.folder_id WHERE q.id = $id";
        cmd.Parameters.AddWithValue("$id", queryId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var row = new QueryRow(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5), reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7), reader.IsDBNull(8) ? null : reader.GetString(8), reader.GetInt32(9),
            TeamStore.ParseIso(reader.GetValue(10)) ?? DateTimeOffset.MinValue, reader.IsDBNull(11) ? null : reader.GetString(11),
            TeamStore.ParseIso(reader.GetValue(12)));
        reader.Close();
        return !includeDeleted && (row.DeletedUtc != null || FindFolder(conn, tx, row.FolderId)?.DeletedUtc != null) ? null : row;
    }

    private QueryRow? OwnQuery(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, string? queryId, bool includeDeleted)
    {
        var row = FindQuery(conn, queryId, includeDeleted, tx);
        var folder = row == null ? null : FindFolder(conn, tx, row.FolderId);
        return folder != null && Writable(AccessFor(conn, caller, folder, tx)) ? row : null;
    }

    private FolderRow? OwnFolder(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, string? folderId, bool includeDeleted = false)
    {
        var row = FindFolder(conn, tx, folderId);
        if (row == null || !Writable(AccessFor(conn, caller, row, tx))) return null;
        return !includeDeleted && row.DeletedUtc != null ? null : row;
    }

    private static FolderRow? FindFolder(SqliteConnection conn, SqliteTransaction? tx, string? folderId)
    {
        if (string.IsNullOrEmpty(folderId)) return null;
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, parent_id, kind, owner_user_id, name, deleted_utc FROM folders WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", folderId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var row = new FolderRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4), TeamStore.ParseIso(reader.GetValue(5)));
        return row;
    }

    private bool OwnsFolder(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, string folderId) =>
        OwnFolder(conn, tx, caller, folderId) != null;

    /// <summary>Whose library a read is about, and how the caller may see it; false with the refusal when they may not.</summary>
    private bool ResolveReader(LibraryCaller caller, string? forUserId, out string owner, out FolderAccess access, out LibraryResponse? refusal)
    {
        refusal = null;
        if (string.IsNullOrEmpty(forUserId) || forUserId == caller.UserId)
        {
            owner = caller.UserId;
            access = FolderAccess.Owner;
            return true;
        }
        owner = forUserId!;
        access = caller.CanReview ? FolderAccess.Review : FolderAccess.None;
        if (access == FolderAccess.None) refusal = new LibraryResponse { Ok = false, Message = LibraryTexts.ReviewNeeded };
        return access != FolderAccess.None;
    }

    private bool CanRead(SqliteConnection conn, LibraryCaller caller, string? forUserId, QueryRow query, out FolderAccess access, SqliteTransaction? tx = null)
    {
        access = FolderAccess.None;
        var folder = FindFolder(conn, tx, query.FolderId);
        if (folder == null) return false;
        if (folder.Kind == FolderKinds.Shared)
        {
            if (string.IsNullOrEmpty(forUserId) || forUserId == caller.UserId) access = AccessFor(conn, caller, folder, tx);
        }
        else if (folder.Owner == caller.UserId && (string.IsNullOrEmpty(forUserId) || forUserId == caller.UserId)) access = FolderAccess.Owner;
        else if (caller.CanReview && forUserId == folder.Owner) access = FolderAccess.Review;
        return access != FolderAccess.None;
    }

    /// <summary>What makes a row the user's private root ("My queries").</summary>
    private const string RootWhere = "owner_user_id = $u AND kind = 'private' AND parent_id IS NULL AND deleted_utc IS NULL";

    private string EnsureRoot(SqliteConnection conn, string userId, SqliteTransaction? tx = null)
    {
        var existing = RootOf(conn, tx, userId);
        if (existing != null) return existing;
        // Review R37: the tree read comes here without a transaction, and two first reads of a library at once (the bridge
        // answers requests concurrently) each found no root and each made one; the second could never be removed. The
        // insert decides again under SQLite's write lock, so one of them makes the root and the other reads it.
        var id = Guid.NewGuid().ToString("N");
        Exec(conn, tx, "INSERT INTO folders (id, parent_id, kind, owner_user_id, name, created_utc) " +
                       "SELECT $id, NULL, 'private', $u, $n, $t WHERE NOT EXISTS (SELECT 1 FROM folders WHERE " + RootWhere + ")",
            ("$id", id), ("$u", userId), ("$n", RootName), ("$t", Now()));
        return RootOf(conn, tx, userId) ?? id;
    }

    // Two racing roots can carry the same time; rowid makes "the first" the same row at every call.
    private static string? RootOf(SqliteConnection conn, SqliteTransaction? tx, string userId) =>
        ScalarText(conn, tx, "SELECT id FROM folders WHERE " + RootWhere + " ORDER BY created_utc, rowid LIMIT 1", ("$u", userId));

    /// <summary>
    /// Review R37 (residual): a store written before <see cref="EnsureRoot"/> decided under the write lock can hold two roots
    /// for one user. A later one is folded into the first: its folders and queries move over (a live name that is taken gets
    /// " (2)", recycled items stay recycled) and it is removed. Nothing is written when there is one root.
    /// </summary>
    private static void MergeExtraRoots(SqliteConnection conn, SqliteTransaction tx, string userId)
    {
        var roots = Ids(conn, tx, "SELECT id FROM folders WHERE " + RootWhere + " ORDER BY created_utc, rowid", ("$u", userId));
        if (roots.Count < 2) return;
        var keep = roots[0];
        foreach (var extra in roots.Skip(1))
        {
            foreach (var child in Ids(conn, tx, "SELECT id FROM folders WHERE parent_id = $p", ("$p", extra)))
            {
                var name = ScalarText(conn, tx, "SELECT name FROM folders WHERE id = $id AND deleted_utc IS NULL", ("$id", child));
                if (name != null) name = UniqueFolderName(conn, tx, keep, name);
                Exec(conn, tx, "UPDATE folders SET parent_id = $p, name = COALESCE($n, name), row_version = row_version + 1 WHERE id = $id",
                    ("$p", keep), ("$n", name), ("$id", child));
            }
            foreach (var query in Ids(conn, tx, "SELECT id FROM queries WHERE folder_id = $f", ("$f", extra)))
            {
                var name = ScalarText(conn, tx, "SELECT name FROM queries WHERE id = $id AND deleted_utc IS NULL", ("$id", query));
                if (name != null) name = UniqueQueryName(conn, tx, keep, name);
                Exec(conn, tx, "UPDATE queries SET folder_id = $f, name = COALESCE($n, name) WHERE id = $id", ("$f", keep), ("$n", name), ("$id", query));
            }
            Exec(conn, tx, "DELETE FROM folder_grants WHERE folder_id = $id", ("$id", extra));
            Exec(conn, tx, "DELETE FROM folders WHERE id = $id", ("$id", extra));
        }
    }

    /// <summary>Folds extra roots (<see cref="MergeExtraRoots"/>) after one cheap count, in a transaction of its own.</summary>
    private static void RepairRoots(SqliteConnection conn, string userId)
    {
        if (Scalar(conn, null, "SELECT COUNT(*) FROM folders WHERE " + RootWhere, ("$u", userId)) < 2) return;
        // Immediate: two reads repairing at once wait for each other, and the second finds one root, instead of failing on
        // a snapshot the first made stale.
        using var tx = conn.BeginTransaction(deferred: false);
        MergeExtraRoots(conn, tx, userId);
        tx.Commit();
    }

    private static List<string> Subtree(SqliteConnection conn, SqliteTransaction tx, string folderId)
    {
        var all = new List<string> { folderId };
        for (var i = 0; i < all.Count; i++)
            all.AddRange(Ids(conn, tx, "SELECT id FROM folders WHERE parent_id = $p", ("$p", all[i])));
        return all;
    }

    private static bool IsBelow(SqliteConnection conn, SqliteTransaction tx, string candidate, string ancestor) =>
        Subtree(conn, tx, ancestor).Contains(candidate);

    private static int DeleteFolderTree(SqliteConnection conn, SqliteTransaction tx, string folderId)
    {
        var folders = Subtree(conn, tx, folderId);
        var count = 0;
        foreach (var id in folders)
        {
            foreach (var query in Ids(conn, tx, "SELECT id FROM queries WHERE folder_id = $f", ("$f", id)))
            {
                DeleteQueryRow(conn, tx, query);
                count++;
            }
        }
        for (var i = folders.Count - 1; i >= 0; i--)
        {
            Exec(conn, tx, "DELETE FROM folder_grants WHERE folder_id = $id", ("$id", folders[i]));
            Exec(conn, tx, "DELETE FROM folders WHERE id = $id", ("$id", folders[i]));
            count++;
        }
        return count;
    }

    private static void DeleteQueryRow(SqliteConnection conn, SqliteTransaction tx, string queryId)
    {
        Exec(conn, tx, "DELETE FROM query_versions WHERE query_id = $id", ("$id", queryId));
        Exec(conn, tx, "DELETE FROM queries WHERE id = $id", ("$id", queryId));
    }

    private static bool SiblingNameTaken(SqliteConnection conn, SqliteTransaction tx, string? parentId, string name, string? exceptId)
    {
        var key = name.Trim().ToUpperInvariant();
        return Ids(conn, tx, "SELECT name FROM folders WHERE parent_id IS $p AND deleted_utc IS NULL AND id <> $x" +
                (parentId == null ? " AND kind = 'shared'" : string.Empty),
                ("$p", parentId), ("$x", exceptId ?? string.Empty))
            .Any(n => n.Trim().ToUpperInvariant() == key);
    }

    private static string UniqueFolderName(SqliteConnection conn, SqliteTransaction tx, string? parentId, string name)
    {
        var candidate = name;
        for (var n = 2; SiblingNameTaken(conn, tx, parentId, candidate, null); n++)
        {
            var suffix = $" ({n})";
            candidate = name[..Math.Min(name.Length, 100 - suffix.Length)] + suffix;
        }
        return candidate;
    }

    private static string UniqueQueryName(SqliteConnection conn, SqliteTransaction tx, string folderId, string name)
    {
        var taken = Ids(conn, tx, "SELECT name FROM queries WHERE folder_id = $f AND deleted_utc IS NULL", ("$f", folderId))
            .Select(n => n.ToUpperInvariant()).ToHashSet();
        var candidate = name;
        for (var n = 2; taken.Contains(candidate.ToUpperInvariant()); n++) candidate = $"{name} ({n})";
        return candidate;
    }

    private static string? CheckName(string? name) =>
        name == null || name.Trim().Length is < 1 or > 200 ? LibraryTexts.QueryNameRule : null;

    private static string? CheckDescription(string? description) =>
        description is { Length: > 2000 } ? LibraryTexts.DescriptionRule : null;

    private static string? CheckText(string? sql)
    {
        if (sql == null) return LibraryTexts.TextRequired;
        if (sql.Length > MaxTextLength || Encoding.UTF8.GetByteCount(sql) > MaxTextLength) return LibraryTexts.TooLarge;
        return null;
    }

    /// <summary>The user's words as an FTS5 query: each word a quoted prefix term, all of them required; null when there are none.</summary>
    internal static string? MatchExpression(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var terms = SearchWords(text).Select(word => "\"" + word + "\"*").ToList();
        return terms.Count == 0 ? null : string.Join(" ", terms);
    }

    /// <summary>The words a search looks for: letters, digits and underscores, at most 16 of them.</summary>
    private static List<string> SearchWords(string? text) => Words.Matches(text ?? string.Empty).Select(m => m.Value).Take(16).ToList();

    private LibraryActionResponse Done(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, string? queryId = null, string? folderId = null)
    {
        var reply = new LibraryActionResponse { Ok = true, Status = LibraryStatuses.Ok };
        if (queryId != null) reply.Query = ReadHeaders(conn, caller.UserId, "q.id = $id", tx, ("$id", queryId)).SingleOrDefault();
        if (folderId != null)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT id, parent_id, kind, owner_user_id, name, deleted_utc FROM folders WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", folderId);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                reply.Folder = Dto(new FolderRow(reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2),
                    reader.GetString(3), reader.GetString(4), TeamStore.ParseIso(reader.GetValue(5))), FolderAccess.Owner);
            }
        }
        if (reply.Folder != null && FindFolder(conn, tx, reply.Folder.Id) is { } folder)
            reply.Folder.Access = Dto(folder, AccessFor(conn, caller, folder, tx)).Access;
        return reply;
    }

    private static LibraryActionResponse Refused(string message) => new() { Ok = false, Status = LibraryStatuses.Refused, Message = message };

    private static LibraryActionResponse NotFound() => new() { Ok = false, Status = LibraryStatuses.NotFound, Message = LibraryTexts.NotFound };

    private static LibraryResponse NotFoundRead() => new() { Ok = false, Message = LibraryTexts.NotFound };

    private void AuditReview(string auditEvent, LibraryCaller caller, string target, object? details = null) =>
        _audit.Write(new AuditEvent
        {
            Event = auditEvent,
            Outcome = AuditOutcomes.Succeeded,
            UserId = caller.UserId,
            Target = target,
            Details = details == null ? null : JsonSerializer.Serialize(details),
        });

    private static string? DisplayName(SqliteConnection conn, string? userId) =>
        userId == null ? null : ScalarText(conn, null, "SELECT display_name FROM users WHERE id = $u", ("$u", userId)) ?? userId;

    private string Now() => TeamStore.Iso(_store.Now());

    private static string KindOrDefault(string? kind) => kind is ConnectionKinds.PostgreSql ? ConnectionKinds.PostgreSql : ConnectionKinds.SqlServer;

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static void Exec(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args) =>
        TeamStore.Exec(conn, sql, tx, args);

    private static List<string> Ids(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var list = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(reader.GetString(0));
        return list;
    }

    private static long Scalar(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }

    private static string? ScalarText(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] args)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd.ExecuteScalar() as string;
    }
}
