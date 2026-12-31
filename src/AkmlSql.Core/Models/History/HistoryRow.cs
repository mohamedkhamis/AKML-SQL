using System;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Core.Models.History
{
    /// <summary>
    /// UI test 2026-12-29, HS-1: whether two listed entries are the same row of History. The entry's id is that of one run: after
    /// another run, or under another search, the same query is listed with another id.
    /// </summary>
    public static class HistoryRow
    {
        /// <summary>The engine's grouping (<c>HistoryDatabase.RowKey</c>): one query session, or without one the runs of one text, on one kind of server.</summary>
        public static bool IsSame(HistoryEntryDto? a, HistoryEntryDto? b)
        {
            if (a == null || b == null) return false;
            if (a.Id == b.Id) return true;
            if (a.Kind != b.Kind) return false;
            if (!string.IsNullOrEmpty(a.SessionKey) || !string.IsNullOrEmpty(b.SessionKey))
                return string.Equals(a.SessionKey, b.SessionKey, StringComparison.Ordinal);
            return !string.IsNullOrEmpty(a.ContentHash) && string.Equals(a.ContentHash, b.ContentHash, StringComparison.Ordinal);
        }
    }
}
