using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Tests.Pairing;
using AkmlSql.Engine.Tests.Team.Handlers;
using Microsoft.Data.Sqlite;
using System.Security.AccessControl;
using System.Security.Principal;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Backup;

[Collection(BridgeConnectionCollection.Name)]
public sealed class BackupServiceTests : IDisposable
{
    private readonly TeamEngineHarness _h = new(captureAudit: false);
    public void Dispose() => _h.Dispose();
    private BackupResponse Call(BackupRequest request)
    {
        var result = _h.Send<BackupRequest, BackupResponse>(_h.OwnerSession, MessageTypes.BackupRequest, request);
        Assert.NotNull(result); return result;
    }
    private object Service => _h.Team.GetType().GetProperty("Backups")!.GetValue(_h.Team)!;
    private async Task<bool> Tick()
    {
        var method = Service.GetType().GetMethod("RunScheduledAsync")!;
        return await (Task<bool>)method.Invoke(Service, null)!;
    }
    [Fact]
    public void Status_requires_a_passphrase_and_failures_clear_only_after_a_success()
    {
        File.Delete(Path.Combine(_h.Team.Location.KeysFolder, "backup.key"));
        var status = Call(new()); Assert.True(status.Ok); Assert.False(status.Status!.HasPassphrase);
        Assert.False(Call(new() { Action = BackupActions.BackupNow }).Ok);
        Assert.NotNull(Call(new()).Status!.LastError);
        Assert.True(Call(new() { Action = BackupActions.SetPassphrase, Passphrase = BackupArchiveTests.Phrase }).Ok);
        Assert.NotNull(Call(new()).Status!.LastError);
        Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
        var after = Call(new()).Status!; Assert.Null(after.LastError); Assert.NotNull(after.LastSuccessUtc);
    }
    [Fact]
    public void Folder_validation_and_downloads_are_bounded_and_never_accept_a_path_as_a_name()
    {
        foreach (var folder in new[] { "relative", _h.Team.Location.Root, Path.Combine(_h.Team.Location.Root, "custom"), _h.Team.Location.UsersFolder })
            Assert.False(Call(new() { Action = BackupActions.SetFolder, Folder = folder }).Ok);
        var locked = Path.Combine(_h.Kit.Folder, "not-a-directory"); File.WriteAllText(locked, "occupied");
        Assert.False(Call(new() { Action = BackupActions.SetFolder, Folder = locked }).Ok);
        if (OperatingSystem.IsWindows())
        {
            var directory = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "unwritable"));
            var originalAccess = directory.GetAccessControl(); var deniedAccess = directory.GetAccessControl();
            using var identity = WindowsIdentity.GetCurrent();
            deniedAccess.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateFiles, AccessControlType.Deny));
            directory.SetAccessControl(deniedAccess);
            try { Assert.False(Call(new() { Action = BackupActions.SetFolder, Folder = directory.FullName }).Ok); }
            finally { directory.SetAccessControl(originalAccess); }
        }
        var folderPath = Path.Combine(_h.Kit.Folder, "archives");
        var webRoot = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "web")).FullName;
        Service.GetType().GetProperty("WebRoot")!.SetValue(Service, webRoot);
        Assert.False(Call(new() { Action = BackupActions.SetFolder, Folder = Path.Combine(webRoot, "archives") }).Ok);
        if (OperatingSystem.IsWindows())
        {
            Assert.False(Call(new() { Action = BackupActions.SetFolder, Folder = webRoot + ".\\archives" }).Ok);
            Assert.False(Call(new() { Action = BackupActions.SetFolder, Folder = @"\\?\" + webRoot + @"\archives" }).Ok);
        }
        Assert.True(Call(new() { Action = BackupActions.SetFolder, Folder = folderPath }).Ok);
        Directory.CreateDirectory(_h.Team.Location.UsersFolder);
        var large = new byte[5 * 1024 * 1024]; new Random(165).NextBytes(large);
        File.WriteAllBytes(Path.Combine(_h.Team.Location.UsersFolder, "large-test.bin"), large);
        Assert.True(Call(new() { Action = BackupActions.SetPassphrase, Passphrase = BackupArchiveTests.Phrase }).Ok);
        Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
        var item = Assert.Single(Call(new() { Action = BackupActions.List }).Backups);
        Assert.True(item.SizeBytes > 4 * 1024 * 1024);
        using var downloaded = new MemoryStream(); long offset = 0;
        do
        {
            var response = Call(new() { Action = BackupActions.Download, BackupName = item.Name, Offset = offset, Length = 10 * 1024 * 1024 });
            Assert.True(response.Ok); Assert.NotNull(response.Chunk); Assert.Equal(item.SizeBytes, response.TotalLength); Assert.InRange(response.Chunk.Length, 1, 4 * 1024 * 1024);
            downloaded.Write(response.Chunk); offset += response.Chunk.Length;
        } while (offset < item.SizeBytes);
        Assert.Equal(File.ReadAllBytes(Path.Combine(folderPath, item.Name)), downloaded.ToArray());
        Assert.False(Call(new() { Action = BackupActions.Download, BackupName = "../team.db" }).Ok);
        Assert.False(Call(new() { Action = BackupActions.Download, BackupName = item.Name, Offset = -1 }).Ok);
        using var connection = new SqliteConnection("Data Source=" + _h.Team.Location.AuditDbPath); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT event,COUNT(*) FROM audit_events WHERE event LIKE 'backup.%' GROUP BY event";
        using var rows = command.ExecuteReader(); var events = new Dictionary<string,long>(); while (rows.Read()) events.Add(rows.GetString(0), rows.GetInt64(1));
        Assert.Equal(1, events[AuditEvents.BackupMade]); Assert.Equal(1, events[AuditEvents.BackupDownloaded]);
    }
    [Fact]
    public async Task Daily_schedule_waits_for_two_and_twenty_hours_and_keeps_the_newest_fourteen_after_success()
    {
        Call(new() { Action = BackupActions.SetPassphrase, Passphrase = BackupArchiveTests.Phrase });
        // The harness starts at 09:00 UTC. The injected local zone is UTC in tests.
        Assert.True(await Tick()); Assert.False(await Tick());
        _h.Kit.Advance(TimeSpan.FromHours(16)); Assert.False(await Tick());
        _h.Kit.Advance(TimeSpan.FromHours(4)); Assert.True(await Tick());
        for (var i = 0; i < 15; i++) { _h.Kit.Advance(TimeSpan.FromDays(1)); Assert.True(await Tick()); }
        Assert.Equal(14, ((BackupFileDto[])Service.GetType().GetMethod("List")!.Invoke(Service, null)!).Length);
    }

    [Fact]
    public async Task The_first_check_before_two_waits_even_when_the_previous_success_was_days_ago()
    {
        Service.GetType().GetProperty("TimeZone")!.SetValue(Service, TimeZoneInfo.Utc);
        _h.Kit.Advance(TimeSpan.FromHours(16).Add(TimeSpan.FromMinutes(50))); // tomorrow 01:50
        Assert.False(await Tick());
        _h.Kit.Advance(TimeSpan.FromMinutes(10)); Assert.True(await Tick());
    }

    [Fact]
    public void A_failed_backup_keeps_the_existing_files_and_records_one_failure_event()
    {
        Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
        var folder = Call(new()).Status!.Folder;
        var original = Directory.GetFiles(folder, "*.akmlbackup").Single();
        for (var i = 0; i < 15; i++) File.Copy(original, Path.Combine(folder, $"AKML-Team-20261125-{i:000000}-manual.akmlbackup"));
        var before = Directory.GetFiles(folder, "*.akmlbackup");
        File.Delete(Path.Combine(_h.Team.Location.KeysFolder, "backup.key"));
        Assert.False(Call(new() { Action = BackupActions.BackupNow }).Ok);
        Assert.Equal(before, Directory.GetFiles(folder, "*.akmlbackup"));
        using var connection = new SqliteConnection("Data Source=" + _h.Team.Location.AuditDbPath); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM audit_events WHERE event='backup.failed'";
        Assert.Equal(1L, command.ExecuteScalar());
    }

    [Fact]
    public void A_corrupt_file_does_not_hide_valid_backups_and_an_unprivileged_user_cannot_read_them()
    {
        Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
        var folder = Call(new()).Status!.Folder;
        File.WriteAllText(Path.Combine(folder, "AKML-Team-damaged-manual.akmlbackup"), "damaged archive");
        Assert.Single(Call(new() { Action = BackupActions.List }).Backups);
        var (_, principal, _) = _h.SignedInUser("reader", AkmlSql.Core.Team.BuiltInRoles.Analyst);
        Assert.Throws<TeamEngineHarness.RefusedException>(() => _h.Send<BackupRequest,BackupResponse>(principal, MessageTypes.BackupRequest, new()));
    }

    [Fact]
    public async Task A_never_activated_store_creates_no_backup_state_or_folder()
    {
        using var kit = new TeamTestKit(create: false);
        Assert.False(Directory.Exists(kit.Location.Root));
        Assert.False(await kit.Services.Backups.RunScheduledAsync());
        Assert.False(kit.Services.Backups.Status().HasPassphrase);
        Assert.False(Directory.Exists(kit.Location.Root));
    }

    [Fact]
    public void Retention_failure_records_one_failed_attempt_with_its_file_and_recovers_on_retry()
    {
        if (!OperatingSystem.IsWindows()) return; // Windows denies deletion while a reader excludes FileShare.Delete.
        Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
        var folder = Call(new()).Status!.Folder; var original = Directory.GetFiles(folder, "*.akmlbackup").Single();
        for (var i = 0; i < 15; i++) File.Copy(original, Path.Combine(folder, $"AKML-Team-20261125-{i:000000}-manual.akmlbackup"));
        using (var locked = new FileStream(Path.Combine(folder, "AKML-Team-20261125-000000-manual.akmlbackup"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var response = Call(new() { Action = BackupActions.BackupNow });
            Assert.False(response.Ok); Assert.Contains("older backups", response.Status!.LastError);
            using var connection = new SqliteConnection("Data Source=" + _h.Team.Location.AuditDbPath); connection.Open();
            using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM audit_events WHERE event='backup.made'";
            Assert.Equal(1L, command.ExecuteScalar());
            command.CommandText = "SELECT details FROM audit_events WHERE event='backup.failed'";
            using var details = System.Text.Json.JsonDocument.Parse((string)command.ExecuteScalar()!);
            Assert.Contains("manual.akmlbackup", details.RootElement.GetProperty("name").GetString());
            Assert.True(details.RootElement.GetProperty("sizeBytes").GetInt64() > 0);
        }
        Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
        Assert.Null(Call(new()).Status!.LastError); Assert.Equal(14, Call(new() { Action = BackupActions.List }).Backups.Length);
    }

    [Fact]
    public async Task Online_database_copies_keep_committed_pairs_consistent_while_writes_continue()
    {
        _h.Kit.Exec("CREATE TABLE snapshot_pairs (id INTEGER PRIMARY KEY, value INTEGER); INSERT INTO snapshot_pairs VALUES (1,0),(2,0)");
        using var stop = new CancellationTokenSource(); var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = Task.Run(async () => {
            for (var i = 1; i <= 100 && !stop.IsCancellationRequested; i++)
            {
                _h.Kit.Exec("UPDATE snapshot_pairs SET value=$value", ("$value", i)); started.TrySetResult();
                await Task.Delay(5);
            }
        });
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var path = Path.Combine(_h.Kit.Folder, "concurrent.akmlbackup");
            BackupArchiveTests.Call("CreateSnapshot", _h.Team, path, "manual");
            var destination = Path.Combine(_h.Kit.Folder, "consistent");
            using var payload = (AkmlSql.Engine.Team.Backup.BackupPayload)BackupArchiveTests.Call("ExtractVerified", path, "backup passphrase long", destination)!;
            using var connection = new SqliteConnection("Data Source=" + Path.Combine(destination, "team.db")); connection.Open();
            using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(DISTINCT value) FROM snapshot_pairs";
            Assert.Equal(1L, command.ExecuteScalar());
            command.CommandText = "PRAGMA integrity_check"; Assert.Equal("ok", command.ExecuteScalar());
        }
        finally { stop.Cancel(); await writer; }
    }
}
