using System;
using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    // Spec 048 (library.v1) — the saved-queries library. Keys exactly as
    // specs/048-web-user-management/contracts/ipc-team.md §4.4; append-only from here on. Access rules: data-model §1.8.

    /// <summary>Web → Engine (261): read the library.</summary>
    [MessagePackObject]
    public class LibraryRequest
    {
        /// <summary>One of <see cref="LibraryReadActions"/>.</summary>
        [Key(0)] public string Action { get; set; } = LibraryReadActions.Tree;

        /// <summary>Review another account's private library, read-only (activity.review).</summary>
        [Key(1)] public string? ForUserId { get; set; }

        [Key(2)] public string? FolderId { get; set; }

        [Key(3)] public string? QueryId { get; set; }

        /// <summary><c>search</c>: matched against name, description and SQL text.</summary>
        [Key(4)] public string? Text { get; set; }

        /// <summary><c>getVersion</c>.</summary>
        [Key(5)] public int Version { get; set; }

        [Key(6)] public int Offset { get; set; }

        [Key(7)] public int Limit { get; set; } = 200;
    }

    public static class LibraryReadActions
    {
        public const string Tree = "tree";
        public const string Search = "search";
        public const string Get = "get";
        public const string Versions = "versions";
        public const string GetVersion = "getVersion";
        public const string Deleted = "deleted";

        /// <summary>The text of a query in Recently deleted (UI test 2026-12-29, LQ-20), for those that list shows it to.</summary>
        public const string GetDeleted = "getDeleted";
    }

    public static class LibraryConnectionRefs
    {
        public const string Personal = "personal:";
        public const string Shared = "shared:";

        // Earlier web builds added the personal prefix to the shared picker's already-prefixed ID.
        public static string? Normalize(string? reference) =>
            reference != null && reference.StartsWith(Personal + Shared, StringComparison.Ordinal)
                ? reference.Substring(Personal.Length) : reference;
    }

    /// <summary>Engine → Web (262).</summary>
    [MessagePackObject]
    public class LibraryResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public FolderDto[] Folders { get; set; } = Array.Empty<FolderDto>();

        [Key(2)] public QueryHeaderDto[] Queries { get; set; } = Array.Empty<QueryHeaderDto>();

        [Key(3)] public QueryDto? Query { get; set; }

        [Key(4)] public VersionDto[] Versions { get; set; } = Array.Empty<VersionDto>();

        [Key(5)] public string? Message { get; set; }

        [Key(6)] public int Total { get; set; }
    }

    [MessagePackObject]
    public class FolderDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string? ParentId { get; set; }

        [Key(2)] public string Name { get; set; } = string.Empty;

        /// <summary>One of <see cref="FolderKinds"/>.</summary>
        [Key(3)] public string Kind { get; set; } = FolderKinds.Private;

        [Key(4)] public string OwnerUserId { get; set; } = string.Empty;

        /// <summary>The asking account's access: one of <see cref="FolderAccessLevels"/>.</summary>
        [Key(5)] public string Access { get; set; } = FolderAccessLevels.Owner;

        [Key(6)] public DateTimeOffset? DeletedUtc { get; set; }

        /// <summary>
        /// <c>deleted</c> only (UI test 2026-12-29, LQ-14): the queries that go with the folder when it is removed for good, in its
        /// subfolders too, whenever they were deleted. Null from an engine that does not count.
        /// </summary>
        [Key(7)] public int? QueryCount { get; set; }

        /// <summary><c>deleted</c> only: the folders below it.</summary>
        [Key(8)] public int? SubfolderCount { get; set; }

        /// <summary><c>deleted</c> only: how many of <see cref="QueryCount"/> were deleted before the folder was.</summary>
        [Key(9)] public int? DeletedEarlierCount { get; set; }
    }

    public static class FolderKinds
    {
        public const string Private = "private";
        public const string Shared = "shared";
    }

    public static class FolderAccessLevels
    {
        public const string Owner = "owner";
        public const string Edit = "edit";
        public const string View = "view";
        public const string Review = "review";
    }

    [MessagePackObject]
    public class QueryHeaderDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string FolderId { get; set; } = string.Empty;

        [Key(2)] public string Name { get; set; } = string.Empty;

        [Key(3)] public string? Description { get; set; }

        /// <summary><c>shared:{id}</c>, <c>personal:{id}</c> or null.</summary>
        [Key(4)] public string? ConnectionRef { get; set; }

        [Key(5)] public string? Database { get; set; }

        /// <summary>One of <see cref="ConnectionKinds"/>.</summary>
        [Key(6)] public string Kind { get; set; } = ConnectionKinds.SqlServer;

        [Key(7)] public DateTimeOffset ModifiedUtc { get; set; }

        /// <summary>The display name of who last saved it.</summary>
        [Key(8)] public string? ModifiedBy { get; set; }

        [Key(9)] public int Version { get; set; }

        /// <summary><c>search</c>: the matched part of the text.</summary>
        [Key(10)] public string? Excerpt { get; set; }

        /// <summary>The asking account can still use the linked connection.</summary>
        [Key(11)] public bool ConnectionUsable { get; set; }

        /// <summary>When it went to Recently deleted; null for a live query. Key 12 is the text in <see cref="QueryDto"/>.</summary>
        [Key(13)] public DateTimeOffset? DeletedUtc { get; set; }
    }

    /// <summary>A whole saved query: the header fields (keys 0–11 and 13) and the text.</summary>
    [MessagePackObject]
    public class QueryDto
    {
        [Key(0)] public string Id { get; set; } = string.Empty;

        [Key(1)] public string FolderId { get; set; } = string.Empty;

        [Key(2)] public string Name { get; set; } = string.Empty;

        [Key(3)] public string? Description { get; set; }

        [Key(4)] public string? ConnectionRef { get; set; }

        [Key(5)] public string? Database { get; set; }

        [Key(6)] public string Kind { get; set; } = ConnectionKinds.SqlServer;

        [Key(7)] public DateTimeOffset ModifiedUtc { get; set; }

        [Key(8)] public string? ModifiedBy { get; set; }

        [Key(9)] public int Version { get; set; }

        [Key(10)] public string? Excerpt { get; set; }

        [Key(11)] public bool ConnectionUsable { get; set; }

        [Key(12)] public string SqlText { get; set; } = string.Empty;

        [Key(13)] public DateTimeOffset? DeletedUtc { get; set; }
    }

    [MessagePackObject]
    public class VersionDto
    {
        [Key(0)] public int Version { get; set; }

        [Key(1)] public DateTimeOffset SavedUtc { get; set; }

        [Key(2)] public string? SavedBy { get; set; }

        [Key(3)] public string Name { get; set; } = string.Empty;

        [Key(4)] public int Length { get; set; }

        /// <summary><c>getVersion</c> only.</summary>
        [Key(5)] public string? SqlText { get; set; }
    }

    /// <summary>Web → Engine (263): change the library.</summary>
    [MessagePackObject]
    public class LibraryActionRequest
    {
        /// <summary>One of <see cref="LibraryActions"/>.</summary>
        [Key(0)] public string Action { get; set; } = string.Empty;

        [Key(1)] public string? FolderId { get; set; }

        [Key(2)] public string? QueryId { get; set; }

        [Key(3)] public string? Name { get; set; }

        [Key(4)] public string? Description { get; set; }

        [Key(5)] public string? SqlText { get; set; }

        [Key(6)] public string? ConnectionRef { get; set; }

        [Key(7)] public string? Database { get; set; }

        [Key(8)] public string? Kind { get; set; }

        /// <summary>The version the tab opened; a different current version answers <c>conflict</c>.</summary>
        [Key(9)] public int BaseVersion { get; set; }

        /// <summary>Save as the newest version despite a conflict; the other change stays as a version.</summary>
        [Key(10)] public bool Force { get; set; }

        [Key(11)] public string? TargetFolderId { get; set; }

        /// <summary><c>import</c>: at most 12 MB per request.</summary>
        [Key(12)] public ImportFileDto[] Files { get; set; } = Array.Empty<ImportFileDto>();

        /// <summary><c>createFolder</c> at the root: a shared folder (folders.share).</summary>
        [Key(13)] public bool Shared { get; set; }

        /// <summary><c>restoreVersion</c>.</summary>
        [Key(14)] public int Version { get; set; }
    }

    public static class LibraryActions
    {
        public const string CreateFolder = "createFolder";
        public const string RenameFolder = "renameFolder";
        public const string MoveFolder = "moveFolder";
        public const string DeleteFolder = "deleteFolder";
        public const string Save = "save";
        public const string SaveAs = "saveAs";
        public const string Rename = "rename";
        public const string Move = "move";
        public const string Duplicate = "duplicate";
        public const string Delete = "delete";
        public const string Restore = "restore";
        public const string Purge = "purge";
        public const string Import = "import";
        public const string RestoreVersion = "restoreVersion";
    }

    [MessagePackObject]
    public class ImportFileDto
    {
        [Key(0)] public string Name { get; set; } = string.Empty;

        [Key(1)] public string Content { get; set; } = string.Empty;
    }

    /// <summary>Engine → Web (264).</summary>
    [MessagePackObject]
    public class LibraryActionResponse
    {
        [Key(0)] public bool Ok { get; set; }

        /// <summary>One of <see cref="LibraryStatuses"/>.</summary>
        [Key(1)] public string Status { get; set; } = LibraryStatuses.Ok;

        [Key(2)] public QueryHeaderDto? Query { get; set; }

        [Key(3)] public FolderDto? Folder { get; set; }

        /// <summary>On <c>conflict</c>: the version saved meanwhile.</summary>
        [Key(4)] public int CurrentVersion { get; set; }

        [Key(5)] public string? Message { get; set; }

        [Key(6)] public int Imported { get; set; }

        /// <summary><c>import</c>: "name.sql (over 10 MB)" and similar.</summary>
        [Key(7)] public string[] Skipped { get; set; } = Array.Empty<string>();
    }

    public static class LibraryStatuses
    {
        public const string Ok = "ok";
        public const string Conflict = "conflict";
        public const string Refused = "refused";
        public const string NotFound = "notFound";
    }

    /// <summary>Web → Engine (265): who may view or edit a shared folder (its owner or an administrator).</summary>
    [MessagePackObject]
    public class FolderGrantsRequest
    {
        /// <summary><c>get</c> or <c>set</c>.</summary>
        [Key(0)] public string Action { get; set; } = "get";

        [Key(1)] public string FolderId { get; set; } = string.Empty;

        [Key(2)] public FolderGrantDto[] Grants { get; set; } = Array.Empty<FolderGrantDto>();

        /// <summary>
        /// <c>set</c>: the <see cref="FolderGrantsResponse.GrantsVersion"/> the change was made from; the list is kept as it is
        /// when it changed since. Null, as a page from before this key sends: no check.
        /// </summary>
        [Key(3)] public string? GrantsVersion { get; set; }
    }

    [MessagePackObject]
    public class FolderGrantDto
    {
        /// <summary>One of <see cref="PrincipalTypes"/>.</summary>
        [Key(0)] public string PrincipalType { get; set; } = PrincipalTypes.Role;

        [Key(1)] public string PrincipalId { get; set; } = string.Empty;

        /// <summary><c>view</c> or <c>edit</c>.</summary>
        [Key(2)] public string Access { get; set; } = FolderAccessLevels.View;
    }

    /// <summary>Engine → Web (266).</summary>
    [MessagePackObject]
    public class FolderGrantsResponse
    {
        [Key(0)] public bool Ok { get; set; }

        [Key(1)] public FolderGrantDto[] Grants { get; set; } = Array.Empty<FolderGrantDto>();

        [Key(2)] public string? Message { get; set; }

        /// <summary>Which list <see cref="Grants"/> is, to send back with a change of it. Null from engines before this key.</summary>
        [Key(3)] public string? GrantsVersion { get; set; }

        /// <summary><c>set</c> was refused because the list changed since the version it named; nothing was saved.</summary>
        [Key(4)] public bool Conflict { get; set; }
    }
}
