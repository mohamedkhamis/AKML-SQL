using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AkmlSql.Engine.Team.Backup;

public sealed class BackupPayload(BackupHeader header, byte[] masterKey) : IDisposable
{
    public BackupHeader Header { get; } = header;
    public byte[] MasterKey { get; } = masterKey;
    public void Dispose() => CryptographicOperations.ZeroMemory(MasterKey);
}

public static partial class BackupArchive
{
    private const int MaxManifestBytes = 16 * 1024 * 1024;
    internal sealed record ManifestFile(string Path, string Sha256, long Size);
    private sealed record Manifest(List<ManifestFile> Files, int StoreSchemaVersion, string AkmlVersion);

    /// <remarks>Code review of PR #262 (second round): async, so the history initialisation is awaited — it blocked a thread-pool
    /// thread for its length on every manual backup (CLAUDE.md, Async patterns).</remarks>
    public static async Task<BackupHeader> CreateSnapshotAsync(TeamServices team, string path, string kind)
    {
        if (!team.BackupKey.TryGetKey(out var key, out var salt, out var iterations))
            throw new InvalidOperationException("Set a backup passphrase before making a backup.");
        var work = Path.Combine(team.Location.Root, ".backup-work-" + Guid.NewGuid().ToString("N"));
        var temporary = Path.GetFullPath(path) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            team.Store.EnsureCreated(); _ = team.Audit; await team.History.EnsureInitializedAsync().ConfigureAwait(false);
            Directory.CreateDirectory(work);
            var databases = new[] { team.Location.TeamDbPath, team.Location.AuditDbPath, team.Location.HistoryDbPath };
            foreach (var database in databases)
            {
                using var source = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Pooling = false }.ToString());
                using var destination = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(work, Path.GetFileName(database)), Pooling = false }.ToString());
                source.Open(); destination.Open();
                // The copy asks for its lock once: without this a backup fails when another connection is just closing the database.
                using (var wait = source.CreateCommand()) { wait.CommandText = "PRAGMA busy_timeout=5000"; wait.ExecuteNonQuery(); }
                source.BackupDatabase(destination);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
            BackupHeader header;
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var encrypted = BeginEncryption(output, key, salt, iterations, kind, TeamStore.SchemaVersion, team.Store.Now(), out header))
            {
                using (var zip = new ZipArchive(encrypted, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var manifest = new List<ManifestFile>();
                    foreach (var database in databases) AddFile(zip, manifest, Path.GetFileName(database), Path.Combine(work, Path.GetFileName(database)));
                    foreach (var folder in new[] { team.Location.UsersFolder, team.Location.SharedFolder })
                    {
                        FileAttributes attributes;
                        try { attributes = File.GetAttributes(folder); }
                        catch (FileNotFoundException) { continue; }
                        catch (DirectoryNotFoundException) { continue; }
                        if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                        var options = new EnumerationOptions
                        {
                            RecurseSubdirectories = true,
                            AttributesToSkip = FileAttributes.ReparsePoint,
                            IgnoreInaccessible = false,
                        };
                        foreach (var file in Directory.EnumerateFiles(folder, "*", options))
                            AddFile(zip, manifest, "files/" + Path.GetRelativePath(team.Location.Root, file).Replace('\\', '/'), file);
                    }
                    var master = team.Secrets.ExportMasterKey();
                    try
                    {
                        using (var entry = zip.CreateEntry("master.key").Open()) entry.Write(master);
                        manifest.Add(new("master.key", Hash(master), master.Length));
                    }
                    finally { CryptographicOperations.ZeroMemory(master); }
                    WriteManifest(zip, manifest, header.AkmlVersion);
                }
                encrypted.Complete();
            }
            File.Move(temporary, Path.GetFullPath(path), overwrite: false);
            return header;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (File.Exists(temporary)) File.Delete(temporary);
            if (Directory.Exists(work)) Directory.Delete(work, recursive: true);
        }
    }

    internal static void WriteManifest(ZipArchive zip, List<ManifestFile> files, string akmlVersion)
    {
        using var metadata = zip.CreateEntry("manifest.json").Open();
        JsonSerializer.Serialize(metadata, new Manifest(files, TeamStore.SchemaVersion, akmlVersion), Json);
        if (metadata.Position > MaxManifestBytes)
            throw new InvalidDataException("Backup manifest is too large.");
    }

    private static void AddFile(ZipArchive zip, List<ManifestFile> manifest, string name, string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        var (hash, size) = CopyHash(input, entry); manifest.Add(new(name, hash, size));
    }
    private static (string Hash, long Size) CopyHash(Stream input, Stream output)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[65_536]; long size = 0; int count;
        while ((count = input.Read(buffer)) != 0) { output.Write(buffer, 0, count); hash.AppendData(buffer, 0, count); size += count; }
        return (Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(), size);
    }
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    /// <summary>Authenticates the entire archive before extracting into a new, private staging directory.</summary>
    /// <exception cref="DamagedBackupException">The passphrase opened the archive, and its content is damaged.</exception>
    public static BackupPayload ExtractVerified(string path, string passphrase, string destination)
        => ExtractVerified(path, passphrase, destination, root => Directory.CreateDirectory(root));

    internal static BackupPayload ExtractVerified(string path, string passphrase, string destination, Action<string> createDirectory)
    {
        var root = Path.GetFullPath(destination);
        if (!Path.IsPathFullyQualified(destination) || Directory.Exists(root) || File.Exists(root) || Path.GetDirectoryName(root) == null)
            throw new ArgumentException("Restore staging must be a new absolute directory.");
        using var input = File.OpenRead(path); using var spool = new EncryptedBackupSpool();
        var header = Decrypt(input, spool, passphrase); spool.Seal();
        try { return Unpack(spool, header, root, createDirectory); }
        catch (Exception ex) when (IsDamage(ex)) { throw new DamagedBackupException(ex); }
    }

    private static BackupPayload Unpack(EncryptedBackupSpool spool, BackupHeader header, string root, Action<string> createDirectory)
    {
        using var zip = new ZipArchive(spool, ZipArchiveMode.Read, leaveOpen: true);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
            if (!AllowedName(entry.FullName) || !names.Add(entry.FullName) || ((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000)
                throw new InvalidDataException("Invalid or duplicate backup path.");
        var metadata = zip.GetEntry("manifest.json") ?? throw new InvalidDataException("Missing backup manifest.");
        if (metadata.Length > MaxManifestBytes) throw new InvalidDataException("Backup manifest is too large.");
        Manifest manifest; using (var stream = metadata.Open()) manifest = JsonSerializer.Deserialize<Manifest>(stream, Json) ?? throw new InvalidDataException("Invalid backup manifest.");
        if (manifest.Files == null || manifest.StoreSchemaVersion != header.StoreSchemaVersion || manifest.AkmlVersion != header.AkmlVersion || manifest.Files.Count != zip.Entries.Count - 1)
            throw new InvalidDataException("Backup manifest does not match its header or entries.");
        var expected = new Dictionary<string, ManifestFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
            if (file == null || file.Path == "manifest.json" || !AllowedName(file.Path) || file.Size < 0 || !expected.TryAdd(file.Path, file))
                throw new InvalidDataException("Invalid backup manifest entry.");
        foreach (var required in new[] { "team.db", "audit.db", "history.db", "master.key" })
            if (!expected.ContainsKey(required)) throw new InvalidDataException("Backup is missing required data.");
        byte[]? master = null; var created = false;
        try
        {
            createDirectory(root); created = true;
            foreach (var entry in zip.Entries.Where(e => e.FullName != "manifest.json"))
            {
                if (!expected.TryGetValue(entry.FullName, out var wanted) || wanted.Size != entry.Length)
                    throw new InvalidDataException("Backup entry size does not match its manifest.");
                using var source = entry.Open(); string actual; long length;
                if (entry.FullName == "master.key")
                {
                    if (entry.Length != 32) throw new InvalidDataException("Invalid backup master key.");
                    master = new byte[32]; source.ReadExactly(master); actual = Hash(master); length = master.Length;
                }
                else
                {
                    var relative = entry.FullName.StartsWith("files/", StringComparison.Ordinal) ? entry.FullName[6..] : entry.FullName;
                    var target = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Backup path escapes the staging directory.");
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    (actual, length) = CopyHash(source, output);
                }
                if (actual != wanted.Sha256 || length != wanted.Size) throw new InvalidDataException("Backup manifest hash does not match.");
            }
            return new BackupPayload(header, master ?? throw new InvalidDataException("Missing backup master key."));
        }
        catch
        {
            if (master != null) CryptographicOperations.ZeroMemory(master);
            if (created && Directory.Exists(root)) Directory.Delete(root, recursive: true);
            throw;
        }
    }

    private static bool AllowedName(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Contains('\\') || name.Contains(':') || name.StartsWith('/') ||
            name.Split('/').Any(p => string.IsNullOrWhiteSpace(p) || p is "." or ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return false;
        return name is "team.db" or "audit.db" or "history.db" or "master.key" or "manifest.json" ||
            name.StartsWith("files/users/", StringComparison.Ordinal) || name.StartsWith("files/shared/", StringComparison.Ordinal);
    }
}
