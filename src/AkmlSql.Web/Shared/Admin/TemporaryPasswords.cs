using System.Linq;
using System.Security.Cryptography;

namespace AkmlSql.Web.Shared.Admin;

/// <summary>
/// Spec 048 (research R6): a temporary password for a new or reset account — 16 characters from an alphabet without the
/// look-alike 0/O, 1/l/I. It is shown once to the administrator and never stored in the browser.
/// </summary>
public static class TemporaryPasswords
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";

    public static string Create() =>
        new(Enumerable.Range(0, 16).Select(_ => Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)]).ToArray());
}
