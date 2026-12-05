using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AkmlSql.Engine.Team.Secrets;

namespace AkmlSql.Engine.Team.Backup;

/// <summary>
/// Spec 048 (T056, storage-and-backup.md §2): the key backups are encrypted with, so scheduled backups run unattended. The
/// owner gives a passphrase of at least 12 characters when Team mode is turned on; the key is PBKDF2-HMAC-SHA256(passphrase,
/// 16-byte salt, 600,000 iterations) and is kept in <c>keys\backup.key</c>, protected by DPAPI <c>LocalMachine</c> with the
/// entropy <see cref="Entropy"/> and written atomically. The passphrase itself is never stored; a restore asks for it again.
/// </summary>
public sealed class BackupKeyStore
{
    public const string Entropy = "AKML SQL Team backup key v1";
    public const int MinPassphraseLength = 12;
    public const int Iterations = 600_000;
    public const string TooShortText = "Use a passphrase of at least 12 characters.";

    private static readonly object ReplaceLock = new();
    private readonly string _path;
    private readonly IKeyProtector _protector;
    private readonly int _iterations;

    /// <param name="iterations">600,000 in the engine; tests may lower it.</param>
    public BackupKeyStore(string keysFolder, IKeyProtector protector, int iterations = Iterations)
    {
        ArgumentException.ThrowIfNullOrEmpty(keysFolder);
        _path = Path.Combine(keysFolder, "backup.key");
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        _iterations = iterations;
    }

    public bool HasPassphrase => File.Exists(_path);

    /// <summary>Derives and stores the backup key. Returns the problems (empty when stored).</summary>
    public IReadOnlyList<string> SetPassphrase(string? passphrase)
    {
        if (string.IsNullOrEmpty(passphrase) || passphrase.Length < MinPassphraseLength) return new[] { TooShortText };

        var salt = RandomNumberGenerator.GetBytes(16);
        var key = DeriveKey(passphrase, salt, _iterations);
        var record = JsonSerializer.SerializeToUtf8Bytes(new Record
        {
            Version = 1,
            Salt = Convert.ToBase64String(salt),
            Iterations = _iterations,
            Key = Convert.ToBase64String(key),
        });
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var dir = Path.GetDirectoryName(_path)!;
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(temp, _protector.Protect(record));
            lock (ReplaceLock) File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(record);
            if (File.Exists(temp)) File.Delete(temp);
        }
        return Array.Empty<string>();
    }

    /// <summary>The stored key with the salt and iterations a backup file records; false when none is stored or it cannot be read.</summary>
    public bool TryGetKey(out byte[] key, out byte[] salt, out int iterations)
    {
        key = Array.Empty<byte>();
        salt = Array.Empty<byte>();
        iterations = 0;
        if (!File.Exists(_path)) return false;
        try
        {
            byte[] protectedRecord;
            lock (ReplaceLock) protectedRecord = File.ReadAllBytes(_path);
            var plain = _protector.Unprotect(protectedRecord);
            try
            {
                var record = JsonSerializer.Deserialize<Record>(plain);
                if (record?.Version != 1 || record.Key == null || record.Salt == null) return false;
                key = Convert.FromBase64String(record.Key);
                salt = Convert.FromBase64String(record.Salt);
                iterations = record.Iterations;
                return key.Length == 32 && salt.Length == 16 && iterations > 0;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plain);
            }
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or IOException)
        {
            return false;
        }
    }

    /// <summary>The backup key for a passphrase (a restore derives it from the passphrase typed and the file's salt).</summary>
    public static byte[] DeriveKey(string passphrase, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(passphrase), salt, iterations, HashAlgorithmName.SHA256, 32);

    private sealed class Record
    {
        public int Version { get; set; }
        public string? Salt { get; set; }
        public int Iterations { get; set; }
        public string? Key { get; set; }
    }
}
