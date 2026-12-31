using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Engine.Team.Audit;
using AkmlSql.Engine.Team.Backup;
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
    // The harness clock starts at 2026-11-26 09:00 UTC and the schedule works in the service's zone, which is the machine's
    // unless a test says otherwise (review R39): every test here reads its hours in UTC, wherever it runs.
    public BackupServiceTests() => _h.Team.Backups.TimeZone = TimeZoneInfo.Utc;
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
    // The copy of a database asks for its lock once and gave up at once: seen in a full test run on a busy computer.
    [Fact]
    public async Task A_database_that_is_locked_for_a_moment_does_not_fail_the_backup()
    {
        Assert.True(Call(new() { Action = BackupActions.SetPassphrase, Passphrase = BackupArchiveTests.Phrase }).Ok);
        var path = Path.Combine(_h.Kit.Folder, "locked.akmlbackup");
        var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _h.Team.Location.TeamDbPath, Pooling = false }.ToString());
        other.Open();
        using (var hold = other.CreateCommand())
        {
            hold.CommandText = "PRAGMA locking_mode=EXCLUSIVE; BEGIN IMMEDIATE; CREATE TABLE t (x); ROLLBACK;";
            hold.ExecuteNonQuery();
        }
        var release = Task.Run(async () => { await Task.Delay(700); other.Dispose(); });

        await (Task)BackupArchiveTests.Call("CreateSnapshotAsync", _h.Team, path, "manual")!;

        await release;
        Assert.True(new FileInfo(path).Length > 0);
    }
    /// <summary>Code review of PR #262 (second round): a share was accepted, and the engine (LocalSystem) then authenticated to
    /// that host as the computer account at the check and at every scheduled backup. It is refused before the path is touched.</summary>
    [Theory]
    [InlineData(@"\\attacker-host\share\x")]
    [InlineData("//attacker-host/share/x")]
    [InlineData(@"\\?\UNC\attacker-host\share\x")]
    // UI test 2026-12-29, AD-24: spellings Windows reads as the same share. Local names only, in case one gets through.
    [InlineData(@"/\localhost\akml-no-such-share\x")]
    [InlineData(@"\/localhost/akml-no-such-share/x")]
    [InlineData(@"\\.\UNC\localhost\akml-no-such-share\x")]
    [InlineData(@"\??\UNC\localhost\akml-no-such-share\x")]
    [InlineData(@"/\?\UNC\localhost\akml-no-such-share\x")]
    [InlineData("//?/unc/localhost/akml-no-such-share/x")]
    public void A_network_share_is_refused_before_anything_touches_it(string folder)
    {
        Assert.True(BackupService.IsNetworkPath(folder));
        var reply = Call(new() { Action = BackupActions.SetFolder, Folder = folder });

        Assert.False(reply.Ok);
        Assert.Equal(BackupService.NetworkFolderText, reply.Message);
        Assert.False(BackupService.IsNetworkPath(Path.Combine(_h.Kit.Folder, "archives")));
        Assert.False(BackupService.IsNetworkPath(@"\\?\C:\backups"));   // the alias check refuses this one, with its own words
    }

    /// <summary>UI test 2026-12-29, AD-24: a share stored before the check fails every backup, so the failure has to name the reason.</summary>
    [Fact]
    public void A_share_stored_before_the_check_makes_backups_fail_with_the_real_reason()
    {
        _h.Kit.Exec("UPDATE backup_status SET folder=$f WHERE id=1", ("$f", @"\\localhost\akml-no-such-share\x"));

        var reply = Call(new() { Action = BackupActions.BackupNow });

        Assert.False(reply.Ok);
        Assert.Contains(BackupService.NetworkFolderText, reply.Message);
        Assert.Equal(reply.Message, reply.Status!.LastError);
    }

    /// <summary>UI test 2026-12-29, AD-24: a link to another place is found from the top, before anything below it is opened.</summary>
    [Fact]
    public void A_folder_below_a_junction_is_refused_and_not_created()
    {
        if (!OperatingSystem.IsWindows()) return;
        var real = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "behind")).FullName;
        var link = Path.Combine(_h.Kit.Folder, "junction");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{real}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!) mklink.WaitForExit();
        try
        {
            foreach (var folder in new[] { link, Path.Combine(link, "a", "b") })
                Assert.False(Call(new() { Action = BackupActions.SetFolder, Folder = folder }).Ok);
            Assert.Empty(Directory.GetFileSystemEntries(real));
        }
        finally { Directory.Delete(link); }
    }

    /// <summary>UI test 2026-12-29, ER-6: a relative path, a folder of the web page, a full disk: one sentence for all of them.</summary>
    [Fact]
    public void Every_refused_folder_says_what_is_wrong_with_it()
    {
        if (!OperatingSystem.IsWindows()) return;
        var web = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "page")).FullName;
        _h.Team.Backups.WebRoot = web;
        var file = Path.Combine(_h.Kit.Folder, "report.txt"); File.WriteAllText(file, "x");
        var missing = Enumerable.Range('D', 23).Select(c => (char)c + ":").Last(d => !Directory.Exists(d + "\\"));
        var good = _h.Kit.Folder;
        var expected = new (string? Folder, string Message)[]
        {
            (null, BackupFolderException.NotFull), ("  ", BackupFolderException.NotFull), ("backups", BackupFolderException.NotFull),
            (@"C:backups", BackupFolderException.NotFull), (@"\backups", BackupFolderException.NotFull),
            (Path.Combine(web, "a"), BackupFolderException.WebFiles), (web.ToUpperInvariant(), BackupFolderException.WebFiles),
            (_h.Team.Location.Root, BackupFolderException.TeamStore), (Path.Combine(_h.Team.Location.Root, "mine"), BackupFolderException.TeamStore),
            // "Copy as path" in Windows gives the path in quotes, with its drive.
            ("\"" + good + "\\backups\"", BackupFolderException.Quotes), ("  \"" + good + "\"", BackupFolderException.Quotes), ("\"backups", BackupFolderException.Quotes),
            (good + "\\a\"b", BackupFolderException.Characters),
            (missing + @"\backups", BackupFolderException.NoDrive(missing)),
            (file, BackupFolderException.IsFile("report.txt")), (Path.Combine(file, "a"), BackupFolderException.IsFile("report.txt")),
            (good + @"\a:b", BackupFolderException.Characters), (Path.Combine(good, "a*"), BackupFolderException.Characters),
            (Path.Combine(good, "wh\0t"), BackupFolderException.Characters), (Path.Combine(good, "tab\tbed"), BackupFolderException.Characters),
            (Path.Combine(good, new string('n', 256)), BackupFolderException.TooLong), (@"C:\" + string.Join('\\', Enumerable.Repeat(new string('n', 200), 170)), BackupFolderException.TooLong),
            (@"\\?\" + good, BackupFolderException.Alias), (good + @"\a \b", BackupFolderException.Alias), (good + @"..\a", BackupFolderException.Alias), (@"\\server\share", BackupFolderException.Network),
        };

        foreach (var (folder, message) in expected)
        {
            var reply = Call(new() { Action = BackupActions.SetFolder, Folder = folder });
            Assert.False(reply.Ok, folder);
            Assert.True(message == reply.Message, $"{folder?[..Math.Min(80, folder.Length)]}: {reply.Message}");
        }
        Assert.Equal(_h.Team.Location.DefaultBackupFolder, Call(new()).Status!.Folder);
        Assert.Empty(Directory.GetFileSystemEntries(web));
    }

    [Fact]
    public void A_folder_the_account_may_not_write_to_says_so_when_it_is_chosen_and_when_a_backup_fails()
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "read-only"));
        Assert.True(Call(new() { Action = BackupActions.SetFolder, Folder = directory.FullName }).Ok);
        var before = directory.GetAccessControl(); var denied = directory.GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        denied.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateFiles, AccessControlType.Deny));
        directory.SetAccessControl(denied);
        try
        {
            Assert.Equal(BackupFolderException.NotAllowed, Call(new() { Action = BackupActions.SetFolder, Folder = directory.FullName }).Message);
            var backup = Call(new() { Action = BackupActions.BackupNow });
            Assert.False(backup.Ok);
            Assert.Equal("The backup folder cannot be used. " + BackupFolderException.NotAllowed, backup.Message);
            Assert.Equal(backup.Message, backup.Status!.LastError);
        }
        finally { directory.SetAccessControl(before); }
    }

    /// <summary>UI test 2026-12-29, ER-6: the empty folders on the way to a folder that cannot be used stayed on the server.</summary>
    [Theory]
    [InlineData("a")]      // it is made, and nothing can be written in it
    [InlineData(@"a\b")]   // "a" is made, "b" cannot be
    public void A_folder_that_cannot_be_used_leaves_nothing_behind(string below)
    {
        if (!OperatingSystem.IsWindows()) return;
        var directory = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "inherits"));
        var before = directory.GetAccessControl(); var denied = directory.GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        denied.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.CreateFiles | FileSystemRights.CreateDirectories,
            InheritanceFlags.ContainerInherit, PropagationFlags.InheritOnly, AccessControlType.Deny));
        directory.SetAccessControl(denied);
        try
        {
            var reply = Call(new() { Action = BackupActions.SetFolder, Folder = Path.Combine(directory.FullName, below) });

            Assert.Equal(BackupFolderException.NotAllowed, reply.Message);
            Assert.Empty(Directory.GetFileSystemEntries(directory.FullName));
        }
        finally { directory.SetAccessControl(before); }
    }

    [Theory]
    [InlineData(0x80070070, BackupFolderException.DiskFull)]
    [InlineData(0x80070027, BackupFolderException.DiskFull)]
    [InlineData(0x80070013, BackupFolderException.WriteProtected)]
    [InlineData(0x8007007B, BackupFolderException.Characters)]
    [InlineData(0x80070015, BackupFolderException.Unusable)]   // not ready: nothing more is known
    public void What_Windows_answers_is_said_in_words(uint code, string message)
    {
        var said = BackupFolderException.From(new IOException("There is not enough space on X:\\secret\\path", unchecked((int)code))).Message;
        Assert.Equal(message, said);
    }

    /// <summary>The folder that was typed is not what is wrong, so the answer does not say it is.</summary>
    [Fact]
    public void A_web_folder_behind_a_link_is_not_blamed_on_the_folder_that_was_typed()
    {
        if (!OperatingSystem.IsWindows()) return;
        var real = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "real-page")).FullName;
        var link = Path.Combine(_h.Kit.Folder, "page-link");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{real}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!) mklink.WaitForExit();
        try
        {
            _h.Team.Backups.WebRoot = link;
            Assert.Equal(BackupFolderException.OwnFolders, Call(new() { Action = BackupActions.SetFolder, Folder = Path.Combine(_h.Kit.Folder, "archives") }).Message);
            Assert.Equal(BackupFolderException.Link, Call(new() { Action = BackupActions.SetFolder, Folder = Path.Combine(link, "a") }).Message);
        }
        finally { Directory.Delete(link); }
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

    /// <summary>Review R26: the caller chooses the offset, so a download is audited by its first chunk, wherever that chunk starts.</summary>
    [Fact]
    public void A_download_is_audited_once_whichever_offset_it_starts_at()
    {
        Directory.CreateDirectory(_h.Team.Location.UsersFolder);
        var large = new byte[5 * 1024 * 1024]; new Random(26).NextBytes(large);
        File.WriteAllBytes(Path.Combine(_h.Team.Location.UsersFolder, "large-test.bin"), large);
        Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
        var item = Assert.Single(Call(new() { Action = BackupActions.List }).Backups);
        Assert.True(item.SizeBytes > 4 * 1024 * 1024);
        BackupResponse Chunk(long from, int length = 1, AkmlSql.Engine.Team.Sessions.TeamPrincipal? by = null) =>
            _h.Send<BackupRequest, BackupResponse>(by ?? _h.OwnerSession, MessageTypes.BackupRequest,
                new() { Action = BackupActions.Download, BackupName = item.Name, Offset = from, Length = length })!;

        // Byte 0 is the fixed 'A' of the magic, so a caller that starts at 1 has the whole archive.
        long offset = 1;
        do
        {
            var response = Chunk(offset, length: 0);
            Assert.True(response.Ok); Assert.InRange(response.Chunk!.Length, 1, 4 * 1024 * 1024); offset += response.Chunk.Length;
        } while (offset < item.SizeBytes);
        Assert.Equal(1, Downloads());

        // That download reached the end, so the same first chunk again is another download; the chunk after it is not.
        Assert.True(Chunk(1).Ok); Assert.Equal(2, Downloads());
        Assert.True(Chunk(2).Ok); Assert.Equal(2, Downloads());
        // Offset zero is always a new attempt (a restarted download), and its continuation stays silent.
        Assert.True(Chunk(0).Ok); Assert.Equal(3, Downloads());
        Assert.True(Chunk(1).Ok); Assert.Equal(3, Downloads());
        // A chunk from elsewhere does not carry on where the last one ended.
        Assert.True(Chunk(100).Ok); Assert.Equal(4, Downloads());
        // Another administrator's first chunk is their own download, although it would carry on the owner's.
        var second = _h.SignedInUser("second", AkmlSql.Core.Team.BuiltInRoles.Administrator);
        Assert.True(Chunk(101, by: second.Principal).Ok); Assert.Equal(5, Downloads());
        Assert.True(Chunk(101).Ok); Assert.Equal(5, Downloads());
        // Nothing is served at the end of the file, so nothing is recorded.
        Assert.True(Chunk(item.SizeBytes).Ok); Assert.Equal(5, Downloads());

        using var connection = new SqliteConnection("Data Source=" + _h.Team.Location.AuditDbPath); connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM audit_events WHERE event='backup.downloaded' AND user_id=$user AND target=$name";
        command.Parameters.AddWithValue("$user", second.UserId); command.Parameters.AddWithValue("$name", item.Name);
        Assert.Equal(1L, command.ExecuteScalar());
    }

    /// <summary>
    /// Review R27: IIS and "Don't host" installs publish <c>{app}\Web</c> while <c>bridge.webRoot</c> is empty, so the engine
    /// treats its own install's bundle folder as a web root too.
    /// </summary>
    [Fact]
    public void The_installs_public_bundle_is_a_web_root_although_the_engine_serves_no_page()
    {
        var service = _h.Team.Backups; Assert.Null(service.WebRoot);
        var app = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "app")).FullName;
        var web = Directory.CreateDirectory(Path.Combine(app, "Web")).FullName;
        service.InstallWebFolder = AkmlSql.Engine.Team.Backup.BackupService.SiblingWebFolder(Path.Combine(app, "Engine") + Path.DirectorySeparatorChar);
        Assert.Equal(web, service.InstallWebFolder);
        // The engine derives it as the page manifest's folder is derived, so the two cannot name different bundles.
        Assert.Equal(Path.GetDirectoryName(AkmlSql.Engine.Team.PageManifest.ForThisEngine().Path),
            AkmlSql.Engine.Team.Backup.BackupService.SiblingWebFolder(AppContext.BaseDirectory));

        foreach (var folder in new[] { web, Path.Combine(web, "backups"), Path.Combine(app, "WEB", "deep", "backups") })
            Assert.False(Call(new() { Action = BackupActions.SetFolder, Folder = folder }).Ok);
        Assert.False(Directory.Exists(Path.Combine(web, "backups")));
        Assert.True(Call(new() { Action = BackupActions.SetFolder, Folder = Path.Combine(app, "Web backups") }).Ok);
        Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
    }

    /// <summary>Review R27: nobody chose the derived folder, so one this engine cannot check must not stop the backups.</summary>
    [Fact]
    public void An_install_bundle_folder_that_cannot_be_checked_does_not_stop_the_default_folders_backups()
    {
        if (!OperatingSystem.IsWindows()) return;
        var real = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "real")).FullName;
        var link = Path.Combine(_h.Kit.Folder, "link");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{real}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!)
        {
            mklink.WaitForExit();
            Assert.True(mklink.ExitCode == 0, mklink.StandardOutput.ReadToEnd() + mklink.StandardError.ReadToEnd());
        }
        try
        {
            _h.Team.Backups.InstallWebFolder = Path.Combine(link, "Web");
            Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
            Assert.Null(Call(new()).Status!.LastError);
            // The folder is still refused as it is written.
            Assert.False(Call(new() { Action = BackupActions.SetFolder, Folder = Path.Combine(link, "Web", "backups") }).Ok);
        }
        finally { Directory.Delete(link); }
    }

    private long Downloads()
    {
        using var connection = new SqliteConnection("Data Source=" + _h.Team.Location.AuditDbPath); connection.Open();
        using var command = connection.CreateCommand(); command.CommandText = "SELECT COUNT(*) FROM audit_events WHERE event='backup.downloaded'";
        return (long)command.ExecuteScalar()!;
    }

    [Fact]
    public async Task Daily_schedule_waits_for_two_and_twenty_hours_and_keeps_the_newest_fourteen_after_success()
    {
        Call(new() { Action = BackupActions.SetPassphrase, Passphrase = BackupArchiveTests.Phrase });
        // The harness starts at 09:00 UTC, and the constructor made UTC the service's zone.
        Assert.True(await Tick()); Assert.False(await Tick());
        _h.Kit.Advance(TimeSpan.FromHours(16)); Assert.False(await Tick());
        _h.Kit.Advance(TimeSpan.FromHours(4)); Assert.True(await Tick());
        for (var i = 0; i < 15; i++) { _h.Kit.Advance(TimeSpan.FromDays(1)); Assert.True(await Tick()); }
        Assert.Equal(14, ((BackupFileDto[])Service.GetType().GetMethod("List")!.Invoke(Service, null)!).Length);
    }

    [Fact]
    public async Task The_first_check_before_two_waits_even_when_the_previous_success_was_days_ago()
    {
        Assert.True(await Tick()); // the previous scheduled success, 26 November 09:00
        _h.Kit.Advance(TimeSpan.FromDays(3).Add(TimeSpan.FromHours(16)).Add(TimeSpan.FromMinutes(50))); // 30 November 01:50
        Assert.False(await Tick());
        _h.Kit.Advance(TimeSpan.FromMinutes(10)); Assert.True(await Tick());
    }

    [Fact]
    public async Task A_store_with_no_scheduled_backup_yet_waits_for_two_as_well()
    {
        _h.Kit.Advance(TimeSpan.FromHours(16).Add(TimeSpan.FromMinutes(50))); // tomorrow 01:50
        Assert.False(await Tick());
        _h.Kit.Advance(TimeSpan.FromMinutes(10)); Assert.True(await Tick());
    }

    [Fact]
    public void An_unreadable_account_directory_fails_the_backup_and_preserves_the_previous_archive()
    {
        if (!OperatingSystem.IsWindows()) return;
        var first = Call(new() { Action = BackupActions.BackupNow });
        var previous = Assert.Single(first.Backups).Name;
        var directory = Directory.CreateDirectory(Path.Combine(_h.Team.Location.UsersFolder, "restricted"));
        File.WriteAllText(Path.Combine(directory.FullName, "personal.akmlsnippet"), "personal content");
        var original = directory.GetAccessControl();
        var denied = directory.GetAccessControl();
        using var identity = WindowsIdentity.GetCurrent();
        denied.AddAccessRule(new FileSystemAccessRule(identity.User!, FileSystemRights.ListDirectory, AccessControlType.Deny));
        directory.SetAccessControl(denied);
        try
        {
            var response = Call(new() { Action = BackupActions.BackupNow });
            Assert.False(response.Ok);
            Assert.NotNull(response.Status!.LastFailureUtc);
            Assert.Equal(previous, Assert.Single(Call(new() { Action = BackupActions.List }).Backups).Name);
        }
        finally { directory.SetAccessControl(original); }
    }

    [Fact]
    public void Changing_the_folder_after_snapshot_creation_prunes_the_folder_that_received_the_archive()
    {
        var first = Call(new() { Action = BackupActions.BackupNow });
        var folder = first.Status!.Folder;
        var original = Path.Combine(folder, Assert.Single(first.Backups).Name);
        for (var i = 0; i < 13; i++)
            File.Copy(original, Path.Combine(folder, $"AKML-Team-20261125-{i:000000}-manual.akmlbackup"));

        var next = Directory.CreateDirectory(Path.Combine(_h.Kit.Folder, "next")).FullName;
        // Change the setting at the exact point where a second administrator's folder change matters for retention.
        _h.Kit.Exec("CREATE TABLE next_backup_folder(path TEXT)");
        _h.Kit.Exec("INSERT INTO next_backup_folder VALUES ($path)", ("$path", next));
        _h.Kit.Exec("CREATE TRIGGER switch_folder AFTER UPDATE OF last_success_utc ON backup_status " +
            "BEGIN UPDATE backup_status SET folder=(SELECT path FROM next_backup_folder) WHERE id=1; END");

        Assert.True(Call(new() { Action = BackupActions.BackupNow }).Ok);
        Assert.Equal(next, Call(new()).Status!.Folder);
        Assert.Equal(14, Directory.GetFiles(folder, "*.akmlbackup").Length);
        Assert.Empty(Directory.GetFiles(next));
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
            await (Task)BackupArchiveTests.Call("CreateSnapshotAsync", _h.Team, path, "manual")!;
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
