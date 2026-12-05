using System.Text.Json;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Secrets;
using AkmlSql.Engine.Pairing;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Backup;

public sealed class NewerBackupSchemaException() : Exception("This backup needs a newer AKML SQL build.");

/// <summary>A completely authenticated archive staged beside the destination, with its raw key held only in memory.</summary>
public sealed class RestoreOperation : IDisposable
{
    private readonly TeamStoreLocation _location;
    private readonly string _stage;
    private readonly BackupPayload _payload;
    private readonly string _fileName;
    private readonly long _sizeBytes;
    public BackupHeader Header => _payload.Header;
    private RestoreOperation(TeamStoreLocation location, string stage, BackupPayload payload, string fileName, long sizeBytes)
        => (_location, _stage, _payload, _fileName, _sizeBytes) = (location, stage, payload, fileName, sizeBytes);

    public static RestoreOperation Prepare(TeamStoreLocation location, string file, string passphrase)
    {
        var root = BackupService.CanonicalFolder(location.Root);
        if (!Path.IsPathFullyQualified(location.Root) || Path.GetDirectoryName(root) is not { } parent ||
            !string.Equals(Path.GetFileName(root), "team", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Restore requires a canonical Team store.");
        var stage = Path.Combine(parent, ".team-restore-" + Guid.NewGuid().ToString("N"));
        BackupPayload? payload = null;
        try
        {
            payload = BackupArchive.ExtractVerified(file, passphrase, stage, folder =>
            {
                if (location.IsServiceDefault) { SecureDirectory.EnsureSecured(parent); SecureDirectory.EnsureSecured(folder); }
                else Directory.CreateDirectory(folder);
            });
            if (payload.Header.StoreSchemaVersion > TeamStore.SchemaVersion) throw new NewerBackupSchemaException();
            foreach (var name in new[] { "team.db", "audit.db", "history.db" })
            {
                using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = Path.Combine(stage, name), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
                connection.Open(); using var command = connection.CreateCommand(); command.CommandText = "PRAGMA integrity_check";
                if (!Equals(command.ExecuteScalar(), "ok")) throw new InvalidDataException("Backup database integrity check failed.");
                if (name == "team.db")
                {
                    command.CommandText = "SELECT value FROM metadata WHERE key='schema_version'";
                    if (Convert.ToString(command.ExecuteScalar()) != payload.Header.StoreSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture))
                        throw new InvalidDataException("Backup schema does not match its header.");
                }
            }
            var archive = new FileInfo(file);
            return new(location with { Root = root }, stage, payload, archive.Name, archive.Length);
        }
        catch
        {
            payload?.Dispose();
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
            throw;
        }
    }

    /// <summary>The caller has stopped the destination engine before this directory swap.</summary>
    public string? Apply(IKeyProtector masterProtector, IKeyProtector backupProtector, string passphrase, string windowsAccount,
        Func<DateTimeOffset>? clock = null)
    {
        clock ??= () => DateTimeOffset.UtcNow;
        var root = _location.Root; string? old = null;
        if (Directory.Exists(root))
        {
            var stamp = clock().ToLocalTime();
            old = root + ".before-restore-" + stamp.ToString("yyyyMMdd-HHmmss");
            while (Directory.Exists(old) || File.Exists(old)) old = root + ".before-restore-" + (stamp = stamp.AddSeconds(1)).ToString("yyyyMMdd-HHmmss");
            Directory.Move(root, old);
        }
        var moved = false;
        try
        {
            Directory.Move(_stage, root); moved = true;
            new TeamSecretVault(_location.KeysFolder, masterProtector).ImportMasterKey(_payload.MasterKey);
            if (new BackupKeyStore(_location.KeysFolder, backupProtector).SetPassphrase(passphrase).Count != 0) throw new InvalidDataException("Invalid backup passphrase.");
            using (var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _location.TeamDbPath, Pooling = false }.ToString()))
            {
                connection.Open(); using var tx = connection.BeginTransaction();
                TeamStore.Exec(connection, "UPDATE sessions SET ended_utc=$at,end_reason='restored' WHERE ended_utc IS NULL", tx, ("$at", TeamStore.Iso(clock())));
                TeamStore.Exec(connection, "UPDATE team_state SET store_epoch=store_epoch+1 WHERE id=1", tx);
                // A destination on another server must not inherit the source server's backup folder.
                TeamStore.Exec(connection, "UPDATE backup_status SET folder=NULL,last_success_utc=NULL,last_scheduled_utc=NULL,last_failure_utc=NULL,last_error=NULL,row_version=row_version+1 WHERE id=1", tx);
                tx.Commit();
            }
            using (var audit = new AuditLog(new TeamStore(_location, clock), () => 3650, purgeAtStart: false))
            {
                audit.Write(new() { Event = AuditEvents.BackupRestored, Outcome = AuditOutcomes.Succeeded, Username = windowsAccount, Target = _fileName,
                    Details = JsonSerializer.Serialize(new { name = _fileName, sizeBytes = _sizeBytes, Header.CreatedUtc, Header.Kind }) });
                audit.Write(new() { Event = AuditEvents.Support("restore"), Outcome = AuditOutcomes.Succeeded, Username = windowsAccount,
                    Details = JsonSerializer.Serialize(new { tool = "AkmlSql.Engine team restore" }) });
            }
            // Storage-and-backup.md §5 (review R11): the default backup folder is team\backups, inside the folder just moved aside,
            // and the restored status points at this store's default. Its archives move with it, so they stay listed and under
            // retention, and the previous folder holds no backups when the administrator removes it. An archive never contains a
            // backups folder, so this is one rename. It stays the last step: the rollback below hands this folder to staging,
            // which is deleted, so nothing that can fail may follow it.
            if (old != null && Directory.Exists(Path.Combine(old, "backups")))
                Directory.Move(Path.Combine(old, "backups"), _location.DefaultBackupFolder);
            return old;
        }
        catch
        {
            // Return failed replacement data to staging for disposal; put the administrator's old store back.
            if (moved) Directory.Move(root, _stage);
            if (old != null) Directory.Move(old, root);
            throw;
        }
    }
    public void Dispose()
    {
        _payload.Dispose();
        if (Directory.Exists(_stage)) Directory.Delete(_stage, recursive: true);
    }
}
