namespace AkmlSql.Engine.Team.Audit;

/// <summary>
/// Spec 048 (T022, data-model §2): where Team mode records security events and statement runs. Every story writes its events
/// through this interface; an activated web store uses <c>AuditLog</c> (audit.db), while an unactivated or desktop store uses
/// <see cref="NullAuditLog"/>. An entry is never changed after it is written, except that a <c>statement.run</c> or
/// <c>grid.applied</c> written <c>started</c> before the run has its outcome completed once by <see cref="Complete"/>.
/// </summary>
public interface IAuditLog
{
    /// <summary>Records an event and returns its id (0 when nothing is recorded).</summary>
    long Write(AuditEvent auditEvent);

    /// <summary>Records what one action did to many, such as the sessions it ended. <c>AuditLog</c> writes them in one commit: all, or none
    /// and an exception.</summary>
    void WriteAll(IReadOnlyCollection<AuditEvent> auditEvents)
    {
        foreach (var auditEvent in auditEvents) Write(auditEvent);
    }

    /// <summary>Completes a <c>statement.run</c> or <c>grid.applied</c> entry written as <c>started</c>. Applies once; later calls are ignored.</summary>
    void Complete(long id, string outcome, long? rowsAffected, long? durationMs, string? details);
}

/// <summary>One audit entry as written. The time is the log's; secrets must never be put in any field.</summary>
public sealed record AuditEvent
{
    public required string Event { get; init; }

    public required string Outcome { get; init; }

    public string? UserId { get; init; }

    public string? Username { get; init; }

    public string? SourceAddress { get; init; }

    public string? Target { get; init; }

    /// <summary>JSON: before and after values, reasons, refusals. Never a password, token or connection string.</summary>
    public string? Details { get; init; }

    public string? ConnectionName { get; init; }

    public string? Server { get; init; }

    public string? Database { get; init; }

    public string? StatementText { get; init; }

    /// <summary>
    /// Which server ran <see cref="StatementText"/>. It is not stored: it only tells the sanitizer whose quoting rules the text
    /// follows (review R09). Without it the SQL Server rules are used.
    /// </summary>
    public AkmlSql.Core.DatabaseKind? StatementKind { get; init; }

    public long? RowsAffected { get; init; }

    public long? DurationMs { get; init; }
}

/// <summary>Records nothing for stores that have never activated Team mode and for desktop engines.</summary>
public sealed class NullAuditLog : IAuditLog
{
    public static readonly NullAuditLog Instance = new();

    public long Write(AuditEvent auditEvent) => 0;

    public void Complete(long id, string outcome, long? rowsAffected, long? durationMs, string? details)
    {
    }
}

/// <summary>Event names of the audit catalogue (contracts/ipc-team.md §6).</summary>
public static class AuditEvents
{
    public const string SignIn = "sign_in";
    public const string SignOut = "sign_out";
    public const string SessionEnded = "session.ended";
    public const string AccountLocked = "account.locked";
    public const string AccountUnlocked = "account.unlocked";
    public const string PasswordChanged = "password.changed";
    public const string PasswordReset = "password.reset";
    public const string PasswordChangeRequired = "password.change_required";
    public const string UserCreated = "user.created";
    public const string UserUpdated = "user.updated";
    public const string UserDisabled = "user.disabled";
    public const string UserEnabled = "user.enabled";
    public const string UserDeleted = "user.deleted";
    public const string RoleCreated = "role.created";
    public const string RoleUpdated = "role.updated";
    public const string RoleDeleted = "role.deleted";
    public const string ConnectionCreated = "connection.created";
    public const string ConnectionUpdated = "connection.updated";
    public const string ConnectionDeleted = "connection.deleted";
    public const string ConnectionGrantsChanged = "connection.grants_changed";
    public const string FolderCreated = "folder.created";
    public const string FolderDeleted = "folder.deleted";
    public const string FolderGrantsChanged = "folder.grants_changed";
    public const string PolicyChanged = "policy.changed";
    public const string TeamEnabled = "team.enabled";
    public const string TeamDisabled = "team.disabled";
    public const string BackupMade = "backup.made";
    public const string BackupFailed = "backup.failed";
    public const string BackupRestored = "backup.restored";
    public const string BackupDownloaded = "backup.downloaded";
    public const string BackupPassphraseChanged = "backup.passphrase_changed";
    public const string BackupFolderChanged = "backup.folder_changed";
    public const string ReviewHistory = "review.history";
    public const string ReviewLibrary = "review.library";
    public const string ReviewQuery = "review.query";
    public const string StatementRun = "statement.run";
    public const string StatementRefused = "statement.refused";
    public const string GridApplied = "grid.applied";
    public const string AuditExported = "audit.exported";

    /// <summary><c>support.{verb}</c>.</summary>
    public static string Support(string verb) => "support." + verb;
}

/// <summary>Outcome values (data-model §2).</summary>
public static class AuditOutcomes
{
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Refused = "refused";
    public const string Started = "started";
    public const string Cancelled = "cancelled";
    public const string TimedOut = "timed_out";
    public const string Unknown = "unknown";
}
