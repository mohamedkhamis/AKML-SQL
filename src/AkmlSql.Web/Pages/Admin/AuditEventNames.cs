namespace AkmlSql.Web.Pages.Admin;

/// <summary>
/// Spec 048 (contracts/web-ui.md §10, review 2026-12-03 TA7): the audit event names Activity offers beside its Events
/// filter, which takes catalogue names. A copy of the engine's catalogue (<c>AuditEvents</c> in
/// <c>src/AkmlSql.Engine/Team/Audit/IAuditLog.cs</c>; the web project does not reference the engine) used ONLY to suggest:
/// a typed name outside it is sent as typed, because the support tool writes <c>support.{verb}</c> names of its own.
/// </summary>
public static class AuditEventNames
{
    public static readonly IReadOnlyList<string> All = new[]
    {
        "sign_in", "sign_out", "session.ended", "account.locked", "account.unlocked",
        "password.changed", "password.reset", "password.change_required",
        "user.created", "user.updated", "user.disabled", "user.enabled", "user.deleted",
        "role.created", "role.updated", "role.deleted",
        "connection.created", "connection.updated", "connection.deleted", "connection.grants_changed",
        "folder.created", "folder.deleted", "folder.grants_changed",
        "policy.changed", "team.enabled", "team.disabled",
        "backup.made", "backup.failed", "backup.restored", "backup.downloaded",
        "backup.passphrase_changed", "backup.folder_changed",
        "review.history", "review.library", "review.query",
        "statement.run", "statement.refused", "grid.applied", "audit.exported",
    };
}
