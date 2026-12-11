using System.Globalization;

namespace AkmlSql.Web.Pages.Admin;

/// <summary>
/// Spec 048 (contracts/web-ui.md §10, review 2026-12-03 TA13): how every Administration page writes a moment — year first,
/// 24-hour clock, in UTC, and said so. The audit log is UTC by contract; Users and Backups used the local time in a
/// month-first format, so the same sign-in read two hours and one calendar apart on sibling pages.
/// </summary>
public static class AdminTime
{
    /// <summary>The zone every Administration page names, in a column header or after the value.</summary>
    public const string Zone = "UTC";

    /// <summary><c>2026-12-03 09:49</c>, for a cell under a header that names the zone; <paramref name="none"/> when there is no moment.</summary>
    public static string Stamp(DateTimeOffset? at, string none = "Never") =>
        at is { } value ? value.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : none;

    /// <summary><c>2026-12-03 09:49 UTC</c>, where no header names the zone.</summary>
    public static string StampWithZone(DateTimeOffset? at, string none = "Never") =>
        at is null ? none : Stamp(at) + " " + Zone;

    /// <summary><c>2026-12-03 09:49:20</c>: the audit log keeps the seconds, which order events of one minute.</summary>
    public static string Seconds(DateTimeOffset at) =>
        at.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
}
