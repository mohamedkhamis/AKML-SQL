using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AkmlSql.Engine.Team;
using AkmlSql.Engine.Team.Backup;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Backup;

public sealed class BackupArchiveTests
{
    internal const string Phrase = "violet backup lantern harbor";
    internal static Type ArchiveType => Assert.IsAssignableFrom<Type>(typeof(TeamServices).Assembly.GetType("AkmlSql.Engine.Team.Backup.BackupArchive"));
    internal static object? Call(string method, params object[] arguments) => ArchiveType.GetMethod(method)!.Invoke(null, arguments);
    private static readonly byte[] Salt = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
    internal static byte[] Encrypt(byte[] plain, int schema = TeamStore.SchemaVersion)
    {
        using var input = new MemoryStream(plain); using var output = new MemoryStream();
        Call("Encrypt", input, output, BackupKeyStore.DeriveKey(Phrase, Salt, 1000), Salt, 1000, "manual", schema, DateTimeOffset.UtcNow);
        return output.ToArray();
    }
    private static byte[] Decrypt(byte[] bytes, string phrase = Phrase)
    {
        using var input = new MemoryStream(bytes); using var output = new MemoryStream();
        Call("Decrypt", input, output, phrase); return output.ToArray();
    }
    [Theory]
    [InlineData(0)]
    [InlineData(1_048_576)]
    [InlineData(1_048_577)]
    public void Header_and_chunk_boundaries_round_trip(int length)
    {
        var plain = new byte[length]; new Random(48).NextBytes(plain);
        var bytes = Encrypt(plain);
        Assert.Equal("AKMLTB01", Encoding.ASCII.GetString(bytes, 0, 8));
        var headerLength = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(8, 4));
        using var header = JsonDocument.Parse(bytes.AsMemory(12, headerLength));
        Assert.Equal(1, header.RootElement.GetProperty("formatVersion").GetInt32());
        Assert.Equal("PBKDF2-SHA256", header.RootElement.GetProperty("kdf").GetProperty("alg").GetString());
        Assert.Equal(16, Convert.FromBase64String(header.RootElement.GetProperty("kdf").GetProperty("salt").GetString()!).Length);
        Assert.Equal(1_048_576, header.RootElement.GetProperty("cipher").GetProperty("chunkSize").GetInt32());
        Assert.Equal(8, Convert.FromBase64String(header.RootElement.GetProperty("cipher").GetProperty("noncePrefix").GetString()!).Length);
        Assert.Equal(plain, Decrypt(bytes));
    }
    [Fact]
    public void Wrong_passphrase_header_or_cipher_tampering_truncation_and_reordering_are_refused()
    {
        var bytes = Encrypt(new byte[2 * 1_048_576 + 1]);
        Assert.ThrowsAny<Exception>(() => Decrypt(bytes, "another incorrect passphrase"));
        var changed = bytes.ToArray(); changed[^1] ^= 1;
        Assert.ThrowsAny<Exception>(() => Decrypt(changed));
        var headerLength = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(8, 4));
        var first = 12 + headerLength;
        var second = first + 4 + 1_048_576 + 16;
        var third = second + 4 + 1_048_576 + 16;
        Assert.ThrowsAny<Exception>(() => Decrypt(bytes[..third]));
        Assert.ThrowsAny<Exception>(() => Decrypt(bytes[..^1]));
        var reordered = bytes[..first].Concat(bytes[second..third]).Concat(bytes[first..second]).Concat(bytes[third..]).ToArray();
        Assert.ThrowsAny<Exception>(() => Decrypt(reordered));
        var header = JsonNode.Parse(bytes.AsSpan(12, headerLength))!;
        header["kind"] = "scheduled";
        var different = Encoding.UTF8.GetBytes(header.ToJsonString());
        using var stream = new MemoryStream(); stream.Write(bytes, 0, 8);
        var size = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(size, different.Length);
        stream.Write(size); stream.Write(different); stream.Write(bytes.AsSpan(first));
        Assert.ThrowsAny<Exception>(() => Decrypt(stream.ToArray()));
    }
    [Fact]
    public void Creating_a_backup_refuses_a_manifest_larger_than_the_restore_limit()
    {
        var directory = string.Join("/", Enumerable.Repeat(new string('a', 200), 10));
        var files = Enumerable.Range(0, 8500).Select(i =>
            new BackupArchive.ManifestFile($"files/users/{directory}/{i}.json", new string('0', 64), 1)).ToList();
        using var output = new MemoryStream();
        using var zip = new ZipArchive(output, ZipArchiveMode.Create);
        var error = Assert.Throws<InvalidDataException>(() => BackupArchive.WriteManifest(zip, files, "1"));
        Assert.Contains("manifest", error.Message);
    }

    [Fact]
    public async Task Snapshots_include_the_databases_files_and_master_key_and_verify_every_manifest_hash()
    {
        using var kit = new TeamTestKit(); kit.SetState("on");
        Assert.Empty(kit.Services.BackupKey.SetPassphrase(Phrase));
        var userFile = Path.Combine(kit.Location.UsersFolder, "owner", "snippets", "mine.akmlsnippet");
        Directory.CreateDirectory(Path.GetDirectoryName(userFile)!); File.WriteAllText(userFile, "private content 048");
        var archive = Path.Combine(kit.Folder, "test.akmlbackup");
        await (Task)Call("CreateSnapshotAsync", kit.Services, archive, "manual")!;
        var good = Path.Combine(kit.Folder, "good-restore");
        using (var restored = (BackupPayload)Call("ExtractVerified", archive, Phrase, good)!)
        {
            Assert.Equal(kit.Services.Secrets.ExportMasterKey(), restored.MasterKey);
            Assert.Equal("private content 048", File.ReadAllText(Path.Combine(good, "users", "owner", "snippets", "mine.akmlsnippet")));
            Assert.False(File.Exists(Path.Combine(good, "master.key")));
        }
        var plain = Decrypt(File.ReadAllBytes(archive));
        using var zipStream = new MemoryStream(); zipStream.Write(plain); zipStream.Position = 0;
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Update, leaveOpen: true))
        {
            Assert.NotNull(zip.GetEntry("team.db")); Assert.NotNull(zip.GetEntry("audit.db")); Assert.NotNull(zip.GetEntry("history.db"));
            Assert.NotNull(zip.GetEntry("master.key")); Assert.NotNull(zip.GetEntry("files/users/owner/snippets/mine.akmlsnippet"));
            var manifest = zip.GetEntry("manifest.json")!;
            JsonNode document; using (var reader = new StreamReader(manifest.Open())) document = JsonNode.Parse(reader.ReadToEnd())!;
            document["files"]![0]!["sha256"] = new string('0', 64);
            manifest.Delete(); using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open()); writer.Write(document.ToJsonString());
        }
        File.WriteAllBytes(archive, Encrypt(zipStream.ToArray()));
        Assert.ThrowsAny<Exception>(() => Call("ExtractVerified", archive, Phrase, Path.Combine(kit.Folder, "bad-restore")));
    }

    [Theory]
    [InlineData("../escaped.txt")]
    [InlineData("files/users/owner/../escaped.txt")]
    [InlineData("files/users/owner/name:stream")]
    public void Unsafe_zip_paths_are_rejected_before_creating_a_restore_directory(string path)
    {
        using var kit = new TeamTestKit(); using var body = new MemoryStream();
        using (var zip = new ZipArchive(body, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry(path).Open())) writer.Write("unsafe");
        var archive = Path.Combine(kit.Folder, "unsafe.akmlbackup"); File.WriteAllBytes(archive, Encrypt(body.ToArray()));
        var stage = Path.Combine(kit.Folder, "stage");
        Assert.ThrowsAny<Exception>(() => Call("ExtractVerified", archive, Phrase, stage));
        Assert.False(Directory.Exists(stage)); Assert.False(File.Exists(Path.Combine(kit.Folder, "escaped.txt")));
    }
}
