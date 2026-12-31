using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace AkmlSql.Engine.Team.Library;

/// <summary>
/// UI test 2026-12-29, LQ-2: the few words of a saved query a search result shows. FTS5's own <c>snippet()</c> scores every hit
/// against every other one, so one data script full of the word (60,000 lines) kept a search busy for a minute. This reads a text
/// once, from the start, and stops at the first place that shows every word searched for.
/// </summary>
internal static class LibraryExcerpt
{
    private const int MaxWords = 12;
    private const int WordsBefore = 2;
    private const int MaxCharsBefore = 60;
    private const int MaxChars = 200;

    /// <summary>Words this close to each other are shown together.</summary>
    private const int Near = 80;

    /// <summary>The hits looked at for a place with more of the words, before the best one so far is taken.</summary>
    private const int MaxHits = 1_000;

    /// <summary>
    /// The excerpt of the first of <paramref name="columns"/> that shows the most of <paramref name="words"/> (as
    /// <see cref="LibraryStore.MatchExpression"/> reads them: each a prefix, any case, Latin letters with or without accents).
    /// </summary>
    public static string? Build(IEnumerable<string> words, params string?[] columns)
    {
        var terms = words.Select(w => w.Split('_', StringSplitOptions.RemoveEmptyEntries)).Where(parts => parts.Length > 0)
            .Select(parts => string.Join(@"(?>[^\p{L}\p{N}]+)", parts.Select(p => Regex.Escape(Fold(p)))))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string? from = null;
        (int Start, int End, int Found) best = default;
        if (terms.Length > 0)
        {
            var pattern = new Regex(@"(?<![\p{L}\p{N}])(?:" + string.Join("|", terms.Select(t => "(" + t + ")")) + ")",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            foreach (var column in columns)
            {
                if (string.IsNullOrEmpty(column)) continue;
                var place = BestPlace(pattern, Fold(column), terms.Length);
                if (place.Found <= best.Found) continue;
                (from, best) = (column, place);
                if (best.Found == terms.Length) break;
            }
        }
        // Found by a word this pattern reads differently from the index: the start of the text says what the query is.
        from ??= columns.FirstOrDefault(c => !string.IsNullOrEmpty(c));
        return from == null ? null : Cut(from, best.Start, best.End);
    }

    /// <summary>The first place with the most different words near each other; <c>Found</c> 0 when there is none.</summary>
    private static (int Start, int End, int Found) BestPlace(Regex pattern, string text, int terms)
    {
        (int Start, int End, int Found) best = default;
        var near = new List<(int Start, int End, int Term)>();
        var hits = 0;
        for (var match = pattern.Match(text); match.Success && hits < MaxHits; match = match.NextMatch(), hits++)
        {
            var term = 1;
            while (!match.Groups[term].Success) term++;
            near.Add((match.Index, match.Index + match.Length, 1 << term));
            near.RemoveAll(n => n.Start < match.Index - Near);
            // A word that comes again later in the window does not have to be shown twice.
            while (near.Skip(1).Any(n => n.Term == near[0].Term)) near.RemoveAt(0);
            var found = BitOperations.PopCount((uint)near.Aggregate(0, (all, n) => all | n.Term));
            if (found <= best.Found) continue;
            best = (near[0].Start, near[^1].End, found);
            if (found == terms) break;
        }
        return best;
    }

    /// <summary>A few whole words around <paramref name="start"/>–<paramref name="end"/>, with "…" where the text goes on.</summary>
    private static string Cut(string text, int start, int end)
    {
        var from = start;
        while (from > 0 && start - from < MaxCharsBefore && IsWord(text[from - 1])) from--;
        for (var n = 0; n < WordsBefore && from > 0; n++)
        {
            var at = from;
            while (at > 0 && start - at <= MaxCharsBefore && !IsWord(text[at - 1])) at--;
            while (at > 0 && start - at <= MaxCharsBefore && IsWord(text[at - 1])) at--;
            if (start - at > MaxCharsBefore) break;
            from = at;
        }

        var last = from + MaxChars;
        var to = Math.Min(end, last);
        while (to < text.Length && to < last && IsWord(text[to])) to++;
        for (var n = CountWords(text, from, to); n < MaxWords && to < text.Length; n++)
        {
            var at = to;
            while (at < text.Length && at <= last && !IsWord(text[at])) at++;
            while (at < text.Length && at <= last && IsWord(text[at])) at++;
            if (at > last) break;
            to = at;
        }
        // The words end the text but for its closing punctuation: that is no place to cut.
        var rest = to;
        while (rest < text.Length && rest < to + 3 && !IsWord(text[rest])) rest++;
        if (rest == text.Length) to = rest;
        if (to > from && to < text.Length && char.IsHighSurrogate(text[to - 1])) to--;
        return (from > 0 ? "…" : string.Empty) + text[from..to] + (to < text.Length ? "…" : string.Empty);
    }

    private static int CountWords(string text, int from, int to)
    {
        var count = 0;
        for (var i = from; i < to; i++)
            if (IsWord(text[i]) && (i == from || !IsWord(text[i - 1]))) count++;
        return count;
    }

    private static bool IsWord(char c) => c == '_' || char.IsLetterOrDigit(c);

    /// <summary>Accented Latin letters without their accents, as the index keeps them; every character stays at its place.</summary>
    private static string Fold(string text)
    {
        var first = text.AsSpan().IndexOfAnyInRange('\u00C0', '\u1EFF');
        if (first < 0) return text;
        return string.Create(text.Length, text, static (folded, original) =>
        {
            for (var i = 0; i < folded.Length; i++)
            {
                var c = original[i];
                folded[i] = c is (>= '\u00C0' and <= '\u024F') or (>= '\u1E00' and <= '\u1EFF')
                    ? c.ToString().Normalize(NormalizationForm.FormD)[0]
                    : c;
            }
        });
    }
}
