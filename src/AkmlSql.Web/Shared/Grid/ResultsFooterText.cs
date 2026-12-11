using System.Globalization;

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

    /// <summary>The cap's note: "3,704 more rows were not fetched", "10,000 or more rows …", or "more rows …" when the count is unknown.</summary>
    public static string Capped(int omitted)
    {
        string what = omitted <= 0 ? "more rows were not fetched"
            : omitted >= OmittedCountCeiling ? $"{omitted.ToString("N0", Inv)} or more rows were not fetched"
            : omitted == 1 ? "1 more row was not fetched"
            : $"{omitted.ToString("N0", Inv)} more rows were not fetched";
        return $"{what}: raise rows in the toolbar to fetch more";
    }
}
