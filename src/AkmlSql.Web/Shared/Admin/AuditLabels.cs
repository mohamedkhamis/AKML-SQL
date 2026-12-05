namespace AkmlSql.Web.Shared.Admin;

/// <summary>
/// Live QA cycle 2 (M10): the audit log's event and outcome ids in words, and the groups the Activity filter offers them in.
/// The ids are the engine's (<c>AuditEvents</c>, <c>AuditOutcomes</c>) and stay in the CSV export; an id not known here is
/// shown as it is, so a newer engine's events still read.
/// </summary>
public static class AuditLabels
{
    public sealed record EventGroup(string Title, IReadOnlyList<(string Id, string Label)> Events);

    public static readonly IReadOnlyList<EventGroup> Groups = new EventGroup[]
    {
        new("Sign-in and sessions", new[]
        {
            ("sign_in", "Signed in"), ("sign_out", "Signed out"), ("session.ended", "Session ended"),
            ("account.locked", "Account locked"), ("account.unlocked", "Account unlocked"), ("password.changed", "Password changed"),
            ("password.reset", "Password reset"), ("password.change_required", "Password change required"),
        }),
        new("Accounts and roles", new[]
        {
            ("user.created", "User added"), ("user.updated", "User changed"), ("user.disabled", "User disabled"),
            ("user.enabled", "User enabled"), ("user.deleted", "User deleted"), ("role.created", "Role added"),
            ("role.updated", "Role changed"), ("role.deleted", "Role deleted"),
        }),
        new("Connections and folders", new[]
        {
            ("connection.created", "Connection added"), ("connection.updated", "Connection changed"),
            ("connection.deleted", "Connection deleted"), ("connection.grants_changed", "Connection access changed"),
            ("folder.created", "Shared folder added"), ("folder.deleted", "Shared folder deleted"),
            ("folder.grants_changed", "Folder access changed"),
        }),
        new("Statements", new[]
        {
            ("statement.run", "Statement run"), ("statement.refused", "Statement refused"), ("grid.applied", "Grid edits applied"),
        }),
        new("Team mode and backups", new[]
        {
            ("policy.changed", "Policy changed"), ("team.enabled", "Team mode turned on"), ("team.disabled", "Team mode turned off"),
            ("backup.made", "Backup made"), ("backup.failed", "Backup failed"), ("backup.restored", "Backup restored"),
            ("backup.downloaded", "Backup downloaded"),
        }),
        new("Reviews and exports", new[]
        {
            ("review.history", "History reviewed"), ("review.library", "Saved queries reviewed"), ("review.query", "Saved query opened"),
            ("audit.exported", "Audit log exported"),
        }),
    };

    private static readonly Dictionary<string, string> Events =
        Groups.SelectMany(g => g.Events).ToDictionary(e => e.Id, e => e.Label, StringComparer.Ordinal);

    private static readonly Dictionary<string, string> Outcomes = new(StringComparer.Ordinal)
    {
        ["succeeded"] = "Succeeded", ["failed"] = "Failed", ["refused"] = "Refused", ["started"] = "Started",
        ["cancelled"] = "Cancelled", ["timed_out"] = "Timed out", ["unknown"] = "Unknown",
    };

    /// <summary>The event in words; an unknown id as it is.</summary>
    public static string Event(string? id) => id != null && Events.TryGetValue(id, out var label) ? label : id ?? string.Empty;

    /// <summary>The outcome in words; an unknown id as it is.</summary>
    public static string Outcome(string? id) => id != null && Outcomes.TryGetValue(id, out var label) ? label : id ?? string.Empty;
}
