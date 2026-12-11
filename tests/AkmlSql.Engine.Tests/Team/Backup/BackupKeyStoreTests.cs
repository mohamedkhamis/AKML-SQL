using AkmlSql.Engine.Team.Backup;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Backup;

/// <summary>
/// Spec 048 (T056, storage-and-backup.md §2): the backup key is derived from a passphrase of at least 12 characters and kept
/// protected in <c>keys\backup.key</c>; the passphrase is never stored.
/// </summary>
public sealed class BackupKeyStoreTests : IDisposable
{
    private const string Passphrase = "a long backup passphrase";
    private readonly string _keys = Directory.CreateTempSubdirectory("akml-backup-key-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_keys, recursive: true); } catch { /* best effort */ }
    }

    private BackupKeyStore NewStore() => new(_keys, new TeamTestKit.TestKeyProtector(), iterations: 1_000);

    [Fact]
    public void A_passphrase_shorter_than_12_characters_is_refused()
    {
        var store = NewStore();

        Assert.Equal(new[] { BackupKeyStore.TooShortText }, store.SetPassphrase("eleven char"));
        Assert.Equal(new[] { BackupKeyStore.TooShortText }, store.SetPassphrase(null));
        Assert.False(store.HasPassphrase);
    }

    [Fact]
    public void The_stored_key_is_the_pbkdf2_of_the_passphrase_and_its_salt()
    {
        var store = NewStore();

        Assert.Empty(store.SetPassphrase(Passphrase));

        Assert.True(store.HasPassphrase);
        Assert.True(store.TryGetKey(out var key, out var salt, out var iterations));
        Assert.Equal(1_000, iterations);
        Assert.Equal(16, salt.Length);
        Assert.Equal(BackupKeyStore.DeriveKey(Passphrase, salt, iterations), key);
    }

    [Fact]
    public void The_file_holds_neither_the_passphrase_nor_the_key_in_clear()
    {
        var store = NewStore();
        store.SetPassphrase(Passphrase);
        store.TryGetKey(out var key, out _, out _);

        var bytes = File.ReadAllBytes(Path.Combine(_keys, "backup.key"));
        var text = System.Text.Encoding.UTF8.GetString(bytes);

        Assert.DoesNotContain(Passphrase, text, StringComparison.Ordinal);
        Assert.DoesNotContain(Convert.ToBase64String(key), text, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_keys, "backup.key.tmp")));
    }

    [Fact]
    public void A_new_passphrase_replaces_the_key_with_a_fresh_salt()
    {
        var store = NewStore();
        store.SetPassphrase(Passphrase);
        store.TryGetKey(out var first, out var firstSalt, out _);

        store.SetPassphrase("another long passphrase");
        store.TryGetKey(out var second, out var secondSalt, out _);

        Assert.NotEqual(firstSalt, secondSalt);
        Assert.NotEqual(first, second);
    }

    [Fact]
    public async Task Concurrent_replacements_leave_one_complete_key_and_no_temporary_files()
    {
        var phrases = Enumerable.Range(1, 12).Select(i => Passphrase + i).ToArray();
        var results = await Task.WhenAll(phrases.Select(p => Task.Run(() => NewStore().SetPassphrase(p))));
        Assert.All(results, result => Assert.Empty(result));
        Assert.True(NewStore().TryGetKey(out var key, out var salt, out var iterations));
        Assert.Single(phrases, p => BackupKeyStore.DeriveKey(p, salt, iterations).SequenceEqual(key));
        Assert.Empty(Directory.GetFiles(_keys, "*.tmp"));
    }

    [Fact]
    public void A_damaged_file_reads_as_no_key()
    {
        var store = NewStore();
        store.SetPassphrase(Passphrase);
        File.WriteAllText(Path.Combine(_keys, "backup.key"), "not protected");

        Assert.False(store.TryGetKey(out _, out _, out _));
    }
}
