using Xunit;
using System.Security.Cryptography;
using System.Text;
using AkmlSql.Engine.Team.Secrets;

namespace AkmlSql.Engine.Tests.Team;

/// <summary>
/// Spec 048 (T018, research R13, storage-and-backup.md §2): the team master key is made once, protected on disk, and every
/// stored secret is AES-256-GCM under it, bound to the row it belongs to.
/// </summary>
public sealed class TeamSecretVaultTests : IDisposable
{
    private readonly string _keys = Directory.CreateTempSubdirectory("akml-team-keys-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_keys, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void The_master_key_is_made_once_and_reused()
    {
        var first = new TeamSecretVault(_keys, new MarkingProtector());
        var blob = first.Protect(Encoding.UTF8.GetBytes("s3cret!"), "shared_connections:c1:password");

        var second = new TeamSecretVault(_keys, new MarkingProtector());
        Assert.Equal("s3cret!", Encoding.UTF8.GetString(second.Unprotect(blob, "shared_connections:c1:password")));
        Assert.Single(Directory.GetFiles(_keys, "master.key"));
    }

    [Fact]
    public void A_string_round_trips()
    {
        var vault = new TeamSecretVault(_keys, new MarkingProtector());
        var blob = vault.ProtectString("p@ss word", "personal_connections:p1:password");

        Assert.Equal("p@ss word", vault.UnprotectString(blob, "personal_connections:p1:password"));
        Assert.True(blob.Length >= 12 + 16 + Encoding.UTF8.GetByteCount("p@ss word"));
    }

    [Fact]
    public void A_secret_copied_to_another_row_does_not_decrypt()
    {
        var vault = new TeamSecretVault(_keys, new MarkingProtector());
        var blob = vault.ProtectString("secret", "shared_connections:c1:password");

        Assert.ThrowsAny<CryptographicException>(() => vault.UnprotectString(blob, "shared_connections:c2:password"));
    }

    [Fact]
    public void A_changed_byte_or_a_cut_blob_does_not_decrypt()
    {
        var vault = new TeamSecretVault(_keys, new MarkingProtector());
        var blob = vault.ProtectString("secret", "aad");

        var flipped = (byte[])blob.Clone();
        flipped[^1] ^= 0x01;
        Assert.ThrowsAny<CryptographicException>(() => vault.Unprotect(flipped, "aad"));
        Assert.ThrowsAny<CryptographicException>(() => vault.Unprotect(blob[..20], "aad"));
    }

    [Fact]
    public void The_key_file_is_written_through_the_protector()
    {
        var protector = new MarkingProtector();
        var vault = new TeamSecretVault(_keys, protector);
        vault.ProtectString("x", "aad");

        var file = File.ReadAllBytes(Path.Combine(_keys, "master.key"));
        Assert.True(file.AsSpan().StartsWith(MarkingProtector.Mark));
        Assert.Equal(32, vault.ExportMasterKey().Length);
    }

    [Fact]
    public void An_imported_master_key_decrypts_what_the_old_one_encrypted()
    {
        var source = new TeamSecretVault(_keys, new MarkingProtector());
        var blob = source.ProtectString("moves with the backup", "aad");
        var key = source.ExportMasterKey();

        var other = Directory.CreateTempSubdirectory("akml-team-keys-other-").FullName;
        try
        {
            var target = new TeamSecretVault(other, new MarkingProtector());
            target.ImportMasterKey(key);
            Assert.Equal("moves with the backup", target.UnprotectString(blob, "aad"));
        }
        finally
        {
            Directory.Delete(other, recursive: true);
        }
    }

    [SkippableFact]
    public void With_dpapi_the_key_file_never_holds_the_raw_key()
    {
        Skip.IfNot(OperatingSystem.IsWindows());
        var vault = new TeamSecretVault(_keys, new DpapiMachineKeyProtector("AKML SQL Team master key v1"));
        vault.ProtectString("x", "aad");

        var raw = vault.ExportMasterKey();
        var file = File.ReadAllBytes(Path.Combine(_keys, "master.key"));
        Assert.False(file.AsSpan().IndexOf(raw) >= 0);
        Assert.Equal("x", new TeamSecretVault(_keys, new DpapiMachineKeyProtector("AKML SQL Team master key v1"))
            .UnprotectString(vault.ProtectString("x", "aad"), "aad"));
    }

    /// <summary>A reversible stand-in for DPAPI that marks what it protected.</summary>
    private sealed class MarkingProtector : IKeyProtector
    {
        public static readonly byte[] Mark = "TEST-PROTECTED:"u8.ToArray();

        public byte[] Protect(byte[] data) => Mark.Concat(data.Select(b => (byte)(b ^ 0x5A))).ToArray();

        public byte[] Unprotect(byte[] data)
        {
            if (!data.AsSpan().StartsWith(Mark)) throw new CryptographicException("Not protected by this protector.");
            return data.Skip(Mark.Length).Select(b => (byte)(b ^ 0x5A)).ToArray();
        }
    }
}
