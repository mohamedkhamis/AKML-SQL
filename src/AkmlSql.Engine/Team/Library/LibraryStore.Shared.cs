using System.Text.Json;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team.Audit;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Library;

public sealed partial class LibraryStore
{
    // Keep the same root-based rule in SQL (trees/search/recycle) and in AccessFor (individual reads and writes).
    private static readonly string SharedManagerWhere = "EXISTS (SELECT 1 FROM user_roles ur JOIN role_permissions rp ON rp.role_id=ur.role_id " +
        "WHERE ur.user_id=$u AND rp.permission IN (" + string.Join(",", TeamPermissions.Administration.Select(p => "'" + p + "'")) + "))";

    private string VisibleWhere(bool reviewing, bool writableShared = false)
    {
        const string own = "(f.kind='private' AND f.owner_user_id=$u)";
        if (reviewing || !_isTeamOn()) return own;
        return "(" + own + " OR (f.kind='shared' AND EXISTS (" +
               "WITH RECURSIVE ancestors(id,parent_id,owner_user_id) AS (" +
               "SELECT f.id,f.parent_id,f.owner_user_id UNION ALL " +
               "SELECT p.id,p.parent_id,p.owner_user_id FROM folders p JOIN ancestors a ON p.id=a.parent_id) " +
               "SELECT 1 FROM ancestors root WHERE root.parent_id IS NULL AND (root.owner_user_id=$u OR " + SharedManagerWhere +
               " OR EXISTS (SELECT 1 FROM folder_grants g WHERE g.folder_id=root.id " + (writableShared ? "AND g.access='edit' " : "") +
               "AND ((g.principal_type='user' AND g.principal_id=$u) OR (g.principal_type='role' " +
               "AND g.principal_id IN (SELECT role_id FROM user_roles WHERE user_id=$u))))))))";
    }

    private FolderAccess AccessFor(SqliteConnection conn, LibraryCaller caller, FolderRow folder, SqliteTransaction? tx = null) =>
        AccessResolver(conn, caller, null, tx)(folder);

    /// <summary>
    /// The caller's access to folders, for one call. Code review of PR #262: Tree and Deleted resolved each shared folder on its
    /// own — a walk to its root and two queries — so a library with 200 shared subfolders ran hundreds of queries. The resolver
    /// finds parents among <paramref name="known"/> (the folders the call already read) before the store, asks once whether the
    /// caller manages shared folders, and reads each root's grants once.
    /// </summary>
    private Func<FolderRow, FolderAccess> AccessResolver(SqliteConnection conn, LibraryCaller caller, IEnumerable<FolderRow>? known,
        SqliteTransaction? tx = null)
    {
        var rows = new Dictionary<string, FolderRow?>(StringComparer.Ordinal);
        foreach (var row in known ?? Array.Empty<FolderRow>()) rows.TryAdd(row.Id, row);
        var byRoot = new Dictionary<string, FolderAccess>(StringComparer.Ordinal);
        bool? manages = null;

        FolderRow? Find(string id)
        {
            if (!rows.TryGetValue(id, out var row)) rows[id] = row = FindFolder(conn, tx, id);
            return row;
        }

        return folder =>
        {
            if (folder.Kind == FolderKinds.Private) return folder.Owner == caller.UserId ? FolderAccess.Owner : FolderAccess.None;
            if (!_isTeamOn()) return FolderAccess.None;
            var root = SharedRoot(folder, Find);
            if (root == null) return FolderAccess.None;
            if (byRoot.TryGetValue(root.Id, out var access)) return access;
            if (root.Owner == caller.UserId) access = FolderAccess.Owner;
            else if (manages ??= ManagesShared(conn, tx, caller.UserId)) access = FolderAccess.Admin;
            else
            {
                var grants = Ids(conn, tx,
                    "SELECT access FROM folder_grants WHERE folder_id=$f AND ((principal_type='user' AND principal_id=$u) " +
                    "OR (principal_type='role' AND principal_id IN (SELECT role_id FROM user_roles WHERE user_id=$u)))",
                    ("$f", root.Id), ("$u", caller.UserId));
                access = grants.Contains(FolderAccessLevels.Edit) ? FolderAccess.Edit : grants.Count > 0 ? FolderAccess.View : FolderAccess.None;
            }
            byRoot[root.Id] = access;
            return access;
        };
    }

    private static FolderRow? SharedRoot(FolderRow folder, Func<string, FolderRow?> find)
    {
        var seen = new HashSet<string>();
        FolderRow? root = folder;
        while (root?.ParentId != null && seen.Add(root.Id)) root = find(root.ParentId);
        return root is { Kind: FolderKinds.Shared, ParentId: null } ? root : null;
    }

    private static bool Writable(FolderAccess access) => access is FolderAccess.Owner or FolderAccess.Admin or FolderAccess.Edit;

    private static bool HasPermission(SqliteConnection conn, SqliteTransaction? tx, string userId, string permission) =>
        Scalar(conn, tx, "SELECT COUNT(*) FROM user_roles ur JOIN role_permissions rp ON rp.role_id=ur.role_id " +
                         "WHERE ur.user_id=$u AND rp.permission=$p", ("$u", userId), ("$p", permission)) > 0;

    private static bool ManagesShared(SqliteConnection conn, SqliteTransaction? tx, string userId) =>
        Scalar(conn, tx, "SELECT CASE WHEN " + SharedManagerWhere + " THEN 1 ELSE 0 END", ("$u", userId)) == 1;

    /// <summary>A shared root's owner needs Directory for grants even after the right to create more roots is removed.</summary>
    public bool OwnsSharedRoot(string userId)
    {
        if (!_isTeamOn() || !_store.Exists) return false;
        using var conn = _store.Open();
        return Scalar(conn, null, "SELECT COUNT(*) FROM folders WHERE kind='shared' AND parent_id IS NULL AND deleted_utc IS NULL AND owner_user_id=$u", ("$u", userId)) > 0;
    }

    private LibraryActionResponse? WriteRefusal(SqliteConnection conn, SqliteTransaction tx, LibraryCaller caller, LibraryActionRequest request)
    {
        if (request.Action == LibraryActions.Duplicate) return null; // may read the source; SaveAs checks the destination
        var folderIds = new[] { request.FolderId, request.TargetFolderId,
            FindQuery(conn, request.QueryId, includeDeleted: true, tx)?.FolderId };
        foreach (var id in folderIds.Where(id => !string.IsNullOrEmpty(id)).Distinct())
        {
            var folder = FindFolder(conn, tx, id);
            if (folder != null && AccessFor(conn, caller, folder, tx) == FolderAccess.View) return Refused(LibraryTexts.ViewOnly);
        }
        return null;
    }

    /// <summary>UI test 2026-12-29, AD-8: who has access is saved whole, from the list that was read.</summary>
    internal const string GrantsConflict =
        "Who has access to this folder was changed after you opened this list, so nothing was saved. " +
        "Load the current list, then make your change again.";

    /// <summary>Spec 048 (T138): read or replace all grants, on a shared root, by its owner or a shared-folder administrator.</summary>
    public FolderGrantsResponse Grants(LibraryCaller caller, FolderGrantsRequest request)
    {
        if (!_isTeamOn()) return new() { Message = "Team mode is off." };
        using var conn = _store.Open();
        // Administration asks for every folder at once: a read that took the write lock made them wait for each other (UI test 2026-12-29, LE-1).
        using var tx = conn.BeginTransaction(deferred: request.Action == "get");
        var root = FindFolder(conn, tx, request.FolderId);
        if (root is not { Kind: FolderKinds.Shared, ParentId: null, DeletedUtc: null }) return new() { Message = LibraryTexts.NotFound };
        if (root.Owner != caller.UserId && !ManagesShared(conn, tx, caller.UserId))
            return new() { Message = AccessFor(conn, caller, root, tx) == FolderAccess.None ? LibraryTexts.NotFound : LibraryTexts.GrantsNeeded };
        // Review R34: a grant whose account is deleted or whose role is gone is not listed. The rows go with their principal
        // now; a store may still hold some from before. The next save removes them, and its audit record shows them.
        var stored = ReadGrants(conn, tx, root.Id, liveOnly: true);
        if (request.Action == "get") return new() { Ok = true, Grants = stored, GrantsVersion = GrantList.Version(stored) };
        if (request.Action != "set") return new() { Message = "Unknown folder grants action." };
        var before = ReadGrants(conn, tx, root.Id);
        var grants = request.Grants ?? Array.Empty<FolderGrantDto>();
        // UI test 2026-12-29, AD-8: a dialog opened before someone else's change would undo it.
        if (GrantList.ChangedSince(request.GrantsVersion, GrantList.Version(stored), GrantList.Version(grants.Where(g => g != null))))
            return new() { Conflict = true, Message = GrantsConflict };
        var seen = new HashSet<(string, string)>();
        foreach (var grant in grants)
        {
            if (grant == null || grant.PrincipalType is not (PrincipalTypes.User or PrincipalTypes.Role) ||
                grant.Access is not (FolderAccessLevels.View or FolderAccessLevels.Edit) || !seen.Add((grant.PrincipalType, grant.PrincipalId)))
                return new() { Message = "Choose each role or user once, with view or edit access." };
            var exists = grant.PrincipalType == PrincipalTypes.User
                ? Scalar(conn, tx, "SELECT COUNT(*) FROM users WHERE id=$id AND status <> 'deleted'", ("$id", grant.PrincipalId))
                : Scalar(conn, tx, "SELECT COUNT(*) FROM roles WHERE id=$id", ("$id", grant.PrincipalId));
            if (exists == 0) return new() { Message = "A selected role or user no longer exists. Refresh the list and try again." };
        }
        Exec(conn, tx, "DELETE FROM folder_grants WHERE folder_id=$f", ("$f", root.Id));
        foreach (var grant in grants)
            Exec(conn, tx, "INSERT INTO folder_grants (folder_id,principal_type,principal_id,access) VALUES ($f,$t,$id,$a)",
                ("$f", root.Id), ("$t", grant.PrincipalType), ("$id", grant.PrincipalId), ("$a", grant.Access));
        Exec(conn, tx, "UPDATE folders SET row_version=row_version+1 WHERE id=$id", ("$id", root.Id));
        tx.Commit();
        AuditFolder(AuditEvents.FolderGrantsChanged, caller, root.Id, new { before, after = grants });
        return new() { Ok = true, Grants = grants, GrantsVersion = GrantList.Version(grants) };
    }

    /// <summary>The folder's stored grants; <paramref name="liveOnly"/> leaves out those of a deleted account or a role that is gone (the rule <c>set</c> validates by).</summary>
    private static FolderGrantDto[] ReadGrants(SqliteConnection conn, SqliteTransaction tx, string folderId, bool liveOnly = false)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT g.principal_type,g.principal_id,g.access FROM folder_grants g WHERE g.folder_id=$f " +
            (liveOnly
                ? "AND ((g.principal_type='user' AND EXISTS (SELECT 1 FROM users u WHERE u.id=g.principal_id AND u.status <> 'deleted')) " +
                  "OR (g.principal_type='role' AND EXISTS (SELECT 1 FROM roles r WHERE r.id=g.principal_id))) "
                : string.Empty) +
            "ORDER BY g.principal_type,g.principal_id";
        cmd.Parameters.AddWithValue("$f", folderId);
        using var reader = cmd.ExecuteReader();
        var grants = new List<FolderGrantDto>();
        while (reader.Read()) grants.Add(new() { PrincipalType = reader.GetString(0), PrincipalId = reader.GetString(1), Access = reader.GetString(2) });
        return grants.ToArray();
    }

    /// <summary>Account deletion preserves all shared content, including recycled folders and grants.</summary>
    public void TransferSharedOwnership(string fromUserId, string toUserId)
    {
        if (!_store.Exists) return;
        using var conn = _store.Open();
        Exec(conn, null, "UPDATE folders SET owner_user_id=$to,row_version=row_version+1 WHERE kind='shared' AND owner_user_id=$from",
            ("$to", toUserId), ("$from", fromUserId));
    }

    private void AuditFolder(string name, LibraryCaller caller, string folderId, object details) =>
        _audit.Write(new AuditEvent { Event = name, UserId = caller.UserId, Outcome = AuditOutcomes.Succeeded,
            Target = "folder:" + folderId, Details = JsonSerializer.Serialize(details) });
}
