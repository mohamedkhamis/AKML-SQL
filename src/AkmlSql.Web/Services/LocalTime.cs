using System;
using System.Globalization;

namespace AkmlSql.Web.Services;

/// <summary>
/// UI test 2026-12-29 (VA-3): how a member page writes a moment — year first, 24-hour clock, in the reader's own time zone.
/// The app runs with the invariant culture, so <c>ToString("g")</c> put the month first for everybody and 3 December read as
/// 12 March. Administration, and a page that shows another person's data for review, use <c>AdminTime</c> (UTC, and said so).
/// </summary>
public static class LocalTime
{
    /// <summary><c>2026-12-29 19:56</c>; <paramref name="none"/> when there is no moment.</summary>
    public static string Stamp(DateTimeOffset? at, string none = "") => Write(at, "yyyy-MM-dd HH:mm", none, TimeZoneInfo.Local);

    /// <summary><c>2026-12-29 19:56:07</c>, where the order within a minute matters.</summary>
    public static string Seconds(DateTimeOffset? at, string none = "") => Write(at, "yyyy-MM-dd HH:mm:ss", none, TimeZoneInfo.Local);

    /// <summary><c>2026-12-29</c>.</summary>
    public static string Day(DateTimeOffset? at, string none = "") => Write(at, "yyyy-MM-dd", none, TimeZoneInfo.Local);

    internal static string Write(DateTimeOffset? at, string format, string none, TimeZoneInfo zone) =>
        at is { } value ? TimeZoneInfo.ConvertTime(value, zone).ToString(format, CultureInfo.InvariantCulture) : none;
}
