using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    /// <summary>
    /// Request to perform an action on history entries (get full SQL, toggle favorite, delete, export, diff).
    /// Sent Shell -> Engine as MessageType 42 (HistoryAction).
    /// </summary>
    [MessagePackObject]
    public class HistoryActionRequest
    {
        /// <summary>
        /// The action to perform.
        /// 0 = GetFullSql, 1 = ToggleFavorite, 2 = Delete, 3 = Export, 4 = GetDiff, 5 = DeleteAll,
        /// 6 = Rename, 7 = GetVersions, 8 = SetOpenStatus, 9 = SaveVersion, 10 = RemoveOlderThan,
        /// 11 = ReconcileOpen, 12 = GetFilterValues, 13 = GetEntries, 14 = CountDeletion, 15 = CountOlder.
        /// </summary>
        [Key(0)]
        public int Action { get; set; }

        /// <summary>
        /// Entry IDs to operate on.
        /// GetFullSql: single ID. GetDiff: exactly 2 IDs. Delete: one or more IDs.
        /// ToggleFavorite: single ID. Export/DeleteAll: may be empty (uses filter).
        /// </summary>
        [Key(1)]
        public long[] EntryIds { get; set; } = System.Array.Empty<long>();

        /// <summary>
        /// Export format (only used when Action = Export).
        /// Maps to <see cref="Core.Models.History.ExportFormat"/>: 0=Csv, 1=Json, 2=Sql.
        /// </summary>
        [Key(2)]
        public int? ExportFormat { get; set; }

        /// <summary>
        /// Output file path for export (only used when Action = Export).
        /// Must be an absolute path.
        /// </summary>
        [Key(3)]
        public string? ExportPath { get; set; }

        /// <summary>
        /// Optional search filter for Export and DeleteAll actions.
        /// When provided, the action operates on entries matching this filter
        /// rather than specific EntryIds.
        /// </summary>
        [Key(4)]
        public HistorySearchRequest? Filter { get; set; }

        /// <summary>
        /// New display name for a history entry (only used when Action = Rename).
        /// <para>
        /// Also reused (only) when Action = SaveVersion to carry the document's full path —
        /// i.e. <c>history.source</c> — that identifies which entry to snapshot against. NOT the
        /// tab title: an unsaved document has no meaningful title but always has a source path.
        /// </para>
        /// </summary>
        [Key(5)]
        public string? NewName { get; set; }

        /// <summary>
        /// Open/closed status to set (only used when Action = SetOpenStatus).
        /// </summary>
        [Key(6)]
        public bool? IsOpen { get; set; }

        /// <summary>
        /// SQL text for SaveVersion action — the version snapshot content.
        /// </summary>
        [Key(7)]
        public string? SqlText { get; set; }

        /// <summary>
        /// For RemoveOlderThan and CountOlder: keep favorited entries (default true). The cutoff is the executed_at
        /// timestamp of <see cref="EntryIds"/>[0], resolved server-side.
        /// </summary>
        [Key(8)]
        public bool? KeepFavorites { get; set; }

        /// <summary>
        /// Spec 040 (HIS-04): for Delete, CountDeletion, ToggleFavorite and GetVersions, <c>true</c> acts on
        /// every run of the grouped row of <see cref="EntryIds"/>[0] (Delete, CountDeletion: of each id). For RemoveOlderThan and
        /// CountOlder it means the rows whose newest run is older, with all their runs, and no run of any other row.
        /// Null or false keeps the per-id behaviour.
        /// </summary>
        [Key(9)]
        public bool? GroupScope { get; set; }

        /// <summary>
        /// Spec 040 (HIS-02): the shell document's session key. SetOpenStatus uses it to open or
        /// close every run of that session; SaveVersion uses it to find the session's own row.
        /// </summary>
        [Key(10)]
        public string? SessionKey { get; set; }

        /// <summary>Spec 040 (HIS-02): the shell process that owns the open state (SetOpenStatus, ReconcileOpen).</summary>
        [Key(11)]
        public int? OwnerPid { get; set; }

        /// <summary>Spec 040 (HIS-02): session keys of the documents open in that shell now (ReconcileOpen).</summary>
        [Key(12)]
        public string[]? OpenSessionKeys { get; set; }
    }

    /// <summary>
    /// Constants for <see cref="HistoryActionRequest.Action"/>.
    /// </summary>
    public static class HistoryActions
    {
        /// <summary><c>HistoryActionResponse.Error</c> when an entry does not exist, or is another user's: the caller is not told which.</summary>
        public const string NotFound = "Entry not found";

        public const int GetFullSql = 0;
        public const int ToggleFavorite = 1;
        public const int Delete = 2;
        public const int Export = 3;
        public const int GetDiff = 4;
        public const int DeleteAll = 5;
        public const int Rename = 6;
        public const int GetVersions = 7;
        public const int SetOpenStatus = 8;
        public const int SaveVersion = 9;
        public const int RemoveOlderThan = 10;

        /// <summary>
        /// Spec 040 (HIS-02): closes this shell's sessions that are no longer open and those owned
        /// by shells that are gone; returns the latter in <see cref="HistoryActionResponse.RestorableEntryIds"/>.
        /// </summary>
        public const int ReconcileOpen = 11;

        /// <summary>
        /// Spec 040 (HIS-07): the distinct servers and databases in History, for the filter menu
        /// (<c>HistoryActionResponse.Servers</c> / <c>Databases</c>, at most 500 each).
        /// </summary>
        public const int GetFilterValues = 12;

        /// <summary>
        /// Spec 040 (HIS-14): the entries named by <c>EntryIds</c>, with full text, query name and
        /// session key (restore on start reopens them). Answers in <c>HistoryActionResponse.Entries</c>.
        /// </summary>
        public const int GetEntries = 13;

        /// <summary>
        /// UI test 2026-12-29, HS-3: what a <see cref="Delete"/> with the same <c>EntryIds</c> and <c>GroupScope</c> would remove now:
        /// <c>HistoryActionResponse.RunCount</c> and <c>VersionCount</c>, for the question before it. The counts of a listed entry
        /// are of the runs that matched the search. An older engine answers that it does not know the action.
        /// </summary>
        public const int CountDeletion = 14;

        /// <summary>
        /// UI test 2026-12-29, HS-2: how many entries a <see cref="RemoveOlderThan"/> with the same <c>EntryIds</c>, <c>KeepFavorites</c>
        /// and <c>GroupScope</c> would remove now: <c>HistoryActionResponse.EntryCount</c>. An older engine answers that it does not
        /// know the action, and its RemoveOlderThan does not know GroupScope either.
        /// </summary>
        public const int CountOlder = 15;
    }
}
