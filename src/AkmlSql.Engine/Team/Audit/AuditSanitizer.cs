using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AkmlSql.Engine.Team.Audit;

/// <summary>
/// Defense at the audit boundary, shared by initial writes and completion details. It removes a secret's value and nothing
/// else: the audit is the record of what ran (spec 048 FR-046), so no text a user can choose may take the rest of a
/// statement with it (review R09).
/// </summary>
internal static partial class AuditSanitizer
{
    private const string Mark = "[redacted]";
    private const int MaxDepth = 4;

    /// <summary>A name that ends in one of these holds a secret: PASSWORD, OLD_PASSWORD, @rmtpassword, @passwd, Pwd, SECRET.</summary>
    private static readonly string[] SecretNames = { "password", "passwd", "pwd", "secret" };

    /// <summary>
    /// The value after a secret name, for text that is not SQL: <c>name = value</c> (quoted, or one unquoted token that stops at
    /// white space, a comma, a semicolon, a closing parenthesis or a quote) and <c>name 'value'</c> (PostgreSQL's
    /// <c>PASSWORD '…'</c>, <c>IDENTIFIED BY '…'</c>). The name has no left boundary, so OLD_PASSWORD and @rmtpassword match
    /// (review R28), and must end where it does, so password_hash does not. No part can fail after a long match: linear time.
    /// </summary>
    [GeneratedRegex("""(?<k>password|passwd|pwd|secret)(?<s>(?>\s*)=(?>\s*))(?<v>[ne]?'(?:[^']|'')*(?:'|\z)|"(?:[^"]|"")*(?:"|\z)|[^\s,;)'"]+)|(?<k>password|passwd|pwd|secret|identified\s+by)(?<s>(?>\s*))(?<v>[ne]?'(?:[^']|'')*(?:'|\z))""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Credentials();

    /// <summary>Names, addresses, messages and details strings: text that is not run.</summary>
    internal static string? Text(string? value) =>
        value == null || !MentionsSecret(value) ? value : Credentials().Replace(value, "${k}${s}" + Mark);

    /// <summary>
    /// Statement text. The text is read as the server reads it (literals, quoted names, comments), and only a literal that
    /// follows a secret name is a value: a string, or a hexadecimal number (<c>PASSWORD = 0x… HASHED</c>). A variable, a name or
    /// a decimal number after <c>@pwd =</c> stays, and so does whatever comes next, because a flat pattern cannot tell a value
    /// from the SQL behind a name that merely ends a literal or a comment (review R09). The content of a string literal is read
    /// again as SQL, for dynamic SQL, by the same rules: an unquoted value is never removed there either, because SQL needs no
    /// white space or separator after it (<c>@pwd=1/**/DELETE</c>), so a connection string's unquoted <c>Pwd=…</c> inside a
    /// literal is kept (contracts/ipc-team.md §6). A comment is not run, so it is cleaned as plain text. Where the end of a
    /// literal is not certain the rest is kept as written.
    /// </summary>
    internal static string? Statement(string? value, bool postgres = false) =>
        value == null || !MentionsSecret(value) ? value : Scan(value, postgres, depth: 0);

    private static bool MentionsSecret(ReadOnlySpan<char> text)
    {
        foreach (var name in SecretNames)
            if (text.Contains(name, StringComparison.OrdinalIgnoreCase)) return true;
        return text.Contains("identified", StringComparison.OrdinalIgnoreCase);
    }

    private static bool EndsWithSecret(ReadOnlySpan<char> name)
    {
        foreach (var secret in SecretNames)
            if (name.EndsWith(secret, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private static bool IsWord(char c) => char.IsLetterOrDigit(c) || c is '_' or '@' or '#' or '$';

    /// <summary>One pass over <paramref name="text"/>. Returns <paramref name="text"/> itself when nothing was removed.</summary>
    private static string Scan(string text, bool postgres, int depth)
    {
        StringBuilder? output = null;
        var copied = 0;             // everything before this index is already in the output
        var armed = 0;              // 1: the last token was a secret name; 2: and an equals sign followed it
        var identified = false;     // IDENTIFIED, waiting for BY
        var noBracketEnd = false;   // no ']' is left: a later '[' needs no search
        var n = text.Length;
        var i = 0;

        void Replace(int start, int end, string with)
        {
            output ??= new StringBuilder(n);
            output.Append(text, copied, start - copied).Append(with);
            copied = end;
        }

        // A literal or quoted name that is not itself the value may hold SQL: read it again.
        void Inside(int start, int end, char quote)
        {
            if (depth >= MaxDepth || end <= start || !MentionsSecret(text.AsSpan(start, end - start))) return;
            var content = text.Substring(start, end - start);
            var doubled = quote == '\0' ? null : new string(quote, 2);
            var plain = doubled == null ? content : content.Replace(doubled, quote.ToString());
            var cleaned = Scan(plain, postgres, depth + 1);
            if (!ReferenceEquals(cleaned, plain)) Replace(start, end, doubled == null ? cleaned : cleaned.Replace(quote.ToString(), doubled));
        }

        // Comments are not run. A value in one goes; a comment mark never does, or the SQL after it would read as commented out.
        void Comment(int start, int end)
        {
            if (end <= start || !MentionsSecret(text.AsSpan(start, end - start))) return;
            var cleaned = CommentText(text.Substring(start, end - start));
            if (cleaned != null) Replace(start, end, cleaned);
        }

        // text[quote] is the opening quote; start is the prefix (N, E) or the quote. False: the end is not certain, stop.
        bool Literal(int start, int quote, bool escapes)
        {
            var j = quote + 1;
            var closed = false;
            while (j < n)
            {
                var c = text[j];
                if (escapes && c == '\\') { j += 2; continue; }
                if (c == '\'')
                {
                    // PostgreSQL with standard_conforming_strings off reads \' as an escaped quote.
                    if (postgres && !escapes && j - 1 > quote && text[j - 1] == '\\') return false;
                    if (j + 1 < n && text[j + 1] == '\'') { j += 2; continue; }
                    closed = true;
                    break;
                }
                j++;
            }
            var contentEnd = Math.Min(j, n);
            var end = closed ? j + 1 : n;
            if (armed != 0) Replace(start, end, Mark);
            else if (!escapes || text.AsSpan(quote + 1, contentEnd - quote - 1).IndexOf('\\') < 0) Inside(quote + 1, contentEnd, '\'');
            armed = 0; identified = false;
            i = end;
            return true;
        }

        while (i < n)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            var next = i + 1 < n ? text[i + 1] : '\0';
            var prefixed = next == '\'' && (c is 'N' or 'n' || (postgres && c is 'E' or 'e'));

            if (c == '-' && next == '-')
            {
                var end = text.AsSpan(i).IndexOfAny('\r', '\n');
                end = end < 0 ? n : i + end;
                Comment(i + 2, end);
                i = end;
                continue;
            }
            if (c == '/' && next == '*')
            {
                var end = BlockCommentEnd(text, i, out var closed);
                Comment(i + 2, closed ? end - 2 : end);
                i = end;
                continue;
            }
            if (c == '\'')
            {
                if (!Literal(i, i, escapes: false)) break;
                continue;
            }
            if (c == '"')
            {
                var end = QuotedEnd(text, i, '"', out var closed);
                var contentEnd = closed ? end - 1 : end;
                // A quoted name, or a string when QUOTED_IDENTIFIER is off: never the value here (EXEC @pwd = "procedure").
                Inside(i + 1, contentEnd, '"');
                armed = EndsWithSecret(text.AsSpan(i + 1, contentEnd - i - 1)) ? 1 : 0; identified = false;
                i = end;
                continue;
            }
            if (c == '[' && !postgres && !noBracketEnd)
            {
                var end = QuotedEnd(text, i, ']', out var closed);
                if (closed)
                {
                    armed = EndsWithSecret(text.AsSpan(i + 1, end - i - 2)) ? 1 : 0; identified = false;
                    i = end;
                    continue;
                }
                noBracketEnd = true;
            }
            if (c == '$' && postgres && DollarTagEnd(text, i) is > 0 and var tagEnd)
            {
                var tag = text.AsSpan(i, tagEnd - i);
                var close = text.AsSpan(tagEnd).IndexOf(tag, StringComparison.Ordinal);
                var bodyEnd = close < 0 ? n : tagEnd + close;
                var end = close < 0 ? n : bodyEnd + tag.Length;
                // The body is the value after PASSWORD; otherwise it is SQL (a function, a DO block) and is read as SQL.
                if (armed != 0) Replace(i, end, Mark);
                else Inside(tagEnd, bodyEnd, '\0');
                armed = 0; identified = false;
                i = end;
                continue;
            }
            if (char.IsAsciiDigit(c))
            {
                var j = i + 1;
                var hex = c == '0' && next is 'x' or 'X';
                if (hex) { j = i + 2; while (j < n && char.IsAsciiHexDigit(text[j])) j++; }
                else while (j < n && (char.IsAsciiDigit(text[j]) || text[j] == '.')) j++;
                // PASSWORD = 0x… HASHED. A decimal number is no password, and 1DELETE is two tokens to SQL Server.
                if (hex && armed == 2) Replace(i, j, Mark);
                armed = 0; identified = false;
                i = j;
                continue;
            }
            if (IsWord(c))
            {
                if (prefixed)
                {
                    if (!Literal(i, i + 1, escapes: c is 'E' or 'e')) break;
                    continue;
                }
                var j = i + 1;
                while (j < n && IsWord(text[j])) j++;
                var word = text.AsSpan(i, j - i);
                armed = EndsWithSecret(word) || (identified && word.Equals("by", StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
                identified = word.Equals("identified", StringComparison.OrdinalIgnoreCase);
                i = j;
                continue;
            }
            if (c == '=' || (c == ':' && next == '='))
            {
                armed = armed == 1 ? 2 : 0; identified = false;
                i += c == ':' ? 2 : 1;
                if (i < n && text[i] == '>') i++;   // PostgreSQL named notation: password => '…'
                continue;
            }
            armed = 0; identified = false;
            i++;
        }

        if (output == null) return text;
        return output.Append(text, copied, n - copied).ToString();
    }

    /// <summary>The index after the closing <paramref name="close"/> (doubled inside means itself), or the end of the text.</summary>
    private static int QuotedEnd(string text, int start, char close, out bool closed)
    {
        for (var j = start + 1; j < text.Length; j++)
        {
            if (text[j] != close) continue;
            if (j + 1 < text.Length && text[j + 1] == close) { j++; continue; }
            closed = true;
            return j + 1;
        }
        closed = false;
        return text.Length;
    }

    /// <summary>Block comments nest in SQL Server and in PostgreSQL.</summary>
    private static int BlockCommentEnd(string text, int start, out bool closed)
    {
        var depth = 0;
        var j = start;
        while (j + 1 < text.Length)
        {
            if (text[j] == '/' && text[j + 1] == '*') { depth++; j += 2; }
            else if (text[j] == '*' && text[j + 1] == '/')
            {
                j += 2;
                if (--depth == 0) { closed = true; return j; }
            }
            else j++;
        }
        closed = false;
        return text.Length;
    }

    /// <summary>The index after a PostgreSQL dollar-quote tag (<c>$$</c>, <c>$body$</c>) that starts here, or -1.</summary>
    private static int DollarTagEnd(string text, int start)
    {
        var j = start + 1;
        if (j < text.Length && char.IsAsciiDigit(text[j])) return -1;   // $1 is a parameter
        while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_')) j++;
        return j < text.Length && text[j] == '$' ? j + 1 : -1;
    }

    /// <summary>Cleans a comment's text piece by piece between nested comment marks. Null: nothing was removed.</summary>
    private static string? CommentText(string body)
    {
        var output = new StringBuilder(body.Length);
        var changed = false;
        var at = 0;
        for (var j = 0; j <= body.Length; j++)
        {
            var mark = j + 1 < body.Length && ((body[j] == '/' && body[j + 1] == '*') || (body[j] == '*' && body[j + 1] == '/'));
            if (!mark && j < body.Length) continue;
            var piece = body.Substring(at, j - at);
            var cleaned = MentionsSecret(piece) ? Credentials().Replace(piece, "${k}${s}" + Mark) : piece;
            changed |= !ReferenceEquals(cleaned, piece);
            output.Append(cleaned);
            if (mark) { output.Append(body, j, 2); j++; }
            at = j + 1;
        }
        return changed ? output.ToString() : null;
    }

    internal static string? Details(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            var node = JsonNode.Parse(value);
            if (node is JsonValue v && v.TryGetValue<string>(out var text)) node = JsonValue.Create(Text(text));
            Clean(node);
            var result = node?.ToJsonString();
            // Details remain valid JSON; oversized details are omitted rather than cut through a JSON token.
            return result != null && Encoding.UTF8.GetByteCount(result) <= 65_536 ? result : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>The words that name a secret in details JSON (contracts/ipc-team.md §6).</summary>
    private static readonly string[] SecretProperties = { "password", "secret", "token", "passphrase" };

    /// <summary>
    /// A property named for a secret is removed unless its value cannot be one (review R10). A flag is never the secret
    /// (HasPassword, MustChangePassword). A number is kept when the name only describes the secret (PasswordMinLength), and
    /// removed when the name ends in the word itself (a numeric Token). Text, objects and arrays always go, so a secret
    /// written under a new name tomorrow is still caught.
    /// </summary>
    private static bool HoldsSecret(string key, JsonNode? value)
    {
        var named = false;
        var isTheSecret = false;
        foreach (var word in SecretProperties)
        {
            named |= key.Contains(word, StringComparison.OrdinalIgnoreCase);
            isTheSecret |= key.EndsWith(word, StringComparison.OrdinalIgnoreCase);
        }
        if (!named) return false;
        return value?.GetValueKind() switch
        {
            JsonValueKind.True or JsonValueKind.False => false,
            JsonValueKind.Number => isTheSecret,
            _ => true,
        };
    }

    private static void Clean(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(p => p.Key).ToArray())
            {
                if (HoldsSecret(key, obj[key])) obj.Remove(key);
                else if (obj[key] is JsonValue v && v.TryGetValue<string>(out var text)) obj[key] = Text(text);
                else Clean(obj[key]);
            }
        }
        else if (node is JsonArray array)
            for (var i = 0; i < array.Count; i++)
                if (array[i] is JsonValue v && v.TryGetValue<string>(out var text)) array[i] = Text(text);
                else Clean(array[i]);
    }

    internal static string? Limit(string? value, int bytes, out bool shortened)
    {
        shortened = value != null && Encoding.UTF8.GetByteCount(value) > bytes;
        if (!shortened) return value;
        var result = new StringBuilder();
        var used = 0;
        foreach (var rune in value!.EnumerateRunes())
        {
            if (used + rune.Utf8SequenceLength > bytes) break;
            result.Append(rune.ToString());
            used += rune.Utf8SequenceLength;
        }
        return result.ToString();
    }
}
