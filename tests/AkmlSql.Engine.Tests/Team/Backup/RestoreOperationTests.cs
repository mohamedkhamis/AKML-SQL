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
    private TeamSupportCommand Command(string input) => new(new StringReader(input), _output, _error,
        _ => { _opened++; return TeamServices.Create(Location, true, keyProtector: new OtherMachine(), kdfIterations: 1000); },
        _service, () => @"OTHER\administrator", () => (new OtherMachine(), new OtherMachine()));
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
