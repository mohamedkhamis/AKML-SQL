using MessagePack;

namespace AkmlSql.Core.Ipc.Messages
{
    /// <summary>
    /// Request to search execution history with filters and pagination.
    /// Sent Shell -> Engine as MessageType 41 (HistorySearch).
    /// </summary>
    [MessagePackObject]
    public class HistorySearchRequest
    {
        /// <summary>Full-text search query applied against SQL text via FTS5 MATCH. Null for no text filter.</summary>
        [Key(0)]
        public string? SearchText { get; set; }

        /// <summary>Filter to entries executed against a specific server. Null for all servers.</summary>
        [Key(1)]
        public string? Server { get; set; }

        /// <summary>Filter to entries executed against a specific database. Null for all databases.</summary>
        [Key(2)]
        public string? Database { get; set; }

        /// <summary>Filter to a specific execution status (maps to <see cref="Core.Models.History.ExecutionStatus"/>). Null for all statuses.</summary>
        [Key(3)]
        public int? Status { get; set; }

        /// <summary>Include only entries executed at or after this date/time (ISO 8601 UTC). Null for no lower bound.</summary>
        [Key(4)]
        public string? DateFrom { get; set; }

        /// <summary>Include only entries executed at or before this date/time (ISO 8601 UTC). Null for no upper bound.</summary>
        [Key(5)]
        public string? DateTo { get; set; }

        /// <summary>When true, include only entries marked as favorites.</summary>
        [Key(6)]
        public bool FavoritesOnly { get; set; }

        /// <summary>When true, group by content_hash and return only the most recent execution of each unique query.</summary>
        [Key(7)]
        public bool Deduplicate { get; set; }

        /// <summary>Number of entries to skip for pagination.</summary>
        [Key(8)]
        public int Offset { get; set; }

        /// <summary>Maximum number of entries to return.</summary>
        [Key(9)]
        public int Limit { get; set; } = 100;

        /// <summary>Filter by open/closed tab status. Null for all.</summary>
        [Key(10)]
        public bool? IsOpen { get; set; }

        /// <summary>Filter by tab/entry display name (tab_title). Uses LIKE '%value%' matching. Null for no name filter.</summary>
        [Key(11)]
        public string? NameFilter { get; set; }

        /// <summary>
        /// Short all-uppercase CamelCase tokens (e.g., "PC", "GCO") for in-memory post-filtering.
        /// After FTS5 returns results, entries are filtered to those whose sql_text contains words
        /// matching ALL CamelCase tokens at CamelCase/underscore boundaries.
        /// </summary>
        [Key(12)]
        public string[]? CamelCaseTokens { get; set; }

        /// <summary>
        /// Spec 040 (HIS-07): the search's <c>path:</c> filter — entries whose source (file path or
        /// tab) contains this text. Null for no filter. Appended key.
        /// </summary>
        [Key(13)]
        public string? PathFilter { get; set; }

        /// <summary>
        /// Spec 040 (HIS-07): <see cref="SearchText"/> came from <c>sql:</c> — match the SQL text
        /// only, not the name, path, server or database. Appended key.
        /// </summary>
        [Key(14)]
        public bool SqlOnly { get; set; }

        /// <summary>Spec 042 (FR-070): only entries of this <see cref="DatabaseKind"/>; null for both kinds. Appended key.</summary>
        [Key(15)]
        public int? Kind { get; set; }

        /// <summary>
        /// Spec 048 (FR-043): review another account's history, read-only. Allowed only with <c>activity.review</c>; the engine
        /// otherwise filters every search to the signed-in account. Older engines ignore it. Appended key.
        /// </summary>
        [Key(16)]
        public string? ForUserId { get; set; }
    }
}
