namespace AkmlSql.Engine.Team.Backup;

/// <summary>
/// The backup file is damaged or incomplete, and that is certain: a piece of it opened, so the passphrase is right, or its
/// layout is broken, which shows without one (UI test 2026-12-29, CC-3). A failure that does not say which is another exception.
/// </summary>
public sealed class DamagedBackupException(Exception? cause = null) : Exception("The backup file is damaged or incomplete.", cause);
