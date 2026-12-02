using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using AkmlSql.Web.Services;

namespace AkmlSql.Web.Shared.Admin;

/// <summary>
/// Spec 048 (research R6): a temporary password for a new or reset account — at least 16 characters from an alphabet without the
/// look-alike 0/O, 1/l/I. It is shown once to the administrator and never stored in the browser.
/// </summary>
public static class TemporaryPasswords
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

    public static async Task<string> CreateAsync(ITeamAccount team, string username)
    {
        // The policy may have changed since the administrator signed in.
        await team.RefreshAsync();
        var length = Math.Clamp(team.Account?.PasswordMinLength ?? 16, 16, 128);
        string password;
        do { password = RandomNumberGenerator.GetString(Alphabet, length); }
        while (username.Length > 0 && password.Contains(username, StringComparison.OrdinalIgnoreCase));
        return password;
    }
}
