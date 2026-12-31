using System;

namespace AkmlSql.Core.Text
{
    /// <summary>What the browser and the engine must agree on about a saved query (UI test 2026-12-29, LQ-10 and LQ-31).</summary>
    public static class SavedQueryText
    {
        /// <summary>The longest name a saved query can have.</summary>
        public const int MaxNameLength = 200;

        private const string CopyEnding = " (copy)";

        /// <summary>The same text but for its line ends: the web editor hands every text back with LF, so an imported file's
        /// CRLF is no change of the user's.</summary>
        public static bool SameText(string a, string b)
        {
            if (string.Equals(a, b, StringComparison.Ordinal)) return true;
            if (a == null || b == null) return false;
            int i = 0, j = 0;
            while (i < a.Length && j < b.Length)
            {
                char x = a[i++], y = b[j++];
                if (x == '\r') { x = '\n'; if (i < a.Length && a[i] == '\n') i++; }
                if (y == '\r') { y = '\n'; if (j < b.Length && b[j] == '\n') j++; }
                if (x != y) return false;
            }
            return i == a.Length && j == b.Length;
        }

        /// <summary>"Daily orders (copy)"; a long name is shortened, not its ending.</summary>
        public static string CopyName(string name)
        {
            var length = Math.Min(name.Length, MaxNameLength - CopyEnding.Length);
            if (length < name.Length && char.IsHighSurrogate(name[length - 1])) length--;
            return name.Substring(0, length) + CopyEnding;
        }
    }
}
