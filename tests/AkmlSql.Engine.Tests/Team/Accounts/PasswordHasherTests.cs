using System.Security.Cryptography;
using System.Text;
using AkmlSql.Engine.Team.Accounts;
using Xunit;

namespace AkmlSql.Engine.Tests.Team.Accounts;

/// <summary>
/// Spec 048 (T040, research R6): passwords are stored as <c>pbkdf2-sha256$600000${salt}${hash}</c> (PBKDF2-HMAC-SHA256, 16-byte
/// salt, 32-byte hash, base64). Verification is constant-time; a hash with fewer iterations asks to be re-hashed; and an
/// unknown user is checked against a dummy hash on the same path, so timing does not tell whether the name exists.
/// </summary>
public class PasswordHasherTests
{
    private const string Password = "correct horse battery staple";

    [Fact]
    public void The_stored_form_is_versioned_with_600000_iterations_a_16_byte_salt_and_a_32_byte_hash()
    {
        var stored = new PasswordHasher().Hash(Password);

        var parts = stored.Split('$');
        Assert.Equal(4, parts.Length);
        Assert.Equal("pbkdf2-sha256", parts[0]);
        Assert.Equal("600000", parts[1]);
        Assert.Equal(16, Convert.FromBase64String(parts[2]).Length);
        Assert.Equal(32, Convert.FromBase64String(parts[3]).Length);
        Assert.Equal(600_000, PasswordHasher.Iterations);
    }

    [Fact]
    public void The_hash_is_pbkdf2_sha256_of_the_password_and_salt()
    {
        var stored = new PasswordHasher().Hash(Password);
        var parts = stored.Split('$');

        var expected = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(Password), Convert.FromBase64String(parts[2]), 600_000,
            HashAlgorithmName.SHA256, 32);

        Assert.Equal(Convert.ToBase64String(expected), parts[3]);
    }

    [Fact]
    public void Two_hashes_of_one_password_differ_by_their_salt()
    {
        var hasher = new PasswordHasher(iterations: 1_000);

        Assert.NotEqual(hasher.Hash(Password), hasher.Hash(Password));
    }

    [Fact]
    public void The_right_password_verifies_and_a_wrong_one_does_not()
    {
        var hasher = new PasswordHasher();
        var stored = hasher.Hash(Password);

        Assert.Equal(PasswordVerification.Succeeded, hasher.Verify(Password, stored));
        Assert.Equal(PasswordVerification.Failed, hasher.Verify(Password + "!", stored));
        Assert.Equal(PasswordVerification.Failed, hasher.Verify("Correct horse battery staple", stored));
    }

    [Fact]
    public void A_hash_with_fewer_iterations_verifies_and_asks_to_be_rehashed()
    {
        var older = new PasswordHasher(iterations: 100_000).Hash(Password);

        Assert.Equal(PasswordVerification.SucceededNeedsRehash, new PasswordHasher().Verify(Password, older));
        Assert.Equal(PasswordVerification.Failed, new PasswordHasher().Verify("wrong", older));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("plain-text")]
    [InlineData("bcrypt$10$abc$def")]
    [InlineData("pbkdf2-sha256$notanumber$AAAA$AAAA")]
    [InlineData("pbkdf2-sha256$600000$***$***")]
    [InlineData("pbkdf2-sha256$0$AAAAAAAAAAAAAAAAAAAAAA==$AAAA")]
    public void A_stored_value_that_does_not_parse_fails_and_still_runs_one_derivation(string? stored)
    {
        var hasher = new PasswordHasher(iterations: 1_000);
        var before = hasher.Derivations;

        Assert.Equal(PasswordVerification.Failed, hasher.Verify(Password, stored));
        Assert.Equal(before + 1, hasher.Derivations);
    }

    [Fact]
    public void The_dummy_verification_takes_the_same_path_as_a_real_one()
    {
        var hasher = new PasswordHasher(iterations: 1_000);
        var stored = hasher.Hash(Password);
        var before = hasher.Derivations;

        hasher.Verify(Password, stored);
        var real = hasher.Derivations - before;
        hasher.VerifyDummy(Password);
        var dummy = hasher.Derivations - before - real;

        Assert.Equal(1, real);
        Assert.Equal(1, dummy);
        Assert.Equal(PasswordVerification.Failed, hasher.Verify(Password, hasher.DummyHash));
    }

    [Fact]
    public void The_dummy_hash_uses_the_configured_iterations()
    {
        Assert.StartsWith("pbkdf2-sha256$600000$", new PasswordHasher().DummyHash, StringComparison.Ordinal);
        Assert.StartsWith("pbkdf2-sha256$1000$", new PasswordHasher(iterations: 1_000).DummyHash, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concurrent_verifications_all_complete()
    {
        var hasher = new PasswordHasher(iterations: 1_000);
        var stored = hasher.Hash(Password);

        var results = await Task.WhenAll(Enumerable.Range(0, 4 * Environment.ProcessorCount)
            .Select(_ => Task.Run(() => hasher.Verify(Password, stored))));

        Assert.All(results, r => Assert.Equal(PasswordVerification.Succeeded, r));
    }
}
