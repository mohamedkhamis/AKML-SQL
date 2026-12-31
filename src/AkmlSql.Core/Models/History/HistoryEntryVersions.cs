using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Core.Models.History
{
    /// <summary>
    /// UI test 2026-12-29, HS-1: which of a query's versions a row of History is. With a search or a filter a row is the newest run
    /// that <b>matches</b>, often not the newest version, so the version to mark, show and act on must be looked up. SSMS and the
    /// web edition both do it here.
    /// </summary>
    public static class HistoryEntryVersions
    {
        /// <summary>
        /// The versions with nothing left out, and the index of the one that is <paramref name="entry"/> (-1: none is, or unknown).
        /// A current engine says which one it is. For an older one the texts are compared, and that version gets the entry's own
        /// time and place, and every version without a kind the entry's kind.
        /// </summary>
        /// <param name="fullSql">The entry's whole text when it is known (a search result holds only its start).</param>
        public static (HistoryVersionDto[] Versions, int Own) For(HistoryEntryDto entry, string? fullSql, IReadOnlyList<HistoryVersionDto>? versions)
        {
            if (entry == null) throw new ArgumentNullException(nameof(entry));
            if (versions == null || versions.Count == 0) return (Array.Empty<HistoryVersionDto>(), -1);

            var all = versions.ToArray();
            var own = Array.FindIndex(all, v => v.IsEntry == true);
            if (own >= 0 || all.Any(v => v.IsEntry != null)) return (all, own);

            var hash = fullSql != null ? HashOf(fullSql) : entry.ContentHash;
            own = string.IsNullOrEmpty(hash) ? -1 : Array.FindIndex(all, v => HashOf(v.SqlText) == hash);
            for (var i = 0; i < all.Length; i++)
            {
                var v = all[i];
                // An engine from before spec 040 names no place at all: the row's is the best there is.
                var isEntry = i == own;
                var noPlace = v.Kind == null && string.IsNullOrEmpty(v.Server) && string.IsNullOrEmpty(v.Database);
                all[i] = new HistoryVersionDto
                {
                    Id = v.Id,
                    SqlText = isEntry && fullSql != null ? fullSql : v.SqlText,
                    SavedAt = isEntry && !string.IsNullOrEmpty(entry.ExecutedAt) ? entry.ExecutedAt : v.SavedAt,
                    Server = isEntry || noPlace ? entry.Server : v.Server,
                    Database = isEntry || noPlace ? entry.Database : v.Database,
                    Kind = v.Kind ?? entry.Kind,
                };
            }
            return (all, own);
        }

        /// <summary>
        /// What makes two runs the same version: SHA-256 of the text with every run of white space as one space, in lower case.
        /// The engine stores it with each run (<c>content_hash</c>).
        /// </summary>
        public static string HashOf(string? sqlText)
        {
            var normalized = Regex.Replace(sqlText ?? string.Empty, @"\s+", " ").Trim().ToLowerInvariant();
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(normalized));
            var hex = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) hex.Append(b.ToString("x2"));
            return hex.ToString();
        }
    }
}
