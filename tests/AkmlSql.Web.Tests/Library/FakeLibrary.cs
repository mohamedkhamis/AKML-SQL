using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Web.Services;

namespace AkmlSql.Web.Tests.Library;

/// <summary>
/// Spec 048 (T076): an in-memory saved-queries library for the page and editor tests. It answers the reads and writes the
/// pages send as the engine's <c>LibraryStore</c> does for one user (My queries, versions, conflicts, Recently deleted), and
/// records every request. Another user's library, for a review, is <see cref="Reviewed"/>; any other <c>ForUserId</c> is
/// refused as the engine refuses a caller without activity.review.
/// </summary>
internal sealed class FakeLibrary : ILibraryService
{
    public const string RootId = "root";

    public bool IsAvailable { get; set; } = true;

    public List<object> Requests { get; } = new();

    public FolderGrantDto[] Grants { get; set; } = Array.Empty<FolderGrantDto>();

    public Task<FolderGrantsResponse> GrantsAsync(FolderGrantsRequest request)
    {
        Requests.Add(request);
        if (request.Action == "set") Grants = request.Grants;
        return Task.FromResult(new FolderGrantsResponse { Ok = true, Grants = Grants });
    }

    public List<FolderDto> Folders { get; } = new() { new FolderDto { Id = RootId, Name = "My queries", OwnerUserId = "me" } };

    public List<QueryDto> Queries { get; } = new();

    public Dictionary<string, List<VersionDto>> Versions { get; } = new();

    public HashSet<string> Deleted { get; } = new();

    /// <summary>Another user's library a reviewer may read: user id → its queries (in that user's own root).</summary>
    public Dictionary<string, List<QueryDto>> Reviewed { get; } = new();

    /// <summary>Overrides the answer to a write (null: the library's own).</summary>
    public Func<LibraryActionRequest, LibraryActionResponse?>? ActAnswer { get; set; }

    public List<IReadOnlyList<ImportFileDto>> Imports { get; } = new();

    private int _next = 1;

    public QueryDto Add(string name, string sql, string folderId = RootId, string? connectionRef = null, string? database = null,
        bool connectionUsable = true)
    {
        var query = new QueryDto
        {
            Id = "q" + _next++, FolderId = folderId, Name = name, SqlText = sql, Version = 1, ModifiedUtc = DateTimeOffset.UtcNow,
            ModifiedBy = "Me", ConnectionRef = connectionRef, Database = database, ConnectionUsable = connectionUsable,
        };
        Queries.Add(query);
        Versions[query.Id] = new List<VersionDto> { Version(query) };
        return query;
    }

    public FolderDto AddFolder(string name, string parentId = RootId)
    {
        var folder = new FolderDto { Id = "f" + _next++, ParentId = parentId, Name = name, OwnerUserId = "me" };
        Folders.Add(folder);
        return folder;
    }

    private static VersionDto Version(QueryDto q) =>
        new() { Version = q.Version, Name = q.Name, SavedUtc = q.ModifiedUtc, SavedBy = "Me", Length = q.SqlText.Length, SqlText = q.SqlText };

    private static QueryHeaderDto Header(QueryDto q, string? excerpt = null) => new()
    {
        Id = q.Id, FolderId = q.FolderId, Name = q.Name, Description = q.Description, ConnectionRef = q.ConnectionRef, Database = q.Database,
        Kind = q.Kind, ModifiedUtc = q.ModifiedUtc, ModifiedBy = q.ModifiedBy, Version = q.Version, Excerpt = excerpt,
        ConnectionUsable = q.ConnectionUsable,
    };

    private IEnumerable<QueryDto> Live => Queries.Where(q => !Deleted.Contains(q.Id) && !Deleted.Contains(q.FolderId));

    public Task<LibraryResponse> ReadAsync(LibraryRequest request)
    {
        Requests.Add(request);
        if (request.ForUserId != null) return Task.FromResult(Review(request));
        LibraryResponse reply = request.Action switch
        {
            LibraryReadActions.Tree => new()
            {
                Ok = true,
                Folders = Folders.Where(f => !Deleted.Contains(f.Id)).ToArray(),
                Queries = Live.Select(q => Header(q)).ToArray(),
            },
            LibraryReadActions.Search => Search(Live, request.Text),
            LibraryReadActions.Get => Live.FirstOrDefault(q => q.Id == request.QueryId) is { } q
                ? new() { Ok = true, Query = q }
                : new() { Ok = false, Message = "The saved query or folder was not found." },
            LibraryReadActions.Versions => new() { Ok = true, Versions = Versions.GetValueOrDefault(request.QueryId ?? "")?.Select(v => new VersionDto { Version = v.Version, Name = v.Name, SavedUtc = v.SavedUtc, SavedBy = v.SavedBy, Length = v.Length }).ToArray() ?? Array.Empty<VersionDto>() },
            LibraryReadActions.GetVersion => new() { Ok = true, Versions = Versions.GetValueOrDefault(request.QueryId ?? "")?.Where(v => v.Version == request.Version).ToArray() ?? Array.Empty<VersionDto>() },
            LibraryReadActions.Deleted => new()
            {
                Ok = true,
                // The engine's Deleted listing keeps a folder's kind and the caller's access (an administrator reads Owner).
                Folders = Folders.Where(f => Deleted.Contains(f.Id)).Select(f => new FolderDto { Id = f.Id, Name = f.Name, ParentId = f.ParentId, Kind = f.Kind, OwnerUserId = f.OwnerUserId, Access = f.Access, DeletedUtc = DateTimeOffset.UtcNow }).ToArray(),
                Queries = Queries.Where(q => Deleted.Contains(q.Id)).Select(q => Header(q)).ToArray(),
            },
            _ => new() { Ok = false, Message = "Unknown." },
        };
        return Task.FromResult(reply);
    }

    private LibraryResponse Review(LibraryRequest request)
    {
        if (!Reviewed.TryGetValue(request.ForUserId!, out var theirs))
            return new LibraryResponse { Ok = false, Message = "You don't have permission to review other users' saved queries." };
        var root = new FolderDto { Id = "root-" + request.ForUserId, Name = "My queries", OwnerUserId = request.ForUserId!, Access = FolderAccessLevels.Review };
        return request.Action switch
        {
            LibraryReadActions.Tree => new() { Ok = true, Folders = new[] { root }, Queries = theirs.Select(q => Header(q)).ToArray() },
            LibraryReadActions.Get => theirs.FirstOrDefault(q => q.Id == request.QueryId) is { } q ? new() { Ok = true, Query = q } : new() { Ok = false },
            LibraryReadActions.Search => Search(theirs, request.Text),
            LibraryReadActions.Versions => new() { Ok = true, Versions = theirs.Where(q => q.Id == request.QueryId).Select(Version).ToArray() },
            _ => new() { Ok = true },
        };
    }

    private static LibraryResponse Search(IEnumerable<QueryDto> queries, string? text)
    {
        var t = text?.Trim() ?? string.Empty;
        var hits = queries.Where(q => q.Name.Contains(t, StringComparison.OrdinalIgnoreCase) || q.SqlText.Contains(t, StringComparison.OrdinalIgnoreCase)
                                      || (q.Description?.Contains(t, StringComparison.OrdinalIgnoreCase) ?? false))
            .Select(q => Header(q, q.SqlText.Split('\n').FirstOrDefault(l => l.Contains(t, StringComparison.OrdinalIgnoreCase)) ?? q.Name))
            .ToArray();
        return new LibraryResponse { Ok = true, Queries = hits, Total = hits.Length };
    }

    public Task<LibraryActionResponse> ActAsync(LibraryActionRequest request)
    {
        Requests.Add(request);
        if (ActAnswer?.Invoke(request) is { } answer) return Task.FromResult(answer);
        return Task.FromResult(Act(request));
    }

    private LibraryActionResponse Act(LibraryActionRequest r)
    {
        var query = Queries.FirstOrDefault(q => q.Id == r.QueryId);
        switch (r.Action)
        {
            case LibraryActions.SaveAs:
            {
                var saved = Add(r.Name ?? "Query", r.SqlText ?? string.Empty, r.FolderId ?? RootId, r.ConnectionRef, r.Database);
                saved.Description = r.Description;
                saved.Kind = r.Kind ?? ConnectionKinds.SqlServer;
                return Ok(saved);
            }
            case LibraryActions.Save when query != null:
                if (r.BaseVersion != query.Version && !r.Force)
                    return new LibraryActionResponse { Ok = false, Status = LibraryStatuses.Conflict, CurrentVersion = query.Version, Message = "Saved meanwhile." };
                query.SqlText = r.SqlText ?? query.SqlText;
                query.Version++;
                Versions[query.Id].Add(Version(query));
                return Ok(query);
            case LibraryActions.Rename when query != null:
                query.Name = r.Name!;
                return Ok(query);
            case LibraryActions.Move when query != null:
                query.FolderId = r.TargetFolderId!;
                return Ok(query);
            case LibraryActions.Duplicate when query != null:
                return Ok(Add(query.Name + " (copy)", query.SqlText, r.TargetFolderId ?? query.FolderId));
            case LibraryActions.Delete when query != null:
                Deleted.Add(query.Id);
                return Ok(query);
            case LibraryActions.Restore:
                Deleted.Remove(r.QueryId ?? r.FolderId ?? string.Empty);
                return query != null ? Ok(query) : new LibraryActionResponse { Ok = true };
            case LibraryActions.Purge:
                Deleted.Remove(r.QueryId ?? r.FolderId ?? string.Empty);
                Queries.RemoveAll(q => q.Id == r.QueryId);
                Folders.RemoveAll(f => f.Id == r.FolderId);
                return new LibraryActionResponse { Ok = true };
            case LibraryActions.RestoreVersion when query != null:
                query.SqlText = Versions[query.Id].Single(v => v.Version == r.Version).SqlText!;
                query.Version++;
                Versions[query.Id].Add(Version(query));
                return Ok(query);
            case LibraryActions.CreateFolder:
            {
                var folder = AddFolder(r.Name!, r.FolderId ?? RootId);
                if (r.Shared) { folder.ParentId = null; folder.Kind = FolderKinds.Shared; }
                else if (Folders.FirstOrDefault(f => f.Id == folder.ParentId) is { Kind: FolderKinds.Shared } parent) folder.Kind = parent.Kind;
                return new LibraryActionResponse { Ok = true, Folder = folder };
            }
            case LibraryActions.RenameFolder:
                Folders.Single(f => f.Id == r.FolderId).Name = r.Name!;
                return new LibraryActionResponse { Ok = true };
            case LibraryActions.MoveFolder:
                Folders.Single(f => f.Id == r.FolderId).ParentId = r.TargetFolderId;
                return new LibraryActionResponse { Ok = true };
            case LibraryActions.DeleteFolder:
                Deleted.Add(r.FolderId!);
                return new LibraryActionResponse { Ok = true };
        }
        return new LibraryActionResponse { Ok = false, Status = LibraryStatuses.NotFound, Message = "The saved query or folder was not found." };
    }

    private static LibraryActionResponse Ok(QueryDto q) => new() { Ok = true, Status = LibraryStatuses.Ok, Query = Header(q) };

    public Task<LibraryActionResponse> ImportAsync(string? folderId, IReadOnlyList<ImportFileDto> files)
    {
        Imports.Add(files);
        foreach (var f in files) Add(Path.GetFileNameWithoutExtension(f.Name), f.Content, folderId ?? RootId);
        return Task.FromResult(new LibraryActionResponse { Ok = true, Imported = files.Count });
    }

    public IEnumerable<T> Sent<T>() => Requests.OfType<T>();
}
