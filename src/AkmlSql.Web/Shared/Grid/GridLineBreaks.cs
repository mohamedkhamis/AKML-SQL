namespace AkmlSql.Web.Shared.Grid;

/// <summary>
/// UI test 2026-12-29, GR-2: the inline editor and line breaks. A browser hands every line break of a text area back as LF, so the
/// breaks the user did not touch are put back as the value had them (CR LF, LF or CR, also mixed in one value). A value that was
/// opened and left again is therefore no change.
/// </summary>
public static class GridLineBreaks
{
    private const string CrLf = "\r\n";
    private const string Lf = "\n";
    private const string Cr = "\r";

    public static bool Contains(string? text) => text != null && text.AsSpan().IndexOfAny('\r', '\n') >= 0;

    /// <summary>How many lines the text has; 1 without a line break.</summary>
    public static int Count(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 1;
        return Split(text).Breaks.Count + 1;
    }

    /// <summary>
    /// <paramref name="edited"/> (what the browser gave) with the line breaks of <paramref name="original"/>: the breaks before the
    /// first and after the last changed line stay as they were, one the user added is written like most of the value's own, and LF,
    /// as in the query editor, when the value had none.
    /// </summary>
    public static string Restore(string original, string edited)
    {
        var after = Split(edited);
        if (after.Breaks.Count == 0) return edited;
        var before = Split(original);
        if (before.Breaks.Count == 0) return string.Join(Lf, after.Lines);

        string usual = Usual(before.Breaks);
        int shared = Math.Min(before.Breaks.Count, after.Breaks.Count);
        // A break belongs to the line it ends: count the untouched lines from the top, then from the bottom.
        int top = 0;
        while (top < shared && before.Lines[top] == after.Lines[top]) top++;
        int bottom = 0;
        while (bottom < shared - top && before.Lines[^(bottom + 1)] == after.Lines[^(bottom + 1)]) bottom++;

        var text = new System.Text.StringBuilder(edited.Length + after.Breaks.Count);
        bool sameCount = before.Breaks.Count == after.Breaks.Count;
        for (int i = 0; i < after.Lines.Count; i++)
        {
            text.Append(after.Lines[i]);
            if (i == after.Breaks.Count) break;
            int fromEnd = after.Breaks.Count - 1 - i;
            text.Append(sameCount || i < top ? before.Breaks[i] : fromEnd < bottom ? before.Breaks[^(fromEnd + 1)] : usual);
        }
        return text.ToString();
    }

    private static string Usual(IReadOnlyList<string> breaks) =>
        breaks.GroupBy(b => b, StringComparer.Ordinal).OrderByDescending(g => g.Count()).First().Key;

    private static (List<string> Lines, List<string> Breaks) Split(string text)
    {
        var lines = new List<string>();
        var breaks = new List<string>();
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n')) continue;
            string found = text[i] == '\n' ? Lf : i + 1 < text.Length && text[i + 1] == '\n' ? CrLf : Cr;
            lines.Add(text[start..i]);
            breaks.Add(found);
            i += found.Length - 1;
            start = i + 1;
        }
        lines.Add(text[start..]);
        return (lines, breaks);
    }
}
