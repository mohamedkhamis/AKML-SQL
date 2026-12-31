using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.Json;
using AkmlSql.Core.Ipc;
using AkmlSql.Core.Ipc.Messages;
using AkmlSql.Core.Team;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Backup;
using AkmlSql.Engine.Team.Secrets;
using AkmlSql.Engine.Team.Support;
using AkmlSql.Engine.Tests.Team.Connections;
using AkmlSql.Engine.Tests.Team.Handlers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Backup;

public sealed class RestoreOperationTests : IDisposable
{
    private readonly TeamEngineHarness _source = new(captureAudit: false);
    private readonly string _destination = Directory.CreateTempSubdirectory("akml-restore-test-").FullName;
    private readonly ServiceControl _service = new();
    private readonly StringWriter _output = new(), _error = new();
    private int _opened;
    private TeamStoreLocation Location => TeamStoreLocator.Resolve(Path.Combine(_destination, "config.json"));
    private TeamSupportCommand Command(string input, string? currentFolder = null) => new(new StringReader(input), _output, _error,
        _ => { _opened++; return TeamServices.Create(Location, true, keyProtector: new OtherMachine(), kdfIterations: 1000); },
        _service, () => @"OTHER\administrator", () => (new OtherMachine(), new OtherMachine()), currentFolder);
    private Task<int> Run(string file, string phrase, bool yes = true) => Command(phrase + "\n").RunAsync(
        new[] { "restore", "--file", file, "--config", Location.ConfigPath! }.Concat(yes ? new[] { "--yes" } : Array.Empty<string>()).ToArray());
    private async Task<string> SnapshotAsync()
    {
        _source.Team.BackupKey.SetPassphrase(BackupArchiveTests.Phrase);
        var path = Path.Combine(_source.Kit.Folder, "restore.akmlbackup");
        await BackupArchive.CreateSnapshotAsync(_source.Team, path, "manual"); return path;
    }
    [Fact]
    public async Task Another_machine_recovers_data_passwords_and_secrets_ends_sessions_and_audits_once_in_order()
    {
        var member = _source.SignedInUser("ana", BuiltInRoles.Developer);
        var role = _source.Kit.AddRole("Backup reviewers", TeamPermissions.TeamManage);
        var shared = _source.Team.Connections.Shared.Create(SharedConnectionStoreTests.Sales(), "restored SQL password").Connection!;
        Assert.True(_source.Team.Connections.Shared.SetGrants(shared.Id, new[] { new ConnectionGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = member.UserId, Level = GrantLevels.Read } }).Ok);
        var folder = _source.Team.Library.Act(new("owner", true), new() { Action = LibraryActions.CreateFolder, Shared = true, Name = "Reports" }).Folder!;
        Assert.True(_source.Team.Library.Grants(new("owner", true), new() { Action = "set", FolderId = folder.Id,
            Grants = new[] { new FolderGrantDto { PrincipalType = PrincipalTypes.User, PrincipalId = member.UserId, Access = "edit" } } }).Ok);
        Assert.True(_source.Team.Library.Act(new(member.UserId, false), new() { Action = LibraryActions.SaveAs, Name = "Personal report", SqlText = "SELECT 48;" }).Ok);
        Assert.True(_source.Team.Library.Act(new("owner", true), new() { Action = LibraryActions.SaveAs, FolderId = folder.Id, Name = "Shared report", SqlText = "SELECT 49;" }).Ok);
        Assert.True(_source.Send<HistoryRecordRequest,HistoryRecordResponse>(member.Principal, MessageTypes.HistoryRecord,
            new() { SqlText = "SELECT 'restored history';", Server = "sql01", Database = "Sales", SessionKey = "restore-tab" })!.Success);
        var privateFile = Path.Combine(_source.Team.Location.UsersFolder, member.UserId, "snippets", "hello.json");
        Directory.CreateDirectory(Path.GetDirectoryName(privateFile)!); File.WriteAllText(privateFile, "private snippet");
        Directory.CreateDirectory(_source.Team.Location.SharedFolder); File.WriteAllText(Path.Combine(_source.Team.Location.SharedFolder, "style.akmlstyle"), "shared style");
        _source.Kit.Exec("INSERT INTO preferences (user_id,key,json,updated_utc) VALUES ($u,'editor','{\"fontSize\":17}',$t)", ("$u", member.UserId), ("$t", TeamStore.Iso(_source.Kit.Now)));
        var file = await SnapshotAsync();
        var maxAudit = Scalar(_source.Team.Location.AuditDbPath, "SELECT MAX(id) FROM audit_events");
        var data = Dump(_source.Team.Location.TeamDbPath, "users", "roles", "role_permissions", "user_roles", "shared_connections", "connection_grants", "personal_connections", "folders", "folder_grants", "queries", "query_versions", "preferences");
        var history = Dump(_source.Team.Location.HistoryDbPath);
        var audit = Dump(_source.Team.Location.AuditDbPath, "audit_events");
        Directory.CreateDirectory(Location.Root); File.WriteAllText(Path.Combine(Location.Root, "old-marker.txt"), "old store");

        Assert.Equal(0, await Run(file, BackupArchiveTests.Phrase));
        Assert.Equal(0, _opened); Assert.Equal(0, _service.Calls);
        var old = Assert.Single(Directory.GetDirectories(_destination, "team.before-restore-*"));
        Assert.Equal("old store", File.ReadAllText(Path.Combine(old, "old-marker.txt")));
        using var restored = TeamServices.Create(Location, true, keyProtector: new OtherMachine(), clock: () => _source.Kit.Now, kdfIterations: 1000);
        Assert.Equal(data, Dump(Location.TeamDbPath, "users", "roles", "role_permissions", "user_roles", "shared_connections", "connection_grants", "personal_connections", "folders", "folder_grants", "queries", "query_versions", "preferences"));
        Assert.Equal(history, Dump(Location.HistoryDbPath));
        Assert.Equal(audit, Dump(Location.AuditDbPath, "audit_events").Where(row => !row.Contains("backup.restored", StringComparison.Ordinal) && !row.Contains("support.restore", StringComparison.Ordinal)).ToArray());
        Assert.Equal("restored SQL password", restored.Connections.Shared.Password(shared.Id));
        Assert.Equal(SignInStatus.Ok, (await restored.SignIn.SignInAsync("ana", TeamEngineHarness.UserPassword, "127.0.0.1")).Status);
        Assert.Equal(SignInStatus.Ok, (await restored.SignIn.SignInAsync("khamis", TeamEngineHarness.OwnerPassword, "127.0.0.1")).Status);
        Assert.NotNull(restored.Roles.Get(role));
        Assert.Equal("private snippet", File.ReadAllText(Path.Combine(Location.UsersFolder, member.UserId, "snippets", "hello.json")));
        Assert.Equal("shared style", File.ReadAllText(Path.Combine(Location.SharedFolder, "style.akmlstyle")));
        Assert.Equal(1L, Scalar(Location.TeamDbPath, "SELECT COUNT(*) FROM preferences"));
        Assert.Equal(0L, Scalar(Location.TeamDbPath, "SELECT COUNT(*) FROM sessions WHERE ended_utc IS NULL"));
        Assert.True((long)Scalar(Location.TeamDbPath, "SELECT COUNT(*) FROM sessions WHERE end_reason='restored'")! >= 2);
        Assert.Equal("backup.restored|support.restore", Scalar(Location.AuditDbPath,
            $"SELECT group_concat(event,'|') FROM (SELECT event FROM audit_events WHERE id>{maxAudit} AND event IN ('backup.restored','support.restore') ORDER BY id)"));
        Assert.Equal("backup.restored", Scalar(Location.AuditDbPath, $"SELECT event FROM audit_events WHERE id>{maxAudit} ORDER BY id LIMIT 1"));
        Assert.StartsWith("OTHER:", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(Path.Combine(Location.KeysFolder, "master.key"))));
        Assert.True(restored.BackupKey.TryGetKey(out var key, out _, out _)); CryptographicOperations.ZeroMemory(key);
        Assert.Contains("including audit entries", _output.ToString()); Assert.DoesNotContain(BackupArchiveTests.Phrase, _output.ToString() + _error);
    }
    // UI test 2026-12-29, AD-22: whoever signed in after the backup was told that they had signed out.
    [Fact]
    public async Task A_session_that_started_after_the_backup_ends_as_restored_too()
    {
        var before = _source.SignedInUser("ana", BuiltInRoles.Developer);
        var file = await SnapshotAsync();
        var after = _source.SignedInUser("ben", BuiltInRoles.Developer);
        Assert.Equal("unknown", _source.Team.Sessions.WhyNotValid("not-a-token"));

        Assert.Equal(0, await Run(file, BackupArchiveTests.Phrase));

        using var restored = TeamServices.Create(Location, true, keyProtector: new OtherMachine(), clock: () => _source.Kit.Now, kdfIterations: 1000);
        Assert.Equal("restored", restored.Sessions.WhyNotValid(before.Token));
        Assert.Equal("restored", restored.Sessions.WhyNotValid(after.Token));
        Assert.Equal("restored", restored.Sessions.Check(after.Principal.SessionId!, after.UserId).EndReason);
        Assert.Equal("restored", new AkmlSql.Engine.Team.Access.StoreSessionCheck(restored.Store).Check(after.Principal.SessionId!, after.UserId).EndReason);
    }
    [Theory]
    [InlineData("wrong")]
    [InlineData("damaged")]
    [InlineData("header")]
    [InlineData("newer")]
    public async Task Invalid_or_newer_archives_do_not_open_or_change_the_destination(string kind)
    {
        var file = await SnapshotAsync();
        if (kind == "damaged") { var bytes = File.ReadAllBytes(file); bytes[^1] ^= 1; File.WriteAllBytes(file, bytes); }
        if (kind == "header") File.WriteAllBytes(file, "damaged backup file"u8.ToArray());
        if (kind == "newer")
        {
            using var plain = new MemoryStream(); using (var input = File.OpenRead(file)) BackupArchive.Decrypt(input, plain, BackupArchiveTests.Phrase);
            plain.Position = 0;
            using (var zip = new ZipArchive(plain, ZipArchiveMode.Update, true))
            {
                JsonNode manifest; using (var stream = zip.GetEntry("manifest.json")!.Open()) manifest = JsonNode.Parse(stream)!;
                manifest["storeSchemaVersion"] = TeamStore.SchemaVersion + 1;
                zip.GetEntry("manifest.json")!.Delete(); using var output = zip.CreateEntry("manifest.json").Open();
                using var writer = new StreamWriter(output); writer.Write(manifest.ToJsonString());
            }
            File.WriteAllBytes(file, BackupArchiveTests.Encrypt(plain.ToArray(), TeamStore.SchemaVersion + 1));
        }
        Directory.CreateDirectory(Location.Root); File.WriteAllText(Location.TeamDbPath, "untouched team"); File.WriteAllText(Location.AuditDbPath, "untouched audit");
        Assert.Equal(kind == "newer" ? 7 : 6, await Run(file, kind == "wrong" ? "incorrect backup phrase" : BackupArchiveTests.Phrase));
        Assert.Equal(0, _opened); Assert.Equal(0, _service.Calls);
        Assert.Equal("untouched team", File.ReadAllText(Location.TeamDbPath)); Assert.Equal("untouched audit", File.ReadAllText(Location.AuditDbPath));
        Assert.Empty(Directory.GetDirectories(_destination).Where(p => p != Location.Root));
    }
    [Fact]
    public async Task Without_yes_the_typed_confirmation_is_required_before_opening_the_destination()
    {
        Assert.Equal(1, await Run(await SnapshotAsync(), BackupArchiveTests.Phrase, yes: false));
        Assert.Equal(0, _opened); Assert.False(Directory.Exists(Location.Root)); Assert.Equal(0, _service.Calls);
    }

    // --- UI test 2026-12-29, AD-23 and AD-47 -----------------------------------------------------------

    private async Task<int> RunBare(string input, params string[] args) =>
        await Command(input).RunAsync(new[] { "restore", "--config", Location.ConfigPath! }.Concat(args).ToArray());

    [Fact]
    public async Task A_missing_backup_file_is_named_before_the_passphrase_is_asked_for()
    {
        var missing = Path.Combine(_destination, "AKML-Team-typo.akmlbackup");

        Assert.Equal(1, await RunBare(BackupArchiveTests.Phrase + "\n", "--file", missing));

        Assert.Contains("The backup file was not found: " + missing, _error.ToString());
        Assert.DoesNotContain("passphrase", _output.ToString() + _error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_folder_given_as_the_backup_file_is_named_as_one()
    {
        Assert.Equal(1, await RunBare("", "--file", _destination));
        Assert.Contains("is a folder", _error.ToString());
    }

    [Fact]
    public async Task A_file_that_is_no_backup_is_refused_before_the_passphrase_is_asked_for()
    {
        var file = Path.Combine(_destination, "notes.akmlbackup"); File.WriteAllText(file, "not a backup at all");
        Assert.Equal(6, await RunBare(BackupArchiveTests.Phrase + "\n", "--file", file));
        Assert.Contains(file, _error.ToString());
        Assert.DoesNotContain("passphrase", _output.ToString() + _error, StringComparison.OrdinalIgnoreCase);
    }

    // --- UI test 2026-12-29, CC-3: a damaged file and a wrong passphrase had one answer ----------------

    private const string Combined = "The passphrase is not correct or the backup file is damaged.";

    /// <summary>A snapshot of more than one chunk, so that a piece of it can open while another is damaged.</summary>
    private Task<string> LargeSnapshotAsync()
    {
        var file = Path.Combine(_source.Team.Location.UsersFolder, "owner", "snippets", "large.akmlsnippet");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(3 * 1_048_576));
        return SnapshotAsync();
    }

    [Theory]
    [InlineData(BackupArchiveTests.Phrase, true)]
    [InlineData("incorrect backup phrase", false)]
    public async Task A_damaged_backup_says_that_the_passphrase_was_correct_only_when_it_was(string phrase, bool correct)
    {
        var file = await LargeSnapshotAsync();
        var bytes = File.ReadAllBytes(file); bytes[BackupArchiveTests.FirstChunk(bytes) + BackupArchiveTests.WholeChunk + 100] ^= 1; File.WriteAllBytes(file, bytes);

        Assert.Equal(6, await Run(file, phrase));

        if (correct) Assert.Contains("The passphrase is correct, but the backup file is damaged", _error.ToString());
        else Assert.DoesNotContain("is correct", _error.ToString());
        Assert.Equal(!correct, _error.ToString().Contains(Combined, StringComparison.Ordinal));
        Assert.Contains("Nothing was changed.", _error.ToString());
        Assert.Empty(Directory.GetDirectories(_destination));
    }

    [Fact]
    public async Task A_cut_off_backup_is_named_before_the_passphrase_is_asked_for()
    {
        var file = await SnapshotAsync();
        File.WriteAllBytes(file, File.ReadAllBytes(file)[..^100]);

        Assert.Equal(6, await RunBare(BackupArchiveTests.Phrase + "\n", "--file", file));

        Assert.Contains("incomplete or damaged", _error.ToString());
        Assert.Contains(file, _error.ToString());
        Assert.DoesNotContain("passphrase", _output.ToString() + _error, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What was encrypted is itself no usable store: the passphrase opened it, so it is not the reason.</summary>
    [Theory]
    [InlineData("manifest")]
    [InlineData("database")]
    [InlineData("no zip")]
    public async Task Content_that_opens_and_does_not_add_up_is_damage_and_not_the_passphrase(string kind)
    {
        var file = await SnapshotAsync();
        using var plain = new MemoryStream(); using (var input = File.OpenRead(file)) BackupArchive.Decrypt(input, plain, BackupArchiveTests.Phrase);
        plain.Position = 0;
        if (kind == "no zip") plain.SetLength(100);
        else
        {
            using var zip = new ZipArchive(plain, ZipArchiveMode.Update, true);
            var broken = new byte[5000];
            JsonNode manifest; using (var stream = zip.GetEntry("manifest.json")!.Open()) manifest = JsonNode.Parse(stream)!;
            if (kind == "database")
            {
                zip.GetEntry("team.db")!.Delete(); using (var team = zip.CreateEntry("team.db").Open()) team.Write(broken);
                var entry = manifest["files"]!.AsArray().Single(f => (string?)f!["path"] == "team.db")!;
                entry["sha256"] = Convert.ToHexString(SHA256.HashData(broken)).ToLowerInvariant(); entry["size"] = broken.Length;
            }
            else manifest["files"]![0]!["sha256"] = new string('0', 64);
            zip.GetEntry("manifest.json")!.Delete(); using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()); writer.Write(manifest.ToJsonString());
        }
        File.WriteAllBytes(file, BackupArchiveTests.Encrypt(plain.ToArray()));

        Assert.Equal(6, await Run(file, BackupArchiveTests.Phrase));

        Assert.Contains("The passphrase is correct, but the backup file is damaged", _error.ToString());
        Assert.Empty(Directory.GetDirectories(_destination));
    }

    [Fact]
    public async Task A_name_relative_to_the_current_folder_is_accepted()
    {
        var file = await SnapshotAsync();
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, file);

        Assert.Equal(0, await Run(relative, BackupArchiveTests.Phrase));

        Assert.True(File.Exists(Location.TeamDbPath));
    }

    [Fact]
    public async Task Without_a_backup_file_the_answer_says_what_is_missing()
    {
        Assert.Equal(1, await RunBare(""));
        Assert.Contains("Give the backup file with --file <path>.", _error.ToString());
        Assert.Contains("team restore --file <path>", _error.ToString());
        Assert.DoesNotContain("team unlock", _error.ToString());
    }

    /// <summary>A config on a share, say: the answer was "the passphrase is not correct", and none had been asked for.</summary>
    [Fact]
    public async Task A_config_that_cannot_be_used_is_named_and_not_the_passphrase()
    {
        var file = await SnapshotAsync();
        Assert.Equal(1, await Command("").RunAsync(new[] { "restore", "--file", file, "--config", @"\\?\UNC\localhost\akml-no-such-share\config.json" }));
        Assert.StartsWith("The folder of the config file (--config) cannot be used: ", _error.ToString());
        Assert.DoesNotContain("passphrase is not correct", _error.ToString());
        Assert.Equal(string.Empty, _output.ToString());
    }

    [Fact]
    public async Task A_store_that_is_still_open_names_the_running_engine_and_is_kept()
    {
        if (!OperatingSystem.IsWindows()) return;
        var file = await SnapshotAsync();
        Directory.CreateDirectory(Location.Root); File.WriteAllText(Location.TeamDbPath, "still in use");
        using (new FileStream(Location.TeamDbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            Assert.Equal(6, await Run(file, BackupArchiveTests.Phrase));

        Assert.Contains("engine is still running", _error.ToString());
        Assert.Contains(Location.Root, _error.ToString());
        Assert.Contains("The previous Team store has been kept.", _error.ToString());
        Assert.Equal("still in use", File.ReadAllText(Location.TeamDbPath));
        Assert.Equal(new[] { Location.Root }, Directory.GetDirectories(_destination));
    }

    [Fact]
    public async Task A_confirmation_that_is_not_RESTORE_says_that_nothing_was_changed()
    {
        Assert.Equal(1, await RunBare(BackupArchiveTests.Phrase + "\nyes\n", "--file", await SnapshotAsync()));
        Assert.Contains("Nothing was changed.", _error.ToString());
        Assert.Contains("RESTORE", _error.ToString());
        Assert.False(Directory.Exists(Location.Root));
    }

    /// <summary>AD-45: a folder of one's own is not carried over, so the tool says where backups go now. The date reads as on the page.</summary>
    [Fact]
    public async Task A_restore_names_the_backups_date_and_where_backups_go_from_now_on()
    {
        Assert.Equal(0, await Run(await SnapshotAsync(), BackupArchiveTests.Phrase));
        Assert.Contains("Backup: 2026-11-26 09:00 UTC (manual)", _output.ToString());
        Assert.Contains(Location.DefaultBackupFolder, _output.ToString());
    }

    /// <summary>
    /// AD-23: a console that stands in the store holds the folder a restore replaces, and the default backup folder is in it. The
    /// restore could never work and a running engine was blamed. Said before anything is asked for, with the command to use.
    /// </summary>
    [Theory]
    [InlineData("backups", true)]
    [InlineData("backups", false)]
    [InlineData("", false)]
    public async Task A_command_started_inside_the_store_is_told_so_before_the_passphrase_is_asked_for(string below, bool nameOnly)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Location.Root, "backups")).FullName;
        var file = Path.Combine(folder, "restore.akmlbackup"); File.Copy(await SnapshotAsync(), file);
        var current = Path.Combine(Location.Root, below).ToUpperInvariant();

        Assert.Equal(1, await Command(BackupArchiveTests.Phrase + "\nRESTORE\n", current).RunAsync(new[]
            { "restore", "--config", Location.ConfigPath!, "--file", nameOnly ? "restore.akmlbackup" : file }));

        Assert.Equal(string.Empty, _output.ToString());
        Assert.Contains("inside the Team store", _error.ToString());
        Assert.Contains($"--file \"{file}\"", _error.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Nothing was changed.", _error.ToString());
        Assert.DoesNotContain("engine is still running", _error.ToString());
        Assert.Equal(0, _service.Calls);
        Assert.Equal(new[] { Location.Root }, Directory.GetDirectories(_destination));
    }

    [Theory]
    [InlineData("")]                                      // the folder around the store
    [InlineData("team.before-restore-20261230-100000")]   // begins with the store's name and is not in it
    public async Task A_command_started_beside_the_store_restores_a_name_from_its_own_folder(string beside)
    {
        Directory.CreateDirectory(Location.Root);
        var current = Directory.CreateDirectory(Path.Combine(_destination, beside)).FullName;
        File.Copy(await SnapshotAsync(), Path.Combine(current, "restore.akmlbackup"));

        Assert.Equal(0, await Command(BackupArchiveTests.Phrase + "\n", current).RunAsync(new[]
            { "restore", "--config", Location.ConfigPath!, "--file", "restore.akmlbackup", "--yes" }));

        Assert.True(File.Exists(Location.TeamDbPath));
    }

    /// <summary>AD-47: a mistyped <c>--config</c> made a store in a new folder and said "Team store restored."</summary>
    [Fact]
    public async Task The_store_is_named_before_the_restore_is_confirmed_and_a_missing_config_is_said()
    {
        var folder = Path.Combine(_destination, "typo", "deeper");
        var config = Path.Combine(folder, "config.json");
        var file = await SnapshotAsync();

        Assert.Equal(1, await Command(BackupArchiveTests.Phrase + "\nno\n").RunAsync(new[] { "restore", "--file", file, "--config", config }));

        var text = _output.ToString();
        Assert.Contains("The config file does not exist: " + config, text);
        Assert.Contains($"A new Team store will be created: {Path.Combine(folder, "team")}", text);
        Assert.True(text.IndexOf("will be created", StringComparison.Ordinal) < text.IndexOf("Type RESTORE", StringComparison.Ordinal));
        Assert.DoesNotContain("will be lost", text);   // there is nothing here to lose
        // "Nothing was changed." has to be true of the folders the backup was unpacked beside, too.
        Assert.Contains("Nothing was changed.", _error.ToString());
        Assert.Empty(Directory.GetFileSystemEntries(_destination));
    }

    [Fact]
    public async Task An_existing_store_that_will_be_replaced_is_named()
    {
        Directory.CreateDirectory(Location.Root); File.WriteAllText(Location.ConfigPath!, "{}");
        Assert.Equal(1, await RunBare(BackupArchiveTests.Phrase + "\nno\n", "--file", await SnapshotAsync()));
        Assert.Contains("This Team store will be replaced: " + Location.Root, _output.ToString());
        Assert.Contains("will be lost, including audit entries", _output.ToString());
        Assert.DoesNotContain("config file", _output.ToString());
    }

    [Fact]
    public async Task Applying_a_verified_backup_rolls_back_if_the_local_key_protector_fails()
    {
        var file = await SnapshotAsync(); Directory.CreateDirectory(Location.Root); File.WriteAllText(Location.TeamDbPath, "damaged old store");
        var kept = SeedDefaultFolder(file, "AKML-Team-20261125-020000-scheduled.akmlbackup");
        using var prepared = RestoreOperation.Prepare(Location, file, BackupArchiveTests.Phrase);
        Assert.Throws<CryptographicException>(() => prepared.Apply(new FailingProtector(), new OtherMachine(), BackupArchiveTests.Phrase, "tester"));
        Assert.Equal("damaged old store", File.ReadAllText(Location.TeamDbPath));
        Assert.Empty(Directory.GetDirectories(_destination, "team.before-restore-*"));
        Assert.True(File.Exists(kept));
    }

    /// <summary>Review R11: the default backup folder is <c>team\backups</c>, inside the folder a restore replaces.</summary>
    [Fact]
    public async Task Archives_of_the_default_folder_stay_in_the_restored_stores_default_folder()
    {
        var file = await SnapshotAsync();
        Directory.CreateDirectory(Location.Root); File.WriteAllText(Path.Combine(Location.Root, "old-marker.txt"), "old store");
        var earlier = SeedDefaultFolder(file, "AKML-Team-20261125-020000-scheduled.akmlbackup");
        var restoredFrom = SeedDefaultFolder(file, "AKML-Team-20261126-090000-manual.akmlbackup");

        Assert.Equal(0, await Run(restoredFrom, BackupArchiveTests.Phrase));

        var old = Assert.Single(Directory.GetDirectories(_destination, "team.before-restore-*"));
        Assert.Equal("old store", File.ReadAllText(Path.Combine(old, "old-marker.txt")));
        // The previous folder is the one the administrator removes: it must not be where the backups are.
        Assert.False(Directory.Exists(Path.Combine(old, "backups")));
        Assert.Empty(Directory.GetFiles(old, "*.akmlbackup", SearchOption.AllDirectories));
        Assert.True(File.Exists(earlier)); Assert.True(File.Exists(restoredFrom));
        using var restored = TeamServices.Create(Location, true, keyProtector: new OtherMachine(), clock: () => _source.Kit.Now, kdfIterations: 1000);
        Assert.Equal(Location.DefaultBackupFolder, restored.Backups.Status().Folder);
        Assert.Equal(new[] { Path.GetFileName(earlier), Path.GetFileName(restoredFrom) },
            restored.Backups.List().Select(f => f.Name).Order(StringComparer.Ordinal).ToArray());
    }

    private string SeedDefaultFolder(string archive, string name)
    {
        Directory.CreateDirectory(Location.DefaultBackupFolder);
        var path = Path.Combine(Location.DefaultBackupFolder, name); File.Copy(archive, path); return path;
    }
    private sealed class FailingProtector : IKeyProtector
    {
        public byte[] Protect(byte[] data) => throw new CryptographicException("Test key wrapping failure.");
        public byte[] Unprotect(byte[] data) => throw new CryptographicException();
    }
    private static object? Scalar(string path, string sql)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open(); using var command = connection.CreateCommand(); command.CommandText = sql; return command.ExecuteScalar();
    }
    private static string[] Dump(string path, params string[] tables)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString()); connection.Open();
        if (tables.Length == 0)
        {
            using var list = connection.CreateCommand(); list.CommandText = "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name";
            using var reader = list.ExecuteReader(); var names = new List<string>(); while (reader.Read()) names.Add(reader.GetString(0)); tables = names.ToArray();
        }
        var rows = new List<string>();
        foreach (var table in tables)
        {
            using var command = connection.CreateCommand(); command.CommandText = "SELECT * FROM \"" + table.Replace("\"", "\"\"") + "\"";
            using var reader = command.ExecuteReader();
            while (reader.Read()) { var values = new object[reader.FieldCount]; reader.GetValues(values); rows.Add(table + ":" + JsonSerializer.Serialize(values)); }
        }
        return rows.Order(StringComparer.Ordinal).ToArray();
    }
    private sealed class OtherMachine : IKeyProtector
    {
        public byte[] Protect(byte[] data) => "OTHER:"u8.ToArray().Concat(data.Select(b => (byte)(b ^ 0xa3))).ToArray();
        public byte[] Unprotect(byte[] data) => data.AsSpan().StartsWith("OTHER:"u8) ? data.Skip(6).Select(b => (byte)(b ^ 0xa3)).ToArray() : throw new CryptographicException();
    }
    private sealed class ServiceControl : IServiceControl
    {
        public int Calls;
        public bool Exists() { Calls++; return true; }
        public Task StopAsync(TimeSpan wait) { Calls++; return Task.CompletedTask; }
        public Task StartAsync(TimeSpan wait) { Calls++; return Task.CompletedTask; }
    }
    public void Dispose() { _source.Dispose(); Directory.Delete(_destination, true); }
}
