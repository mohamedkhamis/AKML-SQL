using System.IO.Compression;

namespace AkmlSql.Engine.Team.Accounts;

/// <summary>
/// Spec 048 (T052, FR-009, research R6): what a new password must meet. At least the configured length (12 by default, kept
/// between 8 and 128), at most 128 characters, not containing the username (ignoring case), not on the embedded list of
/// common passwords (ignoring case), and, on a change, not the current password. No composition rules and no expiry
/// (NIST SP 800-63B). Every problem has one fixed text, shown as it is.
/// </summary>
public static class PasswordPolicy
{
    public const int DefaultMinLength = 12;
    public const int LowestMinLength = 8;
    public const int MaxLength = 128;

    public const string TooLongText = "Use at most 128 characters.";
    public const string ContainsUsernameText = "Don't include your username.";
    public const string TooCommonText = "This password is too common. Choose another one.";
    public const string SameAsCurrentText = "Choose a password different from the current one.";

    public static string TooShortText(int minLength) => $"Use at least {minLength} characters.";

    /// <summary>The policy's minimum kept between 8 and 128.</summary>
    public static int EffectiveMinLength(int configured) => Math.Clamp(configured, LowestMinLength, MaxLength);

    /// <summary>The problems with <paramref name="password"/>; empty when it meets the policy.</summary>
    public static IReadOnlyList<string> Check(string password, string? username, int minLength = DefaultMinLength, string? currentPassword = null)
    {
        password ??= string.Empty;
        var problems = new List<string>();
        var min = EffectiveMinLength(minLength);

        if (password.Length < min) problems.Add(TooShortText(min));
        if (password.Length > MaxLength) problems.Add(TooLongText);
        if (!string.IsNullOrEmpty(username) && password.Contains(username, StringComparison.OrdinalIgnoreCase))
            problems.Add(ContainsUsernameText);
        if (password.Length > 0 && CommonPasswords.Contains(password)) problems.Add(TooCommonText);
        if (currentPassword != null && string.Equals(password, currentPassword, StringComparison.Ordinal))
            problems.Add(SameAsCurrentText);

        return problems;
    }
}

/// <summary>
/// Spec 048 (T052): the 10,000 most common passwords (SecLists, MIT licence; THIRD-PARTY-NOTICES.txt), embedded gzipped and
/// read once, compared ignoring case.
/// </summary>
public static class CommonPasswords
{
    private const string ResourceName = "AkmlSql.Engine.Team.common-passwords.txt.gz";

    private static readonly Lazy<HashSet<string>> List = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    public static int Count => List.Value.Count;

    public static bool Contains(string password) => !string.IsNullOrEmpty(password) && List.Value.Contains(password);

    private static HashSet<string> Load()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var resource = typeof(CommonPasswords).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded list {ResourceName} is missing from the engine.");
        using var gzip = new GZipStream(resource, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        while (reader.ReadLine() is { } line)
        {
            var entry = line.Trim();
            if (entry.Length > 0) set.Add(entry);
        }
        return set;
    }
}
