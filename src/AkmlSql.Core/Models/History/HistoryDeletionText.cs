using System.Collections.Generic;
using System.Globalization;

namespace AkmlSql.Core.Models.History
{
    /// <summary>
    /// UI test 2026-12-29, HS-3: the sentence of the question before entries of History are deleted that says how much goes, in the web
    /// edition ("deleted") and in SSMS ("removed"). The numbers come from the engine (<c>HistoryActions.CountDeletion</c>), never from
    /// the listed entry: with a search or a filter its number counts only the runs that match.
    /// </summary>
    public static class HistoryDeletionText
    {
        /// <param name="entries">How many entries the question is about.</param>
        /// <param name="runs">The runs that go; null when the engine cannot say (an older one, or no answer).</param>
        /// <param name="versions">The versions that go; null as for <paramref name="runs"/>.</param>
        /// <param name="verb">"deleted" or "removed".</param>
        public static string For(int entries, int? runs, int? versions, string verb)
        {
            var whose = entries == 1 ? "its" : "their";
            if (runs == null || versions == null) return $"All {whose} runs and versions are {verb}.";

            var parts = new List<string>(2);
            if (runs > 0) parts.Add(Count(runs.Value, "run"));
            // One version of a query that ran is no news; a query that never ran has nothing else.
            if (versions > entries || runs == 0) parts.Add(Count(versions.Value, "version"));
            var what = string.Join(" and ", parts);
            if (runs + (parts.Count > 1 || runs == 0 ? versions : 0) == 1) return $"{Capital(whose)} {what} is {verb}.";
            return runs == 1 ? $"{Capital(whose)} {what} are {verb}." : $"All {whose} {what} are {verb}.";
        }

        private static string Count(int n, string word) => n.ToString("N0", CultureInfo.CurrentCulture) + " " + word + (n == 1 ? "" : "s");

        private static string Capital(string word) => char.ToUpperInvariant(word[0]) + word.Substring(1);
    }
}
