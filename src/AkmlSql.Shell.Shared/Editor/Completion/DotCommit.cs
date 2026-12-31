#nullable enable
using System;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Shell.Shared.Editor.Completion
{
    /// <summary>
    /// Whether the dot that was just typed accepts the highlighted suggestion ("Commit with Dot").
    /// <para>
    /// A dot says that the word before it owns what comes next, and that word is often a name the list does not have: an
    /// alias that is declared further down, a schema such as <c>sys</c>, another database, the column of
    /// <c>T.c.value(…)</c>. Taking the nearest suggestion instead changed what was typed: <c>WHERE o.</c> became
    /// <c>WHERE OrderID.</c>, and <c>FROM sys.</c> became <c>FROM dbo.sysdiagrams.</c>. So a dot completes only what can be
    /// nothing else, a variable (<c>@document.value(…)</c>), and leaves every other word as it was typed.
    /// </para>
    /// </summary>
    internal static class DotCommit
    {
        /// <param name="item">The highlighted suggestion.</param>
        /// <param name="script">The whole text, with the dot in it.</param>
        /// <param name="wordStart">Where the word before the dot starts.</param>
        /// <param name="dot">Where the dot is.</param>
        public static bool Accepts(CompletionItemModel item, string script, int wordStart, int dot)
        {
            if ((CompletionObjectType)item.ObjectType != CompletionObjectType.Variable) return false;
            if (wordStart < 0 || dot <= wordStart || dot >= script.Length || script[wordStart] != '@') return false;

            // With @d and @document in the script, @d is a name of its own, also when the list does not have it.
            return !IsUsedElsewhere(script, script.Substring(wordStart, dot - wordStart), wordStart);
        }

        /// <summary>True when the script has <paramref name="word"/> as a whole word at another place than <paramref name="at"/>.</summary>
        private static bool IsUsedElsewhere(string script, string word, int at)
        {
            for (var i = script.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0;
                 i = script.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
            {
                var end = i + word.Length;
                if (i != at
                    && (i == 0 || !CompletionController.IsIdentifierChar(script[i - 1]))
                    && (end == script.Length || !CompletionController.IsIdentifierChar(script[end])))
                    return true;
            }
            return false;
        }
    }
}
