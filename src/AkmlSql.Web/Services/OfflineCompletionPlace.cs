using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AkmlSql.Engine.Parser;
using AkmlSql.Engine.Schema.Models;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29, CX-5: what the name at the caret is, for the list the browser makes itself while the engine is gone: an
/// object after FROM, JOIN, INTO, UPDATE, DELETE FROM, MERGE and TABLE, or something of the names before its dot. Read from the
/// words before the caret, without a parser; comments and strings are no words.
/// </summary>
/// <param name="Start">Where the name being typed starts, with its opening bracket or quote.</param>
/// <param name="Before">The names before it, each followed by a dot: <c>dbo</c> in <c>dbo.Cust</c>.</param>
/// <param name="Objects">The kinds of object that belong here, or null where the word before the name asks for none.</param>
/// <param name="InBracket">Whether the name was begun with a bracket.</param>
internal sealed record OfflineCompletionPlace(int Start, IReadOnlyList<string> Before, IReadOnlyCollection<DbObjectType>? Objects, bool InBracket)
{
    private static readonly DbObjectType[] Tables = { DbObjectType.Table };
    private static readonly DbObjectType[] Writable = { DbObjectType.Table, DbObjectType.View, DbObjectType.Synonym };
    private static readonly DbObjectType[] Readable =
        { DbObjectType.Table, DbObjectType.View, DbObjectType.Synonym, DbObjectType.TableFunction, DbObjectType.InlineFunction };

    // A comment, a string, a name in brackets or double quotes (each may still be open at the end), a word, any other character.
    private static readonly Regex Words = new(
        @"(?<skip>--[^\n]*|/\*.*?(?:\*/|\z))|(?<string>'[^']*(?:''[^']*)*(?:'|\z))|(?<quoted>\[[^\]]*(?:\]\][^\]]*)*(?:\]|\z)|""[^""]*(?:""""[^""]*)*(?:""|\z))|(?<word>[\p{L}_@#][\p{L}\p{Nd}_@#$]*)|\S",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>The place of the caret, or null inside a comment or a string.</summary>
    public static OfflineCompletionPlace? Read(string? text, int caret)
    {
        if (text == null || caret < 0 || caret > text.Length) return null;
        var before = text.Substring(0, caret);
        var words = new List<Match>();
        foreach (Match m in Words.Matches(before))
        {
            if (m.Groups["skip"].Success)
            {
                if (m.Index + m.Length == caret && !(m.Value[0] == '/' && m.Length >= 4 && m.Value.EndsWith("*/", StringComparison.Ordinal))) return null;
                continue;
            }
            words.Add(m);
        }
        if (words.Count > 0 && words[^1] is var end && end.Groups["string"].Success && end.Index + end.Length == caret && !IsClosed(end.Value)) return null;

        var last = words.Count - 1;
        var start = caret;
        var inBracket = false;
        if (last >= 0 && IsName(words[last]) && words[last].Index + words[last].Length == caret)
        {
            start = words[last].Index;
            inBracket = words[last].Value[0] == '[';
            last--;
        }

        var names = new List<string>();
        while (last >= 0 && words[last].Value == ".")
        {
            last--;
            if (last >= 0 && IsName(words[last])) names.Insert(0, NameOf(words[last--]));
            else names.Insert(0, string.Empty);   // Northwind..Customers
        }

        return new OfflineCompletionPlace(start, names, ObjectsAfter(Keyword(words, last), Keyword(words, last - 1)), inBracket);
    }

    /// <summary>
    /// The table that <paramref name="name"/> stands for in the caret's statement, as <c>schema.table</c>, or null. The engine's
    /// own reading of an unfinished statement (<see cref="TokenBasedAliasExtractor"/>) on the statement alone: it ends one only
    /// at a semicolon.
    /// </summary>
    public string? TableOf(string name, string text, int caret, Func<string, IList<TSqlParserToken>> tokenize)
    {
        // Without the name being typed: one with an open bracket would swallow the FROM after it.
        var rest = text.Substring(caret);
        bool closed = rest.Length > 0 && (InBracket ? rest[0] == ']' : Start < caret && text[Start] == '"' && rest[0] == '"');
        if (closed) rest = rest.Substring(1);
        var tokens = tokenize(text.Substring(0, Start) + " " + rest);

        int from = 0, to = tokens.Count, depth = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var type = tokens[i].TokenType;
            if (type == TSqlTokenType.LeftParenthesis) depth++;
            else if (type == TSqlTokenType.RightParenthesis) depth = Math.Max(0, depth - 1);
            else if (type == TSqlTokenType.Go) depth = 0;
            var begins = type == TSqlTokenType.Go || (depth == 0
                && type is (TSqlTokenType.Select or TSqlTokenType.Insert or TSqlTokenType.Update or TSqlTokenType.Delete or TSqlTokenType.Merge));
            if (!begins) continue;

            if (tokens[i].Offset < Start) from = i;
            else { to = i; break; }
        }

        return TokenBasedAliasExtractor.Extract(tokens.Skip(from).Take(to - from).ToList(), Start).TryGetValue(name, out var table) ? table : null;
    }

    private static IReadOnlyCollection<DbObjectType>? ObjectsAfter(string word, string wordBefore) => word switch
    {
        "FROM" when wordBefore == "DELETE" => Writable,
        "FROM" when wordBefore == "DISTINCT" => null,   // a IS DISTINCT FROM b
        "FROM" or "JOIN" => Readable,
        "UPDATE" when wordBefore is "THEN" or "FOR" or "ON" or "AFTER" or "," => null,   // MERGE's, a cursor's, a key's, a trigger's
        "MERGE" when wordBefore is "INNER" or "LEFT" or "RIGHT" or "FULL" or "OUTER" or "(" => null,   // a join hint
        "INTO" or "UPDATE" or "MERGE" => Writable,
        "TABLE" when wordBefore is "RETURNS" or "AS" || wordBefore.StartsWith('@') => null,   // a type, not a table's name
        "TABLE" => Tables,
        _ => null,
    };

    /// <summary>The word in capitals; a name in brackets or quotes is never a keyword.</summary>
    private static string Keyword(List<Match> words, int index) =>
        index < 0 || words[index].Groups["quoted"].Success ? string.Empty : words[index].Value.ToUpperInvariant();

    private static bool IsName(Match m) => m.Groups["word"].Success || m.Groups["quoted"].Success;

    private static bool IsClosed(string literal) => literal.Length > 1 && literal.Count(c => c == '\'') % 2 == 0;

    private static string NameOf(Match m)
    {
        if (!m.Groups["quoted"].Success) return m.Value;
        var close = m.Value[0] == '[' ? "]" : "\"";
        var inner = m.Value.Substring(1);
        if (inner.EndsWith(close, StringComparison.Ordinal)) inner = inner.Substring(0, inner.Length - 1);
        return inner.Replace(close + close, close);
    }
}
