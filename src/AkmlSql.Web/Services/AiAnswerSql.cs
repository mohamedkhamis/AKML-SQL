using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AkmlSql.Web.Services;

/// <summary>What a piece of a plain answer is, and so how the panel shows it.</summary>
internal enum AiAnswerPart
{
    /// <summary>Text: shown as markdown.</summary>
    Prose,

    /// <summary>A script: a code block with Copy and Insert.</summary>
    Sql,

    /// <summary>Has SQL in it, but where it starts or ends is not clear: a code block as written, with Copy alone.</summary>
    Unclear,
}

/// <summary>
/// UI test 2026-12-29 (AI-9): finds the SQL in an answer that has no code fences. Two mistakes matter: a sentence offered for Insert, and
/// a query shown as markdown, which changes it (<c>* 2</c> becomes a bullet). A script therefore starts only where a statement does by its
/// grammar, not by its first word ("Use a date range…", "Set the table name…"), and what stays unclear is shown exactly as written.
/// Works for both dialects without a parser: the browser has none for PostgreSQL, and an answer may be cut off or slightly wrong.
/// </summary>
internal static class AiAnswerSql
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline;

    // Matched against masked text (see Mask): a quoted name is letters there, a string is '000', a comment is blank.
    private const string Name = @"[\w.#@$]+";
    private const string Top = @"(?:TOP\s*\([^)]*\)\s*(?:PERCENT\s+)?)?";
    private const string ObjectKind =
        @"(?:TABLE|INDEX|VIEW|PROC|PROCEDURE|FUNCTION|TRIGGER|SCHEMA|SEQUENCE|TYPE|STATISTICS|DATABASE|USER|ROLE|LOGIN|SYNONYM|EXTENSION|DOMAIN|POLICY|RULE" +
        @"|AGGREGATE|SERVER|CATALOG|SCHEME|KEY|CONSTRAINT|AUTHORIZATION|SYSTEM|DEFAULT|PUBLICATION|SUBSCRIPTION|COLLATION)";
    private const string ObjectModifiers =
        @"(?:(?:UNIQUE|CLUSTERED|NONCLUSTERED|COLUMNSTORE|PRIMARY|XML|SPATIAL|FULLTEXT|TEMP|TEMPORARY|GLOBAL|LOCAL|UNLOGGED|FOREIGN|EXTERNAL|MATERIALIZED" +
        @"|RECURSIVE|EVENT|PARTITION|SECURITY|DEFAULT)\s+)*";

    /// <summary>What has to follow the word that starts a statement, for the words that also start sentences.</summary>
    private static readonly Dictionary<string, Regex> Statements = new Dictionary<string, string>
    {
        ["SELECT"] = @"\s*\z|\s*\(|\s*\*\s*(?:\z|[,;)]|FROM\b|INTO\b|WHERE\b)|\s+[^\s*]",
        ["WITH"] = $@"\s+(?:RECURSIVE\s+)?{Name}\s*(?:\([^)]*\)\s*)?AS\s*(?:(?:NOT\s+)?MATERIALIZED\s*)?\(|\s+XMLNAMESPACES\s*\(",
        ["INSERT"] = $@"\s+{Top}(?:INTO\s+)?{Name}\s*(?:AS\s+\w+\s*)?(?:WITH\s*\([^)]*\)\s*)?(?:\(|(?:VALUES|SELECT|WITH|DEFAULT|EXEC|EXECUTE|OUTPUT|OVERRIDING|TABLE)\b)",
        ["UPDATE"] = $@"\s+STATISTICS\s+\w|\s+{Top}(?:ONLY\s+)?{Name}\s+(?:(?:AS\s+)?\w+\s+)?(?:WITH\s*\([^)]*\)\s*)?SET\s+[\w@(]",
        ["DELETE"] = $@"\s+{Top}(?:FROM\s+)?(?:ONLY\s+)?{Name}[ \t]*(?:\z|;|\n|(?:(?:AS\s+)?\w+\s+)?(?:FROM|WHERE|OUTPUT|USING|RETURNING|WITH)\b)",
        ["MERGE"] = $@"\s+{Top}(?:INTO\s+)?{Name}\b.*?\bUSING\b",
        ["CREATE"] = $@"\s+(?:OR\s+(?:ALTER|REPLACE)\s+)?{ObjectModifiers}{ObjectKind}\s+\S",
        ["ALTER"] = $@"\s+{ObjectModifiers}{ObjectKind}\s+\S",
        ["DROP"] = $@"\s+{ObjectModifiers}{ObjectKind}\s+\S",
        ["SET"] = @"\s+(?:@\w|[\w.]+\s*=|(?:LOCAL|SESSION|TRANSACTION|STATISTICS|IDENTITY_INSERT|ROWCOUNT|LANGUAGE|DATEFORMAT|DATEFIRST|LOCK_TIMEOUT|DEADLOCK_PRIORITY" +
                  @"|CONTEXT_INFO|TEXTSIZE|ROLE|TIME|CONSTRAINTS|search_path)\s+[\w']|[\w, ]+\s(?:ON|OFF)[ \t]*(?:;|\z|\n)|\w+\s+(?-i:TO)\s)",
        ["IF"] = $@"\s*(?:NOT\s+)?(?:\(|EXISTS\s*\(|@|{Name}\s*[(=<>!]|{Name}\s+(?:IS|IN|LIKE|BETWEEN|NOT)\s+(?:NULL\b|NOT\s|\(|N?'))",
        ["WHILE"] = $@"\s*(?:NOT\s+)?(?:\(|EXISTS\s*\(|@|{Name}\s*[(=<>!])",
        ["BEGIN"] = @"[ \t]*(?:;|\z|\n)|\s+(?:TRY|TRAN|TRANSACTION|WORK|ATOMIC|ISOLATION|SELECT|INSERT|UPDATE|DELETE|MERGE|SET|DECLARE|EXEC|IF|PRINT)\b",
        ["DECLARE"] = @"[ \t]*(?:\z|\n)|\s+@|\s+\w+\s+\w",
        ["DO"] = @"\s+(?:\$|LANGUAGE\b)",
        ["EXPLAIN"] = @"\s*(?:\(|(?:ANALYZE|VERBOSE|SELECT|INSERT|UPDATE|DELETE|WITH)\b)",
        ["VALUES"] = @"\s*\(",
        ["TABLE"] = $@"\s+{Name}\s*(?:;|\z)",
        ["COPY"] = $@"\s*(?:\(|{Name}\s*(?:\([^)]*\)\s*)?(?:FROM|TO)\b)",
        ["PRINT"] = @"\s*(?:\(|N?'|@|\w+\()",
        ["RAISERROR"] = @"\s*\(",
        ["THROW"] = @"\s*(?:;|\z|\d|@)",
    }.ToDictionary(s => s.Key, s => new Regex($@"\A(?:{s.Value})", Options), StringComparer.OrdinalIgnoreCase);

    /// <summary>Statement words that take almost anything: they count when they are written as SQL is, USE or use, not Use.</summary>
    private static readonly HashSet<string> LooseStatements = Words(
        "USE EXEC EXECUTE CALL TRUNCATE GRANT REVOKE DENY ANALYZE VACUUM REINDEX REFRESH CLUSTER DBCC BACKUP RESTORE BULK KILL CHECKPOINT WAITFOR RETURN " +
        "OPEN FETCH CLOSE DEALLOCATE COMMIT ROLLBACK SAVE SAVEPOINT RELEASE START LOCK RESET SHOW COMMENT LISTEN NOTIFY PREPARE DISABLE ENABLE GO");

    /// <summary>Words a line inside a statement starts with.</summary>
    private static readonly HashSet<string> Clauses = Words(
        "FROM WHERE GROUP ORDER HAVING JOIN INNER LEFT RIGHT FULL CROSS OUTER NATURAL LATERAL ON AND OR NOT IN LIKE BETWEEN EXISTS UNION EXCEPT INTERSECT ALL DISTINCT TOP " +
        "LIMIT OFFSET FOR OPTION AS LANGUAGE END ELSE ELSIF ELSEIF THEN WHEN CASE OUTPUT INTO USING RETURNING WINDOW PARTITION CONSTRAINT PRIMARY FOREIGN " +
        "INCLUDE CATCH TRY EXCEPTION LOOP RAISE PERFORM TABLESPACE PIVOT UNPIVOT APPLY BREAK CONTINUE GOTO");

    private static readonly Regex FirstWord = new(@"\A\w+", RegexOptions.CultureInvariant);

    /// <summary>The clauses that show a piece of a query where no statement was found.</summary>
    private static readonly HashSet<string> MainClauses = Words("FROM WHERE GROUP ORDER HAVING JOIN UNION");

    /// <summary>Words of English that a line of SQL does not hold outside its strings, names and comments.</summary>
    private static readonly Regex English = new(
        @"(?<![\w.@#])(?:the|this|that|these|those|you|your|which|because|instead|should|would|could|cannot|is(?!\s+(?:not\s+)?(?:null|distinct|true|false|unknown|json|document|normalized|of)\b))(?![\w.])",
        Options);

    private static readonly Regex SentenceEnd = new(@"[\p{L}\d)\]'""%][.!?؟]\z", RegexOptions.CultureInvariant);

    private static readonly Regex PlainWords = new(@"\A\p{L}[\p{L}\d'’-]*(?:,? [\p{L}\d][\p{L}\d'’-]*){2,}", RegexOptions.CultureInvariant);

    /// <summary>"in place": two words in a row that no name or keyword of a statement written as Use or Exec is.</summary>
    private static readonly Regex Phrase = new(@"(?: \p{Ll}+){2}", RegexOptions.CultureInvariant);

    /// <summary>"SELECT list narrowed to needed columns": words behind a keyword, not SQL.</summary>
    private static readonly Regex Described = new(@"\A\p{Lu}{2,}(?: \p{L}*\p{Ll}[\p{L}'’-]*){3,}(?:[ .,:]|\z)", RegexOptions.CultureInvariant);

    /// <summary>"Note: …", "Changes made: …".</summary>
    private static readonly Regex LeadIn = new(@"\A\p{Lu}\p{Ll}+(?: \p{L}+){0,3}: ", RegexOptions.CultureInvariant);

    private static readonly Regex ListMarker = new(@"\A {0,3}(?:[-*•]|\d{1,2}[.)])\s+", RegexOptions.CultureInvariant);

    private static readonly Regex Markup = new(@"\A(?:[-*•>]\s+|\d{1,2}[.)]\s+|#{1,6}\s+|[*_(]+)", RegexOptions.CultureInvariant);

    private static HashSet<string> Words(string words) => new(words.Split(' '), StringComparer.OrdinalIgnoreCase);

    /// <summary>Cuts the lines into prose and scripts. Nothing is lost, but for the number or bullet in front of a statement in a list.</summary>
    public static IEnumerable<(AiAnswerPart Part, string Text)> Split(IReadOnlyList<string> lines)
    {
        var part = new List<string>();
        var sql = false;
        var state = new Mask();
        var last = string.Empty;   // the last line of the script that is not empty, masked

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var starts = StatementAt(lines, i, out var marker) && (!sql ? AtStart(lines, i) || marker > 0 : marker > 0 && state.IsClosed);
            if (starts || (sql && state.IsClosed && IsProse(lines, i, last)))
            {
                if (part.Count > 0) yield return Finish(part, sql);
                part.Clear();
                sql = starts;
                state = new Mask();
                last = string.Empty;
                if (starts) line = line.Substring(marker);
            }
            part.Add(line);
            if (!sql) continue;
            var masked = state.Next(line).Trim();
            if (masked.Length > 0) last = masked;
        }
        if (part.Count > 0) yield return Finish(part, sql);
    }

    private static (AiAnswerPart, string) Finish(List<string> lines, bool sql)
    {
        var text = string.Join("\n", lines);
        return (sql ? AiAnswerPart.Sql : lines.Any(LooksLikeSql) ? AiAnswerPart.Unclear : AiAnswerPart.Prose, text);
    }

    /// <summary>A line of prose starts a script only behind a gap or the end of a sentence, never in the middle of one.</summary>
    private static bool AtStart(IReadOnlyList<string> lines, int i) =>
        i == 0 || lines[i - 1].TrimEnd(' ', '\t', '*', '_') is "" or [.., ':' or '.' or ';' or '!'];

    /// <summary>True when a statement starts on line <paramref name="i"/>, comments before it included; <paramref name="marker"/> is the
    /// length of the number or bullet of a list in front of it.</summary>
    private static bool StatementAt(IReadOnlyList<string> lines, int i, out int marker)
    {
        marker = 0;
        var line = lines[i];
        if (string.IsNullOrWhiteSpace(line)) return false;
        if (ListMarker.Match(line) is { Success: true } item)
        {
            if (!char.IsLetter(line, Math.Min(item.Length, line.Length - 1))) return false;   // "- (SELECT …)" goes on with a sum
            marker = item.Length;
        }
        else if (!(char.IsLetter(line.TrimStart()[0]) || line.TrimStart() is ['(' or ';', ..] or ['-', '-', ..] or ['/', '*', ..])) return false;

        // Comments may be long, the rest of a statement tells its kind within a few lines.
        var mask = new Mask();
        var text = new StringBuilder();
        var seen = 0;
        for (var j = i; j < lines.Count && seen < 12; j++)
        {
            var masked = mask.Next(j == i ? line.Substring(marker) : lines[j]);
            if (text.Length == 0) masked = masked.TrimStart(' ', '\t', '(', ';');
            if (text.Length == 0 && masked.Trim().Length == 0) continue;
            text.Append(masked).Append('\n');
            seen++;
        }
        return IsStatement(text.ToString().TrimEnd());
    }

    private static bool IsStatement(string masked)
    {
        var word = FirstWord.Match(masked).Value;
        if (word.Length == 0) return false;
        var rest = masked.Substring(word.Length);
        var fits = Statements.TryGetValue(word, out var grammar) ? grammar.IsMatch(rest) : LooseStatements.Contains(word) && WrittenAsSql(word) && rest is "" or [' ' or '\t' or '\n' or ';' or '(', ..];
        if (!fits) return false;
        var line = masked.Split('\n')[0].TrimEnd();
        return !English.IsMatch(line) && !SentenceEnd.IsMatch(line) && !Described.IsMatch(line);
    }

    private static bool WrittenAsSql(string word) => word == word.ToUpperInvariant() || word == word.ToLowerInvariant();

    /// <summary>True when line <paramref name="i"/>, behind a script, is text about it. In doubt it stays with the script.</summary>
    /// <param name="last">The line of the script before it, masked.</param>
    private static bool IsProse(IReadOnlyList<string> lines, int i, string last)
    {
        if (string.IsNullOrWhiteSpace(lines[i])) return false;
        var complete = last.EndsWith(';') || last.Equals("GO", StringComparison.OrdinalIgnoreCase);
        var gap = string.IsNullOrWhiteSpace(lines[i - 1]);
        if (!complete && last.EndsWith(',')) return false;

        var line = new Mask().Next(lines[i]).TrimEnd();
        if (line.Length == 0 || line.EndsWith(';') || StatementAt(lines, i, out _)) return false;   // a comment is masked to nothing
        var text = Markup.Replace(line, string.Empty);
        if (text.Length == 0 || !char.IsLetter(text[0])) return false;
        var marked = text.Length < line.Length;
        text = text.Replace("**", string.Empty, StringComparison.Ordinal);
        var words = PlainWords.IsMatch(text);
        var english = English.IsMatch(text) || SentenceEnd.IsMatch(text) || EndsParagraphAsSentence(lines, i);

        var word = FirstWord.Match(text).Value;
        var isSqlWord = Clauses.Contains(word) || Statements.ContainsKey(word) || LooseStatements.Contains(word);
        // "Set the table name…" or "WHERE filters…" behind a finished statement; "FROM dbo.Orders" behind a gap is still the query.
        if (isSqlWord) return (complete || gap) && (english || ((words || Phrase.IsMatch(text)) && !WrittenAsSql(word) && (complete || !Clauses.Contains(word))));

        if (text.EndsWith(':') && !text.EndsWith("::", StringComparison.Ordinal)) return IntroducesText(lines, i, text);
        var sentence = char.IsUpper(text[0]) ? !WrittenAsSql(word) || word.Length == 1 : !char.IsLower(text[0]);   // a script without cases, as Arabic, has only sentences here
        if (complete || gap) return english || (marked && complete) || (sentence && (words || LeadIn.IsMatch(text)));
        return sentence && words && SentenceEnd.IsMatch(text);   // on the line right below the query
    }

    private static bool EndsParagraphAsSentence(IReadOnlyList<string> lines, int start)
    {
        var end = start;
        while (end + 1 < lines.Count && !string.IsNullOrWhiteSpace(lines[end + 1])) end++;
        return SentenceEnd.IsMatch(new Mask().Next(lines[end]).TrimEnd());
    }

    /// <summary>"What it does:" and "Notes:" in front of a list or a text; "retry:" is a label for GOTO.</summary>
    private static bool IntroducesText(IReadOnlyList<string> lines, int i, string text)
    {
        if (text.Contains(' ')) return true;
        var next = i + 1;
        while (next < lines.Count && string.IsNullOrWhiteSpace(lines[next])) next++;
        if (next >= lines.Count) return char.IsUpper(text[0]);
        return !StatementAt(lines, next, out _) && (ListMarker.IsMatch(lines[next]) || PlainWords.IsMatch(lines[next].TrimStart()));
    }

    /// <summary>SQL that was not found to be a script: a line that starts with one of its words in capitals and is no sentence.</summary>
    private static bool LooksLikeSql(string line)
    {
        var masked = new Mask().Next(line).Trim();
        if (masked.IndexOf(": ", StringComparison.Ordinal) is > 0 and < 40 and var colon) masked = masked.Substring(colon + 2);
        masked = ListMarker.Replace(masked, string.Empty);
        var word = FirstWord.Match(masked).Value;
        return word.Length > 1 && word == word.ToUpperInvariant() && (Statements.ContainsKey(word) || MainClauses.Contains(word) || LooseStatements.Contains(word))
               && masked.Length > word.Length && !English.IsMatch(masked) && !SentenceEnd.IsMatch(masked) && !Described.IsMatch(masked);
    }

    /// <summary>
    /// Reads a script line by line and gives it back with what is not code taken out: comments become spaces, the text of a string
    /// zeros, a quoted name letters. Keeps what is still open at the end of a line.
    /// </summary>
    internal sealed class Mask
    {
        private int _comment;
        private bool _string;
        private string? _dollar;
        private int _parentheses;

        /// <summary>No comment, string or parenthesis is open.</summary>
        public bool IsClosed => !InComment && !_string && _dollar == null && _parentheses == 0;

        public bool InComment => _comment > 0;

        public string Next(string line)
        {
            var text = new StringBuilder(line.Length);
            for (var i = 0; i < line.Length; i++)
            {
                var c = line[i];
                var next = i + 1 < line.Length ? line[i + 1] : '\0';
                if (_comment > 0 || (c == '/' && next == '*' && !_string && _dollar == null))
                {
                    if (c == '*' && next == '/') { _comment--; i++; text.Append("  "); }
                    else if (c == '/' && next == '*') { _comment++; i++; text.Append("  "); }
                    else text.Append(' ');
                }
                else if (_string)
                {
                    if (c == '\'') _string = false;
                    text.Append(c == '\'' ? c : '0');
                }
                else if (_dollar != null)
                {
                    if (string.CompareOrdinal(line, i, _dollar, 0, _dollar.Length) == 0)
                    {
                        text.Append(_dollar);
                        i += _dollar.Length - 1;
                        _dollar = null;
                    }
                    else text.Append('0');
                }
                else if (c == '-' && next == '-') break;
                else if (c == '\'' && !IsApostrophe(line, i)) { _string = true; text.Append(c); }
                else if (c is '[' or '"' && line.IndexOf(c == '[' ? ']' : '"', i + 1) is > 0 and var end)
                {
                    text.Append('x', end - i + 1);
                    i = end;
                }
                else if (c == '$' && Regex.Match(line.Substring(i), @"\A\$[A-Za-z_]*\$") is { Success: true } tag && (i == 0 || !char.IsLetterOrDigit(line[i - 1])))
                {
                    _dollar = tag.Value;
                    text.Append(_dollar);
                    i += _dollar.Length - 1;
                }
                else
                {
                    if (c == '(') _parentheses++;
                    else if (c == ')' && _parentheses > 0) _parentheses--;
                    text.Append(c);
                }
            }
            return text.ToString();
        }

        /// <summary>"doesn't", not N'text' or E'text'.</summary>
        private static bool IsApostrophe(string line, int i) =>
            i > 1 && i + 1 < line.Length && char.IsLetter(line[i - 1]) && char.IsLetter(line[i + 1]) && char.IsLetter(line[i - 2]);
    }
}
