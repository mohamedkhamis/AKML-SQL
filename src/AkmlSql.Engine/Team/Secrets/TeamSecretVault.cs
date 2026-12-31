using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace AkmlSql.Engine.Team.Secrets;

/// <summary>Protects the team master key on disk. DPAPI in production; a reversible stand-in in tests.</summary>
public interface IKeyProtector
{
    byte[] Protect(byte[] data);

    byte[] Unprotect(byte[] data);
}

/// <summary>
/// Spec 048 (research R13): DPAPI <c>LocalMachine</c> scope with fixed entropy. Both the service (LocalSystem) and the support
/// tool (an elevated administrator) can use the key on this machine; the Team folder's ACL keeps everyone else out.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiMachineKeyProtector(string entropy) : IKeyProtector
{
    private readonly byte[] _entropy = Encoding.UTF8.GetBytes(entropy);

    public byte[] Protect(byte[] data) => ProtectedData.Protect(data, _entropy, DataProtectionScope.LocalMachine);

    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, _entropy, DataProtectionScope.LocalMachine);
}

/// <summary>
/// Spec 048 (T021, contracts/storage-and-backup.md §2): every stored secret — shared-connection passwords, remembered
/// personal passwords — is AES-256-GCM under one random team master key, laid out <c>nonce(12) ‖ ciphertext ‖ tag(16)</c>,
/// with AAD <c>{table}:{rowId}:{purpose}</c> so a secret copied to another row does not decrypt. The master key lives in
/// <c>keys\master.key</c>, protected by an <see cref="IKeyProtector"/>; a backup carries it inside its encrypted body
/// (<see cref="ExportMasterKey"/> / <see cref="ImportMasterKey"/>) so secrets survive a restore on another computer.
/// Never logs a secret or the key.
/// </summary>
public sealed class TeamSecretVault
{
    public const string MasterKeyEntropy = "AKML SQL Team master key v1";

    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int KeySize = 32;

    private readonly string _keysFolder;
    private readonly IKeyProtector _protector;
    private readonly object _lock = new();
    private byte[]? _masterKey;

    public TeamSecretVault(string keysFolder, IKeyProtector protector)
    {
        _keysFolder = keysFolder ?? throw new ArgumentNullException(nameof(keysFolder));
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
    }

    private string MasterKeyPath => Path.Combine(_keysFolder, "master.key");

    public byte[] Protect(byte[] plaintext, string aad)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plaintext.Length];
        var tag = new byte[TagSize];
        using (var aes = new AesGcm(MasterKey(), TagSize))
            aes.Encrypt(nonce, plaintext, cipher, tag, Encoding.UTF8.GetBytes(aad ?? string.Empty));

        var blob = new byte[NonceSize + cipher.Length + TagSize];
        nonce.CopyTo(blob, 0);
        cipher.CopyTo(blob, NonceSize);
        tag.CopyTo(blob, NonceSize + cipher.Length);
        return blob;
    }

    /// <exception cref="CryptographicException">The blob was changed, cut, or belongs to another row.</exception>
    public byte[] Unprotect(byte[] blob, string aad)
    {
        ArgumentNullException.ThrowIfNull(blob);
        if (blob.Length < NonceSize + TagSize)
            throw new CryptographicException("The secret is damaged.");

        var nonce = blob.AsSpan(0, NonceSize);
        var cipher = blob.AsSpan(NonceSize, blob.Length - NonceSize - TagSize);
        var tag = blob.AsSpan(blob.Length - TagSize, TagSize);
        var plain = new byte[cipher.Length];
        using var aes = new AesGcm(MasterKey(), TagSize);
        aes.Decrypt(nonce, cipher, tag, plain, Encoding.UTF8.GetBytes(aad ?? string.Empty));
        return plain;
    }

    public byte[] ProtectString(string plaintext, string aad) => Protect(Encoding.UTF8.GetBytes(plaintext ?? string.Empty), aad);

    public string UnprotectString(byte[] blob, string aad) => Encoding.UTF8.GetString(Unprotect(blob, aad));

    /// <summary>The raw master key, for a backup's encrypted body only.</summary>
    public byte[] ExportMasterKey() => (byte[])MasterKey().Clone();

    /// <summary>Replaces the master key (a restore), protected with this machine's protector.</summary>
    public void ImportMasterKey(byte[] key)
    {
        if (key is not { Length: KeySize }) throw new ArgumentException("A team master key is 32 bytes.", nameof(key));
        lock (_lock)
        {
            WriteKeyFile(key);
            _masterKey = (byte[])key.Clone();
        }
    }

    private byte[] MasterKey()
    {
        var cached = _masterKey;
        if (cached != null) return cached;
        lock (_lock)
        {
            if (_masterKey != null) return _masterKey;
            if (File.Exists(MasterKeyPath))
            {
                var key = _protector.Unprotect(File.ReadAllBytes(MasterKeyPath));
                if (key.Length != KeySize) throw new CryptographicException("The team master key file is damaged.");
                _masterKey = key;
            }
            else
            {
                var key = RandomNumberGenerator.GetBytes(KeySize);
                WriteKeyFile(key);
                _masterKey = key;
            }
            return _masterKey;
        }
    }

    private void WriteKeyFile(byte[] key)
    {
        Directory.CreateDirectory(_keysFolder);
        var temp = MasterKeyPath + ".tmp";
        File.WriteAllBytes(temp, _protector.Protect(key));
        File.Move(temp, MasterKeyPath, overwrite: true);
    }
}
