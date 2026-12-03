using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace AkmlSql.Engine.Team.Accounts;

/// <summary>The outcome of <see cref="PasswordHasher.Verify"/>.</summary>
public enum PasswordVerification
{
    Failed,
    Succeeded,

    /// <summary>Right password, stored with fewer iterations than current: re-hash it now.</summary>
    SucceededNeedsRehash,
}

/// <summary>
/// Spec 048 (T051, research R6): PBKDF2-HMAC-SHA256 with 600,000 iterations, a 16-byte salt and a 32-byte hash, stored as
/// <c>pbkdf2-sha256${iterations}${salt}${hash}</c> (base64). The comparison is constant-time. A malformed stored value and an
/// unknown user (<see cref="VerifyDummy"/>) still run one full derivation, so the time taken does not tell them apart. At most
/// one derivation per processor but one runs at once, so derivations leave a core to the rest of the engine; sign-in waits for
/// its turn asynchronously (<see cref="VerifyAsync"/>), holding no thread-pool thread (review R22). How many sign-ins one source
/// address may have waiting or running is <see cref="SignInThrottle"/>'s.
/// </summary>
public sealed class PasswordHasher
{
    public const int Iterations = 600_000;
    public const string Scheme = "pbkdf2-sha256";
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    /// <summary>Review R22: one derivation per processor, leaving one processor free (at least one derivation).</summary>
    internal static readonly int MaxConcurrentDerivations = Math.Max(1, Environment.ProcessorCount - 1);

    private static readonly SemaphoreSlim Gate = new(MaxConcurrentDerivations, MaxConcurrentDerivations);

    private readonly int _iterations;
    private readonly Lazy<string> _dummy;
    private long _derivations;

    /// <param name="iterations">600,000 in the engine; tests may lower it.</param>
    public PasswordHasher(int iterations = Iterations)
    {
        if (iterations < 1) throw new ArgumentOutOfRangeException(nameof(iterations));
        _iterations = iterations;
        _dummy = new Lazy<string>(() =>
        {
            // A fixed salt and a password nobody types: what an unknown user is checked against.
            var salt = new byte[SaltBytes];
            var hash = Derive(Guid.NewGuid().ToString("N"), salt, _iterations, count: false);
            return Format(_iterations, salt, hash);
        });
    }

    /// <summary>How many derivations ran (tests check an unknown user still costs one).</summary>
    public long Derivations => Interlocked.Read(ref _derivations);

    /// <summary>A stored value that no password matches, in the current format.</summary>
    public string DummyHash => _dummy.Value;

    public string Hash(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        return Format(_iterations, salt, Derive(password, salt, _iterations));
    }

    public PasswordVerification Verify(string password, string? stored)
    {
        password ??= string.Empty;
        if (!TryParse(stored, out var iterations, out var salt, out var expected))
        {
            VerifyDummy(password);
            return PasswordVerification.Failed;
        }

        var actual = Derive(password, salt, iterations);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected)) return PasswordVerification.Failed;
        return iterations < _iterations ? PasswordVerification.SucceededNeedsRehash : PasswordVerification.Succeeded;
    }

    /// <summary>
    /// <see cref="Verify"/> for sign-in: waits for a derivation slot without holding a thread (review R22). The derivation itself
    /// is the same.
    /// </summary>
    public async Task<PasswordVerification> VerifyAsync(string password, string? stored)
    {
        password ??= string.Empty;
        if (!TryParse(stored, out var iterations, out var salt, out var expected))
        {
            await VerifyDummyAsync(password).ConfigureAwait(false);
            return PasswordVerification.Failed;
        }

        var actual = await DeriveAsync(password, salt, iterations).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(actual, expected)) return PasswordVerification.Failed;
        return iterations < _iterations ? PasswordVerification.SucceededNeedsRehash : PasswordVerification.Succeeded;
    }

    /// <summary><see cref="VerifyDummy"/> that waits for its slot asynchronously.</summary>
    public async Task VerifyDummyAsync(string password)
    {
        TryParse(DummyHash, out var iterations, out var salt, out var expected);
        var actual = await DeriveAsync(password ?? string.Empty, salt, iterations).ConfigureAwait(false);
        CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    /// <summary>Runs the same derivation as a real check, against <see cref="DummyHash"/>, and discards the result.</summary>
    public void VerifyDummy(string password)
    {
        TryParse(DummyHash, out var iterations, out var salt, out var expected);
        var actual = Derive(password ?? string.Empty, salt, iterations);
        CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    private byte[] Derive(string password, byte[] salt, int iterations, bool count = true)
    {
        if (count) Interlocked.Increment(ref _derivations);
        Gate.Wait();
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<byte[]> DeriveAsync(string password, byte[] salt, int iterations)
    {
        Interlocked.Increment(ref _derivations);
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, HashBytes);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static string Format(int iterations, byte[] salt, byte[] hash) =>
        string.Join('$', Scheme, iterations.ToString(CultureInfo.InvariantCulture), Convert.ToBase64String(salt), Convert.ToBase64String(hash));

    private static bool TryParse(string? stored, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = Array.Empty<byte>();
        hash = Array.Empty<byte>();
        if (string.IsNullOrEmpty(stored)) return false;

        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != Scheme) return false;
        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) || iterations < 1) return false;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            hash = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        return salt.Length == SaltBytes && hash.Length == HashBytes;
    }
}
