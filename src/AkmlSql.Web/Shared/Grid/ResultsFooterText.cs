using System.Globalization;
using AkmlSql.Core.Ipc.Messages;

namespace AkmlSql.Web.Shared.Grid;

/// <summary>
/// UI review 2026-12-03 (EG12) — the words under a result set: how many rows it shows, and how many the row cap left out. They
/// use the number format of the set header and the status bar ("1,000 rows"); the footer said "showing 1000 rows" beside them,
/// and wrote the engine's exact count of omitted rows as "~3704+", approximate and a minimum at once.
/// </summary>
public static class ResultsFooterText
{
    /// <summary>
    /// The engine stops counting the rows over the cap at this many (ResultSetReader / PgResultSetReader <c>MaxOmittedCount</c>), so
    /// a count this large is a lower bound; below it the count is exact.
    /// </summary>
    public const int OmittedCountCeiling = 10_000;

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>"showing 1,000 rows".</summary>
    public static string Showing(int rows) => $"showing {rows.ToString("N0", Inv)} row{(rows == 1 ? string.Empty : "s")}";

    /// <summary>The cap's note: "3,704 more rows were not fetched", "10,000 or more rows …", or "more rows …" when the count is unknown.
    /// <paramref name="oneOfSeveral"/>: the results of a run share the room there is, so a small one after a large one can be the one that is cut.</summary>
    public static string Capped(ExecuteResultSet set, bool oneOfSeveral = false)
    {
        int omitted = set.RowsOmitted;
        string what = omitted <= 0 ? "more rows were not fetched"
            : omitted >= OmittedCountCeiling ? $"{omitted.ToString("N0", Inv)} or more rows were not fetched"
            : omitted == 1 ? "1 more row was not fetched"
            : $"{omitted.ToString("N0", Inv)} more rows were not fetched";
        return $"{what}: {(set.CutBySize ? (oneOfSeveral ? $"{Together} too large to fetch whole, so {FewerStatements}" : "the result is too large to fetch whole, so " + FewerColumns)
            : AtTheMost(set) ? $"{MostRows} is the most one result can have, so select fewer rows" : RaiseRows)}";
    }

    /// <summary>What the file holds of a result that was cut, for the question before it is saved.</summary>
    public static string SavedPart(ExecuteResultSet set, bool oneOfSeveral = false) =>
        (!set.CutBySize ? "The result was cut at the row limit"
            : oneOfSeveral ? "The results of the run were together too large to fetch whole" : "The result was too large to fetch whole")
        + $": only the {set.Rows.Length.ToString("N0", Inv)} row{(set.Rows.Length == 1 ? string.Empty : "s")} shown will be saved.";

    // A higher row limit helps only a result that the row limit cut, and only below the most one result can have.
    private const string RaiseRows = "raise rows in the toolbar to fetch more";
    private const string FewerColumns = "select fewer or shorter columns";
    private const string Together = "the results of this run are together";
    private const string FewerStatements = FewerColumns + ", or run fewer statements at once";
    private static readonly string MostRows = ExecuteLimits.MaxRowsCeiling.ToString("N0", Inv);

    private static bool AtTheMost(ExecuteResultSet set) => !set.CutBySize && set.Rows.Length >= ExecuteLimits.MaxRowsCeiling;

    /// <summary>UI test 2026-12-29, ER-2: the same for a whole run, for the status bar's tooltip; null when every row was fetched.</summary>
    public static string? CappedRun(IReadOnlyList<ExecuteResultSet> sets)
    {
        var cut = Enumerable.Range(0, sets.Count).Where(i => sets[i].Truncated).ToArray();
        if (cut.Length == 0) return null;
        if (sets.Count == 1) return Capped(sets[0]) is var one ? char.ToUpperInvariant(one[0]) + one[1..] + "." : null;
        string which = cut.Length == 1 ? $"Result {cut[0] + 1} of {sets.Count} is"
            : cut.Length < sets.Count ? $"{cut.Length} of {sets.Count} results are"
            : sets.Count == 2 ? "Both results are" : $"All {sets.Count} results are";
        var bySize = cut.Count(i => sets[i].CutBySize);
        var atTheMost = cut.Count(i => AtTheMost(sets[i]));
        return bySize == cut.Length ? $"{which} cut because {Together} too large to fetch whole: {FewerStatements}."
            : atTheMost == cut.Length ? $"{which} cut at {MostRows} rows, the most one result can have: select fewer rows."
            : bySize + atTheMost > 0 ? $"{which} cut: under each result it says why."
            : $"{which} cut at the row limit: {RaiseRows}.";
    }
}
